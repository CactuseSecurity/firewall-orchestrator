using Bunit;
using FWO.Config.Api;
using FWO.Ui.Pages.Settings;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class UiSettingsMainTest
    {
        [Test]
        public async Task SettingsMain_RendersLocalizedHeadingAndHelp()
        {
            await using BunitContext context = new();
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig());

            IRenderedComponent<SettingsMain> component = context.Render<SettingsMain>();

            Assert.That(component.Find("h3").TextContent.Trim(), Is.EqualTo(new SimulatedUserConfig().GetText("settings")));
            Assert.That(component.Markup, Does.Contain(new SimulatedUserConfig().GetText("U5001")));
        }
    }
}
