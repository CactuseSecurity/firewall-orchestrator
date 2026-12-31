using FWO.Config.Api.Data;
using FWO.Ui.Services.Theme;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Checks the eye-friendly status colours: the switch travels from the configuration through the selection into
    /// the style block, and the tinted buttons, badges and rows of every theme stay readable. The shares mirror the
    /// soft mode in wwwroot/css/fwo-theme.css (fill 15 %, hover 25 %, active 30 %, row 14 %; text 60 % of the
    /// state colour, 40 % for warning, as in Bootstrap's text emphasis).
    /// </summary>
    [TestFixture]
    public class UiThemeSoftColorsTest
    {
        private const double kEmphasisShare = 0.6;
        private const double kWarningEmphasisShare = 0.4;
        private const double kRowTintShare = 0.14;

        private static readonly List<double> kFillShares = [0.15, 0.25, 0.30];
        private static readonly List<string> kStates = ["fwo-success", "fwo-warning", "fwo-danger", "fwo-info"];

        private static readonly List<TestCaseData> kStateCases =
        [
            .. UiThemePreset.All.SelectMany(preset => kStates.Select(state => new TestCaseData(preset.Key, state)
                .SetName($"SoftStatusIsReadable({preset.Key}, {state})")))
        ];

        [Test]
        public void SelectionReadsAndWritesTheSwitch()
        {
            ConfigData config = new() { UiThemeSoftColors = true };

            UiThemeSelection selection = UiThemeSelection.FromConfig(config);
            ConfigData written = new();
            (selection with { SoftColors = false }).WriteTo(written);

            Assert.That(selection.SoftColors, Is.True);
            Assert.That((selection with { Brand = "invalid" }).Sanitized().SoftColors, Is.True);
            Assert.That(written.UiThemeSoftColors, Is.False);
            Assert.That(UiThemeSelection.FromPreset("nacht").SoftColors, Is.False);
        }

        [Test]
        public void StyleBlockAlwaysCarriesTheSwitch()
        {
            UiThemeSelection filled = UiThemeSelection.FromPreset("fwo");

            Assert.That(UiThemeCss.Build(filled), Does.Contain("--fwo-soft-colors:0;"));
            Assert.That(UiThemeCss.Build(filled with { SoftColors = true }), Does.Contain("--fwo-soft-colors:1;"));
        }

        [TestCaseSource(nameof(kStateCases))]
        public void SoftStatusIsReadable(string presetKey, string state)
        {
            IReadOnlyDictionary<string, string> values = UiThemePreset.Get(presetKey).BaseValues;
            string surface = values["fwo-surface"];
            string text = values["fwo-text"];
            string stateColor = values[state];
            string emphasis = UiThemeColor.Mix(stateColor, text, state == "fwo-warning" ? kWarningEmphasisShare : kEmphasisShare);

            foreach (double share in kFillShares)
            {
                string tint = UiThemeColor.Mix(stateColor, surface, share);
                Assert.That(UiThemeColor.ContrastRatio(emphasis, tint), Is.GreaterThanOrEqualTo(UiThemeContrastCheck.kTextMinimum),
                    $"text on the {share:P0} tint");
            }
            string row = UiThemeColor.Mix(stateColor, surface, kRowTintShare);
            Assert.That(UiThemeColor.ContrastRatio(text, row), Is.GreaterThanOrEqualTo(UiThemeContrastCheck.kTextMinimum), "text on a marked row");
        }
    }
}
