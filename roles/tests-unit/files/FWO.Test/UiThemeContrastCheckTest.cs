using FWO.Ui.Services.Theme;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Checks the readability check of the theme colours: the predefined themes pass it, and changed colours
    /// below the minimum contrast are reported with their severity and the direction of the fix.
    /// </summary>
    [TestFixture]
    public class UiThemeContrastCheckTest
    {
        private const double kTolerance = 0.05;

        [Test]
        public void EveryPresetIsReadable()
        {
            foreach (UiThemePreset preset in UiThemePreset.All)
            {
                Assert.That(UiThemeContrastCheck.Check(UiThemeSelection.FromPreset(preset.Key)), Is.Empty, preset.Key);
                Assert.That(UiThemeContrastCheck.CheckStatusColors(preset), Is.Empty, preset.Key);
            }
        }

        [Test]
        public void LightHeadingIsSevereAndNeedsDarker()
        {
            List<UiThemeContrastFinding> findings = UiThemeContrastCheck.Check(
                UiThemeSelection.FromPreset("fwo").With(UiThemeColorSlot.Heading, "#2fa5ed"));

            Assert.That(findings, Has.Count.EqualTo(1));
            Assert.That(findings[0].Slot, Is.EqualTo(UiThemeColorSlot.Heading));
            Assert.That(findings[0].PairTextKey, Is.EqualTo("ui_theme_pair_heading"));
            Assert.That(findings[0].Ratio, Is.EqualTo(2.42).Within(kTolerance));
            Assert.That(findings[0].Minimum, Is.EqualTo(3.0));
            Assert.That(findings[0].IsSevere, Is.True);
            Assert.That(findings[0].NeedsDarker, Is.True);
        }

        [Test]
        public void LightBrandOnlyWarnsAboutLinks()
        {
            List<UiThemeContrastFinding> findings = UiThemeContrastCheck.Check(
                UiThemeSelection.FromPreset("fwo").With(UiThemeColorSlot.Brand, "#ffd400"));

            Assert.That(findings, Has.Count.EqualTo(1));
            Assert.That(findings[0].PairTextKey, Is.EqualTo("ui_theme_pair_links"));
            Assert.That(findings[0].NeedsDarker, Is.True);
        }

        [Test]
        public void GreyNavigationIsAWarningOnly()
        {
            List<UiThemeContrastFinding> findings = UiThemeContrastCheck.Check(
                UiThemeSelection.FromPreset("fwo").With(UiThemeColorSlot.Nav, "#7f8b99"));

            Assert.That(findings, Has.Count.EqualTo(1));
            Assert.That(findings[0].PairTextKey, Is.EqualTo("ui_theme_pair_nav"));
            Assert.That(findings[0].Ratio, Is.InRange(3.0, 4.5));
            Assert.That(findings[0].IsSevere, Is.False);
        }

        [Test]
        public void DarkPageBackgroundUnderDarkTextNeedsLighter()
        {
            List<UiThemeContrastFinding> findings = UiThemeContrastCheck.Check(
                UiThemeSelection.FromPreset("fwo").With(UiThemeColorSlot.PageBg, "#52606d"));

            UiThemeContrastFinding text = findings.Single(finding => finding.PairTextKey == "ui_theme_pair_text");
            Assert.That(text.Slot, Is.EqualTo(UiThemeColorSlot.PageBg));
            Assert.That(text.NeedsDarker, Is.False);
        }

        [Test]
        public void MidToneTableHeadWithDarkTextNeedsLighter()
        {
            List<UiThemeContrastFinding> findings = UiThemeContrastCheck.Check(
                UiThemeSelection.FromPreset("fwo").With(UiThemeColorSlot.TableHead, "#9aa5b1"));

            Assert.That(findings, Has.Count.EqualTo(1));
            Assert.That(findings[0].PairTextKey, Is.EqualTo("ui_theme_pair_table_head"));
            Assert.That(findings[0].NeedsDarker, Is.False);
        }
    }
}
