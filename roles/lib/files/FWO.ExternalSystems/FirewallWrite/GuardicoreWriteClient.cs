using System.Collections.Immutable;
using FWO.Basics;
using FWO.Data;
using FWO.Data.Labelling;
using FWO.Data.DeviceSpecificSettings;
using FWO.Logging;
using RestSharp;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace FWO.ExternalSystems.FirewallWrite
{
    /// <summary>
    /// Writes labels with IP criteria to Akamai Guardicore Segmentation. The client logs in with the export credentials
    /// (bearer token) and looks every label up by key and value first, so that repeated requests change nothing:
    /// <list type="bullet">
    /// <item>a label that does not exist yet is created with the rendered <see cref="FirewallWriteOperation.LabelWrite"/> call,
    /// unless the step names a former value of the label (a renamed app role or a changed value format): the label of the
    /// former value is then renamed in place (PUT of key and value by label id), so that the rules keep referencing it,</item>
    /// <item>the IP criteria of an existing label are set to the target addresses (see <see cref="GuardicoreLabelCriteria.TargetIpCriteria"/>)
    /// by the bulk update, which replaces all criteria of the label, so the criteria FWO does not manage are written back
    /// unchanged; a label that already has the target addresses is left alone, and a label read with fewer criteria than
    /// Guardicore counts for it is not written at all (see <see cref="GuardicoreLabelCriteria.IncompleteCriteria"/>),</item>
    /// <item>the static asset assignments of the labels FWO owns (app roles, app zones, network areas) are removed when the
    /// label is written, those of other labels are kept; addresses to remove that no IP criterion holds belong to assets
    /// carrying the label: they leave it with an asset that no longer matches the label, and fail the task if the asset
    /// still carries it (see <see cref="GuardicoreLabelCriteria.SplitNotRemovable"/>),</item>
    /// <item>the App label of an app is assigned statically to the assets of its app servers instead, see the asset part of
    /// this class,</item>
    /// <item>a label value is deleted by the rendered <see cref="FirewallWriteOperation.LabelDelete"/> call with its looked up id;
    /// a label that does not exist any more counts as deleted. Label keys are never deleted.</item>
    /// </list>
    /// A label that holds compound criteria, which the label write of API v4 rejects, is not written either (see
    /// <see cref="GuardicoreLabelCriteria.HasCompoundCriteria"/>). Labels have no draft: a label change applies at once to all
    /// published rules that use the label, and it stays in effect when a later step of the task fails, as
    /// <see cref="GuardicoreWriteClient.Discard"/> only undoes rule changes.
    /// Rules are written to the Allow section, see the rule part of this class.
    /// </summary>
    public partial class GuardicoreWriteClient : FirewallWriteClient
    {
        private const string kVendor = "Guardicore";
        private const string kLogCategory = "Firewall Write";
        private const int kPageSize = 1000;
        private const int kMaxPages = 100;
        private const int kStatusOk = 200;
        private const int kStatusNotFound = 404;
        private const string kOverrideParameter = "override";
        private const string kAppendParameter = "append";
        private static readonly ImmutableArray<string> TokenFields = ["access_token", "token"];
        private static readonly ImmutableArray<string> TotalFields = ["total_count", "total"];
        private static readonly ImmutableArray<string> FailureFields = ["failed", "errors", "failed_items", "rejected", "invalid_labels"];

        private string token = "";

        /// <summary>
        /// Whether rule steps keep the enabled state of the connection's rules instead of the state of the body, see
        /// <see cref="WriteRule"/>; set while new rules are provisioned disabled (provisionNewRulesDisabled), so that a rule a
        /// person enabled or disabled stays so. Otherwise the body, i.e. the template, decides as before.
        /// </summary>
        public bool KeepsRuleEnabledState { get; init; }

        /// <summary>Creates a client for the management's host.</summary>
        public GuardicoreWriteClient(Management management, bool checkCertificates = true, int? responseTimeout = null)
            : base(HostUrl(management), management, checkCertificates, responseTimeout)
        {
        }

        /// <inheritdoc/>
        public override async Task Login()
        {
            (string user, string secret) = ExportCredentials();
            RestRequest request = new(GuardicoreWriteDefaults.kAuthenticatePath, Method.Post);
            request.AddHeader("Accept", "application/json");
            AddJsonContent(request, new JsonObject { ["username"] = user, ["password"] = secret }.ToJsonString());
            RestResponse response = await Send(request);
            if (!response.IsSuccessful)
            {
                throw LoginFailure(response, kVendor);
            }
            JsonNode? content = ParseJson(response.Content);
            token = TokenFields.Select(field => GuardicoreLabelCriteria.Text(content?[field])).FirstOrDefault(value => value.Length > 0)
                ?? throw new FirewallWriteException(FirewallWriteErrorKind.Authentication, $"{kVendor} login to '{Management.Name}' returned no token.");
        }

        /// <inheritdoc/>
        protected override void AddAuthentication(RestRequest request)
        {
            request.AddHeader("Authorization", $"Bearer {token}");
        }

        /// <summary>
        /// Adds a JSON body as UTF-8 bytes, which RestSharp sends with the plain content type "application/json". Some Centra
        /// releases do not read a body sent as "application/json; charset=utf-8": the login then fails with 401 and the error
        /// "Bad Request", as if user and password were missing.
        /// </summary>
        /// <param name="request">The request to add the body to.</param>
        /// <param name="json">The JSON body.</param>
        protected override void AddJsonContent(RestRequest request, string json)
        {
            request.AddBody(Encoding.UTF8.GetBytes(json), ContentType.Json);
        }

        /// <inheritdoc/>
        public override async Task<FirewallStepResult> Execute(RenderedFirewallRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            return request.Operation switch
            {
                FirewallWriteOperation.LabelWrite => await WriteLabel(request),
                FirewallWriteOperation.LabelDelete => await DeleteLabel(request),
                FirewallWriteOperation.RuleCreate => await WriteRule(request),
                FirewallWriteOperation.RuleDelete => await DeleteOtherRules(request),
                FirewallWriteOperation.Publish => await PublishIfChanged(request),
                _ => throw new FirewallWriteException(FirewallWriteErrorKind.Unsupported, $"{request.Operation} is not supported for {kVendor}.")
            };
        }

        /// <summary>A bulk call answers with success even if items failed; those are listed in the response.</summary>
        protected override bool IsSuccess(RestResponse response) => response.IsSuccessful && FailedItems(ParseJson(response.Content)) == null;

        /// <inheritdoc/>
        protected override (FirewallWriteErrorKind? Kind, string? NativeCode) ClassifyVendorError(JsonNode? content)
        {
            return FailedItems(content) == null ? (null, null) : (FirewallWriteErrorKind.Rejected, null);
        }

        private async Task<FirewallStepResult> WriteLabel(RenderedFirewallRequest request)
        {
            if (request.Step.AssetAddresses is List<string> appServerAddresses)
            {
                return await WriteAppLabel(request, appServerAddresses);
            }
            (string key, string value) = LabelOf(request);
            LabelLookup lookup = await FindOrRenameLabel(request, key, value, label => !PlanLabelUpdate(request, key, value, label).WritesNothing);
            if (lookup.Failure != null)
            {
                return lookup.Failure;
            }
            return lookup.Label == null
                ? await base.Execute(request)
                : await WriteExistingLabel(request, key, value, lookup.Label, lookup.RenameNote);
        }

        /// <summary>The label of a label write, after renaming the label of its former value if needed.</summary>
        /// <param name="Label">The existing label, null if the label is to be created.</param>
        /// <param name="RenameNote">Note on the rename, empty if the label was not renamed.</param>
        /// <param name="Failure">The result that fails the step before anything is written: a failed rename, or a label of
        /// the former value that has compound criteria and would need a write.</param>
        private sealed record LabelLookup(JsonObject? Label, string RenameNote, FirewallStepResult? Failure);

        /// <summary>
        /// Looks the label up by its value; if it does not exist and the step names a former value, the label of the former
        /// value is renamed in place. A label of the former value that is read incompletely, or that has compound criteria
        /// while the step needs a write after the rename, fails the step before the rename, as the write could not follow.
        /// </summary>
        /// <param name="request">The label write step.</param>
        /// <param name="key">Key of the label.</param>
        /// <param name="value">Value of the label.</param>
        /// <param name="needsWrite">Whether the step has to write an existing label after finding (or renaming) it.</param>
        private async Task<LabelLookup> FindOrRenameLabel(RenderedFirewallRequest request, string key, string value, Func<JsonObject, bool> needsWrite)
        {
            JsonObject? label = await FindLabel(request, key, value);
            string? formerValue = request.Step.FormerLabelValue;
            if (label != null || string.IsNullOrWhiteSpace(formerValue))
            {
                if (label != null)
                {
                    EnsureCompleteCriteria(label, request.Step.TargetName);
                }
                return new(label, "", null);
            }
            JsonObject? formerLabel = await FindLabel(request, key, formerValue);
            if (formerLabel == null)
            {
                return new(null, "", null);
            }
            EnsureCompleteCriteria(formerLabel, $"{key}{DynamicIpLabel.kKeyValueSeparator}{formerValue}");
            if (GuardicoreLabelCriteria.HasCompoundCriteria(formerLabel) && needsWrite(formerLabel))
            {
                return new(null, "", CompoundCriteriaFailure(request));
            }
            FirewallStepResult renamed = await RenameLabel(request, formerLabel, key, value);
            if (!renamed.Success)
            {
                return new(null, "", renamed);
            }
            formerLabel["value"] = value;
            return new(formerLabel, $"Renamed from '{key}{DynamicIpLabel.kKeyValueSeparator}{formerValue}'.", null);
        }

        /// <summary>The criteria update a label write step plans for an existing label (see <see cref="GuardicoreLabelCriteria.PlanUpdate"/>).</summary>
        private static GuardicoreLabelUpdate PlanLabelUpdate(RenderedFirewallRequest request, string key, string value, JsonObject label)
        {
            bool ownsAssignments = new DynamicIpLabel(key, value).ObjectType != null;
            return GuardicoreLabelCriteria.PlanUpdate(label, GuardicoreLabelCriteria.ParseEntries(request.Step.MembersToAdd),
                GuardicoreLabelCriteria.ParseEntries(request.Step.MembersToRemove), request.Step.ReplacesMembers, ownsAssignments);
        }

        /// <summary>Sets the IP criteria of an existing label to the target addresses, if they differ.</summary>
        private async Task<FirewallStepResult> WriteExistingLabel(RenderedFirewallRequest request, string key, string value, JsonObject label, string renameNote)
        {
            GuardicoreLabelUpdate update = PlanLabelUpdate(request, key, value, label);
            if (update.WritesNothing && update.NotRemovable.Count == 0)
            {
                // a renamed label changed, so its note must not start with the note of an unchanged label
                string unchangedNote = renameNote.Length > 0 ? renameNote : kAlreadyPresentNote;
                return Succeeded(request, $"{unchangedNote} The label already has the requested IP criteria.");
            }
            if (!update.WritesNothing && GuardicoreLabelCriteria.HasCompoundCriteria(label))
            {
                return CompoundCriteriaFailure(request);
            }
            FirewallStepResult result = update.WritesNothing
                ? new FirewallStepResult(request.Operation, request.Step.TargetName, true, kStatusOk, renameNote)
                : await UpdateLabel(request, key, value, label, update);
            if (renameNote.Length > 0 && result.Success)
            {
                result = result with { Message = $"{renameNote} {result.Message}".Trim() };
            }
            return result.Success && update.NotRemovable.Count > 0 ? await CheckNotRemovable(request, label, update, result) : result;
        }

        /// <summary>
        /// Checks the addresses a label write could not remove against the assets holding them (see
        /// <see cref="GuardicoreLabelCriteria.SplitNotRemovable"/>): addresses of assets that no longer match the label leave
        /// it with them, which the step notes; addresses of assets that still carry the label fail it. If the assets cannot
        /// be read, all these addresses fail the step.
        /// </summary>
        private async Task<FirewallStepResult> CheckNotRemovable(RenderedFirewallRequest request, JsonObject label, GuardicoreLabelUpdate update, FirewallStepResult written)
        {
            List<LabelAsset> assets;
            try
            {
                assets = await ListAssets(request);
            }
            catch (FirewallWriteException exception)
            {
                Log.WriteWarning(kLogCategory, $"{request.Operation} on '{request.Step.TargetName}': the assets holding the addresses to remove could not be read: {exception.Message}");
                return NotRemovableFailure(request, written, update.NotRemovable, []);
            }
            GuardicoreNotRemovableSplit split = GuardicoreLabelCriteria.SplitNotRemovable(label, update, assets);
            if (split.Kept.Count > 0)
            {
                return NotRemovableFailure(request, written, split.Kept, split.KeepingAssets);
            }
            string leavingAssets = split.LeavingAssets.Count > 0 ? $" with their assets {string.Join(", ", split.LeavingAssets)}" : "";
            string note = $"The addresses {string.Join(", ", split.Leaving.Select(IpAddressSet.Format))} leave the label{leavingAssets}, " +
                "as no IP criterion of the label holds an address of these assets any more.";
            Log.WriteInfo(kLogCategory, $"{request.Operation} on '{request.Step.TargetName}': {note}");
            return written with { Message = $"{written.Message} {note}".Trim() };
        }

        /// <summary>
        /// Renames a label in place: key and value are set by the label id, its criteria are kept (append), so that rules and
        /// assets keep the label.
        /// </summary>
        private async Task<FirewallStepResult> RenameLabel(RenderedFirewallRequest request, JsonObject label, string key, string value)
        {
            string labelId = GuardicoreLabelCriteria.Text(label["id"]);
            if (labelId.Length == 0)
            {
                throw new FirewallWriteException(FirewallWriteErrorKind.FirewallError, $"The label to rename to '{request.Step.TargetName}' has no id.");
            }
            RestRequest renameRequest = new($"{GuardicoreWriteDefaults.kLabelsPath}/{Uri.EscapeDataString(labelId)}", Method.Put);
            renameRequest.AddQueryParameter(kAppendParameter, "true");
            JsonObject body = new() { ["key"] = key, ["value"] = value };
            AddJsonContent(renameRequest, body.ToJsonString());
            Log.WriteDebug(kLogCategory, $"{request.Operation}: renaming label {labelId} to '{request.Step.TargetName}'");
            RestResponse response = await SendAuthenticated(renameRequest);
            return ToResult(request, response, IsSuccess(response));
        }

        /// <summary>Replaces the criteria of a label by the bulk update (override, not append).</summary>
        private async Task<FirewallStepResult> UpdateLabel(RenderedFirewallRequest request, string key, string value, JsonObject label, GuardicoreLabelUpdate update)
        {
            RestRequest updateRequest = new(GuardicoreWriteDefaults.kLabelsBulkPath, Method.Post);
            updateRequest.AddQueryParameter(kOverrideParameter, "true");
            updateRequest.AddQueryParameter(kAppendParameter, "false");
            AddJsonContent(updateRequest, GuardicoreLabelCriteria.UpdateJson(key, value, label, update.IpCriteria, !update.RemovesStaticAssignments));
            string staticNote = update.RemovesStaticAssignments ? " and removing its static asset assignments" : "";
            Log.WriteDebug(kLogCategory, $"{request.Operation}: replacing the criteria of label '{request.Step.TargetName}'{staticNote}");
            RestResponse response = await SendAuthenticated(updateRequest);
            return ToResult(request, response, IsSuccess(response));
        }

        /// <summary>
        /// The result of a label write that could not remove all requested addresses, as assets that still carry the label
        /// hold them: they would be requested again after every import, so the task fails and names them and the assets
        /// instead of reporting success.
        /// </summary>
        /// <param name="request">The label write step.</param>
        /// <param name="written">The result of the write.</param>
        /// <param name="notRemovable">The addresses the label keeps.</param>
        /// <param name="keepingAssets">Names of the assets holding them; empty if the assets could not be read.</param>
        private static FirewallStepResult NotRemovableFailure(RenderedFirewallRequest request, FirewallStepResult written, List<IpInterval> notRemovable,
            List<string> keepingAssets)
        {
            string addresses = string.Join(", ", notRemovable.Select(IpAddressSet.Format));
            string assets = keepingAssets.Count > 0 ? $"the assets {string.Join(", ", keepingAssets)}" : "assets";
            string message = $"The label '{request.Step.TargetName}' keeps the addresses {addresses}: no IP criterion of the label holds them, so they belong " +
                $"to {assets} that carry the label through another of their addresses, a criterion other than an IP address, an implicit criterion " +
                "or a static assignment FWO does not remove. Add them to the modelled object or change these assets in Guardicore.";
            Log.WriteWarning(kLogCategory, $"{request.Operation} on '{request.Step.TargetName}' failed: {message}");
            FirewallWriteError error = new(FirewallWriteErrorKind.Unsupported, message, written.StatusCode, null, request.Operation);
            return written with { Success = false, Message = message, Error = error };
        }

        /// <summary>
        /// The result of a label write to a label with compound criteria, which cannot be written without losing them (see
        /// <see cref="GuardicoreLabelCriteria.HasCompoundCriteria"/>): the task fails and names the label.
        /// </summary>
        private static FirewallStepResult CompoundCriteriaFailure(RenderedFirewallRequest request)
        {
            string message = $"The label '{request.Step.TargetName}' has compound criteria, which the Guardicore API v4 cannot write; " +
                "writing the label would fail or delete them. Replace the compound criteria in the Centra UI by simple criteria.";
            Log.WriteWarning(kLogCategory, $"{request.Operation} on '{request.Step.TargetName}' failed: {message}");
            // the label lookup succeeded; the write itself is not sent
            FirewallWriteError error = new(FirewallWriteErrorKind.Unsupported, message, kStatusOk, null, request.Operation);
            return new FirewallStepResult(request.Operation, request.Step.TargetName, false, kStatusOk, message, error);
        }

        private async Task<FirewallStepResult> DeleteLabel(RenderedFirewallRequest request)
        {
            (string key, string value) = LabelOf(request);
            JsonObject? label = await FindLabel(request, key, value);
            if (label == null)
            {
                return Succeeded(request, $"{kAlreadyDeletedNote} The label does not exist.");
            }
            Dictionary<string, FirewallPlaceholderValue> values = new()
            {
                { FirewallWritePlaceholders.LabelId, new(GuardicoreLabelCriteria.Text(label["id"]), false) }
            };
            FirewallTemplateRenderer.ResolveRuntimePlaceholders(request, values);
            FirewallStepResult result = await base.Execute(request);
            if (result.Error?.Kind == FirewallWriteErrorKind.NotFound)
            {
                return result with { Success = true, Error = null, Message = $"{kAlreadyDeletedNote} {result.Message}" };
            }
            return result;
        }

        /// <summary>
        /// Fails the step if the label was read with fewer criteria than Guardicore counts for it: the label write replaces
        /// all criteria of the label, so it would delete the criteria that were not read. As the criteria limit asks for all
        /// criteria, a later attempt reads the same, so the failure is not retried.
        /// </summary>
        /// <exception cref="FirewallWriteException">Thrown if a criteria list of the label is incomplete.</exception>
        private static void EnsureCompleteCriteria(JsonObject label, string labelName)
        {
            List<GuardicoreCriteriaCount> incomplete = GuardicoreLabelCriteria.IncompleteCriteria(label);
            if (incomplete.Count == 0)
            {
                return;
            }
            string counts = string.Join(", ", incomplete.Select(count => $"{count.Read} of {count.Counted} {count.List}"));
            throw new FirewallWriteException(FirewallWriteErrorKind.Unsupported,
                $"Guardicore returned only {counts} of the label '{labelName}'. The label is not written, as this would delete the criteria not returned.");
        }

        /// <summary>
        /// Looks a label up by key and value; null if it does not exist. The API may cap the page size below the requested
        /// limit, so paging goes on until the total the response names is reached; only without a total a short page ends it.
        /// </summary>
        private async Task<JsonObject?> FindLabel(RenderedFirewallRequest request, string key, string value)
        {
            int readCount = 0;
            for (int page = 0; page < kMaxPages; page++)
            {
                RestRequest listRequest = new(GuardicoreWriteDefaults.kLabelsPath, Method.Get);
                listRequest.AddQueryParameter("key", key);
                listRequest.AddQueryParameter("value", value);
                listRequest.AddQueryParameter(GuardicoreWriteDefaults.kCriteriaLimitParameter,
                    GuardicoreWriteDefaults.kCriteriaLimit.ToString(CultureInfo.InvariantCulture));
                AddPaging(listRequest, readCount);
                RestResponse response = await SendAuthenticated(listRequest);
                if (!response.IsSuccessful)
                {
                    throw ReadFailure(response, request, $"the label '{key}{DynamicIpLabel.kKeyValueSeparator}{value}'");
                }
                JsonNode? content = ParseJson(response.Content);
                JsonArray objects = content?["objects"] as JsonArray ?? [];
                readCount += objects.Count;
                JsonObject? match = objects.OfType<JsonObject>().FirstOrDefault(label => GuardicoreLabelCriteria.Text(label["key"]) == key
                    && GuardicoreLabelCriteria.Text(label["value"]) == value);
                if (match != null || IsLastPage(objects.Count, readCount, TotalOf(content)))
                {
                    return match;
                }
            }
            throw new FirewallWriteException(FirewallWriteErrorKind.FirewallError,
                $"Looking up the label '{key}{DynamicIpLabel.kKeyValueSeparator}{value}' did not end after {kMaxPages} pages.");
        }

        /// <summary>
        /// Asks a label or rule list for the page that starts after the objects read so far, with the documented and the
        /// older parameter names (see <see cref="GuardicoreWriteDefaults.PageStartParameters"/>).
        /// </summary>
        private static void AddPaging(RestRequest listRequest, int readCount)
        {
            string start = readCount.ToString(CultureInfo.InvariantCulture);
            string size = kPageSize.ToString(CultureInfo.InvariantCulture);
            foreach (string parameter in GuardicoreWriteDefaults.PageStartParameters)
            {
                listRequest.AddQueryParameter(parameter, start);
            }
            foreach (string parameter in GuardicoreWriteDefaults.PageSizeParameters)
            {
                listRequest.AddQueryParameter(parameter, size);
            }
        }

        /// <summary>Whether paging is done: a page is empty, the total is reached, or without a total a page is short.</summary>
        private static bool IsLastPage(int pageCount, int readCount, int? total)
        {
            if (pageCount == 0)
            {
                return true;
            }
            return total is int knownTotal ? readCount >= knownTotal : pageCount < kPageSize;
        }

        /// <summary>The total number of objects a list response names, null if it names none.</summary>
        private static int? TotalOf(JsonNode? content)
        {
            foreach (string field in TotalFields)
            {
                if (content?[field] is JsonValue total && total.TryGetValue(out int count))
                {
                    return count;
                }
            }
            return null;
        }

        private static (string Key, string Value) LabelOf(RenderedFirewallRequest request)
        {
            string key = request.Step.Values.GetValueOrDefault(FirewallWritePlaceholders.LabelKey)?.Value ?? "";
            string value = request.Step.Values.GetValueOrDefault(FirewallWritePlaceholders.LabelValue)?.Value ?? "";
            return key.Length > 0 && value.Length > 0
                ? (key, value)
                : throw new FirewallWriteException(FirewallWriteErrorKind.InvalidTaskData, $"{request.Operation} on '{request.Step.TargetName}' names no label.");
        }

        private static FirewallStepResult Succeeded(RenderedFirewallRequest request, string message, IReadOnlyList<string>? ruleUids = null)
        {
            Log.WriteInfo(kLogCategory, $"{request.Operation} on '{request.Step.TargetName}': {message}");
            return new FirewallStepResult(request.Operation, request.Step.TargetName, true, kStatusOk, message, null, ruleUids);
        }

        /// <summary>Creating a rule answers the rule with its "id".</summary>
        protected override string? ReadRuleUid(FirewallWriteOperation operation, JsonNode? content) => GuardicoreRules.Id(content);

        /// <summary>Returns the first non-empty list of failed items of a bulk response, null if there is none.</summary>
        private static JsonArray? FailedItems(JsonNode? content)
        {
            if (content is not JsonObject response)
            {
                return null;
            }
            return FailureFields.Select(field => response[field]).OfType<JsonArray>().FirstOrDefault(items => items.Count > 0);
        }
    }
}
