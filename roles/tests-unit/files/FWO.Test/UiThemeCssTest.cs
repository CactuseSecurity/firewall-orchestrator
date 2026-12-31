using FWO.Ui.Services.Theme;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Checks the style block written for a theme selection: base values, derived text colours, Bootstrap triplets,
    /// the dark colour scheme and that no invalid configuration value reaches the output.
    /// </summary>
    [TestFixture]
    public class UiThemeCssTest
    {
        [Test]
        public void DefaultThemeWritesOneRootBlock()
        {
            string css = UiThemeCss.Build(UiThemeSelection.FromPreset("fwo"));

            Assert.That(css, Does.StartWith(":root{"));
            Assert.That(css, Does.EndWith("}"));
            Assert.That(css, Does.Contain("--fwo-heading:#2684be;"));
            Assert.That(css, Does.Contain("--bs-primary-rgb:5, 75, 140;"));
            Assert.That(css, Does.Contain("--fwo-brand-fg:#ffffff;"));
            Assert.That(css, Does.Contain("--fwo-table-head-fg:#334e68;"));
            Assert.That(css, Does.Contain("--fwo-table-head-rgb:227, 233, 240;"));
            Assert.That(css, Does.Not.Contain("color-scheme"));
        }

        [Test]
        public void DarkThemeSetsTheColorScheme()
        {
            string css = UiThemeCss.Build(UiThemeSelection.FromPreset("nacht"));

            Assert.That(css, Does.Contain("color-scheme:dark;"));
            Assert.That(css, Does.Contain("--fwo-brand-fg:#0f172a;"));
            Assert.That(css, Does.Contain("--fwo-success-fg:#0f172a;"));
            Assert.That(css, Does.Contain("--fwo-nav-border:#475569;"));
        }

        [Test]
        public void InjectedConfigValueNeverReachesTheOutput()
        {
            UiThemeSelection selection = UiThemeSelection.FromPreset("fwo") with { Brand = "#fff;}body{display:none" };

            string css = UiThemeCss.Build(selection);

            Assert.That(css, Does.Not.Contain("body{"));
            Assert.That(css, Does.Not.Contain("display"));
            Assert.That(css, Does.Contain("--fwo-brand:#054b8c;"));
            Assert.That(css.Count(character => character == '{'), Is.EqualTo(1));
            Assert.That(css.Count(character => character == '}'), Is.EqualTo(1));
        }

        [Test]
        public void LightBrandGetsDarkButtonText()
        {
            string css = UiThemeCss.Build(UiThemeSelection.FromPreset("fwo").With(UiThemeColorSlot.Brand, "#ffd400"));

            Assert.That(css, Does.Contain("--fwo-brand-fg:#1f2933;"));
            Assert.That(css, Does.Contain("--fwo-brand:#ffd400;"));
        }

        private static readonly List<UiThemeSelection> kNavCases =
        [
            .. UiThemePreset.All.Select(preset => UiThemeSelection.FromPreset(preset.Key)),
            UiThemeSelection.FromPreset("fwo").With(UiThemeColorSlot.Brand, "#ffd400").With(UiThemeColorSlot.Nav, "#f5f5f5"),
            UiThemeSelection.FromPreset("fwo").With(UiThemeColorSlot.Nav, "#e3e9f0")
        ];

        [TestCaseSource(nameof(kNavCases))]
        public void BrandOnTheNavigationStandsOutAndIsReadable(UiThemeSelection selection)
        {
            string css = UiThemeCss.Build(selection);
            string fill = ReadValue(css, "fwo-brand-on-nav");
            string text = ReadValue(css, "fwo-brand-on-nav-fg");

            Assert.That(UiThemeColor.ContrastRatio(fill, selection.Nav), Is.GreaterThanOrEqualTo(UiThemeContrastCheck.kLargeTextMinimum));
            Assert.That(UiThemeColor.ContrastRatio(text, fill), Is.GreaterThanOrEqualTo(UiThemeContrastCheck.kTextMinimum));
        }

        [TestCase("fwo", null, "dark")]
        [TestCase("nacht", null, "dark")]
        [TestCase("fwo", "#e3e9f0", "light")]
        public void NavigationSchemeFollowsTheNavigationText(string preset, string? nav, string expected)
        {
            UiThemeSelection selection = UiThemeSelection.FromPreset(preset);
            if (nav is not null)
            {
                selection = selection.With(UiThemeColorSlot.Nav, nav);
            }

            Assert.That(ReadValue(UiThemeCss.Build(selection), "fwo-nav-scheme"), Is.EqualTo(expected));
        }

        [Test]
        public void TextAndSurfaceTripletsFollowTheTheme()
        {
            string css = UiThemeCss.Build(UiThemeSelection.FromPreset("nacht"));

            Assert.That(css, Does.Contain("--bs-body-color-rgb:248, 250, 252;"));
            Assert.That(css, Does.Contain("--bs-emphasis-color-rgb:248, 250, 252;"));
            Assert.That(css, Does.Contain("--fwo-surface-rgb:27, 35, 54;"));
        }

        [Test]
        public void OnlyTheDarkThemeSwapsSwitchAndSelectImages()
        {
            Assert.That(UiThemeCss.Build(UiThemeSelection.FromPreset("nacht")),
                Does.Contain("--fwo-form-switch-bg:url(").And.Contain("--fwo-form-select-bg-img:url("));
            Assert.That(UiThemeCss.Build(UiThemeSelection.FromPreset("fwo")), Does.Not.Contain("--fwo-form-switch-bg"));
        }

        private static string ReadValue(string css, string name)
        {
            string marker = $"--{name}:";
            int start = css.IndexOf(marker, StringComparison.Ordinal);
            Assert.That(start, Is.GreaterThanOrEqualTo(0), name);
            start += marker.Length;
            return css[start..css.IndexOf(';', start)];
        }

        [Test]
        public void ChangedColoursOverrideThePreset()
        {
            string css = UiThemeCss.Build(UiThemeSelection.FromPreset("petrol").With(UiThemeColorSlot.TableHead, "#123456"));

            Assert.That(css, Does.Contain("--fwo-table-head-bg:#123456;"));
            Assert.That(css, Does.Contain("--fwo-table-head-fg:#ffffff;"));
            Assert.That(css, Does.Contain("--fwo-table-head-rgb:18, 52, 86;"));
        }
    }
}
