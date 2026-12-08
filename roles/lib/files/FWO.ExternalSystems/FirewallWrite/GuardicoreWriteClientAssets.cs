using FWO.Basics;
using FWO.Data.Labelling;
using FWO.Logging;
using RestSharp;
using System.Globalization;
using System.Text.Json.Nodes;

namespace FWO.ExternalSystems.FirewallWrite
{
    /// <summary>
    /// The App labels FWO maintains in Guardicore: the App label of an app is assigned statically to exactly the assets
    /// (agents) with an address among the app servers of the app (see <see cref="AppLabelAssets"/>), which the client reads
    /// from the asset list when the step runs. Deleted assets, which the asset list still holds, are left out, so that the
    /// label does not go to a deleted asset whose address now belongs to another one; switched-off assets are kept, as
    /// they keep their labels. The label is created if it does not exist, renamed from a former value if
    /// the step names one, and holds no IP criteria; its criteria FWO does not manage are written back unchanged.
    /// </summary>
    public partial class GuardicoreWriteClient
    {
        /// <summary>Assigns the App label of a step to exactly the assets of the app servers, unless it already is.</summary>
        private async Task<FirewallStepResult> WriteAppLabel(RenderedFirewallRequest request, List<string> appServerAddresses)
        {
            (string key, string value) = LabelOf(request);
            IpAddressSet appServers = IpAddressSet.Of(GuardicoreLabelCriteria.ParseEntries(appServerAddresses));
            List<string> assetIds = [.. AppLabelAssets.OfApp(await ListAssets(request), appServers).Select(asset => asset.Id)];
            LabelLookup lookup = await FindOrRenameLabel(request, key, value, label => !GuardicoreLabelCriteria.HasExactlyAssets(label, assetIds));
            if (lookup.Failure != null)
            {
                return lookup.Failure;
            }
            if (lookup.Label != null && GuardicoreLabelCriteria.HasExactlyAssets(lookup.Label, assetIds))
            {
                string unchangedNote = lookup.RenameNote.Length > 0 ? lookup.RenameNote : kAlreadyPresentNote;
                return Succeeded(request, $"{unchangedNote} The label is assigned to exactly the {assetIds.Count} assets of the app servers.");
            }
            if (lookup.Label != null && GuardicoreLabelCriteria.HasCompoundCriteria(lookup.Label))
            {
                return CompoundCriteriaFailure(request);
            }
            RestRequest writeRequest = new(GuardicoreWriteDefaults.kLabelsBulkPath, Method.Post);
            if (lookup.Label != null)
            {
                writeRequest.AddQueryParameter(kOverrideParameter, "true");
                writeRequest.AddQueryParameter(kAppendParameter, "false");
            }
            writeRequest.AddStringBody(GuardicoreLabelCriteria.AssetAssignmentJson(key, value, lookup.Label, assetIds), ContentType.Json);
            Log.WriteDebug(kLogCategory, $"{request.Operation}: assigning label '{request.Step.TargetName}' to {assetIds.Count} assets");
            RestResponse response = await SendAuthenticated(writeRequest);
            FirewallStepResult result = ToResult(request, response, IsSuccess(response));
            string assignedNote = $"Assigned to the {assetIds.Count} assets of the app servers.";
            return result.Success ? result with { Message = $"{lookup.RenameNote} {assignedNote} {result.Message}".Trim() } : result;
        }

        /// <summary>
        /// Reads all assets with their addresses, page by page until the total the response names is reached (without a
        /// total until a short page).
        /// </summary>
        private async Task<List<LabelAsset>> ListAssets(RenderedFirewallRequest request)
        {
            List<LabelAsset> assets = [];
            int readCount = 0;
            for (int page = 0; page < kMaxPages; page++)
            {
                RestRequest listRequest = new(GuardicoreWriteDefaults.kAssetsPath, Method.Get);
                listRequest.AddQueryParameter(GuardicoreWriteDefaults.kAssetPageStartParameter, readCount.ToString(CultureInfo.InvariantCulture));
                listRequest.AddQueryParameter(GuardicoreWriteDefaults.kAssetPageSizeParameter, kPageSize.ToString(CultureInfo.InvariantCulture));
                RestResponse response = await SendAuthenticated(listRequest);
                if (!response.IsSuccessful)
                {
                    throw ReadFailure(response, request, "the assets");
                }
                JsonNode? content = ParseJson(response.Content);
                JsonArray objects = content?["objects"] as JsonArray ?? [];
                readCount += objects.Count;
                assets.AddRange(objects.OfType<JsonObject>().Select(ReadAsset).OfType<LabelAsset>());
                if (IsLastPage(objects.Count, readCount, TotalOf(content)))
                {
                    return assets;
                }
            }
            throw new FirewallWriteException(FirewallWriteErrorKind.FirewallError, $"Listing the assets did not end after {kMaxPages} pages.");
        }

        /// <summary>An asset of the asset list with the addresses of its network interfaces; null without id and for a deleted asset.</summary>
        private static LabelAsset? ReadAsset(JsonObject asset)
        {
            string id = GuardicoreLabelCriteria.Text(asset["id"]);
            bool deleted = string.Equals(GuardicoreLabelCriteria.Text(asset["status"]), GuardicoreWriteDefaults.kAssetStatusDeleted, StringComparison.OrdinalIgnoreCase);
            if (id.Length == 0 || deleted)
            {
                return null;
            }
            IEnumerable<string> ips = (asset["nics"] as JsonArray ?? []).OfType<JsonObject>()
                .SelectMany(nic => nic["ip_addresses"] as JsonArray ?? [])
                .Select(GuardicoreLabelCriteria.Text);
            List<IpInterval> addresses = [];
            foreach (string ip in ips)
            {
                if (IpAddressSet.TryParseInterval(ip, out IpInterval address))
                {
                    addresses.Add(address);
                }
            }
            return new LabelAsset(id, GuardicoreLabelCriteria.Text(asset["name"]), addresses);
        }
    }
}
