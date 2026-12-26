using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Data;
using FWO.Data.Workflow;
using FWO.Services.Workflow;
using NUnit.Framework;
using static FWO.Test.WfHandlerSelectivePromotionTest;

namespace FWO.Test
{
    /// <summary>
    /// Tests the scope of a promotion by a person in a visibility based workflow: a person changes only what the person can
    /// see. Moving a request task decides its pending approvals, and its bundle moves with it, also when the person promotes
    /// one of its implementation tasks. So a person's promotion that would decide an approval the person cannot see, or move
    /// a request task of the bundle the person cannot see that has implementation tasks of its own, changes nothing, in every
    /// way of promoting. A request task of the bundle without implementation tasks of its own follows it in its state, also
    /// where the person cannot see it. Jobs and the actions of state events move all tasks, as documented for
    /// <see cref="WfHandler.BeginStateEventActions"/>.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class WfHandlerCallerScopeTest
    {
        private const string kBundleId = "bundle-1-2";
        private const int kPendingApprovalState = 50;
        private const long kLeaderId = 1;
        private const long kMemberId = 2;
        private const long kApprovalId = 7;
        private const long kImplTaskId = 10;
        private const string kUserDn = "uid=implementer,ou=users,dc=fworch,dc=internal";
        private const int kOtherHandlerId = 99;
        private const long kMemberImplTaskId = 20;

        /// <summary>The ways a person promotes request task 1 or its implementation task 10.</summary>
        internal enum PromotionMode
        {
            TicketAll,
            TicketManual,
            RequestTaskAll,
            RequestTaskManual,
            RequestTaskDialog,
            ImplTaskAutoForward,
            ImplTaskDialog
        }

        /// <summary>Who the pending approval 7 belongs to.</summary>
        internal enum ApprovalOwner
        {
            /// <summary>Request task 1, which has no bundle.</summary>
            RequestTask,
            /// <summary>Request task 2 of the bundle of request task 1.</summary>
            BundleMember,
            /// <summary>No request task: request task 1 and request task 2 of its bundle have no approvals.</summary>
            None
        }

        /// <summary>
        /// Request task 1 has the manual task 10. The pending approval 7 belongs to request task 1, or to request task 2 of
        /// its bundle, which has no implementation tasks. Tasks and approvals in the given states are visible only to the
        /// other group, as is the state "in work" (211) of the matrix.
        /// </summary>
        private static (WfHandler Handler, List<string> Messages, WfTicket Ticket) CreateTicket(HandlerOptions options, ApprovalOwner owner,
            int memberStateId, params int[] hiddenStates)
        {
            List<string> messages = [];
            WfHandler handler = CreateHandler(CreateApi(), messages, options);
            handler.userConfig.User.Dn = kUserDn;
            handler.userConfig.ReqConsiderBundling = true;
            StateMatrix reqTaskMatrix = handler.StateMatrix(kTaskType);
            reqTaskMatrix.PhaseActive[WorkflowPhases.approval] = true;
            reqTaskMatrix.StateVisibilityGroupIds[kPendingApprovalState] = [kVisibleGroupId];
            foreach (int hiddenState in hiddenStates)
            {
                reqTaskMatrix.StateVisibilityGroupIds[hiddenState] = [kHiddenGroupId];
            }
            WfReqTask leader = ReqTask(kLeaderId, kOpenState, kManualManagementId);
            WfReqTask approvalTask = leader;
            List<WfReqTask> reqTasks = [leader];
            if (owner != ApprovalOwner.RequestTask)
            {
                WfReqTask member = ReqTask(kMemberId, memberStateId);
                leader.SetAddInfo(AdditionalInfoKeys.FlowBundleId, kBundleId);
                member.SetAddInfo(AdditionalInfoKeys.FlowBundleId, kBundleId);
                reqTasks.Add(member);
                approvalTask = member;
            }
            if (owner != ApprovalOwner.None)
            {
                approvalTask.Approvals.Add(new WfApproval { Id = kApprovalId, TaskId = approvalTask.Id, StateId = kPendingApprovalState });
            }
            WfTicket ticket = Ticket(handler, [.. reqTasks]);
            handler.SetTicketEnv(ticket);
            return (handler, messages, ticket);
        }

        /// <summary>Promotes request task 1, or its implementation task 10, into "implemented" in the given mode.</summary>
        /// <returns>Whether something was promoted.</returns>
        private static async Task<bool> Promote(WfHandler handler, WfTicket ticket, PromotionMode mode)
        {
            WfReqTask leader = ticket.Tasks.Single(reqTask => reqTask.Id == kLeaderId);
            WfImplTask implTask = leader.ImplementationTasks.Single();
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
                case PromotionMode.RequestTaskDialog:
                    handler.SetReqTaskEnv(leader);
                    await handler.PromoteReqTask(new WfReqTask { Id = kLeaderId, StateId = kImplementedState });
                    return ReqTaskState(handler.ActTicket, kLeaderId) == kImplementedState;
                case PromotionMode.ImplTaskAutoForward:
                    return await handler.AutoPromote(implTask, WfObjectScopes.ImplementationTask, kImplementedState);
                default:
                    handler.SetImplTaskEnv(implTask);
                    await handler.PromoteImplTask(new WfStatefulObject { StateId = kImplementedState });
                    return ImplTaskState(handler.ActTicket, kImplTaskId) == kImplementedState;
            }
        }

        private static int ApprovalState(WfHandler handler)
        {
            return handler.ActTicket.Tasks.SelectMany(reqTask => reqTask.Approvals).Single(approval => approval.Id == kApprovalId).StateId;
        }

        private static void AssertNothingChanged(bool promoted, WfHandler handler, List<string> messages, int memberStateId = 0)
        {
            using (Assert.EnterMultipleScope())
            {
                Assert.That(promoted, Is.False);
                Assert.That(ReqTaskState(handler.ActTicket, kLeaderId), Is.EqualTo(kOpenState));
                Assert.That(ImplTaskState(handler.ActTicket, kImplTaskId), Is.EqualTo(kOpenState));
                Assert.That(handler.ActTicket.Tasks.SelectMany(reqTask => reqTask.Approvals).Select(approval => approval.StateId),
                    Is.All.EqualTo(kPendingApprovalState));
                if (memberStateId > 0)
                {
                    Assert.That(ReqTaskState(handler.ActTicket, kMemberId), Is.EqualTo(memberStateId));
                }
                Assert.That(messages, Is.EqualTo(new[] { WfHandler.kPromotionBeyondCallerTextKey }), "the person is told why");
            }
        }

        /// <summary>
        /// A person does not decide a pending approval of request task 1 the person cannot see: request task 1, its task 10
        /// and the approval stay where they are, and the person is told.
        /// </summary>
        [TestCase(PromotionMode.TicketAll)]
        [TestCase(PromotionMode.TicketManual)]
        [TestCase(PromotionMode.RequestTaskAll)]
        [TestCase(PromotionMode.RequestTaskManual)]
        [TestCase(PromotionMode.RequestTaskDialog)]
        [TestCase(PromotionMode.ImplTaskAutoForward)]
        [TestCase(PromotionMode.ImplTaskDialog)]
        public async Task PersonsPromotion_PendingApprovalTheUserCannotSee_HoldsTheRequestTaskBack(PromotionMode mode)
        {
            (WfHandler handler, List<string> messages, WfTicket ticket) =
                CreateTicket(new(VisibilityBased: true, SystemContext: true, ActsForCaller: true), ApprovalOwner.RequestTask, 0, kPendingApprovalState);

            bool promoted = await Promote(handler, ticket, mode);

            AssertNothingChanged(promoted, handler, messages);
        }

        /// <summary>
        /// A person who can see the pending approval of request task 1, by its state or as its approver, decides it with the
        /// promotion of request task 1.
        /// </summary>
        [TestCase(PromotionMode.TicketAll, false)]
        [TestCase(PromotionMode.TicketManual, false)]
        [TestCase(PromotionMode.RequestTaskAll, false)]
        [TestCase(PromotionMode.RequestTaskManual, false)]
        [TestCase(PromotionMode.RequestTaskDialog, false)]
        [TestCase(PromotionMode.ImplTaskAutoForward, false)]
        [TestCase(PromotionMode.ImplTaskDialog, false)]
        [TestCase(PromotionMode.TicketAll, true)]
        [TestCase(PromotionMode.ImplTaskDialog, true)]
        public async Task PersonsPromotion_PendingApprovalTheUserCanSee_IsDecided(PromotionMode mode, bool asApprover)
        {
            int[] hiddenStates = asApprover ? [kPendingApprovalState] : [];
            (WfHandler handler, List<string> messages, WfTicket ticket) =
                CreateTicket(new(VisibilityBased: true, SystemContext: true, ActsForCaller: true), ApprovalOwner.RequestTask, 0, hiddenStates);
            if (asApprover)
            {
                ticket.Tasks.Single().Approvals.Single().ApproverDn = kUserDn;
            }

            bool promoted = await Promote(handler, ticket, mode);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(promoted, Is.True);
                Assert.That(ReqTaskState(handler.ActTicket, kLeaderId), Is.EqualTo(kImplementedState));
                Assert.That(ApprovalState(handler), Is.GreaterThan(kPendingApprovalState), "decided with its request task");
                Assert.That(messages, Is.Empty);
            }
        }

        /// <summary>
        /// The actions of a state event and a job without a calling user move all tasks, so they decide the pending approval
        /// although the user cannot see it.
        /// </summary>
        [TestCase(PromotionMode.TicketAll, true)]
        [TestCase(PromotionMode.TicketAll, false)]
        [TestCase(PromotionMode.TicketManual, true)]
        [TestCase(PromotionMode.RequestTaskAll, true)]
        [TestCase(PromotionMode.RequestTaskManual, false)]
        [TestCase(PromotionMode.RequestTaskDialog, false)]
        [TestCase(PromotionMode.ImplTaskAutoForward, true)]
        [TestCase(PromotionMode.ImplTaskAutoForward, false)]
        [TestCase(PromotionMode.ImplTaskDialog, false)]
        public async Task StateEventOrJob_PendingApprovalTheUserCannotSee_IsDecided(PromotionMode mode, bool stateEvent)
        {
            HandlerOptions options = stateEvent
                ? new(VisibilityBased: true, SystemContext: true, ActsForCaller: true)
                : new(VisibilityBased: true, SystemContext: true);
            (WfHandler handler, _, WfTicket ticket) = CreateTicket(options, ApprovalOwner.RequestTask, 0, kPendingApprovalState);

            bool promoted;
            using (stateEvent ? handler.BeginStateEventActions() : null)
            {
                promoted = await Promote(handler, ticket, mode);
            }

            using (Assert.EnterMultipleScope())
            {
                Assert.That(promoted, Is.True);
                Assert.That(ReqTaskState(handler.ActTicket, kLeaderId), Is.EqualTo(kImplementedState));
                Assert.That(ApprovalState(handler), Is.GreaterThan(kPendingApprovalState));
            }
        }

        /// <summary>
        /// A pending approval of request task 1 that the loaded ticket leaves out is one the person cannot see: the stored
        /// ticket decides, and nothing is written.
        /// </summary>
        [TestCase(PromotionMode.TicketAll)]
        [TestCase(PromotionMode.TicketManual)]
        [TestCase(PromotionMode.RequestTaskAll)]
        [TestCase(PromotionMode.RequestTaskManual)]
        [TestCase(PromotionMode.RequestTaskDialog)]
        [TestCase(PromotionMode.ImplTaskAutoForward)]
        [TestCase(PromotionMode.ImplTaskDialog)]
        public async Task PersonsPromotion_PendingApprovalTheLoadedTicketLeavesOut_HoldsTheRequestTaskBack(PromotionMode mode)
        {
            (WfHandler handler, List<string> messages, WfTicket ticket) =
                CreateTicket(new(VisibilityBased: true, SystemContext: true, ActsForCaller: true), ApprovalOwner.RequestTask, 0);
            WfReqTask storedTask = ReqTask(kLeaderId, kOpenState, kManualManagementId);
            storedTask.Approvals.Add(new WfApproval { Id = kApprovalId, TaskId = kLeaderId, StateId = kPendingApprovalState });
            ticket.Tasks.Single().Approvals.Clear();
            WorkflowWriteCountingApiConn dbApi = new(ticket, [storedTask]);
            SetDbAccess(handler, dbApi);

            bool promoted = await Promote(handler, ticket, mode);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(promoted, Is.False);
                Assert.That(ReqTaskState(handler.ActTicket, kLeaderId), Is.EqualTo(kOpenState));
                Assert.That(ImplTaskState(handler.ActTicket, kImplTaskId), Is.EqualTo(kOpenState));
                Assert.That(dbApi.WrittenImplTaskCount, Is.Zero);
                Assert.That(dbApi.WrittenTicketStates, Is.Empty);
                Assert.That(messages, Is.EqualTo(new[] { WfHandler.kPromotionBeyondCallerTextKey }));
            }
        }

        /// <summary>
        /// Request task 2 of the bundle is already "implemented", in a state the person cannot see, with a pending approval:
        /// the bundle moves its pending approvals along with the states of its request tasks, so the person does not move the
        /// bundle, and request task 2 keeps its approval pending.
        /// </summary>
        [TestCase(PromotionMode.TicketAll)]
        [TestCase(PromotionMode.TicketManual)]
        [TestCase(PromotionMode.RequestTaskAll)]
        [TestCase(PromotionMode.RequestTaskManual)]
        [TestCase(PromotionMode.RequestTaskDialog)]
        [TestCase(PromotionMode.ImplTaskAutoForward)]
        [TestCase(PromotionMode.ImplTaskDialog)]
        public async Task PersonsPromotion_MemberAtTheTargetWithAPendingApprovalTheUserCannotSee_HoldsTheBundleBack(PromotionMode mode)
        {
            (WfHandler handler, List<string> messages, WfTicket ticket) = CreateTicket(new(VisibilityBased: true, SystemContext: true, ActsForCaller: true),
                ApprovalOwner.BundleMember, kImplementedState, kImplementedState, kPendingApprovalState);

            bool promoted = await Promote(handler, ticket, mode);

            AssertNothingChanged(promoted, handler, messages, kImplementedState);
        }

        /// <summary>
        /// The promotion of implementation task 10 lets request task 1 and its bundle follow. A person who cannot see the
        /// pending approval of request task 2 of the bundle does not promote task 10; a person who can see the whole bundle,
        /// a state event and a job move it as a whole, and the pending approval of request task 2 is decided with it.
        /// </summary>
        [TestCase(PromotionMode.ImplTaskAutoForward, false, false, false)]
        [TestCase(PromotionMode.ImplTaskDialog, false, false, false)]
        [TestCase(PromotionMode.ImplTaskAutoForward, true, false, true)]
        [TestCase(PromotionMode.ImplTaskDialog, true, false, true)]
        [TestCase(PromotionMode.ImplTaskAutoForward, false, true, true)]
        public async Task ImplTaskPromotion_PendingApprovalOfABundleMember_IsDecidedOnlyIfTheUserCanSeeIt(PromotionMode mode, bool memberVisible,
            bool stateEvent, bool expectedPromoted)
        {
            int memberStateId = memberVisible ? kOpenState : kHiddenState;
            int[] hiddenStates = memberVisible ? [] : [kPendingApprovalState];
            (WfHandler handler, List<string> messages, WfTicket ticket) = CreateTicket(new(VisibilityBased: true, SystemContext: true, ActsForCaller: true),
                ApprovalOwner.BundleMember, memberStateId, hiddenStates);

            bool promoted;
            using (stateEvent ? handler.BeginStateEventActions() : null)
            {
                promoted = await Promote(handler, ticket, mode);
            }

            if (!expectedPromoted)
            {
                AssertNothingChanged(promoted, handler, messages, memberStateId);
                return;
            }
            using (Assert.EnterMultipleScope())
            {
                Assert.That(promoted, Is.True);
                Assert.That(handler.ActTicket.Tasks.Select(reqTask => reqTask.StateId), Is.All.EqualTo(kImplementedState));
                Assert.That(ApprovalState(handler), Is.GreaterThan(kPendingApprovalState));
                Assert.That(messages, Is.Empty);
            }
        }

        /// <summary>
        /// Request task 2 of the bundle has no implementation tasks of its own and is in a state the person cannot see, as
        /// the middleware loads it for a button: it follows request task 1 in its state, in every way of promoting, and keeps
        /// its handler, as the person did not work on it.
        /// </summary>
        [TestCase(PromotionMode.TicketAll)]
        [TestCase(PromotionMode.TicketManual)]
        [TestCase(PromotionMode.RequestTaskAll)]
        [TestCase(PromotionMode.RequestTaskManual)]
        [TestCase(PromotionMode.RequestTaskDialog)]
        [TestCase(PromotionMode.ImplTaskAutoForward)]
        [TestCase(PromotionMode.ImplTaskDialog)]
        public async Task PersonsPromotion_LoadedMemberWithoutImplTasksTheUserCannotSee_FollowsItsBundle(PromotionMode mode)
        {
            (WfHandler handler, List<string> messages, WfTicket ticket) = CreateTicket(new(VisibilityBased: true, SystemContext: true, ActsForCaller: true),
                ApprovalOwner.None, kHiddenState);
            WfReqTask member = ticket.Tasks.Single(reqTask => reqTask.Id == kMemberId);
            member.CurrentHandler = new UiUser { DbId = kOtherHandlerId };

            bool promoted = await Promote(handler, ticket, mode);

            WfReqTask movedMember = handler.ActTicket.Tasks.Single(reqTask => reqTask.Id == kMemberId);
            using (Assert.EnterMultipleScope())
            {
                Assert.That(promoted, Is.True);
                Assert.That(ReqTaskState(handler.ActTicket, kLeaderId), Is.EqualTo(kImplementedState));
                Assert.That(movedMember.StateId, Is.EqualTo(kImplementedState), "follows its bundle");
                Assert.That(movedMember.CurrentHandler?.DbId, Is.EqualTo(kOtherHandlerId), "keeps its handler");
                Assert.That(messages, Is.Empty);
            }
        }

        /// <summary>
        /// Request task 2 of the bundle has no implementation tasks of its own and is in a state the person cannot see, so
        /// the UI does not load it: it follows request task 1 from the stored ticket, in every way of promoting, and keeps
        /// its handler.
        /// </summary>
        [TestCase(PromotionMode.TicketAll)]
        [TestCase(PromotionMode.TicketManual)]
        [TestCase(PromotionMode.RequestTaskAll)]
        [TestCase(PromotionMode.RequestTaskManual)]
        [TestCase(PromotionMode.RequestTaskDialog)]
        [TestCase(PromotionMode.ImplTaskAutoForward)]
        [TestCase(PromotionMode.ImplTaskDialog)]
        public async Task PersonsPromotion_MemberTheLoadedTicketLeavesOut_FollowsItsBundleFromTheStoredTicket(PromotionMode mode)
        {
            (WfHandler handler, List<string> messages, WfTicket ticket, StoredTicketApiConn dbApi) = UiTicketWithHiddenMember();

            bool promoted = await Promote(handler, ticket, mode);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(promoted, Is.True);
                Assert.That(ReqTaskState(handler.ActTicket, kLeaderId), Is.EqualTo(kImplementedState));
                Assert.That(dbApi.WrittenReqTasks, Does.ContainKey(kMemberId), "follows its bundle");
                Assert.That(dbApi.WrittenReqTasks.GetValueOrDefault(kMemberId), Is.EqualTo((kImplementedState, (int?)kOtherHandlerId)), "keeps its handler");
                Assert.That(dbApi.ReqTasksInHistory, Does.Contain(kMemberId), "the change is in the history, from the state stored before");
                Assert.That(handler.ActTicket.Tasks.Select(reqTask => reqTask.Id), Is.EqualTo(new[] { kLeaderId }), "stays hidden");
                Assert.That(messages, Is.Empty);
            }
        }

        /// <summary>
        /// Request task 2 of the bundle has an implementation task of its own and is in a state the person cannot see: it is
        /// not only following the bundle, so the person does not move the bundle, in every way of promoting.
        /// </summary>
        [TestCase(PromotionMode.TicketAll)]
        [TestCase(PromotionMode.TicketManual)]
        [TestCase(PromotionMode.RequestTaskAll)]
        [TestCase(PromotionMode.RequestTaskManual)]
        [TestCase(PromotionMode.RequestTaskDialog)]
        [TestCase(PromotionMode.ImplTaskAutoForward)]
        [TestCase(PromotionMode.ImplTaskDialog)]
        public async Task PersonsPromotion_MemberWithImplTasksTheUserCannotSee_HoldsTheBundleBack(PromotionMode mode)
        {
            (WfHandler handler, List<string> messages, WfTicket ticket) = CreateTicket(new(VisibilityBased: true, SystemContext: true, ActsForCaller: true),
                ApprovalOwner.None, kHiddenState);
            WfImplTask memberImplTask = new()
            {
                Id = kMemberImplTaskId,
                TicketId = kTicketId,
                ReqTaskId = kMemberId,
                TaskNumber = 1,
                TaskType = kTaskType,
                ManagementId = kManualManagementId,
                StateId = kHiddenState
            };
            memberImplTask.ResetStateChanged();
            ticket.Tasks.Single(reqTask => reqTask.Id == kMemberId).ImplementationTasks.Add(memberImplTask);

            bool promoted = await Promote(handler, ticket, mode);

            AssertNothingChanged(promoted, handler, messages, kHiddenState);
        }

        /// <summary>
        /// Request task 1 and its approval are in states the person cannot see, so there is nothing the person could promote:
        /// the person is told so, not that the promotion would change something hidden.
        /// </summary>
        [Test]
        public async Task PersonsPromotion_NothingVisible_TellsThatNoTaskIsVisible()
        {
            (WfHandler handler, List<string> messages, WfTicket ticket) = CreateTicket(new(VisibilityBased: true, SystemContext: true, ActsForCaller: true),
                ApprovalOwner.RequestTask, 0, kOpenState, kPendingApprovalState);

            bool promoted = await Promote(handler, ticket, PromotionMode.TicketAll);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(promoted, Is.False);
                Assert.That(messages, Is.EqualTo(new[] { WfHandler.kNoTasksToPromoteTextKey }));
            }
        }

        /// <summary>
        /// A person's promotion in the UI triggers the actions of a state event, e.g. a further auto-forward. They move all
        /// tasks, so request task 2 of the bundle, which the UI does not load, follows from the stored ticket in its state
        /// and keeps its handler.
        /// </summary>
        [TestCase(PromotionMode.TicketAll)]
        [TestCase(PromotionMode.TicketManual)]
        [TestCase(PromotionMode.RequestTaskAll)]
        [TestCase(PromotionMode.RequestTaskManual)]
        [TestCase(PromotionMode.ImplTaskAutoForward)]
        public async Task StateEventInTheUi_MemberTheLoadedTicketLeavesOut_FollowsItsBundleFromTheStoredTicket(PromotionMode mode)
        {
            (WfHandler handler, List<string> messages, WfTicket ticket, StoredTicketApiConn dbApi) = UiTicketWithHiddenMember();

            bool promoted;
            using (handler.BeginStateEventActions())
            {
                promoted = await Promote(handler, ticket, mode);
            }

            using (Assert.EnterMultipleScope())
            {
                Assert.That(promoted, Is.True);
                Assert.That(ReqTaskState(handler.ActTicket, kLeaderId), Is.EqualTo(kImplementedState));
                Assert.That(dbApi.WrittenReqTasks.GetValueOrDefault(kMemberId), Is.EqualTo((kImplementedState, (int?)kOtherHandlerId)), "follows, keeps its handler");
                Assert.That(dbApi.ReqTasksInHistory, Does.Contain(kMemberId), "the change is in the history, from the state stored before");
                Assert.That(messages, Is.Empty);
            }
        }

        /// <summary>
        /// The actions of a state event in the UI move request task 2 of the bundle, which the UI loaded, once: the stored
        /// version does not follow afterwards and so cannot undo what was written for the loaded one.
        /// </summary>
        [TestCase(PromotionMode.TicketAll)]
        [TestCase(PromotionMode.TicketManual)]
        [TestCase(PromotionMode.RequestTaskAll)]
        [TestCase(PromotionMode.RequestTaskManual)]
        [TestCase(PromotionMode.ImplTaskAutoForward)]
        public async Task StateEventInTheUi_LoadedMember_IsMovedOnce(PromotionMode mode)
        {
            (WfHandler handler, List<string> messages, WfTicket ticket) = CreateTicket(new(VisibilityBased: true), ApprovalOwner.None, kHiddenState);
            WfReqTask loadedMember = ticket.Tasks.Single(reqTask => reqTask.Id == kMemberId);
            StoredTicketApiConn dbApi = new(ticket, [.. ticket.Tasks]);
            SetDbAccess(handler, dbApi);

            bool promoted;
            using (handler.BeginStateEventActions())
            {
                promoted = await Promote(handler, ticket, mode);
            }

            using (Assert.EnterMultipleScope())
            {
                Assert.That(promoted, Is.True);
                Assert.That(dbApi.ReqTaskWriteCounts.GetValueOrDefault(kMemberId), Is.EqualTo(1));
                Assert.That(handler.ActTicket.Tasks.Single(reqTask => reqTask.Id == kMemberId), Is.SameAs(loadedMember));
                Assert.That(loadedMember.StateId, Is.EqualTo(kImplementedState));
                Assert.That(messages, Is.Empty);
            }
        }

        /// <summary>
        /// A person starts work on request task 1, or on its implementation task 10, in the UI: request task 2 of its bundle,
        /// which the UI does not load, starts with it in its state only, and keeps its handler; the person becomes the handler
        /// of the task they work on.
        /// </summary>
        /// <param name="onImplTask">Whether the person starts work on implementation task 10 instead of request task 1.</param>
        [TestCase(false)]
        [TestCase(true)]
        public async Task StartWork_MemberTheLoadedTicketLeavesOut_FollowsInItsStateOnly(bool onImplTask)
        {
            (WfHandler handler, List<string> messages, WfTicket ticket, StoredTicketApiConn dbApi) =
                UiTicketWithHiddenMember(onImplTask ? WorkflowPhases.implementation : WorkflowPhases.planning, true);
            // the only transition of the open state starts the work
            handler.StateMatrix(kTaskType).Matrix[kOpenState] = [kHiddenState];
            handler.ActStateMatrix = handler.StateMatrix(kTaskType);
            WfReqTask leader = ticket.Tasks.Single();

            WfTaskBase startedTask;
            if (onImplTask)
            {
                await handler.StartWorkOnImplTask(leader.ImplementationTasks.Single(), ObjAction.implement);
                startedTask = handler.ActImplTask;
            }
            else
            {
                await handler.StartWorkOnReqTask(leader, ObjAction.plan);
                startedTask = handler.ActReqTask;
            }

            using (Assert.EnterMultipleScope())
            {
                Assert.That(startedTask.StateId, Is.EqualTo(kHiddenState));
                Assert.That(startedTask.CurrentHandler?.Dn, Is.EqualTo(kUserDn));
                Assert.That(ReqTaskState(handler.ActTicket, kLeaderId), Is.EqualTo(kHiddenState));
                Assert.That(dbApi.WrittenReqTasks.GetValueOrDefault(kMemberId), Is.EqualTo((kHiddenState, (int?)kOtherHandlerId)), "follows, keeps its handler");
                Assert.That(dbApi.ReqTasksInHistory, Does.Contain(kMemberId), "the change is in the history, from the state stored before");
                Assert.That(handler.ActTicket.Tasks.Select(reqTask => reqTask.Id), Is.EqualTo(new[] { kLeaderId }), "stays hidden");
                Assert.That(messages, Is.Empty);
            }
        }

        /// <summary>
        /// A ticket as the UI of a person loads it: request task 1 of the bundle, which the person sees by its assignment, and
        /// request task 2, which the person cannot see (no implementation tasks, handled by another user), only stored.
        /// </summary>
        /// <param name="phase">Phase of the handler.</param>
        /// <param name="beforeStartWork">Whether the bundle is still open, before work on it starts.</param>
        private static (WfHandler Handler, List<string> Messages, WfTicket Ticket, StoredTicketApiConn DbApi)
            UiTicketWithHiddenMember(WorkflowPhases phase = WorkflowPhases.implementation, bool beforeStartWork = false)
        {
            int memberStateId = beforeStartWork ? kOpenState : kHiddenState;
            (WfHandler handler, List<string> messages, WfTicket ticket) = CreateTicket(new(Phase: phase, VisibilityBased: true), ApprovalOwner.None, memberStateId);
            if (beforeStartWork)
            {
                // the person sees request task 1 only by its assignment, so the open state does not show request task 2
                handler.StateMatrix(kTaskType).StateVisibilityGroupIds[kOpenState] = [kHiddenGroupId];
                ticket.Tasks.Single(reqTask => reqTask.Id == kLeaderId).AssignedGroup = kUserDn;
            }
            WfReqTask member = ticket.Tasks.Single(reqTask => reqTask.Id == kMemberId);
            member.CurrentHandler = new UiUser { DbId = kOtherHandlerId };
            ticket.Tasks.Remove(member);
            StoredTicketApiConn dbApi = new(ticket, [StoredCopyOf(ticket.Tasks.Single()), member]);
            SetDbAccess(handler, dbApi);
            return (handler, messages, ticket, dbApi);
        }

        /// <summary>A copy of a request task with copies of its implementation tasks and approvals, as read from the database.</summary>
        private static WfReqTask StoredCopyOf(WfReqTask reqTask)
        {
            return new(reqTask)
            {
                ImplementationTasks = [.. reqTask.ImplementationTasks.Select(implTask => new WfImplTask(implTask))],
                Approvals = [.. reqTask.Approvals.Select(approval => new WfApproval(approval))]
            };
        }

        /// <summary>
        /// Serves the stored ticket with copies of the given request tasks, in the state the live ticket was read in, and
        /// records the states, handlers and number of writes of the request tasks written and the request tasks with a change
        /// history entry.
        /// </summary>
        private sealed class StoredTicketApiConn(WfTicket liveTicket, List<WfReqTask> storedTasks) : SimulatedApiConnection
        {
            private readonly int storedTicketState = liveTicket.StateId;

            public Dictionary<long, (int State, int? HandlerId)> WrittenReqTasks { get; } = [];

            public Dictionary<long, int> ReqTaskWriteCounts { get; } = [];

            /// <summary>Request tasks with a change history entry: none is written if the stored and the new state are the same.</summary>
            public List<long> ReqTasksInHistory { get; } = [];

            public override Task<T> SendQueryAsync<T>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                if (query == RequestQueries.getTicketById && typeof(T) == typeof(WfTicket))
                {
                    return Task.FromResult((T)(object)new WfTicket { Id = liveTicket.Id, StateId = storedTicketState, Tasks = storedTasks.ConvertAll(StoredCopyOf) });
                }
                long updatedId = 1;
                if (query == RequestQueries.updateRequestTaskState)
                {
                    updatedId = Convert.ToInt64(Variable(variables, "id"));
                    WrittenReqTasks[updatedId] = (Convert.ToInt32(Variable(variables, "state")), (int?)Variable(variables, "handler"));
                    ReqTaskWriteCounts[updatedId] = ReqTaskWriteCounts.GetValueOrDefault(updatedId) + 1;
                }
                if (typeof(T) == typeof(ReturnId))
                {
                    return Task.FromResult((T)(object)new ReturnId { UpdatedIdLong = updatedId, AffectedRows = 1 });
                }
                if (typeof(T) == typeof(ReturnIdWrapper))
                {
                    // change history
                    if (Convert.ToInt32(Variable(variables, "objectType")) == (int)ChangeHistoryObjectType.RequestTask)
                    {
                        ReqTasksInHistory.Add(Convert.ToInt64(Variable(variables, "objectId")));
                    }
                    return Task.FromResult((T)(object)new ReturnIdWrapper());
                }
                throw new AssertionException($"Unexpected query: {query}");
            }

            private static object? Variable(object? variables, string name)
            {
                return variables?.GetType().GetProperty(name)?.GetValue(variables);
            }
        }
    }
}
