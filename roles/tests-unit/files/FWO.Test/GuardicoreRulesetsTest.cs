using FWO.Data.DeviceSpecificSettings;
using FWO.ExternalSystems.FirewallWrite;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Rulesets of the Guardicore rules of a connection, named by the ruleset name formats of the device specific settings:
    /// the app id by default, any format of {name} and {id} of the app, and with the app ruleset algorithm a format of
    /// its own for common services.
    /// </summary>
    [TestFixture]
    internal class GuardicoreRulesetsTest
    {
        private const ProvisioningPositioningAlgorithm kAppRulesets = ProvisioningPositioningAlgorithm.GuardicoreEndOfAppRulesetDistinguishCommonServices;
        private const string kNameAndId = "{name} ({id})";

        private static GlobalDeviceSpecificSettings Settings(ProvisioningPositioningAlgorithm algorithm = kAppRulesets,
            string rulesetFormat = RulesetNameFormats.kDefault, string commonServiceFormat = RulesetNameFormats.kDefaultCommonService) =>
            new() { PositioningAlgorithm = algorithm, RulesetNameFormat = rulesetFormat, CommonServiceRulesetNameFormat = commonServiceFormat };

        [Test]
        public void Name_TakesTheDefaultsOfTheSettings()
        {
            Assert.Multiple(() =>
            {
                Assert.That(new GlobalDeviceSpecificSettings().RulesetNameFormat, Is.EqualTo("{id}"));
                Assert.That(new GlobalDeviceSpecificSettings().CommonServiceRulesetNameFormat, Is.EqualTo("ComSvc {id}"));
                Assert.That(GuardicoreRulesets.Name(new GlobalDeviceSpecificSettings(), new("Exchange", " COM-1611 ", true)), Is.EqualTo("COM-1611"),
                    "the default algorithm does not separate common services");
                Assert.That(GuardicoreRulesets.Name(Settings(), new("Exchange", "COM-1611", false)), Is.EqualTo("COM-1611"));
                Assert.That(GuardicoreRulesets.Name(Settings(), new("Exchange", "COM-1611", true)), Is.EqualTo("ComSvc COM-1611"));
            });
        }

        [TestCase(ProvisioningPositioningAlgorithm.DefaultEndOfRulebase, " Exchange ", false, "Exchange (COM-1611)")]
        [TestCase(ProvisioningPositioningAlgorithm.DefaultEndOfRulebase, "Exchange", true, "Exchange (COM-1611)")]
        [TestCase(ProvisioningPositioningAlgorithm.Undefined, "Exchange", true, "Exchange (COM-1611)")]
        [TestCase(kAppRulesets, " Exchange ", false, "Exchange (COM-1611)")]
        [TestCase(kAppRulesets, "Exchange", true, "CS Exchange [COM-1611]")]
        [TestCase(kAppRulesets, " ", false, "COM-1611")]
        public void Name_FollowsTheFormatsAndThePositioningAlgorithm(ProvisioningPositioningAlgorithm algorithm, string? appName, bool isCommonService, string expected)
        {
            GlobalDeviceSpecificSettings settings = Settings(algorithm, kNameAndId, "CS {name} [{id}]");

            Assert.That(GuardicoreRulesets.Name(settings, new(appName, " COM-1611 ", isCommonService)), Is.EqualTo(expected));
        }

        [TestCase("{id} {name}", false, "COM-1611 Exchange")]
        [TestCase(" {id} ", false, "COM-1611")]
        [TestCase("", false, "COM-1611")]
        [TestCase("{name", false, "COM-1611")]
        [TestCase("{name}-{id}", false, "COM-1611")]
        [TestCase("", true, "ComSvc COM-1611")]
        [TestCase("no id", true, "ComSvc COM-1611")]
        [TestCase("Shared {id}", true, "Shared COM-1611")]
        public void Name_ReplacesEmptyOrInvalidFormatsByTheDefault(string format, bool isCommonService, string expected)
        {
            GlobalDeviceSpecificSettings settings = isCommonService ? Settings(commonServiceFormat: format) : Settings(rulesetFormat: format);

            Assert.That(GuardicoreRulesets.Name(settings, new("Exchange", "COM-1611", isCommonService)), Is.EqualTo(expected));
        }

        [TestCase(null)]
        [TestCase(" ")]
        public void Name_NeedsAnAppId(string? appId)
        {
            Assert.Throws<ArgumentException>(() => GuardicoreRulesets.Name(Settings(), new("Exchange", appId, false)));
        }

        [TestCase("{id}", true)]
        [TestCase("ComSvc {name} ({id})", true)]
        [TestCase(" {name} [{id}] ", true)]
        [TestCase("", false)]
        [TestCase("{name}", false)]
        [TestCase("{id}{id}", false)]
        [TestCase("App{id}", false)]
        [TestCase("{name} {id} {other}", false)]
        public void RulesetNameFormats_AcceptFormatsWithOneDelimitedId(string format, bool expected)
        {
            Assert.That(RulesetNameFormats.IsValid(format), Is.EqualTo(expected));
        }

        [TestCase("05 Allow Exchange (COM-1611)", "Exchange (COM-1611)")]
        [TestCase("05 Allow ComSvc COM-1611", "ComSvc COM-1611")]
        [TestCase("05 Allow", "")]
        [TestCase("04 Allow Exchange (COM-1611)", "Exchange (COM-1611)", Description = "imported before the upgrade to 10.0.1")]
        [TestCase("04 Allow", "")]
        [TestCase("04 Override Block Exchange (COM-1611)", null)]
        [TestCase("08 Block Exchange (COM-1611)", null)]
        [TestCase("05 Allowed", null)]
        [TestCase(null, null)]
        public void RulesetOfRulebase_ReadsTheRulesetOfAllowRulebases(string? rulebaseName, string? expected)
        {
            Assert.That(GuardicoreRulesets.RulesetOfRulebase(rulebaseName), Is.EqualTo(expected));
        }
    }
}
