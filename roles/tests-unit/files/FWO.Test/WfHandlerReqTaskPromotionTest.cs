using FWO.Data.Workflow;
using FWO.Services.Workflow;
using NUnit.Framework;
using static FWO.Test.WfHandlerSelectivePromotionTest;

namespace FWO.Test
{
    /// <summary>
    /// Tests the promotion of a request task by a person while FWO writes some of its implementation tasks to the
    /// firewall (#6040): like in the promotion of the ticket, the request task may not pass a task the provisioning is
    /// writing, which the loaded ticket of an implementer leaves out. This holds for the promotion dialog and for the
    /// auto-forward button of a request task, which moves the request tasks of its bundle as well.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class WfHandlerReqTaskPromotionTest
    {
        /// <summary>
        /// The loaded request task 1 holds its manual task 10 only; stored, it has task 11 as well, which FWO writes while
        /// the provisioning of the ticket runs. Its promotion by the given handler is started.
        /// </summary>
        private static async Task<(WfHandler Handler, List<string> Messages)> PromoteReqTaskWithStoredTask(
            WorkflowPhases phase, bool storedTaskMarked, int storedTaskState = kOpenState, bool provisioningRunning = true)
        {
            List<string> messages = [];
            WfHandler handler = CreateHandler(CreateApi(), messages, new(Phase: phase));
            WfReqTask loadedReqTask = ReqTask(1, kOpenState, kManualManagementId);
            WfTicket ticket = Ticket(handler, loadedReqTask);
            WfReqTask storedReqTask = ReqTask(1, kOpenState, kManualManagementId, kAutomaticManagementId);
            storedReqTask.ImplementationTasks[1].StateId = storedTaskState;
            storedReqTask.ImplementationTasks[1].SetImplementedAutomatically(storedTaskMarked);
            storedReqTask.ImplementationTasks[1].ProvisioningRunning = provisioningRunning;
            SetDbAccess(handler, new WorkflowWriteCountingApiConn(ticket, [storedReqTask]));
            handler.SetTicketEnv(ticket);
            handler.SetReqTaskEnv(loadedReqTask);
            handler.DisplayPromoteReqTaskMode = true;

            await handler.PromoteReqTask(new WfReqTask { Id = loadedReqTask.Id, StateId = kImplementedState });
            return (handler, messages);
        }

        [Test]
        public async Task PromoteReqTask_TaskBeingWrittenAutomatically_IsRefused()
        {
            (WfHandler handler, List<string> messages) = await PromoteReqTaskWithStoredTask(WorkflowPhases.implementation, true);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(ReqTaskState(handler.ActTicket, 1), Is.EqualTo(kOpenState));
                Assert.That(handler.ActReqTask.StateId, Is.EqualTo(kOpenState));
                Assert.That(handler.DisplayPromoteReqTaskMode, Is.False);
            }
        }

        /// <summary>
        /// A task without mark, a marked task already finished, a marked task in the planning, which the provisioning does
        /// not write while it is planned, and a mark a stopped provisioning left behind let the request task be promoted.
        /// </summary>
        [TestCase(WorkflowPhases.implementation, false, kOpenState, true)]
        [TestCase(WorkflowPhases.implementation, true, kImplementedState, true)]
        [TestCase(WorkflowPhases.planning, true, kOpenState, true)]
        [TestCase(WorkflowPhases.implementation, true, kOpenState, false)]
        public async Task PromoteReqTask_NoTaskBeingWrittenAutomatically_IsPromoted(WorkflowPhases phase, bool storedTaskMarked, int storedTaskState,
            bool provisioningRunning)
        {
            (WfHandler handler, List<string> messages) = await PromoteReqTaskWithStoredTask(phase, storedTaskMarked, storedTaskState, provisioningRunning);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(messages, Is.Empty);
                Assert.That(ReqTaskState(handler.ActTicket, 1), Is.EqualTo(kImplementedState));
            }
        }

        /// <summary>
        /// Settings of an auto-forward of request task 1 with its manual task 10 into "implemented", run in the middleware
        /// (system context acting for the caller), like for the button of a person.
        /// </summary>
        /// <param name="StateEvent">Whether the auto-forward is an action of a state event instead of a button.</param>
        /// <param name="WrittenReqTaskId">The request task FWO writes an implementation task of: 1, or 2 bundled with 1.</param>
        /// <param name="Marked">Whether that task is marked as written automatically.</param>
        /// <param name="ProvisioningRunning">Whether the provisioning of the ticket runs.</param>
        private sealed record AutoForward(bool StateEvent, long WrittenReqTaskId, bool Marked = true, bool ProvisioningRunning = true);

        /// <summary>
        /// Runs the auto-forward. The request task FWO writes has its automatic task stored only, as on a page loaded before
        /// the task was planned; with request task 2, both request tasks form a bundle.
        /// </summary>
        private static async Task<(WfHandler Handler, List<string> Messages, WfReqTask ReqTask, bool Promoted)> RunAutoForward(AutoForward autoForward)
        {
            List<string> messages = [];
            WfHandler handler = CreateHandler(CreateApi(), messages, new(SystemContext: true, ActsForCaller: true));
            bool bundled = autoForward.WrittenReqTaskId != 1;
            handler.userConfig.ReqConsiderBundling = bundled;
            List<long> reqTaskIds = bundled ? [1, 2] : [1];
            List<WfReqTask> loadedReqTasks = [.. reqTaskIds.Select(id => ReqTask(id, kOpenState, kManualManagementId))];
            List<WfReqTask> storedReqTasks = [.. reqTaskIds.Select(id => id == autoForward.WrittenReqTaskId
                ? ReqTask(id, kOpenState, kManualManagementId, kAutomaticManagementId)
                : ReqTask(id, kOpenState, kManualManagementId))];
            if (bundled)
            {
                foreach (WfReqTask reqTask in loadedReqTasks.Concat(storedReqTasks))
                {
                    reqTask.SetAddInfo(AdditionalInfoKeys.FlowBundleId, "bundle-1-2");
                }
            }
            WfImplTask writtenTask = storedReqTasks.Single(reqTask => reqTask.Id == autoForward.WrittenReqTaskId).ImplementationTasks[1];
            writtenTask.SetImplementedAutomatically(autoForward.Marked);
            writtenTask.ProvisioningRunning = autoForward.ProvisioningRunning;
            WfTicket ticket = Ticket(handler, [.. loadedReqTasks]);
            SetDbAccess(handler, new WorkflowWriteCountingApiConn(ticket, storedReqTasks));
            handler.SetTicketEnv(ticket);

            bool promoted;
            using (autoForward.StateEvent ? handler.BeginStateEventActions() : null)
            {
                promoted = await handler.AutoPromote(loadedReqTasks[0], WfObjectScopes.RequestTask, kImplementedState);
            }
            return (handler, messages, loadedReqTasks[0], promoted);
        }

        /// <summary>
        /// The button of a person may not move the request task past a task FWO is writing, neither one of its own nor one
        /// of a request task of its bundle, which would follow it (F45): nothing is written, and the person is told.
        /// </summary>
        [TestCase(1)]
        [TestCase(2)]
        public async Task AutoForward_RequestTaskScope_ButtonPassingATaskBeingWritten_IsRefused(long writtenReqTaskId)
        {
            (WfHandler handler, List<string> messages, WfReqTask reqTask, bool promoted) = await RunAutoForward(new(false, writtenReqTaskId));

            using (Assert.EnterMultipleScope())
            {
                Assert.That(promoted, Is.False);
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(handler.ActTicket.Tasks.Select(task => task.StateId), Is.All.EqualTo(kOpenState));
                Assert.That(reqTask.StateId, Is.EqualTo(kOpenState), "the refused request task does not keep the target state");
                Assert.That(reqTask.StateChanged(), Is.False);
                Assert.That(handler.ActReqTask.StateId, Is.EqualTo(kOpenState));
            }
        }

        /// <summary>
        /// The auto-forward of a state event follows a state change and is not refused, as before. A task without mark and
        /// a mark a stopped provisioning left behind let the button promote the request task with its bundle.
        /// </summary>
        [TestCase(true, 1, true, true)]
        [TestCase(true, 2, true, true)]
        [TestCase(false, 2, false, true)]
        [TestCase(false, 2, true, false)]
        public async Task AutoForward_RequestTaskScope_StateEventOrNoTaskBeingWritten_IsPromoted(bool stateEvent, long writtenReqTaskId,
            bool marked, bool provisioningRunning)
        {
            (WfHandler handler, List<string> messages, _, bool promoted) =
                await RunAutoForward(new(stateEvent, writtenReqTaskId, marked, provisioningRunning));

            using (Assert.EnterMultipleScope())
            {
                Assert.That(promoted, Is.True);
                Assert.That(messages, Is.Empty);
                Assert.That(handler.ActTicket.Tasks.Select(task => task.StateId), Is.All.EqualTo(kImplementedState));
            }
        }
    }
}
