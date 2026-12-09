using AngleSharp.Dom;
using Bunit;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Ui.Pages.Settings;
using FWO.Ui.Services;
using FWO.Ui.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Tests the popup assigning a user or group found in an LDAP: the preselection, the assign and cancel
    /// buttons, the loading state and the read-only view of auditors.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    internal class UiSelectFromLdapTest
    {
        private static readonly List<UiUser> kUsers =
        [
            new() { Dn = "uid=anna,ou=people,dc=example,dc=com", Name = "anna" },
            new() { Dn = "uid=bob,ou=people,dc=example,dc=com", Name = "bob" }
        ];
        private static readonly List<string> kGroups = ["cn=admins,ou=groups,dc=example,dc=com", "cn=ops,ou=groups,dc=example,dc=com"];

        private readonly List<bool> displayChanges = [];

        [SetUp]
        public void SetUp()
        {
            displayChanges.Clear();
        }

        [Test]
        public async Task UserSelect_PreselectsFirstUserAndAssignsIt()
        {
            List<UiUser> assignedUsers = [];
            await using BunitContext context = CreateContext(Roles.Admin, out SimulatedUserConfig userConfig);
            IRenderedComponent<SelectFromLdap> popup = RenderPopup(context, parameters => parameters
                .Add(p => p.UserSelect, true)
                .Add(p => p.LdapName, "ldap.example.com")
                .Add(p => p.LdapUsers, kUsers)
                .Add(p => p.AddUser, user => { assignedUsers.Add(user); return Task.CompletedTask; }));

            await popup.InvokeAsync(() => popup.Find("input[id^='dropdown-input-']").Focus());

            Assert.Multiple(() =>
            {
                Assert.That(popup.Markup, Does.Contain($"{userConfig.GetText("select_from_ldap")}: ldap.example.com"));
                Assert.That(popup.Markup, Does.Contain(kUsers[1].Dn));
                Assert.That(popup.FindComponents<Dropdown<string>>(), Is.Empty);
            });

            await popup.InvokeAsync(() => FindButton(popup, userConfig.GetText("assign")).Click());

            Assert.Multiple(() =>
            {
                Assert.That(assignedUsers, Is.EqualTo(new List<UiUser> { kUsers[0] }));
                Assert.That(displayChanges, Is.EqualTo(new List<bool> { false }));
            });
        }

        [Test]
        public async Task GroupSelect_PreselectsFirstGroupAndAssignsIt()
        {
            List<string> assignedGroups = [];
            await using BunitContext context = CreateContext(Roles.Admin, out SimulatedUserConfig userConfig);
            IRenderedComponent<SelectFromLdap> popup = RenderPopup(context, parameters => parameters
                .Add(p => p.GroupSelect, true)
                .Add(p => p.LdapGroups, kGroups)
                .Add(p => p.AddGroup, group => { assignedGroups.Add(group); return Task.CompletedTask; }));

            await popup.InvokeAsync(() => FindButton(popup, userConfig.GetText("assign")).Click());

            Assert.Multiple(() =>
            {
                Assert.That(popup.FindComponents<Dropdown<UiUser>>(), Is.Empty);
                Assert.That(assignedGroups, Is.EqualTo(new List<string> { kGroups[0] }));
                Assert.That(displayChanges, Is.EqualTo(new List<bool> { false }));
            });
        }

        [Test]
        public async Task EmptyResults_AssignAnEmptyUserAndGroup()
        {
            List<UiUser> assignedUsers = [];
            List<string> assignedGroups = [];
            await using BunitContext context = CreateContext(Roles.Admin, out SimulatedUserConfig userConfig);
            // assigning closes the popup, so each selection gets a popup of its own
            IRenderedComponent<SelectFromLdap> userPopup = RenderPopup(context, parameters => parameters
                .Add(p => p.UserSelect, true)
                .Add(p => p.AddUser, user => { assignedUsers.Add(user); return Task.CompletedTask; }));
            IRenderedComponent<SelectFromLdap> groupPopup = RenderPopup(context, parameters => parameters
                .Add(p => p.GroupSelect, true)
                .Add(p => p.AddGroup, group => { assignedGroups.Add(group); return Task.CompletedTask; }));

            await userPopup.InvokeAsync(() => FindButton(userPopup, userConfig.GetText("assign")).Click());
            await groupPopup.InvokeAsync(() => FindButton(groupPopup, userConfig.GetText("assign")).Click());

            Assert.Multiple(() =>
            {
                Assert.That(assignedUsers.Single().Dn, Is.Empty);
                Assert.That(assignedGroups, Is.EqualTo(new List<string> { "" }));
            });
        }

        [Test]
        public async Task Auditor_SeesDisabledAssignButtons()
        {
            await using BunitContext context = CreateContext(Roles.Auditor, out SimulatedUserConfig userConfig);
            IRenderedComponent<SelectFromLdap> popup = RenderPopup(context, parameters => parameters
                .Add(p => p.UserSelect, true)
                .Add(p => p.GroupSelect, true)
                .Add(p => p.LdapUsers, kUsers)
                .Add(p => p.LdapGroups, kGroups));

            List<IElement> assignButtons = [.. popup.FindAll("button").Where(button => button.TextContent.Trim() == userConfig.GetText("assign"))];

            Assert.Multiple(() =>
            {
                Assert.That(assignButtons, Has.Count.EqualTo(2));
                Assert.That(assignButtons.All(button => button.HasAttribute("disabled")), Is.True);
            });
        }

        [Test]
        public async Task Loading_ShowsSpinnerInsteadOfTheSelection()
        {
            await using BunitContext context = CreateContext(Roles.Admin, out _);

            IRenderedComponent<SelectFromLdap> popup = RenderPopup(context, parameters => parameters
                .Add(p => p.Loading, true)
                .Add(p => p.UserSelect, true)
                .Add(p => p.LdapUsers, kUsers));

            Assert.Multiple(() =>
            {
                Assert.That(popup.FindComponents<Loading>(), Has.Count.EqualTo(1));
                Assert.That(popup.FindComponents<Dropdown<UiUser>>(), Is.Empty);
            });
        }

        [Test]
        public async Task Cancel_ClosesThePopup()
        {
            await using BunitContext context = CreateContext(Roles.Admin, out SimulatedUserConfig userConfig);
            IRenderedComponent<SelectFromLdap> popup = RenderPopup(context, parameters => parameters.Add(p => p.UserSelect, true));

            await popup.InvokeAsync(() => FindButton(popup, userConfig.GetText("cancel")).Click());

            Assert.That(displayChanges, Is.EqualTo(new List<bool> { false }));
        }

        [Test]
        public async Task Hidden_RendersNoSelection()
        {
            await using BunitContext context = CreateContext(Roles.Admin, out _);

            IRenderedComponent<SelectFromLdap> popup = RenderPopup(context, parameters => parameters
                .Add(p => p.UserSelect, true)
                .Add(p => p.LdapUsers, kUsers), display: false);

            Assert.That(popup.Markup.Trim(), Is.Empty);
        }

        private IRenderedComponent<SelectFromLdap> RenderPopup(BunitContext context, Action<ComponentParameterCollectionBuilder<SelectFromLdap>> configure, bool display = true)
        {
            Task<AuthenticationState> authState = context.Services.GetRequiredService<AuthenticationStateProvider>().GetAuthenticationStateAsync();
            return context.Render<SelectFromLdap>(parameters =>
            {
                parameters
                    .AddCascadingValue(authState)
                    .Add(p => p.Display, display)
                    .Add(p => p.DisplayChanged, (bool display) => displayChanges.Add(display));
                configure(parameters);
            });
        }

        private static BunitContext CreateContext(string role, out SimulatedUserConfig userConfig)
        {
            BunitContext context = new();
            userConfig = new SimulatedUserConfig { ModIconify = false };
            userConfig.User.Roles = [role];
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddLocalization();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new MonitoringTestAuthStateProvider(role));
            context.Services.AddSingleton<UserConfig>(userConfig);
            context.Services.AddScoped<DomEventService>();
            return context;
        }

        private static IElement FindButton(IRenderedComponent<SelectFromLdap> popup, string text)
        {
            return popup.FindAll("button").Single(button => button.TextContent.Trim() == text);
        }
    }
}
