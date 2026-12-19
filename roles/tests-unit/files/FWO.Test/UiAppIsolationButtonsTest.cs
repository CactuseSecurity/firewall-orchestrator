using System.Net;
using AngleSharp.Dom;
using Bunit;
using Bunit.TestDoubles;
using FWO.Api.Client;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Middleware;
using FWO.ExternalSystems.FirewallWrite;
using FWO.Middleware.Client;
using FWO.Ui.Pages.NetworkModelling;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using RestSharp;

namespace FWO.Test
{
    /// <summary>
    /// Guards the isolation buttons of an app: they are only shown where isolation is allowed, and each action asks for
    /// confirmation before it calls the middleware.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class UiAppIsolationButtonsTest
    {
        private static readonly TimeSpan kRenderTimeout = TimeSpan.FromSeconds(10);
        private static readonly FwoOwner kApp = new() { Id = 7, Name = "App1", ExtAppId = "APP-4711" };

        /// <summary>Records the calls of the isolation and answers them with a fixed status.</summary>
        private sealed class IsolationMiddlewareClient() : MiddlewareClient("http://localhost/")
        {
            public List<(int OwnerId, bool Isolate)> Calls { get; } = [];
            public HttpStatusCode Status { get; init; } = HttpStatusCode.OK;

            public override Task<RestResponse<List<AppIsolationResult>>> SetAppIsolation(int ownerId, bool isolate)
            {
                Calls.Add((ownerId, isolate));
                bool ok = Status == HttpStatusCode.OK;
                return Task.FromResult(new RestResponse<List<AppIsolationResult>>(new RestRequest())
                {
                    Data = ok ? [new AppIsolationResult(1, "PCE", true, 1, 0, 0, "ok")] : null,
                    StatusCode = Status,
                    ResponseStatus = ResponseStatus.Completed,
                    IsSuccessStatusCode = ok
                });
            }
        }

        private static InMemoryDeviceSpecificSettingsApiConnection Api(bool isolationAllowed)
        {
            InMemoryDeviceSpecificSettingsApiConnection api = new();
            api.Managements.Add(new Management
            {
                Id = 1,
                Name = "PCE",
                ConfigPath = "1",
                DeviceType = new DeviceType { Id = FirewallVendors.kIllumioManagement, Name = "Illumio" }
            });
            api.AddNode(1, DeviceSpecificScopeType.Global, "global");
            api.SetValue(1, DeviceSpecificSettingKeys.OwnerIsolation, isolationAllowed);
            return api;
        }

        private static IRenderedComponent<AppIsolationButtons> Render(BunitContext context, ApiConnection api, MiddlewareClient middlewareClient,
            List<(string Title, bool Error)> messages, bool allowed = true, string role = Roles.Modeller)
        {
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            SimulatedUserConfig userConfig = new();
            userConfig.User.Roles = [role];
            BunitAuthorizationContext authorization = context.AddAuthorization();
            authorization.SetAuthorized("current");
            authorization.SetRoles(role);
            context.Services.AddSingleton<UserConfig>(userConfig);
            context.Services.AddSingleton(api);
            context.Services.AddSingleton(middlewareClient);
            Action<Exception?, string, string, bool> displayMessage = (_, title, _, error) => messages.Add((title, error));
            return context.Render<CascadingValue<Action<Exception?, string, string, bool>>>(parameters => parameters
                .Add(parameter => parameter.Value, displayMessage)
                .AddChildContent<AppIsolationButtons>(buttons => buttons
                    .Add(parameter => parameter.App, kApp)
                    .Add(parameter => parameter.Allowed, allowed)))
                .FindComponent<AppIsolationButtons>();
        }

        /// <summary>The buttons are shown as icons in the simulated user config.</summary>
        private static List<IElement> Buttons(IRenderedComponent<AppIsolationButtons> component, string icon) =>
            [.. component.FindAll("button").Where(button => button.InnerHtml.Contains($"class=\"{icon}\"", StringComparison.Ordinal))];

        private static IElement Button(IRenderedComponent<AppIsolationButtons> component, string icon) => Buttons(component, icon).First();

        private static async Task ClickAndConfirm(IRenderedComponent<AppIsolationButtons> component, string icon)
        {
            await component.InvokeAsync(() => Button(component, icon).Click());
            await component.InvokeAsync(() => Button(component, Icons.Confirm).Click());
        }

        [Test]
        public async Task Isolate_AsksForConfirmationAndCallsTheMiddleware()
        {
            await using BunitContext context = new();
            IsolationMiddlewareClient middlewareClient = new();
            List<(string Title, bool Error)> messages = [];
            IRenderedComponent<AppIsolationButtons> component = Render(context, Api(true), middlewareClient, messages);
            component.WaitForAssertion(() => Assert.That(Buttons(component, Icons.Locked), Is.Not.Empty), kRenderTimeout);

            await component.InvokeAsync(() => Button(component, Icons.Locked).Click());
            Assert.That(middlewareClient.Calls, Is.Empty, "nothing happens before the confirmation");
            await component.InvokeAsync(() => Button(component, Icons.Confirm).Click());

            component.WaitForAssertion(() => Assert.That(middlewareClient.Calls, Is.EqualTo((List<(int, bool)>)[(kApp.Id, true)])), kRenderTimeout);
            Assert.That(messages, Is.EqualTo((List<(string, bool)>)[("isolate_app", false)]));
        }

        [Test]
        public async Task Revert_CallsTheMiddlewareToRevert()
        {
            await using BunitContext context = new();
            IsolationMiddlewareClient middlewareClient = new();
            IRenderedComponent<AppIsolationButtons> component = Render(context, Api(true), middlewareClient, []);
            component.WaitForAssertion(() => Assert.That(Buttons(component, Icons.Locked), Is.Not.Empty), kRenderTimeout);

            await ClickAndConfirm(component, Icons.Unlocked);

            component.WaitForAssertion(() => Assert.That(middlewareClient.Calls, Is.EqualTo((List<(int, bool)>)[(kApp.Id, false)])), kRenderTimeout);
        }

        [Test]
        public async Task FailedCall_IsShownAsError()
        {
            await using BunitContext context = new();
            IsolationMiddlewareClient middlewareClient = new() { Status = HttpStatusCode.Forbidden };
            List<(string Title, bool Error)> messages = [];
            IRenderedComponent<AppIsolationButtons> component = Render(context, Api(true), middlewareClient, messages);
            component.WaitForAssertion(() => Assert.That(Buttons(component, Icons.Locked), Is.Not.Empty), kRenderTimeout);

            await ClickAndConfirm(component, Icons.Locked);

            component.WaitForAssertion(() => Assert.That(messages, Is.EqualTo((List<(string, bool)>)[("E9501", true)])), kRenderTimeout);
        }

        [TestCase(false, true, Roles.Modeller)]
        [TestCase(true, false, Roles.Modeller)]
        [TestCase(true, true, Roles.Auditor)]
        public async Task WithoutIsolationOrPermission_NoButtonIsShown(bool isolationAllowed, bool allowed, string role)
        {
            await using BunitContext context = new();
            IRenderedComponent<AppIsolationButtons> component = Render(context, Api(isolationAllowed), new IsolationMiddlewareClient(), [], allowed, role);

            await component.InvokeAsync(() => Task.CompletedTask);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(Buttons(component, Icons.Locked), Is.Empty);
                Assert.That(Buttons(component, Icons.Unlocked), Is.Empty);
            }
        }
    }
}
