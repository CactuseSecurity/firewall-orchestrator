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
    /// set to false, whatever the shipped or a customized template says. Only that field is changed in place, so all other
    /// content keeps its exact rendering, including the escaping of data that keeps it from forming a placeholder.
    /// Changes of existing rules (rule_modify) are not touched. A vendor whose rules cannot be created disabled fails the
    /// task before anything is sent, so no new rule goes live unintentionally.
    /// </summary>
    public static class FirewallDisabledRules
    {
        private const string kFalse = "false";
        private const string kSeparator = ",";
        private const string kNumberPlaceholder = "0";

        /// <summary>Whether the new rules of the task are written disabled.</summary>
        public static bool Applies(WfImplTask implTask, FirewallWriteContext context)
        {
            ArgumentNullException.ThrowIfNull(implTask);
            ArgumentNullException.ThrowIfNull(context);
            return context.Settings.ProvisionNewRulesDisabled && implTask.TaskType == nameof(WfTaskType.access);
        }

        /// <summary>
        /// Sets the rule create calls of the task to disabled, if <see cref="Applies"/>.
        /// </summary>
        /// <returns>Whether at least one rule create call was set to disabled.</returns>
        /// <exception cref="FirewallWriteException">Thrown if the vendor cannot create rules disabled.</exception>
        /// <exception cref="ConfigException">Thrown if a rule create body is no JSON object.</exception>
        public static bool Apply(IReadOnlyList<RenderedFirewallRequest> requests, WfImplTask implTask, FirewallWriteContext context)
        {
            ArgumentNullException.ThrowIfNull(requests);
            if (!Applies(implTask, context))
            {
                return false;
            }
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
        /// Sets a property of the top-level JSON object to a raw JSON value: every occurrence of the property is replaced,
        /// a missing property is added as the first one. All other bytes of the body stay as they are.
        /// </summary>
        /// <exception cref="ConfigException">Thrown if the body is empty or no JSON object.</exception>
        public static string SetTopLevelProperty(string? body, string propertyName, string rawValue, FirewallWriteOperation operation)
        {
            if (string.IsNullOrWhiteSpace(body))
            {
                throw new ConfigException($"Template error in {operation}. The body is empty, so the rule cannot be written disabled.");
            }
            byte[] bytes = Encoding.UTF8.GetBytes(body);
            byte[] parsable = Encoding.UTF8.GetBytes(WithParsableRuntimePlaceholders(body));
            (int objectStart, List<Range> valueRanges, bool hasProperties) = FindTopLevelValues(parsable, propertyName, operation);
            if (valueRanges.Count == 0)
            {
                string inserted = $"{JsonSerializer.Serialize(propertyName)}:{rawValue}{(hasProperties ? kSeparator : "")}";
                return Encoding.UTF8.GetString(bytes, 0, objectStart + 1) + inserted + Encoding.UTF8.GetString(bytes, objectStart + 1, bytes.Length - objectStart - 1);
            }
            StringBuilder result = new();
            int copiedUpTo = 0;
            foreach (Range range in valueRanges)
            {
                (int start, int length) = range.GetOffsetAndLength(bytes.Length);
                result.Append(Encoding.UTF8.GetString(bytes, copiedUpTo, start - copiedUpTo)).Append(rawValue);
                copiedUpTo = start + length;
            }
            result.Append(Encoding.UTF8.GetString(bytes, copiedUpTo, bytes.Length - copiedUpTo));
            return result.ToString();
        }

        /// <summary>
        /// Replaces the runtime placeholders, which the vendor client resolves only when sending and which a template may
        /// use as bare JSON values, by a number padded to the same length, so the body can be read and its byte positions
        /// still hold for the original.
        /// </summary>
        private static string WithParsableRuntimePlaceholders(string body)
        {
            foreach (string placeholder in FirewallWritePlaceholders.RuntimePlaceholders)
            {
                body = body.Replace(placeholder, kNumberPlaceholder.PadRight(placeholder.Length));
            }
            return body;
        }

        /// <summary>
        /// Reads the body and returns the start of its top-level object, the byte ranges of the values of the property in it
        /// and whether the object has any property.
        /// </summary>
        private static (int ObjectStart, List<Range> ValueRanges, bool HasProperties) FindTopLevelValues(byte[] bytes, string propertyName,
            FirewallWriteOperation operation)
        {
            try
            {
                Utf8JsonReader reader = new(bytes);
                if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
                {
                    throw new ConfigException($"Template error in {operation}. The body is no JSON object, so the rule cannot be written disabled.");
                }
                int objectStart = (int)reader.TokenStartIndex;
                List<Range> valueRanges = [];
                bool hasProperties = false;
                while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
                {
                    hasProperties = true;
                    bool isWanted = reader.ValueTextEquals(propertyName);
                    reader.Read();
                    int valueStart = (int)reader.TokenStartIndex;
                    reader.Skip();
                    if (isWanted)
                    {
                        valueRanges.Add(new Range(valueStart, (int)reader.BytesConsumed));
                    }
                }
                return (objectStart, valueRanges, hasProperties);
            }
            catch (JsonException exception)
            {
                throw new ConfigException($"Template error in {operation}. The body is no valid JSON: {exception.Message}", exception);
            }
        }
    }
}
