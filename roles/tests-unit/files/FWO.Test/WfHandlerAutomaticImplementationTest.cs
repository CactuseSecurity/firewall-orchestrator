using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Data;
using FWO.Data.Workflow;
using FWO.Services;
using FWO.Services.Workflow;
using NUnit.Framework;
using System.Reflection;
using System.Security.Claims;

namespace FWO.Test
{
    /// <summary>
    /// Tests the mark of the implementation tasks the provisioning writes itself, and that the implementation phase of the
    /// UI hides the open ones from the users implementing tasks by hand (#6040).
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class WfHandlerAutomaticImplementationTest
    {
        private const long kTicketId = 5;
        private const int kOpenState = 210;
        private const int kImplementedState = 249;
        private static readonly string kTaskType = WfTaskType.group_create.ToString();

        private static StateMatrix CreateMatrix()
        {
            return new StateMatrix
            {
                Matrix = new() { [kOpenState] = [kOpenState, kImplementedState], [kImplementedState] = [kImplementedState] },
                LowestInputState = kOpenState,
                LowestStartedState = kOpenState,
                LowestEndState = kImplementedState,
                ImplementationLowestEndState = kImplementedState,
                MinTicketCompleted = kImplementedState
            };
        }

        /// <summary>A handler of the UI for a user with the given role.</summary>
        private static WfHandler CreateUiHandler(string role, WorkflowPhases phase = WorkflowPhases.implementation)
        {
            SimulatedUserConfig userConfig = new();
            userConfig.User.Roles = [role];
            WfHandler handler = new(DefaultInit.DoNothing, userConfig, new ClaimsPrincipal(), new MarkRecordingApiConn(new WfTicket()), null!, phase);
            SetMatrix(handler);
            return handler;
        }

        /// <summary>A handler of the middleware server writing through the given connection.</summary>
        private static WfHandler CreateMiddlewareHandler(ApiConnection api)
        {
            WfHandler handler = new(new SimulatedUserConfig(), api, WorkflowPhases.implementation, null) { SystemContext = true };
            SetMatrix(handler);
            ActionHandler actionHandler = new(api, handler);
            actionHandler.Init([]).GetAwaiter().GetResult();
            handler.ActionHandler = actionHandler;
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, handler.userConfig, api, actionHandler, true, WorkflowPhases.implementation);
            typeof(WfHandler).GetField("dbAcc", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(handler, dbAccess);
            return handler;
        }

        private static void SetMatrix(WfHandler handler)
        {
            FieldInfo field = typeof(WfHandler).GetField("stateMatrixDict", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingFieldException(nameof(WfHandler), "stateMatrixDict");
            ((StateMatrixDict)field.GetValue(handler)!).Matrices[kTaskType] = CreateMatrix();
        }

        private static WfImplTask ImplTask(long id, bool automatic, int stateId = kOpenState)
        {
            WfImplTask implTask = new() { Id = id, ReqTaskId = id / 10, TaskNumber = (int)(id % 10) + 1, TaskType = kTaskType, StateId = stateId };
            implTask.SetImplementedAutomatically(automatic);
            return implTask;
        }

        private static WfReqTask ReqTask(long id, params WfImplTask[] implTasks)
        {
            return new WfReqTask { Id = id, TicketId = kTicketId, TaskNumber = (int)id, TaskType = kTaskType, StateId = kOpenState, ImplementationTasks = [.. implTasks] };
        }

        private static WfTicket Ticket(params WfReqTask[] reqTasks)
        {
            return new WfTicket { Id = kTicketId, StateId = kOpenState, Tasks = [.. reqTasks] };
        }

        private static Func<WfTicket, bool>? TicketFilter(WfHandler handler)
        {
            MethodInfo method = typeof(WfHandler).GetMethod("GetTicketFilter", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingMethodException(nameof(WfHandler), "GetTicketFilter");
            return (Func<WfTicket, bool>?)method.Invoke(handler, null);
        }

        private static List<long> ImplTaskIds(WfTicket ticket) => [.. ticket.Tasks.SelectMany(task => task.ImplementationTasks).Select(implTask => implTask.Id)];

        [Test]
        public void TicketFilter_Implementer_HidesTheOpenTasksWrittenAutomatically()
        {
            WfTicket ticket = Ticket(
                ReqTask(1, ImplTask(10, true), ImplTask(11, false)),
                ReqTask(2, ImplTask(20, true, kImplementedState)));

            bool shown = TicketFilter(CreateUiHandler(Roles.Implementer))!(ticket);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(shown, Is.True);
                Assert.That(ImplTaskIds(ticket), Is.EquivalentTo(new List<long> { 11, 20 }), "a task the provisioning finished, e.g. rejected, stays visible");
            }
        }

        [Test]
        public void TicketFilter_RequestTaskOnlyWrittenAutomatically_IsLeftOut()
        {
            WfTicket ticket = Ticket(ReqTask(1, ImplTask(10, true)), ReqTask(2, ImplTask(20, false)), ReqTask(3));

            bool shown = TicketFilter(CreateUiHandler(Roles.Implementer))!(ticket);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(shown, Is.True);
                Assert.That(ticket.Tasks.Select(task => task.Id), Is.EquivalentTo(new List<long> { 2, 3 }), "a request task without implementation tasks stays");
            }
        }

        [Test]
        public void TicketFilter_TicketOnlyWrittenAutomatically_IsNotShown()
        {
            WfTicket ticket = Ticket(ReqTask(1, ImplTask(10, true), ImplTask(11, true)));

            Assert.That(TicketFilter(CreateUiHandler(Roles.Implementer))!(ticket), Is.False);
        }

        [TestCase(Roles.Admin)]
        [TestCase(Roles.Auditor)]
        public void TicketFilter_AdminOrAuditor_SeesEveryTask(string role)
        {
            Func<WfTicket, bool>? filter = TicketFilter(CreateUiHandler(role));

            Assert.That(filter, Is.Null);
        }

        [Test]
        public void TicketFilter_OtherPhase_HidesNothing()
        {
            Assert.That(TicketFilter(CreateUiHandler(Roles.Reviewer, WorkflowPhases.review)), Is.Null);
        }

        [Test]
        public void TicketFilter_MiddlewareServer_HidesNothing()
        {
            Assert.That(TicketFilter(CreateMiddlewareHandler(new MarkRecordingApiConn(new WfTicket()))), Is.Null);
        }

        [TestCase(Roles.Admin)]
        [TestCase(Roles.Auditor)]
        public void CanActOnImplTask_AdminOrAuditor_OpenTaskWrittenAutomaticallyIsReadOnly(string role)
        {
            WfHandler handler = CreateUiHandler(role);
            WfImplTask automatic = ImplTask(10, true);
            WfImplTask manual = ImplTask(11, false);
            WfImplTask finished = ImplTask(12, true, kImplementedState);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(handler.IsReadOnlyAsImplementedAutomatically(automatic), Is.True);
                Assert.That(handler.CanActOnImplTaskInCurrentPhase(automatic), Is.False, "no button starts or promotes it");
                Assert.That(handler.IsReadOnlyAsImplementedAutomatically(manual), Is.False);
                Assert.That(handler.CanActOnImplTaskInCurrentPhase(manual), Is.True);
                Assert.That(handler.IsReadOnlyAsImplementedAutomatically(finished), Is.False, "a finished task carries no label");
            }
        }

        [Test]
        public void CanActOnImplTask_PlanningPhaseOrMiddleware_TaskWrittenAutomaticallyStaysChangeable()
        {
            WfImplTask automatic = ImplTask(10, true);
            WfHandler planner = CreateUiHandler(Roles.Planner, WorkflowPhases.planning);
            WfHandler middleware = CreateMiddlewareHandler(new MarkRecordingApiConn(new WfTicket()));

            using (Assert.EnterMultipleScope())
            {
                Assert.That(planner.IsReadOnlyAsImplementedAutomatically(automatic), Is.False);
                Assert.That(planner.CanActOnImplTaskInCurrentPhase(automatic), Is.True, "a planner still edits the planned task");
                Assert.That(middleware.CanActOnImplTaskInCurrentPhase(automatic), Is.True, "the provisioning itself finishes the task");
            }
        }

        [Test]
        public async Task MarkAutomaticImplTasks_WritesOnlyTheChangedMarksOfOpenTasks()
        {
            WfImplTask newlyAutomatic = ImplTask(10, false);
            newlyAutomatic.SetImplementedRuleUids(["uid-1"]);
            WfImplTask noLongerAutomatic = ImplTask(11, true);
            WfImplTask unchanged = ImplTask(12, true);
            WfImplTask finished = ImplTask(13, false, kImplementedState);
            WfReqTask reqTask = ReqTask(1, newlyAutomatic, noLongerAutomatic, unchanged, finished);
            WfTicket ticket = Ticket(reqTask);
            MarkRecordingApiConn api = new(ticket);
            ProvisioningWorkList workList = new();
            workList.Items.Add(new(ProvisioningWay.FirewallWrite, reqTask, newlyAutomatic, null, false));
            workList.Items.Add(new(ProvisioningWay.WaitForPerson, reqTask, noLongerAutomatic, null, false));
            workList.Items.Add(new(ProvisioningWay.FirewallWrite, reqTask, unchanged, null, false));
            workList.Items.Add(new(ProvisioningWay.FirewallWrite, reqTask, finished, null, true));

            int written = await CreateMiddlewareHandler(api).MarkAutomaticImplTasks(ticket, workList);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(written, Is.EqualTo(2));
                Assert.That(api.UpdatedImplTaskIds, Is.EqualTo(new List<long> { 10, 11 }));
                Assert.That(newlyAutomatic.IsImplementedAutomatically(), Is.True);
                Assert.That(newlyAutomatic.GetImplementedRuleUids(), Is.EqualTo(new List<string> { "uid-1" }), "the other bookkeeping values are kept");
                Assert.That(noLongerAutomatic.IsImplementedAutomatically(), Is.False);
                Assert.That(finished.IsImplementedAutomatically(), Is.False, "a finished task is left as it is");
            }
        }

        [Test]
        public async Task MarkAutomaticImplTasks_RefusedWrite_KeepsTheLoadedMark()
        {
            WfImplTask implTask = ImplTask(10, false);
            WfReqTask reqTask = ReqTask(1, implTask);
            WfTicket ticket = Ticket(reqTask);
            MarkRecordingApiConn api = new(ticket) { RefusesUpdates = true };
            ProvisioningWorkList workList = new();
            workList.Items.Add(new(ProvisioningWay.FirewallWrite, reqTask, implTask, null, false));

            int written = await CreateMiddlewareHandler(api).MarkAutomaticImplTasks(ticket, workList);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(written, Is.Zero);
                Assert.That(implTask.IsImplementedAutomatically(), Is.False);
            }
        }

        /// <summary>The provisioning goes on without the marks if they cannot be written, e.g. as the stored ticket is broken.</summary>
        [Test]
        public async Task MarkAutomaticImplTasks_BrokenStoredTicket_IsOnlyLogged()
        {
            WfImplTask implTask = ImplTask(10, false);
            WfReqTask reqTask = ReqTask(1, implTask);
            WfTicket ticket = Ticket(reqTask);
            WfTicket brokenStoredTicket = Ticket(new WfReqTask { Id = 1, TaskType = kTaskType, ImplementationTasks = null! });
            MarkRecordingApiConn api = new(brokenStoredTicket);
            ProvisioningWorkList workList = new();
            workList.Items.Add(new(ProvisioningWay.FirewallWrite, reqTask, implTask, null, false));
            WfHandler handler = CreateMiddlewareHandler(api);

            int written = await handler.MarkAutomaticImplTasks(ticket, workList);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(written, Is.Zero);
                Assert.That(api.UpdatedImplTaskIds, Is.Empty);
                Assert.That(implTask.IsImplementedAutomatically(), Is.False);
            }
        }

        [Test]
        public async Task MarkAutomaticImplTasks_NothingChanged_ReadsAndWritesNothing()
        {
            WfImplTask implTask = ImplTask(10, true);
            WfReqTask reqTask = ReqTask(1, implTask);
            WfTicket ticket = Ticket(reqTask);
            MarkRecordingApiConn api = new(ticket);
            ProvisioningWorkList workList = new();
            workList.Items.Add(new(ProvisioningWay.FirewallWrite, reqTask, implTask, null, false));

            WfHandler handler = CreateMiddlewareHandler(api);
            int queriesBefore = api.QueryCount;

            int written = await handler.MarkAutomaticImplTasks(ticket, workList);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(written, Is.Zero);
                Assert.That(api.QueryCount, Is.EqualTo(queriesBefore));
            }
        }

        [Test]
        public async Task ClearAutomaticImplementationMarks_RemovesOnlyTheMarksOfOpenTasks()
        {
            WfImplTask marked = ImplTask(10, true);
            WfImplTask unmarked = ImplTask(11, false);
            WfImplTask finished = ImplTask(12, true, kImplementedState);
            WfTicket ticket = Ticket(ReqTask(1, marked, unmarked, finished));
            MarkRecordingApiConn api = new(ticket);

            int cleared = await CreateMiddlewareHandler(api).ClearAutomaticImplementationMarks(ticket);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(cleared, Is.EqualTo(1));
                Assert.That(api.UpdatedImplTaskIds, Is.EqualTo(new List<long> { 10 }));
                Assert.That(marked.IsImplementedAutomatically(), Is.False);
                Assert.That(finished.IsImplementedAutomatically(), Is.True, "a finished task is not shown as written automatically anyway");
            }
        }

        [Test]
        public async Task ClearAutomaticImplementationMarks_OfOneTask_KeepsTheOtherMarks()
        {
            WfImplTask handedBack = ImplTask(10, true);
            WfImplTask stillAutomatic = ImplTask(11, true);
            WfTicket ticket = Ticket(ReqTask(1, handedBack, stillAutomatic));
            MarkRecordingApiConn api = new(ticket);

            int cleared = await CreateMiddlewareHandler(api).ClearAutomaticImplementationMarks(ticket, 10);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(cleared, Is.EqualTo(1));
                Assert.That(handedBack.IsImplementedAutomatically(), Is.False);
                Assert.That(stillAutomatic.IsImplementedAutomatically(), Is.True);
            }
        }

        [Test]
        public async Task ClearAutomaticImplementationMarks_BrokenTicket_IsOnlyLogged()
        {
            WfTicket ticket = Ticket(new WfReqTask { Id = 1, TaskType = kTaskType, ImplementationTasks = null! });
            MarkRecordingApiConn api = new(ticket);

            int cleared = await CreateMiddlewareHandler(api).ClearAutomaticImplementationMarks(ticket);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(cleared, Is.Zero);
                Assert.That(api.UpdatedImplTaskIds, Is.Empty);
            }
        }

        [Test]
        public void PersistImplTaskState_WithoutDatabase_WritesNothing()
        {
            WfImplTask implTask = ImplTask(10, true, kImplementedState);
            MethodInfo method = typeof(WfHandler).GetMethod("PersistImplTaskState", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingMethodException(nameof(WfHandler), "PersistImplTaskState");

            Assert.That(async () => await (Task)method.Invoke(new WfHandler(), [implTask, false, null, null])!, Throws.Nothing);
            Assert.That(implTask.IsImplementedAutomatically(), Is.True);
        }

        /// <summary>
        /// A task reaching the end state loses its mark, so that it is shown when set back to an open state later, e.g. a
        /// rejected task to be corrected; an open task keeps it.
        /// </summary>
        [TestCase(kImplementedState, true)]
        [TestCase(kOpenState, false)]
        public async Task PersistImplTaskState_MarkedTask_LosesTheMarkAtTheEndState(int stateId, bool cleared)
        {
            WfImplTask implTask = ImplTask(10, true, stateId);
            implTask.TicketId = kTicketId;
            WfTicket ticket = Ticket(ReqTask(1, implTask));
            MarkRecordingApiConn api = new(ticket);
            WfHandler handler = CreateMiddlewareHandler(api);
            MethodInfo method = typeof(WfHandler).GetMethod("PersistImplTaskState", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingMethodException(nameof(WfHandler), "PersistImplTaskState");

            await (Task)method.Invoke(handler, [implTask, false, null, null])!;

            using (Assert.EnterMultipleScope())
            {
                Assert.That(api.StateUpdates, Is.EqualTo(1));
                Assert.That(implTask.IsImplementedAutomatically(), Is.EqualTo(!cleared));
                Assert.That(api.UpdatedImplTaskIds, Has.Count.EqualTo(cleared ? 1 : 0));
            }
        }

        /// <summary>
        /// A task loaded before the firewall write answered, e.g. in the monitoring, loses its mark in the stored
        /// additional info: the rule uids stored since it was loaded are kept, and the loaded copy only takes the mark.
        /// </summary>
        [Test]
        public async Task PersistImplTaskState_LoadedBeforeTheRuleUidsWereStored_KeepsTheStoredValues()
        {
            WfImplTask loaded = ImplTask(10, true, kImplementedState);
            loaded.TicketId = kTicketId;
            WfImplTask stored = ImplTask(10, true);
            stored.SetImplementedRuleUids(["uid-1"]);
            MarkRecordingApiConn api = new(Ticket(ReqTask(1, stored)));
            WfHandler handler = CreateMiddlewareHandler(api);

            await InvokePersistImplTaskState(handler, loaded);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(api.WrittenAdditionalInfos, Has.Count.EqualTo(1));
                Assert.That(api.WrittenAdditionalInfos[0], Does.Contain("uid-1"));
                Assert.That(api.WrittenAdditionalInfos[0], Does.Not.Contain(AdditionalInfoKeys.ImplementedAutomatically));
                Assert.That(loaded.IsImplementedAutomatically(), Is.False);
                Assert.That(loaded.GetImplementedRuleUids(), Is.Empty, "the loaded copy only takes the mark");
            }
        }

        /// <summary>
        /// A task loaded before the provisioning marked it loses the stored mark at the end state, so that it is not
        /// hidden when the review sends it back to an open state.
        /// </summary>
        [Test]
        public async Task PersistImplTaskState_LoadedBeforeItWasMarked_ClearsTheStoredMark()
        {
            WfImplTask loaded = ImplTask(10, false, kImplementedState);
            loaded.TicketId = kTicketId;
            MarkRecordingApiConn api = new(Ticket(ReqTask(1, ImplTask(10, true))));
            WfHandler handler = CreateMiddlewareHandler(api);

            await InvokePersistImplTaskState(handler, loaded);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(api.UpdatedImplTaskIds, Is.EqualTo(new List<long> { 10 }));
                Assert.That(api.WrittenAdditionalInfos[0], Does.Not.Contain(AdditionalInfoKeys.ImplementedAutomatically));
            }
        }

        /// <summary>A mark already stored, e.g. by another handler, is not written again; the loaded copy takes it over.</summary>
        [Test]
        public async Task MarkAutomaticImplTasks_MarkAlreadyStored_WritesNothing()
        {
            WfImplTask loaded = ImplTask(10, false);
            WfReqTask reqTask = ReqTask(1, loaded);
            MarkRecordingApiConn api = new(Ticket(ReqTask(1, ImplTask(10, true))));
            ProvisioningWorkList workList = new();
            workList.Items.Add(new(ProvisioningWay.FirewallWrite, reqTask, loaded, null, false));

            int written = await CreateMiddlewareHandler(api).MarkAutomaticImplTasks(Ticket(reqTask), workList);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(written, Is.Zero);
                Assert.That(api.UpdatedImplTaskIds, Is.Empty);
                Assert.That(loaded.IsImplementedAutomatically(), Is.True);
            }
        }

        private static async Task InvokePersistImplTaskState(WfHandler handler, WfImplTask implTask)
        {
            MethodInfo method = typeof(WfHandler).GetMethod("PersistImplTaskState", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingMethodException(nameof(WfHandler), "PersistImplTaskState");
            await (Task)method.Invoke(handler, [implTask, false, null, null])!;
        }

        [Test]
        public void ImplementedAutomatically_RemovingTheMark_KeepsTheOtherValues()
        {
            WfImplTask implTask = ImplTask(10, true);
            implTask.SetImplementedRuleUids(["uid-1"]);

            implTask.SetImplementedAutomatically(false);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(implTask.IsImplementedAutomatically(), Is.False);
                Assert.That(implTask.GetImplementedRuleUids(), Is.EqualTo(new List<string> { "uid-1" }));
                Assert.That(implTask.AdditionalInfo, Does.Not.Contain(AdditionalInfoKeys.ImplementedAutomatically));
            }
        }

        [Test]
        public void ImplTaskStatesOf_TakesTheStoredTasksLeftOutOfTheLoadedTicket()
        {
            WfReqTask loaded = ReqTask(1, ImplTask(10, false, kImplementedState));
            WfTicket stored = Ticket(ReqTask(1, ImplTask(10, false), ImplTask(11, true)));
            MethodInfo method = typeof(WfHandler).GetMethod("ImplTaskStatesOf", BindingFlags.NonPublic | BindingFlags.Static)
                ?? throw new MissingMethodException(nameof(WfHandler), "ImplTaskStatesOf");

            List<int> states = (List<int>)method.Invoke(null, [loaded, stored])!;
            List<int> statesWithoutStoredTicket = (List<int>)method.Invoke(null, [loaded, null])!;

            List<int> expectedStates = [kImplementedState, kOpenState];
            using (Assert.EnterMultipleScope())
            {
                Assert.That(states, Is.EquivalentTo(expectedStates),
                    "the loaded state wins, the hidden open task keeps the request task open");
                Assert.That(statesWithoutStoredTicket, Is.EqualTo(new List<int> { kImplementedState }));
            }
        }

        /// <summary>Returns the ticket as stored and records the state and additional info writes.</summary>
        private sealed class MarkRecordingApiConn(WfTicket storedTicket) : SimulatedApiConnection
        {
            public List<long> UpdatedImplTaskIds { get; } = [];

            /// <summary>The additional info of each write, in the order of <see cref="UpdatedImplTaskIds"/>.</summary>
            public List<string> WrittenAdditionalInfos { get; } = [];

            public bool RefusesUpdates { get; init; }

            public int QueryCount { get; private set; }

            public int StateUpdates { get; private set; }

            public override Task<T> SendQueryAsync<T>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                ++QueryCount;
                if (query == RequestQueries.getTicketById && typeof(T) == typeof(WfTicket))
                {
                    return Task.FromResult((T)(object)storedTicket);
                }
                if (query == RequestQueries.updateImplementationTaskState)
                {
                    ++StateUpdates;
                    long stateTaskId = Convert.ToInt64(variables?.GetType().GetProperty("id")?.GetValue(variables));
                    return Task.FromResult((T)(object)new ReturnId { UpdatedIdLong = stateTaskId });
                }
                if (query == RequestQueries.updateImplementationTaskAdditionalInfo)
                {
                    long id = Convert.ToInt64(variables?.GetType().GetProperty("id")?.GetValue(variables));
                    UpdatedImplTaskIds.Add(id);
                    WrittenAdditionalInfos.Add(variables?.GetType().GetProperty("additionalInfo")?.GetValue(variables)?.ToString() ?? "");
                    return Task.FromResult((T)(object)new ReturnId { UpdatedIdLong = RefusesUpdates ? -1 : id });
                }
                if (typeof(T) == typeof(ReturnIdWrapper))
                {
                    // change history
                    return Task.FromResult((T)(object)new ReturnIdWrapper());
                }
                throw new AssertionException($"Unexpected query: {query}");
            }
        }
    }
}
