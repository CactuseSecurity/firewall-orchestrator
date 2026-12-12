using System.Text;
using System.Text.Json;
using FWO.Basics.Exceptions;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Workflow;

namespace FWO.ExternalSystems.FirewallWrite
{
    /// <summary>
    /// Writes the new rules of an access task disabled when the device specific setting
    /// <see cref="GlobalDeviceSpecificSettings.ProvisionNewRulesDisabled"/> is on: the
    /// rendered body of every rule create call gets the vendor's enabled field (<see cref="FirewallVendorProfile.RuleEnabledField"/>)
    /// set to false, whatever the shipped or a customized template says. While the setting is on, the enabled field is
    /// removed from the body of every rule modify call, so that a customized template does not change the enabled state of
    /// an existing rule either. Rules split by pilot setting also get explicit Check Point install-on targets.
    /// Only those fields are changed in place, so all other content keeps its exact rendering,
    /// including the escaping of data that keeps it from forming a placeholder. A vendor whose rules cannot be created
    /// disabled fails the task before anything is sent, so no new rule goes live unintentionally.
    /// </summary>
    public static class FirewallDisabledRules
    {
        private const string kFalse = "false";
        private const string kSeparator = ",";
        private const string kNumberStart = "1";
        private const char kNumberPadding = '0';

        /// <summary>A property of the top-level object: where its name starts, where its value starts and ends.</summary>
        private readonly record struct TopLevelMember(int NameStart, int ValueStart, int ValueEnd, bool IsWanted);

        /// <summary>Whether the new rules of the task are written disabled.</summary>
        public static bool Applies(WfImplTask implTask, FirewallWriteContext context)
        {
            ArgumentNullException.ThrowIfNull(implTask);
            ArgumentNullException.ThrowIfNull(context);
            return context.Settings.ProvisionNewRulesDisabled && implTask.TaskType == nameof(WfTaskType.access);
        }

        /// <summary>
        /// Restricts split rules to their own gateways. While new rules are provisioned disabled, sets create calls to disabled if
        /// <see cref="Applies"/>, and removes the enabled field from the rule modify calls of any task.
        /// </summary>
        /// <returns>Whether at least one rule create call was set to disabled.</returns>
        /// <exception cref="FirewallWriteException">Thrown if the vendor cannot create rules disabled.</exception>
        /// <exception cref="ConfigException">Thrown if a rule create or modify body is no JSON object.</exception>
        public static bool Apply(IReadOnlyList<RenderedFirewallRequest> requests, WfImplTask implTask, FirewallWriteContext context)
        {
            ArgumentNullException.ThrowIfNull(requests);
            ArgumentNullException.ThrowIfNull(implTask);
            ArgumentNullException.ThrowIfNull(context);
            if (context.RestrictToGateways && context.Vendor == FirewallVendor.CheckPoint)
            {
                RestrictRuleTargets(requests);
            }
            if (!context.Settings.ProvisionNewRulesDisabled)
            {
                return false;
            }
            KeepEnabledStateOfModifiedRules(requests, context);
            return Applies(implTask, context) && DisableCreatedRules(requests, implTask, context);
        }

        /// <summary>
        /// Enforces the planned gateway list on both sides of a split, even if a custom template omits install-on
        /// or hard-codes Policy Targets. Keep the renderer's escaping of gateway data.
        /// </summary>
        private static void RestrictRuleTargets(IReadOnlyList<RenderedFirewallRequest> requests)
        {
            foreach (RenderedFirewallRequest request in requests.Where(request => request.Operation == FirewallWriteOperation.RuleCreate))
            {
                FirewallPlaceholderValue targets = request.Step.Values[FirewallWritePlaceholders.InstallOn];
                string installOn = FirewallTemplateRenderer.EncodeForJson(targets);
                request.Body = SetTopLevelProperty(request.Body, "install-on", installOn, request.Operation);
            }
        }

        /// <summary>Sets the enabled field of every rule create call to false.</summary>
        private static bool DisableCreatedRules(IReadOnlyList<RenderedFirewallRequest> requests, WfImplTask implTask, FirewallWriteContext context)
        {
            List<RenderedFirewallRequest> ruleCreations = [.. requests.Where(request => request.Operation == FirewallWriteOperation.RuleCreate)];
            if (ruleCreations.Count == 0)
            {
                return false;
            }
            string enabledField = FirewallVendorProfile.For(context.Vendor).RuleEnabledField
                ?? throw new FirewallWriteException(FirewallWriteErrorKind.Unsupported,
                    $"Implementation task {implTask.Id}: new rules are to be provisioned disabled (device specific setting provisionNewRulesDisabled), " +
                    $"but rules of {context.Vendor} cannot be created disabled, so the rule is not written.");
            foreach (RenderedFirewallRequest request in ruleCreations)
            {
                request.Body = SetTopLevelProperty(request.Body, enabledField, kFalse, request.Operation);
            }
            return true;
        }

        /// <summary>
        /// Removes the enabled field from every rule modify call, so that the rule keeps the enabled state it has on the
        /// firewall; nothing to do for a vendor without such a field.
        /// </summary>
        private static void KeepEnabledStateOfModifiedRules(IReadOnlyList<RenderedFirewallRequest> requests, FirewallWriteContext context)
        {
            string? enabledField = FirewallVendorProfile.For(context.Vendor).RuleEnabledField;
            if (enabledField == null)
            {
                return;
            }
            foreach (RenderedFirewallRequest request in requests.Where(request => request.Operation == FirewallWriteOperation.RuleModify))
            {
                request.Body = RemoveTopLevelProperty(request.Body, enabledField, request.Operation);
            }
        }

        /// <summary>
        /// Sets a property of the top-level JSON object to a raw JSON value: every occurrence of the property is replaced,
        /// a missing property is added as the first one. All other bytes of the body stay as they are.
        /// </summary>
        /// <exception cref="ConfigException">Thrown if the body is empty or no JSON object.</exception>
        public static string SetTopLevelProperty(string? body, string propertyName, string rawValue, FirewallWriteOperation operation)
        {
            (byte[] bytes, int objectStart, List<TopLevelMember> members) = ReadBody(body, propertyName, operation);
            List<TopLevelMember> wanted = [.. members.Where(member => member.IsWanted)];
            if (wanted.Count == 0)
            {
                string inserted = $"{JsonSerializer.Serialize(propertyName)}:{rawValue}{(members.Count > 0 ? kSeparator : "")}";
                return Text(bytes, 0, objectStart + 1) + inserted + Text(bytes, objectStart + 1, bytes.Length);
            }
            StringBuilder result = new();
            int copiedUpTo = 0;
            foreach (TopLevelMember member in wanted)
            {
                result.Append(Text(bytes, copiedUpTo, member.ValueStart)).Append(rawValue);
                copiedUpTo = member.ValueEnd;
            }
            result.Append(Text(bytes, copiedUpTo, bytes.Length));
            return result.ToString();
        }

        /// <summary>
        /// Removes every occurrence of a property from the top-level JSON object. The other properties keep their exact
        /// bytes; only the separators between them are written anew. A body without the property is returned unchanged.
        /// </summary>
        /// <exception cref="ConfigException">Thrown if the body is empty or no JSON object.</exception>
        public static string RemoveTopLevelProperty(string? body, string propertyName, FirewallWriteOperation operation)
        {
            (byte[] bytes, int objectStart, List<TopLevelMember> members) = ReadBody(body, propertyName, operation);
            if (!members.Exists(member => member.IsWanted))
            {
                return body!;
            }
            List<TopLevelMember> kept = [.. members.Where(member => !member.IsWanted)];
            int membersStart = kept.Count == 0 ? objectStart + 1 : members[0].NameStart;
            IEnumerable<string> keptTexts = kept.Select(member => Text(bytes, member.NameStart, member.ValueEnd));
            return Text(bytes, 0, membersStart) + string.Join(kSeparator, keptTexts) + Text(bytes, members[^1].ValueEnd, bytes.Length);
        }

        private static string Text(byte[] bytes, int start, int end) => Encoding.UTF8.GetString(bytes, start, end - start);

        /// <summary>Reads the body: its bytes, the start of its top-level object and the properties of that object.</summary>
        /// <exception cref="ConfigException">Thrown if the body is empty or no JSON object.</exception>
        private static (byte[] Bytes, int ObjectStart, List<TopLevelMember> Members) ReadBody(string? body, string propertyName,
            FirewallWriteOperation operation)
        {
            if (string.IsNullOrWhiteSpace(body))
            {
                throw new ConfigException($"Template error in {operation}. The body is empty, so the enabled state of the rule cannot be set.");
            }
            byte[] bytes = Encoding.UTF8.GetBytes(body);
            byte[] parsable = Encoding.UTF8.GetBytes(WithParsableRuntimePlaceholders(body));
            (int objectStart, List<TopLevelMember> members) = ReadTopLevelMembers(parsable, propertyName, operation);
            return (bytes, objectStart, members);
        }

        /// <summary>
        /// Replaces the runtime placeholders, which the vendor client resolves only when sending and which a template may
        /// use as bare JSON values, by a number of the same length, so the body can be read, its byte positions still hold
        /// for the original and a placeholder used as a value is one token over its whole length.
        /// </summary>
        private static string WithParsableRuntimePlaceholders(string body)
        {
            foreach (string placeholder in FirewallWritePlaceholders.RuntimePlaceholders)
            {
                body = body.Replace(placeholder, kNumberStart.PadRight(placeholder.Length, kNumberPadding));
            }
            return body;
        }

        /// <summary>
        /// Reads the body and returns the start of its top-level object and the byte positions of its properties, marking
        /// those with the given name.
        /// </summary>
        private static (int ObjectStart, List<TopLevelMember> Members) ReadTopLevelMembers(byte[] bytes, string propertyName,
            FirewallWriteOperation operation)
        {
            try
            {
                Utf8JsonReader reader = new(bytes);
                if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
                {
                    throw new ConfigException($"Template error in {operation}. The body is no JSON object, so the enabled state of the rule cannot be set.");
                }
                int objectStart = (int)reader.TokenStartIndex;
                List<TopLevelMember> members = [];
                while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
                {
                    int nameStart = (int)reader.TokenStartIndex;
                    bool isWanted = reader.ValueTextEquals(propertyName);
                    reader.Read();
                    int valueStart = (int)reader.TokenStartIndex;
                    reader.Skip();
                    members.Add(new TopLevelMember(nameStart, valueStart, (int)reader.BytesConsumed, isWanted));
                }
                return (objectStart, members);
            }
            catch (JsonException exception)
            {
                throw new ConfigException($"Template error in {operation}. The body is no valid JSON: {exception.Message}", exception);
            }
        }
    }
}
