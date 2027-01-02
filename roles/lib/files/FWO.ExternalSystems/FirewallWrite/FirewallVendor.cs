namespace FWO.ExternalSystems.FirewallWrite
{
    /// <summary>
    /// Vendor API family a device type is written through. Several device types share one family,
    /// e.g. Check Point R8x and MDS, or FortiManager with its ADOMs and FortiGates.
    /// </summary>
    public enum FirewallVendor
    {
        Unsupported,
        CheckPoint,
        FortiManager,
        FortiOs,
        OpnSense,
        Azure,
        Guardicore,
        Illumio
    }

    /// <summary>
    /// Maps the device types (stm_dev_typ ids) supported by the firewall write library to their vendor API family.
    /// </summary>
    public static class FirewallVendors
    {
        public const int kCheckPointR8x = FWO.Data.DeviceTypeIds.kCheckPointR8x;
        public const int kFortiGate5ff = 10;
        public const int kFortiAdom5ff = 11;
        public const int kFortiManager5ff = 12;
        public const int kCheckPointMds = 13;
        public const int kAzure = 19;
        public const int kAzureFirewall = 20;
        public const int kFortiOsManagement = 24;
        public const int kFortiOsGateway = 25;
        public const int kOpnSense = 32;
        public const int kGuardicoreManagement = FWO.Data.DeviceTypeIds.kGuardicoreManagement;
        public const int kGuardicoreGateway = FWO.Data.DeviceTypeIds.kGuardicoreGateway;
        public const int kIllumioManagement = FWO.Data.DeviceTypeIds.kIllumioManagement;
        public const int kIllumioGateway = FWO.Data.DeviceTypeIds.kIllumioGateway;

        private static readonly Dictionary<int, FirewallVendor> VendorByDeviceType = new()
        {
            { kCheckPointR8x, FirewallVendor.CheckPoint },
            { kCheckPointMds, FirewallVendor.CheckPoint },
            { kFortiGate5ff, FirewallVendor.FortiManager },
            { kFortiAdom5ff, FirewallVendor.FortiManager },
            { kFortiManager5ff, FirewallVendor.FortiManager },
            { kFortiOsManagement, FirewallVendor.FortiOs },
            { kFortiOsGateway, FirewallVendor.FortiOs },
            { kOpnSense, FirewallVendor.OpnSense },
            { kAzure, FirewallVendor.Azure },
            { kAzureFirewall, FirewallVendor.Azure },
            { kGuardicoreManagement, FirewallVendor.Guardicore },
            { kGuardicoreGateway, FirewallVendor.Guardicore },
            { kIllumioManagement, FirewallVendor.Illumio },
            { kIllumioGateway, FirewallVendor.Illumio }
        };

        /// <summary>Device type ids the firewall write library can write to.</summary>
        public static IReadOnlyCollection<int> SupportedDeviceTypeIds => VendorByDeviceType.Keys;

        /// <summary>Returns the vendor family of a device type, <see cref="FirewallVendor.Unsupported"/> for all others.</summary>
        public static FirewallVendor FromDeviceTypeId(int deviceTypeId)
        {
            return VendorByDeviceType.GetValueOrDefault(deviceTypeId, FirewallVendor.Unsupported);
        }

        /// <summary>
        /// Whether a management of the device type segments on the hosts and writes groups as named address sets, see
        /// <see cref="FirewallVendorProfile.IsHostBased"/>.
        /// </summary>
        public static bool IsHostBased(int deviceTypeId) => Has(deviceTypeId, profile => profile.IsHostBased);

        /// <summary>Whether rules with labels as sides are written to a management of the device type, see <see cref="FirewallVendorProfile.WritesLabelRules"/>.</summary>
        public static bool WritesLabelRules(int deviceTypeId) => Has(deviceTypeId, profile => profile.WritesLabelRules);

        /// <summary>
        /// Name the importer gives the rulebases of the allow rules of a management of the device type that writes label
        /// rules, see <see cref="FirewallVendorProfile.AllowRulebaseName"/>; the Guardicore name for all other device types.
        /// </summary>
        public static string AllowRulebaseName(int deviceTypeId)
        {
            FirewallVendor vendor = FromDeviceTypeId(deviceTypeId);
            string? name = vendor == FirewallVendor.Unsupported ? null : FirewallVendorProfile.For(vendor).AllowRulebaseName;
            return name ?? GuardicoreWriteDefaults.kAllowRulebaseName;
        }

        /// <summary>
        /// Whether a rule of a management of the device type lies in another policy section than the one FWO writes its label
        /// rules to (Guardicore: Allow; Illumio: the allow rules), by the name the import gives its rulebase. FWO neither
        /// writes nor deletes such rules, so they are no implementation of a connection even if they carry its marker. A rule
        /// without rulebase name counts as inside, as do all rules of device types FWO writes no label rules to.
        /// </summary>
        /// <param name="deviceTypeId">Device type of the management.</param>
        /// <param name="rulebaseName">Name of the rulebase of the rule, null or empty if unknown.</param>
        public static bool IsOutsideWrittenSection(int deviceTypeId, string? rulebaseName) =>
            WritesLabelRules(deviceTypeId) && !string.IsNullOrEmpty(rulebaseName)
                && !GuardicoreWriteDefaults.IsAllowRulebase(rulebaseName, AllowRulebaseName(deviceTypeId));

        /// <summary>Whether the App label of an app is assigned to its hosts on a management of the device type, see <see cref="FirewallVendorProfile.AssignsAppLabels"/>.</summary>
        public static bool AssignsAppLabels(int deviceTypeId) => Has(deviceTypeId, profile => profile.AssignsAppLabels);

        /// <summary>Whether a host carries at most one label of a key on a management of the device type, see <see cref="FirewallVendorProfile.HostsHoldOneLabelPerKey"/>.</summary>
        public static bool HostsHoldOneLabelPerKey(int deviceTypeId) => Has(deviceTypeId, profile => profile.HostsHoldOneLabelPerKey);

        /// <summary>Whether the App label scopes the rule set of the app on a management of the device type, see <see cref="FirewallVendorProfile.AppLabelScopesRuleSets"/>.</summary>
        public static bool AppLabelScopesRuleSets(int deviceTypeId) => Has(deviceTypeId, profile => profile.AppLabelScopesRuleSets);

        /// <summary>Whether groups hold only their own addresses on a management of the device type, see <see cref="FirewallVendorProfile.GroupsHoldOnlyTheirAddresses"/>.</summary>
        public static bool GroupsHoldOnlyTheirAddresses(int deviceTypeId) => Has(deviceTypeId, profile => profile.GroupsHoldOnlyTheirAddresses);

        /// <summary>Whether the sides of a connection are split into several rules on a management of the device type, see <see cref="FirewallVendorProfile.SplitsSidesIntoRules"/>.</summary>
        public static bool SplitsSidesIntoRules(int deviceTypeId) => Has(deviceTypeId, profile => profile.SplitsSidesIntoRules);

        /// <summary>Whether apps may be isolated on a management of the device type, see <see cref="FirewallVendorProfile.IsolatesWorkloads"/>.</summary>
        public static bool IsolatesWorkloads(int deviceTypeId) => Has(deviceTypeId, profile => profile.IsolatesWorkloads);

        /// <summary>Whether FWO's objects may be removed from a test management of the device type, see <see cref="FirewallVendorProfile.ResetsTestManagements"/>.</summary>
        public static bool ResetsTestManagements(int deviceTypeId) => Has(deviceTypeId, profile => profile.ResetsTestManagements);

        private static bool Has(int deviceTypeId, Func<FirewallVendorProfile, bool> capability)
        {
            FirewallVendor vendor = FromDeviceTypeId(deviceTypeId);
            return vendor != FirewallVendor.Unsupported && capability(FirewallVendorProfile.For(vendor));
        }

        /// <summary>Whether rules are written to a management of the device type, see <see cref="FirewallVendorProfile.WritesRules"/>.</summary>
        public static bool WritesRules(int deviceTypeId)
        {
            FirewallVendor vendor = FromDeviceTypeId(deviceTypeId);
            return vendor != FirewallVendor.Unsupported && FirewallVendorProfile.For(vendor).WritesRules;
        }

        /// <summary>
        /// Whether time objects and the time of rules are written to a management of the device type (Check Point), see
        /// <see cref="FirewallVendorProfile.AnyTimeName"/>.
        /// </summary>
        public static bool WritesTimeObjects(int deviceTypeId)
        {
            FirewallVendor vendor = FromDeviceTypeId(deviceTypeId);
            return vendor != FirewallVendor.Unsupported && FirewallVendorProfile.For(vendor).AnyTimeName != null;
        }

        /// <summary>Whether a new rule needs a calculated position for a management of the device type, see <see cref="FirewallVendorProfile.NewRulesNeedPosition"/>.</summary>
        public static bool NewRulesNeedPosition(int deviceTypeId)
        {
            FirewallVendor vendor = FromDeviceTypeId(deviceTypeId);
            return vendor == FirewallVendor.Unsupported || FirewallVendorProfile.For(vendor).NewRulesNeedPosition;
        }
    }
}
