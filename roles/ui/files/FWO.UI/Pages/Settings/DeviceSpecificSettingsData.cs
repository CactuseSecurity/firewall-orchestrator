using FWO.Basics;
using FWO.Data;
using FWO.Data.DeviceSpecificSettings;
using FWO.ExternalSystems.FirewallWrite;
using FWO.ExternalSystems.Tufin.SecureChange;
using FWO.Services.DeviceSpecificSettings;
using System.Globalization;

namespace FWO.Ui.Pages.Settings
{
    /// <summary>
    /// How a device-specific-setting field should be presented/edited in the UI.
    /// </summary>
    public enum DeviceSpecificFieldKind
    {
        SingleSelect,
        Text,
        TemplateText,
        StringList,
        CheckPointLayerGuardZoneNameReplacements,
        Credential,
        Owner,
        FirewallEndpoint,
        FirewallTemplate,
        SecureChangeTemplate,
        Number
    }

    /// <summary>Section of the settings page a field is shown in.</summary>
    public enum DeviceSpecificFieldSection
    {
        General,
        ExternalRequests,
        FirewallWrite,
        SecureChange
    }

    /// <summary>
    /// One selectable option for a SingleSelect field. Value is the name of the underlying data-layer enum member,
    /// TextKey the UI text key of its display name.
    /// </summary>
    public sealed class DeviceSpecificFieldOption(string value, string textKey,
        DeviceSpecificScopeType maxLevel = DeviceSpecificScopeType.Gateway)
    {
        public string Value { get; } = value;
        public string TextKey { get; } = textKey;

        /// <summary>Deepest level the option is offered at, e.g. external ticket system only up to the management.</summary>
        public DeviceSpecificScopeType MaxLevel { get; } = maxLevel;
    }

    /// <summary>
    /// Definition (schema) of a single device specific setting in the UI: which typed setting key it edits,
    /// how it is edited, which scopes it is offered at, and how its value is converted between the
    /// data-layer DTOs and the editor's text representation.
    /// </summary>
    public sealed class DeviceSpecificFieldDefinition
    {
        public required DeviceSpecificSettingKey Key { get; init; }
        public required string LabelTextKey { get; init; }
        public required string HelpTextKey { get; init; }

        /// <summary>Optional second label part, e.g. the firewall write operation an endpoint or template belongs to.</summary>
        public string? LabelDetailTextKey { get; init; }

        public DeviceSpecificFieldSection Section { get; init; } = DeviceSpecificFieldSection.General;

        /// <summary>
        /// Default shipped for a device type (by id, null at Global), shown while the value is empty and restored by
        /// "Reset to default". Null for fields without shipped defaults.
        /// </summary>
        public Func<int?, string?>? ShippedDefault { get; init; }

        /// <summary>Only shown at Global and for device types supported by the firewall write library.</summary>
        public bool FirewallWriteOnly { get; init; } = false;

        public DeviceSpecificFieldKind Kind { get; init; } = DeviceSpecificFieldKind.SingleSelect;

        /// <summary>Smallest value of a number field.</summary>
        public int MinimumNumber { get; init; } = 0;
        public IReadOnlyList<DeviceSpecificFieldOption> Options { get; init; } = [];

        /// <summary>Lowest (most general) scope at which this field is offered.</summary>
        public DeviceSpecificScopeType MinLevel { get; init; } = DeviceSpecificScopeType.Global;

        /// <summary>Highest (most specific) scope at which this field is offered.</summary>
        public DeviceSpecificScopeType MaxLevel { get; init; } = DeviceSpecificScopeType.Gateway;

        /// <summary>Only shown for scopes below a Fortinet device type.</summary>
        public bool FortinetOnly { get; init; } = false;

        /// <summary>Not shown at or below device types that write groups as labels (Guardicore), whose value is fixed.</summary>
        public bool NotForLabelWriters { get; init; } = false;

        /// <summary>Only shown for generic (non-firewall) device types.</summary>
        public bool GenericDevicesOnly { get; init; } = false;

        /// <summary>Module the setting belongs to; the field is not offered while the module is switched off. Null for all other fields.</summary>
        public Module? RequiredModule { get; init; }

        /// <summary>Formats the field's value of a resolved settings object for the editor.</summary>
        public required Func<GlobalDeviceSpecificSettings, string> Read { get; init; }

        /// <summary>Adds an override with the given editor value for this field to a change set.</summary>
        public required Action<DeviceSpecificSettingsChangeSet, string> SetOverride { get; init; }

        public string Id => Key.DatabaseKey;

        /// <summary>Whether the field is offered at the given level.</summary>
        public bool AppliesToLevel(DeviceSpecificScopeType level) => level >= MinLevel && level <= MaxLevel;

        /// <summary>
        /// Returns the options offered at a level. The current value stays in the list even if it is not offered at
        /// the level, so a value stored before the option was restricted is shown as it is and can be changed.
        /// </summary>
        /// <param name="level">Level of the edited node.</param>
        /// <param name="currentValue">Value shown in the editor.</param>
        public List<DeviceSpecificFieldOption> OptionsForLevel(DeviceSpecificScopeType level, string currentValue) =>
            [.. Options.Where(option => level <= option.MaxLevel || option.Value == currentValue)];

        /// <summary>Whether the field is offered on the node's current device path.</summary>
        public bool AppliesTo(DeviceSpecificNode node) => AppliesToLevel(node.Level)
            && (!FortinetOnly || node.IsFortinet || node.Level == DeviceSpecificScopeType.Global)
            && (!NotForLabelWriters || !node.WritesLabels)
            && (!GenericDevicesOnly || node.IsGenericDevice)
            && (!FirewallWriteOnly || node.Level == DeviceSpecificScopeType.Global || node.SupportsFirewallWrite);

        /// <summary>The default shipped for the node's device type, or null if there is none.</summary>
        public string? ShippedDefaultFor(DeviceSpecificNode node) => ShippedDefault?.Invoke(node.DeviceTypeId);
    }

    /// <summary>
    /// One node of the device-specific-settings tree shown in the UI. The tree mirrors the real device
    /// types, managements and gateways; Scope carries the persisted device specific settings node (NodeId 0 while
    /// nothing has been stored for this node yet).
    /// </summary>
    public sealed class DeviceSpecificNode
    {
        public required DeviceSpecificSettingsScope Scope { get; set; }

        /// <summary>Path of the node through the current device hierarchy; settings are resolved along it.</summary>
        public required DeviceSpecificScopePath Path { get; init; }

        /// <summary>Current name of the underlying object (device type, management, gateway).</summary>
        public required string Name { get; init; }

        public DeviceSpecificNode? Parent { get; init; }

        public List<DeviceSpecificNode> Children { get; } = [];

        /// <summary>True for nodes at or below a Fortinet device type.</summary>
        public bool IsFortinet { get; init; }

        /// <summary>Device type of the node; null for Global.</summary>
        public int? DeviceTypeId { get; init; }

        /// <summary>True for nodes at or below a device type the firewall write library can write to.</summary>
        public bool SupportsFirewallWrite => DeviceTypeId is int deviceTypeId && FirewallVendors.FromDeviceTypeId(deviceTypeId) != FirewallVendor.Unsupported;

        /// <summary>True for nodes at or below a generic (non-firewall) device type.</summary>
        public bool IsGenericDevice => DeviceTypeId is int deviceTypeId && DeviceTypeIds.IsGeneric(deviceTypeId);

        /// <summary>True for nodes at or below a device type that writes groups as labels (Guardicore).</summary>
        public bool WritesLabels => DeviceTypeId is int deviceTypeId && FirewallVendors.WritesLabels(deviceTypeId);

        public string Id => $"{Level}:{Scope.ObjectKey}";
        public DeviceSpecificScopeType Level => Scope.ScopeType;
        public bool IsPersisted => Scope.NodeId > 0;

        /// <summary>Walks from this node up to Global, this node first.</summary>
        public IEnumerable<DeviceSpecificNode> SelfAndAncestors()
        {
            for (DeviceSpecificNode? current = this; current != null; current = current.Parent)
            {
                yield return current;
            }
        }

        /// <summary>This node followed by all nodes below it, depth first.</summary>
        public IEnumerable<DeviceSpecificNode> SelfAndDescendants()
        {
            yield return this;
            foreach (DeviceSpecificNode descendant in Children.SelectMany(child => child.SelfAndDescendants()))
            {
                yield return descendant;
            }
        }
    }

    /// <summary>
    /// Field schema over the typed device specific setting keys, plus building the Global / DeviceType /
    /// Management / Gateway tree from the real managements. Drives the settings/devicespecificsettings UI.
    /// </summary>
    public static class DeviceSpecificSettingsData
    {
        public const string GlobalObjectKey = DeviceSpecificScopePath.GlobalObjectKey;
        public const string GlobalDisplayName = DeviceSpecificScopePath.GlobalDisplayName;
        public const string FortinetManufacturer = "Fortinet";

        private const char kListSeparator = ',';

        /// <summary>External ticket systems a level can hand its tasks to; empty means undefined.</summary>
        private static readonly IReadOnlyList<DeviceSpecificFieldOption> ExternalTicketSystemOptions =
        [
            new("", "undefined"),
            new(nameof(ExternalTicketSystemKind.TufinSecureChange), "dss_opt_tufin_securechange")
        ];

        private static readonly Dictionary<string, string> HelpTextKeys = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "dss_implementation_mode", "H5168" },
            { "dss_install_on", "H5169" },
            { "dss_time_object_creation", "H5199a" },
            { "dss_label_creation", "H5199b" },
            { "dss_implementation_mode_for_rules", "H5199c" },
            { "dss_owner_id_custom_field_name", "H5199d" },
            { "dss_change_id_custom_field_name", "H5199e" },
            { "dss_reroute_to_external_ticket_system", "H5199f" },
            { "dss_auto_plan_implementation", "H5199g" },
            { "dss_auto_plan_implementation_for_rules", "H5199h" },
            { "dss_modelling_create_app_zones", "H5199i" },
            { "dss_modelling_implement_network_area_objects", "H5199j" },
            { "dss_modelling_dyn_ip_labels_visible_as_groups", "H5199k" },
            { "dss_management_time_zone", "H5166a" },
            { "dss_importer_host_name", "H5199l" },
            { "dss_ssh_legacy_key_exchange", "H5199x" },
            { "dss_request_response_timeout", "H5199z" },
            { "dss_request_max_attempts", "H5200" },
            { "dss_request_cycles_between_attempts", "H5200" },
            { "dss_logging", "H5190" },
            { "dss_provision_new_rules_disabled", "H5200h" },
            { "dss_service_object_creation", "H5191" },
            { "dss_address_object_creation", "H5192" },
            { "dss_rule_type", "H5193" },
            { "dss_templates", "H5194" },
            { "dss_positioning_algorithm", "H5195" },
            { "dss_cp_layer_guard_section_name_template", "H5199y" },
            { "dss_ruleset_name_format", "H5200e" },
            { "dss_common_service_ruleset_name_format", "H5200f" },
            { "dss_cp_layer_guard_zone_name_replacements", "H5199ya" },
            { "dss_common_service_separation", "H5196" },
            { "dss_zone_from", "H5198" },
            { "dss_sc_url", "H5198a" },
            { "dss_sc_credential", "H5198b" },
            { "dss_sc_lookup_requester_id", "H5198c" },
            { "dss_zone_to", "H5199" },
            { "dss_modelling_connection_id_field", "H5199m" },
            { "dss_modelling_connection_id_template", "H5199m" },
            { "dss_provisioning_excluded_object_types", "H5200a" },
            { "dss_resolve_service_groups", "H5200b" },
            { "dss_implementation_mode_for_new_rules", "H5200c" },
            { "dss_auto_complete_planning", "H5200d" },
            { "dss_ignore_in_workflows", "H5200g" },
            { "dss_default_owner", "H5200i" },
            { "dss_fw_write_check_certificates", "H5199n" },
            { "dss_fw_write_install_policy", "H5199o" },
            { "dss_fw_write_delete_objects", "H5199t" },
            { "dss_fw_write_endpoint", "H5199p" },
            { "dss_fw_write_template", "H5199q" },
            { "ext_ticket_template", "H5595" },
            { "ext_task_template", "H5596" },
            { "ext_obj_template", "H5596a" },
            { "ext_obj_short_template", "H5596b" },
            { "ext_ip_template", "H5596c" },
            { "ext_nwgroup_template", "H5596d" },
            { "ext_service_template", "H5596e" },
            { "ext_icmp_template", "H5596f" },
            { "ext_ip_protocol_template", "H5596g" },
        };

        /// <summary>Label text keys of the SecureChange template parts, as on the former external ticket template editor.</summary>
        private static readonly Dictionary<SecureChangeTemplatePart, string> SecureChangeTemplatePartTextKeys = new()
        {
            { SecureChangeTemplatePart.Ticket, "ext_ticket_template" },
            { SecureChangeTemplatePart.Tasks, "ext_task_template" },
            { SecureChangeTemplatePart.Object, "ext_obj_template" },
            { SecureChangeTemplatePart.ObjectShort, "ext_obj_short_template" },
            { SecureChangeTemplatePart.Ip, "ext_ip_template" },
            { SecureChangeTemplatePart.NwObjGroup, "ext_nwgroup_template" },
            { SecureChangeTemplatePart.Service, "ext_service_template" },
            { SecureChangeTemplatePart.Icmp, "ext_icmp_template" },
            { SecureChangeTemplatePart.IpProtocol, "ext_ip_protocol_template" },
        };

        private static readonly IReadOnlyList<DeviceSpecificFieldOption> BoolOptions =
        [
            new(bool.TrueString, "yes"),
            new(bool.FalseString, "no")
        ];

        /// <summary>
        /// Implementation modes for rules: an external ticket system takes over whole managements, so a gateway offers
        /// automatic and manual only.
        /// </summary>
        private static readonly IReadOnlyList<DeviceSpecificFieldOption> RuleImplementationModeOptions =
        [
            new(nameof(ProvisioningRuleImplementationMode.Automatic), "dss_opt_automatic"),
            new(nameof(ProvisioningRuleImplementationMode.Manual), "dss_opt_manual"),
            new(nameof(ProvisioningRuleImplementationMode.RerouteToExternalTicketSystem), "dss_opt_reroute", DeviceSpecificScopeType.Management)
        ];

        /// <summary>
        /// Implementation modes for new rules: empty follows the implementation mode for rules; an external ticket system
        /// takes over all rules of a management, so it is not offered here.
        /// </summary>
        private static readonly IReadOnlyList<DeviceSpecificFieldOption> NewRuleImplementationModeOptions =
        [
            new("", "dss_opt_as_for_rules"),
            new(nameof(ProvisioningNewRuleImplementationMode.Automatic), "dss_opt_automatic"),
            new(nameof(ProvisioningNewRuleImplementationMode.Manual), "dss_opt_manual")
        ];

        /// <summary>Localized editors; config may store deeper overrides than the UI offers (MaxLevel).</summary>
        public static readonly IReadOnlyList<DeviceSpecificFieldDefinition> Fields =
        [
            EnumField(DeviceSpecificSettingKeys.InstallOn, "dss_install_on", s => s.InstallOn,
                EnumOptions(
                    (ProvisioningInstallOn.Any, "dss_opt_any"),
                    (ProvisioningInstallOn.GatewaysInPath, "dss_opt_gateways_in_path"))),
            EnumField(DeviceSpecificSettingKeys.PositioningAlgorithm, "dss_positioning_algorithm", s => s.PositioningAlgorithm,
                EnumOptions(
                    (ProvisioningPositioningAlgorithm.CheckPointInlineLayerPerZonePair, "dss_opt_cp_inline_layer_zone_pair"),
                    (ProvisioningPositioningAlgorithm.FortinetEndOfZone, "dss_opt_fortinet_end_of_zone"),
                    (ProvisioningPositioningAlgorithm.CheckPointEndOfAppSection, "dss_opt_cp_end_of_app_section"),
                    (ProvisioningPositioningAlgorithm.CheckPointEndOfAppSectionDistinguishCommonServices, "dss_opt_cp_end_of_app_section_common_svc"),
                    (ProvisioningPositioningAlgorithm.DefaultEndOfRulebase, "dss_opt_default_end_of_rulebase"),
                    (ProvisioningPositioningAlgorithm.CheckPointLayerGuardEndOfZonePairSection, "dss_opt_cp_layer_guard_end_of_zone_pair_section"),
                    (ProvisioningPositioningAlgorithm.AllowCategoryEndOfAppSectionDistinguishCommonServices, "dss_opt_allow_category"),
                    (ProvisioningPositioningAlgorithm.GuardicoreEndOfAppRulesetDistinguishCommonServices, "dss_opt_gc_end_of_app_ruleset_common_svc"))),
            CheckPointLayerGuardSectionNameTemplateField(),
            RulesetNameFormatField(DeviceSpecificSettingKeys.RulesetNameFormat, "dss_ruleset_name_format", s => s.RulesetNameFormat),
            RulesetNameFormatField(DeviceSpecificSettingKeys.CommonServiceRulesetNameFormat, "dss_common_service_ruleset_name_format",
                s => s.CommonServiceRulesetNameFormat),
            CheckPointLayerGuardZoneNameReplacementsField(),
            EnumField(DeviceSpecificSettingKeys.RuleLoggingOverride, "dss_logging", s => s.RuleLoggingOverride,
                EnumOptions(
                    (ProvisioningLoggingMode.Log, "dss_opt_log"),
                    (ProvisioningLoggingMode.LogTrack, "dss_opt_log_track"),
                    (ProvisioningLoggingMode.None, "dss_opt_none"))),
            BoolField(DeviceSpecificSettingKeys.ProvisionNewRulesDisabled, "dss_provision_new_rules_disabled", s => s.ProvisionNewRulesDisabled),
            EnumField(DeviceSpecificSettingKeys.ServiceObjectCreation, "dss_service_object_creation", s => s.ServiceObjectCreation,
                EnumOptions(
                    (ProvisioningObjectCreationMode.Supermanager, "dss_opt_supermanager"),
                    (ProvisioningObjectCreationMode.Submanager, "dss_opt_submanager")), maxLevel: DeviceSpecificScopeType.Management),
            EnumField(DeviceSpecificSettingKeys.AddressObjectCreation, "dss_address_object_creation", s => s.AddressObjectCreation,
                EnumOptions(
                    (ProvisioningObjectCreationMode.Supermanager, "dss_opt_supermanager"),
                    (ProvisioningObjectCreationMode.Submanager, "dss_opt_submanager")), maxLevel: DeviceSpecificScopeType.Management),
            EnumField(DeviceSpecificSettingKeys.TimeObjectCreation, "dss_time_object_creation", s => s.TimeObjectCreation,
                EnumOptions(
                    (ProvisioningObjectCreationMode.Supermanager, "dss_opt_supermanager"),
                    (ProvisioningObjectCreationMode.Submanager, "dss_opt_submanager"),
                    (ProvisioningObjectCreationMode.Ignore, "dss_opt_ignore")), maxLevel: DeviceSpecificScopeType.Management),
            EnumField(DeviceSpecificSettingKeys.LabelCreation, "dss_label_creation", s => s.LabelCreation,
                EnumOptions(
                    (ProvisioningObjectCreationMode.Supermanager, "dss_opt_supermanager"),
                    (ProvisioningObjectCreationMode.Submanager, "dss_opt_submanager"),
                    (ProvisioningObjectCreationMode.Ignore, "dss_opt_ignore")), maxLevel: DeviceSpecificScopeType.Management),
            EnumField(DeviceSpecificSettingKeys.RuleType, "dss_rule_type", s => s.RuleType,
                EnumOptions(
                    (ProvisioningRuleType.AlwaysAccess, "dss_opt_always_access"),
                    (ProvisioningRuleType.HandleAccessAndNat, "dss_opt_access_nat"),
                    (ProvisioningRuleType.HandleAccessAndIps, "dss_opt_access_ips"),
                    (ProvisioningRuleType.HandleAccessNatIps, "dss_opt_access_nat_ips"),
                    (ProvisioningRuleType.AppSecurity, "dss_opt_app_security")), maxLevel: DeviceSpecificScopeType.Management),
            BoolField(DeviceSpecificSettingKeys.CommonServiceSeparation, "dss_common_service_separation", s => s.CommonServiceSeparation,
                DeviceSpecificScopeType.Management),
            TextField(DeviceSpecificSettingKeys.RuleZoneFromOverride, "dss_zone_from", s => s.RuleZoneFromOverride, fortinetOnly: true,
                maxLevel: DeviceSpecificScopeType.Management),
            TextField(DeviceSpecificSettingKeys.RuleZoneToOverride, "dss_zone_to", s => s.RuleZoneToOverride, fortinetOnly: true,
                maxLevel: DeviceSpecificScopeType.Management),
            // objects belong to a management, so their implementation mode is set up to the management only
            EnumField(DeviceSpecificSettingKeys.ImplementationMode, "dss_implementation_mode", s => s.ImplementationMode,
                EnumOptions(
                    (ProvisioningImplementationMode.Automatic, "dss_opt_automatic"),
                    (ProvisioningImplementationMode.Manual, "dss_opt_manual"),
                    (ProvisioningImplementationMode.RerouteToExternalTicketSystem, "dss_opt_reroute")), maxLevel: DeviceSpecificScopeType.Management),
            EnumField(DeviceSpecificSettingKeys.ImplementationModeForRules, "dss_implementation_mode_for_rules", s => s.ImplementationModeForRules,
                RuleImplementationModeOptions),
            new()
            {
                Key = DeviceSpecificSettingKeys.ImplementationModeForNewRules,
                LabelTextKey = "dss_implementation_mode_for_new_rules",
                HelpTextKey = HelpKey("dss_implementation_mode_for_new_rules"),
                Kind = DeviceSpecificFieldKind.SingleSelect,
                Options = NewRuleImplementationModeOptions,
                Read = ReadNewRuleImplementationMode,
                SetOverride = SetNewRuleImplementationModeOverride
            },
            new()
            {
                Key = DeviceSpecificSettingKeys.RerouteToExternalTicketSystem,
                LabelTextKey = "dss_reroute_to_external_ticket_system",
                HelpTextKey = HelpKey("dss_reroute_to_external_ticket_system"),
                Kind = DeviceSpecificFieldKind.SingleSelect,
                Options = ExternalTicketSystemOptions,
                MaxLevel = DeviceSpecificScopeType.Management,
                Read = s => s.RerouteToExternalTicketSystem == ExternalTicketSystemKind.Undefined ? "" : s.RerouteToExternalTicketSystem.ToString(),
                SetOverride = SetExtTicketSystemOverride
            },
            new()
            {
                Key = DeviceSpecificSettingKeys.SecurityProfiles,
                LabelTextKey = "dss_security_profiles",
                HelpTextKey = "H5197",
                Kind = DeviceSpecificFieldKind.StringList,
                MinLevel = DeviceSpecificScopeType.DeviceType,
                MaxLevel = DeviceSpecificScopeType.Management,
                Read = s => string.Join(kListSeparator, s.SecurityProfiles),
                SetOverride = (changes, value) => changes.Set(DeviceSpecificSettingKeys.SecurityProfiles,
                    ParseStringList(value).Where(entry => entry.Length > 0).ToList())
            },
            TextField(DeviceSpecificSettingKeys.OwnerIdCustomFieldName, "dss_owner_id_custom_field_name", s => s.OwnerIdCustomFieldName, maxLevel: DeviceSpecificScopeType.Management),
            TextField(DeviceSpecificSettingKeys.ChangeIdCustomFieldName, "dss_change_id_custom_field_name", s => s.ChangeIdCustomFieldName, maxLevel: DeviceSpecificScopeType.Management),
            TextField(DeviceSpecificSettingKeys.ManagementTimeZone, "dss_management_time_zone", s => s.ManagementTimeZone, maxLevel: DeviceSpecificScopeType.Management),
            TextField(DeviceSpecificSettingKeys.ImporterHostName, "dss_importer_host_name", s => s.ImporterHostName, maxLevel: DeviceSpecificScopeType.Management),
            BoolField(DeviceSpecificSettingKeys.SshLegacyKeyExchange, "dss_ssh_legacy_key_exchange", s => s.SshLegacyKeyExchange,
                DeviceSpecificScopeType.Management),
            BoolField(DeviceSpecificSettingKeys.AutoPlanImplementation, "dss_auto_plan_implementation", s => s.AutoPlanImplementation),
            BoolField(DeviceSpecificSettingKeys.AutoPlanImplementationForRules, "dss_auto_plan_implementation_for_rules", s => s.AutoPlanImplementationForRules),
            BoolField(DeviceSpecificSettingKeys.AutoCompletePlanning, "dss_auto_complete_planning", s => s.AutoCompletePlanning),
            BoolField(DeviceSpecificSettingKeys.IgnoreInWorkflows, "dss_ignore_in_workflows", s => s.IgnoreInWorkflows),
            BoolField(DeviceSpecificSettingKeys.ModellingCreateAppZones, "dss_modelling_create_app_zones", s => s.ModellingCreateAppZones,
                DeviceSpecificScopeType.Management),
            BoolField(DeviceSpecificSettingKeys.ModellingImplementNetworkAreaObjects, "dss_modelling_implement_network_area_objects", s => s.ModellingImplementNetworkAreaObjects,
                DeviceSpecificScopeType.Management),
            BoolField(DeviceSpecificSettingKeys.ModellingDynIpLabelsVisibleAsGroups, "dss_modelling_dyn_ip_labels_visible_as_groups", s => s.ModellingDynIpLabelsVisibleAsGroups,
                DeviceSpecificScopeType.Management),
            EnumField(DeviceSpecificSettingKeys.ModellingConnectionIdField, "dss_modelling_connection_id_field", s => s.ModellingConnectionIdField,
                EnumOptions(
                    (ProvisioningConnectionIdField.Name, "name"),
                    (ProvisioningConnectionIdField.Comment, "comment"),
                    (ProvisioningConnectionIdField.CustomField, "dss_opt_custom_field")), maxLevel: DeviceSpecificScopeType.Management),
            TextField(DeviceSpecificSettingKeys.ModellingConnectionIdTemplate, "dss_modelling_connection_id_template", s => s.ModellingConnectionIdTemplate,
                maxLevel: DeviceSpecificScopeType.Management),
            ExcludedObjectTypesField(),
            BoolField(DeviceSpecificSettingKeys.ResolveServiceGroups, "dss_resolve_service_groups", s => s.ResolveServiceGroups,
                DeviceSpecificScopeType.Management, notForLabelWriters: true),
            TextField(DeviceSpecificSettingKeys.Templates, "dss_templates", s => s.Templates, DeviceSpecificFieldKind.TemplateText,
                minLevel: DeviceSpecificScopeType.DeviceType, maxLevel: DeviceSpecificScopeType.DeviceType),
            DefaultOwnerField(),
            .. RequestFields(),
            .. FirewallWriteFields(),
            .. SecureChangeConnectionFields(),
            .. SecureChangeTemplateFields(),
        ];

        /// <summary>Text key of the label of a firewall write operation, e.g. "dss_fw_op_host_create".</summary>
        public static string OperationTextKey(FirewallWriteOperation operation) => SnakeCaseTextKey("dss_fw_op", operation.ToString());

        /// <summary>Text key of the label of a SecureChange task type, e.g. "dss_sc_task_access_request".</summary>
        public static string SecureChangeTaskTextKey(SCTaskType taskType) => SnakeCaseTextKey("dss_sc_task", taskType.ToString());

        /// <summary>Appends a CamelCase name to a prefix in snake case, e.g. "dss_fw_op" and "HostCreate" to "dss_fw_op_host_create".</summary>
        private static string SnakeCaseTextKey(string prefix, string name)
        {
            System.Text.StringBuilder textKey = new(prefix);
            foreach (char character in name)
            {
                if (char.IsUpper(character))
                {
                    textKey.Append('_');
                }
                textKey.Append(char.ToLowerInvariant(character));
            }
            return textKey.ToString();
        }

        /// <summary>
        /// Owner of the generic config items whose owner cannot be determined, one per generic device type.
        /// </summary>
        private static DeviceSpecificFieldDefinition DefaultOwnerField() => new()
        {
            Key = DeviceSpecificSettingKeys.DefaultOwner,
            LabelTextKey = "dss_default_owner",
            HelpTextKey = HelpKey("dss_default_owner"),
            Kind = DeviceSpecificFieldKind.Owner,
            MinLevel = DeviceSpecificScopeType.DeviceType,
            MaxLevel = DeviceSpecificScopeType.DeviceType,
            GenericDevicesOnly = true,
            RequiredModule = Module.GenericRecertification,
            Read = s => s.DefaultOwner is int ownerId ? ObjectKey(ownerId) : "",
            SetOverride = (changes, value) => SetIdOverride(DeviceSpecificSettingKeys.DefaultOwner, changes, value)
        };

        /// <summary>
        /// Fields of the external requests of a management: response timeout and retries, for Tufin SecureChange and
        /// firewall writes alike. Requests run per management, so they are set up to the management.
        /// </summary>
        private static List<DeviceSpecificFieldDefinition> RequestFields() =>
        [
            NumberField(DeviceSpecificSettingKeys.RequestResponseTimeout, "dss_request_response_timeout", s => s.RequestResponseTimeout),
            NumberField(DeviceSpecificSettingKeys.RequestMaxAttempts, "dss_request_max_attempts", s => s.RequestMaxAttempts),
            NumberField(DeviceSpecificSettingKeys.RequestCyclesBetweenAttempts, "dss_request_cycles_between_attempts", s => s.RequestCyclesBetweenAttempts)
        ];

        /// <summary>
        /// Fields of the firewall write library: certificate checks, policy installation and object deletion, then endpoint and body
        /// template per operation. Endpoints and templates show the default shipped for the device type while empty.
        /// </summary>
        private static List<DeviceSpecificFieldDefinition> FirewallWriteFields()
        {
            List<DeviceSpecificFieldDefinition> fields =
            [
                BoolField(FirewallWriteSettingKeys.CheckCertificates, "dss_fw_write_check_certificates", s => s.FwWriteCheckCertificates,
                    DeviceSpecificScopeType.Management, DeviceSpecificFieldSection.FirewallWrite),
                BoolField(FirewallWriteSettingKeys.InstallPolicy, "dss_fw_write_install_policy", s => s.FwWriteInstallPolicy,
                    section: DeviceSpecificFieldSection.FirewallWrite),
                BoolField(FirewallWriteSettingKeys.DeleteObjects, "dss_fw_write_delete_objects", s => s.FwWriteDeleteObjects,
                    section: DeviceSpecificFieldSection.FirewallWrite)
            ];
            foreach (FirewallWriteOperation operation in Enum.GetValues<FirewallWriteOperation>())
            {
                fields.Add(FirewallWriteField(FirewallWriteSettingKeys.Endpoints[operation], operation, DeviceSpecificFieldKind.FirewallEndpoint,
                    s => s.FwWriteEndpoints, deviceTypeId => deviceTypeId is int id ? FirewallWriteDefaults.GetEndpoint(id, operation) : null));
                fields.Add(FirewallWriteField(FirewallWriteSettingKeys.Templates[operation], operation, DeviceSpecificFieldKind.FirewallTemplate,
                    s => s.FwWriteTemplates, deviceTypeId => deviceTypeId is int id ? FirewallWriteDefaults.GetTemplate(id, operation) : null));
            }
            return fields;
        }

        /// <summary>
        /// Fields of the connection to Tufin SecureChange, offered from Global down to the management like the templates.
        /// </summary>
        private static List<DeviceSpecificFieldDefinition> SecureChangeConnectionFields() =>
        [
            new()
            {
                Key = DeviceSpecificSettingKeys.ScUrl,
                LabelTextKey = "dss_sc_url",
                HelpTextKey = HelpKey("dss_sc_url"),
                Kind = DeviceSpecificFieldKind.Text,
                Section = DeviceSpecificFieldSection.SecureChange,
                MaxLevel = DeviceSpecificScopeType.Management,
                Read = s => s.ScUrl,
                SetOverride = (changes, value) => changes.Set(DeviceSpecificSettingKeys.ScUrl, value.Trim())
            },
            new()
            {
                Key = DeviceSpecificSettingKeys.ScCredential,
                LabelTextKey = "dss_sc_credential",
                HelpTextKey = HelpKey("dss_sc_credential"),
                Kind = DeviceSpecificFieldKind.Credential,
                Section = DeviceSpecificFieldSection.SecureChange,
                MaxLevel = DeviceSpecificScopeType.Management,
                Read = s => s.ScCredential?.ToString(CultureInfo.InvariantCulture) ?? "",
                SetOverride = (changes, value) => SetIdOverride(DeviceSpecificSettingKeys.ScCredential, changes, value)
            },
            BoolField(DeviceSpecificSettingKeys.ScLookupRequesterId, "dss_sc_lookup_requester_id", s => s.ScLookupRequesterId,
                DeviceSpecificScopeType.Management, DeviceSpecificFieldSection.SecureChange)
        ];

        /// <summary>
        /// Fields of the Tufin SecureChange ticket templates: one per task type and template part, offered from Global down to
        /// the management. Templates show the shipped default while empty; most parts have none.
        /// </summary>
        private static IEnumerable<DeviceSpecificFieldDefinition> SecureChangeTemplateFields() =>
            SecureChangeTemplateSettingKeys.Keys.Select(entry => SecureChangeTemplateField(entry.Value, entry.Key.TaskType, entry.Key.Part));

        private static DeviceSpecificFieldDefinition SecureChangeTemplateField(DeviceSpecificSettingKey<string> key, SCTaskType taskType,
            SecureChangeTemplatePart part)
        {
            string textKey = SecureChangeTemplatePartTextKeys[part];
            return new()
            {
                Key = key,
                LabelTextKey = textKey,
                LabelDetailTextKey = SecureChangeTaskTextKey(taskType),
                HelpTextKey = HelpKey(textKey),
                Kind = DeviceSpecificFieldKind.SecureChangeTemplate,
                Section = DeviceSpecificFieldSection.SecureChange,
                MaxLevel = DeviceSpecificScopeType.Management,
                ShippedDefault = _ => SCTemplateDefaults.Get(taskType, part),
                Read = s => (string)key.DtoGetter!(s),
                SetOverride = (changes, value) => changes.Set(key, value)
            };
        }

        private static DeviceSpecificFieldDefinition FirewallWriteField(DeviceSpecificSettingKey<string> key, FirewallWriteOperation operation,
            DeviceSpecificFieldKind kind, Func<GlobalDeviceSpecificSettings, Dictionary<FirewallWriteOperation, string>> store,
            Func<int?, string?> shippedDefault)
        {
            string textKey = kind == DeviceSpecificFieldKind.FirewallEndpoint ? "dss_fw_write_endpoint" : "dss_fw_write_template";
            return new()
            {
                Key = key,
                LabelTextKey = textKey,
                LabelDetailTextKey = OperationTextKey(operation),
                HelpTextKey = HelpKey(textKey),
                Kind = kind,
                Section = DeviceSpecificFieldSection.FirewallWrite,
                FirewallWriteOnly = true,
                MinLevel = DeviceSpecificScopeType.DeviceType,
                ShippedDefault = shippedDefault,
                Read = s => store(s).GetValueOrDefault(operation, ""),
                SetOverride = (changes, value) => changes.Set(key, ValidateFirewallWriteValue(key, value))
            };
        }

        /// <summary>
        /// Endpoints must have the form "METHOD path"; an empty value stands for the shipped default. Checked by the value
        /// rules shared with the import.
        /// </summary>
        private static string ValidateFirewallWriteValue(DeviceSpecificSettingKey<string> key, string value) =>
            (string)DeviceSpecificSettingValueRules.Normalize(key, value);

        /// <summary>
        /// The endpoint value after its method or path was changed in the editor. While the value is empty, the part that
        /// was not changed is taken from the shipped default, so changing one part takes the default over for editing.
        /// </summary>
        /// <param name="value">Current value; empty stands for the shipped default.</param>
        /// <param name="shippedDefault">Default shipped for the device type, if any.</param>
        /// <param name="method">New method, or null if the path was changed.</param>
        /// <param name="path">New path, or null if the method was changed.</param>
        public static string ChangeEndpoint(string value, string? shippedDefault, string? method = null, string? path = null)
        {
            string baseValue = string.IsNullOrWhiteSpace(value) ? shippedDefault ?? "" : value;
            (string currentMethod, string currentPath) = FirewallWriteEndpoint.SplitSetting(baseValue);
            return FirewallWriteEndpoint.CombineSetting(method ?? currentMethod, path ?? currentPath);
        }

        /// <summary>Returns the field definition of a setting key, or null if the key is not edited in the UI.</summary>
        public static DeviceSpecificFieldDefinition? FindField(DeviceSpecificSettingKey key) => Fields.FirstOrDefault(f => f.Key == key);

        /// <summary>Fields offered at the given node, honouring the level range and the Fortinet restriction.</summary>
        public static IEnumerable<DeviceSpecificFieldDefinition> FieldsFor(DeviceSpecificNode node) =>
            Fields.Where(f => f.AppliesTo(node));

        /// <summary>Splits a comma separated list, keeping empty entries so half-filled editor rows survive a re-render.</summary>
        public static List<string> ParseStringList(string value) =>
            value.Length == 0 ? [] : [.. value.Split(kListSeparator, StringSplitOptions.TrimEntries)];

        /// <summary>Creates the settings DTO of a scope type holding only the compiled defaults.</summary>
        public static GlobalDeviceSpecificSettings CreateDefaults(DeviceSpecificScopeType scopeType) => scopeType switch
        {
            DeviceSpecificScopeType.Global => new GlobalDeviceSpecificSettings(),
            DeviceSpecificScopeType.DeviceType => new DeviceTypeDeviceSpecificSettings(),
            DeviceSpecificScopeType.Management => new ManagementDeviceSpecificSettings(),
            DeviceSpecificScopeType.Gateway => new GatewayDeviceSpecificSettings(),
            _ => throw new ArgumentOutOfRangeException(nameof(scopeType), scopeType, "A defined device specific settings scope type is required.")
        };

        /// <summary>
        /// Builds the Global / DeviceType / Management / Gateway tree from the real managements and their gateways.
        /// Every tree node is linked to its persisted device specific settings node if one exists, otherwise it has NodeId 0.
        /// Hidden managements and pure routing device types are left out.
        /// </summary>
        public static DeviceSpecificNode BuildHierarchy(IEnumerable<Management> managements, IEnumerable<DeviceSpecificSettingsScope> persistedScopes)
        {
            Dictionary<(DeviceSpecificScopeType, string), DeviceSpecificSettingsScope> persisted =
                persistedScopes.ToDictionary(scope => (scope.ScopeType, scope.ObjectKey));

            DeviceSpecificNode global = NewNode(persisted, DeviceSpecificScopePath.Global(), GlobalDisplayName, null, false);

            IEnumerable<IGrouping<int, Management>> byDeviceType = managements
                .Where(m => !m.HideInUi && !m.DeviceType.IsPureRoutingDevice)
                .GroupBy(m => m.DeviceType.Id)
                .OrderBy(group => group.First().DeviceType.NameVersion(), StringComparer.OrdinalIgnoreCase);

            foreach (IGrouping<int, Management> group in byDeviceType)
            {
                DeviceType deviceType = group.First().DeviceType;
                bool isFortinet = deviceType.Manufacturer == FortinetManufacturer;
                DeviceSpecificNode deviceTypeNode = NewNode(persisted, DeviceSpecificScopePath.ForDeviceType(deviceType),
                    deviceType.NameVersion(), global, isFortinet, deviceType.Id);

                foreach (Management management in group.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase))
                {
                    DeviceSpecificNode managementNode = NewNode(persisted, DeviceSpecificScopePath.ForManagement(management),
                        management.Name, deviceTypeNode, isFortinet, deviceType.Id);

                    foreach (Device device in management.Devices.OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase))
                    {
                        NewNode(persisted, DeviceSpecificScopePath.ForGateway(management, device), device.Name ?? ObjectKey(device.Id), managementNode, isFortinet,
                            deviceType.Id);
                    }
                }
            }
            return global;
        }

        /// <summary>Finds the tree node for a scope, matched by scope type and object key.</summary>
        public static DeviceSpecificNode? FindNode(DeviceSpecificNode root, DeviceSpecificSettingsScope scope) =>
            root.SelfAndDescendants().FirstOrDefault(n => n.Level == scope.ScopeType && n.Scope.ObjectKey == scope.ObjectKey);

        private static string ObjectKey(int id) => id.ToString(System.Globalization.CultureInfo.InvariantCulture);

        private static DeviceSpecificNode NewNode(
            Dictionary<(DeviceSpecificScopeType, string), DeviceSpecificSettingsScope> persisted,
            DeviceSpecificScopePath path,
            string name,
            DeviceSpecificNode? parent,
            bool isFortinet,
            int? deviceTypeId = null)
        {
            DeviceSpecificSettingsScope scope = persisted.TryGetValue((path.ScopeType, path.ObjectKey), out DeviceSpecificSettingsScope? stored)
                ? stored
                : new() { ScopeType = path.ScopeType, ObjectKey = path.ObjectKey, DisplayName = name };

            DeviceSpecificNode node = new()
            {
                Scope = scope,
                Path = path,
                Name = name,
                Parent = parent,
                IsFortinet = isFortinet,
                DeviceTypeId = deviceTypeId
            };
            parent?.Children.Add(node);
            return node;
        }

        private static DeviceSpecificFieldDefinition EnumField<TEnum>(
            DeviceSpecificSettingKey<TEnum> key,
            string textKey,
            Func<GlobalDeviceSpecificSettings, TEnum> get,
            IReadOnlyList<DeviceSpecificFieldOption> options,
            DeviceSpecificScopeType minLevel = DeviceSpecificScopeType.Global,
            DeviceSpecificScopeType maxLevel = DeviceSpecificScopeType.Gateway) where TEnum : struct, Enum => new()
            {
                Key = key,
                LabelTextKey = textKey,
                HelpTextKey = HelpKey(textKey),
                Kind = DeviceSpecificFieldKind.SingleSelect,
                Options = options,
                MinLevel = minLevel,
                MaxLevel = maxLevel,
                Read = s => get(s).ToString(),
                SetOverride = (changes, value) => changes.Set(key, Enum.Parse<TEnum>(value))
            };

        private static DeviceSpecificFieldDefinition TextField(
            DeviceSpecificSettingKey<string> key,
            string textKey,
            Func<GlobalDeviceSpecificSettings, string> get,
            DeviceSpecificFieldKind kind = DeviceSpecificFieldKind.Text,
            DeviceSpecificScopeType minLevel = DeviceSpecificScopeType.Global,
            bool fortinetOnly = false,
            DeviceSpecificScopeType maxLevel = DeviceSpecificScopeType.Gateway) => new()
            {
                Key = key,
                LabelTextKey = textKey,
                HelpTextKey = HelpKey(textKey),
                Kind = kind,
                MinLevel = minLevel,
                MaxLevel = maxLevel,
                FortinetOnly = fortinetOnly,
                Read = get,
                SetOverride = (changes, value) => changes.Set(key, (string)DeviceSpecificSettingValueRules.Normalize(key, value))
            };

        /// <summary>
        /// Creates the field of the modelling object types excluded from the variance analysis and from provisioning, one
        /// type name per row; unknown names are refused.
        /// </summary>
        private static DeviceSpecificFieldDefinition ExcludedObjectTypesField() => new()
        {
            Key = DeviceSpecificSettingKeys.ProvisioningExcludedObjectTypes,
            LabelTextKey = "dss_provisioning_excluded_object_types",
            HelpTextKey = HelpKey("dss_provisioning_excluded_object_types"),
            Kind = DeviceSpecificFieldKind.StringList,
            MaxLevel = DeviceSpecificScopeType.Management,
            Read = s => string.Join(kListSeparator, s.ProvisioningExcludedObjectTypes),
            SetOverride = (changes, value) => changes.Set(DeviceSpecificSettingKeys.ProvisioningExcludedObjectTypes,
                ValidateObjectTypeNames(ParseStringList(value).Where(entry => entry.Length > 0).Distinct().ToList()))
        };

        /// <summary>Checks that every entry is the name of a modelling object type that can be excluded from provisioning.</summary>
        /// <exception cref="ArgumentException">Thrown for an entry that names no excludable modelling object type.</exception>
        public static List<string> ValidateObjectTypeNames(List<string> entries)
        {
            List<string> allowed = [.. GlobalDeviceSpecificSettings.ExcludableObjectTypes.Select(objectType => objectType.ToString())];
            List<string> invalid = [.. entries.Where(entry => !allowed.Contains(entry, StringComparer.Ordinal))];
            if (invalid.Count > 0)
            {
                throw new ArgumentException($"Object types that cannot be excluded: {string.Join(", ", invalid)}. Allowed: {string.Join(", ", allowed)}.",
                    DeviceSpecificSettingKeys.ProvisioningExcludedObjectTypes.DatabaseKey);
            }
            return entries;
        }

        /// <summary>Creates the LayerGuard section name field with its template validation.</summary>
        private static DeviceSpecificFieldDefinition CheckPointLayerGuardSectionNameTemplateField() => new()
        {
            Key = DeviceSpecificSettingKeys.CheckPointLayerGuardSectionNameTemplate,
            LabelTextKey = "dss_cp_layer_guard_section_name_template",
            HelpTextKey = HelpKey("dss_cp_layer_guard_section_name_template"),
            Kind = DeviceSpecificFieldKind.Text,
            Read = settings => settings.CheckPointLayerGuardSectionNameTemplate,
            SetOverride = (changes, value) => changes.Set(
                DeviceSpecificSettingKeys.CheckPointLayerGuardSectionNameTemplate,
                ValidateCheckPointLayerGuardSectionNameTemplate(value))
        };

        /// <summary>
        /// Creates a ruleset name format field ({name}, {id} of the app), set from Global down to the management, with the
        /// format validation shared with the import.
        /// </summary>
        private static DeviceSpecificFieldDefinition RulesetNameFormatField(DeviceSpecificSettingKey<string> key, string textKey,
            Func<GlobalDeviceSpecificSettings, string> get) => new()
            {
                Key = key,
                LabelTextKey = textKey,
                HelpTextKey = HelpKey(textKey),
                Kind = DeviceSpecificFieldKind.Text,
                MaxLevel = DeviceSpecificScopeType.Management,
                Read = get,
                SetOverride = (changes, value) => changes.Set(key, (string)DeviceSpecificSettingValueRules.Normalize(key, value))
            };
        /// <summary>Creates the LayerGuard zone-name substring replacement field.</summary>
        private static DeviceSpecificFieldDefinition CheckPointLayerGuardZoneNameReplacementsField() => new()
        {
            Key = DeviceSpecificSettingKeys.CheckPointLayerGuardZoneNameReplacements,
            LabelTextKey = "dss_cp_layer_guard_zone_name_replacements",
            HelpTextKey = HelpKey("dss_cp_layer_guard_zone_name_replacements"),
            Kind = DeviceSpecificFieldKind.CheckPointLayerGuardZoneNameReplacements,
            Read = settings => CheckPointLayerGuardZoneNameReplacementsEditorValue.Serialize(
                settings.CheckPointLayerGuardZoneNameReplacements),
            SetOverride = (changes, value) => changes.Set(
                DeviceSpecificSettingKeys.CheckPointLayerGuardZoneNameReplacements,
                CheckPointLayerGuardZoneNameReplacementsEditorValue.ToDictionary(value))
        };

        /// <summary>Checks the template with the value rules shared with the import.</summary>
        private static string ValidateCheckPointLayerGuardSectionNameTemplate(string value) =>
            (string)DeviceSpecificSettingValueRules.Normalize(DeviceSpecificSettingKeys.CheckPointLayerGuardSectionNameTemplate, value);

        private static DeviceSpecificFieldDefinition BoolField(
            DeviceSpecificSettingKey<bool> key,
            string textKey,
            Func<GlobalDeviceSpecificSettings, bool> get,
            DeviceSpecificScopeType maxLevel = DeviceSpecificScopeType.Gateway,
            DeviceSpecificFieldSection section = DeviceSpecificFieldSection.General,
            bool notForLabelWriters = false) => new()
            {
                Key = key,
                LabelTextKey = textKey,
                HelpTextKey = HelpKey(textKey),
                Kind = DeviceSpecificFieldKind.SingleSelect,
                Options = BoolOptions,
                MaxLevel = maxLevel,
                Section = section,
                FirewallWriteOnly = section == DeviceSpecificFieldSection.FirewallWrite,
                NotForLabelWriters = notForLabelWriters,
                Read = s => get(s).ToString(),
                SetOverride = (changes, value) => changes.Set(key, bool.Parse(value))
            };

        /// <summary>A whole number of at least the minimum of the shared value rules, set from Global down to the management.</summary>
        private static DeviceSpecificFieldDefinition NumberField(
            DeviceSpecificSettingKey<int> key,
            string textKey,
            Func<GlobalDeviceSpecificSettings, int> get) => NumberField(key, textKey, get, DeviceSpecificSettingValueRules.MinimumNumber(key));

        private static DeviceSpecificFieldDefinition NumberField(
            DeviceSpecificSettingKey<int> key,
            string textKey,
            Func<GlobalDeviceSpecificSettings, int> get,
            int minimum) => new()
            {
                Key = key,
                LabelTextKey = textKey,
                HelpTextKey = HelpKey(textKey),
                Kind = DeviceSpecificFieldKind.Number,
                Section = DeviceSpecificFieldSection.ExternalRequests,
                MinimumNumber = minimum,
                MaxLevel = DeviceSpecificScopeType.Management,
                Read = s => get(s).ToString(CultureInfo.InvariantCulture),
                SetOverride = (changes, value) => changes.Set(key, ParseNumber(key, value, minimum))
            };

        /// <summary>Parses the editor value of a number field.</summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is no whole number of at least the minimum.</exception>
        public static int ParseNumber(DeviceSpecificSettingKey key, string value, int minimum)
        {
            if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int number) || number < minimum)
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, $"Setting '{key.DatabaseKey}' requires a whole number of at least {minimum}.");
            }
            return number;
        }

        /// <summary>An empty selection means undefined, which is never stored, so the level inherits instead.</summary>
        private static void SetExtTicketSystemOverride(DeviceSpecificSettingsChangeSet changes, string value)
        {
            if (value.Length == 0)
            {
                changes.Remove(DeviceSpecificSettingKeys.RerouteToExternalTicketSystem);
            }
            else
            {
                changes.Set(DeviceSpecificSettingKeys.RerouteToExternalTicketSystem, Enum.Parse<ExternalTicketSystemKind>(value));
            }
        }

        /// <summary>Undefined, which follows the implementation mode for rules, is shown as the empty option.</summary>
        private static string ReadNewRuleImplementationMode(GlobalDeviceSpecificSettings settings)
        {
            return settings.ImplementationModeForNewRules == ProvisioningNewRuleImplementationMode.Undefined
                ? ""
                : settings.ImplementationModeForNewRules.ToString();
        }

        /// <summary>An empty selection means undefined, which is never stored, so the level inherits instead.</summary>
        private static void SetNewRuleImplementationModeOverride(DeviceSpecificSettingsChangeSet changes, string value)
        {
            if (value.Length == 0)
            {
                changes.Remove(DeviceSpecificSettingKeys.ImplementationModeForNewRules);
                return;
            }
            changes.Set(DeviceSpecificSettingKeys.ImplementationModeForNewRules, Enum.Parse<ProvisioningNewRuleImplementationMode>(value));
        }

        /// <summary>An empty selection means undefined, which is never stored, so the level inherits instead.</summary>
        private static void SetIdOverride(DeviceSpecificSettingKey<int?> key, DeviceSpecificSettingsChangeSet changes, string value)
        {
            if (value.Length == 0)
            {
                changes.Remove(key);
            }
            else
            {
                changes.Set(key, (int?)int.Parse(value, CultureInfo.InvariantCulture));
            }
        }

        /// <summary>
        /// Selectable default owners: the active ones, without the super owner (ID 0). The stored owner stays in the list if
        /// it was deactivated or cannot be read, so the editor still shows it.
        /// </summary>
        public static List<FwoOwner> OwnerOptions(IEnumerable<FwoOwner> owners, string currentValue)
        {
            List<FwoOwner> options = [.. owners.Where(owner => owner.Id > 0 && (owner.Active || ObjectKey(owner.Id) == currentValue))];
            if (currentValue.Length > 0 && !options.Exists(owner => ObjectKey(owner.Id) == currentValue))
            {
                options.Add(new FwoOwner { Id = int.Parse(currentValue, CultureInfo.InvariantCulture), Name = currentValue });
            }
            return options;
        }

        /// <summary>
        /// Selectable credentials as (ID, display name), without key pairs, which cannot log in with a password. A stored
        /// ID that is not offered, e.g. not readable for the user, stays selectable so the editor still shows it.
        /// </summary>
        public static List<(string Value, string Name)> CredentialOptions(IEnumerable<Credential> credentials, string currentValue)
        {
            List<(string Value, string Name)> options = [.. credentials.Where(credential => !credential.IsKeyPair)
                .Select(credential => (credential.Id.ToString(CultureInfo.InvariantCulture), credential.Name))];
            if (currentValue.Length > 0 && !options.Any(option => option.Value == currentValue))
            {
                options.Add((currentValue, currentValue));
            }
            return options;
        }

        /// <summary>Maps labels to the sorted device specific settings help entries.</summary>
        private static string HelpKey(string textKey) =>
            HelpTextKeys.TryGetValue(textKey, out string? helpKey)
                ? helpKey : throw new ArgumentException($"Missing help for {textKey}", nameof(textKey));

        /// <summary>Builds the option list of a select field from the real data-layer enum members.</summary>
        private static List<DeviceSpecificFieldOption> EnumOptions<TEnum>(params (TEnum Value, string TextKey)[] entries) where TEnum : struct, Enum =>
            [.. entries.Select(e => new DeviceSpecificFieldOption(e.Value.ToString(), e.TextKey))];

    }
}
