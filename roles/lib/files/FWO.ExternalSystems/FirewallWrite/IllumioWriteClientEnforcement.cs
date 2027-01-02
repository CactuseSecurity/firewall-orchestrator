using System.Globalization;
using System.Text.Json.Nodes;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Labelling;
using FWO.Logging;
using RestSharp;

namespace FWO.ExternalSystems.FirewallWrite
{
    /// <summary>
    /// The isolation of an app on an Illumio PCE: the workloads carrying the App label of the app get the enforcement mode
    /// <c>full</c> (they enforce the whole policy, so only the flows of rules pass), or back <c>visibility_only</c>. A
    /// revert only changes workloads in <c>full</c>, the mode isolation sets: a mode such as <c>selective</c> set in the
    /// PCE stays. The modes are set by bulk update in calls of at most <see cref="kMaxBulkUpdateWorkloads"/> workloads.
    /// Workloads have no draft: the change applies at once. Only workloads carrying the label itself change; a workload
    /// the PCE refuses to change is named in the result; it changes unmanaged workloads as well. If a call fails, the
    /// workloads of the calls before it stay changed and are counted as changed, the others as failed.
    /// </summary>
    public partial class IllumioWriteClient : IWorkloadIsolationClient
    {
        /// <summary>The most workloads changed by one bulk update call.</summary>
        public const int kMaxBulkUpdateWorkloads = 1000;

        /// <summary>The enforcement mode of isolated workloads.</summary>
        public const string kIsolatedMode = "full";

        /// <summary>The enforcement mode workloads are reverted to.</summary>
        public const string kVisibilityOnlyMode = "visibility_only";

        private const string kEnforcementModeField = "enforcement_mode";
        private const string kBulkUpdatePath = "/bulk_update";
        private const string kStatusField = "status";
        private const string kUpdatedStatus = "updated";
        private const string kLabelsQueryParameter = "labels";

        /// <inheritdoc/>
        public async Task<WorkloadIsolationResult> SetIsolation(DynamicIpLabel appLabel, bool isolate)
        {
            ArgumentNullException.ThrowIfNull(appLabel);
            // without a configured key the rule sets are scoped to the label of the default key, see LabelRuleStepPlannerIllumio
            DynamicIpLabel label = appLabel with { Key = IllumioWriteDefaults.AppLabelKeyOrDefault(appLabel.Key) };
            string mode = isolate ? kIsolatedMode : kVisibilityOnlyMode;
            RenderedFirewallRequest request = new()
            {
                Step = new FirewallWriteStep(FirewallWriteOperation.LabelWrite) { TargetName = $"enforcement mode {mode} of '{label.Name}'" },
                Method = "PUT",
                Path = orgPath + IllumioWriteDefaults.kWorkloadsPath + kBulkUpdatePath
            };
            string? labelHref = await FindLabelHref(request, label);
            if (labelHref == null)
            {
                return IsolationResult(false, 0, 0, 0, $"The PCE has no label '{Shortened(label.Name)}', so no workload carries it.");
            }
            List<JsonObject> carriers = await WorkloadsCarrying(request, labelHref);
            List<JsonObject> toChange = [.. carriers.Where(workload => NeedsChange(Text(workload[kEnforcementModeField]), isolate))];
            BulkUpdateOutcome outcome = await BulkUpdateEnforcementMode(request, toChange, mode);
            int failed = outcome.Refused.Count + outcome.NotWritten;
            int changed = toChange.Count - failed;
            int unchanged = carriers.Count - toChange.Count;
            string message = $"{changed} workload(s) of '{Shortened(label.Name)}' set to {mode}, {unchanged} left as they are." +
                (outcome.Refused.Count > 0 ? $" The PCE refused {outcome.Refused.Count}: {string.Join(", ", outcome.Refused.Take(kMaxNamesInMessage))}." : "") +
                (outcome.Failure != null ? $" {outcome.Failure} {outcome.NotWritten} workload(s) were not written." : "");
            return IsolationResult(failed == 0, changed, unchanged, failed, message);
        }

        /// <summary>
        /// Whether a workload in the mode has to change: isolation changes every mode but <c>full</c>, a revert only
        /// <c>full</c>, so that a revert never lowers a mode set in the PCE such as <c>selective</c>.
        /// </summary>
        private static bool NeedsChange(string currentMode, bool isolate) => isolate ? currentMode != kIsolatedMode : currentMode == kIsolatedMode;

        /// <summary>The names of the workloads the PCE refused, and the workloads not written after a failed call.</summary>
        private sealed record BulkUpdateOutcome(List<string> Refused, int NotWritten, string? Failure);

        private WorkloadIsolationResult IsolationResult(bool success, int changed, int unchanged, int failed, string message)
        {
            if (success)
            {
                Log.WriteInfo(kLogCategory, $"Isolation on '{Management.Name}': {message}");
            }
            else
            {
                Log.WriteWarning(kLogCategory, $"Isolation on '{Management.Name}': {message}");
            }
            return new WorkloadIsolationResult(success, changed, unchanged, failed, message);
        }

        /// <summary>
        /// The workloads (not deleted) carrying the label. The PCE filters them by the label; they are checked again here,
        /// so that a workload without the label is never changed.
        /// </summary>
        private async Task<List<JsonObject>> WorkloadsCarrying(RenderedFirewallRequest request, string labelHref)
        {
            Dictionary<string, string> query = new() { { kLabelsQueryParameter, new JsonArray(new JsonArray(labelHref)).ToJsonString() } };
            List<JsonObject> workloads = await ReadCollection(request, orgPath + IllumioWriteDefaults.kWorkloadsPath, query, kWorkloadsDescription);
            return [.. workloads.Where(workload => !IsTrue(workload[kDeletedField])
                && (workload[kLabelsField] as JsonArray ?? []).OfType<JsonObject>().Any(label => Text(label[kHrefField]) == labelHref))];
        }

        /// <summary>
        /// Sets the enforcement mode of the workloads by bulk update and returns the names of the workloads the PCE refused
        /// to change. A failed call stops the update: the workloads of the calls before it stay changed, those of the failed
        /// call and after it are counted as not written.
        /// </summary>
        private async Task<BulkUpdateOutcome> BulkUpdateEnforcementMode(RenderedFirewallRequest request, List<JsonObject> workloads, string mode)
        {
            List<string> refused = [];
            int written = 0;
            foreach (JsonObject[] chunk in workloads.Chunk(kMaxBulkUpdateWorkloads))
            {
                Dictionary<string, string> names = chunk.ToDictionary(workload => ValidWorkloadHref(Text(workload[kHrefField])), WorkloadName, StringComparer.Ordinal);
                JsonArray body = [.. names.Keys.Select(href => (JsonNode)new JsonObject { [kHrefField] = href, [kEnforcementModeField] = mode })];
                RestRequest bulkRequest = new(request.Path, Method.Put);
                bulkRequest.AddStringBody(body.ToJsonString(), ContentType.Json);
                RestResponse response = await SendAuthenticated(bulkRequest);
                if (!response.IsSuccessful)
                {
                    FirewallWriteError error = ClassifyFailure(response, request.Operation);
                    return new BulkUpdateOutcome(refused, workloads.Count - written,
                        $"Setting the enforcement mode of {names.Count.ToString(CultureInfo.InvariantCulture)} workload(s) on '{Management.Name}' " +
                        $"failed ({error.Kind}): {(int)response.StatusCode}.");
                }
                HashSet<string> updated = [.. (ParseJson(response.Content) as JsonArray ?? []).OfType<JsonObject>()
                    .Where(result => Text(result[kStatusField]) == kUpdatedStatus).Select(result => Text(result[kHrefField]))];
                refused.AddRange(names.Where(entry => !updated.Contains(entry.Key)).Select(entry => entry.Value));
                written += chunk.Length;
            }
            return new BulkUpdateOutcome(refused, 0, null);
        }

        private static string WorkloadName(JsonObject workload)
        {
            string name = Text(workload[kNameField]);
            return Shortened(name.Length > 0 ? name : Text(workload[kHrefField]));
        }
    }
}
