using System.Collections.Frozen;
using System.Globalization;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Labelling;
using FWO.Data.Modelling;
using FWO.Data.Workflow;

namespace FWO.ExternalSystems.FirewallWrite
{
    /// <summary>
    /// The settings by which the variance analysis names what its tasks write: the connection marker of rule tasks and the
    /// values of the labels of group tasks. The firewall write checks the request task data against them.
    /// </summary>
    /// <param name="ConnectionMarker">Configured marker of modelled connections (modModelledMarker); empty for the default.</param>
    /// <param name="GroupLabelValueFormat">Configured format of the values of app role, app zone and network area labels
    /// (groupLabelValueFormat); empty or invalid for the default.</param>
    /// <param name="AppLabelKey">Configured key of the App labels (appLabelKey), which restricts a rule side of labels to an
    /// app; null or empty if App labels are not used.</param>
    /// <param name="AppLabelValueFormat">Configured format of the App label values (appLabelValueFormat), by which the App
    /// label of the app of a connection is recognized; null or empty for the default.</param>
    /// <param name="LabelModellingMode">Configured label modelling mode (labelModellingMode), which the labels of the rules
    /// of modelled connections have to fit.</param>
    public sealed record ModelledObjectNaming(string? ConnectionMarker, string? GroupLabelValueFormat, string? AppLabelKey = null,
        string? AppLabelValueFormat = null, LabelModellingMode LabelModellingMode = LabelModellingMode.Standard)
    {
        /// <summary>Default marker of modelled connections, as in the default configuration.</summary>
        public const string kDefaultConnectionMarker = "FWOC";

        /// <summary>The configured connection marker, or the default if none is configured.</summary>
        public string EffectiveConnectionMarker => string.IsNullOrWhiteSpace(ConnectionMarker) ? kDefaultConnectionMarker : ConnectionMarker;
    }

    /// <summary>Loads the target of an implementation task.</summary>
    public interface IFirewallWriteDataSource
    {
        /// <summary>Returns management, gateway and the device specific settings in effect for the task's target.</summary>
        /// <exception cref="FirewallWriteException">Thrown if the task has no management or the management or gateway does not exist.</exception>
        Task<FirewallWriteContext> LoadContext(WfImplTask implTask);
    }

    /// <summary>
    /// Loads the target through the API: the management with its export credentials and gateways, and the device
    /// specific settings resolved along Global, device type, management and gateway.
    /// </summary>
    /// <param name="apiConnection">Api connection.</param>
    /// <param name="naming">Configured connection marker and group label value format, by which the variance analysis names the
    /// connections and labels of its tasks; null for the defaults.</param>
    /// <param name="installationZone">Installation time zone, used for managements without own <c>managementTimeZone</c>; null for UTC.</param>
    /// <param name="ticketIdPrefix">Configured ticket prefix shown before the ticket id in <c>@@TICKET_ID@@</c>; null for the plain number.</param>
    public sealed class ApiFirewallWriteDataSource(ApiConnection apiConnection, ModelledObjectNaming? naming = null,
        TimeZoneInfo? installationZone = null, string? ticketIdPrefix = null) : IFirewallWriteDataSource
    {
        private readonly ModelledObjectNaming objectNaming = naming ?? new ModelledObjectNaming(null, null);

        private static readonly FrozenSet<string> kGroupTaskTypes =
            [nameof(WfTaskType.group_create), nameof(WfTaskType.group_modify), nameof(WfTaskType.group_delete)];
        private static readonly FrozenSet<string> kRuleTaskTypes =
            [nameof(WfTaskType.access), nameof(WfTaskType.rule_modify), nameof(WfTaskType.rule_delete)];

        /// <inheritdoc/>
        public async Task<FirewallWriteContext> LoadContext(WfImplTask implTask)
        {
            ArgumentNullException.ThrowIfNull(implTask);

            Device? gatewayTarget = null;
            int managementId;
            if (implTask.DeviceId is > 0)
            {
                List<Device> gateways = await apiConnection.SendQueryAsync<List<Device>>(
                    DeviceQueries.getImplementationTaskGatewayTarget,
                    new { gatewayId = implTask.DeviceId.Value });
                if (gateways.Count != 1 ||
                    !WfImplTaskTargetManagementResolver.TryResolveManagementId(
                        null,
                        implTask,
                        gateways[0],
                        out managementId))
                {
                    throw new FirewallWriteException(
                        FirewallWriteErrorKind.InvalidTaskData,
                        $"Gateway {implTask.DeviceId} of implementation task {implTask.Id} is unavailable or inconsistent.");
                }
                gatewayTarget = gateways[0];
            }
            else if (!WfImplTaskTargetManagementResolver.TryResolveManagementId(
                null,
                implTask,
                null,
                out managementId))
            {
                throw new FirewallWriteException(
                    FirewallWriteErrorKind.InvalidTaskData,
                    $"Implementation task {implTask.Id} has no target management.");
            }

            List<Management> managements = await apiConnection.SendQueryAsync<List<Management>>(
                DeviceQueries.getManagementById,
                new { id = managementId });
            Management management = managements.FirstOrDefault()
                ?? throw new FirewallWriteException(FirewallWriteErrorKind.InvalidTaskData,
                    $"Management {managementId} of implementation task {implTask.Id} not found.");
            Device? gateway = null;
            if (gatewayTarget != null)
            {
                gateway = management.Devices.FirstOrDefault(device => device.Id == implTask.DeviceId)
                    ?? throw new FirewallWriteException(FirewallWriteErrorKind.InvalidTaskData,
                        $"Gateway {implTask.DeviceId} of implementation task {implTask.Id} does not belong to management {management.Id}.");
            }

            DeviceSpecificScopePath path = gateway == null
                ? DeviceSpecificScopePath.ForManagement(management)
                : DeviceSpecificScopePath.ForGateway(management, gateway);
            List<DeviceSpecificScopePath> paths = [path];
            List<GlobalDeviceSpecificSettings> settings = await new DeviceSpecificSettingsManager(apiConnection).LoadEffectiveSettingsAsync(paths);
            FirewallGatewayRulebases rulebases = gateway == null ? FirewallGatewayRulebases.None : await LoadRulebases(gateway);
            Dictionary<string, string> ruleLayerUids = await LoadRuleLayers(implTask, management);
            WfReqTask? requestTask = await LoadRequestTaskInfo(implTask);
            ModelledConnectionInfo connectionInfo = await LoadModelledConnection(implTask, requestTask, management);
            GuardicoreRulesetApp? app = connectionInfo.App;
            bool isGroupTask = kGroupTaskTypes.Contains(implTask.TaskType);
            AppLabelTarget? appLabel = isGroupTask && requestTask != null && IsAppLabelTask(requestTask) ? await LoadAppLabelTarget(implTask, requestTask) : null;
            (string? labelName, string? formerLabelName) = LabelNames(implTask, requestTask, isGroupTask, appLabel);
            return new FirewallWriteContext
            {
                Management = management,
                Gateway = gateway,
                Settings = settings[0],
                Rulebases = rulebases,
                ManagementZone = FwoTime.Resolve(settings[0].ManagementTimeZone, installationZone ?? TimeZoneInfo.Utc),
                TicketIdPrefix = TicketIdFormat.NormalizePrefix(ticketIdPrefix),
                RuleLayerUids = ruleLayerUids,
                GroupObjectType = isGroupTask && appLabel == null
                    ? DynamicIpLabel.ParseObjectType(requestTask?.GetAddInfoValue(AdditionalInfoKeys.GrpType))
                    : null,
                AppLabelAppServers = appLabel?.AppServers,
                LabelName = labelName,
                FormerLabelName = formerLabelName,
                ConnectionMarker = connectionInfo.Marker,
                ExtAppId = NonBlank(appLabel?.ExtAppId ?? app?.ExtAppId),
                AppName = NonBlank(appLabel?.AppName ?? app?.Name),
                IsCommonService = app?.IsCommonService ?? false,
                AppLabelKey = objectNaming.AppLabelKey,
                AppLabelValueFormat = objectNaming.AppLabelValueFormat,
                LabelModellingMode = objectNaming.LabelModellingMode,
                SourceFromInterface = connectionInfo.SourceFromInterface,
                DestinationFromInterface = connectionInfo.DestinationFromInterface
            };
        }

        /// <summary>
        /// Loads the additional info of the request task of a group or rule task: the modelling object type of a group
        /// (<c>GrpType</c>) and the label it is written as (<c>LabelName</c>, <c>FormerLabelName</c>), and the marker and app of the modelled connection of a rule (<c>ConnMarker</c>, <c>ExtAppId</c>);
        /// null for other tasks and tasks without request task.
        /// </summary>
        private async Task<WfReqTask?> LoadRequestTaskInfo(WfImplTask implTask)
        {
            if ((!kGroupTaskTypes.Contains(implTask.TaskType) && !kRuleTaskTypes.Contains(implTask.TaskType)) || implTask.ReqTaskId <= 0)
            {
                return null;
            }
            List<WfReqTask> requestTasks = await apiConnection.SendQueryAsync<List<WfReqTask>>(RequestQueries.getRequestTaskAdditionalInfo,
                new { id = implTask.ReqTaskId });
            return requestTasks.FirstOrDefault();
        }

        /// <summary>
        /// Loads the modelled connection of a rule task of a management that writes label rules, whose writer finds, replaces and
        /// deletes the rules of the connection by its marker: the marker of the request task (<c>ConnMarker</c>) and the
        /// owner of the connection (name and external app id) and whether it is a common service, which name the ruleset of
        /// its rules (see <see cref="GuardicoreRulesets"/>). The request task data can be changed by
        /// several roles, so the marker has to be exactly the configured marker followed by the connection of the request task
        /// (<c>ConnId</c>), and the connection has to belong to an owner of the request task. Other tasks and tasks without
        /// marker have none. The sides the connection takes over from a used interface are read from the stored interface.
        /// </summary>
        /// <exception cref="FirewallWriteException">Thrown if the marker names another connection or the connection does not
        /// exist or belongs to none of the owners of the request task.</exception>
        private async Task<ModelledConnectionInfo> LoadModelledConnection(WfImplTask implTask, WfReqTask? requestTask, Management management)
        {
            string? marker = NonBlank(requestTask?.GetAddInfoValue(AdditionalInfoKeys.ConnMarker));
            if (requestTask == null || marker == null || !kRuleTaskTypes.Contains(implTask.TaskType) || !FirewallVendors.WritesLabelRules(management.DeviceType.Id))
            {
                return new(null, null, false, false);
            }
            string connectionIdText = NonBlank(requestTask.GetAddInfoValue(AdditionalInfoKeys.ConnId)) ?? "";
            string expectedMarker = $"{objectNaming.EffectiveConnectionMarker}{connectionIdText}".Trim();
            if (!int.TryParse(connectionIdText, NumberStyles.None, CultureInfo.InvariantCulture, out int connectionId)
                || !string.Equals(marker, expectedMarker, StringComparison.Ordinal))
            {
                throw new FirewallWriteException(FirewallWriteErrorKind.InvalidTaskData,
                    $"Implementation task {implTask.Id}: the connection marker of its request task is not the configured marker of its connection '{connectionIdText}'.");
            }
            List<ModellingConnection> connections = await apiConnection.SendQueryAsync<List<ModellingConnection>>(ModellingQueries.getConnectionById,
                new { id = connectionId });
            ModellingConnection connection = connections.FirstOrDefault()
                ?? throw new FirewallWriteException(FirewallWriteErrorKind.InvalidTaskData,
                    $"Implementation task {implTask.Id}: the connection {connectionId} of its request task does not exist.");
            if (connection.AppId is not int appId || !requestTask.Owners.Exists(owner => owner.Owner.Id == appId))
            {
                throw new FirewallWriteException(FirewallWriteErrorKind.InvalidTaskData,
                    $"Implementation task {implTask.Id}: the connection {connectionId} belongs to none of the owners of its request task.");
            }
            GuardicoreRulesetApp app = new(connection.App.Name, connection.App.ExtAppId, connection.IsCommonService);
            (bool sourceFromInterface, bool destinationFromInterface) = await LoadInterfaceSides(connection);
            return new(marker, app, sourceFromInterface, destinationFromInterface);
        }

        /// <summary>The sides a connection takes over from its used interface: those the interface fills; none without interface.</summary>
        private async Task<(bool Source, bool Destination)> LoadInterfaceSides(ModellingConnection connection)
        {
            if (connection.UsedInterfaceId == null)
            {
                return (false, false);
            }
            List<ModellingConnection> interfaces = await apiConnection.SendQueryAsync<List<ModellingConnection>>(ModellingQueries.getConnectionById,
                new { id = connection.UsedInterfaceId });
            ModellingConnection? usedInterface = interfaces.FirstOrDefault();
            return usedInterface == null ? (false, false) : (usedInterface.SourceFilledOrLabelled(), usedInterface.DestinationFilledOrLabelled());
        }

        /// <summary>The modelled connection of a rule task: its marker, its app and the sides it takes over from a used interface.</summary>
        private sealed record ModelledConnectionInfo(string? Marker, GuardicoreRulesetApp? App, bool SourceFromInterface, bool DestinationFromInterface);

        /// <summary>
        /// The label a task writes and the label it renames: those of the App label of an app, else those of the group of a
        /// group task (see <see cref="GroupLabelNames"/>); none for other tasks.
        /// </summary>
        private (string? LabelName, string? FormerLabelName) LabelNames(WfImplTask implTask, WfReqTask? requestTask, bool isGroupTask, AppLabelTarget? appLabel)
        {
            if (appLabel != null)
            {
                return (appLabel.LabelName, appLabel.FormerLabelName);
            }
            return isGroupTask ? GroupLabelNames(implTask, requestTask) : (null, null);
        }

        /// <summary>
        /// The label a group task writes (<c>LabelName</c>) and the label it renames (<c>FormerLabelName</c>). The request task
        /// data can be changed by several roles, so both have to stand for the group of the task (<c>GrpName</c>, the id
        /// string of the app role, app zone or network area) by the configured group label value format (see
        /// <see cref="LabelValueFormat.Matches"/>), as the variance analysis finds them; else a task could rename or rewrite
        /// the label of another group.
        /// </summary>
        /// <exception cref="FirewallWriteException">Thrown if a named label does not stand for the group of the task.</exception>
        private (string? LabelName, string? FormerLabelName) GroupLabelNames(WfImplTask implTask, WfReqTask? requestTask)
        {
            string? labelName = NonBlank(requestTask?.GetAddInfoValue(AdditionalInfoKeys.LabelName));
            string? formerLabelName = NonBlank(requestTask?.GetAddInfoValue(AdditionalInfoKeys.FormerLabelName));
            string groupId = NonBlank(requestTask?.GetAddInfoValue(AdditionalInfoKeys.GrpName)) ?? "";
            LabelValueFormat format = new(objectNaming.GroupLabelValueFormat);
            List<string?> names = [labelName, formerLabelName];
            foreach (string name in names.OfType<string>())
            {
                if (DynamicIpLabel.FromName(name) is not DynamicIpLabel label || !format.Matches(label.Value, groupId))
                {
                    throw new FirewallWriteException(FirewallWriteErrorKind.InvalidTaskData,
                        $"Implementation task {implTask.Id}: the label '{name}' of its request task does not stand for its group '{groupId}'.");
                }
            }
            return (labelName, formerLabelName);
        }

        private static string? NonBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

        /// <summary>The App label a group task writes, see <see cref="LoadAppLabelTarget"/>.</summary>
        /// <param name="LabelName">Name "key: value" of the label.</param>
        /// <param name="FormerLabelName">Name of the existing label of the app to rename, null if it keeps its name.</param>
        /// <param name="ExtAppId">External app id of the app.</param>
        /// <param name="AppName">Name of the app.</param>
        /// <param name="AppServers">Addresses of the app servers of the app that are not deleted.</param>
        private sealed record AppLabelTarget(string LabelName, string? FormerLabelName, string ExtAppId, string AppName, List<IpInterval> AppServers);

        /// <summary>Whether the request task writes the App label of an app (<c>GrpType</c> <see cref="AppLabelAssets.kGroupType"/>).</summary>
        private static bool IsAppLabelTask(WfReqTask requestTask) =>
            string.Equals(NonBlank(requestTask.GetAddInfoValue(AdditionalInfoKeys.GrpType)), AppLabelAssets.kGroupType, StringComparison.Ordinal);

        /// <summary>
        /// Loads the App label a group task writes. The request task data can be changed by several roles, so the app
        /// (<c>GrpName</c>, its external app id) has to be an owner of the request task, and the label and the label to rename
        /// (<c>LabelName</c>, <c>FormerLabelName</c>) have to be of the configured App key with a value standing for that app.
        /// The assets the label is assigned to follow from the app servers of the owner as stored, not from the request. Only
        /// the App label of a deactivated app is deleted, as the rules of an active app name it.
        /// </summary>
        /// <exception cref="FirewallWriteException">Thrown if no App key is configured, the app is no owner of the request task,
        /// a label does not stand for the App label of the app, or the App label of an active app is to be deleted.</exception>
        private async Task<AppLabelTarget> LoadAppLabelTarget(WfImplTask implTask, WfReqTask requestTask)
        {
            string key = objectNaming.AppLabelKey?.Trim() ?? "";
            string extAppId = NonBlank(requestTask.GetAddInfoValue(AdditionalInfoKeys.GrpName)) ?? "";
            FwoOwner? owner = requestTask.Owners.Select(taskOwner => taskOwner.Owner)
                .FirstOrDefault(taskOwner => extAppId.Length > 0 && string.Equals(taskOwner.ExtAppId?.Trim(), extAppId, StringComparison.Ordinal));
            if (key.Length == 0 || owner == null)
            {
                throw new FirewallWriteException(FirewallWriteErrorKind.InvalidTaskData,
                    $"Implementation task {implTask.Id}: the App label of '{extAppId}' is no App label of an owner of its request task, or no App label key is configured.");
            }
            if (owner.Active && implTask.TaskType == nameof(WfTaskType.group_delete))
            {
                throw new FirewallWriteException(FirewallWriteErrorKind.InvalidTaskData,
                    $"Implementation task {implTask.Id}: the App label of '{extAppId}' is not deleted, as the app is active.");
            }
            // a missing label name is no label and fails the check
            string labelName = NonBlank(requestTask.GetAddInfoValue(AdditionalInfoKeys.LabelName)) ?? "";
            string? formerLabelName = NonBlank(requestTask.GetAddInfoValue(AdditionalInfoKeys.FormerLabelName));
            LabelValueFormat format = new(objectNaming.AppLabelValueFormat);
            List<string?> names = [labelName, formerLabelName];
            foreach (string name in names.OfType<string>())
            {
                if (DynamicIpLabel.FromName(name) is not DynamicIpLabel label || label.Key != key || !format.Matches(label.Value, extAppId))
                {
                    throw new FirewallWriteException(FirewallWriteErrorKind.InvalidTaskData,
                        $"Implementation task {implTask.Id}: the label '{name}' of its request task is not the App label of '{extAppId}'.");
                }
            }
            List<ModellingAppServer> appServers = await apiConnection.SendQueryAsync<List<ModellingAppServer>>(ModellingQueries.getAppServersForOwner,
                new { appId = owner.Id });
            List<IpInterval> addresses = [];
            foreach (ModellingAppServer appServer in appServers.Where(appServer => !appServer.IsDeleted))
            {
                if (IpAddressSet.TryParseInterval(appServer.Ip, appServer.IpEnd, out IpInterval address))
                {
                    addresses.Add(address);
                }
            }
            return new AppLabelTarget(labelName, formerLabelName, extAppId, owner.Name, addresses);
        }

        /// <summary>
        /// Loads the layers of the existing rules a rule_modify or rule_delete task names from the imported configuration,
        /// only for vendors that address rules in their layer; other tasks name no existing rule.
        /// </summary>
        private async Task<Dictionary<string, string>> LoadRuleLayers(WfImplTask implTask, Management management)
        {
            FirewallVendor vendor = FirewallVendors.FromDeviceTypeId(management.DeviceType.Id);
            if (!WfTaskBase.IsRuleChangeOrDelete(implTask.TaskType) || vendor == FirewallVendor.Unsupported || !FirewallVendorProfile.For(vendor).AddressesRulesInImportedLayer)
            {
                return [];
            }
            int managementId = management.Id;
            List<string> ruleUids = implTask.GetRuleUids();
            if (ruleUids.Count == 0)
            {
                return [];
            }
            // one query per root field: the api connection returns the first root field of a response only
            List<Rule> rules = await apiConnection.SendQueryAsync<List<Rule>>(RuleQueries.getRuleLayers,
                new { managementId, ruleUids, ruleLimit = FirewallRuleLayers.kMaxRules + 1 });
            List<RulebaseLink> sectionLinks = await apiConnection.SendQueryAsync<List<RulebaseLink>>(RuleQueries.getSectionLinks,
                new { managementId, linkLimit = FirewallRuleLayers.kMaxSectionLinks + 1 });
            return FirewallRuleLayers.Resolve(new FirewallRuleLayerQueryResult { Rules = rules, SectionLinks = sectionLinks });
        }

        /// <summary>
        /// Loads the package name and the current rulebase links of the gateway; the management query leaves both out. The
        /// package name is copied to the gateway, where it takes precedence over the package derived from the links.
        /// </summary>
        private async Task<FirewallGatewayRulebases> LoadRulebases(Device gateway)
        {
            List<Device> devices = await apiConnection.SendQueryAsync<List<Device>>(DeviceQueries.getGatewayRulebaseLinks, new { gwId = gateway.Id });
            Device? linked = devices.FirstOrDefault();
            if (linked == null)
            {
                return FirewallGatewayRulebases.None;
            }
            gateway.Package = linked.Package;
            return FirewallGatewayRulebases.FromLinks(linked.RulebaseLinks);
        }
    }
}
