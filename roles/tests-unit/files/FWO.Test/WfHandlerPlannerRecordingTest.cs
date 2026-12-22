using FWO.Data.Workflow;
using FWO.Services.Workflow;
using NUnit.Framework;
using static FWO.Test.WfHandlerSelectivePromotionTest;

namespace FWO.Test
{
    /// <summary>
    /// Tests that the equivalent planning actions record the same planner, whether a user triggers them in the UI or by a
    /// configured workflow button executed for the user in the middleware, and so lead to the same four eyes decision in
    /// the review. The engine acting on its own behalf plans nothing.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class WfHandlerPlannerRecordingTest
    {
        private const string kPlannerDn = "cn=planner";
        private const long kReqTaskId = 1;

        /// <summary>Who triggers the planning action.</summary>
        public enum Trigger
        {
            /// <summary>A user in the UI.</summary>
            Ui,
            /// <summary>A configured workflow button, executed for the user in the middleware.</summary>
            Button,
            /// <summary>A job of the engine, acting on its own behalf.</summary>
            Job
        }

        /// <summary>Ways of promoting request task 1 or its implementation task 10 in the planning.</summary>
        public enum PlanningAction
        {
            TicketAll,
            TicketManual,
            RequestTaskAll,
            RequestTaskManual,
            RequestTaskDialog,
            ImplTaskAutoForward,
            ImplTaskDialog
        }

        /// <summary>
        /// Each planning action records the user as planner of request task 1, in the UI and by a button alike, so that the four
        /// eyes principle keeps the user from reviewing the ticket in both. A job records nobody, and nobody is kept from the
        /// review.
        /// </summary>
        /// <param name="action">The planning action.</param>
        /// <param name="trigger">Who triggers it.</param>
        [Test]
        public async Task PlanningAction_RecordsTheSamePlannerAndFourEyesDecision([Values] PlanningAction action, [Values] Trigger trigger)
        {
            List<string> messages = [];
            WfHandler handler = CreateHandler(CreateApi(), messages, new(Phase: WorkflowPhases.planning,
                SystemContext: trigger != Trigger.Ui, ActsForCaller: trigger == Trigger.Button));
            handler.userConfig.User.Dn = kPlannerDn;
            handler.MasterStateMatrix.PhaseActive[WorkflowPhases.planning] = true;
            WfTicket ticket = Ticket(handler, ReqTask(kReqTaskId, kOpenState, kManualManagementId));

            await Plan(handler, ticket, action);

            string expectedPlanner = trigger == Trigger.Job ? "" : kPlannerDn;
            WfReqTask reqTask = handler.ActTicket.Tasks.Single();
            Assert.That(reqTask.GetAddInfoValue(AdditionalInfoKeys.Planner), Is.EqualTo(expectedPlanner));

            // the same user then reviews the ticket
            handler.Phase = WorkflowPhases.review;
            handler.userConfig.ReqReviewFourEyes = true;
            using (Assert.EnterMultipleScope())
            {
                Assert.That(handler.IsUserBlockedByFourEyes(handler.ActTicket), Is.EqualTo(trigger != Trigger.Job));
                Assert.That(handler.IsBlockedByFourEyes(handler.ActTicket), Is.EqualTo(trigger != Trigger.Job));
                Assert.That(messages, Is.Empty);
            }
        }

        /// <summary>
        /// The task selection "manual" promotes request task 1 without implementation tasks as a whole: the user is recorded
        /// as its planner, in the UI and by a button alike; a job records nobody.
        /// </summary>
        /// <param name="ticketScope">Whether the ticket is promoted, else request task 1.</param>
        /// <param name="trigger">Who triggers it.</param>
        [Test]
        public async Task ManualSelection_RequestTaskWithoutImplTasks_RecordsThePlanner([Values] bool ticketScope, [Values] Trigger trigger)
        {
            WfHandler handler = CreateHandler(CreateApi(), [], new(Phase: WorkflowPhases.planning,
                SystemContext: trigger != Trigger.Ui, ActsForCaller: trigger == Trigger.Button));
            handler.userConfig.User.Dn = kPlannerDn;
            WfTicket ticket = Ticket(handler, ReqTask(kReqTaskId, kOpenState));
            WfStatefulObject promoted = ticketScope ? ticket : ticket.Tasks.Single();

            await handler.AutoPromote(promoted, ticketScope ? WfObjectScopes.Ticket : WfObjectScopes.RequestTask, kHiddenState,
                AutoPromoteTaskSelection.Manual);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(ReqTaskState(handler.ActTicket, kReqTaskId), Is.EqualTo(kHiddenState));
                Assert.That(handler.ActTicket.Tasks.Single().GetAddInfoValue(AdditionalInfoKeys.Planner), Is.EqualTo(trigger == Trigger.Job ? "" : kPlannerDn));
            }
        }

        /// <summary>Promotes request task 1, or its implementation task 10, into the state of the planning following "open".</summary>
        private static async Task Plan(WfHandler handler, WfTicket ticket, PlanningAction action)
        {
            WfReqTask reqTask = ticket.Tasks.Single();
            WfImplTask implTask = reqTask.ImplementationTasks.Single();
            switch (action)
            {
                case PlanningAction.TicketAll:
                    await handler.AutoPromote(ticket, WfObjectScopes.Ticket, kHiddenState);
                    break;
                case PlanningAction.TicketManual:
                    await handler.AutoPromote(ticket, WfObjectScopes.Ticket, kHiddenState, AutoPromoteTaskSelection.Manual);
                    break;
                case PlanningAction.RequestTaskAll:
                    await handler.AutoPromote(reqTask, WfObjectScopes.RequestTask, kHiddenState);
                    break;
                case PlanningAction.RequestTaskManual:
                    await handler.AutoPromote(reqTask, WfObjectScopes.RequestTask, kHiddenState, AutoPromoteTaskSelection.Manual);
                    break;
                case PlanningAction.RequestTaskDialog:
                    handler.SetReqTaskEnv(reqTask);
                    await handler.PromoteReqTask(new WfReqTask { Id = kReqTaskId, StateId = kHiddenState });
                    break;
                case PlanningAction.ImplTaskAutoForward:
                    await handler.AutoPromote(implTask, WfObjectScopes.ImplementationTask, kHiddenState);
                    break;
                default:
                    handler.SetImplTaskEnv(implTask);
                    await handler.PromoteImplTask(new WfStatefulObject { StateId = kHiddenState });
                    break;
            }
            Assert.That(ReqTaskState(handler.ActTicket, kReqTaskId), Is.EqualTo(kHiddenState), $"{action} plans request task 1");
        }
    }
}
