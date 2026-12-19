using FWO.Data.Workflow;
using FWO.Services.Workflow;
using NUnit.Framework;
using static FWO.Test.WfHandlerSelectivePromotionTest;

namespace FWO.Test
{
    /// <summary>
    /// Tests the promotion of a request task by a person while FWO writes some of its implementation tasks to the
    /// firewall (#6040): like in the promotion of the ticket, the request task may not pass a task the provisioning is
    /// writing, which the loaded ticket of an implementer leaves out.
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
    }
}
