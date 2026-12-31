using System.Security.Claims;
using System.Text.Json;
using Bunit;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Ui.Pages;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class UiStartTest
    {
        [TestCase("application-17", "/networkmodelling/application-17")]
        [TestCase(null, "/networkmodelling/")]
        public async Task ModellerIsRedirectedToTheSelectedApplication(string? appId, string expectedPath)
        {
            await using BunitContext context = CreateContext(Roles.Modeller, "");
            IRenderedComponent<Start> page = RenderStart(context, appId);

            Assert.That(context.Services.GetRequiredService<NavigationManager>().Uri, Does.EndWith(expectedPath));
            Assert.That(page.Markup, Does.Contain("1.0"));
        }

        [Test]
        public async Task OtherRolesAndDisabledModellingRemainOnTheStartPage()
        {
            await using BunitContext reporterContext = CreateContext(Roles.Reporter, "");
            IRenderedComponent<Start> reporterPage = RenderStart(reporterContext, "application-17");
            Assert.That(reporterContext.Services.GetRequiredService<NavigationManager>().Uri, Is.EqualTo("http://localhost/"));
            Assert.That(reporterPage.Markup, Does.Contain("1.0"));

            await using BunitContext modellerContext = CreateContext(Roles.Modeller, JsonSerializer.Serialize(new[] { Module.Report }));
            RenderStart(modellerContext, "application-17");
            Assert.That(modellerContext.Services.GetRequiredService<NavigationManager>().Uri, Is.EqualTo("http://localhost/"));
        }

        [Test]
        public async Task NullModuleConfigurationIsRejected()
        {
            await using BunitContext context = CreateContext(Roles.Modeller, "null");

            Assert.That(() => RenderStart(context, null), Throws.Exception);
        }

        private static IRenderedComponent<Start> RenderStart(BunitContext context, string? appId)
        {
            AuthenticationState state = new(new ClaimsPrincipal(new ClaimsIdentity()));
            return context.Render<Start>(parameters => parameters
                .AddCascadingValue(Task.FromResult(state))
                .Add(p => p.AppId, appId));
        }

        private static BunitContext CreateContext(string role, string availableModules)
        {
            BunitContext context = new();
            context.Services.AddSingleton<GlobalConfig>(new SimulatedGlobalConfig());
            SimulatedUserConfig config = new() { AvailableModules = availableModules };
            config.User.Roles = [role];
            context.Services.AddSingleton<UserConfig>(config);
            return context;
        }
    }
}
