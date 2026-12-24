using FWO.Data.Workflow;
using FWO.Services.Workflow;
using NUnit.Framework;
using static FWO.Test.WfHandlerImplTaskCallerScopeTest;
using static FWO.Test.WfHandlerSelectivePromotionTest;

namespace FWO.Test
{
    /// <summary>
    /// Tests that a person's promotion of an existing ticket in the request phase, where all request tasks follow the
    /// ticket, is all or nothing: it does not change a request task the person cannot see, whether the ticket is
    /// auto-forwarded, in the UI or by a configured workflow button, promoted in the promotion dialog, or saved with a new
    /// state in the request editor. Jobs and the actions of state events move all request tasks.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class WfHandlerRequestPhaseCallerScopeTest
    {
        private const string kUserDn = "cn=caller";

        /// <summary>Ways of moving the ticket with its request tasks in the request phase.</summary>
        public enum EntryPoint
        {
            /// <summary>Its auto-forward.</summary>
            AutoForward,
            /// <summary>The promotion dialog of the request editor.</summary>
            PromoteDialog,
            /// <summary>"Save and promote" in the request editor.</summary>
            SaveAndPromote
        }

        /// <summary>
        /// In the request phase the ticket is auto-forwarded into "implemented"; its request task 1 is visible, request task 2
        /// is in a state the person cannot see, or visible as well. With request task 2 hidden, the person's promotion is
        /// refused and nothing is written; otherwise, and for a job and a state event, the ticket is promoted and both request
        /// tasks follow.
        /// </summary>
        [Test]
        public async Task TicketAutoForward_RequestTaskTheUserCannotSee_IsMovedOnlyWithoutAPerson([Values] bool task2Hidden, [Values] Caller caller)
        {
            Fixture fixture = new(caller, task2Hidden);

            bool promoted;
            using (caller == Caller.StateEvent ? fixture.Handler.BeginStateEventActions() : null)
            {
                promoted = await fixture.Promote(EntryPoint.AutoForward);
            }

            fixture.AssertAllOrNothing(promoted, !task2Hidden || caller is Caller.Job or Caller.StateEvent);
        }

        /// <summary>
        /// The same ticket as loaded in the UI, narrowed to what the person can see, is promoted into "implemented" through
        /// each entry point of the request editor: with request task 2 hidden every one refuses and writes nothing; with both
        /// request tasks visible every one promotes the ticket and both request tasks.
        /// </summary>
        [Test]
        public async Task RequestEditor_RequestTaskTheUserCannotSee_IsAllOrNothing([Values] EntryPoint entryPoint, [Values] bool task2Hidden)
        {
            Fixture fixture = new(Caller.Ui, task2Hidden);

            bool promoted = await fixture.Promote(entryPoint);

            fixture.AssertAllOrNothing(promoted, !task2Hidden);
        }

        /// <summary>
        /// A visibility based ticket in the request phase with the visible request task 1 and request task 2, in a state the
        /// person cannot see or visible as well. The UI does not load request task 2 if the person cannot see it.
        /// </summary>
        private sealed class Fixture
        {
            public WfHandler Handler { get; }

            private readonly WfTicket ticket;

            private readonly List<string> messages = [];

            private readonly WriteRecordingApiConn dbApi;

            public Fixture(Caller caller, bool task2Hidden)
            {
                Handler = CreateHandler(CreateApi(), messages, new(Phase: WorkflowPhases.request, VisibilityBased: true,
                    SystemContext: caller != Caller.Ui, ActsForCaller: caller is Caller.Button or Caller.StateEvent));
                Handler.userConfig.User.Dn = kUserDn;
                WfReqTask reqTask1 = ReqTask(1, kOpenState);
                WfReqTask reqTask2 = ReqTask(2, task2Hidden ? kHiddenState : kOpenState);
                List<WfReqTask> storedTasks = [StoredCopyOf(reqTask1), StoredCopyOf(reqTask2)];
                // the UI leaves out what the person cannot see
                ticket = caller == Caller.Ui && task2Hidden ? Ticket(Handler, reqTask1) : Ticket(Handler, reqTask1, reqTask2);
                ticket.Title = "request";
                dbApi = new(ticket, storedTasks);
                SetDbAccess(Handler, dbApi);
                Handler.SetTicketEnv(ticket);
            }

            /// <summary>Moves the ticket into "implemented" through the entry point, as the request editor does.</summary>
            /// <returns>Whether the ticket was promoted.</returns>
            public async Task<bool> Promote(EntryPoint entryPoint)
            {
                switch (entryPoint)
                {
                    case EntryPoint.AutoForward:
                        return await Handler.AutoPromote(ticket, WfObjectScopes.Ticket, kImplementedState);
                    case EntryPoint.PromoteDialog:
                        // the dialog sets the chosen state on the active ticket before it promotes it
                        ticket.StateId = kImplementedState;
                        return await Handler.PromoteTicketAndTasks(ticket);
                    default:
                        ticket.StateId = kImplementedState;
                        return await Handler.SaveTicket(ticket) != 0;
                }
            }

            /// <summary>
            /// Asserts that a refused promotion wrote nothing and left the ticket in the state it was read in, and that a
            /// permitted one promoted the ticket and every request task.
            /// </summary>
            public void AssertAllOrNothing(bool promoted, bool expectPromotion)
            {
                using (Assert.EnterMultipleScope())
                {
                    Assert.That(promoted, Is.EqualTo(expectPromotion));
                    Assert.That(ticket.StateId, Is.EqualTo(expectPromotion ? kImplementedState : kOpenState));
                    if (expectPromotion)
                    {
                        Assert.That(dbApi.WrittenTicketStates, Does.Contain(kImplementedState));
                        Assert.That(dbApi.WrittenReqTasks, Is.EquivalentTo(new Dictionary<long, int> { [1] = kImplementedState, [2] = kImplementedState }));
                        Assert.That(messages, Is.Empty);
                    }
                    else
                    {
                        Assert.That(dbApi.WroteAnything, Is.False, "a refused promotion writes nothing");
                        Assert.That(messages, Is.EqualTo(new[] { WfHandler.kPromotionBeyondCallerTextKey }));
                    }
                }
            }
        }
    }
}
