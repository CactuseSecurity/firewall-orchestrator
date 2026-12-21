using FWO.Data.Workflow;
using FWO.Services.Workflow;
using NUnit.Framework;
using static FWO.Test.WfHandlerSelectivePromotionTest;

namespace FWO.Test
{
    /// <summary>
    /// Tests the promotion of a bundle of request tasks by a person in a visibility based workflow: a bundle is moved as a
    /// whole, with the pending approvals of its request tasks, so a person moves it only if the person can see the approvals
    /// it decides. Otherwise no request task of the bundle and no approval of them is changed, in every mode of the
    /// promotion. Jobs and the actions of state events move all tasks, as documented for
    /// <see cref="WfHandler.BeginStateEventActions"/>. Request tasks without approvals, and those with implementation tasks of
    /// their own, are tested in <see cref="WfHandlerCallerScopeTest"/>.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class WfHandlerBundleVisibilityTest
    {
        private const string kBundleId = "bundle-1-2";
        private const int kPendingApprovalState = 50;
        private const long kLeaderId = 1;
        private const long kMemberId = 2;

        /// <summary>The ways a bundle can be promoted.</summary>
        internal enum PromotionMode
        {
            TicketAll,
            TicketManual,
            RequestTaskAll,
            RequestTaskManual,
            RequestTaskDialog
        }

        /// <summary>
        /// Request task 1 has the manual task 10. Request task 2 of its bundle has no implementation tasks and a pending
        /// approval; both are visible to the user, or in states of another group.
        /// </summary>
        private static (WfHandler Handler, List<string> Messages, WfTicket Ticket) BundleTicket(HandlerOptions options, bool memberVisible)
        {
            List<string> messages = [];
            WfHandler handler = CreateHandler(CreateApi(), messages, options);
            handler.userConfig.ReqConsiderBundling = true;
            StateMatrix reqTaskMatrix = handler.StateMatrix(kTaskType);
            reqTaskMatrix.PhaseActive[WorkflowPhases.approval] = true;
            reqTaskMatrix.StateVisibilityGroupIds[kPendingApprovalState] = [memberVisible ? kVisibleGroupId : kHiddenGroupId];
            WfReqTask leader = ReqTask(kLeaderId, kOpenState, kManualManagementId);
            WfReqTask member = ReqTask(kMemberId, memberVisible ? kOpenState : kHiddenState);
            member.Approvals.Add(new WfApproval { Id = 7, TaskId = kMemberId, StateId = kPendingApprovalState });
            leader.SetAddInfo(AdditionalInfoKeys.FlowBundleId, kBundleId);
            member.SetAddInfo(AdditionalInfoKeys.FlowBundleId, kBundleId);
            WfTicket ticket = Ticket(handler, leader, member);
            handler.SetTicketEnv(ticket);
            return (handler, messages, ticket);
        }

        /// <summary>Promotes the bundle into "implemented" in the given mode.</summary>
        /// <returns>Whether something was promoted.</returns>
        private static async Task<bool> Promote(WfHandler handler, WfTicket ticket, PromotionMode mode)
        {
            WfReqTask leader = ticket.Tasks.Single(reqTask => reqTask.Id == kLeaderId);
            switch (mode)
            {
                case PromotionMode.TicketAll:
                    return await handler.AutoPromote(ticket, WfObjectScopes.Ticket, kImplementedState);
                case PromotionMode.TicketManual:
                    return await handler.AutoPromote(ticket, WfObjectScopes.Ticket, kImplementedState, AutoPromoteTaskSelection.Manual);
                case PromotionMode.RequestTaskAll:
                    return await handler.AutoPromote(leader, WfObjectScopes.RequestTask, kImplementedState);
                case PromotionMode.RequestTaskManual:
                    return await handler.AutoPromote(leader, WfObjectScopes.RequestTask, kImplementedState, AutoPromoteTaskSelection.Manual);
                default:
                    handler.SetReqTaskEnv(leader);
                    await handler.PromoteReqTask(new WfReqTask { Id = kLeaderId, StateId = kImplementedState });
                    return ReqTaskState(handler.ActTicket, kLeaderId) == kImplementedState;
            }
        }

        private static int MemberApprovalState(WfHandler handler)
        {
            return handler.ActTicket.Tasks.Single(reqTask => reqTask.Id == kMemberId).Approvals.Single().StateId;
        }

        /// <summary>
        /// A person who cannot see request task 2 with its pending approval does not move the bundle in any mode, as that
        /// would decide the approval: request task 1 and its task 10 stay where they are, as does request task 2 with its
        /// approval, and the person is told.
        /// </summary>
        [TestCase(PromotionMode.TicketAll)]
        [TestCase(PromotionMode.TicketManual)]
        [TestCase(PromotionMode.RequestTaskAll)]
        [TestCase(PromotionMode.RequestTaskManual)]
        [TestCase(PromotionMode.RequestTaskDialog)]
        public async Task PersonsPromotion_MemberTheUserCannotSee_HoldsTheBundleBack(PromotionMode mode)
        {
            (WfHandler handler, List<string> messages, WfTicket ticket) =
                BundleTicket(new(VisibilityBased: true, SystemContext: true, ActsForCaller: true), false);

            bool promoted = await Promote(handler, ticket, mode);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(promoted, Is.False);
                Assert.That(ReqTaskState(handler.ActTicket, kLeaderId), Is.EqualTo(kOpenState));
                Assert.That(ImplTaskState(handler.ActTicket, 10), Is.EqualTo(kOpenState));
                Assert.That(ReqTaskState(handler.ActTicket, kMemberId), Is.EqualTo(kHiddenState));
                Assert.That(MemberApprovalState(handler), Is.EqualTo(kPendingApprovalState));
                Assert.That(messages, Is.EqualTo(new[] { WfHandler.kPromotionBeyondCallerTextKey }));
            }
        }

        /// <summary>
        /// A person who can see the whole bundle moves it in every mode: both request tasks reach "implemented", and the
        /// pending approval of request task 2 is decided with it.
        /// </summary>
        [TestCase(PromotionMode.TicketAll)]
        [TestCase(PromotionMode.TicketManual)]
        [TestCase(PromotionMode.RequestTaskAll)]
        [TestCase(PromotionMode.RequestTaskManual)]
        [TestCase(PromotionMode.RequestTaskDialog)]
        public async Task PersonsPromotion_BundleTheUserCanSee_IsMovedAsAWhole(PromotionMode mode)
        {
            (WfHandler handler, List<string> messages, WfTicket ticket) =
                BundleTicket(new(VisibilityBased: true, SystemContext: true, ActsForCaller: true), true);

            bool promoted = await Promote(handler, ticket, mode);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(promoted, Is.True);
                Assert.That(handler.ActTicket.Tasks.Select(reqTask => reqTask.StateId), Is.All.EqualTo(kImplementedState));
                Assert.That(MemberApprovalState(handler), Is.GreaterThan(kPendingApprovalState), "decided with its request task");
                Assert.That(messages, Is.Empty);
            }
        }

        /// <summary>
        /// The actions of a state event and a job without a calling user move all tasks, so they move the bundle as a whole,
        /// although the user cannot see request task 2.
        /// </summary>
        [TestCase(PromotionMode.TicketAll, true)]
        [TestCase(PromotionMode.TicketAll, false)]
        [TestCase(PromotionMode.TicketManual, true)]
        [TestCase(PromotionMode.TicketManual, false)]
        [TestCase(PromotionMode.RequestTaskAll, true)]
        [TestCase(PromotionMode.RequestTaskAll, false)]
        [TestCase(PromotionMode.RequestTaskManual, true)]
        [TestCase(PromotionMode.RequestTaskManual, false)]
        public async Task StateEventOrJob_MemberTheUserCannotSee_MovesTheBundle(PromotionMode mode, bool stateEvent)
        {
            HandlerOptions options = stateEvent
                ? new(VisibilityBased: true, SystemContext: true, ActsForCaller: true)
                : new(VisibilityBased: true, SystemContext: true);
            (WfHandler handler, _, WfTicket ticket) = BundleTicket(options, false);

            bool promoted;
            using (stateEvent ? handler.BeginStateEventActions() : null)
            {
                promoted = await Promote(handler, ticket, mode);
            }

            using (Assert.EnterMultipleScope())
            {
                Assert.That(promoted, Is.True);
                Assert.That(handler.ActTicket.Tasks.Select(reqTask => reqTask.StateId), Is.All.EqualTo(kImplementedState));
                Assert.That(MemberApprovalState(handler), Is.GreaterThan(kPendingApprovalState));
            }
        }
    }
}
