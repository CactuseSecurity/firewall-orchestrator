using Bunit;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Data;
using FWO.Data.Workflow;
using FWO.Middleware.Client;
using FWO.Services;
using FWO.Services.Workflow;
using FWO.Ui.Pages.Request;
using FWO.Ui.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using NUnit.Framework;
using System.Security.Claims;

namespace FWO.Test
{
    internal partial class UiRequestWorkflowTest
    {
        [TestCase(typeof(RequestPlannings))]
        [TestCase(typeof(RequestImplementations))]
        [TestCase(typeof(RequestApprovals))]
        [TestCase(typeof(RequestReviews))]
        [TestCase(typeof(RequestTickets))]
        [TestCase(typeof(RequestTicketsOverview))]
        public async Task RequestPages_InitializationFailure_DisplaysError(Type pageType)
        {
            UiRequestCoverageTest.RequestCoverageUserConfig userConfig = UiRequestCoverageTest.CreateUserConfig(Roles.Admin);
            object component = Activator.CreateInstance(pageType)!;
            List<string> messages = [];

            SetMember(component, "userConfig", userConfig);
            SetMember(component, "apiConnection", new UiRequestCoverageTest.ThrowingApiConnection());
            SetMember(component, "middlewareClient", new MiddlewareClient("http://localhost/"));
            SetMember(component, "DisplayMessageInUi", (Action<Exception?, string, string, bool>)((_, _, message, _) => messages.Add(message)));

            await UiRequestCoverageTest.InvokePrivateTask(pageType, component, "OnInitializedAsync");

            Assert.That(messages, Has.Count.EqualTo(1));
        }

        [TestCase(typeof(RequestPlannings))]
        [TestCase(typeof(RequestImplementations))]
        [TestCase(typeof(RequestApprovals))]
        [TestCase(typeof(RequestReviews))]
        [TestCase(typeof(RequestTickets))]
        [TestCase(typeof(RequestTicketsOverview))]
        public async Task RequestPages_InitializationSuccessCompletesAllSetup(Type pageType)
        {
            UiRequestCoverageTest.RequestCoverageUserConfig userConfig = UiRequestCoverageTest.CreateUserConfig(Roles.Admin);
            InitializationApiConnection apiConnection = new();
            object component = Activator.CreateInstance(pageType)!;

            userConfig.ReqPriorities = "[]";
            userConfig.ReqOwnerBased = pageType == typeof(RequestApprovals)
                || pageType == typeof(RequestImplementations)
                || pageType == typeof(RequestPlannings)
                || pageType == typeof(RequestReviews);

            SetMember(component, "userConfig", userConfig);
            SetMember(component, "apiConnection", apiConnection);
            SetMember(component, "middlewareClient", new MiddlewareClient("http://localhost/"));
            SetMember(component, "authenticationStateTask", Task.FromResult(new AuthenticationState(
                new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, Roles.Admin)], "Test")))));

            Func<GlobalStateMatrix> originalFactory = GlobalStateMatrix.Factory;
            GlobalStateMatrix.Factory = () => new InitializationGlobalStateMatrix();
            try
            {
                await UiRequestCoverageTest.InvokePrivateTask(pageType, component, "OnInitializedAsync");
            }
            finally
            {
                GlobalStateMatrix.Factory = originalFactory;
            }

            Assert.Multiple(() =>
            {
                Assert.That(GetMember<bool>(component, "InitComplete"), Is.True);
            });
        }

        [Test]
        public async Task RequestTicketsOverview_Initialization_LoadsTheStateMatricesOnce()
        {
            UiRequestCoverageTest.RequestCoverageUserConfig userConfig = UiRequestCoverageTest.CreateUserConfig(Roles.Admin);
            userConfig.ReqPriorities = "[]";
            InitializationApiConnection apiConnection = new();
            RequestTicketsOverview component = new();
            SetMember(component, "userConfig", userConfig);
            SetMember(component, "apiConnection", apiConnection);
            SetMember(component, "middlewareClient", new MiddlewareClient("http://localhost/"));
            SetMember(component, "authenticationStateTask", Task.FromResult(new AuthenticationState(
                new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, Roles.Admin)], "Test")))));

            await UiRequestCoverageTest.InvokePrivateTask(typeof(RequestTicketsOverview), component, "OnInitializedAsync");

            Assert.Multiple(() =>
            {
                Assert.That(GetMember<bool>(component, "InitComplete"), Is.True);
                Assert.That(apiConnection.ConfigurationQueries, Is.EqualTo(new[] { RequestQueries.getActiveStateMatrixConfigurationAllTaskTypes }));
                Assert.That(GetMember<WfStateIconResolver>(component, "stateIcons").Resolve(InitializationApiConnection.kStartedState), Is.EqualTo(WfStateIconType.InProgress));
            });
        }

        [TestCase(typeof(RequestPlannings))]
        [TestCase(typeof(RequestImplementations))]
        [TestCase(typeof(RequestApprovals))]
        [TestCase(typeof(RequestReviews))]
        [TestCase(typeof(RequestTickets))]
        public async Task RequestPages_HandleInvalidTicketId_DoesNothing(Type pageType)
        {
            object component = Activator.CreateInstance(pageType)!;
            SetMember(component, "userConfig", UiRequestCoverageTest.CreateUserConfig(Roles.Admin));
            SetMember(component, nameof(RequestPlannings.TicketId), "invalid");

            await Assert.DoesNotThrowAsync(() => UiRequestCoverageTest.InvokePrivateTask(pageType, component, "HandleTicketId"));
        }

        [TestCase(typeof(RequestPlannings), "StartPlanTask", typeof(WfReqTask))]
        [TestCase(typeof(RequestImplementations), "StartImplementTask", typeof(WfImplTask))]
        [TestCase(typeof(RequestApprovals), "StartApproveTask", typeof(WfReqTask))]
        [TestCase(typeof(RequestReviews), "StartReviewTask", typeof(WfImplTask))]
        public async Task RequestPages_BusyStartAction_DoesNothing(Type pageType, string methodName, Type taskType)
        {
            object component = Activator.CreateInstance(pageType)!;
            SetMember(component, "WorkInProgress", true);
            object task = Activator.CreateInstance(taskType)!;

            await Assert.DoesNotThrowAsync(() => UiRequestCoverageTest.InvokePrivateTask(pageType, component, methodName, task));
        }

        [TestCase(typeof(RequestPlannings))]
        [TestCase(typeof(RequestImplementations))]
        [TestCase(typeof(RequestApprovals))]
        [TestCase(typeof(RequestReviews))]
        [TestCase(typeof(RequestTickets))]
        public async Task RequestPages_HandleValidTicketIdWithoutDatabase_DoesNothing(Type pageType)
        {
            object component = Activator.CreateInstance(pageType)!;
            SetMember(component, "userConfig", UiRequestCoverageTest.CreateUserConfig(Roles.Admin));
            SetMember(component, nameof(RequestPlannings.TicketId), "7");
            SetMember(component, "wfHandler", new WfHandler());

            await UiRequestCoverageTest.InvokePrivateTask(pageType, component, "HandleTicketId");

            Assert.That(GetMember<string>(component, nameof(RequestPlannings.TicketId)), Is.EqualTo("7"));
        }

        [TestCase(typeof(RequestPlannings), WorkflowPhases.planning, "/request/implementations/7", "7")]
        [TestCase(typeof(RequestImplementations), WorkflowPhases.implementation, "/request/reviews/7", "7")]
        [TestCase(typeof(RequestApprovals), WorkflowPhases.approval, "/request/plannings/7", "7")]
        [TestCase(typeof(RequestReviews), WorkflowPhases.review, "/request/recertifications/7", "7")]
        [TestCase(typeof(RequestTickets), WorkflowPhases.request, "/request/approvals/7", "7")]
        [TestCase(typeof(RequestTickets), WorkflowPhases.request, "/request/approvals/7", "FWOT7")]
        [TestCase(typeof(RequestPlannings), WorkflowPhases.planning, "/request/implementations/7", "fwot7")]
        [TestCase(typeof(RequestTickets), WorkflowPhases.request, "/request/approvals/17", "17", "1")]
        [TestCase(typeof(RequestApprovals), WorkflowPhases.approval, "/request/plannings/7", "T17", "T1")]
        [TestCase(typeof(RequestApprovals), WorkflowPhases.approval, "/request/plannings/17", "17", "T1")]
        public async Task RequestPages_HandleTicketId_NavigatesToNextPhase(Type pageType, WorkflowPhases phase, string expectedUri,
            string linkedTicketId, string? ticketPrefix = null)
        {
            long expectedTicketId = long.Parse(expectedUri[(expectedUri.LastIndexOf('/') + 1)..], System.Globalization.CultureInfo.InvariantCulture);
            RequestPageTicketApiConn apiConnection = new()
            {
                Ticket = new WfTicket { Id = expectedTicketId, StateId = 12 }
            };
            WfHandler handler = CreateTicketRoutingHandler(apiConnection, phase);
            RequestPageNavigationManager navigationManager = new();
            object component = Activator.CreateInstance(pageType)!;

            UiRequestCoverageTest.RequestCoverageUserConfig userConfig = UiRequestCoverageTest.CreateUserConfig(Roles.Admin);
            if (ticketPrefix != null)
            {
                // a prefix of digits only is not used, so a plain link keeps its number
                userConfig.ReqTicketPrefix = ticketPrefix;
            }
            SetMember(component, "userConfig", userConfig);
            SetMember(component, nameof(RequestPlannings.TicketId), linkedTicketId);
            SetMember(component, "wfHandler", handler);
            SetMember(component, "NavigationManager", navigationManager);

            Func<GlobalStateMatrix> originalFactory = GlobalStateMatrix.Factory;
            GlobalStateMatrix.Factory = () => new RequestPageGlobalStateMatrix();
            try
            {
                await UiRequestCoverageTest.InvokePrivateTask(pageType, component, "HandleTicketId");
            }
            finally
            {
                GlobalStateMatrix.Factory = originalFactory;
            }

            Assert.That(navigationManager.LastUri, Is.EqualTo(expectedUri));
        }

        [TestCase(typeof(RequestImplementations), WorkflowPhases.implementation, true)]
        [TestCase(typeof(RequestImplementations), WorkflowPhases.implementation, false)]
        [TestCase(typeof(RequestReviews), WorkflowPhases.review, true)]
        [TestCase(typeof(RequestReviews), WorkflowPhases.review, false)]
        public async Task RequestPages_Select_SelectsTheTicketsAndTasksOfTheFilters(Type pageType, WorkflowPhases phase, bool ownerBased)
        {
            UiRequestCoverageTest.RequestCoverageUserConfig userConfig = UiRequestCoverageTest.CreateUserConfig(Roles.Reviewer);
            userConfig.ReqOwnerBased = ownerBased;
            WfReqTask ownTask = CreateAccessTask(11, "10.0.0.1", "10.0.0.2", 443);
            ownTask.Owners.Add(new FwoOwnerDataHelper { Owner = new FwoOwner { Id = 5 } });
            ownTask.ImplementationTasks.Add(new WfImplTask { Id = 21, ReqTaskId = ownTask.Id, DeviceId = 1 });
            WfReqTask otherTask = CreateAccessTask(12, "10.0.0.3", "10.0.0.4", 443);
            otherTask.Owners.Add(new FwoOwnerDataHelper { Owner = new FwoOwner { Id = 6 } });
            otherTask.ImplementationTasks.Add(new WfImplTask { Id = 22, ReqTaskId = otherTask.Id, DeviceId = 2 });
            WfHandler handler = CreateWorkflowHandler(phase, WfTaskType.access.ToString(), new WfTicket { Id = 7, Tasks = { ownTask } });
            handler.TicketList.Add(new WfTicket { Id = 8, Tasks = { otherTask } });
            object component = Activator.CreateInstance(pageType)!;
            SetMember(component, "userConfig", userConfig);
            SetMember(component, "wfHandler", handler);
            SetMember(component, "Owners", new List<FwoOwner> { new() { Id = 5 }, new() { Id = 6 } });

            ImplTaskFilter filter = GetMember<ImplTaskFilter>(component, "filter");
            if (ownerBased)
            {
                filter.Owner = 5;
            }
            else
            {
                filter.Gateway = 1;
            }

            await UiRequestCoverageTest.InvokePrivateTask(pageType, component, "Select");

            Assert.Multiple(() =>
            {
                Assert.That(handler.GetSelectedTickets().Select(ticket => ticket.Id), Is.EqualTo(new List<long> { 7 }));
                Assert.That(handler.AllVisibleImplTasks.Select(task => task.Id), Is.EqualTo(new List<long> { 21 }));
            });
        }

        [Test]
        public async Task RequestPlannings_StartFailure_ResetsWorkInProgress()
        {
            await AssertStartActionFailure<RequestPlannings>("StartPlanTask", new WfReqTask(), Roles.Planner);
        }

        [Test]
        public async Task RequestApprovals_StartFailure_ResetsWorkInProgress()
        {
            await AssertStartActionFailure<RequestApprovals>("StartApproveTask", new WfReqTask(), Roles.Approver);
        }

        [Test]
        public async Task RequestImplementations_StartFailure_ResetsWorkInProgress()
        {
            await AssertStartActionFailure<RequestImplementations>("StartImplementTask", new WfImplTask(), Roles.Implementer);
        }

        [Test]
        public async Task RequestReviews_StartFailure_ResetsWorkInProgress()
        {
            await AssertStartActionFailure<RequestReviews>("StartReviewTask", new WfImplTask(), Roles.Reviewer);
        }

        [Test]
        public async Task RequestPlannings_Reset_SetsReadOnlyForNonPlanner()
        {
            UiRequestCoverageTest.RequestCoverageUserConfig userConfig = UiRequestCoverageTest.CreateUserConfig(Roles.Requester);
            WfHandler handler = UiRequestCoverageTest.CreateHandler(new UiRequestCoverageTest.ThrowingApiConnection(), userConfig, WorkflowPhases.planning);
            RequestPlannings component = new();
            SetMember(component, "userConfig", userConfig);
            SetMember(component, "wfHandler", handler);

            await UiRequestCoverageTest.InvokePrivateTask(typeof(RequestPlannings), component, "Reset");

            Assert.That(handler.ReadOnlyMode, Is.True);
        }

        [Test]
        public async Task RequestApprovals_Reset_AllowsApprover()
        {
            UiRequestCoverageTest.RequestCoverageUserConfig userConfig = UiRequestCoverageTest.CreateUserConfig(Roles.Approver);
            WfHandler handler = UiRequestCoverageTest.CreateHandler(new UiRequestCoverageTest.ThrowingApiConnection(), userConfig, WorkflowPhases.approval);
            RequestApprovals component = new();
            SetMember(component, "userConfig", userConfig);
            SetMember(component, "wfHandler", handler);

            await UiRequestCoverageTest.InvokePrivateTask(typeof(RequestApprovals), component, "Reset");

            Assert.That(handler.ReadOnlyMode, Is.False);
        }

        [TestCase(typeof(RequestPlannings))]
        [TestCase(typeof(RequestImplementations))]
        [TestCase(typeof(RequestApprovals))]
        [TestCase(typeof(RequestReviews))]
        [TestCase(typeof(RequestTickets))]
        [TestCase(typeof(RequestTicketsOverview))]
        public async Task RequestPages_ResetFailure_DisplaysError(Type pageType)
        {
            object component = Activator.CreateInstance(pageType)!;
            List<string> messages = [];

            SetMember(component, "userConfig", UiRequestCoverageTest.CreateUserConfig(Roles.Admin));
            SetMember(component, "wfHandler", (WfHandler)null!);
            SetMember(component, "DisplayMessageInUi", (Action<Exception?, string, string, bool>)((_, _, message, _) => messages.Add(message)));

            await UiRequestCoverageTest.InvokePrivateTask(pageType, component, "Reset");

            Assert.That(messages, Has.Count.EqualTo(1));
        }

        [TestCase(typeof(RequestImplementations), true)]
        [TestCase(typeof(RequestImplementations), false)]
        [TestCase(typeof(RequestReviews), true)]
        [TestCase(typeof(RequestReviews), false)]
        public async Task RequestPages_SelectionFailure_DisplaysError(Type pageType, bool ownerBased)
        {
            object component = Activator.CreateInstance(pageType)!;
            List<string> messages = [];
            UiRequestCoverageTest.RequestCoverageUserConfig userConfig = UiRequestCoverageTest.CreateUserConfig();
            userConfig.ReqOwnerBased = ownerBased;

            SetMember(component, "userConfig", userConfig);
            SetMember(component, "wfHandler", (WfHandler)null!);
            SetMember(component, "DisplayMessageInUi", (Action<Exception?, string, string, bool>)((_, _, message, _) => messages.Add(message)));

            await UiRequestCoverageTest.InvokePrivateTask(pageType, component, "Select");

            Assert.That(messages, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task RequestImplementations_Reset_SetsReadOnlyForNonImplementer()
        {
            UiRequestCoverageTest.RequestCoverageUserConfig userConfig = UiRequestCoverageTest.CreateUserConfig(Roles.Requester);
            WfHandler handler = UiRequestCoverageTest.CreateHandler(new UiRequestCoverageTest.ThrowingApiConnection(), userConfig, WorkflowPhases.implementation);
            RequestImplementations component = new();
            SetMember(component, "userConfig", userConfig);
            SetMember(component, "wfHandler", handler);

            await UiRequestCoverageTest.InvokePrivateTask(typeof(RequestImplementations), component, "Reset");

            Assert.That(handler.ReadOnlyMode, Is.True);
        }

        [Test]
        public async Task RequestReviews_Reset_SetsReadOnlyForNonReviewer()
        {
            UiRequestCoverageTest.RequestCoverageUserConfig userConfig = UiRequestCoverageTest.CreateUserConfig(Roles.Requester);
            WfHandler handler = UiRequestCoverageTest.CreateHandler(new UiRequestCoverageTest.ThrowingApiConnection(), userConfig, WorkflowPhases.review);
            RequestReviews component = new();
            SetMember(component, "userConfig", userConfig);
            SetMember(component, "wfHandler", handler);

            await UiRequestCoverageTest.InvokePrivateTask(typeof(RequestReviews), component, "Reset");

            Assert.That(handler.ReadOnlyMode, Is.True);
        }

        [Test]
        public async Task RequestTickets_Reset_AllowsAdmin()
        {
            UiRequestCoverageTest.RequestCoverageUserConfig userConfig = UiRequestCoverageTest.CreateUserConfig(Roles.Admin);
            WfHandler handler = UiRequestCoverageTest.CreateHandler(new UiRequestCoverageTest.ThrowingApiConnection(), userConfig, WorkflowPhases.request);
            RequestTickets component = new();
            SetMember(component, "userConfig", userConfig);
            SetMember(component, "wfHandler", handler);

            await UiRequestCoverageTest.InvokePrivateTask(typeof(RequestTickets), component, "Reset");

            Assert.That(handler.ReadOnlyMode, Is.False);
        }

        [Test]
        public async Task RequestTicketsOverview_Reset_DoesNotFilterAdminTickets()
        {
            UiRequestCoverageTest.RequestCoverageUserConfig userConfig = UiRequestCoverageTest.CreateUserConfig(Roles.Admin);
            WfTicket firstTicket = new() { Id = 1, Requester = new UiUser { DbId = 10 } };
            WfTicket secondTicket = new() { Id = 2, Requester = new UiUser { DbId = 20 } };
            WfHandler handler = UiRequestCoverageTest.CreateHandler(new UiRequestCoverageTest.ThrowingApiConnection(), userConfig, WorkflowPhases.request);
            handler.TicketList = [firstTicket, secondTicket];
            RequestTicketsOverview component = new();
            SetMember(component, "userConfig", userConfig);
            SetMember(component, "wfHandler", handler);

            await UiRequestCoverageTest.InvokePrivateTask(typeof(RequestTicketsOverview), component, "Reset");

            Assert.Multiple(() =>
            {
                Assert.That(handler.ReadOnlyMode, Is.True);
                Assert.That(handler.TicketList, Has.Count.EqualTo(2));
            });
        }

        private static async Task AssertStartActionFailure<TComponent>(string methodName, object task, string role)
            where TComponent : IComponent
        {
            await using BunitContext context = new();
            IRenderedComponent<TComponent> component = RenderWorkflowPage<TComponent>(context, role);
            List<string> messages = [];

            SetMember(component.Instance, "wfHandler", (WfHandler)null!);
            SetMember(component.Instance, "DisplayMessageInUi", (Action<Exception?, string, string, bool>)((_, _, message, _) => messages.Add(message)));

            await (await StartPrivateTask(component, methodName, task));

            Assert.Multiple(() =>
            {
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(GetMember<bool>(component.Instance, "WorkInProgress"), Is.False);
            });
        }

        private static WfHandler CreateTicketRoutingHandler(RequestPageTicketApiConn apiConnection, WorkflowPhases phase)
        {
            RequestWorkflowUserConfig userConfig = new();
            WfHandler handler = new(DefaultInit.DoNothing, userConfig, new ClaimsPrincipal(), apiConnection,
                new MiddlewareClient("http://localhost/"), phase);
            ActionHandler actionHandler = new(apiConnection, handler);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConnection, actionHandler, false, phase);
            SetMember(handler, "dbAcc", dbAccess);
            handler.MasterStateMatrix = new StateMatrix
            {
                LowestEndState = 10,
                PhaseActive =
                {
                    [WorkflowPhases.request] = true,
                    [WorkflowPhases.approval] = true,
                    [WorkflowPhases.planning] = true,
                    [WorkflowPhases.implementation] = true,
                    [WorkflowPhases.review] = true,
                    [WorkflowPhases.recertification] = true
                },
                IsLastActivePhase = false
            };
            return handler;
        }

        private sealed class RequestPageTicketApiConn : SimulatedApiConnection
        {
            public WfTicket Ticket { get; set; } = new();

            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, FWO.Api.Client.QueryChunkingOptions? chunkingOptions = null)
            {
                if (query == RequestQueries.getTicketById)
                {
                    return Task.FromResult((QueryResponseType)(object)Ticket);
                }

                throw new AssertionException($"Unexpected query: {query}");
            }
        }

        private sealed class RequestPageGlobalStateMatrix : GlobalStateMatrix
        {
            public override Task Init(ApiConnection apiConnection, WfTaskType taskType = WfTaskType.master)
            {
                GlobalMatrix = new Dictionary<WorkflowPhases, StateMatrix>
                {
                    [WorkflowPhases.request] = new StateMatrix { LowestEndState = 100 },
                    [WorkflowPhases.approval] = new StateMatrix { LowestEndState = 100 },
                    [WorkflowPhases.planning] = new StateMatrix { LowestEndState = 100 },
                    [WorkflowPhases.implementation] = new StateMatrix { LowestEndState = 100 },
                    [WorkflowPhases.review] = new StateMatrix { LowestEndState = 100 },
                    [WorkflowPhases.recertification] = new StateMatrix { LowestEndState = 100 }
                };
                return Task.CompletedTask;
            }
        }

        private sealed class InitializationApiConnection : SimulatedApiConnection
        {
            public const int kStartedState = 5;

            public List<string> ConfigurationQueries { get; } = [];

            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, FWO.Api.Client.QueryChunkingOptions? chunkingOptions = null)
            {
                if (typeof(QueryResponseType) == typeof(List<WorkflowConfiguration>))
                {
                    ConfigurationQueries.Add(query);
                    GlobalStateMatrix matrix = new()
                    {
                        GlobalMatrix = Enum.GetValues<WorkflowPhases>().ToDictionary(phase => phase, phase => new StateMatrix
                        {
                            Active = phase == WorkflowPhases.implementation,
                            LowestStartedState = kStartedState,
                            LowestEndState = kStartedState + 1
                        })
                    };
                    return Task.FromResult((QueryResponseType)(object)StateMatrixConfigurationTestHelper.FromGlobalMatrix(matrix, WfTaskType.master));
                }
                object response = typeof(QueryResponseType) == typeof(List<WfState>)
                    ? new List<WfState>()
                    : typeof(QueryResponseType) == typeof(List<Device>)
                    ? new List<Device>()
                    : typeof(QueryResponseType) == typeof(List<Management>)
                    ? new List<Management>()
                    : typeof(QueryResponseType) == typeof(List<FwoOwner>)
                    ? new List<FwoOwner>()
                    : typeof(QueryResponseType) == typeof(List<WfTicket>)
                    ? new List<WfTicket>()
                    : typeof(QueryResponseType).IsGenericType
                        && typeof(QueryResponseType).GetGenericTypeDefinition() == typeof(List<>)
                        ? Activator.CreateInstance(typeof(List<>).MakeGenericType(typeof(QueryResponseType).GetGenericArguments()[0]))!
                        : throw new AssertionException($"Unexpected query: {query}");
                return Task.FromResult((QueryResponseType)(object)response);
            }
        }

        private sealed class InitializationGlobalStateMatrix : GlobalStateMatrix
        {
            public override Task Init(ApiConnection apiConnection, WfTaskType taskType = WfTaskType.master)
            {
                GlobalMatrix = Enum.GetValues<WorkflowPhases>().ToDictionary(
                    phase => phase,
                    phase => new StateMatrix
                    {
                        Active = true,
                        LowestInputState = 0,
                        LowestStartedState = 1,
                        LowestEndState = 100,
                        Matrix = []
                    });
                return Task.CompletedTask;
            }
        }

        private sealed class RequestPageNavigationManager : NavigationManager
        {
            public RequestPageNavigationManager()
            {
                Initialize("http://localhost/", "http://localhost/");
            }

            public string? LastUri { get; private set; }

            protected override void NavigateToCore(string uri, bool forceLoad)
            {
                LastUri = uri;
            }
        }

    }
}
