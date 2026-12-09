using AngleSharp.Dom;
using Bunit;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Middleware.Client;
using FWO.Test.Mocks;
using FWO.Ui.Pages.Settings;
using FWO.Ui.Services;
using FWO.Ui.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Threading;

namespace FWO.Test
{
    /// <summary>
    /// Tests the popup assigning an active user, an internal group or a user or group searched in an LDAP,
    /// including the creation of the tenant of an assigned LDAP entry and the error paths.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    internal class UiSearchUserTest
    {
        private const string kOwnerGroupDn = "cn=owners,ou=group,dc=fworch,dc=internal";
        private const string kPlainGroupDn = "cn=plain,ou=group,dc=fworch,dc=internal";
        private const string kInternalGroupsJson = $$"""
            [
                { "GroupDn": "{{kPlainGroupDn}}", "OwnerGroup": false, "Members": [] },
                { "GroupDn": "{{kOwnerGroupDn}}", "OwnerGroup": true, "Members": ["uid=carl,ou=people,dc=fworch,dc=internal"] }
            ]
            """;

        private const string kUsersBody = """
            [
              { "UserDn": "uid=alice,ou=users,dc=fworch,dc=internal" },
              { "UserDn": "uid=bob,ou=users,dc=fworch,dc=internal" }
            ]
            """;
        private const string kGroupsBody = """["cn=grp1,ou=groups,dc=fworch,dc=internal", "cn=grp2,ou=groups,dc=fworch,dc=internal"]""";

        private readonly List<(Exception? Exception, string Title, string Message, bool Error)> messages = [];
        private readonly List<bool> displayChanges = [];

        [SetUp]
        public void SetUp()
        {
            messages.Clear();
            displayChanges.Clear();
        }

        [Test]
        public async Task UserMode_AssignsTheSelectedActiveUser()
        {
            SearchUserApiConn apiConn = new();
            List<UiUser> assignedUsers = [];
            await using BunitContext context = CreateContext(Roles.Admin, apiConn, CreateHandler(), out SimulatedUserConfig userConfig);
            IRenderedComponent<SearchUser> popup = RenderPopup(context, parameters => parameters
                .Add(p => p.UserSearchMode, true)
                .Add(p => p.Title, "Owner A")
                .Add(p => p.AddUser, user => { assignedUsers.Add(user); return Task.CompletedTask; }));

            foreach (IElement dropdownInput in popup.FindAll("input[id^='dropdown-input-']").ToList())
            {
                await popup.InvokeAsync(() => dropdownInput.Focus());
            }

            Assert.Multiple(() =>
            {
                Assert.That(popup.Markup, Does.Contain($"{userConfig.GetText("assign_user")}: Owner A"));
                Assert.That(popup.Markup, Does.Contain("Second LDAP"));
                Assert.That(popup.FindComponent<Dropdown<UiUser>>().Instance.Elements.Select(user => user.DbId), Is.EqualTo(new List<int> { 3 }));
                Assert.That(popup.FindComponents<Dropdown<string>>(), Is.Empty);
            });

            await popup.InvokeAsync(() => FindButton(popup, userConfig.GetText("assign")).Click());

            Assert.Multiple(() =>
            {
                Assert.That(assignedUsers.Single().DbId, Is.EqualTo(3));
                Assert.That(displayChanges, Is.EqualTo(new List<bool> { false }));
                Assert.That(messages, Is.Empty);
            });
        }

        [Test]
        public async Task GroupMode_OffersOnlyOwnerGroupsWhenRequestedAndAssignsTheSelectedOne()
        {
            List<string> assignedGroups = [];
            await using BunitContext context = CreateContext(Roles.Admin, new SearchUserApiConn(), CreateHandler(), out SimulatedUserConfig userConfig);
            IRenderedComponent<SearchUser> popup = RenderPopup(context, parameters => parameters
                .Add(p => p.GroupSearchMode, true)
                .Add(p => p.OwnerGroupsOnly, true)
                .Add(p => p.AddGroup, group => { assignedGroups.Add(group); return Task.CompletedTask; }));

            Assert.Multiple(() =>
            {
                Assert.That(popup.Markup, Does.Contain($"{userConfig.GetText("assign_group")}: "));
                Assert.That(popup.FindComponent<Dropdown<string>>().Instance.Elements, Is.EqualTo(new List<string> { kOwnerGroupDn }));
                Assert.That(popup.FindComponents<Dropdown<UiUser>>(), Is.Empty);
            });

            await popup.InvokeAsync(() => FindButton(popup, userConfig.GetText("assign")).Click());

            Assert.Multiple(() =>
            {
                Assert.That(assignedGroups, Is.EqualTo(new List<string> { kOwnerGroupDn }));
                Assert.That(displayChanges, Is.EqualTo(new List<bool> { false }));
            });
        }

        [Test]
        public async Task Auditor_SeesDisabledAssignButtons()
        {
            await using BunitContext context = CreateContext(Roles.Auditor, new SearchUserApiConn(), CreateHandler(), out SimulatedUserConfig userConfig);

            IRenderedComponent<SearchUser> popup = RenderPopup(context, parameters => parameters
                .Add(p => p.UserSearchMode, true)
                .Add(p => p.GroupSearchMode, true));

            List<IElement> assignButtons = FindButtons(popup, userConfig.GetText("assign"));
            Assert.Multiple(() =>
            {
                Assert.That(assignButtons, Has.Count.EqualTo(2));
                Assert.That(assignButtons.All(button => button.HasAttribute("disabled")), Is.True);
            });
        }

        [Test]
        public async Task Init_WithoutLdapsUsersAndReadableGroupsAssignsEmptySelections()
        {
            SearchUserApiConn apiConn = new() { Ldaps = [], Users = [] };
            RoutedMiddlewareHandler handler = new RoutedMiddlewareHandler().Respond(HttpMethod.Get, "Group", HttpStatusCode.InternalServerError, "{}");
            List<UiUser> assignedUsers = [];
            List<string> assignedGroups = [];
            await using BunitContext context = CreateContext(Roles.Admin, apiConn, handler, out SimulatedUserConfig userConfig);
            // assigning closes the popup, so each mode gets a popup of its own
            IRenderedComponent<SearchUser> userPopup = RenderPopup(context, parameters => parameters
                .Add(p => p.UserSearchMode, true)
                .Add(p => p.AddUser, user => { assignedUsers.Add(user); return Task.CompletedTask; }));
            IRenderedComponent<SearchUser> groupPopup = RenderPopup(context, parameters => parameters
                .Add(p => p.GroupSearchMode, true)
                .Add(p => p.AddGroup, group => { assignedGroups.Add(group); return Task.CompletedTask; }));

            await userPopup.InvokeAsync(() => FindButton(userPopup, userConfig.GetText("assign")).Click());
            await groupPopup.InvokeAsync(() => FindButton(groupPopup, userConfig.GetText("assign")).Click());

            Assert.Multiple(() =>
            {
                Assert.That(assignedUsers.Single().Dn, Is.Empty);
                Assert.That(assignedGroups, Is.EqualTo(new List<string> { "" }));
                Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                    message => message.Title == userConfig.GetText("fetch_groups") && message.Message == userConfig.GetText("E5231") && message.Error));
            });
        }

        [Test]
        public async Task Init_ErrorIsReported()
        {
            await using BunitContext context = CreateContext(Roles.Admin, new SearchUserApiConn { ThrowOnLdaps = true }, CreateHandler(), out SimulatedUserConfig userConfig);

            RenderPopup(context, parameters => parameters.Add(p => p.UserSearchMode, true));

            Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                message => message.Exception is InvalidOperationException && message.Title == userConfig.GetText("fetch_data") && message.Error));
        }

        [Test]
        public async Task SearchUsers_ShowsFoundUsersAndAssignsOneCreatingItsTenant()
        {
            SearchUserApiConn apiConn = new();
            RoutedMiddlewareHandler handler = CreateHandler().Respond(HttpMethod.Post, "User/Get", HttpStatusCode.OK,
                """[{ "UserDn": "uid=anna,ou=tenant1,dc=example,dc=com" }]""");
            List<UiUser> assignedUsers = [];
            await using BunitContext context = CreateContext(Roles.Admin, apiConn, handler, out SimulatedUserConfig userConfig);
            IRenderedComponent<SearchUser> popup = RenderPopup(context, parameters => parameters
                .Add(p => p.UserSearchMode, true)
                .Add(p => p.AddUser, user => { assignedUsers.Add(user); return Task.CompletedTask; }));

            await popup.InvokeAsync(() => popup.Find("#lblSearchPattern").Change("ann"));
            await popup.InvokeAsync(() => FindButton(popup, userConfig.GetText("search")).Click());

            IRenderedComponent<SelectFromLdap> selection = popup.FindComponent<SelectFromLdap>();
            Assert.Multiple(() =>
            {
                Assert.That(selection.Instance.Display, Is.True);
                Assert.That(selection.Instance.Loading, Is.False);
                Assert.That(selection.Instance.LdapUsers.Select(user => user.Name), Is.EqualTo(new List<string> { "anna" }));
                Assert.That(popup.Find("#lblSearchPattern").GetAttribute("value"), Is.Empty);
                Assert.That(handler.Requests.Single(request => request.Path == "User/Get").Body, Does.Contain("ann"));
            });

            // the assign button of the search result popup
            await popup.InvokeAsync(() => FindButtons(popup, userConfig.GetText("assign")).Last().Click());

            Assert.Multiple(() =>
            {
                Assert.That(assignedUsers.Single().Dn, Is.EqualTo("uid=anna,ou=tenant1,dc=example,dc=com"));
                Assert.That(apiConn.AddedTenantNames, Has.Count.EqualTo(1));
                Assert.That(displayChanges, Does.Contain(false));
                Assert.That(messages, Is.Empty);
            });
        }

        [Test]
        public async Task Search_PatternShorterThanTheLdapRequiresIsRejected()
        {
            RoutedMiddlewareHandler handler = CreateHandler();
            await using BunitContext context = CreateContext(Roles.Admin, new SearchUserApiConn(), handler, out SimulatedUserConfig userConfig);
            IRenderedComponent<SearchUser> popup = RenderPopup(context, parameters => parameters.Add(p => p.UserSearchMode, true));

            await popup.InvokeAsync(() => popup.Find("#lblSearchPattern").Change("a"));
            await popup.InvokeAsync(() => FindButton(popup, userConfig.GetText("search")).Click());

            Assert.Multiple(() =>
            {
                Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                    message => message.Message == userConfig.GetText("E5252") + "2"));
                Assert.That(handler.CountRequests(HttpMethod.Post, "User/Get"), Is.Zero);
            });
        }

        [Test]
        public async Task SearchGroups_AssignsFoundGroupWithoutCreatingAKnownTenant()
        {
            SearchUserApiConn apiConn = new() { KnownTenant = true };
            RoutedMiddlewareHandler handler = CreateHandler().Respond(HttpMethod.Post, "Group/Get", HttpStatusCode.OK,
                """["cn=ldapgroup,ou=tenant1,dc=example,dc=com"]""");
            List<string> assignedGroups = [];
            await using BunitContext context = CreateContext(Roles.Admin, apiConn, handler, out SimulatedUserConfig userConfig);
            IRenderedComponent<SearchUser> popup = RenderPopup(context, parameters => parameters
                .Add(p => p.GroupSearchMode, true)
                .Add(p => p.AddGroup, group => { assignedGroups.Add(group); return Task.CompletedTask; }));

            await popup.InvokeAsync(() => popup.Find("#lblSearchPattern").Change("ldap"));
            await popup.InvokeAsync(() => FindButton(popup, userConfig.GetText("search")).Click());
            await popup.InvokeAsync(() => FindButtons(popup, userConfig.GetText("assign")).Last().Click());

            Assert.Multiple(() =>
            {
                Assert.That(assignedGroups, Is.EqualTo(new List<string> { "cn=ldapgroup,ou=tenant1,dc=example,dc=com" }));
                Assert.That(apiConn.TenantQueries, Is.EqualTo(1));
                Assert.That(apiConn.AddedTenantNames, Is.Empty);
            });
        }

        [Test]
        public async Task Search_FailedResponsesAreReported()
        {
            RoutedMiddlewareHandler handler = CreateHandler()
                .Respond(HttpMethod.Post, "User/Get", HttpStatusCode.InternalServerError, "{}")
                .Respond(HttpMethod.Post, "Group/Get", HttpStatusCode.InternalServerError, "{}");
            await using BunitContext context = CreateContext(Roles.Admin, new SearchUserApiConn(), handler, out SimulatedUserConfig userConfig);
            IRenderedComponent<SearchUser> popup = RenderPopup(context, parameters => parameters
                .Add(p => p.UserSearchMode, true)
                .Add(p => p.GroupSearchMode, true));

            await popup.InvokeAsync(() => popup.Find("#lblSearchPattern").Change("abc"));
            await popup.InvokeAsync(() => FindButton(popup, userConfig.GetText("search")).Click());

            Assert.Multiple(() =>
            {
                Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                    message => message.Title == userConfig.GetText("fetch_users") && message.Message == userConfig.GetText("E5208") && message.Error));
                Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                    message => message.Title == userConfig.GetText("fetch_groups") && message.Message == userConfig.GetText("E5231") && message.Error));
                Assert.That(popup.FindComponent<SelectFromLdap>().Instance.LdapUsers, Is.Empty);
            });
        }

        [Test]
        public async Task Search_UnexpectedErrorIsReported()
        {
            await using BunitContext context = CreateContext(Roles.Admin, new SearchUserApiConn(), CreateHandler(), out SimulatedUserConfig userConfig);
            IRenderedComponent<SearchUser> popup = RenderPopup(context, parameters => parameters.Add(p => p.UserSearchMode, true));
            // without a middleware client the search fails before any response can be checked
            typeof(SearchUser).GetProperty("middlewareClient", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(popup.Instance, null);

            await popup.InvokeAsync(() => popup.Find("#lblSearchPattern").Change("abc"));
            await popup.InvokeAsync(() => FindButton(popup, userConfig.GetText("search")).Click());

            Assert.Multiple(() =>
            {
                Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                    message => message.Title == userConfig.GetText("fetch_users") && message.Message == "" && message.Error));
                Assert.That(popup.FindComponent<SelectFromLdap>().Instance.Loading, Is.False);
            });
        }

        [Test]
        public async Task AddTenant_SkipsInternalLdapsAndSwallowsQueryErrors()
        {
            SearchUserApiConn apiConn = new() { ThrowOnTenantQuery = true };
            await using BunitContext context = CreateContext(Roles.Admin, apiConn, CreateHandler(), out _);
            IRenderedComponent<SearchUser> popup = RenderPopup(context, parameters => parameters.Add(p => p.UserSearchMode, true));
            MethodInfo addTenant = typeof(SearchUser).GetMethod("addTenantIfNew", BindingFlags.NonPublic | BindingFlags.Instance)!;
            UiLdapConnection internalLdap = new() { TenantLevel = 1, UserSearchPath = "ou=people,dc=fworch,dc=internal" };
            UiLdapConnection externalLdap = new() { TenantLevel = 1, UserSearchPath = "ou=people,dc=example,dc=com" };

            await popup.InvokeAsync(() => (Task)addTenant.Invoke(popup.Instance, ["uid=anna,ou=tenant1,dc=example,dc=com", internalLdap])!);
            Assert.That(apiConn.TenantQueries, Is.Zero);

            await popup.InvokeAsync(() => (Task)addTenant.Invoke(popup.Instance, ["uid=anna,ou=tenant1,dc=example,dc=com", externalLdap])!);
            Assert.Multiple(() =>
            {
                Assert.That(apiConn.TenantQueries, Is.EqualTo(1));
                Assert.That(apiConn.AddedTenantNames, Is.Empty);
            });
        }

        [Test]
        public async Task SearchInLdap_TooShortPattern_ShowsErrorAndDoesNotSearch()
        {
            PathHandler handler = new();
            SearchUser component = CreateComponent(handler, out List<UiMessage> uiMessages, userMode: true, groupMode: true);
            SetMember(component, "searchPattern", "ab");

            await InvokeTask(component, "SearchInLdap");

            Assert.Multiple(() =>
            {
                Assert.That(handler.Requests, Is.Empty);
                Assert.That(uiMessages, Has.Count.EqualTo(1));
                Assert.That(uiMessages[0].Message, Is.EqualTo(GetUserConfig(component).GetText("E5252") + "3"));
                Assert.That(uiMessages[0].IsError, Is.True);
                Assert.That(GetMember<string>(component, "searchPattern"), Is.EqualTo("ab"));
                Assert.That(GetMember<bool>(component, "SearchInProgress"), Is.False);
            });
        }

        [Test]
        public async Task SearchInLdap_UserMode_SearchesOnlyUsersAndResetsPattern()
        {
            PathHandler handler = new() { UsersStatus = HttpStatusCode.OK, UsersBody = kUsersBody };
            SearchUser component = CreateComponent(handler, out List<UiMessage> uiMessages, userMode: true, groupMode: false);
            SetMember(component, "searchPattern", "abc");

            await InvokeTask(component, "SearchInLdap");

            Assert.Multiple(() =>
            {
                Assert.That(handler.Requests, Has.Count.EqualTo(1));
                Assert.That(handler.Requests[0], Does.EndWith("User/Get"));
                Assert.That(GetMember<List<UiUser>>(component, "ldapUsers"), Has.Count.EqualTo(2));
                Assert.That(GetMember<List<string>>(component, "ldapGroups"), Is.Empty);
                Assert.That(GetMember<string>(component, "searchPattern"), Is.EqualTo(""));
                Assert.That(GetMember<bool>(component, "SearchInProgress"), Is.False);
                Assert.That(GetMember<bool>(component, "SearchInLdapMode"), Is.True);
                Assert.That(uiMessages, Is.Empty);
            });
        }

        [Test]
        public async Task SearchInLdap_GroupMode_SearchesOnlyGroups()
        {
            PathHandler handler = new() { GroupsStatus = HttpStatusCode.OK, GroupsBody = kGroupsBody };
            SearchUser component = CreateComponent(handler, out List<UiMessage> uiMessages, userMode: false, groupMode: true);
            SetMember(component, "searchPattern", "abc");

            await InvokeTask(component, "SearchInLdap");

            Assert.Multiple(() =>
            {
                Assert.That(handler.Requests, Has.Count.EqualTo(1));
                Assert.That(handler.Requests[0], Does.EndWith("Group/Get"));
                Assert.That(GetMember<List<string>>(component, "ldapGroups"), Has.Count.EqualTo(2));
                Assert.That(GetMember<List<UiUser>>(component, "ldapUsers"), Is.Empty);
                Assert.That(uiMessages, Is.Empty);
            });
        }

        [Test]
        public async Task SearchInLdap_BothModes_SearchesUsersAndGroups()
        {
            PathHandler handler = new()
            {
                UsersStatus = HttpStatusCode.OK,
                UsersBody = kUsersBody,
                GroupsStatus = HttpStatusCode.OK,
                GroupsBody = kGroupsBody
            };
            SearchUser component = CreateComponent(handler, out List<UiMessage> uiMessages, userMode: true, groupMode: true);
            SetMember(component, "searchPattern", "abc");

            await InvokeTask(component, "SearchInLdap");

            Assert.Multiple(() =>
            {
                Assert.That(handler.Requests, Has.Count.EqualTo(2));
                Assert.That(GetMember<List<UiUser>>(component, "ldapUsers"), Has.Count.EqualTo(2));
                Assert.That(GetMember<List<string>>(component, "ldapGroups"), Has.Count.EqualTo(2));
                Assert.That(uiMessages, Is.Empty);
            });
        }

        [Test]
        public async Task SearchLdapUsers_Ok_FillsDnAndNameFromDistName()
        {
            PathHandler handler = new() { UsersStatus = HttpStatusCode.OK, UsersBody = kUsersBody };
            SearchUser component = CreateComponent(handler, out List<UiMessage> uiMessages, userMode: true, groupMode: false);
            SetMember(component, "searchPattern", "abc");

            await InvokeTask(component, "SearchLdapUsers");

            List<UiUser> users = GetMember<List<UiUser>>(component, "ldapUsers");
            Assert.Multiple(() =>
            {
                Assert.That(users.Select(u => u.Dn), Is.EqualTo(new List<string> { "uid=alice,ou=users,dc=fworch,dc=internal", "uid=bob,ou=users,dc=fworch,dc=internal" }));
                Assert.That(users.Select(u => u.Name), Is.EqualTo(new List<string> { "alice", "bob" }));
                Assert.That(uiMessages, Is.Empty);
            });
        }

        [Test]
        public async Task SearchLdapUsers_ClearsPreviousResultsBeforeSearching()
        {
            PathHandler handler = new() { UsersStatus = HttpStatusCode.OK, UsersBody = "[]" };
            SearchUser component = CreateComponent(handler, out _, userMode: true, groupMode: false);
            GetMember<List<UiUser>>(component, "ldapUsers").Add(new UiUser { Dn = "uid=old,dc=x", Name = "old" });

            await InvokeTask(component, "SearchLdapUsers");

            Assert.That(GetMember<List<UiUser>>(component, "ldapUsers"), Is.Empty);
        }

        [TestCase(HttpStatusCode.InternalServerError, "[]")]
        [TestCase(HttpStatusCode.OK, "null")]
        public async Task SearchLdapUsers_FailureOrNullData_ShowsE5208(HttpStatusCode status, string body)
        {
            PathHandler handler = new() { UsersStatus = status, UsersBody = body };
            SearchUser component = CreateComponent(handler, out List<UiMessage> uiMessages, userMode: true, groupMode: false);
            GetMember<List<UiUser>>(component, "ldapUsers").Add(new UiUser { Dn = "uid=old,dc=x", Name = "old" });

            await InvokeTask(component, "SearchLdapUsers");

            Assert.Multiple(() =>
            {
                Assert.That(uiMessages, Has.Count.EqualTo(1));
                Assert.That(uiMessages[0].Message, Is.EqualTo(GetUserConfig(component).GetText("E5208")));
                Assert.That(uiMessages[0].IsError, Is.True);
                Assert.That(GetMember<List<UiUser>>(component, "ldapUsers"), Is.Empty);
            });
        }

        [Test]
        public async Task SearchLdapGroups_Ok_SetsGroups()
        {
            PathHandler handler = new() { GroupsStatus = HttpStatusCode.OK, GroupsBody = kGroupsBody };
            SearchUser component = CreateComponent(handler, out List<UiMessage> uiMessages, userMode: false, groupMode: true);

            await InvokeTask(component, "SearchLdapGroups");

            Assert.Multiple(() =>
            {
                Assert.That(GetMember<List<string>>(component, "ldapGroups"), Is.EqualTo(new List<string> { "cn=grp1,ou=groups,dc=fworch,dc=internal", "cn=grp2,ou=groups,dc=fworch,dc=internal" }));
                Assert.That(uiMessages, Is.Empty);
            });
        }

        [Test]
        public async Task SearchLdapGroups_Failure_ShowsE5231()
        {
            PathHandler handler = new() { GroupsStatus = HttpStatusCode.BadGateway, GroupsBody = "[]" };
            SearchUser component = CreateComponent(handler, out List<UiMessage> uiMessages, userMode: false, groupMode: true);

            await InvokeTask(component, "SearchLdapGroups");

            Assert.Multiple(() =>
            {
                Assert.That(uiMessages, Has.Count.EqualTo(1));
                Assert.That(uiMessages[0].Message, Is.EqualTo(GetUserConfig(component).GetText("E5231")));
                Assert.That(GetMember<List<string>>(component, "ldapGroups"), Is.Empty);
            });
        }

        [Test]
        public async Task SearchInLdap_MiddlewareThrows_ShowsFetchUsersAndResetsState()
        {
            PathHandler handler = new() { UsersStatus = HttpStatusCode.OK, UsersBody = kUsersBody };
            SearchUser component = CreateComponent(handler, out List<UiMessage> uiMessages, userMode: true, groupMode: false);
            SetMember(component, "searchPattern", "abc");
            GetMember<MiddlewareClient>(component, "middlewareClient").Dispose();

            await InvokeTask(component, "SearchInLdap");

            Assert.Multiple(() =>
            {
                Assert.That(uiMessages, Has.Count.EqualTo(1));
                Assert.That(uiMessages[0].Title, Is.EqualTo(GetUserConfig(component).GetText("fetch_users")));
                Assert.That(uiMessages[0].IsError, Is.True);
                Assert.That(GetMember<bool>(component, "SearchInProgress"), Is.False);
                Assert.That(GetMember<bool>(component, "SearchInLdapMode"), Is.False);
                Assert.That(GetMember<string>(component, "searchPattern"), Is.EqualTo(""));
            });
        }

        [Test]
        public async Task SearchInLdap_AllSearchesFail_ClosesSelection()
        {
            PathHandler handler = new() { UsersStatus = HttpStatusCode.InternalServerError, GroupsStatus = HttpStatusCode.BadGateway };
            SearchUser component = CreateComponent(handler, out List<UiMessage> uiMessages, userMode: true, groupMode: true);
            SetMember(component, "searchPattern", "abc");

            await InvokeTask(component, "SearchInLdap");

            Assert.Multiple(() =>
            {
                Assert.That(uiMessages, Has.Count.EqualTo(2));
                Assert.That(GetMember<bool>(component, "SearchInLdapMode"), Is.False);
                Assert.That(GetMember<bool>(component, "SearchInProgress"), Is.False);
            });
        }

        [Test]
        public async Task SearchInLdap_OneSearchSucceeds_KeepsSelectionOpen()
        {
            PathHandler handler = new() { UsersStatus = HttpStatusCode.InternalServerError, GroupsStatus = HttpStatusCode.OK, GroupsBody = kGroupsBody };
            SearchUser component = CreateComponent(handler, out List<UiMessage> uiMessages, userMode: true, groupMode: true);
            SetMember(component, "searchPattern", "abc");

            await InvokeTask(component, "SearchInLdap");

            Assert.Multiple(() =>
            {
                Assert.That(uiMessages, Has.Count.EqualTo(1));
                Assert.That(GetMember<bool>(component, "SearchInLdapMode"), Is.True);
                Assert.That(GetMember<List<string>>(component, "ldapGroups"), Has.Count.EqualTo(2));
            });
        }

        private IRenderedComponent<SearchUser> RenderPopup(BunitContext context, Action<ComponentParameterCollectionBuilder<SearchUser>> configure)
        {
            Action<Exception?, string, string, bool> displayMessage = (exception, title, message, error) => messages.Add((exception, title, message, error));
            Task<AuthenticationState> authState = context.Services.GetRequiredService<AuthenticationStateProvider>().GetAuthenticationStateAsync();
            return context.Render<SearchUser>(parameters =>
            {
                parameters
                    .AddCascadingValue(displayMessage)
                    .AddCascadingValue(authState)
                    .Add(p => p.Display, true)
                    .Add(p => p.DisplayChanged, (bool display) => displayChanges.Add(display));
                configure(parameters);
            });
        }

        private static RoutedMiddlewareHandler CreateHandler()
        {
            return new RoutedMiddlewareHandler().Respond(HttpMethod.Get, "Group", HttpStatusCode.OK, kInternalGroupsJson);
        }

        private static BunitContext CreateContext(string role, ApiConnection apiConn, RoutedMiddlewareHandler handler, out SimulatedUserConfig userConfig)
        {
            BunitContext context = new();
            userConfig = new SimulatedUserConfig { ModIconify = false };
            userConfig.User.Roles = [role];
            TestMiddlewareClient middlewareClient = new();
            middlewareClient.UseHandler(handler);
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddLocalization();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new MonitoringTestAuthStateProvider(role));
            context.Services.AddSingleton(apiConn);
            context.Services.AddSingleton<UserConfig>(userConfig);
            context.Services.AddSingleton<MiddlewareClient>(middlewareClient);
            context.Services.AddScoped<DomEventService>();
            return context;
        }

        private static IElement FindButton(IRenderedComponent<SearchUser> popup, string text)
        {
            return FindButtons(popup, text).Single();
        }

        private static List<IElement> FindButtons(IRenderedComponent<SearchUser> popup, string text)
        {
            return [.. popup.FindAll("button").Where(button => button.TextContent.Trim() == text)];
        }

        /// <summary>
        /// API connection answering the LDAP and user lists and the tenant lookup and creation.
        /// </summary>
        private sealed class SearchUserApiConn : SimulatedApiConnection
        {
            public List<UiLdapConnection> Ldaps { get; init; } =
            [
                new() { Id = 2, Name = "First LDAP", PatternLength = 2, TenantLevel = 1, UserSearchPath = "ou=people,dc=example,dc=com" },
                new() { Id = 4, Name = "Second LDAP", PatternLength = 2 }
            ];
            public List<UiUser> Users { get; init; } =
            [
                new() { DbId = 0, Dn = "uid=unsaved,ou=people,dc=example,dc=com" },
                new() { DbId = 3, Dn = "uid=carl,ou=people,dc=example,dc=com", Name = "carl" }
            ];
            public bool ThrowOnLdaps { get; init; }
            public bool ThrowOnTenantQuery { get; init; }
            public bool KnownTenant { get; init; }
            public int TenantQueries { get; private set; }
            public List<string> AddedTenantNames { get; } = [];

            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                if (query == AuthQueries.getLdapConnectionsWithoutSecrets)
                {
                    if (ThrowOnLdaps)
                    {
                        throw new InvalidOperationException("ldap query failed");
                    }
                    return Task.FromResult((QueryResponseType)(object)Ldaps.ToList());
                }
                if (query == AuthQueries.getUsers)
                {
                    return Task.FromResult((QueryResponseType)(object)Users.ToList());
                }
                if (query == AuthQueries.getTenantId)
                {
                    TenantQueries++;
                    if (ThrowOnTenantQuery)
                    {
                        throw new InvalidOperationException("tenant query failed");
                    }
                    Tenant[] tenants = KnownTenant ? [new Tenant { Id = 7, Name = "tenant1" }] : [];
                    return Task.FromResult((QueryResponseType)(object)tenants);
                }
                if (query == AuthQueries.addTenant)
                {
                    AddedTenantNames.Add((string)variables!.GetType().GetProperty("name")!.GetValue(variables)!);
                    return Task.FromResult((QueryResponseType)(object)new ReturnIdWrapper());
                }
                throw new NotImplementedException($"Unhandled query {query}");
            }
        }

        private static SearchUser CreateComponent(PathHandler handler, out List<UiMessage> uiMessages, bool userMode, bool groupMode)
        {
            List<UiMessage> collected = [];
            uiMessages = collected;
            TestMiddlewareClient middlewareClient = new("https://middleware.example/");
            middlewareClient.UseHandler(handler);
            SimulatedUserConfig userConfig = new();
            userConfig.User.Roles = [Roles.Admin];

            SearchUser component = new();
            SetMember(component, "middlewareClient", middlewareClient);
            SetMember(component, "userConfig", userConfig);
            SetMember(component, "DisplayMessageInUi", (Action<Exception?, string, string, bool>)((exception, title, message, isError) =>
            {
                collected.Add(new UiMessage(exception, title, message, isError));
            }));
            SetMember(component, "UserSearchMode", userMode);
            SetMember(component, "GroupSearchMode", groupMode);
            SetMember(component, "selectedLdap", new UiLdapConnection { Id = 5, PatternLength = 3 });
            return component;
        }

        private static SimulatedUserConfig GetUserConfig(SearchUser component) => GetMember<SimulatedUserConfig>(component, "userConfig");

        private static void SetMember<T>(object instance, string memberName, T value)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            Type type = instance.GetType();
            PropertyInfo? property = type.GetProperty(memberName, flags);
            if (property != null)
            {
                property.SetValue(instance, value);
                return;
            }
            FieldInfo field = type.GetField(memberName, flags) ?? throw new MissingMemberException(type.FullName, memberName);
            field.SetValue(instance, value);
        }

        private static T GetMember<T>(object instance, string memberName)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            Type type = instance.GetType();
            PropertyInfo? property = type.GetProperty(memberName, flags);
            if (property != null)
            {
                return (T)property.GetValue(instance)!;
            }
            FieldInfo field = type.GetField(memberName, flags) ?? throw new MissingMemberException(type.FullName, memberName);
            return (T)field.GetValue(instance)!;
        }

        private static async Task InvokeTask(object instance, string methodName)
        {
            MethodInfo method = instance.GetType().GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingMethodException(instance.GetType().FullName, methodName);
            await (Task)method.Invoke(instance, null)!;
        }

        private sealed record UiMessage(Exception? Exception, string Title, string Message, bool IsError);

        private sealed class PathHandler : HttpMessageHandler
        {
            public HttpStatusCode UsersStatus { get; set; } = HttpStatusCode.OK;
            public string UsersBody { get; set; } = "[]";
            public HttpStatusCode GroupsStatus { get; set; } = HttpStatusCode.OK;
            public string GroupsBody { get; set; } = "[]";
            public List<string> Requests { get; } = [];

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                string path = request.RequestUri?.AbsolutePath ?? "";
                Requests.Add(path);
                if (path.EndsWith("User/Get", StringComparison.OrdinalIgnoreCase))
                {
                    return Task.FromResult(Json(UsersStatus, UsersBody));
                }
                if (path.EndsWith("Group/Get", StringComparison.OrdinalIgnoreCase))
                {
                    return Task.FromResult(Json(GroupsStatus, GroupsBody));
                }
                throw new InvalidOperationException($"Unexpected middleware call: {request.Method} {path}");
            }

            private static HttpResponseMessage Json(HttpStatusCode status, string body)
            {
                HttpContent content = new StringContent(body, Encoding.UTF8);
                content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
                return new HttpResponseMessage(status) { Content = content };
            }
        }
    }
}
