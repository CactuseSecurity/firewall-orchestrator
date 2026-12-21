using Bunit;
using Bunit.TestDoubles;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Ai;
using FWO.Middleware.Client;
using FWO.Services.EventMediator;
using FWO.Services.EventMediator.Events;
using FWO.Services.EventMediator.Interfaces;
using FWO.Test.Mocks;
using FWO.Ui.Services;
using FWO.Ui.Shared;
using FWO.Ui.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server.ProtectedBrowserStorage;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Claims;

namespace FWO.Test
{
    [TestFixture]
    [NonParallelizable]
    [FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
    public class UiMainLayoutTest
    {
        private static readonly IEnumerable<string> AdminRequesterRoles = [Roles.Admin, Roles.Requester];
        private static readonly List<string> PersonalSettingsAmbientRoles = [Roles.Modeller, Roles.Recertifier, Roles.ReporterViewAll, Roles.Reporter,
            Roles.Requester, Roles.Approver, Roles.Planner, Roles.Implementer, Roles.Reviewer, Roles.Admin, Roles.Auditor];
        private static readonly string[] ReportAmbientRoles = [Roles.ReporterViewAll, Roles.Reporter, Roles.Modeller,
            Roles.Recertifier, Roles.Admin, Roles.Auditor];
        private static readonly IEnumerable<string> ReporterModellerRoles = [Roles.Reporter, Roles.Modeller];
        private static readonly IEnumerable<string> ReporterRoles = [Roles.Reporter];
        private const string kLocationChangingHandlersFieldName = "_locationChangingHandlers";

        private static MethodInfo GetPrivateMethod(string name)
        {
            return typeof(MainLayout).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingMethodException(typeof(MainLayout).FullName, name);
        }

        private static FieldInfo GetPrivateField(string name)
        {
            return typeof(MainLayout).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingFieldException(typeof(MainLayout).FullName, name);
        }

        private static Task InvokeDisplayMessage(MainLayout layout, Exception? exception, string title, string message, bool errorFlag)
        {
            return (Task)GetPrivateMethod("DisplayMessageInUiAsync").Invoke(layout, [exception, title, message, errorFlag])!;
        }

        private static T GetPrivateFieldValue<T>(MainLayout layout, string name)
        {
            return (T)GetPrivateField(name).GetValue(layout)!;
        }

        private static void SetPrivateFieldValue<T>(MainLayout layout, string name, T value)
        {
            GetPrivateField(name).SetValue(layout, value);
        }

        private static void InvokeAuthenticationStateChanged(MainLayout layout, Task<AuthenticationState> authStateTask)
        {
            GetPrivateMethod("OnAuthenticationStateChanged").Invoke(layout, [authStateTask]);
        }

        private static List<string> GetAmbientRolesForRoute(MainLayout layout, string route)
        {
            return (List<string>)GetPrivateMethod("GetAmbientRolesForLocation").Invoke(layout, [route])!;
        }

        /// <summary>
        /// Counts the location-changing handlers registered at the navigation manager. Fails instead of
        /// passing silently if the framework renames the handler list.
        /// </summary>
        private static int GetLocationChangingHandlerCount(NavigationManager navigationManager)
        {
            FieldInfo handlersField = typeof(NavigationManager).GetField(kLocationChangingHandlersFieldName, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingFieldException(typeof(NavigationManager).FullName, kLocationChangingHandlersFieldName);
            System.Collections.ICollection handlers = (System.Collections.ICollection)handlersField.GetValue(navigationManager)!;
            return handlers.Count;
        }

        [Test]
        public async Task Layout_ShowsTheOpenAiChatPanelAndShiftsTheFooterBesideIt()
        {
            await using MainLayoutFixture fixture = new();
            fixture.UserConfig.AiChatEnabled = true;
            fixture.UserConfig.AiProvider = AiProvider.OpenAi;
            Assert.That(fixture.Layout.FindAll(".ai-chat-sidebar"), Is.Empty);

            fixture.ChatSession.Session.Open();

            fixture.Layout.WaitForAssertion(() =>
            {
                Assert.That(fixture.Layout.FindAll(".ai-chat-sidebar"), Has.Count.EqualTo(1));
                Assert.That(fixture.Layout.Find("div.footer").GetAttribute("style"), Does.StartWith("right: "));
            });
        }

        [Test]
        public async Task DisplayMessageInUi_Success_ShowsSuccessMessageAndWritesUiLog()
        {
            await using MainLayoutFixture fixture = new();
            MainLayout layout = fixture.Layout.Instance;

            await InvokeDisplayMessage(layout, null, "Save", "Done", false);

            fixture.Layout.WaitForAssertion(() =>
            {
                Assert.That(fixture.Layout.Markup, Does.Contain("Save - Done"));
                Assert.That(fixture.Layout.Markup, Does.Contain("alert-success"));
            });
            fixture.ApiConnection.WaitForLogCount(1);
            Assert.That(fixture.ApiConnection.UiLogs[0], Is.EqualTo(new UiLogEntry(0, "Save", "Done")));
        }

        [Test]
        public async Task DisplayMessageInUi_UserWarning_ShowsWarningMessageAndWritesWarningLog()
        {
            await using MainLayoutFixture fixture = new();
            MainLayout layout = fixture.Layout.Instance;

            await InvokeDisplayMessage(layout, null, "Careful", "Check this", true);

            fixture.Layout.WaitForAssertion(() =>
            {
                Assert.That(fixture.Layout.Markup, Does.Contain("Careful - Check this"));
                Assert.That(fixture.Layout.Markup, Does.Contain("alert-warning-override"));
            });
            fixture.ApiConnection.WaitForLogCount(1);
            Assert.That(fixture.ApiConnection.UiLogs[0], Is.EqualTo(new UiLogEntry(1, "Careful", "Check this")));
        }

        [Test]
        public async Task DisplayMessageInUi_ApiSchemaAccessError_UsesTranslatedApiAccessText()
        {
            await using MainLayoutFixture fixture = new();
            MainLayout layout = fixture.Layout.Instance;

            await InvokeDisplayMessage(layout, new InvalidOperationException("no such type exists in the schema: 'cidr'"), "", "", false);

            fixture.Layout.WaitForAssertion(() => Assert.That(fixture.Layout.Markup, Does.Contain("api_access - E0004")));
            fixture.ApiConnection.WaitForLogCount(1);
            Assert.That(fixture.ApiConnection.UiLogs[0], Is.EqualTo(new UiLogEntry(2, "api_access", "E0004")));
        }

        [Test]
        public async Task DisplayMessageInUi_GenericException_IncludesExceptionTextOnlyForErrorFlag()
        {
            await using MainLayoutFixture fixture = new();
            MainLayout layout = fixture.Layout.Instance;

            await InvokeDisplayMessage(layout, new InvalidOperationException("exploded"), "Load", "Could not load", true);

            fixture.Layout.WaitForAssertion(() => Assert.That(fixture.Layout.Markup, Does.Contain("Load - Could not load: exploded . E0002")));

            fixture.ApiConnection.WaitForLogCount(1);

            UiLogEntry log = fixture.ApiConnection.UiLogs[0];
            Assert.That(log.Severity, Is.EqualTo(2));
            Assert.That(log.Cause, Is.EqualTo("Load"));
            Assert.That(log.Description, Is.EqualTo("Could not load: exploded . E0002"));
        }

        [Test]
        public async Task DisplayMessageInUi_ErrorWithoutMessage_AddsSeparatorOnlyOnce()
        {
            await using MainLayoutFixture fixture = new();
            MainLayout layout = fixture.Layout.Instance;

            await InvokeDisplayMessage(layout, new InvalidOperationException("exploded"), "Load", "", true);

            fixture.ApiConnection.WaitForLogCount(1);

            UiLogEntry log = fixture.ApiConnection.UiLogs[0];
            Assert.That(log.Description, Is.EqualTo("Unclassified error: exploded . E0002"));
        }

        [Test]
        public async Task DisplayMessageInUi_ErrorWithoutMessageAndWithoutDetails_LeavesNoDanglingSeparator()
        {
            await using MainLayoutFixture fixture = new();
            MainLayout layout = fixture.Layout.Instance;

            await InvokeDisplayMessage(layout, new InvalidOperationException("exploded"), "Load", "", false);

            fixture.ApiConnection.WaitForLogCount(1);

            UiLogEntry log = fixture.ApiConnection.UiLogs[0];
            Assert.That(log.Description, Is.EqualTo("Unclassified error . E0002"));
        }

        [Test]
        public void MainLayout_DoesNotReadTheAccessTokenForTheErrorLogRole()
        {
            bool injectsTokenService = typeof(MainLayout)
                .GetProperties(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance)
                .Any(property => property.PropertyType == typeof(TokenService));

            Assert.That(injectsTokenService, Is.False);
        }

        [Test]
        public async Task AmbientRoleSmokeRoutesResolveToExpectedRoles()
        {
            await using MainLayoutFixture fixture = new();
            Dictionary<string, List<string>> expectedRouteRoles = new()
            {
                ["/settings/user"] = [Roles.Modeller, Roles.Recertifier, Roles.ReporterViewAll, Roles.Reporter,
                    Roles.Requester, Roles.Approver, Roles.Planner, Roles.Implementer, Roles.Reviewer,
                    Roles.Admin, Roles.Auditor],
                ["/settings/personal"] = PersonalSettingsAmbientRoles,
                ["/report/generation"] = ReportAmbientRoles.ToList(),
                ["/report/schedule"] = ReportAmbientRoles.ToList(),
                ["/report/archive"] = ReportAmbientRoles.ToList(),
                ["/networkmodelling"] = [Roles.Modeller, Roles.Admin, Roles.Auditor],
                ["/certification"] = [Roles.Recertifier, Roles.Modeller, Roles.Admin, Roles.Auditor],
                ["/request/tickets"] = [Roles.Requester, Roles.Admin, Roles.Auditor],
                ["/request/ticketsoverview"] = [Roles.Requester, Roles.Admin, Roles.Auditor],
                ["/request/approvals"] = [Roles.Approver, Roles.Admin, Roles.Auditor],
                ["/request/plannings"] = [Roles.Planner, Roles.Admin, Roles.Auditor],
                ["/request/implementations"] = [Roles.Implementer, Roles.Reviewer, Roles.Admin,
                    Roles.Auditor],
                ["/request/reviews"] = [Roles.Reviewer, Roles.Admin, Roles.Auditor],
                ["/monitoring"] = [Roles.Admin, Roles.Auditor],
                ["/monitoring/import_status"] = [Roles.Admin, Roles.Auditor],
                ["/monitoring/alerts"] = [Roles.Admin, Roles.Auditor],
                ["/monitoring/modelling_requests"] = [Roles.Admin, Roles.Auditor],
                ["/monitoring/requested_interfaces"] = [Roles.Admin, Roles.Auditor],
                ["/compliance/checks"] = [Roles.Admin, Roles.Auditor],
                ["/compliance/matrix"] = [Roles.Admin, Roles.Auditor],
                ["/compliance/policies"] = [Roles.Admin, Roles.Auditor],
                ["/network_analysis"] = [Roles.Planner, Roles.Admin, Roles.Auditor],
            };

            Assert.Multiple(() =>
            {
                foreach ((string route, List<string> expectedRoles) in expectedRouteRoles)
                {
                    Assert.That(GetAmbientRolesForRoute(fixture.Layout.Instance, route), Is.EqualTo(expectedRoles), route);
                }
            });
        }

        [Test]
        public async Task NavigationToPersonalSettingsExpandsWorkflowRolesIntoAmbientRoleSelection()
        {
            await using MainLayoutFixture fixture = new(roles: AdminRequesterRoles);

            fixture.NavigationManager.NavigateTo("/settings/personal");

            Assert.Multiple(() =>
            {
                Assert.That(fixture.ApiConnection.ResolveAmbientRoles(), Is.EqualTo(PersonalSettingsAmbientRoles));
                Assert.That(fixture.ApiConnection.ResolveAmbientRoleSelection(), Is.EqualTo(Roles.Requester));
                Assert.That(fixture.ApiConnection.ResolveAmbientRoles(), Does.Contain(Roles.Requester));
            });
        }

        [Test]
        public async Task NavigationToAmbientRoleSmokeRouteUpdatesApiConnection()
        {
            await using MainLayoutFixture fixture = new(roles: [Roles.Reporter, Roles.Modeller, Roles.Recertifier]);

            fixture.NavigationManager.NavigateTo("/report/generation");

            Assert.Multiple(() =>
            {
                Assert.That(fixture.ApiConnection.ResolveAmbientRoles(), Is.EqualTo(ReportAmbientRoles));
                Assert.That(fixture.ApiConnection.LastAmbientUser?.Identity?.Name, Is.EqualTo("tester"));
            });
        }

        [Test]
        public async Task AmbientRoleFollowsTheCurrentPageWithoutBeingNotifiedOfNavigation()
        {
            await using MainLayoutFixture fixture = new(roles: ReporterModellerRoles, initialUri: "http://localhost/networkmodelling");
            int registrationsBeforeNavigation = fixture.ApiConnection.AmbientRoleProviderRegistrations.Count;
            Assert.That(fixture.ApiConnection.ResolveAmbientRoleSelection(), Is.EqualTo(Roles.Modeller));

            fixture.NavigationManager.NavigateTo("/report/generation");

            Assert.Multiple(() =>
            {
                Assert.That(fixture.ApiConnection.ResolveAmbientRoleSelection(), Is.EqualTo(Roles.Reporter));
                Assert.That(fixture.ApiConnection.AmbientRoleProviderRegistrations, Has.Count.EqualTo(registrationsBeforeNavigation));
            });
        }

        [Test]
        public async Task NavigationToReportObjectFragmentKeepsReportAmbientRole()
        {
            await using MainLayoutFixture fixture = new(roles: ReporterModellerRoles, initialUri: "http://localhost/report/generation");

            fixture.NavigationManager.NavigateTo("/report/generation#goto-report-m1-nwobj0x5");

            Assert.Multiple(() =>
            {
                Assert.That(fixture.ApiConnection.ResolveAmbientRoles(), Is.EqualTo(ReportAmbientRoles));
                Assert.That(fixture.ApiConnection.ResolveAmbientRoleSelection(), Is.EqualTo(Roles.Reporter));
            });
        }

        [Test]
        public async Task Layout_RegistersNoLocationChangingHandler()
        {
            // a location-changing handler makes blazor.server.js replay every browser history step through
            // history.go(), which breaks native fragment navigation such as the report links into the right
            // sidebar (issue #4919)
            await using MainLayoutFixture fixture = new(roles: ReporterRoles);

            Assert.That(GetLocationChangingHandlerCount(fixture.NavigationManager), Is.Zero);
        }

        [Test]
        public async Task EventMediator_PermissionChangedForCurrentUser_ShowsReloginDialog()
        {
            await using MainLayoutFixture fixture = new();

            fixture.EventMediator.Publish(nameof(PermissionChangedEvent), new PermissionChangedEvent(new(fixture.UserConfig.User.Dn)));

            fixture.Layout.WaitForAssertion(() =>
            {
                Assert.That(GetPrivateFieldValue<bool>(fixture.Layout.Instance, "showReloginDialog"), Is.True);
                Assert.That(fixture.Layout.Markup, Does.Contain("permissions_text"));
            });
        }

        [Test]
        public async Task EventMediator_ReloginRequiredForCurrentUser_ShowsReloginDialog()
        {
            await using MainLayoutFixture fixture = new();

            fixture.EventMediator.Publish(nameof(ReloginRequiredEvent), new ReloginRequiredEvent(new(fixture.UserConfig.User.Dn)));

            fixture.Layout.WaitForAssertion(() =>
            {
                Assert.That(GetPrivateFieldValue<bool>(fixture.Layout.Instance, "showReloginDialog"), Is.True);
                Assert.That(fixture.Layout.Markup, Does.Contain("jwt_expired_text"));
            });
        }

        [Test]
        public async Task OnAlertUpdate_WhenAdminHasOpenAlerts_ShowsNavigationAlertMarker()
        {
            await using MainLayoutFixture fixture = new(roles: [Roles.Admin]);

            GetPrivateMethod("OnAlertUpdate").Invoke(fixture.Layout.Instance, [new List<Alert> { new() { Id = 42 } }]);

            fixture.Layout.WaitForAssertion(() =>
            {
                Assert.That(GetPrivateFieldValue<bool>(fixture.Layout.Instance, "showAlert"), Is.True);
                Assert.That(fixture.Layout.Markup, Does.Contain(Icons.Alarm));
            });
        }

        [Test]
        public async Task SetAlert_WritesUiAlert()
        {
            await using MainLayoutFixture fixture = new();

            await fixture.Layout.Instance.setAlert("Failure", "Description");

            Assert.That(fixture.ApiConnection.Alerts, Is.EqualTo(new[] { ("Failure", "Description") }));
        }

        [Test]
        public async Task OnInitializedAsync_StartsTokenRefreshCoordinator_AndDisposeStopsIt()
        {
            MainLayoutFixture fixture = new();
            try
            {
                Assert.That(fixture.TokenRefreshCoordinator.StartCallCount, Is.EqualTo(1));
                Assert.That(fixture.TokenRefreshCoordinator.StopCallCount, Is.EqualTo(0));
            }
            finally
            {
                await fixture.DisposeAsync();
            }

            Assert.That(fixture.TokenRefreshCoordinator.StopCallCount, Is.EqualTo(1));
        }

        [Test]
        public async Task AddUiLogEntry_WhenApiThrows_DoesNotPropagateException()
        {
            await using MainLayoutFixture fixture = new();
            fixture.ApiConnection.ThrowOnUiLog = true;

            await Assert.DoesNotThrowAsync(async () => await fixture.Layout.Instance.AddUiLogEntry(2, "Cause", "Description"));
        }

        [Test]
        public async Task OnInitializedAsync_SetsNetworkModellingAmbientRole()
        {
            await using MainLayoutFixture fixture = new(roles: [Roles.Auditor, Roles.Modeller], initialUri: "http://localhost/networkmodelling");

            Assert.That(fixture.ApiConnection.AmbientRoleProviderRegistrations, Is.Not.Empty);
            Assert.That(fixture.ApiConnection.ResolveAmbientRoleSelection(), Is.EqualTo(Roles.Modeller));
            Assert.That(GetPrivateFieldValue<bool>(fixture.Layout.Instance, "ambientRoleInitialized"), Is.True);
        }

        [Test]
        public async Task OnInitializedAsync_WhenAuthenticationStateTimesOut_KeepsLayoutAlive()
        {
            DelayedMainLayoutAuthStateProvider authProvider = new("tester", "uid=tester,ou=people,dc=example,dc=com", [Roles.Modeller]);
            await using MainLayoutFixture fixture = new(
                roles: [Roles.Modeller],
                initialUri: "http://localhost/networkmodelling",
                authenticationStateProvider: authProvider);

            Assert.That(
                () => GetPrivateFieldValue<bool>(fixture.Layout.Instance, "ambientRoleInitialized"),
                Is.True.After(7000, 50));
            Assert.That(fixture.Layout.Markup, Is.Not.Empty);
            Assert.That(fixture.ApiConnection.AmbientRoleProviderRegistrations, Is.Empty);
        }

        [Test]
        public async Task AuthenticationStateChanged_AfterStartupTimeout_UpdatesAmbientRole()
        {
            DelayedMainLayoutAuthStateProvider authProvider = new("tester", "uid=tester,ou=people,dc=example,dc=com", [Roles.Modeller, Roles.Auditor]);
            await using MainLayoutFixture fixture = new(
                roles: [Roles.Modeller, Roles.Auditor],
                initialUri: "http://localhost/networkmodelling",
                authenticationStateProvider: authProvider);

            Assert.That(
                () => GetPrivateFieldValue<bool>(fixture.Layout.Instance, "ambientRoleInitialized"),
                Is.True.After(7000, 50));
            Assert.That(fixture.ApiConnection.AmbientRoleProviderRegistrations, Is.Empty);

            authProvider.PublishAuthenticatedState();

            fixture.Layout.WaitForAssertion(() =>
            {
                Assert.That(fixture.ApiConnection.AmbientRoleProviderRegistrations, Is.Not.Empty);
                Assert.That(fixture.ApiConnection.ResolveAmbientRoleSelection(), Is.EqualTo(Roles.Modeller));
            });
        }

        [Test]
        public async Task AuthenticationStateChanged_WhenTheNewStateFails_KeepsTheLayoutUsable()
        {
            // the handler is started rather than awaited, so a failing state must be swallowed inside it:
            // an exception escaping the handler would reach the synchronization context and kill the circuit
            await using MainLayoutFixture fixture = new(roles: [Roles.Modeller, Roles.Auditor], initialUri: "http://localhost/networkmodelling");
            MainLayout layout = fixture.Layout.Instance;
            fixture.ApiConnection.AmbientRoleProviderRegistrations.Clear();

            Assert.DoesNotThrow(() => InvokeAuthenticationStateChanged(layout,
                Task.FromException<AuthenticationState>(new InvalidOperationException("no state"))));

            List<Claim> claims = [new(ClaimTypes.Name, "tester"), new(ClaimTypes.Role, Roles.Modeller)];
            ClaimsPrincipal user = new(new ClaimsIdentity(claims, "Test"));
            InvokeAuthenticationStateChanged(layout, Task.FromResult(new AuthenticationState(user)));

            // the failed state must not have left the layout deaf to the next one
            fixture.Layout.WaitForAssertion(() =>
            {
                Assert.That(fixture.ApiConnection.AmbientRoleProviderRegistrations, Is.Not.Empty);
                Assert.That(fixture.ApiConnection.ResolveAmbientRoleSelection(), Is.EqualTo(Roles.Modeller));
            });
        }

        [Test]
        public async Task DisplayMessageInUi_WhenDisplayPathThrows_DoesNotPropagateException()
        {
            await using MainLayoutFixture fixture = new();
            MainLayout layout = fixture.Layout.Instance;
            SetPrivateFieldValue<List<FWO.Ui.Data.UIMessage>?>(layout, "UIMessages", null);

            await Assert.DoesNotThrowAsync(async () => await InvokeDisplayMessage(layout, null, "Save", "Done", false));
            Assert.That(fixture.ApiConnection.UiLogs, Is.Empty);
        }

        [Test]
        public async Task DisplayMessageInUiFunction_IsWiredToDisplayMessageInUiAsync()
        {
            await using MainLayoutFixture fixture = new();
            MainLayout layout = fixture.Layout.Instance;

            Action<Exception?, string, string, bool> displayMessage =
                GetPrivateFieldValue<Action<Exception?, string, string, bool>>(layout, "DisplayMessageInUiFunction");
            displayMessage(null, "Save", "Done", false);

            fixture.Layout.WaitForAssertion(() => Assert.That(fixture.Layout.Markup, Does.Contain("Save - Done")));
            fixture.ApiConnection.WaitForLogCount(1);
            Assert.That(fixture.ApiConnection.UiLogs[0], Is.EqualTo(new UiLogEntry(0, "Save", "Done")));
        }

        [Test]
        public async Task ReloginDialogHandlesEnterErrorsAndAbortOptions()
        {
            await using MainLayoutFixture fixture = new();
            MainLayout layout = fixture.Layout.Instance;
            GetPrivateMethod("ShowReloginDialog").Invoke(layout, ["Sign in", "Enter password", true]);
            fixture.Layout.WaitForAssertion(() => Assert.That(fixture.Layout.Markup, Does.Contain("Enter password")));
            Assert.That(fixture.Layout.FindAll("a[href='/logout']"), Is.Empty);

            await fixture.Layout.InvokeAsync(() => (Task)GetPrivateMethod("KeyHandler").Invoke(layout,
                [new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Code = "Enter" }])!);
            RenderedComponentRenderExtensions.Render(fixture.Layout, parameters => parameters
                .Add(p => p.Body, builder => builder.AddContent(0, "body")));
            fixture.Layout.WaitForAssertion(() => Assert.That(fixture.Layout.FindAll("label.text-danger"), Is.Not.Empty));

            GetPrivateMethod("ShowReloginDialog").Invoke(layout, ["Sign in", "Enter password", false]);
            fixture.Layout.WaitForAssertion(() => Assert.That(fixture.Layout.FindAll("a[href='/logout']"), Has.Count.EqualTo(1)));
        }

        [Test]
        public async Task MessageQueueMovesWaitingMessagesAfterOneIsClosed()
        {
            await using MainLayoutFixture fixture = new(maxMessages: 1);
            MainLayout layout = fixture.Layout.Instance;
            MethodInfo show = GetPrivateMethod("ShowMessage");
            show.Invoke(layout, ["first", "one", MessageType.Info, 100000]);
            show.Invoke(layout, ["second", "two", MessageType.Warning, 100000]);
            GetPrivateFieldValue<System.Timers.Timer>(layout, "UIMessageQueTimer").Stop();
            Assert.That(GetPrivateFieldValue<Queue<UIMessage>>(layout, "UIMessageQue"), Has.Count.EqualTo(1));

            fixture.Layout.WaitForElement(".footer .cursor-pointer").Click();
            GetPrivateMethod("OnUIMessageTimerTick").Invoke(layout, [null, null]);
            fixture.Layout.WaitForAssertion(() => Assert.That(fixture.Layout.Markup, Does.Contain("second - two")));
            Assert.That(GetPrivateFieldValue<Queue<UIMessage>>(layout, "UIMessageQue"), Is.Empty);

            GetPrivateMethod("OnUIMessageTimerTick").Invoke(layout, [null, null]);
            GetPrivateMethod("HideUIMessage").Invoke(layout, ["missing-id"]);
            GetPrivateFieldValue<System.Timers.Timer>(layout, "UIMessageQueTimer").Dispose();
            SetPrivateFieldValue<System.Timers.Timer?>(layout, "UIMessageQueTimer", null);
            GetPrivateMethod("OnUIMessageTimerTick").Invoke(layout, [null, null]);
        }

        [Test]
        public async Task MissingUiLogResultAndCurrentRoleFailureAreHandled()
        {
            await using MainLayoutFixture fixture = new();
            fixture.ApiConnection.ReturnNullUiLogIds = true;
            fixture.ApiConnection.ThrowOnGetActRole = true;

            Assert.That(GetPrivateMethod("GetCurrentRole").Invoke(fixture.Layout.Instance, null), Is.EqualTo(""));
            await Assert.DoesNotThrowAsync(async () => await fixture.Layout.Instance.AddUiLogEntry(1, "cause", "description"));
        }

        [Test]
        public async Task UnknownRouteAndExecutionModeUpdateKeepLayoutUsable()
        {
            await using MainLayoutFixture fixture = new();
            Assert.That(GetAmbientRolesForRoute(fixture.Layout.Instance, "http://localhost/unknown"), Is.Empty);
            GetPrivateMethod("OnExecutionModeChanged").Invoke(fixture.Layout.Instance, [null, Roles.Reporter]);
            Assert.That(fixture.ApiConnection.ResolveAmbientRoles(), Is.Not.Null);
        }

        private sealed class MainLayoutFixture : IAsyncDisposable
        {
            private readonly BunitContext context = new();
            private readonly MockProtectedSessionStorage sessionStorage = new();

            public MainLayoutTestApiConnection ApiConnection { get; } = new();
            public SimulatedUserConfig UserConfig { get; }
            public EventMediator EventMediator { get; } = new();
            public MainLayoutTokenRefreshCoordinatorStub TokenRefreshCoordinator { get; } = new();
            public NavigationManager NavigationManager { get; }
            public IRenderedComponent<MainLayout> Layout { get; }
            public AiChatTestSession ChatSession { get; } = new(ScriptedChatClient.Returning(ScriptedChatClient.Text("answer")));

            public MainLayoutFixture(int maxMessages = 3, IEnumerable<string>? roles = null, string initialUri = "http://localhost/",
                AuthenticationStateProvider? authenticationStateProvider = null)
            {
                List<string> userRoles = roles?.ToList() ?? [Roles.Reporter];
                context.JSInterop.Mode = JSRuntimeMode.Loose;
                context.Services.AddAuthorizationCore();
                context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
                context.Services.AddSingleton<GlobalConfig>(new SimulatedGlobalConfig());
                UserConfig = new SimulatedUserConfig
                {
                    MessageViewTime = 30,
                    MaxMessages = maxMessages,
                    AvailableModules = "[]"
                };
                UserConfig.User.DbId = 7;
                UserConfig.User.Name = "tester";
                UserConfig.User.Dn = "uid=tester,ou=people,dc=example,dc=com";
                UserConfig.User.Roles = userRoles;
                context.Services.AddSingleton<UserConfig>(UserConfig);
                context.Services.AddSingleton<ApiConnection>(ApiConnection);
                MockMiddlewareClient middlewareClient = new();
                context.Services.AddSingleton<MiddlewareClient>(middlewareClient);
                context.Services.AddSingleton<ISessionStorage>(sessionStorage);
                context.Services.AddSingleton(new TokenService(middlewareClient, sessionStorage));
                context.Services.AddSingleton<IEventMediator>(EventMediator);
                context.Services.AddSingleton<ITokenRefreshCoordinator>(TokenRefreshCoordinator);
                context.Services.AddSingleton(new KeyboardInputService());
                context.Services.AddSingleton((ProtectedSessionStorage)RuntimeHelpers.GetUninitializedObject(typeof(ProtectedSessionStorage)));
                context.Services.AddSingleton<AuthenticationStateProvider>(authenticationStateProvider ?? new MainLayoutAuthStateProvider(UserConfig.User.Name, UserConfig.User.Dn, userRoles));
                context.Services.AddSingleton(new DomEventService());
                context.Services.AddSingleton(ChatSession.Session);

                var authProvider = context.Services.GetRequiredService<AuthenticationStateProvider>();
                authProvider.GetAuthenticationStateAsync();

                NavigationManager = context.Services.GetRequiredService<BunitNavigationManager>();
                NavigationManager.NavigateTo(initialUri);

                Layout = context.Render<CascadingAuthenticationState>(parameters => parameters.AddChildContent<MainLayout>())
                    .FindComponent<MainLayout>();
            }

            public async ValueTask DisposeAsync()
            {
                await context.DisposeAsync();
                ChatSession.Dispose();
            }
        }

        private sealed class MainLayoutAuthStateProvider : AuthenticationStateProvider
        {
            private readonly ClaimsPrincipal principal;

            public MainLayoutAuthStateProvider(string username, string userDn, IEnumerable<string> roles)
            {
                List<Claim> claims =
                [
                    new(ClaimTypes.Name, username),
                    new("x-hasura-uuid", userDn)
                ];
                claims.AddRange(roles.Select(role => new Claim(ClaimTypes.Role, role)));
                principal = new(new ClaimsIdentity(claims, "Test"));
            }

            public override Task<AuthenticationState> GetAuthenticationStateAsync()
            {
                return Task.FromResult(new AuthenticationState(principal));
            }

        }

        private sealed class MainLayoutTokenRefreshCoordinatorStub : ITokenRefreshCoordinator
        {
            public int StartCallCount { get; private set; }
            public int StopCallCount { get; private set; }

            public Task StartAsync()
            {
                StartCallCount++;
                return Task.CompletedTask;
            }

            public Task StopAsync()
            {
                StopCallCount++;
                return Task.CompletedTask;
            }

            public void Dispose()
            {
                StopCallCount++;
            }

            public ValueTask DisposeAsync()
            {
                return new ValueTask(StopAsync());
            }
        }

        private sealed class DelayedMainLayoutAuthStateProvider : AuthenticationStateProvider
        {
            private readonly AuthenticationState authenticatedState;
            private readonly TaskCompletionSource<AuthenticationState> initialState = new(TaskCreationOptions.RunContinuationsAsynchronously);

            public DelayedMainLayoutAuthStateProvider(string username, string userDn, IEnumerable<string> roles)
            {
                List<Claim> claims =
                [
                    new(ClaimTypes.Name, username),
                    new("x-hasura-uuid", userDn)
                ];
                claims.AddRange(roles.Select(role => new Claim(ClaimTypes.Role, role)));
                authenticatedState = new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity(claims, "Test")));
            }

            public override Task<AuthenticationState> GetAuthenticationStateAsync()
            {
                return initialState.Task;
            }

            public void PublishAuthenticatedState()
            {
                initialState.TrySetResult(authenticatedState);
                NotifyAuthenticationStateChanged(Task.FromResult(authenticatedState));
            }
        }
    }

    internal sealed record UiLogEntry(int Severity, string Cause, string Description);

    internal sealed class MainLayoutTestApiConnection : SimulatedApiConnection
    {
        public List<UiLogEntry> UiLogs { get; } = [];
        public List<(string Title, string Message)> Alerts { get; } = [];
        public List<ClaimsPrincipal> AmbientRoleProviderRegistrations { get; } = [];
        public ClaimsPrincipal? LastAmbientUser { get; private set; }
        private Func<List<string>>? ambientRoleProvider;
        public bool ThrowOnUiLog { get; set; }
        public bool ReturnNullUiLogIds { get; set; }
        public bool ThrowOnGetActRole { get; set; }

        public override string GetActRole()
        {
            if (ThrowOnGetActRole)
                throw new InvalidOperationException("role unavailable");
            return base.GetActRole();
        }

        public override GraphQlApiSubscription<SubscriptionResponseType> GetSubscription<SubscriptionResponseType>(Action<Exception> exceptionHandler, GraphQlApiSubscription<SubscriptionResponseType>.SubscriptionUpdate subscriptionUpdateHandler, string subscription, object? variables = null, string? operationName = null)
        {
            return null!;
        }

        public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
        {
            if (typeof(QueryResponseType) == typeof(ReturnIdWrapper) && query == MonitorQueries.addUiLogEntry)
            {
                if (ThrowOnUiLog)
                {
                    throw new InvalidOperationException("UI log failed");
                }

                UiLogs.Add(new UiLogEntry(
                    Convert.ToInt32(GetVariableValue(variables, "severity")),
                    Convert.ToString(GetVariableValue(variables, "suspectedCause")) ?? "",
                    Convert.ToString(GetVariableValue(variables, "description")) ?? ""));
                return Task.FromResult((QueryResponseType)(object)new ReturnIdWrapper
                {
                    ReturnIds = ReturnNullUiLogIds ? null : [new ReturnId { NewIdLong = 1 }]
                });
            }

            if (typeof(QueryResponseType) == typeof(List<Alert>) && query == MonitorQueries.getOpenAlerts)
            {
                return Task.FromResult((QueryResponseType)(object)new List<Alert>());
            }

            if (typeof(QueryResponseType) == typeof(ReturnIdWrapper) && query == MonitorQueries.addAlert)
            {
                object? title = GetVariableValue(variables, "title");
                object? message = GetVariableValue(variables, "description");
                Alerts.Add((Convert.ToString(title) ?? "", Convert.ToString(message) ?? ""));
                return Task.FromResult((QueryResponseType)(object)new ReturnIdWrapper { ReturnIds = [new ReturnId { NewIdLong = 99 }] });
            }

            if (typeof(QueryResponseType) == typeof(ReturnId))
            {
                object? title = GetVariableValue(variables, "title");
                object? message = GetVariableValue(variables, "description");
                Alerts.Add((Convert.ToString(title) ?? "", Convert.ToString(message) ?? ""));
                return Task.FromResult((QueryResponseType)(object)new ReturnId { NewIdLong = 1 });
            }

            throw new NotImplementedException($"Unhandled query response type {typeof(QueryResponseType).Name}");
        }

        public override void SetAmbientRoleProvider(ClaimsPrincipal user, Func<List<string>> targetRoleListProvider)
        {
            LastAmbientUser = user;
            ambientRoleProvider = targetRoleListProvider;
            AmbientRoleProviderRegistrations.Add(user);
        }

        /// <summary>
        /// Resolves the accepted roles the way a request would: from the registered provider at the time of the call.
        /// </summary>
        public List<string> ResolveAmbientRoles()
        {
            return ambientRoleProvider?.Invoke() ?? [];
        }

        /// <summary>
        /// Resolves the first accepted role the last registered user holds, as the ambient role of a request.
        /// </summary>
        public string ResolveAmbientRoleSelection()
        {
            ClaimsPrincipal? user = LastAmbientUser;
            if (user == null)
            {
                return "";
            }
            return ResolveAmbientRoles().FirstOrDefault(role => user.Claims.Any(claim => claim.Value.Equals(role, StringComparison.OrdinalIgnoreCase))) ?? "";
        }

        public void WaitForLogCount(int expectedCount)
        {
            Assert.That(() => UiLogs.Count, Is.EqualTo(expectedCount).After(2000, 25));
        }

        private static object? GetVariableValue(object? variables, string propertyName)
        {
            return variables?.GetType().GetProperty(propertyName)?.GetValue(variables);
        }
    }
}
