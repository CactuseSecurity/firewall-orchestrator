using FWO.Data.Modelling;

namespace FWO.Data.DeviceSpecificSettings;

/// <summary>Effective device specific setting values, initialized with their compiled defaults.</summary>
public class GlobalDeviceSpecificSettings
{
    public const int kDefaultRequestResponseTimeout = 300;
    public const int kDefaultRequestMaxAttempts = 3;
    public const int kDefaultRequestCyclesBetweenAttempts = 5;

    public DeviceSpecificSettingsScope Scope { get; set; } = new();

    public ProvisioningInstallOn InstallOn { get; set; } = ProvisioningInstallOn.Any;

    public ProvisioningPositioningAlgorithm PositioningAlgorithm { get; set; } = ProvisioningPositioningAlgorithm.DefaultEndOfRulebase;

    public string CheckPointLayerGuardSectionNameTemplate { get; set; } = CheckPointLayerGuardSettingDefaults.kSectionNameTemplate;

    /// <summary>Format of the ruleset of the rules of a connection, e.g. "{name} ({id})"; see <see cref="RulesetNameFormats"/>.</summary>
    public string RulesetNameFormat { get; set; } = RulesetNameFormats.kDefault;

    /// <summary>Format of the ruleset of the rules of a common service, e.g. "ComSvc {id}"; see <see cref="RulesetNameFormats"/>.</summary>
    public string CommonServiceRulesetNameFormat { get; set; } = RulesetNameFormats.kDefaultCommonService;
    public Dictionary<string, string> CheckPointLayerGuardZoneNameReplacements { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public ProvisioningLoggingMode RuleLoggingOverride { get; set; } = ProvisioningLoggingMode.Log;

    /// <summary>
    /// Whether new rules (access tasks) are written to the firewall disabled, e.g. in a pilot phase; a person enables them
    /// on the firewall. While this is set, changes of existing rules keep their enabled state. A vendor whose rules cannot be created disabled
    /// gets no new rule while this is set. Where new rules are implemented by hand or handed to an external ticket system,
    /// the request task gets a comment asking to create the rule disabled.
    /// </summary>
    public bool ProvisionNewRulesDisabled { get; set; } = false;

    public ProvisioningObjectCreationMode ServiceObjectCreation { get; set; } = ProvisioningObjectCreationMode.Supermanager;

    public ProvisioningObjectCreationMode AddressObjectCreation { get; set; } = ProvisioningObjectCreationMode.Supermanager;

    public ProvisioningObjectCreationMode TimeObjectCreation { get; set; } = ProvisioningObjectCreationMode.Supermanager;

    public ProvisioningObjectCreationMode LabelCreation { get; set; } = ProvisioningObjectCreationMode.Supermanager;

    public ProvisioningRuleType RuleType { get; set; } = ProvisioningRuleType.AlwaysAccess;

    public bool CommonServiceSeparation { get; set; } = false;

    public string RuleZoneFromOverride { get; set; } = "ANY";

    public string RuleZoneToOverride { get; set; } = "ANY";

    public ProvisioningImplementationMode ImplementationMode { get; set; } = ProvisioningImplementationMode.Automatic;

    public ProvisioningRuleImplementationMode ImplementationModeForRules { get; set; } = ProvisioningRuleImplementationMode.Automatic;

    /// <summary>
    /// Implementation mode for new rules (access tasks); undefined (the default) follows <see cref="ImplementationModeForRules"/>,
    /// see <see cref="GetRuleImplementationMode"/>.
    /// </summary>
    public ProvisioningNewRuleImplementationMode ImplementationModeForNewRules { get; set; } = ProvisioningNewRuleImplementationMode.Undefined;

    /// <summary>External ticket system to hand tasks to in the external ticket system mode; undefined unless set.</summary>
    public ExternalTicketSystemKind RerouteToExternalTicketSystem { get; set; } = ExternalTicketSystemKind.Undefined;

    /// <summary>Base URL of the Tufin SecureChange API; empty while undefined.</summary>
    public string ScUrl { get; set; } = "";

    /// <summary>ID of the credential used to log into Tufin SecureChange; null while undefined.</summary>
    public int? ScCredential { get; set; }

    /// <summary>Whether the Tufin SecureChange user ID of the requester is looked up and set as requester of the ticket.</summary>
    public bool ScLookupRequesterId { get; set; } = false;

    /// <summary>Seconds a call to the external ticket system or the firewall may take before it fails.</summary>
    public int RequestResponseTimeout { get; set; } = kDefaultRequestResponseTimeout;

    /// <summary>How often an external request is sent before it is rejected, if its errors may pass.</summary>
    public int RequestMaxAttempts { get; set; } = kDefaultRequestMaxAttempts;

    /// <summary>Job cycles to wait before the next attempt, multiplied by the number of attempts so far.</summary>
    public int RequestCyclesBetweenAttempts { get; set; } = kDefaultRequestCyclesBetweenAttempts;

    public List<string> SecurityProfiles { get; set; } = [];

    public string OwnerIdCustomFieldName { get; set; } = "OwnerId";

    public string ChangeIdCustomFieldName { get; set; } = "ChangeId";

    /// <summary>
    /// Host running the importer for the import. Empty by default: the importer running the import uses
    /// its own host name, so the default does not depend on which FWO host resolves the settings.
    /// </summary>
    public string ImporterHostName { get; set; } = "";

    /// <summary>Empty means that the importer uses the installation zone.</summary>
    public string ManagementTimeZone { get; set; } = "";

    /// <summary>
    /// Whether the importer also offers the SHA-1 SSH key exchange diffie-hellman-group14-sha1, which current
    /// OpenSSH disables. Off by default; only for devices that offer nothing better (Cisco ASA).
    /// </summary>
    public bool SshLegacyKeyExchange { get; set; } = false;

    /// <summary>
    /// Whether the implementation tasks of a request task are created automatically once the request task is
    /// approved. When false, a planner creates them. Applies to every task type; rule tasks additionally need
    /// <see cref="AutoPlanImplementationForRules"/>.
    /// </summary>
    public bool AutoPlanImplementation { get; set; } = true;

    /// <summary>
    /// Whether the implementation tasks of rule tasks (access, rule_modify, rule_delete) are created automatically.
    /// Only effective together with <see cref="AutoPlanImplementation"/>; when false, a planner creates them.
    /// </summary>
    public bool AutoPlanImplementationForRules { get; set; } = false;

    /// <summary>
    /// Whether the planning of a request task is completed automatically: when the action "Create implementation tasks"
    /// has created implementation tasks on targets that all have this setting, it promotes the request task to the end of
    /// an active planning phase, so that nobody has to plan it.
    /// </summary>
    public bool AutoCompletePlanning { get; set; } = false;

    /// <summary>
    /// Whether the management or gateway is left out of all workflows: it is offered in no device or management selection
    /// of a request task, dropped from path analysis results and gets no implementation task, no rerouting to an external
    /// ticket system and no request of the modelling. It is still imported and shown in reports and compliance; tasks of
    /// open tickets stay as they are.
    /// </summary>
    public bool IgnoreInWorkflows { get; set; } = false;

    /// <summary>
    /// Returns whether the implementation tasks of a kind of task are created automatically: rule tasks need both auto
    /// plan settings, every other task type <see cref="AutoPlanImplementation"/>.
    /// </summary>
    /// <param name="isRuleTask">True for access, rule_modify and rule_delete tasks.</param>
    public bool IsAutoPlanned(bool isRuleTask)
    {
        return AutoPlanImplementation && (!isRuleTask || AutoPlanImplementationForRules);
    }

    /// <summary>
    /// Returns the implementation mode of a kind of task: <see cref="ImplementationModeForRules"/> for rule
    /// tasks, <see cref="ImplementationMode"/> for objects. Each setting stands alone, there is no fallback between
    /// them. Undefined counts as Automatic, the compiled default.
    /// </summary>
    /// <param name="isRuleTask">True for access, rule_modify and rule_delete tasks.</param>
    public ProvisioningImplementationMode GetImplementationMode(bool isRuleTask)
    {
        if (!isRuleTask)
        {
            return ImplementationMode == ProvisioningImplementationMode.Undefined ? ProvisioningImplementationMode.Automatic : ImplementationMode;
        }
        return ImplementationModeForRules switch
        {
            ProvisioningRuleImplementationMode.Manual => ProvisioningImplementationMode.Manual,
            ProvisioningRuleImplementationMode.RerouteToExternalTicketSystem => ProvisioningImplementationMode.RerouteToExternalTicketSystem,
            _ => ProvisioningImplementationMode.Automatic
        };
    }

    /// <summary>
    /// Returns the implementation mode of a rule task: <see cref="ImplementationModeForNewRules"/> for a new rule
    /// (access task) if it is set, otherwise the mode for rules. An external ticket system takes
    /// over whole managements, so while the mode for rules is external ticket system, new rules are handed to it as well.
    /// </summary>
    /// <param name="isNewRule">True for access tasks, false for rule_modify and rule_delete tasks.</param>
    public ProvisioningImplementationMode GetRuleImplementationMode(bool isNewRule)
    {
        ProvisioningImplementationMode rulesMode = GetImplementationMode(true);
        if (!isNewRule || rulesMode == ProvisioningImplementationMode.RerouteToExternalTicketSystem)
        {
            return rulesMode;
        }
        return ImplementationModeForNewRules switch
        {
            ProvisioningNewRuleImplementationMode.Automatic => ProvisioningImplementationMode.Automatic,
            ProvisioningNewRuleImplementationMode.Manual => ProvisioningImplementationMode.Manual,
            _ => rulesMode
        };
    }

    /// <summary>
    /// Returns whether a kind of task is handed to an external ticket system, i.e. its implementation mode is
    /// external ticket system. Whether such a system is selected tells <see cref="RerouteToExternalTicketSystem"/>.
    /// </summary>
    /// <param name="isRuleTask">True for access, rule_modify and rule_delete tasks.</param>
    public bool UsesExternalTicketSystem(bool isRuleTask)
    {
        return GetImplementationMode(isRuleTask) == ProvisioningImplementationMode.RerouteToExternalTicketSystem;
    }

    public bool ModellingCreateAppZones { get; set; } = true;

    public bool ModellingImplementNetworkAreaObjects { get; set; } = false;

    public bool ModellingDynIpLabelsVisibleAsGroups { get; set; } = true;

    public ProvisioningConnectionIdField ModellingConnectionIdField { get; set; } = ProvisioningConnectionIdField.Name;

    public string ModellingConnectionIdTemplate { get; set; } = "FWOC{ID}";

    /// <summary>
    /// Whether the variance analysis requests the services of a service group directly instead of the group. Managements
    /// that write labels always get the services, whatever the value.
    /// </summary>
    public bool ResolveServiceGroups { get; set; } = true;

    /// <summary>
    /// Whether the modellers of an app may isolate it on a management that enforces its policy on the workloads, see
    /// <see cref="DeviceSpecificSettingKeys.OwnerIsolation"/>. Off by default.
    /// </summary>
    public bool OwnerIsolation { get; set; } = false;

    /// <summary>
    /// Whether the management is a test management from which admins may remove the objects FWO wrote (danger zone).
    /// Set per management only.
    /// </summary>
    public bool TestManagementResetAllowed { get; set; } = false;

    public string Templates { get; set; } = "{}";

    /// <summary>
    /// The modelling object types that can be excluded from the variance analysis and from provisioning: the groups the
    /// variance analysis requests. App servers, networks and services are members of these groups and cannot be excluded.
    /// </summary>
    public static readonly IReadOnlyList<ModellingTypes.ModObjectType> ExcludableObjectTypes =
    [
        ModellingTypes.ModObjectType.AppRole,
        ModellingTypes.ModObjectType.AppZone,
        ModellingTypes.ModObjectType.NetworkArea,
        ModellingTypes.ModObjectType.ServiceGroup
    ];

    /// <summary>
    /// Names of the modelling object types (<see cref="ExcludableObjectTypes"/>) left out of the variance analysis and of
    /// provisioning, e.g. AppRole and NetworkArea; empty by default.
    /// </summary>
    public List<string> ProvisioningExcludedObjectTypes { get; set; } = [];

    /// <summary>
    /// Whether objects of a modelling object type are left out of the variance analysis and of provisioning; never for a
    /// type that cannot be excluded, even if it is listed.
    /// </summary>
    public bool IsExcludedFromProvisioning(ModellingTypes.ModObjectType objectType)
    {
        string typeName = objectType.ToString();
        return ExcludableObjectTypes.Contains(objectType)
            && ProvisioningExcludedObjectTypes.Exists(entry => string.Equals(entry.Trim(), typeName, StringComparison.Ordinal));
    }

    /// <summary>Whether the server certificate of the firewall management is checked when writing to the firewall.</summary>
    public bool FwWriteCheckCertificates { get; set; } = true;

    /// <summary>Whether the policy is installed on the gateway after a firewall write.</summary>
    public bool FwWriteInstallPolicy { get; set; } = false;

    /// <summary>Whether objects, services and groups are deleted on the firewall; rules are always deleted when a task says so.</summary>
    public bool FwWriteDeleteObjects { get; set; } = false;

    /// <summary>Endpoint overrides ("METHOD path") per firewall write operation; a missing or empty entry uses the shipped default.</summary>
    public Dictionary<FirewallWriteOperation, string> FwWriteEndpoints { get; set; } = [];

    /// <summary>Body template overrides per firewall write operation; a missing or empty entry uses the shipped default.</summary>
    public Dictionary<FirewallWriteOperation, string> FwWriteTemplates { get; set; } = [];

    /// <summary>
    /// Tufin SecureChange ticket template overrides per task type; a missing task type or an empty part uses the shipped default.
    /// </summary>
    public Dictionary<SCTaskType, ExternalTicketTemplate> SecureChangeTemplates { get; set; } = [];

    /// <summary>Creates global settings.</summary>
    public GlobalDeviceSpecificSettings() => Scope.ScopeType = DeviceSpecificScopeType.Global;
}

/// <summary>Effective settings for a device type, including inherited global values.</summary>
public class DeviceTypeDeviceSpecificSettings : GlobalDeviceSpecificSettings
{
    /// <summary>Creates device-type settings.</summary>
    public DeviceTypeDeviceSpecificSettings() => Scope.ScopeType = DeviceSpecificScopeType.DeviceType;
}

/// <summary>Effective settings for a management.</summary>
public class ManagementDeviceSpecificSettings : DeviceTypeDeviceSpecificSettings
{
    /// <summary>Creates management settings.</summary>
    public ManagementDeviceSpecificSettings() => Scope.ScopeType = DeviceSpecificScopeType.Management;
}

/// <summary>Effective settings for a gateway.</summary>
public class GatewayDeviceSpecificSettings : ManagementDeviceSpecificSettings
{
    /// <summary>Creates gateway settings.</summary>
    public GatewayDeviceSpecificSettings() => Scope.ScopeType = DeviceSpecificScopeType.Gateway;
}
