using System.Security.Claims;
using Bunit;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data.Workflow;
using FWO.Ui.Services;
using FWO.Ui.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class UiConfirmDialogsTest
    {
        [Test]
        public async Task ConfirmCancelClosesWithoutRunningTheAction()
        {
            await using BunitContext context = CreateContext(Roles.Admin);
            int actions = 0;
            List<bool> visibility = [];
            IRenderedComponent<Confirm> confirmation = context.Render<CascadingAuthenticationState>(parameters => parameters
                .AddChildContent<Confirm>(child => child
                    .Add(p => p.Display, true)
                    .Add(p => p.Message, "<b>plain text</b>")
                    .Add(p => p.PerformAction, () => { actions++; return Task.CompletedTask; })
                    .Add(p => p.DisplayChanged, value => visibility.Add(value))))
                .FindComponent<Confirm>();

            Assert.That(confirmation.FindAll("p b"), Is.Empty);
            confirmation.Find("button.btn-secondary").Click();
            Assert.Multiple(() =>
            {
                Assert.That(actions, Is.Zero);
                Assert.That(visibility, Is.EqualTo(new List<bool> { false }));
                Assert.That(confirmation.Instance.Display, Is.False);
            });
        }

        [Test]
        public async Task ConfirmDeleteDisabledAndUnauthorizedButtonsCannotDelete()
        {
            await using BunitContext context = CreateContext(Roles.Auditor);
            List<bool> visibility = [];
            IRenderedComponent<ConfirmDelete> confirmation = context.Render<CascadingAuthenticationState>(parameters => parameters
                .AddChildContent<ConfirmDelete>(child => child
                    .Add(p => p.Display, true)
                    .Add(p => p.DeleteMessage, "delete item")
                    .Add(p => p.WarningMessage, "take care")
                    .Add(p => p.Enabled, false)
                    .Add(p => p.Remove, true)
                    .Add(p => p.DisplayChanged, value => visibility.Add(value))))
                .FindComponent<ConfirmDelete>();

            Assert.That(confirmation.Find("button.btn-danger").HasAttribute("disabled"), Is.True);
            Assert.That(confirmation.Markup, Does.Contain("take care"));
            confirmation.Find("button.btn-secondary").Click();
            Assert.That(visibility, Is.EqualTo(new List<bool> { false }));
        }

        [Test]
        public async Task StatePopupRendersSelectionAndConfirmsIt()
        {
            await using BunitContext context = CreateContext(Roles.Admin);
            WfState state = new() { Id = 13, Name = "selected" };
            WfState? selected = null;
            int confirmations = 0;
            IRenderedComponent<SelectStatePopup> popup = context.Render<CascadingAuthenticationState>(parameters => parameters
                .AddChildContent<SelectStatePopup>(child => child
                    .Add(p => p.Display, true)
                    .Add(p => p.States, [state])
                    .Add(p => p.SelectedState, state)
                    .Add(p => p.SelectedStateChanged, value => selected = value)
                    .Add(p => p.OnConfirm, () => confirmations++)))
                .FindComponent<SelectStatePopup>();

            popup.FindComponent<Dropdown<WfState>>().Find("input").Focus();
            Assert.That(popup.FindAll(".dropdown-menu button"), Is.Not.Empty);
            popup.Find("button.btn-primary").Click();
            Assert.That(selected, Is.SameAs(state));
            Assert.That(confirmations, Is.EqualTo(1));
        }

        [Test]
        public async Task StatePopupDisablesAddForUnauthorizedRole()
        {
            await using BunitContext context = CreateContext(Roles.Auditor);
            WfState state = new() { Id = 13, Name = "selected" };
            IRenderedComponent<SelectStatePopup> popup = context.Render<CascadingAuthenticationState>(parameters => parameters
                .AddChildContent<SelectStatePopup>(child => child
                    .Add(p => p.Display, true)
                    .Add(p => p.States, [state])
                    .Add(p => p.SelectedState, state)))
                .FindComponent<SelectStatePopup>();

            Assert.That(popup.Find("button.btn-primary").HasAttribute("disabled"), Is.True);
        }

        private static BunitContext CreateContext(string role)
        {
            BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            SimulatedUserConfig config = new();
            config.User.Roles = [role];
            context.Services.AddSingleton<UserConfig>(config);
            context.Services.AddSingleton(new DomEventService());
            context.Services.AddSingleton<AuthenticationStateProvider>(new DialogAuthStateProvider(role));
            return context;
        }

        private sealed class DialogAuthStateProvider(string role) : AuthenticationStateProvider
        {
            public override Task<AuthenticationState> GetAuthenticationStateAsync()
            {
                ClaimsPrincipal user = new(new ClaimsIdentity([new Claim(ClaimTypes.Role, role)], "Test"));
                return Task.FromResult(new AuthenticationState(user));
            }
        }
    }
}
