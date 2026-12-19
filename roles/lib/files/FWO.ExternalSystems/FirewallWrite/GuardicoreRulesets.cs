using FWO.Data.DeviceSpecificSettings;

namespace FWO.ExternalSystems.FirewallWrite
{
    /// <summary>
    /// Rulesets the Guardicore writer puts the rules of a modelled connection in. The ruleset is named by the device specific
    /// setting <see cref="GlobalDeviceSpecificSettings.RulesetNameFormat"/> of the management (default "{id}", the external
    /// app id, e.g. "APP-1234"; "{name} ({id})" gives "Exchange (COM-1611)"). With
    /// <see cref="ProvisioningPositioningAlgorithm.GuardicoreEndOfAppRulesetDistinguishCommonServices"/> the rules of common
    /// services go to a ruleset of their own named by <see cref="GlobalDeviceSpecificSettings.CommonServiceRulesetNameFormat"/>
    /// (default "ComSvc {id}", e.g. "ComSvc COM-1611"). Both formats are read with the effective settings of every write and
    /// variance analysis, so a change applies without restart. A ruleset that does not exist yet is created with its first
    /// rule, and a new rule is appended at its end. The importer shows each ruleset as rulebase "04 Allow &lt;ruleset&gt;",
    /// common service rulesets first.
    /// </summary>
    public static class GuardicoreRulesets
    {
        /// <summary>The ruleset of the rules of a modelled connection.</summary>
        /// <param name="settings">Effective device specific settings of the management: positioning algorithm and ruleset name formats.</param>
        /// <param name="app">The app (owner) of the connection and whether the connection is a common service.</param>
        /// <exception cref="ArgumentException">Thrown for an app without external app id.</exception>
        public static string Name(GlobalDeviceSpecificSettings settings, GuardicoreRulesetApp app)
        {
            ArgumentNullException.ThrowIfNull(settings);
            ArgumentNullException.ThrowIfNull(app);
            string appId = app.ExtAppId?.Trim() ?? "";
            if (appId.Length == 0)
            {
                throw new ArgumentException("The app of the connection has no external app id, which names its ruleset.", nameof(app));
            }
            bool separatesCommonServices = settings.PositioningAlgorithm == ProvisioningPositioningAlgorithm.GuardicoreEndOfAppRulesetDistinguishCommonServices;
            if (separatesCommonServices && app.IsCommonService)
            {
                return RulesetNameFormats.Name(settings.CommonServiceRulesetNameFormat, RulesetNameFormats.kDefaultCommonService, app.Name, appId);
            }
            return RulesetNameFormats.Name(settings.RulesetNameFormat, RulesetNameFormats.kDefault, app.Name, appId);
        }

        /// <summary>
        /// Whether two ruleset names name the same ruleset as the writer compares them (see <see cref="GuardicoreRules.Matches"/>):
        /// ignoring case and surrounding whitespace, so that a rule whose ruleset differs only in case is not requested again
        /// and again while the writer finds nothing to change.
        /// </summary>
        public static bool AreSame(string? ruleset, string? otherRuleset) =>
            string.Equals(ruleset?.Trim(), otherRuleset?.Trim(), StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// The ruleset of an imported allow rule from the name of its rulebase (Guardicore "04 Allow &lt;ruleset&gt;", Illumio
        /// "3 Allow &lt;rule set&gt;", see <see cref="FirewallVendorProfile.AllowRulebaseName"/>), empty for a rule without
        /// ruleset; null for a rulebase of another section or without name.
        /// </summary>
        public static string? RulesetOfRulebase(string? rulebaseName, string allowRulebaseName = GuardicoreWriteDefaults.kAllowRulebaseName)
        {
            string name = rulebaseName ?? "";
            if (!GuardicoreWriteDefaults.IsAllowRulebase(name, allowRulebaseName))
            {
                return null;
            }
            return name.Length > allowRulebaseName.Length ? name[(allowRulebaseName.Length + 1)..] : "";
        }
    }

    /// <summary>The app (owner) of a modelled connection, as far as it names the ruleset of the rules of the connection.</summary>
    /// <param name="Name">Name of the app.</param>
    /// <param name="ExtAppId">External app id of the app.</param>
    /// <param name="IsCommonService">Whether the connection is a common service of the app.</param>
    public sealed record GuardicoreRulesetApp(string? Name, string? ExtAppId, bool IsCommonService);
}
