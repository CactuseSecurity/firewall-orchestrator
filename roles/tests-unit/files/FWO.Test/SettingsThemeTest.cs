using Bunit;
using FWO.Config.Api;
using FWO.Config.Api.Data;
using FWO.Ui.Pages.Settings;
using FWO.Ui.Services;
using FWO.Ui.Services.Theme;
using FWO.Ui.Shared;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Checks the appearance section of the default settings: choosing a theme, changing its colours with live
    /// preview and readability hints, rejecting invalid hex values and resetting to the theme.
    /// </summary>
    [TestFixture]
    [FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
    public class SettingsThemeTest : BunitContext
    {
        private const string kSavedBrand = "#054b8c";

        private readonly ConfigData configData = new();
        private readonly SimulatedGlobalConfig globalConfig = new();

        [SetUp]
        public void RegisterServices()
        {
            JSInterop.Mode = JSRuntimeMode.Loose;
            Services.AddSingleton<UserConfig>(new SimulatedUserConfig());
            Services.AddSingleton<GlobalConfig>(globalConfig);
            Services.AddSingleton<DomEventService>();
        }

        [Test]
        public void ShowsTheSavedThemeAndFiveColourFields()
        {
            IRenderedComponent<SettingsTheme> cut = RenderSection();

            Assert.That(cut.FindComponent<Dropdown<UiThemePreset>>().Instance.SelectedElement?.Key, Is.EqualTo("fwo"));
            Assert.That(cut.FindAll("input[type=color]"), Has.Count.EqualTo(5));
        }

        [Test]
        public void ChoosingAThemeLoadsItsColoursAndPreviewsIt()
        {
            IRenderedComponent<SettingsTheme> cut = RenderSection();

            SelectPreset(cut, "nacht");

            Assert.That(configData.UiTheme, Is.EqualTo("nacht"));
            Assert.That(configData.UiThemeBrand, Is.EqualTo("#0ea5e9"));
            Assert.That(cut.Markup, Does.Contain("color-scheme:dark;"));
        }

        [Test]
        public void HardToReadColourShowsAHintBelowTheField()
        {
            IRenderedComponent<SettingsTheme> cut = RenderSection();

            cut.Find("#ui_theme_Heading_hex").Change("#2fa5ed");

            Assert.That(configData.UiThemeHeading, Is.EqualTo("#2fa5ed"));
            Assert.That(cut.Find("#ui_theme_Heading_feedback").TextContent, Does.Contain("ui_theme_contrast_severe"));
            Assert.That(cut.Find("#ui_theme_Heading_hex").GetAttribute("aria-describedby"), Is.EqualTo("ui_theme_Heading_feedback"));
            Assert.That(cut.Find("#ui_theme_Heading").GetAttribute("aria-describedby"), Is.EqualTo("ui_theme_Heading_feedback"));
            Assert.That(cut.Find("#ui_theme_Brand_feedback").TextContent.Trim(), Is.Empty);
        }

        [Test]
        public void InvalidHexIsMarkedAndNotTaken()
        {
            IRenderedComponent<SettingsTheme> cut = RenderSection();

            cut.Find("#ui_theme_Brand_hex").Change("#12");

            Assert.That(configData.UiThemeBrand, Is.EqualTo(kSavedBrand));
            Assert.That(cut.Find("#ui_theme_Brand_feedback").TextContent, Does.Contain("ui_theme_invalid_hex"));
            Assert.That(cut.Find("#ui_theme_Brand_hex").ClassList, Does.Contain("is-invalid"));
            Assert.That(cut.Instance.HasInvalidInput, Is.True);
        }

        [Test]
        public void ColourPickerTakesTheValueWhileMoving()
        {
            IRenderedComponent<SettingsTheme> cut = RenderSection();

            cut.Find("#ui_theme_Nav").Input("#134e4a");

            Assert.That(configData.UiThemeNav, Is.EqualTo("#134e4a"));
            Assert.That(cut.Markup, Does.Contain("ui_theme_customized"));
        }

        [Test]
        public void ResetRestoresTheThemeColours()
        {
            IRenderedComponent<SettingsTheme> cut = RenderSection();
            cut.Find("#ui_theme_Brand_hex").Change("#123456");
            cut.Find("#ui_theme_TableHead_hex").Change("#12");

            cut.Find("#ui_theme_reset").Click();

            Assert.That(UiThemeSelection.FromConfig(configData), Is.EqualTo(UiThemeSelection.FromPreset("fwo")));
            Assert.That(cut.Markup, Does.Not.Contain("ui_theme_customized"));
            Assert.That(cut.Instance.HasInvalidInput, Is.False);
        }

        [Test]
        public void ChangesStayInTheEditedCopyUntilSaved()
        {
            IRenderedComponent<SettingsTheme> cut = RenderSection();

            cut.Find("#ui_theme_Brand_hex").Change("#123456");

            Assert.That(configData.UiThemeBrand, Is.EqualTo("#123456"));
            Assert.That(globalConfig.UiThemeBrand, Is.EqualTo(kSavedBrand));
        }

        [Test]
        public void SwitchPreviewsTheEyeFriendlyStatusColours()
        {
            IRenderedComponent<SettingsTheme> cut = RenderSection();

            cut.Find("#cbx_ui_theme_soft_colors").Change(true);

            Assert.That(configData.UiThemeSoftColors, Is.True);
            Assert.That(globalConfig.UiThemeSoftColors, Is.False);
            Assert.That(cut.Markup, Does.Contain("--fwo-soft-colors:1;"));
            Assert.That(cut.Find("#cbx_ui_theme_soft_colors").HasAttribute("checked"), Is.True);
        }

        [Test]
        public void ChoosingAThemeKeepsTheEyeFriendlyMode()
        {
            configData.UiThemeSoftColors = true;
            IRenderedComponent<SettingsTheme> cut = RenderSection();

            SelectPreset(cut, "nacht");
            cut.Find("#ui_theme_reset").Click();

            Assert.That(configData.UiThemeSoftColors, Is.True);
            Assert.That(configData.UiTheme, Is.EqualTo("nacht"));
        }

        [Test]
        public void PreviewShowsAMarkedRowAndStatusBadges()
        {
            IRenderedComponent<SettingsTheme> cut = RenderSection();

            Assert.That(cut.FindAll("tbody tr.table-warning"), Has.Count.EqualTo(1));
            Assert.That(cut.FindAll(".badge.bg-success, .badge.bg-warning, .badge.bg-danger"), Has.Count.EqualTo(3));
        }

        private IRenderedComponent<SettingsTheme> RenderSection()
        {
            return Render<SettingsTheme>(parameters => parameters.Add(component => component.ConfigData, configData));
        }

        private static void SelectPreset(IRenderedComponent<SettingsTheme> cut, string key)
        {
            IRenderedComponent<Dropdown<UiThemePreset>> dropdown = cut.FindComponent<Dropdown<UiThemePreset>>();
            cut.InvokeAsync(() => dropdown.Instance.SelectedElementChanged.InvokeAsync(UiThemePreset.Get(key)));
        }
    }
}
