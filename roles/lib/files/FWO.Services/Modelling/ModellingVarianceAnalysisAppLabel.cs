using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Data;
using FWO.Data.Labelling;
using FWO.Data.Modelling;
using FWO.Data.Workflow;
using System.Text.Json;

namespace FWO.Services.Modelling
{
    /// <summary>
    /// Variance analysis of the App label of the owner on managements that segment by labels (Guardicore). FWO maintains the
    /// App labels there: the label of the owner (configured key and value format) is assigned to the assets of its app
    /// servers (see <see cref="AppLabelAssets"/>), so that the rules of label-based connections, which name the App label,
    /// can be written. The import shows each asset as a group "asset:&lt;id&gt;" and the label as a group "key: value" with
    /// the addresses of the assets carrying it, by which both are compared.
    /// </summary>
    public partial class ModellingVarianceAnalysis
    {
        // the assets of a management, as the import shows them
        private readonly Dictionary<int, List<LabelAsset>> prodAssets = [];

        /// <summary>Adds the asset an imported group stands for (uid "asset:&lt;id&gt;"), with the addresses of its members.</summary>
        private static void AddAsset(List<LabelAsset> assets, NetworkObject group, ModellingAppRole prodGroup)
        {
            string? assetId = AppLabelAssets.AssetIdOfUid(group.Uid);
            if (assetId != null)
            {
                assets.Add(new LabelAsset(assetId, group.Name, [.. AddressesOf(prodGroup.AppServers).Intervals]));
            }
        }

        /// <summary>
        /// Requests the App label of the owner on a management that segments by labels, while label-based modelling is on and
        /// the owner has an external app id: a missing label is created with the assets of the app servers of the owner (also
        /// without any, so that the rules naming it can be written), a label on other addresses than these assets is changed,
        /// and a label of a former name or format is renamed. The task names the assets of the import; the firewall writer
        /// assigns the label to the assets it finds on the firewall for the app servers of the owner.
        /// </summary>
        private async Task AnalyseAppLabelForRequest(Management mgt)
        {
            string key = userConfig.AppLabelKey?.Trim() ?? "";
            string extAppId = owner.ExtAppId?.Trim() ?? "";
            if (!WritesLabels(mgt) || !userConfig.LabelBasedModelling || key.Length == 0 || extAppId.Length == 0
                || !prodAssets.TryGetValue(mgt.Id, out List<LabelAsset>? assets))
            {
                return;
            }
            List<ModellingAppServer> appServers = await apiConnection.SendQueryAsync<List<ModellingAppServer>>(ModellingQueries.getAppServersForOwner,
                new { appId = owner.Id });
            IpAddressSet appServerAddresses = AddressesOf(appServers.Where(appServer => !appServer.IsDeleted)
                .Select(appServer => new ModellingAppServerWrapper { Content = appServer }));
            List<ModellingAppServerWrapper> assetMembers = AssetMembers(AppLabelAssets.OfApp(assets, appServerAddresses));

            LabelValueFormat valueFormat = new(userConfig.AppLabelValueFormat);
            DynamicIpLabel label = new(key, valueFormat.Value(owner.Name, extAppId));
            ModellingAppRole? prodLabel = FindProdAppLabel(mgt, label, valueFormat, extAppId);
            if (prodLabel == null)
            {
                newAppServers = assetMembers;
                deletedAppServers = [];
                unchangedAppServers = [];
                TaskList.Add(AppLabelTask(label, null, mgt, extAppId));
            }
            else if (LabelMembersChanged(assetMembers, prodLabel) || IsRenamed(prodLabel, label))
            {
                TaskList.Add(AppLabelTask(label, prodLabel, mgt, extAppId));
            }
        }

        /// <summary>The addresses of assets as members of the App label, named by their asset.</summary>
        private static List<ModellingAppServerWrapper> AssetMembers(List<LabelAsset> assets)
        {
            return [.. assets.SelectMany(asset => asset.Addresses.Select(address => AssetMember(asset, address)))];
        }

        /// <summary>An address of an asset as member, with start and end as host addresses (e.g. 10.0.0.1/32).</summary>
        private static ModellingAppServerWrapper AssetMember(LabelAsset asset, IpInterval address)
        {
            string ip = IpAddressSet.Format(address with { End = address.Start });
            string ipEnd = IpAddressSet.Format(address with { Start = address.End });
            return new ModellingAppServerWrapper { Content = new() { Name = asset.Name, Ip = ip, IpEnd = ipEnd } };
        }

        /// <summary>
        /// The existing App label of the owner on a management: the label of its name, else a label of the App key whose value
        /// stands for the external app id of the owner (written with a former name or format), the first by name.
        /// </summary>
        private ModellingAppRole? FindProdAppLabel(Management mgt, DynamicIpLabel label, LabelValueFormat valueFormat, string extAppId)
        {
            List<ModellingAppRole> prodGroups = allProdAppRoles.GetValueOrDefault(mgt.Id) ?? [];
            return prodGroups.FirstOrDefault(group => group.Name == label.Name)
                ?? prodGroups
                    .Where(group => DynamicIpLabel.FromName(group.Name) is DynamicIpLabel existing && existing.Key == label.Key
                        && valueFormat.Matches(existing.Value, extAppId))
                    .OrderBy(group => group.Name, StringComparer.Ordinal)
                    .FirstOrDefault();
        }

        /// <summary>
        /// The task writing the App label of the owner: its assets to keep (new and unchanged) and the addresses to remove;
        /// a label of another name is renamed.
        /// </summary>
        private WfReqTask AppLabelTask(DynamicIpLabel label, ModellingAppRole? prodLabel, Management mgt, string extAppId)
        {
            WfTaskType taskType = prodLabel == null ? WfTaskType.group_create : WfTaskType.group_modify;
            List<WfReqElement> members =
            [
                .. LabelMembers(newAppServers, RequestAction.create, extAppId),
                .. LabelMembers(unchangedAppServers, RequestAction.unchanged, extAppId),
                .. LabelMembers(deletedAppServers, RequestAction.delete, extAppId)
            ];
            Dictionary<string, string> addInfo = new()
            {
                { AdditionalInfoKeys.GrpName, extAppId },
                { AdditionalInfoKeys.GrpType, AppLabelAssets.kGroupType }
            };
            AddLabelInfo(addInfo, label, prodLabel);
            return new()
            {
                Title = userConfig.GetText(prodLabel == null ? "new_app_label" : "update_app_label") + label.Name,
                TaskType = taskType.ToString(),
                RequestAction = taskType == WfTaskType.group_create ? RequestAction.create.ToString() : RequestAction.modify.ToString(),
                ManagementId = mgt.Id,
                OnManagement = mgt,
                Elements = members,
                AdditionalInfo = JsonSerializer.Serialize(addInfo)
            };
        }
    }
}
