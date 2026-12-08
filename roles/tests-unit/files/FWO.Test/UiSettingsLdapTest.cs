using AngleSharp.Dom;
using Bunit;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Middleware;
using FWO.Middleware.Client;
using FWO.Test.Mocks;
using FWO.Ui.Pages.Settings;
using FWO.Ui.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using RestSharp;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Linq;
using System.Reflection;
using System.Threading;

namespace FWO.Test
{
    [TestFixture]
    [NonParallelizable] // TestMainKeyScope sets the process global main key path
    internal class UiSettingsLdapTest
    {
        private const string kElevenServers = "s1, s2, s3, s4, s5, s6, s7, s8, s9, s10, s11";
        // saving encrypts the passwords, which needs a main key; the installed one is absent on a build host
        private const string kMainKey = "0123456789ABCDEF0123456789ABCDEF";
        private const string kLdapsJson = """
            [
                {
                    "Id": 1, "Name": "Internal", "Addresses": ["ldap.fworch.internal"], "Port": 636, "Type": 1, "SearchUser": "cn=svc,dc=fworch,dc=internal",
                    "SearchpathForUsers": "ou=users,dc=fworch,dc=internal", "SearchpathForRoles": "ou=roles,dc=fworch,dc=internal",
                    "SearchpathForGroups": "ou=groups,dc=fworch,dc=internal", "WriteUser": "cn=writer,dc=fworch,dc=internal", "TenantId": 21, "Active": true
                },
                {
                    "Id": 2, "Name": "Corp", "Addresses": ["ldap.example.com"], "Port": 389, "Type": 0, "SearchUser": "cn=svc,dc=example,dc=com",
                    "SearchpathForUsers": "ou=users,dc=example,dc=com", "GlobalTenantName": "Global Corp", "Active": false
                },
                {
                    "Id": 3, "Name": "", "Addresses": ["ldap3.example.org"], "Port": 636, "Type": 0, "SearchUser": "",
                    "SearchpathForUsers": "ou=users,dc=example,dc=org", "TenantId": 99, "Active": true
                }
            ]
            """;

        private readonly List<(Exception? Exception, string Title, string Message, bool IsError)> pageMessages = [];

        [SetUp]
        public void SetUp()
        {
            pageMessages.Clear();
        }

        [Test]
        public async Task Page_ListsTheConnectionsWithTheirProperties()
        {
            await using BunitContext context = CreatePageContext(Roles.Admin, CreatePageHandler(), out SimulatedUserConfig userConfig);

            IRenderedComponent<SettingsLdap> page = RenderLdapPage(context);

            Assert.Multiple(() =>
            {
                Assert.That(page.FindAll("tbody tr"), Has.Count.EqualTo(3));
                Assert.That(FindLdapRow(page, "Internal").TextContent, Does.Contain("Tenant 21"));
                Assert.That(FindLdapRow(page, "Internal").TextContent, Does.Contain(Enum.GetName(typeof(LdapType), 1)!));
                Assert.That(FindLdapRow(page, "Corp").TextContent, Does.Contain("Global Corp"));
                Assert.That(FindLdapRow(page, "Corp").TextContent, Does.Contain("ldap.example.com"));
                Assert.That(pageMessages, Is.Empty);
            });
        }

        [Test]
        public async Task Page_EditAsksForConfirmationAndShowsTheStoredValues()
        {
            await using BunitContext context = CreatePageContext(Roles.Admin, CreatePageHandler(), out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsLdap> page = RenderLdapPage(context);

            // the warning can be dismissed without editing
            await ClickLdapRowButton(page, "Internal", userConfig.GetText("edit"));
            Assert.That(page.Markup, Does.Contain(userConfig.GetText("edit_ldap_message")));
            await page.InvokeAsync(() => page.Find(".popup-close").Click());
            Assert.That(page.Markup, Does.Not.Contain(userConfig.GetText("edit_ldap_message")));

            await ClickLdapRowButton(page, "Internal", userConfig.GetText("edit"));
            await page.InvokeAsync(() => FindPageButtons(page, userConfig.GetText("ok")).Single().Click());

            int dropdownCount = page.FindAll("input[id^='dropdown-input-']").Count;
            for (int index = 0; index < dropdownCount; index++)
            {
                int current = index;
                await page.InvokeAsync(() => page.FindAll("input[id^='dropdown-input-']")[current].Focus());
            }
            Assert.Multiple(() =>
            {
                Assert.That(FindFormInput(page, userConfig.GetText("name") + "*:").GetAttribute("value"), Is.EqualTo("Internal"));
                Assert.That(FindFormInput(page, userConfig.GetText("search_user_pwd") + "*:").GetAttribute("placeholder"), Is.EqualTo(userConfig.GetText("pwd_unchanged")));
                Assert.That(page.Find(".modal-body").TextContent, Does.Contain("Tenant 21"));
            });

            await page.InvokeAsync(() => page.Find(".popup-close").Click());
            Assert.That(page.FindAll(".modal-body form"), Is.Empty);
        }

        [Test]
        public async Task Page_AddSavesTheNewConnectionWithEncryptedPasswords()
        {
            using IDisposable mainKey = LdapTestSupport.UseTestMainKey();
            RoutedMiddlewareHandler handler = CreatePageHandler().Respond(HttpMethod.Post, "AuthenticationServer", HttpStatusCode.OK, "11");
            await using BunitContext context = CreatePageContext(Roles.Admin, handler, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsLdap> page = RenderLdapPage(context);

            await page.InvokeAsync(() => FindPageButtons(page, userConfig.GetText("add_new_ldap")).Single().Click());
            Assert.That(FindFormInput(page, userConfig.GetText("search_user_pwd") + "*:").GetAttribute("placeholder"), Is.Empty);
            await FillNewConnection(page, userConfig, "  New LDAP ", "ou=users,dc=newcorp,dc=com");
            await page.InvokeAsync(() => FindFormInput(page, userConfig.GetText("write_user_pwd") + ":").Change("write-secret"));
            await page.InvokeAsync(() => FindPageButtons(page, userConfig.GetText("save")).Single().Click());

            string addBody = handler.Requests.Single(request => request.Method == HttpMethod.Post && request.Path == "AuthenticationServer").Body;
            Assert.Multiple(() =>
            {
                Assert.That(page.FindAll("tbody tr"), Has.Count.EqualTo(4));
                Assert.That(page.FindAll(".modal-body form"), Is.Empty);
                Assert.That(addBody, Does.Contain("New LDAP"));
                Assert.That(addBody, Does.Not.Contain("search-secret"));
                Assert.That(addBody, Does.Not.Contain("write-secret"));
                // the name was trimmed while saving
                Assert.That(pageMessages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool IsError)>(
                    message => message.Message == userConfig.GetText("U0001")));
            });
        }

        [Test]
        public async Task Page_AddFailuresAreReported()
        {
            using IDisposable mainKey = LdapTestSupport.UseTestMainKey();
            RoutedMiddlewareHandler handler = CreatePageHandler().Respond(HttpMethod.Post, "AuthenticationServer", HttpStatusCode.InternalServerError, "0");
            await using BunitContext context = CreatePageContext(Roles.Admin, handler, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsLdap> page = RenderLdapPage(context);
            await page.InvokeAsync(() => FindPageButtons(page, userConfig.GetText("add_new_ldap")).Single().Click());
            await FillNewConnection(page, userConfig, "New LDAP", "ou=users,dc=newcorp,dc=com");

            await page.InvokeAsync(() => FindPageButtons(page, userConfig.GetText("save")).Single().Click());
            Assert.That(pageMessages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool IsError)>(
                message => message.Message == userConfig.GetText("E5201") && message.IsError));

            // without a middleware client the save fails unexpectedly
            SetMember<MiddlewareClient?>(page.Instance, "middlewareClient", null);
            await page.InvokeAsync(() => FindPageButtons(page, userConfig.GetText("save")).Single().Click());
            Assert.That(pageMessages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool IsError)>(
                message => message.Exception != null && message.Title == userConfig.GetText("save_ldap_conn") && message.IsError));
        }

        [Test]
        public async Task Page_AddRejectsANamespaceClaimedByOtherConnections()
        {
            await using BunitContext context = CreatePageContext(Roles.Admin, CreatePageHandler(), out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsLdap> page = RenderLdapPage(context);
            await page.InvokeAsync(() => FindPageButtons(page, userConfig.GetText("add_new_ldap")).Single().Click());
            await FillNewConnection(page, userConfig, "New LDAP", "ou=users,dc=example,dc=org");
            await page.InvokeAsync(() => FindFormInput(page, userConfig.GetText("group_search_path") + ":").Change("ou=groups,dc=fworch,dc=internal"));

            await page.InvokeAsync(() => FindPageButtons(page, userConfig.GetText("save")).Single().Click());

            Assert.That(pageMessages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool IsError)>(
                message => message.Message.StartsWith(userConfig.GetText("E5273"), StringComparison.Ordinal)
                    && message.Message.Contains("Internal") && message.Message.Contains("ldap3.example.org")));
        }

        [Test]
        public async Task Page_CloneOpensAnAddFormAndCancelClosesIt()
        {
            await using BunitContext context = CreatePageContext(Roles.Admin, CreatePageHandler(), out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsLdap> page = RenderLdapPage(context);

            await ClickLdapRowButton(page, "Corp", userConfig.GetText("clone"));
            Assert.Multiple(() =>
            {
                Assert.That(FindFormInput(page, userConfig.GetText("name") + "*:").GetAttribute("value"), Is.EqualTo("Corp"));
                Assert.That(FindFormInput(page, userConfig.GetText("search_user_pwd") + "*:").GetAttribute("placeholder"), Is.Empty);
            });

            await page.InvokeAsync(() => FindPageButtons(page, userConfig.GetText("cancel")).Single().Click());
            Assert.That(page.FindAll(".modal-body form"), Is.Empty);
        }

        [TestCase("2", false)]
        [TestCase("5", true)]
        public async Task Page_EditSavesTheChangedConnection(string returnedId, bool stillEditing)
        {
            RoutedMiddlewareHandler handler = CreatePageHandler().Respond(HttpMethod.Put, "AuthenticationServer", HttpStatusCode.OK, returnedId);
            await using BunitContext context = CreatePageContext(Roles.Admin, handler, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsLdap> page = RenderLdapPage(context);
            await OpenEditForm(page, userConfig, "Corp");

            await page.InvokeAsync(() => FindFormInput(page, userConfig.GetText("name") + "*:").Change("Corporate"));
            await page.InvokeAsync(() => FindPageButtons(page, userConfig.GetText("save")).Single().Click());

            Assert.Multiple(() =>
            {
                Assert.That(page.FindAll(".modal-body form").Count > 0, Is.EqualTo(stillEditing));
                Assert.That(page.FindAll("tbody tr td").Any(cell => cell.TextContent.Trim() == "Corporate"), Is.True);
                Assert.That(handler.CountRequests(HttpMethod.Put, "AuthenticationServer"), Is.EqualTo(1));
            });
        }

        [Test]
        public async Task Page_EditSaveFailureIsReported()
        {
            RoutedMiddlewareHandler handler = CreatePageHandler().Respond(HttpMethod.Put, "AuthenticationServer", HttpStatusCode.InternalServerError, "0");
            await using BunitContext context = CreatePageContext(Roles.Admin, handler, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsLdap> page = RenderLdapPage(context);
            await OpenEditForm(page, userConfig, "Corp");

            await page.InvokeAsync(() => FindPageButtons(page, userConfig.GetText("save")).Single().Click());

            Assert.That(pageMessages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool IsError)>(
                message => message.Message == userConfig.GetText("E5202") && message.IsError));
        }

        [Test]
        public async Task Page_TestConnectionButtonReportsTheResult()
        {
            RoutedMiddlewareHandler handler = CreatePageHandler().Respond(HttpMethod.Post, "AuthenticationServer/TestConnection", HttpStatusCode.OK, "0");
            await using BunitContext context = CreatePageContext(Roles.Admin, handler, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsLdap> page = RenderLdapPage(context);
            await OpenEditForm(page, userConfig, "Corp");

            await page.InvokeAsync(() => FindPageButtons(page, userConfig.GetText("test_connection")).Single().Click());

            Assert.That(pageMessages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool IsError)>(
                message => message.Message == userConfig.GetText("E5266") && !message.IsError));
        }

        [Test]
        public async Task Page_AuditorSeesDisabledTestAndSaveButtons()
        {
            await using BunitContext context = CreatePageContext(Roles.Auditor, CreatePageHandler(), out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsLdap> page = RenderLdapPage(context);
            await OpenEditForm(page, userConfig, "Corp");

            Assert.Multiple(() =>
            {
                Assert.That(FindPageButtons(page, userConfig.GetText("test_connection")).Single().HasAttribute("disabled"), Is.True);
                Assert.That(FindPageButtons(page, userConfig.GetText("save")).Single().HasAttribute("disabled"), Is.True);
            });
        }

        [TestCase("2", 2)]
        [TestCase("7", 3)]
        public async Task Page_DeleteRemovesTheConfirmedConnection(string returnedId, int expectedRows)
        {
            RoutedMiddlewareHandler handler = CreatePageHandler().Respond(HttpMethod.Delete, "AuthenticationServer", HttpStatusCode.OK, returnedId);
            await using BunitContext context = CreatePageContext(Roles.Admin, handler, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsLdap> page = RenderLdapPage(context);

            await ClickLdapRowButton(page, "Corp", userConfig.GetText("delete"));
            Assert.That(page.Find(".modal-body").TextContent, Does.Contain(userConfig.GetText("U5220") + "Corp?"));
            await page.InvokeAsync(() => page.Find(".custom-modal-footer .btn-danger").Click());

            Assert.Multiple(() =>
            {
                Assert.That(page.FindAll("tbody tr"), Has.Count.EqualTo(expectedRows));
                Assert.That(handler.CountRequests(HttpMethod.Delete, "AuthenticationServer"), Is.EqualTo(1));
            });
        }

        [Test]
        public async Task Page_DeleteFailuresAreReported()
        {
            RoutedMiddlewareHandler handler = CreatePageHandler().Respond(HttpMethod.Delete, "AuthenticationServer", HttpStatusCode.InternalServerError, "0");
            await using BunitContext context = CreatePageContext(Roles.Admin, handler, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsLdap> page = RenderLdapPage(context);

            await ClickLdapRowButton(page, "Corp", userConfig.GetText("delete"));
            await page.InvokeAsync(() => page.Find(".custom-modal-footer .btn-danger").Click());
            Assert.That(pageMessages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool IsError)>(
                message => message.Message == userConfig.GetText("E5203") && message.IsError));

            SetMember<MiddlewareClient?>(page.Instance, "middlewareClient", null);
            await page.InvokeAsync(() => InvokePrivateTask(page.Instance, "Delete"));
            Assert.That(pageMessages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool IsError)>(
                message => message.Exception != null && message.Title == userConfig.GetText("delete_ldap_conn") && message.IsError));
        }

        private IRenderedComponent<SettingsLdap> RenderLdapPage(BunitContext context)
        {
            Action<Exception?, string, string, bool> displayMessage = (exception, title, message, error) => pageMessages.Add((exception, title, message, error));
            Task<AuthenticationState> authState = context.Services.GetRequiredService<AuthenticationStateProvider>().GetAuthenticationStateAsync();
            return context.Render<SettingsLdap>(parameters => parameters
                .AddCascadingValue(displayMessage)
                .AddCascadingValue(authState));
        }

        private static RoutedMiddlewareHandler CreatePageHandler()
        {
            return new RoutedMiddlewareHandler().Respond(HttpMethod.Get, "AuthenticationServer", HttpStatusCode.OK, kLdapsJson);
        }

        private static BunitContext CreatePageContext(string role, RoutedMiddlewareHandler handler, out SimulatedUserConfig userConfig)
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
            context.Services.AddSingleton<ApiConnection>(new RecordingLdapApiConnection { Tenants = [new Tenant { Id = 21, Name = "Tenant 21" }] });
            context.Services.AddSingleton<MiddlewareClient>(middlewareClient);
            context.Services.AddSingleton<UserConfig>(userConfig);
            context.Services.AddScoped<DomEventService>();
            return context;
        }

        private static List<IElement> FindPageButtons(IRenderedComponent<SettingsLdap> page, string text)
        {
            return [.. page.FindAll("button").Where(button => button.TextContent.Trim() == text)];
        }

        private static IElement FindLdapRow(IRenderedComponent<SettingsLdap> page, string ldapName)
        {
            return page.FindAll("tbody tr").Single(row => row.QuerySelectorAll("td").Any(cell => cell.TextContent.Trim() == ldapName));
        }

        private static async Task ClickLdapRowButton(IRenderedComponent<SettingsLdap> page, string ldapName, string buttonText)
        {
            await page.InvokeAsync(() => FindLdapRow(page, ldapName).QuerySelectorAll("button").Single(button => button.TextContent.Trim() == buttonText).Click());
        }

        private static async Task OpenEditForm(IRenderedComponent<SettingsLdap> page, SimulatedUserConfig userConfig, string ldapName)
        {
            await ClickLdapRowButton(page, ldapName, userConfig.GetText("edit"));
            await page.InvokeAsync(() => FindPageButtons(page, userConfig.GetText("ok")).Single().Click());
        }

        private static IElement FindFormInput(IRenderedComponent<SettingsLdap> page, string labelText)
        {
            IElement row = page.FindAll(".modal-body .form-group.row")
                .Single(formRow => formRow.QuerySelectorAll("label").Any(label => label.TextContent.Trim() == labelText));
            return row.QuerySelectorAll("input").First(input => !(input.Id ?? "").StartsWith("dropdown-input-", StringComparison.Ordinal));
        }

        private static async Task FillNewConnection(IRenderedComponent<SettingsLdap> page, SimulatedUserConfig userConfig, string name, string userSearchPath)
        {
            await page.InvokeAsync(() => FindFormInput(page, userConfig.GetText("name") + "*:").Change(name));
            await page.InvokeAsync(() => FindFormInput(page, userConfig.GetText("address") + "*:").Change("new.example.net"));
            await page.InvokeAsync(() => FindFormInput(page, userConfig.GetText("port") + "*:").Change("636"));
            await page.InvokeAsync(() => FindFormInput(page, userConfig.GetText("user_search_path") + "*:").Change(userSearchPath));
            await page.InvokeAsync(() => FindFormInput(page, userConfig.GetText("search_user") + "*:").Change("cn=svc,dc=newcorp,dc=com"));
            await page.InvokeAsync(() => FindFormInput(page, userConfig.GetText("search_user_pwd") + "*:").Change("search-secret"));
        }

        [Test]
        public async Task OnInitializedAsync_LoadsLdapsAndTenants()
        {
            RecordingLdapApiConnection apiConnection = new();
            apiConnection.Tenants = [new Tenant { Id = 21, Name = "Tenant 21" }];

            TestMiddlewareClient middlewareClient = new("https://middleware.example/");
            middlewareClient.UseHandler(new SingleResponseHandler(HttpStatusCode.OK, """
                [
                  {
                    "Id": 7,
                    "Name": "Primary LDAP",
                    "Addresses": ["ldap.example.org"],
                    "Port": 636,
                    "Type": 1,
                    "PatternLength": 3,
                    "SearchUser": "cn=svc,ou=users,dc=fworch,dc=internal",
                    "Tls": true,
                    "TenantLevel": 1,
                    "SearchUserPwd": "ldap-secret",
                    "UserSearchPath": "ou=users,dc=fworch,dc=internal",
                    "RoleSearchPath": "",
                    "GroupSearchPath": "",
                    "GroupWritePath": "",
                    "WriteUser": "",
                    "WriteUserPwd": "",
                    "TenantId": 21,
                    "GlobalTenantName": "Global",
                    "Active": true
                  }
                ]
                """));

            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            SettingsLdap component = CreateBareComponent(apiConnection, middlewareClient, messages);

            await InvokePrivateTask(component, "OnInitializedAsync");

            Assert.Multiple(() =>
            {
                Assert.That(GetMember<List<UiLdapConnection>>(component, "connectedLdaps"), Has.Count.EqualTo(1));
                Assert.That(GetMember<List<Tenant>>(component, "tenants"), Has.Count.EqualTo(1));
                Assert.That(messages, Is.Empty);
            });
        }

        [Test]
        public async Task OnInitializedAsync_ShowsErrorWhenMiddlewareFails()
        {
            RecordingLdapApiConnection apiConnection = new();
            apiConnection.Tenants = [new Tenant { Id = 21, Name = "Tenant 21" }];

            TestMiddlewareClient middlewareClient = new("https://middleware.example/");
            middlewareClient.UseHandler(new SingleResponseHandler(HttpStatusCode.InternalServerError, "{}"));

            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            SettingsLdap component = CreateBareComponent(apiConnection, middlewareClient, messages);

            await InvokePrivateTask(component, "OnInitializedAsync");

            Assert.That(messages, Has.Count.EqualTo(1));
            Assert.That(messages[0].Title, Is.EqualTo("Fetch LDAP connections"));
            Assert.That(messages[0].Message, Is.EqualTo("LDAP load failed"));
            Assert.That(messages[0].IsError, Is.True);
        }

        [Test]
        public async Task OnInitializedAsync_ShowsErrorWhenTenantQueryFails()
        {
            RecordingLdapApiConnection apiConnection = new()
            {
                ThrowOnGetTenants = true
            };

            TestMiddlewareClient middlewareClient = new("https://middleware.example/");
            middlewareClient.UseHandler(new SingleResponseHandler(HttpStatusCode.OK, "[]"));

            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            SettingsLdap component = CreateBareComponent(apiConnection, middlewareClient, messages);

            await InvokePrivateTask(component, "OnInitializedAsync");

            Assert.That(messages, Has.Count.EqualTo(1));
            Assert.That(messages[0].Title, Is.EqualTo("Fetch data"));
            Assert.That(messages[0].Message, Is.Empty);
            Assert.That(messages[0].Exception, Is.TypeOf<InvalidOperationException>());
            Assert.That(messages[0].IsError, Is.True);
        }

        [Test]
        public void RequestDelete_ShowsErrorWhenOnlyOneLdapExists()
        {
            SettingsLdap component = CreateBareComponent(out List<(Exception? Exception, string Title, string Message, bool IsError)> messages);
            SetMember(component, "connectedLdaps", new List<UiLdapConnection>
            {
                BuildLdap(1, "ldap-one", "ldap.example.org", roleHandling: false, internalLdap: true)
            });

            InvokePrivateVoid(component, "RequestDelete", BuildLdap(1, "ldap-one", "ldap.example.org", roleHandling: false, internalLdap: true));

            Assert.That(messages, Has.Count.EqualTo(1));
            Assert.That(messages[0].Title, Is.EqualTo("Delete LDAP connection"));
            Assert.That(messages[0].Message, Is.EqualTo("Only one LDAP exists"));
            Assert.That(messages[0].IsError, Is.True);
        }

        [Test]
        public void RequestDelete_ShowsErrorWhenRoleHandlingBlocksDelete()
        {
            SettingsLdap component = CreateBareComponent(out List<(Exception? Exception, string Title, string Message, bool IsError)> messages);
            SetMember(component, "connectedLdaps", new List<UiLdapConnection>
            {
                BuildLdap(1, "ldap-one", "ldap.example.org", roleHandling: false, internalLdap: true),
                BuildLdap(2, "ldap-role", "ldap-role.example.org", roleHandling: true, internalLdap: true)
            });

            InvokePrivateVoid(component, "RequestDelete", BuildLdap(2, "ldap-role", "ldap-role.example.org", roleHandling: true, internalLdap: true));

            Assert.That(messages, Has.Count.EqualTo(1));
            Assert.That(messages[0].Title, Is.EqualTo("Delete LDAP connection"));
            Assert.That(messages[0].Message, Is.EqualTo("Role handling prevents delete"));
            Assert.That(messages[0].IsError, Is.True);
        }

        [Test]
        public void RequestDelete_AllowsDeleteWhenRoleRulesDoNotBlock()
        {
            SettingsLdap component = CreateBareComponent(out List<(Exception? Exception, string Title, string Message, bool IsError)> messages);
            UiLdapConnection removableLdap = BuildLdap(2, "ldap-remove", "ldap-remove.example.org", roleHandling: false, internalLdap: true);
            SetMember(component, "connectedLdaps", new List<UiLdapConnection>
            {
                BuildLdap(1, "ldap-one", "ldap.example.org", roleHandling: false, internalLdap: true),
                removableLdap
            });

            InvokePrivateVoid(component, "RequestDelete", removableLdap);

            Assert.Multiple(() =>
            {
                Assert.That(messages, Is.Empty);
                Assert.That(GetMember<bool>(component, "DeleteMode"), Is.True);
                Assert.That(GetMember<string>(component, "deleteMessage"), Does.StartWith("U5220").And.Contain("ldap-remove"));
            });
        }

        [Test]
        public void CheckValues_ReportsValidationErrors()
        {
            AssertValidationFailure(
                expectedMessageKey: "E5102",
                configure: component =>
                {
                    SetMember(component, "actLdapConnection", BuildLdap(0, "ldap-missing-fields", "", roleHandling: false, internalLdap: true));
                });

            AssertValidationFailure(
                expectedMessageKey: "E5103",
                configure: component =>
                {
                    SetMember(component, "actLdapConnection", BuildLdap(0, "ldap-invalid-port", "ldap.example.org", roleHandling: false, internalLdap: true, port: 0));
                });

            AssertValidationFailure(
                expectedMessageKey: "E5263",
                configure: component =>
                {
                    UiLdapConnection ldap = BuildLdap(0, "ldap-negative-pattern", "ldap.example.org", roleHandling: false, internalLdap: true);
                    ldap.PatternLength = -1;
                    SetMember(component, "actLdapConnection", ldap);
                });

            AssertValidationFailure(
                expectedMessageKey: "E5264",
                configure: component =>
                {
                    SetMember(component, "connectedLdaps", new List<UiLdapConnection>
                    {
                        BuildLdap(1, "ldap-existing", "ldap.example.org", roleHandling: false, internalLdap: true)
                    });
                    SetMember(component, "actLdapConnection", BuildLdap(2, "ldap-duplicate", "ldap.example.org", roleHandling: false, internalLdap: true));
                });

            AssertValidationFailure(
                expectedMessageKey: "E5264",
                configure: component =>
                {
                    SetMember(component, "connectedLdaps", new List<UiLdapConnection>
                    {
                        BuildLdap(1, "ldap-existing", "ldap1.example.org, ldap2.example.org", roleHandling: false, internalLdap: true)
                    });
                    SetMember(component, "actLdapConnection", BuildLdap(2, "ldap-sharing-a-server", "ldap3.example.org, LDAP2.example.org", roleHandling: false, internalLdap: true));
                });

            AssertValidationFailure(
                expectedMessageKey: "E5274",
                configure: component =>
                {
                    SetMember(component, "actLdapConnection", BuildLdap(0, "ldap-too-many-servers", kElevenServers, roleHandling: false, internalLdap: true));
                });

            AssertValidationFailure(
                expectedMessageKey: "E5265",
                configure: component =>
                {
                    SetMember(component, "actLdapConnection", BuildLdap(0, "ldap-external", "ldap.example.org", roleHandling: true, internalLdap: false));
                });

            AssertValidationFailure(
                expectedMessageKey: "E5260",
                configure: component =>
                {
                    SetMember(component, "connectedLdaps", new List<UiLdapConnection>
                    {
                        BuildLdap(1, "ldap-active", "ldap.example.org", roleHandling: false, internalLdap: true)
                    });
                    UiLdapConnection deactivated = BuildLdap(1, "ldap-active", "ldap.example.org", roleHandling: false, internalLdap: true);
                    deactivated.Active = false;
                    SetMember(component, "actLdapConnection", deactivated);
                    SetMember(component, "AddMode", false);
                    SetMember(component, "wasActive", true);
                });
        }

        [Test]
        public void CheckValues_AcceptsAnEmptyPasswordWhenEditingAnExistingConnection()
        {
            SettingsLdap component = CreateBareComponent(out List<(Exception? Exception, string Title, string Message, bool IsError)> messages);
            SetMember(component, "AddMode", false);
            SetMember(component, "connectedLdaps", new List<UiLdapConnection>());
            UiLdapConnection ldapConnection = BuildLdap(1, "ldap-edit", "ldap.example.org", roleHandling: false, internalLdap: true);
            ldapConnection.SearchUserPwd = "";
            ldapConnection.WriteUserPwd = "";
            SetMember(component, "actLdapConnection", ldapConnection);

            bool result = InvokePrivate<bool>(component, "CheckValues");

            Assert.That(result, Is.True);
            Assert.That(messages, Is.Empty);
        }

        [Test]
        public void CheckValues_StillDemandsAPasswordForANewConnection()
        {
            AssertValidationFailure(
                expectedMessageKey: "E5102",
                configure: component =>
                {
                    SetMember(component, "AddMode", true);
                    UiLdapConnection ldapConnection = BuildLdap(0, "ldap-new", "ldap.example.org", roleHandling: false, internalLdap: true);
                    ldapConnection.SearchUserPwd = "";
                    SetMember(component, "actLdapConnection", ldapConnection);
                });
        }

        [Test]
        public void EncryptPasswords_LeavesEmptyPasswordsUntouched()
        {
            SettingsLdap component = CreateBareComponent(out _);
            UiLdapConnection ldapConnection = BuildLdap(1, "ldap-edit", "ldap.example.org", roleHandling: false, internalLdap: true);
            ldapConnection.SearchUserPwd = "";
            ldapConnection.WriteUserPwd = "";
            SetMember(component, "actLdapConnection", ldapConnection);

            InvokePrivateVoid(component, "EncryptPasswords");

            Assert.That(GetMember<UiLdapConnection>(component, "actLdapConnection").SearchUserPwd, Is.Empty);
            Assert.That(GetMember<UiLdapConnection>(component, "actLdapConnection").WriteUserPwd, Is.Empty);
        }

        [Test]
        public async Task TestConnection_ShowsExpectedMessagesForResponseCodes()
        {
            foreach ((HttpStatusCode StatusCode, int ResponseCode, string ExpectedMessage) testCase in new (HttpStatusCode StatusCode, int ResponseCode, string ExpectedMessage)[]
            {
                (HttpStatusCode.OK, 0, "LDAP is reachable"),
                (HttpStatusCode.OK, 1, "LDAP auth failed"),
                (HttpStatusCode.OK, 2, "LDAP bind failed"),
                (HttpStatusCode.OK, 3, "LDAP certificate failed"),
                (HttpStatusCode.OK, 9, "LDAP test failed"),
                (HttpStatusCode.BadGateway, 0, "LDAP test failed")
            })
            {
                RecordingLdapApiConnection apiConnection = new();
                TestMiddlewareClient middlewareClient = new("https://middleware.example/");
                middlewareClient.UseHandler(new SingleResponseHandler(testCase.StatusCode, testCase.ResponseCode.ToString()));
                List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
                SettingsLdap component = CreateBareComponent(apiConnection, middlewareClient, messages);
                SetMember(component, "actLdapConnection", BuildLdap(0, "ldap-test", "ldap.example.org", roleHandling: false, internalLdap: true));

                await InvokePrivateTask(component, "TestConnection");

                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(messages[0].Title, Is.EqualTo(GetMember<UserConfig>(component, "userConfig").GetText("test_connection")));
                Assert.That(messages[0].Message, Is.EqualTo(testCase.ExpectedMessage));
                messages.Clear();
            }
        }

        [Test]
        public async Task TestConnection_ShowsExceptionWhenMiddlewareThrows()
        {
            RecordingLdapApiConnection apiConnection = new();
            TestMiddlewareClient middlewareClient = new("https://middleware.example/");
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            SettingsLdap component = CreateBareComponent(apiConnection, middlewareClient, messages);
            SetMember(component, "actLdapConnection", BuildLdap(0, "ldap-test", "ldap.example.org", roleHandling: false, internalLdap: true));
            middlewareClient.Dispose();

            await InvokePrivateTask(component, "TestConnection");

            Assert.That(messages, Has.Count.EqualTo(1));
            Assert.That(messages[0].Title, Is.EqualTo(GetMember<UserConfig>(component, "userConfig").GetText("test_connection")));
            Assert.That(messages[0].Message, Is.Empty);
            Assert.That(messages[0].Exception, Is.Not.Null);
            Assert.That(messages[0].IsError, Is.True);
        }

        [Test]
        public async Task AddLdapConnection_Ok_SetsIdAddsToListAndLeavesModes()
        {
            RoutingMiddlewareHandler handler = new() { AddBody = "11" };
            SettingsLdap component = CreateRoutedComponent(handler, out List<(Exception? Exception, string Title, string Message, bool IsError)> messages);
            UiLdapConnection ldap = BuildLdap(0, "ldap-new", "ldap.example.org", roleHandling: false, internalLdap: true);
            SetMember(component, "actLdapConnection", ldap);
            SetMember(component, "AddMode", true);
            SetMember(component, "EditMode", true);

            await InvokePrivateTask(component, "AddLdapConnection");

            Assert.Multiple(() =>
            {
                Assert.That(ldap.Id, Is.EqualTo(11));
                Assert.That(GetMember<List<UiLdapConnection>>(component, "connectedLdaps"), Is.EqualTo(new[] { ldap }));
                Assert.That(GetMember<bool>(component, "AddMode"), Is.False);
                Assert.That(GetMember<bool>(component, "EditMode"), Is.False);
                Assert.That(messages, Is.Empty);
            });
        }

        [Test]
        public async Task AddLdapConnection_NonOk_ShowsE5201AndKeepsList()
        {
            RoutingMiddlewareHandler handler = new() { AddStatusCode = HttpStatusCode.InternalServerError };
            SettingsLdap component = CreateRoutedComponent(handler, out List<(Exception? Exception, string Title, string Message, bool IsError)> messages);
            SetMember(component, "actLdapConnection", BuildLdap(0, "ldap-new", "ldap.example.org", roleHandling: false, internalLdap: true));
            SetMember(component, "AddMode", true);
            SetMember(component, "EditMode", true);

            await InvokePrivateTask(component, "AddLdapConnection");

            Assert.Multiple(() =>
            {
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(messages[0].Message, Is.EqualTo(GetMember<UserConfig>(component, "userConfig").GetText("E5201")));
                Assert.That(messages[0].IsError, Is.True);
                Assert.That(GetMember<List<UiLdapConnection>>(component, "connectedLdaps"), Is.Empty);
                Assert.That(GetMember<bool>(component, "AddMode"), Is.True);
                Assert.That(GetMember<bool>(component, "EditMode"), Is.True);
            });
        }

        [Test]
        public async Task UpdateLdapConnection_OkWithSameId_LeavesEditModeAndReplacesEntry()
        {
            RoutingMiddlewareHandler handler = new() { UpdateBody = "31" };
            SettingsLdap component = CreateRoutedComponent(handler, out List<(Exception? Exception, string Title, string Message, bool IsError)> messages);
            UiLdapConnection original = BuildLdap(31, "ldap-old", "ldap.example.org", roleHandling: false, internalLdap: true);
            UiLdapConnection edited = BuildLdap(31, "ldap-edited", "ldap.example.org", roleHandling: false, internalLdap: true);
            SetMember(component, "connectedLdaps", new List<UiLdapConnection> { BuildLdap(30, "other", "other.example.org", roleHandling: false, internalLdap: true), original });
            SetMember(component, "actLdapConnection", edited);
            SetMember(component, "EditMode", true);

            await InvokePrivateTask(component, "UpdateLdapConnection");

            List<UiLdapConnection> list = GetMember<List<UiLdapConnection>>(component, "connectedLdaps");
            Assert.Multiple(() =>
            {
                Assert.That(GetMember<bool>(component, "EditMode"), Is.False);
                Assert.That(list, Has.Count.EqualTo(2));
                Assert.That(list[1], Is.SameAs(edited));
                Assert.That(messages, Is.Empty);
            });
        }

        [Test]
        public async Task UpdateLdapConnection_EntryMissingFromList_AddsItInsteadOfThrowing()
        {
            RoutingMiddlewareHandler handler = new() { UpdateBody = "31" };
            SettingsLdap component = CreateRoutedComponent(handler, out List<(Exception? Exception, string Title, string Message, bool IsError)> messages);
            UiLdapConnection edited = BuildLdap(31, "ldap-edited", "ldap.example.org", roleHandling: false, internalLdap: true);
            SetMember(component, "connectedLdaps", new List<UiLdapConnection> { BuildLdap(30, "other", "other.example.org", roleHandling: false, internalLdap: true) });
            SetMember(component, "actLdapConnection", edited);

            await InvokePrivateTask(component, "UpdateLdapConnection");

            List<UiLdapConnection> list = GetMember<List<UiLdapConnection>>(component, "connectedLdaps");
            Assert.Multiple(() =>
            {
                Assert.That(list, Has.Count.EqualTo(2));
                Assert.That(list[1], Is.SameAs(edited));
                Assert.That(messages, Is.Empty);
            });
        }

        [Test]
        public async Task UpdateLdapConnection_OkWithDifferentId_KeepsEditMode()
        {
            RoutingMiddlewareHandler handler = new() { UpdateBody = "99" };
            SettingsLdap component = CreateRoutedComponent(handler, out _);
            UiLdapConnection edited = BuildLdap(31, "ldap-edited", "ldap.example.org", roleHandling: false, internalLdap: true);
            SetMember(component, "connectedLdaps", new List<UiLdapConnection> { BuildLdap(31, "ldap-old", "ldap.example.org", roleHandling: false, internalLdap: true) });
            SetMember(component, "actLdapConnection", edited);
            SetMember(component, "EditMode", false);

            await InvokePrivateTask(component, "UpdateLdapConnection");

            Assert.That(GetMember<bool>(component, "EditMode"), Is.True);
        }

        [Test]
        public async Task UpdateLdapConnection_NonOk_ShowsE5202AndKeepsEntry()
        {
            RoutingMiddlewareHandler handler = new() { UpdateStatusCode = HttpStatusCode.BadRequest };
            SettingsLdap component = CreateRoutedComponent(handler, out List<(Exception? Exception, string Title, string Message, bool IsError)> messages);
            UiLdapConnection original = BuildLdap(31, "ldap-old", "ldap.example.org", roleHandling: false, internalLdap: true);
            SetMember(component, "connectedLdaps", new List<UiLdapConnection> { original });
            SetMember(component, "actLdapConnection", BuildLdap(31, "ldap-edited", "ldap.example.org", roleHandling: false, internalLdap: true));
            SetMember(component, "EditMode", true);

            await InvokePrivateTask(component, "UpdateLdapConnection");

            Assert.Multiple(() =>
            {
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(messages[0].Message, Is.EqualTo(GetMember<UserConfig>(component, "userConfig").GetText("E5202")));
                Assert.That(GetMember<List<UiLdapConnection>>(component, "connectedLdaps")[0], Is.SameAs(original));
                Assert.That(GetMember<bool>(component, "EditMode"), Is.True);
            });
        }

        [Test]
        public async Task Save_InAddMode_AddsConnection()
        {
            using TestMainKeyScope mainKeyScope = new(kMainKey);
            RoutingMiddlewareHandler handler = new() { AddBody = "12" };
            SettingsLdap component = CreateRoutedComponent(handler, out List<(Exception? Exception, string Title, string Message, bool IsError)> messages);
            UiLdapConnection ldap = BuildLdap(0, "ldap-new", "ldap.example.org", roleHandling: false, internalLdap: true);
            SetMember(component, "actLdapConnection", ldap);
            SetMember(component, "AddMode", true);
            SetMember(component, "EditMode", true);

            await InvokePrivateTask(component, "Save");

            Assert.Multiple(() =>
            {
                Assert.That(ldap.Id, Is.EqualTo(12));
                Assert.That(ldap.SearchUserPwd, Is.Not.EqualTo("search-secret"));
                Assert.That(GetMember<List<UiLdapConnection>>(component, "connectedLdaps"), Has.Count.EqualTo(1));
                Assert.That(GetMember<bool>(component, "EditMode"), Is.False);
                Assert.That(messages, Is.Empty);
            });
        }

        [Test]
        public async Task Save_InEditMode_UpdatesConnection()
        {
            using TestMainKeyScope mainKeyScope = new(kMainKey);
            RoutingMiddlewareHandler handler = new() { UpdateBody = "5" };
            SettingsLdap component = CreateRoutedComponent(handler, out List<(Exception? Exception, string Title, string Message, bool IsError)> messages);
            UiLdapConnection edited = BuildLdap(5, "ldap-edited", "ldap.example.org", roleHandling: false, internalLdap: true);
            SetMember(component, "connectedLdaps", new List<UiLdapConnection> { BuildLdap(5, "ldap-old", "ldap.example.org", roleHandling: false, internalLdap: true) });
            SetMember(component, "actLdapConnection", edited);
            SetMember(component, "AddMode", false);
            SetMember(component, "EditMode", true);

            await InvokePrivateTask(component, "Save");

            Assert.Multiple(() =>
            {
                Assert.That(GetMember<List<UiLdapConnection>>(component, "connectedLdaps")[0], Is.SameAs(edited));
                Assert.That(GetMember<bool>(component, "EditMode"), Is.False);
                Assert.That(messages, Is.Empty);
            });
        }

        [Test]
        public async Task Save_InvalidValues_DoesNotCallMiddleware()
        {
            RoutingMiddlewareHandler handler = new();
            SettingsLdap component = CreateRoutedComponent(handler, out List<(Exception? Exception, string Title, string Message, bool IsError)> messages);
            SetMember(component, "actLdapConnection", BuildLdap(0, "ldap-invalid", "ldap.example.org", roleHandling: false, internalLdap: true, port: 0));
            SetMember(component, "AddMode", true);

            await InvokePrivateTask(component, "Save");

            Assert.Multiple(() =>
            {
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(messages[0].Message, Is.EqualTo(GetMember<UserConfig>(component, "userConfig").GetText("E5103")));
                Assert.That(GetMember<List<UiLdapConnection>>(component, "connectedLdaps"), Is.Empty);
            });
        }

        [Test]
        public async Task Save_MiddlewareThrows_ShowsException()
        {
            RoutingMiddlewareHandler handler = new();
            SettingsLdap component = CreateRoutedComponent(handler, out List<(Exception? Exception, string Title, string Message, bool IsError)> messages);
            SetMember(component, "actLdapConnection", BuildLdap(0, "ldap-new", "ldap.example.org", roleHandling: false, internalLdap: true));
            SetMember(component, "AddMode", true);
            GetMember<MiddlewareClient>(component, "middlewareClient").Dispose();

            await InvokePrivateTask(component, "Save");

            Assert.Multiple(() =>
            {
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(messages[0].Exception, Is.Not.Null);
                Assert.That(messages[0].Title, Is.EqualTo(GetMember<UserConfig>(component, "userConfig").GetText("save_ldap_conn")));
                Assert.That(messages[0].IsError, Is.True);
            });
        }

        private static SettingsLdap CreateRoutedComponent(
            RoutingMiddlewareHandler handler,
            out List<(Exception? Exception, string Title, string Message, bool IsError)> messages)
        {
            messages = [];
            TestMiddlewareClient middlewareClient = new("https://middleware.example/");
            middlewareClient.UseHandler(handler);
            return CreateBareComponent(new RecordingLdapApiConnection(), middlewareClient, messages);
        }

        private static SettingsLdap CreateBareComponent(
            out List<(Exception? Exception, string Title, string Message, bool IsError)> messages)
        {
            messages = [];
            return CreateBareComponent(new RecordingLdapApiConnection(), new TestMiddlewareClient(), messages);
        }

        private static SettingsLdap CreateBareComponent(
            RecordingLdapApiConnection apiConnection,
            TestMiddlewareClient middlewareClient,
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages)
        {
            SettingsLdap component = new();
            SimulatedUserConfig userConfig = new();
            userConfig.User.Roles = [Roles.Admin];
            userConfig.User.Name = "ldap-test-user";
            userConfig.User.Dn = "uid=ldap-test-user,ou=users,dc=fworch,dc=internal";
            SetMember(component, "apiConnection", apiConnection);
            SetMember(component, "middlewareClient", middlewareClient);
            SetMember(component, "userConfig", userConfig);
            SetMember(component, "DisplayMessageInUi", (Action<Exception?, string, string, bool>)((exception, title, message, isError) =>
            {
                messages.Add((exception, title, message, isError));
            }));
            return component;
        }

        private static UiLdapConnection BuildLdap(
            int id,
            string name,
            string address,
            bool roleHandling,
            bool internalLdap,
            int port = 636)
        {
            return new UiLdapConnection
            {
                Id = id,
                Name = name,
                Addresses = LdapConnectionBase.ParseAddresses(address),
                Port = port,
                Type = (int)LdapType.OpenLdap,
                PatternLength = 3,
                SearchUser = "cn=svc,ou=users,dc=fworch,dc=internal",
                Tls = true,
                TenantLevel = 1,
                SearchUserPwd = "search-secret",
                UserSearchPath = internalLdap
                    ? "ou=users,dc=fworch,dc=internal"
                    : "ou=users,dc=example,dc=com",
                RoleSearchPath = roleHandling ? "ou=roles,dc=fworch,dc=internal" : "",
                GroupSearchPath = "",
                GroupWritePath = "",
                WriteUser = "cn=writer,ou=users,dc=fworch,dc=internal",
                WriteUserPwd = "write-secret",
                TenantId = 21,
                GlobalTenantName = "Global tenant",
                Active = true
            };
        }

        private static void AssertValidationFailure(
            string expectedMessageKey,
            Action<SettingsLdap> configure)
        {
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            SettingsLdap component = CreateBareComponent(out messages);
            SetMember(component, "AddMode", false);
            SetMember(component, "connectedLdaps", new List<UiLdapConnection>());
            configure(component);

            bool result = InvokePrivate<bool>(component, "CheckValues");

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.False);
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(messages[0].Title, Is.EqualTo("Save LDAP connection"));
                Assert.That(messages[0].Message, Is.EqualTo(GetMember<UserConfig>(component, "userConfig").GetText(expectedMessageKey)));
                Assert.That(messages[0].IsError, Is.True);
            });
        }

        private static void SetMember<T>(object instance, string memberName, T value)
        {
            Type type = instance.GetType();
            PropertyInfo? property = type.GetProperty(memberName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (property != null)
            {
                property.SetValue(instance, value);
                return;
            }

            FieldInfo? field = type.GetField(memberName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (field != null)
            {
                field.SetValue(instance, value);
                return;
            }

            throw new MissingMemberException(type.FullName, memberName);
        }

        private static T GetMember<T>(object instance, string memberName)
        {
            Type type = instance.GetType();
            PropertyInfo? property = type.GetProperty(memberName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (property != null)
            {
                return (T)property.GetValue(instance)!;
            }

            FieldInfo? field = type.GetField(memberName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (field != null)
            {
                return (T)field.GetValue(instance)!;
            }

            throw new MissingMemberException(type.FullName, memberName);
        }

        private static T InvokePrivate<T>(object instance, string methodName, params object?[] args)
        {
            MethodInfo method = FindPrivateMethod(instance.GetType(), methodName, args);
            return (T)(method.Invoke(instance, args) ?? throw new InvalidOperationException($"{methodName} returned null result."));
        }

        private static void InvokePrivateVoid(object instance, string methodName, params object?[] args)
        {
            MethodInfo method = FindPrivateMethod(instance.GetType(), methodName, args);
            method.Invoke(instance, args);
        }

        private static async Task InvokePrivateTask(object instance, string methodName, params object?[] args)
        {
            MethodInfo method = FindPrivateMethod(instance.GetType(), methodName, args);
            Task task = (Task)(method.Invoke(instance, args) ?? throw new InvalidOperationException($"{methodName} returned null task."));
            await task;
        }

        private static MethodInfo FindPrivateMethod(Type type, string methodName, object?[] args)
        {
            foreach (MethodInfo method in type.GetMethods(BindingFlags.NonPublic | BindingFlags.Instance)
                         .Where(m => m.Name == methodName))
            {
                if (ArgumentsMatch(method.GetParameters(), args))
                {
                    return method;
                }
            }

            throw new MissingMethodException(type.FullName, methodName);
        }

        private static bool ArgumentsMatch(ParameterInfo[] parameters, object?[] args)
        {
            if (parameters.Length != args.Length)
            {
                return false;
            }
            for (int i = 0; i < parameters.Length; i++)
            {
                if (!ArgumentMatches(parameters[i].ParameterType, args[i]))
                {
                    return false;
                }
            }
            return true;
        }

        private static bool ArgumentMatches(Type parameterType, object? arg)
        {
            if (arg == null)
            {
                // null fits reference and nullable value types only
                return !parameterType.IsValueType || Nullable.GetUnderlyingType(parameterType) != null;
            }
            return parameterType.IsAssignableFrom(arg.GetType());
        }

        private sealed class RecordingLdapApiConnection : SimulatedApiConnection
        {
            public List<Tenant> Tenants { get; set; } = [];
            public bool ThrowOnGetTenants { get; set; }

            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                if (query == AuthQueries.getTenants && typeof(QueryResponseType) == typeof(List<Tenant>))
                {
                    if (ThrowOnGetTenants)
                    {
                        throw new InvalidOperationException("tenant query failed");
                    }
                    return Task.FromResult((QueryResponseType)(object)Tenants);
                }

                throw new InvalidOperationException($"Unexpected query: {query}");
            }
        }

        private sealed class RoutingMiddlewareHandler : HttpMessageHandler
        {
            public HttpStatusCode AddStatusCode { get; set; } = HttpStatusCode.OK;
            public string AddBody { get; set; } = "11";
            public HttpStatusCode UpdateStatusCode { get; set; } = HttpStatusCode.OK;
            public string UpdateBody { get; set; } = "31";

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                string path = request.RequestUri?.AbsolutePath ?? "";
                if (request.Method == HttpMethod.Post && path.EndsWith("/AuthenticationServer", StringComparison.OrdinalIgnoreCase))
                {
                    return Task.FromResult(JsonResponse(AddStatusCode, AddBody));
                }

                if (request.Method == HttpMethod.Put && path.EndsWith("/AuthenticationServer", StringComparison.OrdinalIgnoreCase))
                {
                    return Task.FromResult(JsonResponse(UpdateStatusCode, UpdateBody));
                }

                if (request.Method == HttpMethod.Get && path.EndsWith("/AuthenticationServer", StringComparison.OrdinalIgnoreCase))
                {
                    return Task.FromResult(JsonResponse(HttpStatusCode.OK, "[]"));
                }

                throw new InvalidOperationException($"Unexpected middleware call: {request.Method} {path}");
            }

            private static HttpResponseMessage JsonResponse(HttpStatusCode statusCode, string body)
            {
                HttpContent content = new StringContent(body, System.Text.Encoding.UTF8);
                content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
                return new HttpResponseMessage(statusCode)
                {
                    Content = content
                };
            }
        }

    }
}
