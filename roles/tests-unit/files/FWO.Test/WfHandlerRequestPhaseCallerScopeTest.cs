using FWO.Data.Workflow;
using FWO.Services.Workflow;
using NUnit.Framework;
using static FWO.Test.WfHandlerImplTaskCallerScopeTest;
using static FWO.Test.WfHandlerSelectivePromotionTest;

namespace FWO.Test
{
    /// <summary>
    /// Tests that a person's auto-forward of a ticket in the request phase, where all request tasks follow the ticket, does
    /// not change a request task the person cannot see, in the UI and by a configured workflow button alike. Jobs and the
    /// actions of state events move all request tasks.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class WfHandlerRequestPhaseCallerScopeTest
    {
        private const string kUserDn = "cn=caller";

        /// <summary>
        /// In the request phase the ticket is auto-forwarded into "implemented"; its request task 1 is visible, request task 2
        /// is in a state the person cannot see, or visible as well. With request task 2 hidden, the person's promotion is
        /// refused and the ticket keeps its state; otherwise, and for a job and a state event, the ticket is promoted and both
        /// request tasks follow.
        /// </summary>
        [Test]
        public async Task TicketAutoForward_RequestTaskTheUserCannotSee_IsMovedOnlyWithoutAPerson([Values] bool task2Hidden, [Values] Caller caller)
        {
            List<string> messages = [];
            WfHandler handler = CreateHandler(CreateApi(), messages, new(Phase: WorkflowPhases.request, VisibilityBased: true,
                SystemContext: caller != Caller.Ui, ActsForCaller: caller is Caller.Button or Caller.StateEvent));
            handler.userConfig.User.Dn = kUserDn;
            WfReqTask reqTask1 = ReqTask(1, kOpenState);
            WfReqTask reqTask2 = ReqTask(2, task2Hidden ? kHiddenState : kOpenState);
            List<WfReqTask> storedTasks = [StoredCopyOf(reqTask1), StoredCopyOf(reqTask2)];
            // the UI leaves out what the person cannot see
            WfTicket ticket = caller == Caller.Ui && task2Hidden ? Ticket(handler, reqTask1) : Ticket(handler, reqTask1, reqTask2);
            WriteRecordingApiConn dbApi = new(ticket, storedTasks);
            SetDbAccess(handler, dbApi);

            bool promoted;
            using (caller == Caller.StateEvent ? handler.BeginStateEventActions() : null)
            {
                promoted = await handler.AutoPromote(ticket, WfObjectScopes.Ticket, kImplementedState);
            }

            bool expectPromotion = !task2Hidden || caller is Caller.Job or Caller.StateEvent;
            using (Assert.EnterMultipleScope())
            {
                Assert.That(promoted, Is.EqualTo(expectPromotion));
                Assert.That(ticket.StateId, Is.EqualTo(expectPromotion ? kImplementedState : kOpenState), "a refused ticket holds the state it was read in");
                Assert.That(dbApi.WrittenReqTasks.GetValueOrDefault(1), Is.EqualTo(expectPromotion ? kImplementedState : 0));
                Assert.That(dbApi.WrittenReqTasks.GetValueOrDefault(2), Is.EqualTo(expectPromotion ? kImplementedState : 0));
                Assert.That(messages, expectPromotion ? Is.Empty : Is.EqualTo(new[] { WfHandler.kPromotionBeyondCallerTextKey }));
            }
        }
    }
}
