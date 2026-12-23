using FWO.Data.Workflow;
using FWO.Services.Workflow;
using NUnit.Framework;
using static FWO.Test.WfHandlerSelectivePromotionTest;

namespace FWO.Test
{
    /// <summary>
    /// Tests the promotion of a ticket into a state its request tasks follow into another state, as their matrix derives it
    /// from the ticket state: whether an implementation task keeps its request task back is decided by the state the
    /// request task is set to, not by the target state of the ticket.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class WfHandlerMappedTicketTargetTest
    {
        /// <summary>A state of the shared test matrix between "open" and "implemented".</summary>
        private const int kInWorkState = kOpenState + 1;

        private const string kBundleId = "bundle-1-2";

        /// <summary>
        /// Request task 1 has the manual task 10 and task 11 on an automatic target, both in work; FWO writes task 11 if
        /// asked. With mapping, the request task matrix derives "implemented" from the ticket state "in work". Bundled,
        /// request task 2 without implementation tasks forms a bundle with it.
        /// </summary>
        private static (WfHandler Handler, List<string> Messages, WfTicket Ticket) TicketWithTasksInWork(bool mapped, bool task11BeingWritten,
            bool bundled = false)
        {
            List<string> messages = [];
            WfHandler handler = CreateHandler(CreateApi(), messages, new());
            if (mapped)
            {
                handler.StateMatrix(kTaskType).DerivedStates[kInWorkState] = kImplementedState;
            }
            handler.userConfig.ReqConsiderBundling = bundled;
            WfReqTask reqTask = ReqTask(1, kOpenState, kManualManagementId, kAutomaticManagementId);
            reqTask.ImplementationTasks.ForEach(implTask => implTask.StateId = kInWorkState);
            reqTask.ImplementationTasks[1].SetImplementedAutomatically(task11BeingWritten);
            reqTask.ImplementationTasks[1].ProvisioningRunning = task11BeingWritten;
            List<WfReqTask> reqTasks = [reqTask];
            if (bundled)
            {
                reqTasks.Add(ReqTask(2, kOpenState));
                reqTasks.ForEach(task => task.SetAddInfo(AdditionalInfoKeys.FlowBundleId, kBundleId));
            }
            return (handler, messages, Ticket(handler, [.. reqTasks]));
        }

        /// <summary>
        /// A person promotes the ticket while FWO writes task 11. The ticket state "in work" sets the request task to
        /// "implemented", which task 11 has not reached, so the request task is held back like with the target
        /// "implemented" itself, and nothing is written. Without a task being written, the request task is set to the
        /// mapped state.
        /// </summary>
        [TestCase(kInWorkState, true, true, kOpenState)]
        [TestCase(kImplementedState, false, true, kOpenState)]
        [TestCase(kInWorkState, true, false, kImplementedState)]
        public async Task AllSelection_ImplTaskBeingWritten_IsComparedWithTheMappedTarget(int ticketTargetStateId, bool mapped, bool task11BeingWritten,
            int expectedReqTaskState)
        {
            (WfHandler handler, List<string> messages, WfTicket ticket) = TicketWithTasksInWork(mapped, task11BeingWritten);

            bool promoted = await handler.AutoPromote(ticket, WfObjectScopes.Ticket, ticketTargetStateId);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(promoted, Is.EqualTo(!task11BeingWritten));
                Assert.That(ReqTaskState(handler.ActTicket, 1), Is.EqualTo(expectedReqTaskState));
                Assert.That(messages, Has.Count.EqualTo(task11BeingWritten ? 1 : 0));
            }
        }

        /// <summary>
        /// The task selection "manual" promotes only the manual task 10, from "open" into the mapped state "implemented".
        /// Task 11 is on an automatic target, in work while FWO writes it, or completed. The request task follows both:
        /// the matrix derives "implemented" from "in work", but while task 11 is being written the request task stays open,
        /// and so does the ticket. Completed, task 11 lets the request task and the ticket finish; with the identity mapping
        /// the request task is in work.
        /// </summary>
        [TestCase(true, kInWorkState, true, kOpenState)]
        [TestCase(true, kImplementedState, false, kImplementedState)]
        [TestCase(false, kInWorkState, true, kInWorkState)]
        public async Task ManualSelection_ImplTaskBeingWritten_KeepsTheRequestTaskOpen(bool mapped, int task11State, bool task11BeingWritten,
            int expectedReqTaskState)
        {
            (WfHandler handler, _, WfTicket ticket) = TicketWithTasksInWork(mapped, task11BeingWritten);
            WfReqTask reqTask = ticket.Tasks.Single();
            reqTask.ImplementationTasks[0].StateId = kOpenState;
            reqTask.ImplementationTasks[1].StateId = task11State;

            bool promoted = await handler.AutoPromote(ticket, WfObjectScopes.Ticket, mapped ? kInWorkState : kImplementedState,
                AutoPromoteTaskSelection.Manual);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(promoted, Is.True);
                Assert.That(ImplTaskState(handler.ActTicket, 10), Is.EqualTo(kImplementedState));
                Assert.That(ImplTaskState(handler.ActTicket, 11), Is.EqualTo(task11State));
                Assert.That(ReqTaskState(handler.ActTicket, 1), Is.EqualTo(expectedReqTaskState));
                Assert.That(handler.ActTicket.StateId, expectedReqTaskState == kImplementedState
                    ? Is.EqualTo(kImplementedState)
                    : Is.LessThan(kImplementedState));
            }
        }

        /// <summary>
        /// Request task 2 of the bundle follows request task 1, whose task 11 is below the mapped state: it is held back
        /// with it instead of being set to "implemented" on its own.
        /// </summary>
        [Test]
        public async Task AllSelection_BundleMember_FollowsItsBundleByTheMappedTarget()
        {
            (WfHandler handler, List<string> messages, WfTicket ticket) = TicketWithTasksInWork(true, true, true);

            bool promoted = await handler.AutoPromote(ticket, WfObjectScopes.Ticket, kInWorkState);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(promoted, Is.False);
                Assert.That(handler.ActTicket.Tasks.Select(reqTask => reqTask.StateId), Is.All.EqualTo(kOpenState));
                Assert.That(messages, Has.Count.EqualTo(1));
            }
        }
    }
}
