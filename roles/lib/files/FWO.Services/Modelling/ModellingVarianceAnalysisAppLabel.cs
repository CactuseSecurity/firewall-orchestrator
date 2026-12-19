using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Data;
using FWO.Data.Labelling;
using FWO.Data.Modelling;
using FWO.Data.Workflow;
using FWO.ExternalSystems.FirewallWrite;
using System.Text.Json;

namespace FWO.Services.Modelling
{
    /// <summary>
    /// Variance analysis of the App label of the owner on managements that segment by labels (Guardicore, Illumio). FWO maintains the
    /// App labels there: the label of the owner (configured key and value format) is assigned to the assets of its app
    /// servers (see <see cref="AppLabelAssets"/>), so that the rules of label-based connections, which name the App label,
    /// can be written. The import shows each asset as a group "asset:&lt;id&gt;" (Illumio: "workload:&lt;id&gt;") and the label as a group "key: value" with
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
        /// assigns the label to the assets it finds on the firewall for the app servers of the owner. The label of a
        /// deactivated owner is deleted instead, see <see cref="AnalyseDeactivatedAppLabel"/>.
        /// </summary>
        /// <param name="mgt">Management to analyse.</param>
        /// <param name="connections">Connections of the owner, whose rules may name its App label.</param>
        private async Task AnalyseAppLabelForRequest(Management mgt, List<ModellingConnection> connections)
        {
            string key = userConfig.AppLabelKey?.Trim() ?? "";
            string extAppId = owner.ExtAppId?.Trim() ?? "";
            if (!AssignsAppLabels(mgt) || !userConfig.LabelBasedModelling || key.Length == 0 || extAppId.Length == 0)
            {
                return;
            }
            LabelValueFormat valueFormat = new(userConfig.AppLabelValueFormat);
            DynamicIpLabel label = new(key, valueFormat.Value(owner.Name, extAppId));
            ModellingAppRole? prodLabel = FindProdAppLabel(mgt, label, valueFormat, extAppId);
            if (!owner.Active)
            {
                AnalyseDeactivatedAppLabel(mgt, prodLabel, extAppId, connections);
                return;
            }
            if (!prodAssets.TryGetValue(mgt.Id, out List<LabelAsset>? assets))
            {
                return;
            }
            List<ModellingAppServer> appServers = await apiConnection.SendQueryAsync<List<ModellingAppServer>>(ModellingQueries.getAppServersForOwner,
                new { appId = owner.Id });
            IpAddressSet appServerAddresses = AddressesOf(appServers.Where(appServer => !appServer.IsDeleted)
                .Select(appServer => new ModellingAppServerWrapper { Content = appServer }));
            List<LabelAsset> appAssets = AppLabelAssets.OfApp(assets, appServerAddresses);
            if (FirewallVendors.HostsHoldOneLabelPerKey(mgt.DeviceType.Id))
            {
                appAssets = WithoutAssetsOfOtherLabels(appAssets, mgt, label, prodLabel);
            }
            List<ModellingAppServerWrapper> assetMembers = AssetMembers(appAssets);

            if (prodLabel == null)
            {
                newAppServers = assetMembers;
                deletedAppServers = [];
                unchangedAppServers = [];
                TaskList.Add(AppLabelTask(label, null, mgt, extAppId));
            }
            else if (LabelMembersChanged(assetMembers, prodLabel, mgt) || IsRenamed(prodLabel, label))
            {
                TaskList.Add(AppLabelTask(label, prodLabel, mgt, extAppId));
            }
        }

        /// <summary>
        /// The assets without those that carry another label of the App key, where a host holds one label per key (Illumio):
        /// such a host keeps the App label of the other app (the firewall writer leaves it, too), so the label of the owner
        /// is not requested for it. A host counts as carrying a label if the import shows all its addresses in the label.
        /// </summary>
        private List<LabelAsset> WithoutAssetsOfOtherLabels(List<LabelAsset> appAssets, Management mgt, DynamicIpLabel label, ModellingAppRole? prodLabel)
        {
            List<IpAddressSet> otherLabels = [.. (allProdAppRoles.GetValueOrDefault(mgt.Id) ?? [])
                .Where(group => group != prodLabel && DynamicIpLabel.FromName(group.Name) is DynamicIpLabel other && other.Key == label.Key && other.Value != label.Value)
                .Select(group => AddressesOf(group.AppServers))];
            return [.. appAssets.Where(asset => asset.Addresses.Count == 0
                || !otherLabels.Exists(addresses => asset.Addresses.TrueForAll(addresses.Contains)))];
        }

        /// <summary>
        /// Requests deleting the existing App label of a deactivated owner, which also takes it from its assets. The label stays
        /// while the owner has connections left (also interfaces, which connections of other owners may use), as their rules
        /// name it; documentation-only connections do not count, their rules are deleted before by the same request. Nothing is requested
        /// while the settings do not let the firewall writer delete objects: the writer would skip the deletion and every run
        /// would request it again. Where the App label scopes the rule set of the app (Illumio), the deletion only takes it from
        /// the hosts and the label stays, so a label no host carries any more is not requested again.
        /// </summary>
        private void AnalyseDeactivatedAppLabel(Management mgt, ModellingAppRole? prodLabel, string extAppId, List<ModellingConnection> connections)
        {
            bool labelInUse = connections.Exists(conn => !conn.IsDocumentationOnly());
            bool keptWithoutHosts = FirewallVendors.AppLabelScopesRuleSets(mgt.DeviceType.Id) && prodLabel?.AppServers.Count == 0;
            if (prodLabel != null && !labelInUse && !keptWithoutHosts && SettingsOf(mgt).FwWriteDeleteObjects)
            {
                DeleteObjectTasksList.Add(AppLabelDeleteTask(prodLabel, mgt, extAppId));
            }
        }

        /// <summary>The task deleting the App label of a deactivated owner.</summary>
        private WfReqTask AppLabelDeleteTask(ModellingAppRole prodLabel, Management mgt, string extAppId)
        {
            List<WfReqElement> elements =
            [
                new() { RequestAction = RequestAction.delete.ToString(), Field = ElemFieldType.source.ToString(), Name = prodLabel.Name, GroupName = extAppId }
            ];
            Dictionary<string, string> addInfo = new()
            {
                { AdditionalInfoKeys.GrpName, extAppId },
                { AdditionalInfoKeys.GrpType, AppLabelAssets.kGroupType },
                { AdditionalInfoKeys.LabelName, prodLabel.Name }
            };
            return new()
            {
                Title = userConfig.GetText("delete_app_label") + prodLabel.Name,
                TaskType = WfTaskType.group_delete.ToString(),
                RequestAction = RequestAction.delete.ToString(),
                ManagementId = mgt.Id,
                OnManagement = mgt,
                Elements = elements,
                AdditionalInfo = JsonSerializer.Serialize(addInfo)
            };
        }

        /// <summary>The addresses of assets as members of the App label, named by their asset.</summary>
        private static List<ModellingAppServerWrapper> AssetMembers(List<LabelAsset> assets)
        {
            return [.. assets.SelectMany(asset => asset.Addresses.Select(address => AssetMember(asset, address)))];
        }

        /// <summary>An address of an asset as member, named by the asset, see <see cref="AddressMember"/>.</summary>
        private static ModellingAppServerWrapper AssetMember(LabelAsset asset, IpInterval address) => AddressMember(asset.Name, address);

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
