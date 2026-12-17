using Bunit;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data.Workflow;
using FWO.Services.Workflow;
using FWO.Ui.Pages.Monitoring;
using FWO.Ui.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using System.Reflection;

namespace FWO.Test
{
    [TestFixture]
    internal class UiMonitorWorkflowStateChangePopupTest
    {
        private static MethodInfo GetPrivateMethod<TComponent>(string name)
        {
            return typeof(TComponent).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)
                ?? throw new MissingMethodException(typeof(TComponent).FullName, name);
        }

        private static void SetProperty<TComponent, TValue>(TComponent component, string propertyName, TValue value)
        {
            PropertyInfo? property = typeof(TComponent).GetProperty(propertyName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (property == null)
            {
                throw new MissingMemberException(typeof(TComponent).FullName, propertyName);
            }
            property.SetValue(component, value);
        }

        [Test]
        public async Task StateChangePopup_UsesCallbacksAndResolvesStateNames()
        {
            bool applied = false;
            bool closed = false;
            MonitorWorkflowStateChangePopup popup = new();
            SetProperty(popup, nameof(MonitorWorkflowStateChangePopup.Display), true);
            SetProperty(popup, nameof(MonitorWorkflowStateChangePopup.StateNames), new Dictionary<int, string> { [3] = "Implementation" });
            SetProperty(popup, nameof(MonitorWorkflowStateChangePopup.ApplyStateChange), (Func<Task>)(() =>
            {
                applied = true;
                return Task.CompletedTask;
            }));
            SetProperty(popup, nameof(MonitorWorkflowStateChangePopup.CloseStateDialog), (Action)(() => closed = true));

            string namedState = (string)GetPrivateMethod<MonitorWorkflowStateChangePopup>("StateIdToString").Invoke(popup, [3])!;
            string fallbackState = (string)GetPrivateMethod<MonitorWorkflowStateChangePopup>("StateIdToString").Invoke(popup, [99])!;
            await (Task)GetPrivateMethod<MonitorWorkflowStateChangePopup>("Apply").Invoke(popup, null)!;
            GetPrivateMethod<MonitorWorkflowStateChangePopup>("Close").Invoke(popup, null);

            Assert.Multiple(() =>
            {
                Assert.That(namedState, Is.EqualTo("Implementation"));
                Assert.That(fallbackState, Is.EqualTo("99"));
                Assert.That(applied, Is.True);
                Assert.That(closed, Is.True);
                Assert.That(typeof(MonitorWorkflowStateChangePopup).GetProperty(nameof(MonitorWorkflowStateChangePopup.Display))!.GetValue(popup), Is.False);
            });
        }

        [Test]
        public async Task StateChangePopup_RenderedVisible_ShowsStateModeAndHelp()
        {
            await using BunitContext context = CreatePopupContext(Roles.Admin, out _);

            IRenderedComponent<MonitorWorkflowStateChangePopup> component = RenderStateChangePopup(context);

            Assert.Multiple(() =>
            {
                Assert.That(component.Markup, Does.Contain("Change state: Ticket 42"));
                Assert.That(component.Markup, Does.Contain("Promote to"));
                Assert.That(component.Markup, Does.Contain("Implementation"));
                Assert.That(component.Markup, Does.Contain("State change mode"));
                Assert.That(component.Markup, Does.Contain("Local only"));
                Assert.That(component.Markup, Does.Contain("Mode help"));
            });
        }

        [Test]
        public async Task StateChangePopup_RenderedHidden_DoesNotRenderPopupBody()
        {
            await using BunitContext context = CreatePopupContext(Roles.Admin, out _);

            IRenderedComponent<MonitorWorkflowStateChangePopup> component = RenderStateChangePopup(context, display: false);

            Assert.Multiple(() =>
            {
                Assert.That(component.Markup, Does.Not.Contain("Change state: Ticket 42"));
                Assert.That(component.Markup, Does.Not.Contain("Promote to"));
                Assert.That(component.FindAll("button"), Is.Empty);
            });
        }

        [Test]
        public async Task StateChangePopup_SaveAndCancelButtons_InvokeCallbacks()
        {
            await using BunitContext context = CreatePopupContext(Roles.Admin, out _);
            bool applied = false;
            bool closed = false;
            IRenderedComponent<MonitorWorkflowStateChangePopup> component = RenderStateChangePopup(context,
                applyStateChange: () =>
                {
                    applied = true;
                    return Task.CompletedTask;
                },
                closeStateDialog: () => closed = true);

            component.WaitForAssertion(() => Assert.That(component.Find("button.btn-primary").HasAttribute("disabled"), Is.False));
            component.Find("button.btn-primary").Click();
            component.Find("button.btn-secondary").Click();

            Assert.Multiple(() =>
            {
                Assert.That(applied, Is.True);
                Assert.That(closed, Is.True);
                Assert.That(component.Instance.Display, Is.False);
            });
        }

        [TestCase(Roles.Auditor)]
        public async Task StateChangePopup_NonAdminGetsDisabledSaveButton(string role)
        {
            await using BunitContext context = CreatePopupContext(role, out _);

            IRenderedComponent<MonitorWorkflowStateChangePopup> component = RenderStateChangePopup(context);

            component.WaitForAssertion(() =>
            {
                var saveButtons = component.FindAll("button.btn-primary");
                Assert.That(saveButtons, Has.Count.EqualTo(1));
                Assert.That(saveButtons[0].HasAttribute("disabled"), Is.True);
            });
        }

        internal static BunitContext CreatePopupContext(string role, out MonitorWorkflowUserConfig userConfig)
        {
            BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddScoped<DomEventService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new MonitoringTestAuthStateProvider(role));
            userConfig = new MonitorWorkflowUserConfig();
            userConfig.User.Roles = [role];
            userConfig.SetExecutionMode(role);
            context.Services.AddSingleton<UserConfig>(userConfig);
            return context;
        }

        private static IRenderedComponent<MonitorWorkflowStateChangePopup> RenderStateChangePopup(BunitContext context, bool display = true,
            Func<Task>? applyStateChange = null, Action? closeStateDialog = null)
        {
            IRenderedComponent<CascadingAuthenticationState> wrapper = context.Render<CascadingAuthenticationState>(parameters => parameters
                .AddChildContent<MonitorWorkflowStateChangePopup>(child => child
                    .Add(p => p.Display, display)
                    .Add(p => p.ObjectName, "Ticket 42")
                    .Add(p => p.TargetStateId, 3)
                    .Add(p => p.StateChangeMode, MonitoringStateChangeMode.LocalOnly)
                    .Add(p => p.AvailableTargetStateIds, [2, 3])
                    .Add(p => p.StateNames, new Dictionary<int, string> { [2] = "Approved", [3] = "Implementation" })
                    .Add(p => p.ApplyStateChange, applyStateChange ?? (() => Task.CompletedTask))
                    .Add(p => p.CloseStateDialog, closeStateDialog ?? (() => { }))));
            return wrapper.FindComponent<MonitorWorkflowStateChangePopup>();
        }
    }
}
