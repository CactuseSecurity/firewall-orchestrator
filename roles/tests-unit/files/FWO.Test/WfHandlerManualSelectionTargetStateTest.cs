using FWO.Data.Workflow;
using FWO.Services.Workflow;
using NUnit.Framework;
using static FWO.Test.WfHandlerSelectivePromotionTest;

namespace FWO.Test
{
    /// <summary>
    /// Tests the states the task selection "manual" of the auto-forward works with (#6023): a target state of the ticket
    /// is mapped to the state each request task follows it into, like in the promotion of the whole ticket, and a request
    /// task has to have passed the approval of its own task type.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class WfHandlerManualSelectionTargetStateTest
    {
        private const int kApprovalEndState = 99;
        private const int kDoneState = 250;
        private static readonly string kTaskType = WfTaskType.group_create.ToString();

        /// <summary>
        /// With a request task matrix deriving the state "done" from the ticket state "implemented", the implementation task
        /// a person implements and the request task without implementation tasks are promoted into "done", as the whole
        /// ticket would promote its request tasks.
        /// </summary>
        [Test]
        public async Task ManualSelection_TicketScope_MapsTheTicketStateThroughTheRequestTaskMatrix()
        {
            List<string> messages = [];
            WfHandler handler = CreateHandler(CreateApi(), messages, new());
            handler.StateMatrix(kTaskType).DerivedStates[kImplementedState] = kDoneState;
            WfTicket ticket = Ticket(handler, ReqTask(1, kOpenState, kManualManagementId), ReqTask(2, kOpenState));

            bool promoted = await handler.AutoPromote(ticket, WfObjectScopes.Ticket, kImplementedState, AutoPromoteTaskSelection.Manual);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(promoted, Is.True);
                Assert.That(ImplTaskState(handler.ActTicket, 10), Is.EqualTo(kDoneState));
                Assert.That(ReqTaskState(handler.ActTicket, 1), Is.EqualTo(kDoneState));
                Assert.That(ReqTaskState(handler.ActTicket, 2), Is.EqualTo(kDoneState), "promoted as a whole");
            }
        }

        /// <summary>
        /// In the request task scope the target is a state of the request task and is taken as it is.
        /// </summary>
        [Test]
        public async Task ManualSelection_RequestTaskScope_TakesTheTargetAsItIs()
        {
            List<string> messages = [];
            WfHandler handler = CreateHandler(CreateApi(), messages, new());
            handler.StateMatrix(kTaskType).DerivedStates[kImplementedState] = kDoneState;
            WfReqTask reqTask = ReqTask(1, kOpenState, kManualManagementId);
            WfTicket ticket = Ticket(handler, reqTask);
            handler.SetTicketEnv(ticket);

            bool promoted = await handler.AutoPromote(reqTask, WfObjectScopes.RequestTask, kImplementedState, AutoPromoteTaskSelection.Manual);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(promoted, Is.True);
                Assert.That(ImplTaskState(handler.ActTicket, 10), Is.EqualTo(kImplementedState));
            }
        }

        /// <summary>
        /// A request task has to have passed the approval of its own task type, whose end state may differ from the one of
        /// the ticket matrix: a request task past its own approval is promoted, one before it is not, with a warning in the
        /// log only.
        /// </summary>
        [TestCase(kOpenState + 1, kApprovalEndState, true)]
        [TestCase(kApprovalEndState, kOpenState + 1, false)]
        public async Task ManualSelection_RequestTaskScope_ChecksTheApprovalOfItsOwnTaskType(int ticketApprovalEndState, int taskApprovalEndState,
            bool expectedPromoted)
        {
            List<string> messages = [];
            WfHandler handler = CreateHandler(CreateApi(), messages, new());
            handler.MasterStateMatrix.ApprovalLowestEndState = ticketApprovalEndState;
            handler.StateMatrix(kTaskType).ApprovalLowestEndState = taskApprovalEndState;
            WfReqTask reqTask = ReqTask(1, kOpenState, kManualManagementId);
            WfTicket ticket = Ticket(handler, reqTask);
            handler.SetTicketEnv(ticket);

            bool promoted = await handler.AutoPromote(reqTask, WfObjectScopes.RequestTask, kImplementedState, AutoPromoteTaskSelection.Manual);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(promoted, Is.EqualTo(expectedPromoted));
                Assert.That(ImplTaskState(handler.ActTicket, 10), Is.EqualTo(expectedPromoted ? kImplementedState : kOpenState));
            }
        }
    }
}
