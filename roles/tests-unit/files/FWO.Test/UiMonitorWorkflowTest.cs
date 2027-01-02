using Bunit;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Workflow;
using FWO.Middleware.Client;
using FWO.Services.Workflow;
using FWO.Ui.Pages.Monitoring;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using System.Reflection;
using System.Security.Claims;
using System.Text.Json;

namespace FWO.Test
{
    [TestFixture]
    [FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
    internal class UiMonitorWorkflowTest
    {
        private const int kPageSize = 10;
        private static readonly List<FancyColumnFilter> kNoFilters = [];
        private static readonly List<FancyColumnFilter> kIdFilter = [new FancyColumnFilter("id", FancyColumnFilterOperator.Equals, "3")];
        private static readonly object[] kAccessTaskTypeSelection = [new WfTaskType?[] { WfTaskType.access }];

        private static MethodInfo GetPrivateMethod(string name)
        {
            return typeof(MonitorWorkflow).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingMethodException(typeof(MonitorWorkflow).FullName, name);
        }

        private static void InvokeAllowingUnrenderedStateHasChanged(MonitorWorkflow component, string methodName, params object[] args)
        {
            try
            {
                GetPrivateMethod(methodName).Invoke(component, args);
            }
            catch (TargetInvocationException exception) when (exception.InnerException is InvalidOperationException invalidOperation
                && invalidOperation.Message.Contains("render handle is not yet assigned", StringComparison.OrdinalIgnoreCase))
            {
                // The tested handlers set their selection state before calling StateHasChanged.
            }
        }

        private static async Task InvokeTaskAllowingUnrenderedStateHasChanged(MonitorWorkflow component, string methodName, params object[] args)
        {
            try
            {
                await (Task)GetPrivateMethod(methodName).Invoke(component, args)!;
            }
            catch (TargetInvocationException exception) when (exception.InnerException is InvalidOperationException invalidOperation
                && invalidOperation.Message.Contains("render handle is not yet assigned", StringComparison.OrdinalIgnoreCase))
            {
                // The tested handlers set their selection state before calling StateHasChanged.
            }
        }

        private static T GetPrivateField<T>(MonitorWorkflow component, string fieldName)
        {
            FieldInfo? field = typeof(MonitorWorkflow).GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance);
            if (field == null)
            {
                throw new MissingFieldException(typeof(MonitorWorkflow).FullName, fieldName);
            }
            return (T)field.GetValue(component)!;
        }

        private static void SetPrivateField<T>(MonitorWorkflow component, string fieldName, T value)
        {
            FieldInfo? field = typeof(MonitorWorkflow).GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance);
            if (field == null)
            {
                throw new MissingFieldException(typeof(MonitorWorkflow).FullName, fieldName);
            }
            field.SetValue(component, value);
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

        private static T GetPrivateProperty<T>(MonitorWorkflow component, string propertyName)
        {
            PropertyInfo? property = typeof(MonitorWorkflow).GetProperty(propertyName, BindingFlags.NonPublic | BindingFlags.Instance);
            if (property == null)
            {
                throw new MissingMemberException(typeof(MonitorWorkflow).FullName, propertyName);
            }
            return (T)property.GetValue(component)!;
        }

        private static void SetPrivateProperty<T>(MonitorWorkflow component, string propertyName, T value)
        {
            PropertyInfo? property = typeof(MonitorWorkflow).GetProperty(propertyName, BindingFlags.NonPublic | BindingFlags.Instance);
            if (property == null)
            {
                throw new MissingMemberException(typeof(MonitorWorkflow).FullName, propertyName);
            }
            property.SetValue(component, value);
        }

        private static void SetInjectedService<TService>(MonitorWorkflow component, TService service)
        {
            PropertyInfo? prop = typeof(MonitorWorkflow).GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                .FirstOrDefault(property => property.PropertyType == typeof(TService));
            if (prop == null)
            {
                throw new MissingMemberException(typeof(MonitorWorkflow).FullName, typeof(TService).Name);
            }
            prop.SetValue(component, service);
        }

        private static void SetAuthenticationState(MonitorWorkflow component, params string[] roles)
        {
            PropertyInfo? prop = typeof(MonitorWorkflow).GetProperty("authenticationStateTask", BindingFlags.NonPublic | BindingFlags.Instance);
            if (prop == null)
            {
                throw new MissingMemberException(typeof(MonitorWorkflow).FullName, "authenticationStateTask");
            }

            ClaimsIdentity identity = new(roles.Select(role => new Claim(ClaimTypes.Role, role)), "test", ClaimTypes.Name, ClaimTypes.Role);
            prop.SetValue(component, Task.FromResult(new AuthenticationState(new ClaimsPrincipal(identity))));
        }

        private static MonitorWorkflow CreateComponent(MonitorWorkflowApiConn apiConn, MonitorWorkflowUserConfig? userConfig = null)
        {
            MonitorWorkflow component = new();
            SetInjectedService<ApiConnection>(component, apiConn);
            SetInjectedService(component, new MiddlewareClient("http://localhost/"));
            SetInjectedService<UserConfig>(component, userConfig ?? new MonitorWorkflowUserConfig());
            SetAuthenticationState(component, Roles.Admin);
            SetPrivateField(component, "allStates", apiConn.States);
            SetPrivateProperty(component, "StateNames", apiConn.States.ToDictionary(state => state.Id, state => state.Name));
            SetPrivateProperty(component, "SelectedTaskTypes", new List<WfTaskType> { WfTaskType.access, WfTaskType.group_create });
            SetPrivateProperty(component, "SelectedStateIds", new List<int>());
            SetPrivateField(component, "wfHandler", CreateWorkflowHandler());
            return component;
        }

        private static WfHandler CreateWorkflowHandler()
        {
            WfHandler handler = new()
            {
                userConfig = new SimulatedUserConfig
                {
                    ReqDeviceInput = ReqDeviceInputOptions.oneTaskForAllDevices,
                    ReqConsiderBundling = true
                }
            };
            SetMatrix(handler, WfTaskType.access.ToString(), new StateMatrix
            {
                MinImplTasksNeeded = 3,
                MinTicketCompleted = 99,
                PhaseActive = new() { { WorkflowPhases.planning, false } }
            });
            SetMatrix(handler, WfTaskType.group_create.ToString(), new StateMatrix
            {
                MinImplTasksNeeded = 3,
                MinTicketCompleted = 99,
                PhaseActive = new() { { WorkflowPhases.planning, false } }
            });
            return handler;
        }

        private static void SetMatrix(WfHandler handler, string taskType, StateMatrix matrix)
        {
            FieldInfo? field = typeof(WfHandler).GetField("stateMatrixDict", BindingFlags.NonPublic | BindingFlags.Instance);
            StateMatrixDict dict = (StateMatrixDict)(field?.GetValue(handler) ?? new StateMatrixDict());
            dict.Matrices[taskType] = matrix;
        }

        private static T GetVariable<T>(object variables, string name)
        {
            PropertyInfo? property = variables.GetType().GetProperty(name);
            if (property == null)
            {
                throw new MissingMemberException(variables.GetType().FullName, name);
            }
            return (T)property.GetValue(variables)!;
        }

        private static FancyItemsRequest PageRequest(int page = 1, int pageSize = kPageSize)
        {
            return new FancyItemsRequest("", null, true, kNoFilters, page, pageSize);
        }

        private static Task<FancyItemsResult<WfTicket>> LoadTicketPage(MonitorWorkflow component, FancyItemsRequest request)
        {
            object[] arguments = [request, CancellationToken.None];
            return (Task<FancyItemsResult<WfTicket>>)GetPrivateMethod("LoadTicketPage").Invoke(component, arguments)!;
        }

        private static string WhereJson(MonitorWorkflowApiConn apiConn)
        {
            object variables = apiConn.Variables.Last(query => query.Query == RequestQueries.getFullTicketsPaged).Variables;
            return JsonSerializer.Serialize(GetVariable<Dictionary<string, object>>(variables, "where"));
        }

        private static List<WfTicket> CreateTickets(int count)
        {
            return [.. Enumerable.Range(1, count).Select(id => new WfTicket { Id = id, Title = $"Ticket {id}", StateId = 1 })];
        }

        private static int CountQueries(MonitorWorkflowApiConn apiConn)
        {
            return apiConn.Variables.Count(query => query.Query == RequestQueries.getTicketCount);
        }

        [Test]
        public async Task LoadTicketPage_ReturnsCountOfAllMatchingTicketsWithTheSameWhere()
        {
            MonitorWorkflowApiConn apiConn = new() { Tickets = CreateTickets(3 * kPageSize + 2) };
            MonitorWorkflow component = CreateComponent(apiConn);

            FancyItemsResult<WfTicket> result = await LoadTicketPage(component, PageRequest());

            object countVariables = apiConn.Variables.Single(query => query.Query == RequestQueries.getTicketCount).Variables;
            Assert.Multiple(() =>
            {
                Assert.That(result.TotalCount, Is.EqualTo(3 * kPageSize + 2));
                Assert.That(JsonSerializer.Serialize(GetVariable<Dictionary<string, object>>(countVariables, "where")), Is.EqualTo(WhereJson(apiConn)));
            });
        }

        [Test]
        public async Task LoadTicketPage_PageOrSortChange_ReusesCount()
        {
            MonitorWorkflowApiConn apiConn = new() { Tickets = CreateTickets(3 * kPageSize) };
            MonitorWorkflow component = CreateComponent(apiConn);
            await LoadTicketPage(component, PageRequest());

            FancyItemsResult<WfTicket> secondPage = await LoadTicketPage(component, PageRequest(page: 2));
            FancyItemsResult<WfTicket> sorted = await LoadTicketPage(component, new FancyItemsRequest("", "name", false, kNoFilters, 1, kPageSize));

            Assert.Multiple(() =>
            {
                Assert.That(CountQueries(apiConn), Is.EqualTo(1));
                Assert.That(secondPage.TotalCount, Is.EqualTo(3 * kPageSize));
                Assert.That(sorted.TotalCount, Is.EqualTo(3 * kPageSize));
            });
        }

        [Test]
        public async Task LoadTicketPage_ColumnFilterChange_CountsAgain()
        {
            MonitorWorkflowApiConn apiConn = new() { Tickets = CreateTickets(kPageSize) };
            MonitorWorkflow component = CreateComponent(apiConn);
            await LoadTicketPage(component, PageRequest());

            await LoadTicketPage(component, new FancyItemsRequest("", null, true, kIdFilter, 1, kPageSize));

            Assert.That(CountQueries(apiConn), Is.EqualTo(2));
        }

        [Test]
        public async Task LoadTicketPage_AfterRefresh_CountsAgain()
        {
            MonitorWorkflowApiConn apiConn = new() { Tickets = CreateTickets(kPageSize) };
            MonitorWorkflow component = CreateComponent(apiConn);
            await LoadTicketPage(component, PageRequest());

            object[] arguments = [false];
            await (Task)GetPrivateMethod("RefreshTicketTable").Invoke(component, arguments)!;
            await LoadTicketPage(component, PageRequest());

            Assert.That(CountQueries(apiConn), Is.EqualTo(2));
        }

        [Test]
        public async Task LoadTicketPage_SendsBuilderVariablesAndTrimsExtraRow()
        {
            MonitorWorkflowApiConn apiConn = new() { Tickets = CreateTickets(kPageSize + 1) };
            MonitorWorkflow component = CreateComponent(apiConn);

            FancyItemsResult<WfTicket> result = await LoadTicketPage(component, PageRequest());

            object variables = apiConn.Variables.Single(query => query.Query == RequestQueries.getFullTicketsPaged).Variables;
            Assert.Multiple(() =>
            {
                Assert.That(result.Items, Has.Count.EqualTo(kPageSize));
                Assert.That(result.HasMore, Is.True);
                Assert.That(GetVariable<int>(variables, "limit"), Is.EqualTo(kPageSize + 1));
                Assert.That(GetVariable<int>(variables, "offset"), Is.EqualTo(0));
                Assert.That(WhereJson(apiConn), Does.Contain("\"task_type\":{\"_in\":[\"access\",\"group_create\"]}"));
                Assert.That(WhereJson(apiConn), Does.Contain("\"state_id\":{\"_in\":[1,2,3,4]}"));
                Assert.That(GetPrivateField<List<WfTicket>>(component, "tickets"), Has.Count.EqualTo(kPageSize));
                Assert.That(GetPrivateField<WfHandler>(component, "wfHandler").TicketList, Has.Count.EqualTo(kPageSize));
            });
        }

        [Test]
        public async Task LoadTicketPage_SupersededRequest_DoesNotOverwriteCurrentTickets()
        {
            MonitorWorkflowApiConn apiConn = new() { Tickets = CreateTickets(3) };
            MonitorWorkflow component = CreateComponent(apiConn);
            List<WfTicket> currentTickets = [new WfTicket { Id = 99 }];
            SetPrivateField(component, "tickets", currentTickets);
            GetPrivateField<WfHandler>(component, "wfHandler").TicketList = currentTickets;
            using CancellationTokenSource supersededRequest = new();
            await supersededRequest.CancelAsync();

            object[] arguments = [PageRequest(), supersededRequest.Token];
            await (Task<FancyItemsResult<WfTicket>>)GetPrivateMethod("LoadTicketPage").Invoke(component, arguments)!;

            Assert.Multiple(() =>
            {
                Assert.That(GetPrivateField<List<WfTicket>>(component, "tickets"), Is.SameAs(currentTickets));
                Assert.That(GetPrivateField<WfHandler>(component, "wfHandler").TicketList, Is.SameAs(currentTickets));
            });
        }

        [Test]
        public async Task LoadTicketPage_LastPage_HasNoMore()
        {
            MonitorWorkflowApiConn apiConn = new() { Tickets = CreateTickets(kPageSize + 1) };
            MonitorWorkflow component = CreateComponent(apiConn);

            FancyItemsResult<WfTicket> result = await LoadTicketPage(component, PageRequest(page: 2));

            Assert.Multiple(() =>
            {
                Assert.That(result.Items.Select(ticket => ticket.Id), Is.EqualTo(new long[] { kPageSize + 1 }));
                Assert.That(result.HasMore, Is.False);
            });
        }

        [Test]
        public async Task OnInitializedAsync_LoadsStatesAndTaskTypesButLeavesTicketsToTheTable()
        {
            MonitorWorkflowApiConn apiConn = new() { Tickets = CreateTickets(2) };
            MonitorWorkflowUserConfig userConfig = new()
            {
                ReqAvailableTaskTypes = "[\"master\",\"access\",\"group_create\"]"
            };
            MonitorWorkflow component = CreateComponent(apiConn, userConfig);

            await (Task)typeof(MonitorWorkflow).GetMethod("OnInitializedAsync", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(component, null)!;

            Assert.Multiple(() =>
            {
                Assert.That(GetPrivateField<bool>(component, "InitComplete"), Is.True);
                Assert.That(GetPrivateField<List<WfTaskType>>(component, "availableRealTaskTypes"), Is.EqualTo(new List<WfTaskType> { WfTaskType.access, WfTaskType.group_create }));
                Assert.That(GetPrivateProperty<List<WfTaskType>>(component, "SelectedTaskTypes"), Is.EqualTo(new List<WfTaskType> { WfTaskType.access, WfTaskType.group_create }));
                Assert.That(GetPrivateProperty<Dictionary<int, string>>(component, "StateNames")[3], Is.EqualTo("Implementation"));
                Assert.That(apiConn.Variables.Any(query => query.Query == RequestQueries.getFullTicketsPaged), Is.False);
            });
        }

        [Test]
        public async Task TaskTypesChanged_NextPageUsesSelectedTaskTypes()
        {
            MonitorWorkflowApiConn apiConn = new();
            MonitorWorkflow component = CreateComponent(apiConn);
            SetPrivateField(component, "availableRealTaskTypes", new List<WfTaskType> { WfTaskType.access, WfTaskType.group_create });

            await (Task)GetPrivateMethod("TaskTypesChanged").Invoke(component, kAccessTaskTypeSelection)!;
            await LoadTicketPage(component, PageRequest());

            Assert.Multiple(() =>
            {
                Assert.That(GetPrivateProperty<List<WfTaskType>>(component, "SelectedTaskTypes"), Is.EqualTo(new List<WfTaskType> { WfTaskType.access }));
                Assert.That(WhereJson(apiConn), Does.Contain("\"task_type\":{\"_in\":[\"access\"]}"));
            });
        }

        [Test]
        public async Task TaskTypesChanged_NullSelectionUsesAllAvailableTaskTypes()
        {
            MonitorWorkflowApiConn apiConn = new();
            MonitorWorkflow component = CreateComponent(apiConn);
            SetPrivateField(component, "availableRealTaskTypes", new List<WfTaskType> { WfTaskType.access, WfTaskType.group_create });
            SetPrivateProperty(component, "SelectedTaskTypes", new List<WfTaskType> { WfTaskType.access });

            await (Task)GetPrivateMethod("TaskTypesChanged").Invoke(component, [new WfTaskType?[] { null }])!;

            Assert.Multiple(() =>
            {
                Assert.That(GetPrivateProperty<List<WfTaskType>>(component, "SelectedTaskTypes"), Is.EqualTo(new List<WfTaskType> { WfTaskType.access, WfTaskType.group_create }));
                Assert.That(GetPrivateProperty<IEnumerable<WfTaskType?>>(component, "SelectedTaskTypesForUi"), Is.Empty);
            });
        }

        [Test]
        public async Task StateIdsChanged_UsesSelectedStatesAndNullSelectionMeansAllStates()
        {
            MonitorWorkflowApiConn apiConn = new();
            MonitorWorkflow component = CreateComponent(apiConn);

            await (Task)GetPrivateMethod("StateIdsChanged").Invoke(component, [new int?[] { 2, 4 }])!;
            await LoadTicketPage(component, PageRequest());

            Assert.Multiple(() =>
            {
                Assert.That(GetPrivateProperty<List<int>>(component, "SelectedStateIds"), Is.EqualTo(new List<int> { 2, 4 }));
                Assert.That(GetPrivateProperty<IEnumerable<int?>>(component, "SelectedStateIdsForUi"), Is.EqualTo(new int?[] { 2, 4 }));
                Assert.That(WhereJson(apiConn), Does.Contain("\"state_id\":{\"_in\":[2,4]}"));
            });

            await (Task)GetPrivateMethod("StateIdsChanged").Invoke(component, [new int?[] { null }])!;
            await LoadTicketPage(component, PageRequest());

            Assert.Multiple(() =>
            {
                Assert.That(GetPrivateProperty<List<int>>(component, "SelectedStateIds"), Is.Empty);
                Assert.That(GetPrivateProperty<IEnumerable<int?>>(component, "SelectedStateIdsForUi"), Is.Empty);
                Assert.That(WhereJson(apiConn), Does.Contain("\"state_id\":{\"_in\":[1,2,3,4]}"));
            });
        }

        [Test]
        public void TextHelpers_ReturnAllTextAndStateFallbacks()
        {
            MonitorWorkflow component = CreateComponent(new MonitorWorkflowApiConn());

            string allTaskTypes = (string)GetPrivateMethod("TaskTypeToString").Invoke(component, [null])!;
            string accessTaskType = (string)GetPrivateMethod("TaskTypeToString").Invoke(component, [WfTaskType.access])!;
            string allStates = (string)GetPrivateMethod("StateIdToString").Invoke(component, [null])!;
            string namedState = (string)GetPrivateMethod("StateIdToString").Invoke(component, [3])!;
            string fallbackState = (string)GetPrivateMethod("StateIdToString").Invoke(component, [99])!;

            Assert.Multiple(() =>
            {
                Assert.That(allTaskTypes, Is.EqualTo("All"));
                Assert.That(accessTaskType, Is.EqualTo("Access"));
                Assert.That(allStates, Is.EqualTo("All"));
                Assert.That(namedState, Is.EqualTo("Implementation"));
                Assert.That(fallbackState, Is.EqualTo("99"));
            });
        }

        [Test]
        public async Task InitWorkflowHandler_NoAuthenticationState_DoesNothing()
        {
            MonitorWorkflowApiConn apiConn = new();
            MonitorWorkflow component = CreateComponent(apiConn);
            SetProperty<MonitorWorkflow, Task<AuthenticationState>?>(component, "authenticationStateTask", null);

            await (Task)GetPrivateMethod("InitWorkflowHandler").Invoke(component, null)!;

            Assert.That(apiConn.Variables, Is.Empty);
        }

        [Test]
        public async Task LoadTicketPage_QueryFailure_ShowsMessageAndReturnsEmpty()
        {
            MonitorWorkflowApiConn apiConn = new() { ThrowOnTicketQuery = true };
            MonitorWorkflow component = CreateComponent(apiConn);
            Exception? reportedException = null;
            SetProperty(component, "DisplayMessageInUi", (Action<Exception?, string, string, bool>)((exception, _, _, _) => reportedException = exception));

            FancyItemsResult<WfTicket> result = await LoadTicketPage(component, PageRequest());

            Assert.Multiple(() =>
            {
                Assert.That(reportedException, Is.Not.Null);
                Assert.That(result.Items, Is.Empty);
                Assert.That(result.HasMore, Is.False);
            });
        }

        [Test]
        public async Task Initialization_LoadsTheStateMatricesOnce()
        {
            MonitorWorkflowApiConn apiConn = new() { Tickets = CreateTickets(1), AnswerAllTaskTypesQuery = true };
            await using BunitContext context = CreatePageContext(apiConn);

            IRenderedComponent<CascadingAuthenticationState> root = context.Render<CascadingAuthenticationState>(parameters => parameters
                .AddChildContent<MonitorWorkflow>());

            IRenderedComponent<MonitorWorkflowTicketTable> table = root.WaitForComponent<MonitorWorkflowTicketTable>();
            Assert.Multiple(() =>
            {
                Assert.That(apiConn.ConfigurationQueries, Is.EqualTo(new[] { RequestQueries.getActiveStateMatrixConfigurationAllTaskTypes }));
                Assert.That(table.Instance.StateIcons.Resolve(2), Is.EqualTo(WfStateIconType.InProgress));
            });
        }

        [Test]
        public async Task DropdownChange_RefreshesFromFirstPage()
        {
            MonitorWorkflowApiConn apiConn = new() { Tickets = CreateTickets(kPageSize + 5) };
            await using BunitContext context = CreatePageContext(apiConn);
            IRenderedComponent<MonitorWorkflow> page = RenderPage(context);
            GoToNextTablePage(page, apiConn);

            await page.InvokeAsync(() => (Task)GetPrivateMethod("TaskTypesChanged").Invoke(page.Instance, kAccessTaskTypeSelection)!);

            page.WaitForAssertion(() => Assert.That(LastTicketQueryOffset(apiConn), Is.EqualTo(0)));
        }

        [Test]
        public async Task StateChange_RefreshKeepsPage()
        {
            WfReqTask reqTask = new() { Id = 2, TicketId = 1, Title = "Req", StateId = 4, TaskType = WfTaskType.group_create.ToString() };
            WfTicket ticket = new() { Id = 1, Tasks = [reqTask] };
            MonitorWorkflowApiConn apiConn = new() { Tickets = CreateTickets(kPageSize + 5) };
            await using BunitContext context = CreatePageContext(apiConn);
            IRenderedComponent<MonitorWorkflow> page = RenderPage(context);
            GoToNextTablePage(page, apiConn);
            int ticketQueries = apiConn.Variables.Count(query => query.Query == RequestQueries.getFullTicketsPaged);
            SetPrivateField(page.Instance, "wfHandler", CreateWorkflowHandler());
            SetPrivateField(page.Instance, "selectedAutoCreateTicket", ticket);
            SetPrivateField(page.Instance, "selectedAutoCreateReqTask", reqTask);

            await page.InvokeAsync(() => (Task)GetPrivateMethod("ConfirmAutoCreateImplementationTasks").Invoke(page.Instance, null)!);

            page.WaitForAssertion(() => Assert.That(apiConn.Variables.Count(query => query.Query == RequestQueries.getFullTicketsPaged), Is.EqualTo(ticketQueries + 1)));
            Assert.That(LastTicketQueryOffset(apiConn), Is.EqualTo(kPageSize));
        }

        private static BunitContext CreatePageContext(MonitorWorkflowApiConn apiConn)
        {
            BunitContext context = UiMonitorWorkflowStateChangePopupTest.CreatePopupContext(Roles.Admin, out _);
            context.Services.AddSingleton<ApiConnection>(apiConn);
            context.Services.AddSingleton(new MiddlewareClient("http://localhost/"));
            return context;
        }

        private static IRenderedComponent<MonitorWorkflow> RenderPage(BunitContext context)
        {
            IRenderedComponent<CascadingAuthenticationState> wrapper = context.Render<CascadingAuthenticationState>(parameters => parameters
                .AddChildContent<MonitorWorkflow>());
            IRenderedComponent<MonitorWorkflow> page = wrapper.FindComponent<MonitorWorkflow>();
            page.WaitForAssertion(() => Assert.That(page.FindAll(".fancy-pagination button"), Is.Not.Empty));
            return page;
        }

        private static void GoToNextTablePage(IRenderedComponent<MonitorWorkflow> page, MonitorWorkflowApiConn apiConn)
        {
            page.FindAll(".fancy-pagination button")[^1].Click();
            page.WaitForAssertion(() => Assert.That(LastTicketQueryOffset(apiConn), Is.EqualTo(kPageSize)));
        }

        private static int LastTicketQueryOffset(MonitorWorkflowApiConn apiConn)
        {
            return GetVariable<int>(apiConn.Variables.Last(query => query.Query == RequestQueries.getFullTicketsPaged).Variables, "offset");
        }

        [Test]
        public void OpenStateChangeMethods_ShowPopupForEveryWorkflowObjectLevel()
        {
            MonitorWorkflow component = CreateComponent(new MonitorWorkflowApiConn());
            WfTicket ticket = new() { Id = 1, StateId = 2, Title = "Ticket" };
            WfReqTask reqTask = new() { Id = 2, StateId = 3, Title = "Req" };
            WfImplTask implTask = new() { Id = 3, StateId = 4, Title = "Impl" };
            WfApproval approval = new() { Id = 4, StateId = 1 };

            InvokeAllowingUnrenderedStateHasChanged(component, "OpenTicketStateChange", ticket);
            AssertPopup(component, WfObjectScopes.Ticket, "Ticket", 2);

            InvokeAllowingUnrenderedStateHasChanged(component, "OpenReqTaskStateChange", ticket, reqTask);
            AssertPopup(component, WfObjectScopes.RequestTask, "Req", 3);

            InvokeAllowingUnrenderedStateHasChanged(component, "OpenImplTaskStateChange", ticket, reqTask, implTask);
            AssertPopup(component, WfObjectScopes.ImplementationTask, "Impl", 4);

            InvokeAllowingUnrenderedStateHasChanged(component, "OpenApprovalStateChange", ticket, reqTask, approval);
            AssertPopup(component, WfObjectScopes.Approval, "approval", 1);
        }

        [Test]
        public async Task AutoCreateImplementationTasks_OpensConfirmWithoutCreatingImmediately()
        {
            MonitorWorkflowApiConn apiConn = new();
            MonitorWorkflow component = CreateComponent(apiConn);
            WfTicket ticket = new() { Id = 1, Title = "Ticket" };
            WfReqTask reqTask = new() { Id = 2, Title = "Req", StateId = 4, TaskType = WfTaskType.access.ToString() };

            await InvokeTaskAllowingUnrenderedStateHasChanged(component, "AutoCreateImplementationTasks", ticket, reqTask);

            Assert.Multiple(() =>
            {
                Assert.That(GetPrivateProperty<bool>(component, "ConfirmAutoCreateImplTasksDisplay"), Is.True);
                Assert.That(GetPrivateField<WfTicket?>(component, "selectedAutoCreateTicket"), Is.SameAs(ticket));
                Assert.That(GetPrivateField<WfReqTask?>(component, "selectedAutoCreateReqTask"), Is.SameAs(reqTask));
                Assert.That(reqTask.ImplementationTasks, Is.Empty);
                Assert.That(apiConn.Variables, Is.Empty);
            });
        }

        [Test]
        public void CloseStateDialog_ResetsSelectedStateChangeObject()
        {
            MonitorWorkflow component = CreateComponent(new MonitorWorkflowApiConn());
            SetPrivateField(component, "showStateDialog", true);
            SetPrivateField(component, "selectedTicket", new WfTicket());
            SetPrivateField(component, "selectedReqTask", new WfReqTask());
            SetPrivateField(component, "selectedImplTask", new WfImplTask());
            SetPrivateField(component, "selectedApproval", new WfApproval());
            SetPrivateField(component, "selectedScope", WfObjectScopes.Approval);

            InvokeAllowingUnrenderedStateHasChanged(component, "CloseStateDialog");

            Assert.Multiple(() =>
            {
                Assert.That(GetPrivateField<bool>(component, "showStateDialog"), Is.False);
                Assert.That(GetPrivateField<WfTicket?>(component, "selectedTicket"), Is.Null);
                Assert.That(GetPrivateField<WfReqTask?>(component, "selectedReqTask"), Is.Null);
                Assert.That(GetPrivateField<WfImplTask?>(component, "selectedImplTask"), Is.Null);
                Assert.That(GetPrivateField<WfApproval?>(component, "selectedApproval"), Is.Null);
                Assert.That(GetPrivateField<WfObjectScopes>(component, "selectedScope"), Is.EqualTo(WfObjectScopes.None));
            });
        }

        [Test]
        public async Task ConfirmAutoCreateImplementationTasks_NoSelectionDoesNotFetch()
        {
            MonitorWorkflowApiConn apiConn = new();
            MonitorWorkflow component = CreateComponent(apiConn);
            SetPrivateProperty(component, "WorkInProgress", true);

            await (Task)GetPrivateMethod("ConfirmAutoCreateImplementationTasks").Invoke(component, null)!;

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.Variables, Is.Empty);
                Assert.That(GetPrivateProperty<bool>(component, "WorkInProgress"), Is.False);
                Assert.That(GetPrivateField<WfTicket?>(component, "selectedAutoCreateTicket"), Is.Null);
                Assert.That(GetPrivateField<WfReqTask?>(component, "selectedAutoCreateReqTask"), Is.Null);
            });
        }

        [Test]
        public async Task ApplyStateChange_NoSelectedTicketDoesNotReloadTickets()
        {
            MonitorWorkflowApiConn apiConn = new();
            MonitorWorkflow component = CreateComponent(apiConn);
            SetPrivateField<WfTicket?>(component, "selectedTicket", null);

            await (Task)GetPrivateMethod("ApplyStateChange").Invoke(component, null)!;

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.Variables, Is.Empty);
                Assert.That(GetPrivateProperty<bool>(component, "WorkInProgress"), Is.False);
            });
        }

        [Test]
        public async Task RefreshTickets_ReloadsRenderedTableAndClearsProgress()
        {
            MonitorWorkflowApiConn apiConn = new() { Tickets = CreateTickets(kPageSize + 5) };
            await using BunitContext context = CreatePageContext(apiConn);
            IRenderedComponent<MonitorWorkflow> page = RenderPage(context);
            int previousQueries = apiConn.Variables.Count(query => query.Query == RequestQueries.getFullTicketsPaged);

            await page.InvokeAsync(() => (Task)GetPrivateMethod("RefreshTickets").Invoke(page.Instance, null)!);

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.Variables.Count(query => query.Query == RequestQueries.getFullTicketsPaged), Is.GreaterThan(previousQueries));
                Assert.That(GetPrivateProperty<bool>(page.Instance, "WorkInProgress"), Is.False);
            });
        }

        [Test]
        public async Task InitialStateQueryFailure_ReportsErrorAndCompletesInitialization()
        {
            MonitorWorkflowApiConn apiConn = new() { ThrowOnStateQuery = true };
            MonitorWorkflow component = CreateComponent(apiConn);
            Exception? error = null;
            SetProperty(component, "DisplayMessageInUi", (Action<Exception?, string, string, bool>)((exception, _, _, _) => error = exception));

            await (Task)GetPrivateMethod("OnInitializedAsync").Invoke(component, null)!;

            Assert.Multiple(() =>
            {
                Assert.That(error, Is.TypeOf<InvalidOperationException>());
                Assert.That(GetPrivateField<bool>(component, "InitComplete"), Is.True);
            });
        }

        [Test]
        public async Task PendingInitialization_ShowsLoadingUntilStatesArrive()
        {
            TaskCompletionSource<List<WfState>> pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
            MonitorWorkflowApiConn apiConn = new() { PendingStates = pending };
            await using BunitContext context = CreatePageContext(apiConn);
            IRenderedComponent<CascadingAuthenticationState> root = context.Render<CascadingAuthenticationState>(parameters =>
                parameters.AddChildContent<MonitorWorkflow>());
            IRenderedComponent<MonitorWorkflow> page = root.FindComponent<MonitorWorkflow>();

            Assert.That(page.Markup, Does.Contain("Loading"));
            pending.SetResult(apiConn.States);
            page.WaitForAssertion(() => Assert.That(GetPrivateField<bool>(page.Instance, "InitComplete"), Is.True));
        }

        [Test]
        public async Task AutoCreateFailure_ReportsErrorAndClearsSelection()
        {
            MonitorWorkflow component = CreateComponent(new MonitorWorkflowApiConn());
            SetPrivateField(component, "selectedAutoCreateTicket", new WfTicket { Id = 1 });
            SetPrivateField(component, "selectedAutoCreateReqTask", new WfReqTask { Id = 2 });
            SetPrivateField<WfHandler>(component, "wfHandler", null!);
            Exception? error = null;
            SetProperty(component, "DisplayMessageInUi", (Action<Exception?, string, string, bool>)((exception, _, _, _) => error = exception));

            await (Task)GetPrivateMethod("ConfirmAutoCreateImplementationTasks").Invoke(component, null)!;

            Assert.Multiple(() =>
            {
                Assert.That(error, Is.TypeOf<NullReferenceException>());
                Assert.That(GetPrivateField<WfTicket?>(component, "selectedAutoCreateTicket"), Is.Null);
                Assert.That(GetPrivateField<WfReqTask?>(component, "selectedAutoCreateReqTask"), Is.Null);
                Assert.That(GetPrivateProperty<bool>(component, "WorkInProgress"), Is.False);
            });
        }

        [TestCase(WfObjectScopes.Ticket)]
        [TestCase(WfObjectScopes.RequestTask)]
        [TestCase(WfObjectScopes.ImplementationTask)]
        [TestCase(WfObjectScopes.Approval)]
        public async Task StateChangeFailure_ReportsErrorAndClearsProgress(WfObjectScopes scope)
        {
            MonitorWorkflow component = CreateComponent(new MonitorWorkflowApiConn());
            SetPrivateField(component, "selectedTicket", new WfTicket { Id = 1 });
            SetPrivateField(component, "selectedReqTask", new WfReqTask { Id = 2 });
            SetPrivateField(component, "selectedImplTask", new WfImplTask { Id = 3 });
            SetPrivateField(component, "selectedApproval", new WfApproval { Id = 4 });
            SetPrivateField(component, "selectedScope", scope);
            SetPrivateField<WfHandler>(component, "wfHandler", null!);
            Exception? error = null;
            SetProperty(component, "DisplayMessageInUi", (Action<Exception?, string, string, bool>)((exception, _, _, _) => error = exception));

            await (Task)GetPrivateMethod("ApplyStateChange").Invoke(component, null)!;

            Assert.Multiple(() =>
            {
                Assert.That(error, Is.TypeOf<NullReferenceException>());
                Assert.That(GetPrivateProperty<bool>(component, "WorkInProgress"), Is.False);
                Assert.That(GetPrivateField<WfTicket?>(component, "selectedTicket"), Is.Not.Null);
            });
        }

        [Test]
        public async Task StateChangeWithoutScope_ClosesDialogAndRefreshesTable()
        {
            MonitorWorkflowApiConn apiConn = new() { Tickets = CreateTickets(kPageSize + 5) };
            await using BunitContext context = CreatePageContext(apiConn);
            IRenderedComponent<MonitorWorkflow> page = RenderPage(context);
            int previousQueries = apiConn.Variables.Count(query => query.Query == RequestQueries.getFullTicketsPaged);
            SetPrivateField(page.Instance, "selectedTicket", new WfTicket { Id = 1 });
            SetPrivateField(page.Instance, "selectedScope", WfObjectScopes.None);
            SetPrivateField(page.Instance, "showStateDialog", true);

            await page.InvokeAsync(() => (Task)GetPrivateMethod("ApplyStateChange").Invoke(page.Instance, null)!);

            Assert.Multiple(() =>
            {
                Assert.That(GetPrivateField<WfTicket?>(page.Instance, "selectedTicket"), Is.Null);
                Assert.That(GetPrivateField<bool>(page.Instance, "showStateDialog"), Is.False);
                Assert.That(GetPrivateProperty<bool>(page.Instance, "WorkInProgress"), Is.False);
                Assert.That(apiConn.Variables.Count(query => query.Query == RequestQueries.getFullTicketsPaged), Is.GreaterThan(previousQueries));
            });
        }

        [Test]
        public async Task RenderedOpenActions_CompleteAndShowDialogs()
        {
            MonitorWorkflowApiConn apiConn = new() { Tickets = CreateTickets(kPageSize + 5) };
            await using BunitContext context = CreatePageContext(apiConn);
            IRenderedComponent<MonitorWorkflow> page = RenderPage(context);
            WfTicket ticket = new() { Id = 1, StateId = 1, Title = "Ticket" };
            WfReqTask reqTask = new() { Id = 2, StateId = 2, Title = "Request" };
            WfImplTask implTask = new() { Id = 3, StateId = 3, Title = "Implementation" };
            WfApproval approval = new() { Id = 4, StateId = 4 };

            await page.InvokeAsync(() => (Task)GetPrivateMethod("OpenTicketStateChange").Invoke(page.Instance, [ticket])!);
            await page.InvokeAsync(() => (Task)GetPrivateMethod("OpenReqTaskStateChange").Invoke(page.Instance, [ticket, reqTask])!);
            await page.InvokeAsync(() => (Task)GetPrivateMethod("OpenImplTaskStateChange").Invoke(page.Instance, [ticket, reqTask, implTask])!);
            await page.InvokeAsync(() => (Task)GetPrivateMethod("OpenApprovalStateChange").Invoke(page.Instance, [ticket, reqTask, approval])!);
            await page.InvokeAsync(() => (Task)GetPrivateMethod("AutoCreateImplementationTasks").Invoke(page.Instance, [ticket, reqTask])!);

            Assert.Multiple(() =>
            {
                Assert.That(GetPrivateField<WfObjectScopes>(page.Instance, "selectedScope"), Is.EqualTo(WfObjectScopes.Approval));
                Assert.That(GetPrivateProperty<bool>(page.Instance, "ConfirmAutoCreateImplTasksDisplay"), Is.True);
            });
        }

        [TestCase(WfObjectScopes.RequestTask)]
        [TestCase(WfObjectScopes.ImplementationTask)]
        [TestCase(WfObjectScopes.Approval)]
        public async Task StateChangeWithoutRequiredChild_SkipsMutation(WfObjectScopes scope)
        {
            MonitorWorkflowApiConn apiConn = new() { Tickets = CreateTickets(kPageSize + 5) };
            await using BunitContext context = CreatePageContext(apiConn);
            IRenderedComponent<MonitorWorkflow> page = RenderPage(context);
            SetPrivateField(page.Instance, "selectedTicket", new WfTicket { Id = 1 });
            SetPrivateField(page.Instance, "selectedScope", scope);

            await page.InvokeAsync(() => (Task)GetPrivateMethod("ApplyStateChange").Invoke(page.Instance, null)!);

            Assert.Multiple(() =>
            {
                Assert.That(GetPrivateField<WfTicket?>(page.Instance, "selectedTicket"), Is.Null);
                Assert.That(GetPrivateProperty<bool>(page.Instance, "WorkInProgress"), Is.False);
            });
        }

        [Test]
        public async Task ConfirmAutoCreateImplementationTasks_CreatesTasksAndRefreshesTickets()
        {
            WfReqTask reqTask = new()
            {
                Id = 2,
                TicketId = 1,
                Title = "Req",
                StateId = 4,
                TaskType = WfTaskType.group_create.ToString()
            };
            WfTicket ticket = new() { Id = 1, Tasks = [reqTask] };
            MonitorWorkflowApiConn apiConn = new() { Tickets = [ticket] };
            MonitorWorkflow component = CreateComponent(apiConn);
            SetPrivateField(component, "selectedAutoCreateTicket", ticket);
            SetPrivateField(component, "selectedAutoCreateReqTask", reqTask);

            await (Task)GetPrivateMethod("ConfirmAutoCreateImplementationTasks").Invoke(component, null)!;

            Assert.Multiple(() =>
            {
                Assert.That(reqTask.ImplementationTasks, Has.Count.EqualTo(1));
                Assert.That(GetPrivateField<WfTicket?>(component, "selectedAutoCreateTicket"), Is.Null);
                Assert.That(GetPrivateField<WfReqTask?>(component, "selectedAutoCreateReqTask"), Is.Null);
            });
        }

        private static void AssertPopup(MonitorWorkflow component, WfObjectScopes scope, string objectName, int targetStateId)
        {
            Assert.Multiple(() =>
            {
                Assert.That(GetPrivateField<bool>(component, "showStateDialog"), Is.True);
                Assert.That(GetPrivateField<WfObjectScopes>(component, "selectedScope"), Is.EqualTo(scope));
                Assert.That(GetPrivateField<string>(component, "selectedObjectName"), Is.EqualTo(objectName));
                Assert.That(GetPrivateField<int>(component, "selectedTargetStateId"), Is.EqualTo(targetStateId));
                Assert.That(GetPrivateField<MonitoringStateChangeMode>(component, "selectedStateChangeMode"), Is.EqualTo(MonitoringStateChangeMode.LocalOnly));
            });
        }

    }

    internal sealed class MonitorWorkflowUserConfig : SimulatedUserConfig
    {
        public MonitorWorkflowUserConfig()
        {
            ReqAvailableTaskTypes = "[\"access\",\"group_create\"]";
            ReqDeviceInput = ReqDeviceInputOptions.oneTaskForAllDevices;
            ReqConsiderBundling = true;
        }

        public override string GetText(string key)
        {
            return key switch
            {
                "workflow" => "Workflow",
                "tickets" => "Tickets",
                "task_type" => "Task Type",
                "state" => "State",
                "refresh" => "Refresh",
                "all" => "All",
                "actions" => "Actions",
                "change_state" => "Change state",
                "auto_create_impltasks" => "Autocreate implementation tasks",
                "impltask_created" => "Implementation task created",
                "found_no_changes" => "No changes found",
                "approval" => "approval",
                "flow_bundle_id" => "Bundle ID",
                "id" => "ID",
                "task_number" => "Task Number",
                "name" => "Name",
                "tasks" => "Tasks",
                "requester" => "Requester",
                "created" => "Created",
                "closed" => "Closed",
                "start_time" => "Start",
                "end_time" => "End",
                "implementation" => "Implementation",
                "save" => "Save",
                "cancel" => "Cancel",
                "confirm" => "Confirm",
                "promote_to" => "Promote to",
                "state_change_mode" => "State change mode",
                "LocalOnly" => "Local only",
                "CascadeParents" => "Cascade parents",
                "TriggerActions" => "Trigger actions",
                "H7031" => "Mode help",
                "access" => "Access",
                "group_create" => "Group Create",
                _ => base.GetText(key)
            };
        }
    }

    internal sealed class MonitorWorkflowApiConn : SimulatedApiConnection
    {
        private readonly string stateMatrix = JsonSerializer.Serialize(new GlobalStateMatrix
        {
            GlobalMatrix = new()
            {
                [WorkflowPhases.request] = CreateMatrix(1, 2, 10, true),
                [WorkflowPhases.approval] = CreateMatrix(10, 11, 20, false),
                [WorkflowPhases.planning] = CreateMatrix(20, 21, 30, false),
                [WorkflowPhases.verification] = CreateMatrix(30, 31, 40, false),
                [WorkflowPhases.implementation] = CreateMatrix(40, 41, 50, false),
                [WorkflowPhases.review] = CreateMatrix(50, 51, 60, false),
                [WorkflowPhases.recertification] = CreateMatrix(60, 61, 70, false)
            }
        });

        public List<(string Query, object Variables)> Variables { get; } = [];
        public List<WfState> States { get; set; } =
        [
            new() { Id = 1, Name = "Requested" },
            new() { Id = 2, Name = "Approved" },
            new() { Id = 3, Name = "Implementation" },
            new() { Id = 4, Name = "Done" }
        ];
        public List<WfTicket> Tickets { get; set; } = [];
        public List<Device> Devices { get; set; } = [];
        public List<FwoOwner> Owners { get; set; } = [];
        public bool ThrowOnTicketQuery { get; set; }
        public bool AnswerAllTaskTypesQuery { get; set; }
        public List<string> ConfigurationQueries { get; } = [];
        public bool ThrowOnStateQuery { get; set; }
        public TaskCompletionSource<List<WfState>>? PendingStates { get; set; }

        public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
        {
            if (variables != null)
            {
                Variables.Add((query, variables));
            }

            if (typeof(QueryResponseType) == typeof(List<WfState>) && query == RequestQueries.getStates)
            {
                if (ThrowOnStateQuery)
                {
                    throw new InvalidOperationException("state query failed");
                }
                if (PendingStates != null)
                {
                    return (Task<QueryResponseType>)(object)PendingStates.Task;
                }
                return Task.FromResult((QueryResponseType)(object)States);
            }
            if (typeof(QueryResponseType) == typeof(List<WorkflowConfiguration>))
            {
                ConfigurationQueries.Add(query);
            }
            if (typeof(QueryResponseType) == typeof(List<WorkflowConfiguration>) && (query == RequestQueries.getActiveStateMatrixConfiguration
                || AnswerAllTaskTypesQuery && query == RequestQueries.getActiveStateMatrixConfigurationAllTaskTypes))
            {
                return Task.FromResult((QueryResponseType)(object)StateMatrixConfigurationTestHelper.FromLegacyJson(stateMatrix));
            }
            if (typeof(QueryResponseType) == typeof(List<WfTicket>) && query == RequestQueries.getFullTicketsPaged)
            {
                if (ThrowOnTicketQuery)
                {
                    throw new InvalidOperationException("ticket query failed");
                }
                int offset = variables == null ? 0 : GetVariable<int>(variables, "offset");
                int limit = variables == null ? Tickets.Count : GetVariable<int>(variables, "limit");
                return Task.FromResult((QueryResponseType)(object)Tickets.Skip(offset).Take(limit).ToList());
            }
            if (typeof(QueryResponseType) == typeof(AggregateCount) && query == RequestQueries.getTicketCount)
            {
                return Task.FromResult((QueryResponseType)(object)new AggregateCount { Aggregate = new Aggregate { Count = Tickets.Count } });
            }
            if (typeof(QueryResponseType) == typeof(List<Device>) && query == DeviceQueries.getDeviceDetails)
            {
                return Task.FromResult((QueryResponseType)(object)Devices);
            }
            if (typeof(QueryResponseType) == typeof(List<FwoOwner>) && query == OwnerQueries.getOwners)
            {
                return Task.FromResult((QueryResponseType)(object)Owners);
            }

            throw new NotImplementedException($"Unexpected query: {query}");
        }

        private static StateMatrix CreateMatrix(int lowestInputState, int lowestStartedState, int lowestEndState, bool active)
        {
            return new StateMatrix
            {
                Matrix = [],
                DerivedStates = [],
                LowestInputState = lowestInputState,
                LowestStartedState = lowestStartedState,
                LowestEndState = lowestEndState,
                Active = active
            };
        }

        private static T GetVariable<T>(object variables, string name)
        {
            return (T)(variables.GetType().GetProperty(name)?.GetValue(variables) ?? throw new MissingMemberException(variables.GetType().FullName, name));
        }
    }
}
