using FWO.Data.Workflow;
using FWO.Services.Workflow;
using NUnit.Framework;
using static FWO.Test.WfHandlerSelectivePromotionTest;

namespace FWO.Test
{
    /// <summary>
    /// Tests the promotion of a ticket by a person while FWO writes some of its implementation tasks to the firewall
    /// (#6040): whether the provisioning is writing a task is decided by the stored task, like in the promotion of a
    /// request task, as the page may have loaded the ticket before the provisioning marked the task or started, or before
    /// it stopped.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class WfHandlerTicketPromotionWhileProvisioningTest
    {
        private static void SetBeingWritten(WfImplTask implTask, bool beingWritten)
        {
            implTask.SetImplementedAutomatically(beingWritten);
            implTask.ProvisioningRunning = beingWritten;
        }

        /// <summary>
        /// Request task 1 has the manual task 10 and task 11 on an automatic target, loaded and stored each with its own
        /// state of the provisioning. A task the provisioning is writing by its stored version keeps its request task back in
        /// the implementation phase, so nothing is promoted and the person is told; a task it no longer writes does not,
        /// even if the page still shows it read-only.
        /// </summary>
        [TestCase(false, true, false)]
        [TestCase(true, false, true)]
        public async Task AllSelection_ImplementationPhase_DecidesByTheStoredTasks(bool loadedBeingWritten, bool storedBeingWritten, bool expectedPromoted)
        {
            List<string> messages = [];
            WfHandler handler = CreateHandler(CreateApi(), messages, new());
            WfReqTask loaded = ReqTask(1, kOpenState, kManualManagementId, kAutomaticManagementId);
            SetBeingWritten(loaded.ImplementationTasks[1], loadedBeingWritten);
            WfTicket ticket = Ticket(handler, loaded);
            WfReqTask stored = ReqTask(1, kOpenState, kManualManagementId, kAutomaticManagementId);
            SetBeingWritten(stored.ImplementationTasks[1], storedBeingWritten);
            SetDbAccess(handler, new WorkflowWriteCountingApiConn(ticket, [stored]));

            bool promoted = await handler.AutoPromote(ticket, WfObjectScopes.Ticket, kImplementedState);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(promoted, Is.EqualTo(expectedPromoted));
                Assert.That(ReqTaskState(handler.ActTicket, 1), Is.EqualTo(expectedPromoted ? kImplementedState : kOpenState));
                Assert.That(handler.ActTicket.StateId, Is.EqualTo(expectedPromoted ? kImplementedState : kOpenState));
                Assert.That(messages, Has.Count.EqualTo(expectedPromoted ? 0 : 1));
            }
        }
    }
}
