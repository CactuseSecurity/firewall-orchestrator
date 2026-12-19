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
    /// <c>full</c> (they enforce the whole policy, so only the flows of rules pass), or back <c>visibility_only</c>. The
    /// modes are set by bulk update in calls of at most <see cref="kMaxBulkUpdateWorkloads"/> workloads. Workloads have no
    /// draft: the change applies at once. Only workloads carrying the label itself change; a workload the PCE refuses to
    /// change (e.g. an unmanaged one) is named in the result.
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
            string mode = isolate ? kIsolatedMode : kVisibilityOnlyMode;
            RenderedFirewallRequest request = new()
            {
                Step = new FirewallWriteStep(FirewallWriteOperation.LabelWrite) { TargetName = $"enforcement mode {mode} of '{appLabel.Name}'" },
                Method = "PUT",
                Path = orgPath + IllumioWriteDefaults.kWorkloadsPath + kBulkUpdatePath
            };
            string? labelHref = await FindLabelHref(request, appLabel);
            if (labelHref == null)
            {
                return IsolationResult(false, 0, 0, [], $"The PCE has no label '{Shortened(appLabel.Name)}', so no workload carries it.");
            }
            List<JsonObject> carriers = await WorkloadsCarrying(request, labelHref);
            List<JsonObject> toChange = [.. carriers.Where(workload => Text(workload[kEnforcementModeField]) != mode)];
            List<string> refused = await BulkUpdateEnforcementMode(request, toChange, mode);
            int changed = toChange.Count - refused.Count;
            string message = $"{changed} workload(s) of '{Shortened(appLabel.Name)}' set to {mode}, {carriers.Count - toChange.Count} already in it." +
                (refused.Count > 0 ? $" The PCE refused {refused.Count}: {string.Join(", ", refused.Take(kMaxNamesInMessage))}." : "");
            return IsolationResult(refused.Count == 0, changed, carriers.Count - toChange.Count, refused, message);
        }

        private WorkloadIsolationResult IsolationResult(bool success, int changed, int unchanged, List<string> refused, string message)
        {
            if (success)
            {
                Log.WriteInfo(kLogCategory, $"Isolation on '{Management.Name}': {message}");
            }
            else
            {
                Log.WriteWarning(kLogCategory, $"Isolation on '{Management.Name}': {message}");
            }
            return new WorkloadIsolationResult(success, changed, unchanged, refused.Count, message);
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
        /// to change. A failed call fails the whole isolation.
        /// </summary>
        /// <exception cref="FirewallWriteException">Thrown if a bulk update call fails.</exception>
        private async Task<List<string>> BulkUpdateEnforcementMode(RenderedFirewallRequest request, List<JsonObject> workloads, string mode)
        {
            List<string> refused = [];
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
                    throw new FirewallWriteException(error, $"Setting the enforcement mode of {names.Count.ToString(CultureInfo.InvariantCulture)} workload(s) " +
                        $"on '{Management.Name}' failed ({error.Kind}): {(int)response.StatusCode}");
                }
                HashSet<string> updated = [.. (ParseJson(response.Content) as JsonArray ?? []).OfType<JsonObject>()
                    .Where(result => Text(result[kStatusField]) == kUpdatedStatus).Select(result => Text(result[kHrefField]))];
                refused.AddRange(names.Where(entry => !updated.Contains(entry.Key)).Select(entry => entry.Value));
            }
            return refused;
        }

        private static string WorkloadName(JsonObject workload)
        {
            string name = Text(workload[kNameField]);
            return Shortened(name.Length > 0 ? name : Text(workload[kHrefField]));
        }
    }
}
