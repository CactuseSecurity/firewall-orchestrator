using FWO.Config.Api;
using FWO.Config.Api.DeviceSpecificSettings;
using FWO.Data;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Modelling;
using FWO.ExternalSystems.FirewallWrite;
using FWO.Services.DeviceSpecificSettings;
using FWO.Ui.Pages.Settings;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace FWO.Test;

/// <summary>Guards the Guardicore provisioning contract, defaults and inheritance.</summary>
[TestFixture]
[Parallelizable]
internal class DeviceSpecificSettingsGuardicoreTest
{
    private static readonly DeviceType kDeviceType = new() { Id = 10, Name = "Guardicore" };
    // declared before kExpectedKeys, which spreads it during static initialization
    private static readonly List<string> kSecureChangeTemplateKeys =
    [
        "scTemplateAccessRequestTicket", "scTemplateAccessRequestTasks", "scTemplateAccessRequestIp", "scTemplateAccessRequestNwObjGroup",
        "scTemplateAccessRequestService", "scTemplateAccessRequestIcmp", "scTemplateAccessRequestIpProtocol",
        "scTemplateNetworkObjectModifyTicket", "scTemplateNetworkObjectModifyTasks", "scTemplateNetworkObjectModifyObject",
        "scTemplateNetworkObjectModifyObjectShort", "scTemplateNetworkObjectModifyIp", "scTemplateNetworkObjectModifyNwObjGroup"
    ];
    private static readonly List<string> kExpectedKeys =
    [
        "installOn", "positioningAlgorithm", "checkPointLayerGuardSectionNameTemplate", "rulesetNameFormat", "commonServiceRulesetNameFormat",
        "checkPointLayerGuardZoneNameReplacements", "ruleLoggingOverride", "provisionNewRulesDisabled",
        "serviceObjectCreation", "addressObjectCreation", "timeObjectCreation", "labelCreation",
        "ruleType", "commonServiceSeparation", "ruleZoneFromOverride", "ruleZoneToOverride",
        "implementationMode", "implementationModeForRules", "implementationModeForNewRules", "rerouteToExternalTicketSystem",
        "scUrl", "scCredential", "scLookupRequesterId",
        "requestResponseTimeout", "requestMaxAttempts", "requestCyclesBetweenAttempts",
        "securityProfiles", "ownerIdCustomFieldName", "changeIdCustomFieldName", "managementTimeZone", "importerHostName", "sshLegacyKeyExchange",
        "autoPlanImplementation", "autoPlanImplementationForRules", "autoCompletePlanning", "ignoreInWorkflows", "modellingCreateAppZones",
        "modellingImplementNetworkAreaObjects", "modellingDynIpLabelsVisibleAsGroups",
        "modellingConnectionIdField", "modellingConnectionIdTemplate", "resolveServiceGroups", "ownerIsolation", "testManagementResetAllowed", "templates", "provisioningExcludedObjectTypes",
        .. FirewallWriteKeys(),
        .. kSecureChangeTemplateKeys
    ];
    private static readonly HashSet<string> kManagerConfigKeys =
    [
        "ownerIdCustomFieldName", "changeIdCustomFieldName", "managementTimeZone", "importerHostName", "sshLegacyKeyExchange",
        "rulesetNameFormat", "commonServiceRulesetNameFormat", "modellingCreateAppZones", "modellingImplementNetworkAreaObjects", "modellingDynIpLabelsVisibleAsGroups",
        "modellingConnectionIdField", "modellingConnectionIdTemplate", "provisioningExcludedObjectTypes", "resolveServiceGroups", "ownerIsolation",
        "requestResponseTimeout", "requestMaxAttempts", "requestCyclesBetweenAttempts",
        "scUrl", "scCredential", "scLookupRequesterId"
    ];
    private static readonly HashSet<string> kManagerUiKeys =
    [
        "serviceObjectCreation", "addressObjectCreation", "timeObjectCreation", "labelCreation",
        "ruleType", "commonServiceSeparation", "ruleZoneFromOverride", "ruleZoneToOverride", "securityProfiles",
        "implementationMode", "rerouteToExternalTicketSystem"
    ];
    private static readonly List<string> kValidObjectTypes = ["AppRole", "AppZone", "NetworkArea", "ServiceGroup"];
    private static readonly List<string> kInvalidObjectTypes = ["AppRole", "approle", "AppServer", "Network", "Service", "Connection"];
    private static readonly List<string> kNotExcludableObjectTypes = ["AppServer", "Network", "Service", "AppRole"];
    private static readonly List<DeviceSpecificScopeType> kAllLevels =
        [DeviceSpecificScopeType.Global, DeviceSpecificScopeType.DeviceType, DeviceSpecificScopeType.Management, DeviceSpecificScopeType.Gateway];
    private static readonly List<DeviceSpecificScopeType> kManagerLevels =
        [DeviceSpecificScopeType.Global, DeviceSpecificScopeType.DeviceType, DeviceSpecificScopeType.Management];
    private static readonly List<DeviceSpecificScopeType> kDeviceLevels =
        [DeviceSpecificScopeType.DeviceType, DeviceSpecificScopeType.Management, DeviceSpecificScopeType.Gateway];
    private static readonly List<DeviceSpecificScopeType> kDeviceUiLevels =
        [DeviceSpecificScopeType.DeviceType, DeviceSpecificScopeType.Management];
    private static readonly List<DeviceSpecificScopeType> kDeviceTypeLevel = [DeviceSpecificScopeType.DeviceType];
    private static readonly List<DeviceSpecificScopeType> kManagementLevel = [DeviceSpecificScopeType.Management];
    private static readonly List<JValue> kInvalidCredentialIds = [new("3"), new(3.5), new(long.MaxValue)];
    private static readonly List<Credential> kCredentials =
        [new() { Id = 3, Name = "SecureChange login" }, new() { Id = 4, Name = "Key pair", IsKeyPair = true }];
    private static readonly List<Credential> kNoCredentials = [];
    private static readonly List<(string Value, string Name)> kCredentialOptions = [("3", "SecureChange login")];
    private static readonly List<(string Value, string Name)> kOptionsWithUnknownCredential = [("3", "SecureChange login"), ("9", "9")];

    /// <summary>Database keys of the firewall write settings: connection settings, then endpoint and template per operation.</summary>
    private static List<string> FirewallWriteKeys()
    {
        List<string> keys = ["fwWriteCheckCertificates", "fwWriteInstallPolicy", "fwWriteDeleteObjects"];
        foreach (FirewallWriteOperation operation in Enum.GetValues<FirewallWriteOperation>())
        {
            keys.Add($"fwWriteEndpoint{operation}");
            keys.Add($"fwWriteTemplate{operation}");
        }
        return keys;
    }

    private static bool IsFirewallWriteRequestKey(DeviceSpecificSettingKey key) =>
        key.DatabaseKey.StartsWith("fwWriteEndpoint", StringComparison.Ordinal) || key.DatabaseKey.StartsWith("fwWriteTemplate", StringComparison.Ordinal);

    /// <summary>Levels at which the API accepts an override, per the issue's config column.</summary>
    private static List<DeviceSpecificScopeType> ConfigLevels(DeviceSpecificSettingKey key) => key.DatabaseKey switch
    {
        "templates" => kDeviceTypeLevel,
        "testManagementResetAllowed" => kManagementLevel,
        "securityProfiles" => kDeviceLevels,
        "fwWriteCheckCertificates" => kManagerLevels,
        _ when IsFirewallWriteRequestKey(key) => kDeviceLevels,
        _ when kSecureChangeTemplateKeys.Contains(key.DatabaseKey) => kManagerLevels,
        _ => kManagerConfigKeys.Contains(key.DatabaseKey) ? kManagerLevels : kAllLevels
    };

    /// <summary>Levels at which the settings page offers the field, per the issue's UI max level column.</summary>
    private static List<DeviceSpecificScopeType> UiLevels(DeviceSpecificSettingKey key) => key.DatabaseKey switch
    {
        "templates" => kDeviceTypeLevel,
        "testManagementResetAllowed" => kManagementLevel,
        "securityProfiles" => kDeviceUiLevels,
        "fwWriteCheckCertificates" => kManagerLevels,
        _ when IsFirewallWriteRequestKey(key) => kDeviceLevels,
        _ when kSecureChangeTemplateKeys.Contains(key.DatabaseKey) => kManagerLevels,
        _ => kManagerConfigKeys.Contains(key.DatabaseKey) || kManagerUiKeys.Contains(key.DatabaseKey) ? kManagerLevels : kAllLevels
    };

    /// <summary>Creates a real four-level locator hierarchy for persistence tests.</summary>
    private static InMemoryDeviceSpecificSettingsApiConnection CreateHierarchy()
    {
        InMemoryDeviceSpecificSettingsApiConnection api = new();
        api.AddNode(1, DeviceSpecificScopeType.Global, "global");
        api.AddNode(2, DeviceSpecificScopeType.DeviceType, "10", 1);
        api.AddNode(3, DeviceSpecificScopeType.Management, "100", 2);
        api.AddNode(4, DeviceSpecificScopeType.Gateway, "200", 3);
        return api;
    }

    /// <summary>Each key is tested at every level independently of the catalog scope definitions.</summary>
    private static IEnumerable<TestCaseData> ScopeCases() =>
        from key in DeviceSpecificSettingKeys.All
        from scope in Enum.GetValues<DeviceSpecificScopeType>()
        select new TestCaseData(key, scope);

    /// <summary>The persisted keys match the issue contract.</summary>
    [Test]
    public void CatalogMatchesContract()
    {
        Assert.That(DeviceSpecificSettingKeys.All.Select(key => key.DatabaseKey), Is.EquivalentTo(kExpectedKeys));
        Assert.That(DeviceSpecificSettingsData.Fields.Select(field => field.Key), Is.EquivalentTo(DeviceSpecificSettingKeys.All));
    }

    /// <summary>Writes reject forbidden scopes, and editors are offered no deeper than the UI max level.</summary>
    [TestCaseSource(nameof(ScopeCases))]
    public void ScopeRestrictionsMatchContract(DeviceSpecificSettingKey key, DeviceSpecificScopeType scope)
    {
        Assert.That(key.IsAllowedAt(scope), Is.EqualTo(ConfigLevels(key).Contains(scope)), $"{key}@{scope}");
        Assert.That(DeviceSpecificSettingsData.FindField(key)!.AppliesToLevel(scope), Is.EqualTo(UiLevels(key).Contains(scope)), $"UI {key}@{scope}");
    }

    /// <summary>New settings have the documented defaults.</summary>
    [Test]
    public void DefaultsMatchContract()
    {
        GlobalDeviceSpecificSettings settings = new();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(settings.ImplementationMode, Is.EqualTo(ProvisioningImplementationMode.Automatic));
            Assert.That(settings.CheckPointLayerGuardSectionNameTemplate,
                Is.EqualTo("[@@SOURCE_ZONE@@] -> [@@DESTINATION_ZONE@@]"));
            Assert.That(settings.TimeObjectCreation, Is.EqualTo(ProvisioningObjectCreationMode.Supermanager));
            Assert.That(settings.LabelCreation, Is.EqualTo(ProvisioningObjectCreationMode.Supermanager));
            Assert.That(settings.CommonServiceSeparation, Is.False);
            Assert.That(settings.ImplementationModeForRules, Is.EqualTo(ProvisioningRuleImplementationMode.Automatic));
            Assert.That(settings.RerouteToExternalTicketSystem, Is.EqualTo(ExternalTicketSystemKind.Undefined));
            Assert.That(settings.ScCredential, Is.Null);
            Assert.That(settings.OwnerIdCustomFieldName, Is.EqualTo("OwnerId"));
            Assert.That(settings.ChangeIdCustomFieldName, Is.EqualTo("ChangeId"));
            Assert.That(settings.ImporterHostName, Is.Empty);
            Assert.That(settings.AutoPlanImplementation, Is.True);
            Assert.That(settings.AutoPlanImplementationForRules, Is.False);
            Assert.That(settings.ModellingCreateAppZones, Is.True);
            Assert.That(settings.ModellingImplementNetworkAreaObjects, Is.False);
            Assert.That(settings.ModellingDynIpLabelsVisibleAsGroups, Is.True);
            Assert.That(settings.ModellingConnectionIdField, Is.EqualTo(ProvisioningConnectionIdField.Name));
            Assert.That(settings.ModellingConnectionIdTemplate, Is.EqualTo("FWOC{ID}"));
            Assert.That(settings.Templates, Is.EqualTo("{}"));
        }
    }

    /// <summary>Every allowed UI value travels through persistence and the typed mapper.</summary>
    private static IEnumerable<TestCaseData> FieldCases() =>
        DeviceSpecificSettingsData.Fields.Select(field => new TestCaseData(field));

    /// <summary>All fields resolve at gateway even when their overrides are limited to ancestors.</summary>
    [TestCaseSource(nameof(FieldCases))]
    public async Task ValuesInheritThroughAllLevels(DeviceSpecificFieldDefinition field)
    {
        InMemoryDeviceSpecificSettingsApiConnection api = CreateHierarchy();
        DeviceSpecificScopeType scope = field.MinLevel;
        long nodeId = scope switch
        {
            DeviceSpecificScopeType.Global => 1,
            DeviceSpecificScopeType.DeviceType => 2,
            _ => 3
        };
        string editorValue = field.Kind switch
        {
            DeviceSpecificFieldKind.SingleSelect => field.Options[^1].Value,
            DeviceSpecificFieldKind.Credential => "7",
            DeviceSpecificFieldKind.StringList => field.Key == DeviceSpecificSettingKeys.ProvisioningExcludedObjectTypes ? "AppRole,NetworkArea" : "profile1,profile2",
            DeviceSpecificFieldKind.CheckPointLayerGuardZoneNameReplacements =>
                "[{\"Key\":\"DC-INTERN\",\"Value\":\"DCI\"}]",
            DeviceSpecificFieldKind.FirewallEndpoint => "POST custom-endpoint",
            DeviceSpecificFieldKind.Number => "42",
            DeviceSpecificFieldKind.Text when DeviceSpecificSettingValueRules.RulesetNameFormatKeys.Contains(field.Key) => "custom {name} ({id})",
            DeviceSpecificFieldKind.Text when field.Key == DeviceSpecificSettingKeys.ManagementTimeZone => "Europe/Berlin",
            _ => "custom value"
        };
        DeviceSpecificSettingsChangeSet changes = new(new DeviceSpecificSettingsScope
        {
            ScopeType = scope,
            ObjectKey = scope switch
            {
                DeviceSpecificScopeType.Global => "global",
                DeviceSpecificScopeType.DeviceType => "10",
                _ => "100"
            },
            NodeId = nodeId,
            ParentNodeId = scope == DeviceSpecificScopeType.Global ? null : nodeId - 1
        });
        field.SetOverride(changes, editorValue);
        DeviceSpecificSettingsManager manager = new(api);
        await manager.ApplyChangesAsync(changes);
        Management management = new() { Id = 100, DeviceType = kDeviceType };
        Device gateway = new() { Id = 200, Management = management };
        DeviceSpecificSettingsLevel<GatewayDeviceSpecificSettings> result =
            await manager.LoadLevelAsync<GatewayDeviceSpecificSettings>(DeviceSpecificScopePath.ForGateway(management, gateway));
        Assert.That(field.Read(result.Settings), Is.EqualTo(editorValue));
        Assert.That(result.ValueSources[field.Key].Scope?.NodeId, Is.EqualTo(nodeId));
        Assert.That(result.DirectOverrides, Does.Not.Contain(field.Key));
    }

    /// <summary>Reads of settings with restricted write scopes still inherit at gateway.</summary>
    [Test]
    public async Task EffectiveReadSupportsManagerOnlyKeysAtGateway()
    {
        InMemoryDeviceSpecificSettingsApiConnection api = CreateHierarchy();
        api.SetValue(1, DeviceSpecificSettingKeys.ModellingConnectionIdTemplate, "CONN-{ID}");
        Management management = new() { Id = 100, DeviceType = kDeviceType };
        Device gateway = new() { Id = 200, Management = management };
        DeviceSpecificSettingsManager manager = new(api);
        ResolvedDeviceSpecificValue<string> value = await manager.LoadEffectiveValueAsync(DeviceSpecificScopePath.ForGateway(management, gateway),
            DeviceSpecificSettingKeys.ModellingConnectionIdTemplate);
        Assert.That(value.Value, Is.EqualTo("CONN-{ID}"));
        Assert.That(value.Source.Scope?.NodeId, Is.EqualTo(1));
    }

    /// <summary>An undefined ticket system resolves to undefined from the compiled default.</summary>
    [Test]
    public async Task EffectiveReadOfUndefinedTicketSystemIsUndefined()
    {
        DeviceSpecificSettingsManager manager = new(CreateHierarchy());
        ResolvedDeviceSpecificValue<ExternalTicketSystemKind> value = await manager.LoadEffectiveValueAsync(DeviceSpecificScopePath.Global(),
            DeviceSpecificSettingKeys.RerouteToExternalTicketSystem);
        Assert.That(value.Value, Is.EqualTo(ExternalTicketSystemKind.Undefined));
        Assert.That(value.Source.UsesCompiledDefault, Is.True);
    }

    /// <summary>Booleans are stored as JSON booleans only.</summary>
    [Test]
    public void BooleansUseJsonBooleans()
    {
        Assert.That(DeviceSpecificSettingValueSerializer.Serialize(DeviceSpecificSettingKeys.AutoPlanImplementation, false), Is.EqualTo(new JValue(false)));
        Assert.That(DeviceSpecificSettingValueSerializer.Deserialize(DeviceSpecificSettingKeys.AutoPlanImplementation, new JValue(true)), Is.True);
        Assert.Throws<InvalidOperationException>(() => DeviceSpecificSettingValueSerializer.Deserialize(
            DeviceSpecificSettingKeys.ModellingCreateAppZones, new JValue("Yes")));
    }

    /// <summary>Credential IDs are positive JSON integers; undefined is never stored.</summary>
    [TestCase(0)]
    [TestCase(-1)]
    public void CredentialRejectsNonPositiveIds(int id)
    {
        Assert.Throws<ArgumentException>(() => DeviceSpecificSettingValueSerializer.Serialize(
            DeviceSpecificSettingKeys.ScCredential, (int?)id));
        Assert.Throws<InvalidOperationException>(() => DeviceSpecificSettingValueSerializer.Deserialize(
            DeviceSpecificSettingKeys.ScCredential, new JValue(id)));
    }

    /// <summary>Strings, fractions and values outside the integer range are not credential IDs.</summary>
    [Test]
    public void CredentialRejectsNonIntegerValues()
    {
        Assert.Throws<ArgumentNullException>(() => DeviceSpecificSettingValueSerializer.Serialize(
            DeviceSpecificSettingKeys.ScCredential, null));
        foreach (JValue stored in kInvalidCredentialIds)
        {
            Assert.Throws<InvalidOperationException>(() => DeviceSpecificSettingValueSerializer.Deserialize(
                DeviceSpecificSettingKeys.ScCredential, stored));
        }
    }

    /// <summary>A former ticket system ID is no external ticket system any more.</summary>
    [Test]
    public void TicketSystemRejectsStoredIds()
    {
        Assert.Throws<InvalidOperationException>(() => DeviceSpecificSettingValueSerializer.Deserialize(
            DeviceSpecificSettingKeys.RerouteToExternalTicketSystem, new JValue(3)));
    }

    /// <summary>Selecting undefined in the editor removes the override instead of storing a value.</summary>
    [Test]
    public void TicketSystemEditorTreatsEmptyAsInherit()
    {
        DeviceSpecificSettingsChangeSet changes = new(new GlobalDeviceSpecificSettings().Scope);
        DeviceSpecificSettingsData.FindField(DeviceSpecificSettingKeys.RerouteToExternalTicketSystem)!.SetOverride(changes, "");
        Assert.That(changes.Upserts, Is.Empty);
        Assert.That(changes.Removals, Does.Contain(DeviceSpecificSettingKeys.RerouteToExternalTicketSystem));
    }

    /// <summary>Selecting undefined in the credential editor removes the override instead of storing a value.</summary>
    [Test]
    public void CredentialEditorTreatsEmptyAsInherit()
    {
        DeviceSpecificSettingsChangeSet changes = new(new GlobalDeviceSpecificSettings().Scope);
        DeviceSpecificSettingsData.FindField(DeviceSpecificSettingKeys.ScCredential)!.SetOverride(changes, "");
        Assert.That(changes.Upserts, Is.Empty);
        Assert.That(changes.Removals, Does.Contain(DeviceSpecificSettingKeys.ScCredential));
    }

    /// <summary>Credentials are offered by name without key pairs; a stored but unknown ID stays selectable.</summary>
    [Test]
    public void CredentialOptionsListPasswordCredentials()
    {
        Assert.That(DeviceSpecificSettingsData.CredentialOptions(kCredentials, ""), Is.EqualTo(kCredentialOptions));
        Assert.That(DeviceSpecificSettingsData.CredentialOptions(kCredentials, "9"), Is.EqualTo(kOptionsWithUnknownCredential));
        Assert.That(DeviceSpecificSettingsData.CredentialOptions(kNoCredentials, ""), Is.Empty);
    }

    /// <summary>Wire values are independent of enum display names.</summary>
    [TestCase("installOn", "Any", "ANY")]
    [TestCase("installOn", "GatewaysInPath", "gatewaysInPath")]
    [TestCase("labelCreation", "Supermanager", "supermanager")]
    [TestCase("labelCreation", "Submanager", "submanager")]
    [TestCase("timeObjectCreation", "Ignore", "ignore")]
    [TestCase("labelCreation", "Ignore", "ignore")]
    [TestCase("ruleLoggingOverride", "LogTrack", "log_track")]
    [TestCase("ruleType", "AppSecurity", "AppSecurity")]
    [TestCase("ruleType", "HandleAccessAndIps", "accessAndIPS")]
    [TestCase("positioningAlgorithm", "AllowCategoryEndOfAppSectionDistinguishCommonServices", "allowCategoryEndOfAppSectionDistinguishCommonServices")]
    [TestCase("implementationMode", "RerouteToExternalTicketSystem", "reroute_to_external_ticket_system")]
    [TestCase("implementationModeForRules", "RerouteToExternalTicketSystem", "rerouteToExternalTicketSystem")]
    [TestCase("implementationModeForNewRules", "Manual", "Manual")]
    [TestCase("rerouteToExternalTicketSystem", "TufinSecureChange", "tufinSecureChange")]
    [TestCase("implementationMode", "Automatic", "Automatic")]
    [TestCase("modellingConnectionIdField", "CustomField", "CustomField")]
    public void SerializedValuesMatchContract(string databaseKey, string enumName, string wireValue)
    {
        DeviceSpecificSettingKey key = DeviceSpecificSettingKeys.ByDatabaseKey[databaseKey];
        object value = Enum.Parse(key.ValueType, enumName);
        Assert.That(DeviceSpecificSettingValueSerializer.Serialize(key, value), Is.EqualTo(new JValue(wireValue)));
        Assert.That(DeviceSpecificSettingValueSerializer.Deserialize(key, new JValue(wireValue)), Is.EqualTo(value));
    }

    /// <summary>Ignore is forbidden for service and address object creation.</summary>
    [Test]
    public void IgnoreIsLimitedToTimesAndLabels()
    {
        Assert.Throws<ArgumentException>(() => DeviceSpecificSettingValueSerializer.Serialize(
            DeviceSpecificSettingKeys.ServiceObjectCreation, ProvisioningObjectCreationMode.Ignore));
        Assert.Throws<InvalidOperationException>(() => DeviceSpecificSettingValueSerializer.Deserialize(
            DeviceSpecificSettingKeys.AddressObjectCreation, new JValue("ignore")));
    }

    /// <summary>Only the group types the variance analysis requests can be excluded; other entries are refused.</summary>
    [Test]
    public void ExcludedObjectTypes_MustBeExcludableGroupTypes()
    {
        Assert.That(DeviceSpecificSettingsData.ValidateObjectTypeNames(kValidObjectTypes), Is.EqualTo(kValidObjectTypes));
        ArgumentException? exception = Assert.Throws<ArgumentException>(() => DeviceSpecificSettingsData.ValidateObjectTypeNames(kInvalidObjectTypes));
        Assert.Multiple(() =>
        {
            Assert.That(exception!.Message, Does.Contain("approle, AppServer, Network, Service, Connection"));
            Assert.That(exception.Message, Does.Contain("Allowed: AppRole, AppZone, NetworkArea, ServiceGroup"));
        });
    }

    /// <summary>Stored entries of types that cannot be excluded, e.g. from an earlier version, have no effect.</summary>
    [Test]
    public void ExcludedObjectTypes_IgnoreTypesThatCannotBeExcluded()
    {
        GlobalDeviceSpecificSettings settings = new() { ProvisioningExcludedObjectTypes = kNotExcludableObjectTypes };
        Assert.Multiple(() =>
        {
            Assert.That(settings.IsExcludedFromProvisioning(ModellingTypes.ModObjectType.AppServer), Is.False);
            Assert.That(settings.IsExcludedFromProvisioning(ModellingTypes.ModObjectType.Network), Is.False);
            Assert.That(settings.IsExcludedFromProvisioning(ModellingTypes.ModObjectType.Service), Is.False);
            Assert.That(settings.IsExcludedFromProvisioning(ModellingTypes.ModObjectType.AppRole), Is.True);
        });
    }

    /// <summary>
    /// Guardicore knows no service groups, so resolving them cannot be switched off there: the field is offered from Global
    /// down to the management, but not at or below a device type that writes labels.
    /// </summary>
    /// <summary>The test management reset is only offered at Illumio managements: not at Global, device types or other vendors.</summary>
    [Test]
    public void TestManagementResetAllowed_IsOnlyOfferedAtManagementsThatSupportIt()
    {
        static Management Management(int id, int deviceTypeId) => new()
        {
            Id = id,
            Name = $"m{id}",
            DeviceType = new DeviceType { Id = deviceTypeId, Name = $"t{deviceTypeId}", Manufacturer = "x" },
            Devices = [new Device { Id = id * 10, Name = $"g{id}" }]
        };
        DeviceSpecificNode root = DeviceSpecificSettingsData.BuildHierarchy(
            [Management(1, FirewallVendors.kIllumioManagement), Management(2, FirewallVendors.kGuardicoreManagement)], []);
        DeviceSpecificNode Node(DeviceSpecificScopeType level, int deviceTypeId) =>
            root.SelfAndDescendants().First(node => node.Level == level && node.DeviceTypeId == deviceTypeId);
        DeviceSpecificFieldDefinition field = DeviceSpecificSettingsData.FindField(DeviceSpecificSettingKeys.TestManagementResetAllowed)!;

        Assert.Multiple(() =>
        {
            Assert.That(field.AppliesTo(root), Is.False);
            Assert.That(field.AppliesTo(Node(DeviceSpecificScopeType.DeviceType, FirewallVendors.kIllumioManagement)), Is.False);
            Assert.That(field.AppliesTo(Node(DeviceSpecificScopeType.Management, FirewallVendors.kIllumioManagement)), Is.True);
            Assert.That(field.AppliesTo(Node(DeviceSpecificScopeType.Gateway, FirewallVendors.kIllumioManagement)), Is.False);
            Assert.That(field.AppliesTo(Node(DeviceSpecificScopeType.Management, FirewallVendors.kGuardicoreManagement)), Is.False);
            Assert.That(field.HelpTextKey, Is.EqualTo("H5200j"));
            Assert.That(new GlobalDeviceSpecificSettings().TestManagementResetAllowed, Is.False);
        });
    }

    /// <summary>The owner isolation is only offered for Global and device types whose apps may be isolated (Illumio), up to the management.</summary>
    [Test]
    public void OwnerIsolation_IsOnlyOfferedForManagementsThatIsolateWorkloads()
    {
        static Management Management(int id, int deviceTypeId) => new()
        {
            Id = id,
            Name = $"m{id}",
            DeviceType = new DeviceType { Id = deviceTypeId, Name = $"t{deviceTypeId}", Manufacturer = "x" },
            Devices = [new Device { Id = id * 10, Name = $"g{id}" }]
        };
        DeviceSpecificNode root = DeviceSpecificSettingsData.BuildHierarchy(
            [Management(1, FirewallVendors.kIllumioManagement), Management(2, FirewallVendors.kGuardicoreManagement)], []);
        DeviceSpecificNode Node(DeviceSpecificScopeType level, int deviceTypeId) =>
            root.SelfAndDescendants().First(node => node.Level == level && node.DeviceTypeId == deviceTypeId);
        DeviceSpecificFieldDefinition field = DeviceSpecificSettingsData.FindField(DeviceSpecificSettingKeys.OwnerIsolation)!;

        Assert.Multiple(() =>
        {
            Assert.That(field.AppliesTo(root), Is.True);
            Assert.That(field.AppliesTo(Node(DeviceSpecificScopeType.DeviceType, FirewallVendors.kIllumioManagement)), Is.True);
            Assert.That(field.AppliesTo(Node(DeviceSpecificScopeType.Management, FirewallVendors.kIllumioManagement)), Is.True);
            Assert.That(field.AppliesTo(Node(DeviceSpecificScopeType.Gateway, FirewallVendors.kIllumioManagement)), Is.False);
            Assert.That(field.AppliesTo(Node(DeviceSpecificScopeType.DeviceType, FirewallVendors.kGuardicoreManagement)), Is.False);
            Assert.That(field.AppliesTo(Node(DeviceSpecificScopeType.Management, FirewallVendors.kGuardicoreManagement)), Is.False);
            Assert.That(field.HelpTextKey, Is.EqualTo("H5200i"));
        });
    }

    [Test]
    public void ResolveServiceGroups_IsNotOfferedForManagementsThatWriteLabels()
    {
        static Management Management(int id, int deviceTypeId) => new()
        {
            Id = id,
            Name = $"m{id}",
            DeviceType = new DeviceType { Id = deviceTypeId, Name = $"t{deviceTypeId}", Manufacturer = "x" },
            Devices = [new Device { Id = id * 10, Name = $"g{id}" }]
        };
        DeviceSpecificNode root = DeviceSpecificSettingsData.BuildHierarchy(
            [Management(1, FirewallVendors.kGuardicoreManagement), Management(2, FirewallVendors.kCheckPointR8x)], []);
        DeviceSpecificNode Node(DeviceSpecificScopeType level, int deviceTypeId) =>
            root.SelfAndDescendants().First(node => node.Level == level && node.DeviceTypeId == deviceTypeId);
        DeviceSpecificFieldDefinition field = DeviceSpecificSettingsData.FindField(DeviceSpecificSettingKeys.ResolveServiceGroups)!;

        Assert.Multiple(() =>
        {
            Assert.That(field.AppliesTo(root), Is.True);
            Assert.That(field.AppliesTo(Node(DeviceSpecificScopeType.DeviceType, FirewallVendors.kCheckPointR8x)), Is.True);
            Assert.That(field.AppliesTo(Node(DeviceSpecificScopeType.Management, FirewallVendors.kCheckPointR8x)), Is.True);
            Assert.That(field.AppliesTo(Node(DeviceSpecificScopeType.Gateway, FirewallVendors.kCheckPointR8x)), Is.False);
            Assert.That(field.AppliesTo(Node(DeviceSpecificScopeType.DeviceType, FirewallVendors.kGuardicoreManagement)), Is.False);
            Assert.That(field.AppliesTo(Node(DeviceSpecificScopeType.Management, FirewallVendors.kGuardicoreManagement)), Is.False);
            Assert.That(Node(DeviceSpecificScopeType.Management, FirewallVendors.kGuardicoreManagement).IsHostBased, Is.True);
            Assert.That(root.IsHostBased, Is.False);
        });
    }

    [Test]
    public void ResolveServiceGroups_IsOnByDefault()
    {
        Assert.That(new GlobalDeviceSpecificSettings().ResolveServiceGroups, Is.True);
    }
}
