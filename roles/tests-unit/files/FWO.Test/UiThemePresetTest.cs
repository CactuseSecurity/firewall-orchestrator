using FWO.Config.Api.Data;
using FWO.Ui.Services.Theme;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Checks the predefined UI themes and the theme selection stored in the global configuration, including the
    /// fallbacks for unknown theme keys and invalid colour values.
    /// </summary>
    [TestFixture]
    public class UiThemePresetTest
    {
        private const string kNavBorder = "fwo-nav-border";
        private const string kTransparent = "transparent";

        private static readonly List<string> kPresetKeys = ["fwo", "graphit", "petrol", "violett", "nacht", "ominous"];

        private static readonly List<string> kBaseValueKeys =
        [
            "fwo-brand", "fwo-nav", "fwo-nav-border", "fwo-heading", "fwo-page-bg", "fwo-table-head-bg",
            "fwo-surface", "fwo-border", "fwo-input-border", "fwo-text", "fwo-text-muted", "fwo-light", "fwo-table-line",
            "fwo-success", "fwo-warning", "fwo-danger", "fwo-info", "fwo-dark"
        ];

        [Test]
        public void AllListsTheSixPresets()
        {
            Assert.That(UiThemePreset.All.Select(preset => preset.Key), Is.EqualTo(kPresetKeys));
        }

        [Test]
        public void EveryPresetSetsEveryBaseValue()
        {
            foreach (UiThemePreset preset in UiThemePreset.All)
            {
                Assert.That(preset.BaseValues.Keys, Is.EquivalentTo(kBaseValueKeys), preset.Key);
                foreach ((string name, string value) in preset.BaseValues)
                {
                    bool valid = UiThemeColor.IsValidHex(value) || (name == kNavBorder && value == kTransparent);
                    Assert.That(valid, Is.True, $"{preset.Key}: {name} = {value}");
                }
            }
        }

        [TestCase("ocean")]
        [TestCase(null)]
        public void UnknownPresetFallsBackToFwo(string? key)
        {
            Assert.That(UiThemePreset.Get(key).Key, Is.EqualTo("fwo"));
        }

        [Test]
        public void FromPresetTakesThePresetColours()
        {
            Assert.That(UiThemeSelection.FromPreset("nacht").Brand, Is.EqualTo("#0ea5e9"));
        }

        [Test]
        public void SanitizedReplacesInvalidColourWithPresetValue()
        {
            UiThemeSelection selection = UiThemeSelection.FromPreset("graphit") with { Brand = "#fff;}x{" };

            Assert.That(selection.Sanitized().Brand, Is.EqualTo("#0369a1"));
        }

        [Test]
        public void SanitizedReplacesUnknownPresetKey()
        {
            UiThemeSelection selection = UiThemeSelection.FromPreset("petrol") with { PresetKey = "ocean" };

            Assert.That(selection.Sanitized().PresetKey, Is.EqualTo("fwo"));
        }

        [Test]
        public void DiffersFromPresetOnlyAfterAChange()
        {
            UiThemeSelection petrol = UiThemeSelection.FromPreset("petrol");

            Assert.That(petrol.DiffersFromPreset(), Is.False);
            Assert.That(petrol.With(UiThemeColorSlot.Brand, "#123456").DiffersFromPreset(), Is.True);
            Assert.That(petrol.With(UiThemeColorSlot.Brand, "#0F766E").DiffersFromPreset(), Is.False);
        }

        [Test]
        public void ConfigDefaultsAreTheFwoPreset()
        {
            Assert.That(UiThemeSelection.FromConfig(new ConfigData()), Is.EqualTo(UiThemeSelection.FromPreset("fwo")));
        }

        [Test]
        public void WriteToAndFromConfigRoundTrip()
        {
            ConfigData config = new();
            UiThemeSelection selection = UiThemeSelection.FromPreset("violett").With(UiThemeColorSlot.TableHead, "#abcdef");

            selection.WriteTo(config);

            Assert.That(config.UiTheme, Is.EqualTo("violett"));
            Assert.That(UiThemeSelection.FromConfig(config), Is.EqualTo(selection));
        }

        [Test]
        public void FromConfigSanitizesStoredValues()
        {
            ConfigData config = new() { UiTheme = "nacht", UiThemeNav = "red" };

            Assert.That(UiThemeSelection.FromConfig(config).Nav, Is.EqualTo("#1e293b"));
        }

        [Test]
        public void CssVariableNamesTheBaseValue()
        {
            Assert.That(UiThemePreset.CssVariable(UiThemeColorSlot.TableHead), Is.EqualTo("fwo-table-head-bg"));
            Assert.That(UiThemePreset.CssVariable(UiThemeColorSlot.PageBg), Is.EqualTo("fwo-page-bg"));
        }
    }
}
