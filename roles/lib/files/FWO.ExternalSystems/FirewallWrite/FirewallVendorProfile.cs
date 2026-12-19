namespace FWO.ExternalSystems.FirewallWrite
{
    /// <summary>
    /// Vendor-specific words rendered into rule and object placeholders: the "any" service, rule actions, logging values
    /// and object name restrictions. There is deliberately no "any" network object: a rule side without elements is not
    /// widened to any, it fails.
    /// </summary>
    public sealed record FirewallVendorProfile(
        string AnyServiceName,
        string AcceptAction,
        string DropAction,
        string LogOn,
        string LogOff,
        bool ReplaceSlashInNames,
        bool ReferencesObjectsByAddress)
    {
        private const string kSlash = "/";
        private const string kSlashReplacement = "_";
        private const string kEscapedSlash = "\\/";
        private const char kVdomSeparator = '_';
        private const string kDefaultVdom = "root";
        private const string kFwoRuleCollectionGroup = "FWO";

        private const string kCheckPointPolicyTargets = "Policy Targets";
        private const string kCheckPointAnyTime = "Any";
        private const int kCheckPointMaxTimeNameLength = 11;
        private const string kEnabledField = "enabled";

        private static readonly FirewallVendorProfile CheckPoint = new("Any", "Accept", "Drop", "Log", "None", true, false)
        {
            WritesRules = true,
            AllTargetsInstallOn = kCheckPointPolicyTargets,
            AddressesRulesInImportedLayer = true,
            RuleEnabledField = kEnabledField,
            AnyTimeName = kCheckPointAnyTime,
            MaxTimeNameLength = kCheckPointMaxTimeNameLength
        };
        private static readonly FirewallVendorProfile FortiOs = new("ALL", "accept", "deny", "all", "disable", false, false)
        {
            WritesMembersIndividually = true
        };
        private static readonly FirewallVendorProfile FortiManager = new("ALL", "accept", "deny", "all", "disable", false, false)
        {
            EscapeSlashInUrlNames = true
        };
        private static readonly FirewallVendorProfile OpnSense = new("any", "pass", "block", "1", "0", false, false)
        {
            WritesMembersIndividually = true,
            GroupsHoldAddresses = true
        };
        private static readonly FirewallVendorProfile Azure = new("*", "Allow", "Deny", "", "", false, true)
        {
            DefaultLayerName = kFwoRuleCollectionGroup
        };
        private static readonly FirewallVendorProfile Guardicore = new("Any", "ALLOW", "BLOCK", "", "", false, true)
        {
            IsHostBased = true,
            WritesLabelRules = true,
            AssignsAppLabels = true,
            WritesRules = true,
            NewRulesNeedPosition = false,
            RuleEnabledField = kEnabledField,
            AllowRulebaseName = GuardicoreWriteDefaults.kAllowRulebaseName
        };
        private static readonly FirewallVendorProfile Illumio = new("All Services", "allow", "deny", "", "", false, true)
        {
            IsHostBased = true,
            WritesLabelRules = true,
            AssignsAppLabels = true,
            HostsHoldOneLabelPerKey = true,
            AppLabelScopesRuleSets = true,
            GroupsHoldOnlyTheirAddresses = true,
            WritesRules = true,
            WritesAllProtocolsInOneRule = true,
            SplitsSidesIntoRules = true,
            IsolatesWorkloads = true,
            ResetsTestManagements = true,
            NewRulesNeedPosition = false,
            RuleEnabledField = kEnabledField,
            AllowRulebaseName = IllumioWriteDefaults.kAllowRulebaseName
        };

        /// <summary>Whether a '/' in a name is escaped as "\/" where the name is part of a JSON-RPC url (FortiManager).</summary>
        public bool EscapeSlashInUrlNames { get; init; }

        /// <summary>Whether group members are added and removed with one call per member (FortiOS and OPNsense).</summary>
        public bool WritesMembersIndividually { get; init; }

        /// <summary>
        /// Whether groups hold the members' addresses as CIDR entries instead of references to member objects (OPNsense:
        /// the alias utility changes only literal entries, so groups are created the same way).
        /// </summary>
        public bool GroupsHoldAddresses { get; init; }

        /// <summary>
        /// Whether the firewall enforces its policy on the hosts (Guardicore, Illumio) and writes groups as named address
        /// sets: app roles, app zones and network areas become dynamic IP labels (Guardicore) or IP lists (Illumio) named
        /// "key: value" (see <see cref="FWO.Data.Labelling.DynamicIpLabel"/>), which the variance analysis compares by their
        /// addresses. Network objects exist only as their entries, and there are no service groups. Such a firewall needs
        /// every modelled connection, as there is no network path that leads past it.
        /// </summary>
        public bool IsHostBased { get; init; }

        /// <summary>
        /// Whether rules are written with labels and address sets as sides, all rules of a modelled connection with one
        /// task, found again by the connection marker in their comment (Guardicore) or description (Illumio), in the ruleset
        /// (rule set) of the app of the connection, see <see cref="GuardicoreRulesets"/>.
        /// </summary>
        public bool WritesLabelRules { get; init; }

        /// <summary>
        /// Whether one rule holds all protocols and ports of a modelled connection (Illumio: ingress services of their own
        /// protocol each). Guardicore applies all ports of a rule to all its protocols, so it gets one rule per protocol.
        /// </summary>
        public bool WritesAllProtocolsInOneRule { get; init; }

        /// <summary>
        /// Whether the sides of a modelled connection are split into several rules (Illumio: one rule per combination of a
        /// source and a destination actor set, each with all services), so that the variance analysis compares the rules of
        /// the connection together: their sources and destinations as a whole, and that they are exactly these combinations.
        /// Guardicore writes all sides into each of its rules.
        /// </summary>
        public bool SplitsSidesIntoRules { get; init; }

        /// <summary>
        /// Name the importer gives the rulebases of the allow rules of a vendor that writes label rules, followed by the
        /// ruleset (Guardicore "04 Allow APP-1234", Illumio "3 Allow APP-1234"): FWO writes its rules there only. Null for
        /// other vendors.
        /// </summary>
        public string? AllowRulebaseName { get; init; }

        /// <summary>Whether the App label of an app is assigned to the hosts of its app servers (Guardicore: assets, Illumio: workloads).</summary>
        public bool AssignsAppLabels { get; init; }

        /// <summary>
        /// Whether a host carries at most one label of a key (Illumio: one label per dimension), so that it cannot carry the
        /// App labels of two apps: a host that carries the App label of another app keeps it, and the App label of the app is
        /// not requested for it.
        /// </summary>
        public bool HostsHoldOneLabelPerKey { get; init; }

        /// <summary>
        /// Whether the App label of an app is the scope of the rule set of the app (Illumio): deleting the App label of a
        /// deactivated app only takes it from the hosts, the label itself stays as long as the rule set names it.
        /// </summary>
        public bool AppLabelScopesRuleSets { get; init; }

        /// <summary>
        /// Whether app roles, app zones and network areas hold only their own addresses (Illumio IP lists), not the hosts
        /// carrying them: a further address of a host is no member of such a group. Only the App label is carried by whole
        /// hosts there. Guardicore labels may be assigned to assets, which then carry them with all their addresses.
        /// </summary>
        public bool GroupsHoldOnlyTheirAddresses { get; init; }

        /// <summary>
        /// Whether the modellers of an app may isolate it by the enforcement mode of the workloads carrying its App label
        /// (Illumio: full, back to visibility only), if the device specific setting
        /// <see cref="FWO.Data.DeviceSpecificSettings.DeviceSpecificSettingKeys.OwnerIsolation"/> allows it.
        /// </summary>
        public bool IsolatesWorkloads { get; init; }

        /// <summary>
        /// Whether the objects FWO wrote can be removed from a test management in one go (danger zone of the management
        /// settings), if the device specific setting
        /// <see cref="FWO.Data.DeviceSpecificSettings.DeviceSpecificSettingKeys.TestManagementResetAllowed"/> allows it.
        /// </summary>
        public bool ResetsTestManagements { get; init; }

        /// <summary>
        /// Whether rules are written to the vendor: Check Point, whose new rules get their position from the rule
        /// positioning, Guardicore, whose rules are written to the Allow section, and Illumio, whose rules are written to
        /// the rule set of the app; the rules of other vendors are left to a person.
        /// </summary>
        public bool WritesRules { get; init; }

        /// <summary>
        /// Top-level boolean field of a rule create body that tells whether the rule is enabled, set to false when new rules
        /// are provisioned disabled (see <see cref="FWO.Data.DeviceSpecificSettings.GlobalDeviceSpecificSettings.ProvisionNewRulesDisabled"/>);
        /// null for vendors whose new rules cannot be created disabled by the firewall write library, e.g. Azure, whose
        /// firewall rules have no such flag.
        /// </summary>
        public string? RuleEnabledField { get; init; }

        /// <summary>
        /// Whether a new rule is only written with a calculated position. Not for Guardicore and Illumio: the order of the
        /// allow rules does not matter.
        /// </summary>
        public bool NewRulesNeedPosition { get; init; } = true;

        /// <summary>
        /// Layer used when neither the rule position nor the imported rulebase links name one, instead of the gateway's
        /// rulebase; Azure writes into a rule collection group of its own.
        /// </summary>
        public string? DefaultLayerName { get; init; }

        /// <summary>
        /// Install-on value of a rule that applies to all targets of its policy (Check Point: "Policy Targets"); null for
        /// vendors whose rules have no install-on.
        /// </summary>
        public string? AllTargetsInstallOn { get; init; }

        /// <summary>
        /// Whether an existing rule is modified or deleted in the layer it lies in according to the imported configuration
        /// (Check Point: a rule uid is only valid within its layer); a rule missing in the import is then not written.
        /// </summary>
        public bool AddressesRulesInImportedLayer { get; init; }

        /// <summary>
        /// Time object of a rule that applies at all times (Check Point: "Any"); null for vendors whose rules have no time
        /// object list. A rule without time element gets it, a rule whose time element is removed is set back to it.
        /// </summary>
        public string? AnyTimeName { get; init; }

        /// <summary>
        /// Longest name the vendor accepts for a time object (Check Point: 11 characters); null without limit. A longer
        /// name is refused before anything is sent.
        /// </summary>
        public int? MaxTimeNameLength { get; init; }

        /// <summary>Returns the profile of a vendor family.</summary>
        public static FirewallVendorProfile For(FirewallVendor vendor) => vendor switch
        {
            FirewallVendor.CheckPoint => CheckPoint,
            FirewallVendor.FortiManager => FortiManager,
            FirewallVendor.FortiOs => FortiOs,
            FirewallVendor.OpnSense => OpnSense,
            FirewallVendor.Azure => Azure,
            FirewallVendor.Guardicore => Guardicore,
            FirewallVendor.Illumio => Illumio,
            _ => throw new ArgumentOutOfRangeException(nameof(vendor), vendor, "The device type is not supported by the firewall write library.")
        };

        /// <summary>Returns an object name the vendor accepts.</summary>
        public string NormalizeName(string name) => ReplaceSlashInNames ? name.Replace(kSlash, kSlashReplacement) : name;

        /// <summary>Returns a name as part of a url inside a JSON body, escaped as the vendor requires.</summary>
        public string NameInUrl(string name) => EscapeSlashInUrlNames ? name.Replace(kSlash, kEscapedSlash) : name;

        /// <summary>
        /// Splits a FortiManager gateway name "device_vdom" into device and VDOM. Names without separator use the root VDOM.
        /// </summary>
        public static (string Device, string Vdom) SplitDeviceAndVdom(string gatewayName)
        {
            int separatorIndex = gatewayName.LastIndexOf(kVdomSeparator);
            return separatorIndex <= 0 || separatorIndex == gatewayName.Length - 1
                ? (gatewayName, kDefaultVdom)
                : (gatewayName[..separatorIndex], gatewayName[(separatorIndex + 1)..]);
        }
    }
}
