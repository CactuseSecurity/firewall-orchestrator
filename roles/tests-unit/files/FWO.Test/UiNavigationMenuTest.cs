using Bunit;
using Bunit.TestDoubles;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Config.Api.Data;
using FWO.Data.Ai;
using FWO.Data.Workflow;
using FWO.Services.Workflow;
using FWO.Ui.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using System.Security.Claims;
using System.Text.Json;
using System.Reflection;
using Microsoft.AspNetCore.Components;

namespace FWO.Test
{
    [TestFixture]
    [FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
    internal class UiNavigationMenuTest
    {
        private static readonly List<string> kAdminRoles = [Roles.Admin];

        [Test]
        public void NavigationMenu_IgnoresDisposedServicesDuringInitialization()
        {
            using BunitContext context = new();
            UserConfig userConfig = new();
            userConfig.User.Roles = [Roles.Requester];
            userConfig.Dispose();

            context.Services.AddAuthorizationCore();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<GlobalConfig>(new SimulatedGlobalConfig());
            context.Services.AddSingleton<UserConfig>(userConfig);
            context.Services.AddSingleton<ApiConnection>(new DisposedNavigationApiConnection());
            context.Services.AddSingleton<AuthenticationStateProvider>(new NavigationMenuAuthStateProvider([Roles.Requester]));

            Assert.DoesNotThrow(() => RenderMenu(context));
        }

        [Test]
        public async Task NavigationMenu_UsesApproverRoleForWorkflowInitializationAndShowsRelevantLinks()
        {
            await using BunitContext context = CreateContext([Roles.Modeller, Roles.Approver, Roles.Planner], approvalActive: true, planningActive: true,
                out NavigationMenuTestApiConnection apiConnection, out SimulatedUserConfig userConfig);

            IRenderedComponent<NavigationMenu> menu = RenderMenu(context);

            menu.WaitForAssertion(() =>
            {
                Assert.That(apiConnection.LastTargetRoles, Is.EqualTo(new[]
                {
                    Roles.Requester, Roles.Approver, Roles.Planner, Roles.Implementer, Roles.Reviewer,
                    Roles.Admin, Roles.Auditor
                }));
                Assert.That(apiConnection.QueryRoles, Is.EqualTo(new[] { Roles.Approver, Roles.Approver }));
                Assert.That(menu.Markup, Does.Contain("networkmodelling"));
                Assert.That(menu.Markup, Does.Contain("/request/approvals"));
                Assert.That(menu.Markup, Does.Contain("/monitoring"));
                Assert.That(userConfig.User.Name.ToUpperInvariant(), Is.EqualTo("APPROVERPLANNER"));
            });
        }

        [Test]
        public async Task NavigationMenu_UsesPlannerRoleWhenApprovalPhaseIsInactive()
        {
            await using BunitContext context = CreateContext([Roles.Modeller, Roles.Approver, Roles.Planner], approvalActive: false, planningActive: true,
                out NavigationMenuTestApiConnection apiConnection, out _);

            IRenderedComponent<NavigationMenu> menu = RenderMenu(context);

            menu.WaitForAssertion(() =>
            {
                Assert.That(apiConnection.QueryRoles, Is.EqualTo(new[] { Roles.Approver, Roles.Approver }));
                Assert.That(menu.Markup, Does.Contain("/request/plannings"));
                Assert.That(menu.Markup, Does.Contain("networkmodelling"));
            });
        }

        [TestCase("/report/archives", "/report/generation")]
        [TestCase("/request/tickets", "/request/ticketsoverview")]
        [TestCase("/certification/42", "/certification")]
        [TestCase("/networkmodelling/42", "/networkmodelling")]
        [TestCase("/network_analysis/results", "/network_analysis")]
        [TestCase("/compliance/checks", "/compliance/policies")]
        [TestCase("/monitoring/main", "/monitoring")]
        [TestCase("/settings/general", "/settings")]
        [TestCase("/settings/user", "/settings/user")]
        public async Task NavigationMenu_HighlightsOnlyCurrentSection(string currentPath, string expectedHref)
        {
            await using BunitContext context = CreateContext(kAdminRoles, approvalActive: true, planningActive: true,
                out _, out _);
            BunitNavigationManager navigationManager = context.Services.GetRequiredService<BunitNavigationManager>();
            navigationManager.NavigateTo(currentPath);

            IRenderedComponent<NavigationMenu> menu = RenderMenu(context);

            menu.WaitForAssertion(() =>
            {
                var activeLinks = menu.FindAll("a.active");
                Assert.That(activeLinks, Has.Count.EqualTo(1));
                Assert.That(activeLinks[0].GetAttribute("href"), Is.EqualTo(expectedHref));
            });
        }

        [TestCase(true, AiProvider.OpenAi, 1)]
        [TestCase(true, AiProvider.None, 0)]
        [TestCase(false, AiProvider.OpenAi, 0)]
        public async Task NavigationMenu_ShowsTheAiChatButtonOnlyIfTheChatIsOffered(bool chatEnabled, AiProvider provider, int expectedButtons)
        {
            await using BunitContext context = CreateContext(kAdminRoles, approvalActive: false, planningActive: false,
                out NavigationMenuTestApiConnection _, out SimulatedUserConfig userConfig);
            userConfig.AiChatEnabled = chatEnabled;
            userConfig.AiProvider = provider;
            using AiChatTestSession chat = new(ScriptedChatClient.Returning(ScriptedChatClient.Text("answer")));
            context.Services.AddSingleton(chat.Session);

            IRenderedComponent<NavigationMenu> menu = RenderMenu(context);

            menu.WaitForAssertion(() =>
            {
                Assert.That(menu.Markup, Does.Contain("/settings"));
                Assert.That(menu.FindAll("button.ai-chat-toggle"), Has.Count.EqualTo(expectedButtons));
            });
        }

        [TestCase("report/generation", "report")]
        [TestCase("/report/generation", "report")]
        [TestCase("/report/generation/", "report")]
        public void GetSectionPath_NormalizesRouteSlashes(string pagePath, string expectedSection)
        {
            Assert.That(NavigationMenu.GetSectionPath(pagePath), Is.EqualTo(expectedSection));
        }

        [Test]
        public async Task NavigationMenu_LogoAlertAndCollapseButtonUpdateTheVisibleMenu()
        {
            await using BunitContext context = CreateContext(kAdminRoles, true, true, out _, out _);
            SimulatedGlobalConfig globalConfig = (SimulatedGlobalConfig)context.Services.GetRequiredService<GlobalConfig>();
            globalConfig.UseCustomLogo = true;
            globalConfig.CustomLogoData = "logo-data";
            IRenderedComponent<NavigationMenu> menu = context.Render<CascadingAuthenticationState>(parameters => parameters
                .AddChildContent<NavigationMenu>(child => child
                    .Add(p => p.ShowAlert, true)
                    .Add(p => p.ShowAlertChanged, _ => { })))
                .FindComponent<NavigationMenu>();
            menu.WaitForElement("img[src^='data:image/png;base64']");

            Assert.That(menu.Find("a[href='/monitoring/main']").QuerySelector($"span.{Icons.Alarm.Split(' ')[0]}"), Is.Not.Null);
            Assert.That(menu.Find("div.navbar-collapse").ClassList, Does.Contain("collapse"));
            menu.Find("button.navbar-toggler").Click();
            Assert.That(menu.Find("div.navbar-collapse").ClassList, Does.Not.Contain("collapse"));
        }

        [Test]
        public async Task NavigationMenu_ExecutionModeSelectsTheFirstAvailableWorkflowPage()
        {
            await using BunitContext context = CreateContext(
                [Roles.Admin, Roles.Requester, Roles.Approver, Roles.Planner, Roles.Implementer, Roles.Reviewer],
                true, true, out NavigationMenuTestApiConnection apiConnection, out SimulatedUserConfig userConfig);
            IRenderedComponent<NavigationMenu> menu = RenderMenu(context);

            userConfig.SetExecutionMode(Roles.Admin);
            apiConnection.RaiseExecutionModeChanged(Roles.Admin);
            menu.WaitForAssertion(() => Assert.That(GetFirstWorkflowPage(menu), Is.EqualTo("/request/ticketsoverview")));

            userConfig.SetExecutionMode(GlobalConst.kUserRolesSelection);
            apiConnection.RaiseExecutionModeChanged(GlobalConst.kUserRolesSelection);
            menu.WaitForAssertion(() => Assert.That(GetFirstWorkflowPage(menu), Is.EqualTo("/request/tickets")));
        }

        [Test]
        public async Task NavigationMenu_AdminAndModeller_LinksToTheTicketOverviewAfterSwitchingToAdmin()
        {
            await using BunitContext context = CreateContext([Roles.Admin, Roles.Modeller], true, true,
                out NavigationMenuTestApiConnection apiConnection, out SimulatedUserConfig userConfig);
            userConfig.SetExecutionMode(GlobalConst.kUserRolesSelection);
            IRenderedComponent<NavigationMenu> menu = RenderMenu(context);
            menu.WaitForElement("a[href='/networkmodelling']");

            Assert.Multiple(() =>
            {
                // the modeller role has no workflow role, so no state matrix is loaded and no workflow link is shown
                Assert.That(apiConnection.QueryRoles, Is.Empty);
                Assert.That(GetFirstWorkflowPage(menu), Is.Empty);
                Assert.That(menu.FindAll("a[href='/request/ticketsoverview']"), Is.Empty);
                Assert.That(menu.FindAll("a").Select(link => link.GetAttribute("href")), Has.None.Null.And.None.Empty);
            });

            userConfig.SetExecutionMode(Roles.Admin);
            apiConnection.RaiseExecutionModeChanged(Roles.Admin);
            menu.WaitForAssertion(() =>
            {
                Assert.That(GetFirstWorkflowPage(menu), Is.EqualTo("/request/ticketsoverview"));
                Assert.That(menu.FindAll("a[href='/request/ticketsoverview']"), Has.Count.EqualTo(1));
            });
            int stateMatrixQueries = apiConnection.QueryRoles.Count;

            userConfig.SetExecutionMode(GlobalConst.kUserRolesSelection);
            apiConnection.RaiseExecutionModeChanged(GlobalConst.kUserRolesSelection);
            menu.WaitForAssertion(() => Assert.That(GetFirstWorkflowPage(menu), Is.Empty));
            userConfig.SetExecutionMode(Roles.Admin);
            apiConnection.RaiseExecutionModeChanged(Roles.Admin);
            menu.WaitForAssertion(() => Assert.That(GetFirstWorkflowPage(menu), Is.EqualTo("/request/ticketsoverview")));

            Assert.Multiple(() =>
            {
                Assert.That(stateMatrixQueries, Is.GreaterThan(0));
                // the state matrix is loaded only once
                Assert.That(apiConnection.QueryRoles, Has.Count.EqualTo(stateMatrixQueries));
            });
        }

        [Test]
        public async Task NavigationMenu_WithoutActiveWorkflowPhase_ShowsNoWorkflowLink()
        {
            await using BunitContext context = CreateContext([Roles.Approver], approvalActive: false, planningActive: false,
                out NavigationMenuTestApiConnection apiConnection, out _);
            IRenderedComponent<NavigationMenu> menu = RenderMenu(context);
            menu.WaitForAssertion(() => Assert.That(apiConnection.QueryRoles, Has.Count.EqualTo(2)));
            menu.WaitForElement("nav#navbar");

            Assert.Multiple(() =>
            {
                Assert.That(GetFirstWorkflowPage(menu), Is.Empty);
                Assert.That(menu.FindAll("a").Select(link => link.GetAttribute("href")), Has.None.Null.And.None.Empty);
            });
        }

        [Test]
        public async Task NavigationMenu_ModeChangeWhileTheStateMatrixLoads_LoadsItOnceWithoutError()
        {
            await using BunitContext context = CreateContext([Roles.Admin, Roles.Modeller], true, true,
                out NavigationMenuTestApiConnection apiConnection, out SimulatedUserConfig userConfig);
            userConfig.SetExecutionMode(GlobalConst.kUserRolesSelection);
            List<string> messages = [];
            Action<Exception?, string, string, bool> display = (_, title, _, isError) =>
            {
                if (isError)
                    messages.Add(title);
            };
            IRenderedComponent<NavigationMenu> menu = context.Render<CascadingAuthenticationState>(parameters => parameters
                .AddChildContent<CascadingValue<Action<Exception?, string, string, bool>>>(child => child
                    .Add(p => p.Value, display)
                    .AddChildContent<NavigationMenu>()))
                .FindComponent<NavigationMenu>();
            menu.WaitForElement("nav#navbar");
            TaskCompletionSource statesGate = new();
            apiConnection.StatesGate = statesGate;

            // the first switch to admin starts loading the state matrix; switching away and back while it loads must not start a second load
            foreach (string mode in new[] { Roles.Admin, GlobalConst.kUserRolesSelection, Roles.Admin })
            {
                userConfig.SetExecutionMode(mode);
                apiConnection.RaiseExecutionModeChanged(mode);
            }
            await menu.InvokeAsync(statesGate.SetResult);

            menu.WaitForAssertion(() => Assert.That(GetFirstWorkflowPage(menu), Is.EqualTo("/request/ticketsoverview")));
            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.StatesQueries, Is.EqualTo(1));
                Assert.That(messages, Is.Empty);
                Assert.That(GetStateMatrix(menu).PhaseActive, Is.Not.Empty);
            });
        }

        [Test]
        public async Task NavigationMenu_StateMatrixFailureOnExecutionModeChange_IsReported()
        {
            await using BunitContext context = CreateContext([Roles.Admin, Roles.Modeller], true, true,
                out NavigationMenuTestApiConnection apiConnection, out SimulatedUserConfig userConfig);
            userConfig.SetExecutionMode(GlobalConst.kUserRolesSelection);
            List<string> messages = [];
            Action<Exception?, string, string, bool> display = (_, title, _, isError) =>
            {
                if (isError)
                    messages.Add(title);
            };
            IRenderedComponent<NavigationMenu> menu = context.Render<CascadingAuthenticationState>(parameters => parameters
                .AddChildContent<CascadingValue<Action<Exception?, string, string, bool>>>(child => child
                    .Add(p => p.Value, display)
                    .AddChildContent<NavigationMenu>()))
                .FindComponent<NavigationMenu>();
            menu.WaitForElement("nav#navbar");

            apiConnection.FailQueries = true;
            userConfig.SetExecutionMode(Roles.Admin);
            apiConnection.RaiseExecutionModeChanged(Roles.Admin);

            // the overview of admins needs no state matrix, so the link is still offered
            menu.WaitForAssertion(() => Assert.That(GetFirstWorkflowPage(menu), Is.EqualTo("/request/ticketsoverview")));
            Assert.That(messages, Has.Count.EqualTo(1));

            // the failed load is tried again at the next mode change
            apiConnection.FailQueries = false;
            foreach (string mode in new[] { GlobalConst.kUserRolesSelection, Roles.Admin })
            {
                userConfig.SetExecutionMode(mode);
                apiConnection.RaiseExecutionModeChanged(mode);
            }
            menu.WaitForAssertion(() => Assert.That(GetStateMatrix(menu).PhaseActive, Is.Not.Empty));
            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.StatesQueries, Is.EqualTo(1));
                Assert.That(messages, Has.Count.EqualTo(1));
            });
        }

        [TestCase(Roles.Approver, "/request/approvals")]
        [TestCase(Roles.Planner, "/request/plannings")]
        [TestCase(Roles.Implementer, "/request/implementations")]
        [TestCase(Roles.Reviewer, "/request/reviews")]
        public async Task NavigationMenu_ChoosesTheFirstActivePhaseForEachRole(string role, string expectedPage)
        {
            await using BunitContext context = CreateContext([role], true, true,
                out NavigationMenuTestApiConnection apiConnection, out _);
            IRenderedComponent<NavigationMenu> menu = RenderMenu(context);
            menu.WaitForAssertion(() => Assert.That(apiConnection.QueryRoles, Has.Count.EqualTo(2)));

            StateMatrix matrix = GetStateMatrix(menu);
            matrix.PhaseActive[WorkflowPhases.implementation] = true;
            matrix.PhaseActive[WorkflowPhases.review] = true;
            apiConnection.RaiseExecutionModeChanged(GlobalConst.kUserRolesSelection);
            menu.WaitForAssertion(() => Assert.That(GetFirstWorkflowPage(menu), Is.EqualTo(expectedPage)));
        }

        [Test]
        public async Task NavigationMenu_ConfigChangeFiltersModulesAndDisposalStopsUpdates()
        {
            await using BunitContext context = CreateContext(kAdminRoles, true, true,
                out NavigationMenuTestApiConnection apiConnection, out SimulatedUserConfig userConfig);
            IRenderedComponent<NavigationMenu> menu = RenderMenu(context);
            menu.WaitForElement("a[href='/report/generation']");

            userConfig.AvailableModules = JsonSerializer.Serialize(new[] { FWO.Basics.Module.Report });
            userConfig.SetExecutionMode(Roles.Admin);
            menu.WaitForAssertion(() =>
            {
                Assert.That(menu.FindAll("a[href='/report/generation']"), Has.Count.EqualTo(1));
                Assert.That(menu.FindAll("a[href='/request/ticketsoverview']"), Is.Empty);
            });

            string markupBeforeDispose = menu.Markup;
            string workflowPageBeforeDispose = GetFirstWorkflowPage(menu);
            FieldInfo displayedMode = typeof(NavigationMenu).GetField("displayedExecutionMode", BindingFlags.NonPublic | BindingFlags.Instance)!;
            PropertyInfo modules = typeof(NavigationMenu).GetProperty("availableModules", BindingFlags.NonPublic | BindingFlags.Instance)!;
            Assert.That(displayedMode.GetValue(menu.Instance), Is.EqualTo(Roles.Admin));
            menu.Instance.Dispose();
            userConfig.AvailableModules = JsonSerializer.Serialize(new[] { FWO.Basics.Module.Modelling });
            userConfig.SetExecutionMode(Roles.Requester);
            apiConnection.RaiseExecutionModeChanged(Roles.Requester);

            Assert.Multiple(() =>
            {
                Assert.That(menu.Markup, Is.EqualTo(markupBeforeDispose));
                Assert.That(GetFirstWorkflowPage(menu), Is.EqualTo(workflowPageBeforeDispose));
                Assert.That(displayedMode.GetValue(menu.Instance), Is.EqualTo(Roles.Admin));
                Assert.That(modules.GetValue(menu.Instance), Is.EqualTo(new[] { FWO.Basics.Module.Report }));
            });
        }

        [Test]
        public async Task NavigationMenu_InvalidModuleConfigurationReportsInitializationError()
        {
            await using BunitContext context = CreateContext(kAdminRoles, true, true, out _, out SimulatedUserConfig userConfig);
            userConfig.AvailableModules = "invalid-json";
            List<string> messages = [];
            Action<Exception?, string, string, bool> display = (_, title, _, isError) =>
            {
                if (isError)
                    messages.Add(title);
            };

            IRenderedComponent<NavigationMenu> menu = context.Render<CascadingAuthenticationState>(parameters => parameters
                .AddChildContent<CascadingValue<Action<Exception?, string, string, bool>>>(child => child
                    .Add(p => p.Value, display)
                    .AddChildContent<NavigationMenu>()))
                .FindComponent<NavigationMenu>();

            menu.WaitForAssertion(() => Assert.That(messages, Has.Count.EqualTo(1)));
            Assert.That(menu.Markup, Does.Contain("monitoring"));
        }

        [Test]
        public async Task NavigationMenu_DisposedHandlersAndTranslationFallbackAreSafe()
        {
            ThrowingNavigationUserConfig configuredUserConfig = new();
            await using BunitContext context = CreateContext(kAdminRoles, true, true,
                out _, out SimulatedUserConfig userConfig, configuredUserConfig);
            IRenderedComponent<NavigationMenu> menu = RenderMenu(context);
            menu.WaitForElement("nav#navbar");
            MethodInfo text = typeof(NavigationMenu).GetMethod("GetTextOrDefault", BindingFlags.NonPublic | BindingFlags.Instance)!;
            MethodInfo change = typeof(NavigationMenu).GetMethod("OnChange", BindingFlags.NonPublic | BindingFlags.Instance)!;
            MethodInfo executionMode = typeof(NavigationMenu).GetMethod("OnExecutionModeChanged", BindingFlags.NonPublic | BindingFlags.Instance)!;
            Assert.That(text.Invoke(menu.Instance, ["init_environment"]), Is.Not.Null);

            menu.Instance.Dispose();
            change.Invoke(menu.Instance, [userConfig, Array.Empty<ConfigItem>()]);
            executionMode.Invoke(menu.Instance, [null, Roles.Admin]);
            configuredUserConfig.ThrowTranslations = true;
            Assert.That(text.Invoke(menu.Instance, ["init_environment"]), Is.EqualTo("init_environment"));
        }

        private sealed class ThrowingNavigationUserConfig : SimulatedUserConfig
        {
            public bool ThrowTranslations { get; set; }

            public override string GetText(string key)
            {
                ObjectDisposedException.ThrowIf(ThrowTranslations, this);
                return base.GetText(key);
            }
        }

        private static string GetFirstWorkflowPage(IRenderedComponent<NavigationMenu> menu)
        {
            return (string)(typeof(NavigationMenu).GetField("firstWorkflowPage", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingFieldException(nameof(NavigationMenu), "firstWorkflowPage")).GetValue(menu.Instance)!;
        }

        private static StateMatrix GetStateMatrix(IRenderedComponent<NavigationMenu> menu)
        {
            return (StateMatrix)(typeof(NavigationMenu).GetField("stateMatrix", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingFieldException(nameof(NavigationMenu), "stateMatrix")).GetValue(menu.Instance)!;
        }

        private static BunitContext CreateContext(IEnumerable<string> roles, bool approvalActive, bool planningActive,
            out NavigationMenuTestApiConnection apiConnection, out SimulatedUserConfig userConfig,
            SimulatedUserConfig? configuredUserConfig = null)
        {
            BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<GlobalConfig>(new SimulatedGlobalConfig());

            apiConnection = new NavigationMenuTestApiConnection(approvalActive, planningActive);
            userConfig = configuredUserConfig ?? new SimulatedUserConfig();
            userConfig.User.Name = "approverplanner";
            userConfig.User.Roles = roles.ToList();

            context.Services.AddSingleton<ApiConnection>(apiConnection);
            context.Services.AddSingleton<UserConfig>(userConfig);
            context.Services.AddSingleton<AuthenticationStateProvider>(new NavigationMenuAuthStateProvider(roles));
            return context;
        }

        private static IRenderedComponent<NavigationMenu> RenderMenu(BunitContext context)
        {
            return context.Render<CascadingAuthenticationState>(parameters => parameters
                    .AddChildContent<NavigationMenu>())
                .FindComponent<NavigationMenu>();
        }

        private static string CreateWorkflowConfigJson(bool approvalActive, bool planningActive)
        {
            Dictionary<string, object?> CreatePhase(bool active) => new()
            {
                ["matrix"] = new Dictionary<string, object>(),
                ["derived_states"] = new Dictionary<string, object>(),
                ["lowest_input_state"] = 1,
                ["lowest_start_state"] = 2,
                ["lowest_end_state"] = 3,
                ["active"] = active
            };

            object config = new
            {
                config_value = new Dictionary<string, object?>
                {
                    ["request"] = CreatePhase(true),
                    ["approval"] = CreatePhase(approvalActive),
                    ["planning"] = CreatePhase(planningActive),
                    ["verification"] = CreatePhase(false),
                    ["implementation"] = CreatePhase(false),
                    ["review"] = CreatePhase(false),
                    ["recertification"] = CreatePhase(false)
                }
            };

            return JsonSerializer.Serialize(config);
        }

        private sealed class NavigationMenuAuthStateProvider(IEnumerable<string> roles) : AuthenticationStateProvider
        {
            private readonly ClaimsPrincipal principal = new(new ClaimsIdentity(
                roles.Select(role => new Claim(ClaimTypes.Role, role)),
                authenticationType: "Test",
                nameType: ClaimTypes.Name,
                roleType: ClaimTypes.Role));

            public override Task<AuthenticationState> GetAuthenticationStateAsync()
            {
                return Task.FromResult(new AuthenticationState(principal));
            }
        }

        private sealed class DisposedNavigationApiConnection : SimulatedApiConnection
        {
            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                throw new ObjectDisposedException(nameof(DisposedNavigationApiConnection));
            }
        }

        private sealed class NavigationMenuTestApiConnection : SimulatedApiConnection
        {
            private readonly Stack<string> previousRoles = new();
            private readonly bool approvalActive;
            private readonly bool planningActive;

            public string ActiveRole { get; private set; } = "";
            public List<string> LastTargetRoles { get; private set; } = [];
            public List<string> QueryRoles { get; } = [];

            public void RaiseExecutionModeChanged(string role)
            {
                InvokeOnExecutionModeChanged(this, role);
            }

            public NavigationMenuTestApiConnection(bool approvalActive, bool planningActive)
            {
                this.approvalActive = approvalActive;
                this.planningActive = planningActive;
            }

            public override void SetBestRole(ClaimsPrincipal user, List<string> targetRoleList)
            {
                LastTargetRoles = [.. targetRoleList];
                string selectedRole = targetRoleList.First(role => user.IsInRole(role));
                SetRole(selectedRole);
            }

            public override void SetRole(string role)
            {
                previousRoles.Push(ActiveRole);
                ActiveRole = role;
            }

            public override void SwitchBack()
            {
                ActiveRole = previousRoles.TryPop(out string? previousRole) ? previousRole : "";
            }

            public bool FailQueries { get; set; }

            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                if (FailQueries)
                {
                    throw new InvalidOperationException("api not available");
                }
                if (query == ConfigQueries.getConfigItemByKey && typeof(QueryResponseType) == typeof(List<ConfigItem>))
                {
                    QueryRoles.Add(ActiveRole);
                    return Task.FromResult((QueryResponseType)(object)new List<ConfigItem>
                    {
                        new() { Value = CreateWorkflowConfigJson(approvalActive, planningActive) }
                    });
                }

                if (query == RequestQueries.getActiveStateMatrixConfiguration && typeof(QueryResponseType) == typeof(List<WorkflowConfiguration>))
                {
                    QueryRoles.Add(ActiveRole);
                    return Task.FromResult((QueryResponseType)(object)StateMatrixConfigurationTestHelper.FromLegacyJson(CreateWorkflowConfigJson(approvalActive, planningActive)));
                }

                if (query == RequestQueries.getStates && typeof(QueryResponseType) == typeof(List<WfState>))
                {
                    QueryRoles.Add(ActiveRole);
                    StatesQueries++;
                    List<WfState> states = [];
                    return StatesGate == null ? Task.FromResult((QueryResponseType)(object)states) : AfterGate<QueryResponseType>(StatesGate.Task, states);
                }

                throw new NotImplementedException($"Unhandled query {query} for {typeof(QueryResponseType).Name}");
            }

            /// <summary>Holds back the answers to the state queries until it is completed, if set.</summary>
            public TaskCompletionSource? StatesGate { get; set; }

            public int StatesQueries { get; private set; }

            private static async Task<T> AfterGate<T>(Task gate, object result)
            {
                await gate;
                return (T)result;
            }
        }
    }
}
