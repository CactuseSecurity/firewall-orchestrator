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
using FWO.Ui.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NUnit.Framework;
using System.Net;
using System.Text;
using System.Reflection;
using System.Security.Claims;

namespace FWO.Test
{
    [TestFixture]
    [NonParallelizable]
    internal class UiSettingsUsersTest
    {
        private const string kGlobalTenantName = "Global Tenant";
        private const string kAnnaDn = "uid=anna_demo,ou=tenant0,ou=operator,ou=user,dc=fworch,dc=internal";
        private const string kCarlDn = "uid=carl,ou=operator,ou=user,dc=fworch,dc=internal";
        private const string kExternalDn = "uid=ext,ou=people,dc=example,dc=com";
        private const string kUsersJson = $$"""
            [
                { "Name": "anna_demo", "UserId": 5, "UserDn": "{{kAnnaDn}}", "TenantId": 1, "LdapId": 1, "Language": "German", "Firstname": "Anna", "Lastname": "Demo" },
                { "Name": "carl", "UserId": 6, "UserDn": "{{kCarlDn}}", "TenantId": 0, "LdapId": 1 },
                { "Name": "ext", "UserId": 7, "UserDn": "{{kExternalDn}}", "TenantId": 1, "LdapId": 2, "Language": "" }
            ]
            """;
        private const string kGroupsJson = $$"""
            [{ "GroupDn": "cn=ops,ou=group,dc=fworch,dc=internal", "OwnerGroup": false, "Members": ["{{kAnnaDn}}"] }]
            """;
        private const string kRolesJson = $$"""
            [
                { "Role": "cn=admin,ou=role,dc=fworch,dc=internal", "Attributes": [{ "Key": "user", "Value": "{{kAnnaDn}}" }] },
                { "Role": "cn=auditor,ou=role,dc=fworch,dc=internal", "Attributes": [] }
            ]
            """;

        private readonly List<(Exception? Exception, string Title, string Message, bool Error)> messages = [];

        [SetUp]
        public void SetUp()
        {
            messages.Clear();
        }

        [Test]
        public async Task Page_AdminSeesUserRowsSampleButtonAndColumnTexts()
        {
            await using BunitContext context = CreatePageContext(Roles.Admin, out SimulatedUserConfig userConfig);

            IRenderedComponent<SettingsUsers> page = RenderUsersPage(context);

            Assert.Multiple(() =>
            {
                Assert.That(FindButtons(page, userConfig.GetText("remove_sample_data")), Has.Count.EqualTo(1));
                Assert.That(FindButtons(page, userConfig.GetText("synchronize")).Single().HasAttribute("disabled"), Is.False);
                Assert.That(FindRow(page, "anna_demo").QuerySelectorAll("button"), Has.Length.EqualTo(4));
                Assert.That(FindRow(page, "ext").QuerySelectorAll("button"), Has.Length.EqualTo(2));
                Assert.That(FindRow(page, "anna_demo").TextContent, Does.Contain(userConfig.GetText("German")));
                Assert.That(FindRow(page, "anna_demo").TextContent, Does.Contain("tenant0"));
                Assert.That(FindRow(page, "ext").TextContent, Does.Contain("Global Corp"));
                Assert.That(FindRow(page, "ext").TextContent, Does.Contain("External LDAP"));
                Assert.That(messages, Is.Empty);
            });
        }

        [Test]
        public async Task Page_AuditorSeesDisabledSynchronizeSaveAndSetButtons()
        {
            await using BunitContext context = CreatePageContext(Roles.Auditor, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsUsers> page = RenderUsersPage(context);

            Assert.That(FindButtons(page, userConfig.GetText("synchronize")).Single().HasAttribute("disabled"), Is.True);

            await ClickRowButton(page, "carl", userConfig.GetText("edit"));
            Assert.That(FindButtons(page, userConfig.GetText("save")).Single().HasAttribute("disabled"), Is.True);
            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("cancel")).Single().Click());

            await ClickRowButton(page, "carl", userConfig.GetText("reset_password"));
            Assert.That(FindButtons(page, userConfig.GetText("set")).Single().HasAttribute("disabled"), Is.True);
        }

        [Test]
        public async Task Page_AddUserShowsTheEditableFormUntilCancelled()
        {
            await using BunitContext context = CreatePageContext(Roles.Admin, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsUsers> page = RenderUsersPage(context);

            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("add_new_user")).Single().Click());

            int dropdownCount = page.FindAll("input[id^='dropdown-input-']").Count;
            for (int index = 0; index < dropdownCount; index++)
            {
                int current = index;
                await page.InvokeAsync(() => page.FindAll("input[id^='dropdown-input-']")[current].Focus());
            }
            Assert.Multiple(() =>
            {
                Assert.That(dropdownCount, Is.EqualTo(4));
                Assert.That(page.Markup, Does.Contain(userConfig.GetText("add_user")));
                Assert.That(page.FindAll("#userName"), Has.Count.EqualTo(1));
                Assert.That(page.FindAll("input[type=password]"), Has.Count.EqualTo(1));
                Assert.That(page.Markup, Does.Contain("Internal LDAP"));
                Assert.That(page.Markup, Does.Contain("ops"));
                Assert.That(page.Markup, Does.Contain("auditor"));
            });

            // without a name the new user is rejected before anything is written
            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("save")).Single().Click());
            Assert.That(messages, Is.Not.Empty);

            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("cancel")).Single().Click());
            Assert.That(page.FindAll("#userName"), Is.Empty);
        }

        [Test]
        public async Task Page_EditShowsReadOnlyUserDetails()
        {
            await using BunitContext context = CreatePageContext(Roles.Admin, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsUsers> page = RenderUsersPage(context);

            await ClickRowButton(page, "anna_demo", userConfig.GetText("edit"));

            string annaDetails = page.Find(".modal-body").TextContent;
            Assert.Multiple(() =>
            {
                Assert.That(page.Markup, Does.Contain(userConfig.GetText("edit_user")));
                Assert.That(page.FindAll("#userName"), Is.Empty);
                Assert.That(annaDetails, Does.Contain("anna_demo"));
                Assert.That(annaDetails, Does.Contain("Internal LDAP"));
                Assert.That(annaDetails, Does.Contain("tenant0"));
                Assert.That(annaDetails, Does.Contain("Anna"));
                Assert.That(annaDetails, Does.Contain("ops"));
                Assert.That(annaDetails, Does.Contain("admin"));
            });

            await page.InvokeAsync(() => page.Find(".popup-close").Click());
            Assert.That(page.FindAll(".modal-body"), Is.Empty);

            // a user without tenant, groups and roles
            await ClickRowButton(page, "carl", userConfig.GetText("edit"));
            string carlDetails = page.Find(".modal-body").TextContent;
            Assert.Multiple(() =>
            {
                Assert.That(carlDetails, Does.Contain(kCarlDn));
                Assert.That(carlDetails, Does.Not.Contain("tenant0"));
                Assert.That(carlDetails, Does.Not.Contain("ops"));
            });
        }

        [Test]
        public async Task Page_CloneOpensTheAddForm()
        {
            await using BunitContext context = CreatePageContext(Roles.Admin, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsUsers> page = RenderUsersPage(context);

            await ClickRowButton(page, "ext", userConfig.GetText("clone"));

            Assert.That(page.FindAll("#userName"), Has.Count.EqualTo(1));
        }

        [Test]
        public async Task Page_ResetPasswordRejectsAnEmptyPasswordAndCloses()
        {
            await using BunitContext context = CreatePageContext(Roles.Admin, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsUsers> page = RenderUsersPage(context);

            await ClickRowButton(page, "carl", userConfig.GetText("reset_password"));
            Assert.That(page.FindAll("#userPassword"), Has.Count.EqualTo(1));

            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("set")).Single().Click());
            Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                message => message.Message == userConfig.GetText("E5218") && message.Error));

            await page.InvokeAsync(() => page.Find(".popup-close").Click());
            Assert.That(page.FindAll("#userPassword"), Is.Empty);
        }

        [Test]
        public async Task Page_DeleteAndSampleRemovalAskForConfirmation()
        {
            await using BunitContext context = CreatePageContext(Roles.Admin, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsUsers> page = RenderUsersPage(context);
            SettingsUsersHandler handler = GetMember<SettingsUsersHandler>(page.Instance, "Handler");

            await ClickRowButton(page, "carl", userConfig.GetText("delete"));
            Assert.That(handler.DeleteMode, Is.True);
            handler.Cancel();

            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("remove_sample_data")).Single().Click());
            Assert.That(handler.SampleRemoveMode, Is.True);
        }

        private IRenderedComponent<SettingsUsers> RenderUsersPage(BunitContext context)
        {
            Action<Exception?, string, string, bool> displayMessage = (exception, title, message, error) => messages.Add((exception, title, message, error));
            Task<AuthenticationState> authState = context.Services.GetRequiredService<AuthenticationStateProvider>().GetAuthenticationStateAsync();
            return context.Render<SettingsUsers>(parameters => parameters
                .AddCascadingValue(displayMessage)
                .AddCascadingValue(authState));
        }

        private static BunitContext CreatePageContext(string role, out SimulatedUserConfig userConfig)
        {
            BunitContext context = new();
            userConfig = new SimulatedUserConfig { ModIconify = false };
            userConfig.User.Roles = [role];
            RecordingUsersPageApiConnection apiConnection = new()
            {
                ConnectedLdaps =
                [
                    new UiLdapConnection { Id = 1, Name = "Internal LDAP", TenantLevel = 1, UserSearchPath = "ou=user,dc=fworch,dc=internal", WriteUser = "cn=writer,dc=fworch,dc=internal" },
                    new UiLdapConnection { Id = 2, Name = "External LDAP", UserSearchPath = "ou=people,dc=example,dc=com", GlobalTenantName = "Global Corp" }
                ],
                Tenants = [new Tenant { Id = 1, Name = "tenant0" }, new Tenant { Id = 2, Name = "tenant2" }]
            };
            TestMiddlewareClient middlewareClient = new();
            middlewareClient.UseHandler(new RoutedMiddlewareHandler()
                .Respond(HttpMethod.Get, "User", HttpStatusCode.OK, kUsersJson)
                .Respond(HttpMethod.Get, "Group", HttpStatusCode.OK, kGroupsJson)
                .Respond(HttpMethod.Get, "Role", HttpStatusCode.OK, kRolesJson));
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddLocalization();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new MonitoringTestAuthStateProvider(role));
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            context.Services.AddSingleton<MiddlewareClient>(middlewareClient);
            context.Services.AddSingleton<GlobalConfig>(new SimulatedGlobalConfig());
            context.Services.AddSingleton<UserConfig>(userConfig);
            context.Services.AddSingleton<UiSessionTracker>();
            context.Services.AddScoped<DomEventService>();
            return context;
        }

        private static List<IElement> FindButtons(IRenderedComponent<SettingsUsers> page, string text)
        {
            return [.. page.FindAll("button").Where(button => button.TextContent.Trim() == text)];
        }

        private static IElement FindRow(IRenderedComponent<SettingsUsers> page, string userName)
        {
            return page.FindAll("tbody tr").Single(row => row.QuerySelectorAll("td").Any(cell => cell.TextContent.Trim() == userName));
        }

        private static async Task ClickRowButton(IRenderedComponent<SettingsUsers> page, string userName, string buttonText)
        {
            await page.InvokeAsync(() => FindRow(page, userName).QuerySelectorAll("button").Single(button => button.TextContent.Trim() == buttonText).Click());
        }


        [Test]
        public void DisplayTenantName_ShowsTheGlobalTenantNameOnlyForTenant0()
        {
            UiUser withoutTenant = new() { Tenant = null };
            UiUser tenant0 = new()
            {
                Tenant = new Tenant { Id = GlobalConst.kTenant0Id, Name = "tenant0" },
                LdapConnection = new UiLdapConnection { GlobalTenantName = kGlobalTenantName }
            };
            UiUser tenant0WithoutGlobalName = new() { Tenant = new Tenant { Id = GlobalConst.kTenant0Id, Name = "tenant0" } };
            UiUser otherTenant = new()
            {
                Tenant = new Tenant { Id = 5, Name = "tenant5" },
                LdapConnection = new UiLdapConnection { GlobalTenantName = kGlobalTenantName }
            };

            Assert.Multiple(() =>
            {
                Assert.That(InvokeDisplayTenantName(withoutTenant), Is.Empty);
                Assert.That(InvokeDisplayTenantName(tenant0), Is.EqualTo(kGlobalTenantName));
                Assert.That(InvokeDisplayTenantName(tenant0WithoutGlobalName), Is.EqualTo("tenant0"));
                Assert.That(InvokeDisplayTenantName(otherTenant), Is.EqualTo("tenant5"));
            });
        }

        private static string InvokeDisplayTenantName(UiUser user)
        {
            MethodInfo method = typeof(SettingsUsers).GetMethod("DisplayTenantName", BindingFlags.NonPublic | BindingFlags.Static)
                ?? throw new MissingMethodException(nameof(SettingsUsers), "DisplayTenantName");
            object?[] arguments = [user];
            return (string)method.Invoke(null, arguments)!;
        }

        [Test]
        public async Task SettingsUsers_InitializesAndRendersAdminActions()
        {
            await using BunitContext context = CreateContext();
            RecordingUsersPageApiConnection apiConnection = new()
            {
                ConnectedLdaps =
                [
                    new UiLdapConnection
                    {
                        Id = 1,
                        Name = "internal",
                        TenantLevel = 0,
                        Type = (int)LdapType.OpenLdap,
                        UserSearchPath = "ou=users,dc=fworch,dc=internal",
                        WriteUser = "cn=writer,ou=system,dc=fworch,dc=internal",
                        WriteUserPwd = "secret"
                    }
                ],
                Tenants =
                [
                    new Tenant { Id = 1, Name = "Tenant 1" }
                ]
            };
            TestMiddlewareClient middlewareClient = new("http://localhost/");
            middlewareClient.UseHandler(new SettingsUsersMiddlewareHandler());
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            context.Services.AddSingleton<MiddlewareClient>(middlewareClient);
            context.Services.AddSingleton<UiSessionTracker>();
            context.Services.AddSingleton<UserConfig>(CreateUserConfig());

            IRenderedComponent<CascadingAuthenticationState> wrapper = context.Render<CascadingAuthenticationState>(parameters => parameters
                .AddChildContent<SettingsUsers>());

            wrapper.WaitForAssertion(() => Assert.That(apiConnection.Queries, Does.Contain(AuthQueries.getTenants)));

            SettingsUsers component = wrapper.FindComponent<SettingsUsers>().Instance;
            SettingsUsersHandler handler = GetMember<SettingsUsersHandler>(component, "Handler");

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.Queries, Does.Contain(AuthQueries.getLdapConnectionsWithoutSecrets));
                Assert.That(apiConnection.Queries, Does.Contain(AuthQueries.getTenants));
                Assert.That(GetMember<List<UiUser>>(handler, "UiUsers"), Has.Count.EqualTo(1));
                Assert.That(GetMember<bool>(handler, "ShowSampleRemoveButton"), Is.False);
                Assert.That(wrapper.Markup, Does.Contain("Users"));
                Assert.That(wrapper.Markup, Does.Contain("add_new_user"));
                Assert.That(wrapper.Markup, Does.Contain("synchronize"));
            });
        }

        private static BunitContext CreateContext()
        {
            BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new AllowAllAuthStateProvider(Roles.Admin));
            context.Services.AddSingleton<GlobalConfig>(new SimulatedGlobalConfig());
            context.Services.AddSingleton<DomEventService>();
            context.Services.AddSingleton(typeof(IStringLocalizer<>), typeof(EmptyStringLocalizer<>));
            return context;
        }

        private static SimulatedUserConfig CreateUserConfig()
        {
            SimulatedUserConfig userConfig = new();
            userConfig.User.Roles = [Roles.Admin];
            userConfig.AllowManualOwnerAdmin = true;
            userConfig.ModIconify = false;
            return userConfig;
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

        private sealed class RecordingUsersPageApiConnection : SimulatedApiConnection
        {
            public List<string> Queries { get; } = [];
            public List<UiLdapConnection> ConnectedLdaps { get; set; } = [];
            public List<Tenant> Tenants { get; set; } = [];

            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                Queries.Add(query);

                if (query == AuthQueries.getLdapConnectionsWithoutSecrets && typeof(QueryResponseType) == typeof(List<UiLdapConnection>))
                {
                    return Task.FromResult((QueryResponseType)(object)ConnectedLdaps);
                }

                if (query == AuthQueries.getTenants && typeof(QueryResponseType) == typeof(List<Tenant>))
                {
                    return Task.FromResult((QueryResponseType)(object)Tenants);
                }

                throw new InvalidOperationException($"Unexpected query: {query}");
            }
        }

        private sealed class SettingsUsersMiddlewareHandler : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                string path = request.RequestUri?.AbsolutePath ?? "";
                if (request.Method == HttpMethod.Get && path.EndsWith("/User", StringComparison.OrdinalIgnoreCase))
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("""
                        [
                          {
                            "Name": "user-one",
                            "UserId": 1,
                            "UserDn": "uid=user-one,ou=people,dc=fworch,dc=internal",
                            "Email": "user-one@example.invalid",
                            "Firstname": "User",
                            "Lastname": "One",
                            "TenantId": 1,
                            "LdapId": 1,
                            "PwChangeRequired": false
                          }
                        ]
                        """, Encoding.UTF8, "application/json")
                    });
                }

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("[]", Encoding.UTF8, "application/json")
                });
            }
        }

        private sealed class EmptyStringLocalizer<T> : IStringLocalizer<T>
        {
            public LocalizedString this[string name] => new(name, name, resourceNotFound: true);

            public LocalizedString this[string name, params object[] arguments] => new(name, string.Format(name, arguments), resourceNotFound: true);

            public IEnumerable<LocalizedString> GetAllStrings(bool includeParentCultures) => [];

        }
    }
}
