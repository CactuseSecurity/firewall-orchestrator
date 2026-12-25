using System.Collections.ObjectModel;

namespace FWO.Data.DeviceSpecificSettings;

/// <summary>Canonical typed device specific setting keys and their permitted override levels.</summary>
public static class DeviceSpecificSettingKeys
{
    private static readonly List<DeviceSpecificScopeType> AllScopeTypes =
        [DeviceSpecificScopeType.Global, DeviceSpecificScopeType.DeviceType, DeviceSpecificScopeType.Management, DeviceSpecificScopeType.Gateway];
    private static readonly List<DeviceSpecificScopeType> ManagerScopeTypes =
        [DeviceSpecificScopeType.Global, DeviceSpecificScopeType.DeviceType, DeviceSpecificScopeType.Management];
    private static readonly List<DeviceSpecificScopeType> DeviceScopeTypes =
        [DeviceSpecificScopeType.DeviceType, DeviceSpecificScopeType.Management, DeviceSpecificScopeType.Gateway];
    private static readonly List<DeviceSpecificScopeType> DeviceTypeScopeTypes = [DeviceSpecificScopeType.DeviceType];
    private static readonly List<DeviceSpecificScopeType> ManagementScopeTypes = [DeviceSpecificScopeType.Management];

    public static readonly DeviceSpecificSettingKey<ProvisioningInstallOn> InstallOn =
        new("installOn", AllScopeTypes);

    public static readonly DeviceSpecificSettingKey<ProvisioningPositioningAlgorithm> PositioningAlgorithm =
        new("positioningAlgorithm", AllScopeTypes);

    public static readonly DeviceSpecificSettingKey<string> CheckPointLayerGuardSectionNameTemplate =
        new("checkPointLayerGuardSectionNameTemplate", AllScopeTypes);

    /// <summary>Format of the ruleset of the rules of a connection by the name and id of its app, see <see cref="RulesetNameFormats"/>.</summary>
    public static readonly DeviceSpecificSettingKey<string> RulesetNameFormat =
        new("rulesetNameFormat", ManagerScopeTypes);

    /// <summary>Format of the ruleset of the rules of a common service, see <see cref="RulesetNameFormats"/>.</summary>
    public static readonly DeviceSpecificSettingKey<string> CommonServiceRulesetNameFormat =
        new("commonServiceRulesetNameFormat", ManagerScopeTypes);
    public static readonly DeviceSpecificSettingKey<Dictionary<string, string>> CheckPointLayerGuardZoneNameReplacements =
        new("checkPointLayerGuardZoneNameReplacements", AllScopeTypes);

    public static readonly DeviceSpecificSettingKey<ProvisioningLoggingMode> RuleLoggingOverride =
        new("ruleLoggingOverride", AllScopeTypes);

    /// <summary>
    /// Whether new rules (access tasks) are written to the firewall disabled, e.g. in a pilot phase; a person enables them
    /// on the firewall. While this is set, changes of existing rules keep their enabled state.
    /// </summary>
    public static readonly DeviceSpecificSettingKey<bool> ProvisionNewRulesDisabled =
        new("provisionNewRulesDisabled", AllScopeTypes);

    public static readonly DeviceSpecificSettingKey<ProvisioningObjectCreationMode> ServiceObjectCreation =
        new("serviceObjectCreation", AllScopeTypes);

    public static readonly DeviceSpecificSettingKey<ProvisioningObjectCreationMode> AddressObjectCreation =
        new("addressObjectCreation", AllScopeTypes);

    public static readonly DeviceSpecificSettingKey<ProvisioningObjectCreationMode> TimeObjectCreation =
        new("timeObjectCreation", AllScopeTypes);

    public static readonly DeviceSpecificSettingKey<ProvisioningObjectCreationMode> LabelCreation =
        new("labelCreation", AllScopeTypes);

    public static readonly DeviceSpecificSettingKey<ProvisioningRuleType> RuleType =
        new("ruleType", AllScopeTypes);

    public static readonly DeviceSpecificSettingKey<bool> CommonServiceSeparation =
        new("commonServiceSeparation", AllScopeTypes);

    public static readonly DeviceSpecificSettingKey<string> RuleZoneFromOverride =
        new("ruleZoneFromOverride", AllScopeTypes);

    public static readonly DeviceSpecificSettingKey<string> RuleZoneToOverride =
        new("ruleZoneToOverride", AllScopeTypes);

    public static readonly DeviceSpecificSettingKey<ProvisioningImplementationMode> ImplementationMode =
        new("implementationMode", AllScopeTypes);

    public static readonly DeviceSpecificSettingKey<ProvisioningRuleImplementationMode> ImplementationModeForRules =
        new("implementationModeForRules", AllScopeTypes);

    /// <summary>Implementation mode for new rules (access tasks); undefined follows implementationModeForRules.</summary>
    public static readonly DeviceSpecificSettingKey<ProvisioningNewRuleImplementationMode> ImplementationModeForNewRules =
        new("implementationModeForNewRules", AllScopeTypes);

    /// <summary>External ticket system tasks are handed to in the external ticket system mode; undefined unless overridden.</summary>
    public static readonly DeviceSpecificSettingKey<ExternalTicketSystemKind> RerouteToExternalTicketSystem =
        new("rerouteToExternalTicketSystem", AllScopeTypes);

    /// <summary>Base URL of the Tufin SecureChange API.</summary>
    public static readonly DeviceSpecificSettingKey<string> ScUrl =
        new("scUrl", ManagerScopeTypes);

    /// <summary>ID of the credential used to log into Tufin SecureChange; undefined (null) unless overridden.</summary>
    public static readonly DeviceSpecificSettingKey<int?> ScCredential =
        new("scCredential", ManagerScopeTypes);

    /// <summary>Whether the Tufin SecureChange user ID of the requester is looked up and set as requester of the ticket.</summary>
    public static readonly DeviceSpecificSettingKey<bool> ScLookupRequesterId =
        new("scLookupRequesterId", ManagerScopeTypes);

    /// <summary>Seconds a call to the external ticket system or the firewall may take before it fails.</summary>
    public static readonly DeviceSpecificSettingKey<int> RequestResponseTimeout =
        new("requestResponseTimeout", ManagerScopeTypes);

    /// <summary>How often an external request is sent before it is rejected, if its errors may pass.</summary>
    public static readonly DeviceSpecificSettingKey<int> RequestMaxAttempts =
        new("requestMaxAttempts", ManagerScopeTypes);

    /// <summary>Job cycles to wait before the next attempt, multiplied by the number of attempts so far.</summary>
    public static readonly DeviceSpecificSettingKey<int> RequestCyclesBetweenAttempts =
        new("requestCyclesBetweenAttempts", ManagerScopeTypes);

    public static readonly DeviceSpecificSettingKey<List<string>> SecurityProfiles =
        new("securityProfiles", DeviceScopeTypes);

    public static readonly DeviceSpecificSettingKey<string> OwnerIdCustomFieldName =
        new("ownerIdCustomFieldName", ManagerScopeTypes);

    public static readonly DeviceSpecificSettingKey<string> ChangeIdCustomFieldName =
        new("changeIdCustomFieldName", ManagerScopeTypes);

    /// <summary>IANA time zone for clocks supplied without an offset by the management.</summary>
    public static readonly DeviceSpecificSettingKey<string> ManagementTimeZone =
        new("managementTimeZone", ManagerScopeTypes);

    public static readonly DeviceSpecificSettingKey<string> ImporterHostName =
        new("importerHostName", ManagerScopeTypes);

    /// <summary>Whether the importer offers the SHA-1 SSH key exchange diffie-hellman-group14-sha1 (Cisco ASA).</summary>
    public static readonly DeviceSpecificSettingKey<bool> SshLegacyKeyExchange =
        new("sshLegacyKeyExchange", ManagerScopeTypes);

    /// <summary>Automatic creation of implementation tasks for every task type.</summary>
    public static readonly DeviceSpecificSettingKey<bool> AutoPlanImplementation =
        new("autoPlanImplementation", AllScopeTypes);

    /// <summary>Automatic creation of implementation tasks for rule tasks, only together with AutoPlanImplementation.</summary>
    public static readonly DeviceSpecificSettingKey<bool> AutoPlanImplementationForRules =
        new("autoPlanImplementationForRules", AllScopeTypes);

    /// <summary>Whether the planning of a request task completes automatically once all its implementation tasks were created on such targets.</summary>
    public static readonly DeviceSpecificSettingKey<bool> AutoCompletePlanning =
        new("autoCompletePlanning", AllScopeTypes);

    /// <summary>
    /// Whether a management or gateway is left out of all workflows: no device selection, path analysis result,
    /// implementation task, rerouting or modelling request targets it. It is still imported and shown in reports.
    /// </summary>
    public static readonly DeviceSpecificSettingKey<bool> IgnoreInWorkflows =
        new("ignoreInWorkflows", AllScopeTypes);

    public static readonly DeviceSpecificSettingKey<bool> ModellingCreateAppZones =
        new("modellingCreateAppZones", ManagerScopeTypes);

    public static readonly DeviceSpecificSettingKey<bool> ModellingImplementNetworkAreaObjects =
        new("modellingImplementNetworkAreaObjects", ManagerScopeTypes);

    public static readonly DeviceSpecificSettingKey<bool> ModellingDynIpLabelsVisibleAsGroups =
        new("modellingDynIpLabelsVisibleAsGroups", ManagerScopeTypes);

    public static readonly DeviceSpecificSettingKey<ProvisioningConnectionIdField> ModellingConnectionIdField =
        new("modellingConnectionIdField", ManagerScopeTypes);

    public static readonly DeviceSpecificSettingKey<string> ModellingConnectionIdTemplate =
        new("modellingConnectionIdTemplate", ManagerScopeTypes);

    /// <summary>
    /// Whether the variance analysis requests the services of a service group directly instead of the group; always on for
    /// managements that write labels, which know no service groups.
    /// </summary>
    public static readonly DeviceSpecificSettingKey<bool> ResolveServiceGroups =
        new("resolveServiceGroups", ManagerScopeTypes);

    /// <summary>
    /// Whether the modellers of an app may isolate it on a management that enforces its policy on the workloads (Illumio):
    /// the enforcement mode of the workloads carrying the App label of the app is set to full, or back to visibility only.
    /// </summary>
    public static readonly DeviceSpecificSettingKey<bool> OwnerIsolation =
        new("ownerIsolation", ManagerScopeTypes);

    /// <summary>
    /// Whether the management is a test management from which admins may remove the objects FWO wrote (danger zone of the
    /// management settings). Set per management only, never inherited from the device type or Global.
    /// </summary>
    public static readonly DeviceSpecificSettingKey<bool> TestManagementResetAllowed =
        new("testManagementResetAllowed", ManagementScopeTypes);

    public static readonly DeviceSpecificSettingKey<string> Templates =
        new("templates", DeviceTypeScopeTypes);

    /// <summary>
    /// Modelling object types (names of <see cref="Modelling.ModellingTypes.ModObjectType"/>) left out of the variance
    /// analysis and of provisioning for a management.
    /// </summary>
    public static readonly DeviceSpecificSettingKey<List<string>> ProvisioningExcludedObjectTypes =
        new("provisioningExcludedObjectTypes", ManagerScopeTypes);

    /// <summary>
    /// All canonical keys, including the firewall write keys of <see cref="FirewallWriteSettingKeys"/> and the SecureChange
    /// template keys of <see cref="SecureChangeTemplateSettingKeys"/>.
    /// </summary>
    public static IReadOnlyList<DeviceSpecificSettingKey> All { get; } = new List<DeviceSpecificSettingKey>
    {
        InstallOn,
        PositioningAlgorithm,
        CheckPointLayerGuardSectionNameTemplate,
        RulesetNameFormat,
        CommonServiceRulesetNameFormat,
        CheckPointLayerGuardZoneNameReplacements,
        RuleLoggingOverride,
        ProvisionNewRulesDisabled,
        ServiceObjectCreation,
        AddressObjectCreation,
        TimeObjectCreation,
        LabelCreation,
        RuleType,
        CommonServiceSeparation,
        RuleZoneFromOverride,
        RuleZoneToOverride,
        ImplementationMode,
        ImplementationModeForRules,
        ImplementationModeForNewRules,
        RerouteToExternalTicketSystem,
        ScUrl,
        ScCredential,
        ScLookupRequesterId,
        RequestResponseTimeout,
        RequestMaxAttempts,
        RequestCyclesBetweenAttempts,
        SecurityProfiles,
        OwnerIdCustomFieldName,
        ChangeIdCustomFieldName,
        ManagementTimeZone,
        ImporterHostName,
        SshLegacyKeyExchange,
        AutoPlanImplementation,
        AutoPlanImplementationForRules,
        AutoCompletePlanning,
        IgnoreInWorkflows,
        ModellingCreateAppZones,
        ModellingImplementNetworkAreaObjects,
        ModellingDynIpLabelsVisibleAsGroups,
        ModellingConnectionIdField,
        ModellingConnectionIdTemplate,
        ResolveServiceGroups,
        OwnerIsolation,
        TestManagementResetAllowed,
        Templates,
        ProvisioningExcludedObjectTypes,
    }.Concat(FirewallWriteSettingKeys.All).Concat(SecureChangeTemplateSettingKeys.All).ToList().AsReadOnly();

    public static IReadOnlyDictionary<string, DeviceSpecificSettingKey> ByDatabaseKey { get; } =
        new ReadOnlyDictionary<string, DeviceSpecificSettingKey>(
            All.ToDictionary(key => key.DatabaseKey, StringComparer.Ordinal));
}
