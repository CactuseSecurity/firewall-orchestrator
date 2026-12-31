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
    /// UI shows the open ones read-only while a request of their ticket carries the provisioning on (#6040).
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

        /// <summary>A handler of the UI for an implementer (or the given role), with database access through the given connection.</summary>
        private static WfHandler CreateUiHandlerWithDatabase(ApiConnection api, List<string> messages, string role = Roles.Implementer)
        {
            SimulatedUserConfig userConfig = new();
            userConfig.User.Roles = [role];
            WfHandler handler = new((_, _, message, _) => messages.Add(message), userConfig, new ClaimsPrincipal(), api, null!, WorkflowPhases.implementation);
            SetMatrix(handler);
            ActionHandler actionHandler = new(api, handler);
            actionHandler.Init([]).GetAwaiter().GetResult();
            handler.ActionHandler = actionHandler;
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, handler.userConfig, api, actionHandler, false, WorkflowPhases.implementation);
            typeof(WfHandler).GetField("dbAcc", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(handler, dbAccess);
            return handler;
        }

        private static void SetMatrix(WfHandler handler)
        {
            FieldInfo field = typeof(WfHandler).GetField("stateMatrixDict", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingFieldException(nameof(WfHandler), "stateMatrixDict");
            ((StateMatrixDict)field.GetValue(handler)!).Matrices[kTaskType] = CreateMatrix();
        }

        /// <summary>An implementation task as read while the provisioning of its ticket runs, unless stated otherwise.</summary>
        private static WfImplTask ImplTask(long id, bool automatic, int stateId = kOpenState, bool provisioningRunning = true)
        {
            WfImplTask implTask = new()
            {
                Id = id,
                ReqTaskId = id / 10,
                TaskNumber = (int)(id % 10) + 1,
                TaskType = kTaskType,
                StateId = stateId,
                ProvisioningRunning = provisioningRunning
            };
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

        /// <summary>
        /// The tickets of the implementation phase keep the tasks the provisioning writes, for every role: they are shown
        /// read-only instead of being left out.
        /// </summary>
        [TestCase(Roles.Implementer)]
        [TestCase(Roles.Admin)]
        [TestCase(Roles.Auditor)]
        public void TicketFilter_ImplementationPhase_KeepsTheTasksWrittenAutomatically(string role)
        {
            WfTicket ticket = Ticket(ReqTask(1, ImplTask(10, true), ImplTask(11, false)), ReqTask(2, ImplTask(20, true)));

            Func<WfTicket, bool>? filter = TicketFilter(CreateUiHandler(role));

            using (Assert.EnterMultipleScope())
            {
                Assert.That(filter == null || filter(ticket), Is.True);
                Assert.That(ImplTaskIds(ticket), Is.EquivalentTo(new List<long> { 10, 11, 20 }));
            }
        }

        /// <summary>
        /// Every role sees an open task the provisioning writes read-only in the implementation phase; a finished task, an
        /// unmarked one and one whose mark a stopped provisioning left behind can be worked on.
        /// </summary>
        [TestCase(Roles.Implementer)]
        [TestCase(Roles.Admin)]
        [TestCase(Roles.Auditor)]
        public void CanActOnImplTask_AnyRole_OpenTaskWrittenAutomaticallyIsReadOnly(string role)
        {
            WfHandler handler = CreateUiHandler(role);
            WfImplTask automatic = ImplTask(10, true);
            WfImplTask manual = ImplTask(11, false);
            WfImplTask finished = ImplTask(12, true, kImplementedState);
            WfImplTask leftBehind = ImplTask(13, true, provisioningRunning: false);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(handler.IsReadOnlyAsImplementedAutomatically(automatic), Is.True);
                Assert.That(handler.CanActOnImplTaskInCurrentPhase(automatic), Is.False, "no button starts or promotes it");
                Assert.That(handler.IsReadOnlyAsImplementedAutomatically(manual), Is.False);
                Assert.That(handler.CanActOnImplTaskInCurrentPhase(manual), Is.True);
                Assert.That(handler.IsReadOnlyAsImplementedAutomatically(finished), Is.False, "a finished task carries no label");
                Assert.That(handler.IsReadOnlyAsImplementedAutomatically(leftBehind), Is.False, "no request writes it");
                Assert.That(handler.CanActOnImplTaskInCurrentPhase(leftBehind), Is.True);
            }
        }

        /// <summary>A mark counts only on an open task while a request of its ticket carries the provisioning on.</summary>
        [TestCase(true, true, kOpenState, true)]
        [TestCase(true, false, kOpenState, false)]
        [TestCase(false, true, kOpenState, false)]
        [TestCase(true, true, kImplementedState, false)]
        public void IsBeingImplementedAutomatically_NeedsTheMarkARunningProvisioningAndAnOpenTask(bool marked, bool provisioningRunning, int stateId, bool expected)
        {
            WfImplTask implTask = ImplTask(10, marked, stateId, provisioningRunning);

            Assert.That(CreateUiHandler(Roles.Implementer).IsBeingImplementedAutomatically(implTask), Is.EqualTo(expected));
        }

        /// <summary>
        /// Additional info that is no string dictionary, e.g. written by an integration over the API, holds no mark: the
        /// task can be worked on instead of failing the page.
        /// </summary>
        [TestCase("{\"x\":1}")]
        [TestCase("not json")]
        public void IsReadOnlyAsImplementedAutomatically_MalformedAdditionalInfo_IsNotReadOnly(string additionalInfo)
        {
            WfImplTask malformed = ImplTask(11, false);
            malformed.AdditionalInfo = additionalInfo;
            WfHandler handler = CreateUiHandler(Roles.Implementer);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(malformed.IsImplementedAutomatically(), Is.False);
                Assert.That(handler.IsReadOnlyAsImplementedAutomatically(malformed), Is.False);
                Assert.That(handler.CanActOnImplTaskInCurrentPhase(malformed), Is.True);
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

            Assert.That(async () => await (Task)method.Invoke(new WfHandler(), [implTask, null, false, null, null])!, Throws.Nothing);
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

            await (Task)method.Invoke(handler, [implTask, null, false, null, null])!;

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

        /// <summary>
        /// The UI does not write the additional info, not even for an admin: a task a person finishes keeps its stored mark
        /// there, without an error; the middleware removes it when it runs the actions of the new state.
        /// </summary>
        [TestCase(Roles.Implementer)]
        [TestCase(Roles.Admin)]
        public async Task PersistImplTaskState_InTheUi_WritesNoMark(string role)
        {
            WfImplTask implTask = ImplTask(10, true, kImplementedState);
            implTask.TicketId = kTicketId;
            MarkRecordingApiConn api = new(Ticket(ReqTask(1, ImplTask(10, true))));
            List<string> messages = [];

            await InvokePersistImplTaskState(CreateUiHandlerWithDatabase(api, messages, role), implTask);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(api.StateUpdates, Is.EqualTo(1));
                Assert.That(api.UpdatedImplTaskIds, Is.Empty);
                Assert.That(messages, Is.Empty);
            }
        }

        /// <summary>Only a marked task that reached the end state of the implementation phase is handed back.</summary>
        [TestCase(true, kImplementedState, true)]
        [TestCase(true, kOpenState, false)]
        [TestCase(false, kImplementedState, false)]
        public async Task HandBackFinishedImplTask_RemovesOnlyTheMarkOfAFinishedTask(bool marked, int stateId, bool expected)
        {
            WfImplTask stored = ImplTask(10, marked, stateId);
            MarkRecordingApiConn api = new(Ticket(ReqTask(1, stored)));

            bool handedBack = await CreateMiddlewareHandler(api).HandBackFinishedImplTask(stored, kTicketId);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(handedBack, Is.EqualTo(expected));
                Assert.That(api.UpdatedImplTaskIds, Has.Count.EqualTo(expected ? 1 : 0));
            }
        }

        /// <summary>
        /// A task whose request task is still being planned is not marked, and loses a mark it still carries, as the
        /// planner works on it.
        /// </summary>
        [Test]
        public async Task MarkAutomaticImplTasks_TaskWaitingForPlanning_IsNotMarked()
        {
            WfImplTask unmarked = ImplTask(10, false);
            WfImplTask marked = ImplTask(11, true);
            WfReqTask reqTask = ReqTask(1, unmarked, marked);
            WfTicket ticket = Ticket(reqTask);
            MarkRecordingApiConn api = new(ticket);
            ProvisioningWorkList workList = new();
            workList.Items.Add(new(ProvisioningWay.FirewallWrite, reqTask, unmarked, null, false, WaitsForPlanning: true));
            workList.Items.Add(new(ProvisioningWay.FirewallWrite, reqTask, marked, null, false, WaitsForPlanning: true));

            int written = await CreateMiddlewareHandler(api).MarkAutomaticImplTasks(ticket, workList);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(written, Is.EqualTo(1));
                Assert.That(api.UpdatedImplTaskIds, Is.EqualTo(new List<long> { 11 }));
                Assert.That(unmarked.IsImplementedAutomatically(), Is.False);
                Assert.That(marked.IsImplementedAutomatically(), Is.False);
            }
        }

        /// <summary>
        /// A task of a request task in the work list without a firewall write of its own, e.g. as its request task is handed
        /// to an external ticket system as a whole since the settings changed, loses the mark an earlier run left; a task of
        /// a request task outside the work list keeps its mark.
        /// </summary>
        [Test]
        public async Task MarkAutomaticImplTasks_TaskWithoutAWriteOfItsOwn_LosesTheMarkOfAnEarlierRun()
        {
            WfImplTask handedOver = ImplTask(10, true);
            WfImplTask outside = ImplTask(20, true);
            WfReqTask externalReqTask = ReqTask(1, handedOver);
            WfTicket ticket = Ticket(externalReqTask, ReqTask(2, outside));
            MarkRecordingApiConn api = new(ticket);
            ProvisioningWorkList workList = new();
            workList.Items.Add(new(ProvisioningWay.ExternalTicketSystem, externalReqTask, null, FWO.Data.DeviceSpecificSettings.ExternalTicketSystemKind.TufinSecureChange, false));

            int written = await CreateMiddlewareHandler(api).MarkAutomaticImplTasks(ticket, workList);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(written, Is.EqualTo(1));
                Assert.That(api.UpdatedImplTaskIds, Is.EqualTo(new List<long> { 10 }));
                Assert.That(handedOver.IsImplementedAutomatically(), Is.False);
                Assert.That(outside.IsImplementedAutomatically(), Is.True);
            }
        }

        /// <summary>
        /// A task whose stored additional info is no JSON object of strings, e.g. written by an integration over the API,
        /// cannot be marked; the tasks after it are marked all the same.
        /// </summary>
        [Test]
        public async Task MarkAutomaticImplTasks_MalformedTask_MarksTheOthers()
        {
            const string kMalformed = "{\"ref\":1}";
            WfImplTask malformed = ImplTask(10, false);
            malformed.AdditionalInfo = kMalformed;
            WfImplTask second = ImplTask(11, false);
            WfImplTask third = ImplTask(12, false);
            WfReqTask reqTask = ReqTask(1, malformed, second, third);
            WfImplTask storedMalformed = ImplTask(10, false);
            storedMalformed.AdditionalInfo = kMalformed;
            MarkRecordingApiConn api = new(Ticket(ReqTask(1, storedMalformed, ImplTask(11, false), ImplTask(12, false))));
            ProvisioningWorkList workList = new();
            foreach (WfImplTask implTask in reqTask.ImplementationTasks)
            {
                workList.Items.Add(new(ProvisioningWay.FirewallWrite, reqTask, implTask, null, false));
            }

            int written = await CreateMiddlewareHandler(api).MarkAutomaticImplTasks(Ticket(reqTask), workList);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(written, Is.EqualTo(2));
                Assert.That(api.UpdatedImplTaskIds, Is.EqualTo(new List<long> { 11, 12 }));
                Assert.That(malformed.IsImplementedAutomatically(), Is.False);
                Assert.That(malformed.AdditionalInfo, Is.EqualTo(kMalformed), "left as it is");
                Assert.That(second.IsImplementedAutomatically(), Is.True);
                Assert.That(third.IsImplementedAutomatically(), Is.True);
            }
        }

        /// <summary>A task whose stored version cannot be read is not written, as its loaded additional info may be outdated.</summary>
        [Test]
        public async Task MarkAutomaticImplTasks_StoredTaskMissing_WritesNothing()
        {
            WfImplTask implTask = ImplTask(10, false);
            WfReqTask reqTask = ReqTask(1, implTask);
            MarkRecordingApiConn api = new(Ticket(ReqTask(1)));
            ProvisioningWorkList workList = new();
            workList.Items.Add(new(ProvisioningWay.FirewallWrite, reqTask, implTask, null, false));

            int written = await CreateMiddlewareHandler(api).MarkAutomaticImplTasks(Ticket(reqTask), workList);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(written, Is.Zero);
                Assert.That(api.UpdatedImplTaskIds, Is.Empty);
                Assert.That(implTask.IsImplementedAutomatically(), Is.False);
            }
        }

        /// <summary>
        /// A person may not change a task the page loaded before the provisioning marked it or started: the stored task
        /// counts, the loaded task takes its mark over and the person is told. An unmarked, a finished or an unreadable task
        /// is left to the person, as is one whose mark a stopped provisioning left behind.
        /// </summary>
        [TestCase(true, true, kOpenState, false, true)]
        [TestCase(false, true, kOpenState, false, false)]
        [TestCase(true, true, kImplementedState, false, false)]
        [TestCase(true, true, kOpenState, true, false)]
        [TestCase(true, false, kOpenState, false, false)]
        public async Task RefusesAsImplementedAutomatically_DecidesByTheStoredTask(bool storedMarked, bool storedRunning, int storedState, bool readFails,
            bool expected)
        {
            WfImplTask loaded = ImplTask(10, false, provisioningRunning: false);
            MarkRecordingApiConn api = new(Ticket(ReqTask(1, ImplTask(10, storedMarked, storedState, storedRunning)))) { FailsImplTaskRead = readFails };
            List<string> messages = [];
            WfHandler handler = CreateUiHandlerWithDatabase(api, messages);

            bool refused = await handler.RefusesAsImplementedAutomatically(loaded);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(refused, Is.EqualTo(expected));
                Assert.That(handler.IsReadOnlyAsImplementedAutomatically(loaded), Is.EqualTo(expected), "the loaded task is shown read-only");
                Assert.That(messages, Has.Count.EqualTo(expected ? 1 : 0));
            }
        }

        /// <summary>The middleware and other phases do not read the stored mark for a person.</summary>
        [Test]
        public async Task RefusesAsImplementedAutomatically_InTheMiddleware_ReadsNothing()
        {
            MarkRecordingApiConn api = new(Ticket(ReqTask(1, ImplTask(10, true))));
            WfHandler handler = CreateMiddlewareHandler(api);
            int queriesBefore = api.QueryCount;

            bool refused = await handler.RefusesAsImplementedAutomatically(ImplTask(10, false));

            using (Assert.EnterMultipleScope())
            {
                Assert.That(refused, Is.False);
                Assert.That(api.QueryCount, Is.EqualTo(queriesBefore));
            }
        }

        /// <summary>
        /// A person promoting a task marked since the page was loaded, or whose provisioning started since, changes nothing.
        /// </summary>
        [TestCase(false, true)]
        [TestCase(true, false)]
        public async Task PromoteImplTask_TaskWrittenAutomaticallySinceThePageWasLoaded_IsRefused(bool loadedMarked, bool loadedRunning)
        {
            WfImplTask loaded = ImplTask(10, loadedMarked, provisioningRunning: loadedRunning);
            WfReqTask reqTask = ReqTask(1, loaded);
            WfTicket ticket = Ticket(reqTask);
            MarkRecordingApiConn api = new(Ticket(ReqTask(1, ImplTask(10, true))));
            List<string> messages = [];
            WfHandler handler = CreateUiHandlerWithDatabase(api, messages);
            handler.SetTicketEnv(ticket);
            handler.SetReqTaskEnv(reqTask);
            handler.TrySetImplTaskEnv(loaded);

            await handler.PromoteImplTask(new WfStatefulObject { StateId = kImplementedState });

            using (Assert.EnterMultipleScope())
            {
                Assert.That(handler.ActImplTask.StateId, Is.EqualTo(kOpenState));
                Assert.That(api.StateUpdates, Is.Zero);
                Assert.That(messages, Has.Count.EqualTo(1));
            }
        }

        /// <summary>
        /// "Continue" on a task the provisioning has marked since the page was loaded only shows it: the person does not take
        /// it over from its handler and is told. An unmarked task is taken over.
        /// </summary>
        [TestCase(true)]
        [TestCase(false)]
        public async Task ContinueImplPhase_TaskWrittenAutomaticallySinceThePageWasLoaded_IsNotTakenOver(bool storedMarked)
        {
            UiUser otherHandler = new() { DbId = 99, Name = "other", Dn = "uid=other,ou=users,dc=fworch,dc=internal" };
            WfImplTask loaded = ImplTask(10, false, provisioningRunning: false);
            loaded.CurrentHandler = otherHandler;
            WfReqTask reqTask = ReqTask(1, loaded);
            MarkRecordingApiConn api = new(Ticket(ReqTask(1, ImplTask(10, storedMarked))));
            List<string> messages = [];
            WfHandler handler = CreateUiHandlerWithDatabase(api, messages);
            handler.SetTicketEnv(Ticket(reqTask));
            handler.SetReqTaskEnv(reqTask);

            await handler.ContinueImplPhase(loaded);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(api.StateUpdates, Is.EqualTo(storedMarked ? 0 : 1));
                Assert.That(handler.ActImplTask.CurrentHandler, Is.SameAs(storedMarked ? otherHandler : handler.userConfig.User));
                Assert.That(messages, Has.Count.EqualTo(storedMarked ? 1 : 0));
                Assert.That(handler.IsReadOnlyAsImplementedAutomatically(handler.ActImplTask), Is.EqualTo(storedMarked));
            }
        }

        /// <summary>
        /// Assigning a task the provisioning has marked since the page was loaded stores nothing, and the task takes its stored
        /// group back from the one the assign dialog set. An unmarked task is assigned.
        /// </summary>
        [TestCase(true)]
        [TestCase(false)]
        public async Task AssignImplTaskGroup_TaskWrittenAutomaticallySinceThePageWasLoaded_KeepsTheStoredGroup(bool storedMarked)
        {
            const string kStoredGroup = "cn=stored,ou=groups,dc=fworch,dc=internal";
            const string kNewGroup = "cn=new,ou=groups,dc=fworch,dc=internal";
            WfImplTask loaded = ImplTask(10, false, provisioningRunning: false);
            loaded.AssignedGroup = kStoredGroup;
            WfReqTask reqTask = ReqTask(1, loaded);
            WfImplTask stored = ImplTask(10, storedMarked);
            stored.AssignedGroup = kStoredGroup;
            MarkRecordingApiConn api = new(Ticket(ReqTask(1, stored)));
            List<string> messages = [];
            WfHandler handler = CreateUiHandlerWithDatabase(api, messages);
            handler.SetTicketEnv(Ticket(reqTask));
            handler.SetReqTaskEnv(reqTask);
            handler.SelectImplTaskPopUp(loaded, ObjAction.displayAssign);
            // as the assign dialog does before it assigns
            handler.ActImplTask.AssignedGroup = kNewGroup;

            await handler.AssignImplTaskGroup(handler.ActImplTask);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(api.StateUpdates, Is.EqualTo(storedMarked ? 0 : 1));
                Assert.That(handler.ActImplTask.AssignedGroup, Is.EqualTo(storedMarked ? kStoredGroup : kNewGroup));
                Assert.That(messages, Has.Count.EqualTo(storedMarked ? 1 : 0));
                Assert.That(handler.DisplayAssignImplTaskMode, Is.False);
            }
        }

        /// <summary>Assigning back a task the provisioning has marked since the page was loaded leaves it as it is.</summary>
        [Test]
        public async Task AssignImplTaskBack_TaskWrittenAutomaticallySinceThePageWasLoaded_IsLeftAsItIs()
        {
            const string kAssignedGroup = "cn=assigned,ou=groups,dc=fworch,dc=internal";
            WfImplTask loaded = ImplTask(10, false, provisioningRunning: false);
            loaded.AssignedGroup = kAssignedGroup;
            loaded.RecentHandler = new UiUser { DbId = 98, Name = "recent", Dn = "uid=recent,ou=users,dc=fworch,dc=internal" };
            WfReqTask reqTask = ReqTask(1, loaded);
            MarkRecordingApiConn api = new(Ticket(ReqTask(1, ImplTask(10, true))));
            List<string> messages = [];
            WfHandler handler = CreateUiHandlerWithDatabase(api, messages);
            handler.SetTicketEnv(Ticket(reqTask));
            handler.SetReqTaskEnv(reqTask);
            handler.SelectImplTaskPopUp(loaded, ObjAction.displayAssign);

            await handler.AssignImplTaskBack();

            using (Assert.EnterMultipleScope())
            {
                Assert.That(api.StateUpdates, Is.Zero);
                Assert.That(handler.ActImplTask.AssignedGroup, Is.EqualTo(kAssignedGroup));
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(handler.DisplayAssignImplTaskMode, Is.False);
            }
        }

        private static async Task InvokePersistImplTaskState(WfHandler handler, WfImplTask implTask)
        {
            MethodInfo method = typeof(WfHandler).GetMethod("PersistImplTaskState", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingMethodException(nameof(WfHandler), "PersistImplTaskState");
            await (Task)method.Invoke(handler, [implTask, null, false, null, null])!;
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
                    "the loaded state wins, the open task left out of the loaded ticket keeps the request task open");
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

            /// <summary>Whether reading the stored mark of a single implementation task fails.</summary>
            public bool FailsImplTaskRead { get; init; }

            public override Task<T> SendQueryAsync<T>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                ++QueryCount;
                if (query == RequestQueries.getTicketById && typeof(T) == typeof(WfTicket))
                {
                    return Task.FromResult((T)(object)storedTicket);
                }
                if (query == RequestQueries.getImplTaskAdditionalInfo)
                {
                    if (FailsImplTaskRead)
                    {
                        throw new InvalidOperationException("The query failed.");
                    }
                    long readId = Convert.ToInt64(variables?.GetType().GetProperty("id")?.GetValue(variables));
                    List<WfImplTask> found = [.. storedTicket.Tasks.SelectMany(reqTask => reqTask.ImplementationTasks).Where(implTask => implTask.Id == readId)];
                    return Task.FromResult((T)(object)found);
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
