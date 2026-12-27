using FWO.Basics;
using FWO.Data;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Labelling;
using FWO.Data.Modelling;

namespace FWO.ExternalSystems.FirewallWrite
{
    /// <summary>
    /// Target of a firewall write: the management with its export credentials, the gateway if the task names one, and the
    /// device specific settings in effect for the most specific of both.
    /// </summary>
    public sealed record FirewallWriteContext
    {
        public required Management Management { get; init; }

        public Device? Gateway { get; init; }

        /// <summary>
        /// Gateways for a split rule or the gateways-in-path setting. An empty list means the gateway of the task.
        /// </summary>
        public List<Device> InstallOnGateways { get; init; } = [];

        /// <summary>Mixed pilot settings require explicit gateway targets regardless of the install-on default.</summary>
        public bool RestrictToGateways { get; init; }

        /// <summary>The gateways a new rule is installed on: <see cref="InstallOnGateways"/>, else the gateway of the task.</summary>
        public List<Device> EffectiveInstallOnGateways => InstallOnGateways.Count > 0 || Gateway == null ? InstallOnGateways : [Gateway];

        public required GlobalDeviceSpecificSettings Settings { get; init; }

        /// <summary>Policy package and first access layer of the gateway from its imported rulebase links.</summary>
        public FirewallGatewayRulebases Rulebases { get; init; } = FirewallGatewayRulebases.None;

        /// <summary>
        /// Time zone in which the management reads times without offset, e.g. the start and end of a Check Point time
        /// object: the device specific setting <c>managementTimeZone</c>, else the installation zone, as the importer
        /// reads them back.
        /// </summary>
        public TimeZoneInfo ManagementZone { get; init; } = TimeZoneInfo.Utc;

        /// <summary>Ticket prefix shown before the ticket id in <c>@@TICKET_ID@@</c>, e.g. FWOT123; empty for the plain number.</summary>
        public string TicketIdPrefix { get; init; } = "";

        /// <summary>
        /// Modelling object type of the group of a group task, as its request task names it (additional info <c>GrpType</c>,
        /// set by the variance analysis); null for other tasks and for groups requested without a type. It tells the label
        /// an app role, app zone or network area is written as and the exclusion of object types from provisioning.
        /// </summary>
        public ModellingTypes.ModObjectType? GroupObjectType { get; init; }

        /// <summary>
        /// Name "key: value" of the label a group task writes (additional info <c>LabelName</c>, set by the variance analysis
        /// for app roles, app zones and network areas in the configured value format), checked to stand for the group of the
        /// task (additional info <c>GrpName</c>); null for other tasks and for tasks requested without it, whose label follows
        /// from the group name.
        /// </summary>
        public string? LabelName { get; init; }

        /// <summary>
        /// Name "key: value" of the existing label a group task renames to <see cref="LabelName"/> (additional info
        /// <c>FormerLabelName</c>), checked to stand for the group of the task as well; null if the label keeps its name.
        /// </summary>
        public string? FormerLabelName { get; init; }

        /// <summary>
        /// Addresses of the app servers of the app whose App label a group task writes (additional info <c>GrpType</c>
        /// <see cref="AppLabelAssets.kGroupType"/>), read from the app servers of the owner of the task: the label is assigned
        /// to the assets with an address among them. Null for other tasks.
        /// </summary>
        public List<IpInterval>? AppLabelAppServers { get; init; }

        /// <summary>
        /// Marker of the modelled connection of a rule task of a vendor that writes labels (additional info <c>ConnMarker</c>,
        /// e.g. "FWOC123"), by which the rules written for the connection are found again; checked to be the configured marker
        /// followed by the connection of the request task, which belongs to an owner of the task. Null for other tasks.
        /// </summary>
        public string? ConnectionMarker { get; init; }

        /// <summary>External app id of the owner of the modelled connection of such a rule task (e.g. "APP-1234"), part of its ruleset.</summary>
        public string? ExtAppId { get; init; }

        /// <summary>Name of the owner of the modelled connection of such a rule task, part of its ruleset (see <see cref="GuardicoreRulesets"/>).</summary>
        public string? AppName { get; init; }

        /// <summary>Whether the modelled connection of such a rule task is a common service, which may get a ruleset of its own.</summary>
        public bool IsCommonService { get; init; }

        /// <summary>
        /// Configured key of the App labels (appLabelKey), by which a rule side of labels is restricted to an app (see
        /// <see cref="FWO.Data.Labelling.AppBoundLabels"/>); null or empty if App labels are not used.
        /// </summary>
        public string? AppLabelKey { get; init; }

        /// <summary>Configured format of the App label values (appLabelValueFormat), by which the App label of the app is recognized.</summary>
        public string? AppLabelValueFormat { get; init; }

        /// <summary>Configured label modelling mode, which the labels of a rule of a modelled connection have to fit.</summary>
        public LabelModellingMode LabelModellingMode { get; init; } = LabelModellingMode.Standard;

        /// <summary>True if the modelled connection of a rule task takes its source over from a used interface of another app.</summary>
        public bool SourceFromInterface { get; init; }

        /// <summary>True if the modelled connection of a rule task takes its destination over from a used interface of another app.</summary>
        public bool DestinationFromInterface { get; init; }

        /// <summary>Layer uid of each existing rule of the task by rule uid, from the imported configuration.</summary>
        public IReadOnlyDictionary<string, string> RuleLayerUids { get; init; } = new Dictionary<string, string>();

        /// <summary>
        /// Returns the context with the gateways of the management a new rule is installed on. Split rules require a list.
        /// </summary>
        /// <exception cref="FirewallWriteException">Thrown for a gateway that does not belong to the management.</exception>
        public FirewallWriteContext WithInstallOnGateways(IReadOnlyList<int>? gatewayIds, bool restrictToGateways = false)
        {
            if (gatewayIds == null || gatewayIds.Count == 0)
            {
                if (restrictToGateways)
                {
                    throw new FirewallWriteException(FirewallWriteErrorKind.InvalidTaskData, "The restricted rule has no install-on gateways.");
                }
                return this;
            }
            List<Device> gateways = [];
            foreach (int gatewayId in gatewayIds.Distinct())
            {
                gateways.Add(Management.Devices.FirstOrDefault(device => device.Id == gatewayId)
                    ?? throw new FirewallWriteException(FirewallWriteErrorKind.InvalidTaskData,
                        $"Gateway {gatewayId} to install the rule on does not belong to management {Management.Id}."));
            }
            return this with { InstallOnGateways = gateways, RestrictToGateways = restrictToGateways };
        }

        public int DeviceTypeId => Management.DeviceType.Id;

        public FirewallVendor Vendor => FirewallVendors.FromDeviceTypeId(DeviceTypeId);

        /// <summary>
        /// Returns the endpoint setting of an operation: the configured value, or the default shipped for the device type.
        /// Empty if neither exists, i.e. the device type does not support the operation.
        /// </summary>
        public string GetEndpoint(FirewallWriteOperation operation)
        {
            string configured = Settings.FwWriteEndpoints.GetValueOrDefault(operation, "");
            return string.IsNullOrWhiteSpace(configured)
                ? FirewallWriteDefaults.GetEndpoint(DeviceTypeId, operation) ?? ""
                : configured;
        }

        /// <summary>Returns the body template of an operation: the configured value, or the default shipped for the device type.</summary>
        public string GetTemplate(FirewallWriteOperation operation)
        {
            string configured = Settings.FwWriteTemplates.GetValueOrDefault(operation, "");
            return string.IsNullOrWhiteSpace(configured)
                ? FirewallWriteDefaults.GetTemplate(DeviceTypeId, operation) ?? ""
                : configured;
        }
    }
}
