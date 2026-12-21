using FWO.Data.Workflow;
using FWO.Services.Workflow;
using NUnit.Framework;
using static FWO.Test.WfHandlerImplTaskCallerScopeTest;
using static FWO.Test.WfHandlerSelectivePromotionTest;

namespace FWO.Test
{
    /// <summary>
    /// Tests that a person's promotion of implementation tasks checks the request task and the request tasks of its bundle in
    /// the state they end up in, not in the target state: the request task follows its implementation tasks into the state
    /// it derives from them, which may be above or below the target state, and its bundle follows it.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class WfHandlerResultingStateCallerScopeTest
    {
        private const string kBundleId = "bundle-1-2";
        private const int kInWorkState = 230;
        private const int kHiddenInWorkState = 240;
        private const long kPromotedImplTaskId = 10;
        private const string kUserDn = "cn=caller";

        /// <summary>Ways of promoting implementation task 10 of request task 1 into "in work".</summary>
        public enum Promotion
        {
            RequestTaskManual,
            ImplTaskAutoForward
        }

        /// <summary>
        /// Request task 1 has the manual task 10 in "open"; request task 2 of its bundle, with its own task 20 FWO writes, is in a state
        /// between "in work" and "implemented" the person cannot see. Task 10 is promoted into "in work", from which the matrix
        /// derives "implemented" for request task 1, so request task 2 would follow into "implemented" although it is above
        /// the target state. The person's promotion is refused, in the UI and by a button alike; a job and a state event
        /// promote, and request task 2 follows.
        /// </summary>
        [Test]
        public async Task RequestTaskEndingAboveTheTarget_MovesTheHiddenBundleOnlyWithoutAPerson([Values] Promotion promotion, [Values] Caller caller)
        {
            Fixture fixture = new(caller, kHiddenInWorkState, withAutomaticTask: false);
            fixture.Matrix.DerivedStates[kInWorkState] = kImplementedState;

            bool promoted = await fixture.Run(promotion);

            bool expectWrite = caller is Caller.Job or Caller.StateEvent;
            using (Assert.EnterMultipleScope())
            {
                Assert.That(promoted, Is.EqualTo(expectWrite));
                Assert.That(fixture.DbApi.WrittenImplTasks.GetValueOrDefault(kPromotedImplTaskId), Is.EqualTo(expectWrite ? kInWorkState : 0));
                Assert.That(fixture.DbApi.WrittenReqTasks.GetValueOrDefault(1), Is.EqualTo(expectWrite ? kImplementedState : 0));
                Assert.That(fixture.DbApi.WrittenReqTasks.GetValueOrDefault(2), Is.EqualTo(expectWrite ? kImplementedState : 0));
                Assert.That(fixture.Messages, expectWrite ? Is.Empty : Is.EqualTo(new[] { WfHandler.kPromotionBeyondCallerTextKey }));
            }
        }

        /// <summary>
        /// Request task 1 has the manual task 10 and the task 11 FWO writes, both in "open"; request task 2 of its bundle, with
        /// its own task 20 FWO writes, is in a state between "open" and "in work" the person cannot see. Task 10 is promoted into "in
        /// work", but request task 1 stays in "open" with task 11, so request task 2 does not follow although it is below the
        /// target state. Nothing the person cannot see changes, so everyone promotes.
        /// </summary>
        [Test]
        public async Task RequestTaskStayingBelowTheTarget_LeavesTheHiddenBundleAlone([Values] Promotion promotion, [Values] Caller caller)
        {
            Fixture fixture = new(caller, kHiddenState, withAutomaticTask: true);

            bool promoted = await fixture.Run(promotion);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(promoted, Is.True);
                Assert.That(fixture.DbApi.WrittenImplTasks.GetValueOrDefault(kPromotedImplTaskId), Is.EqualTo(kInWorkState));
                Assert.That(fixture.DbApi.WrittenReqTasks.GetValueOrDefault(1, kOpenState), Is.EqualTo(kOpenState));
                Assert.That(fixture.DbApi.WrittenReqTasks.ContainsKey(2), Is.False);
                Assert.That(fixture.Messages, Is.Empty);
            }
        }

        /// <summary>
        /// A visibility based ticket in the implementation: request task 1 with the manual task 10, and with the task 11 on an
        /// automatic target if asked; request task 2 of its bundle in the given state the person cannot see, with its own task
        /// 20 in that state on an automatic target. The UI does not load request task 2; it is only stored.
        /// </summary>
        private sealed class Fixture
        {
            public WfHandler Handler { get; }

            public WfTicket Ticket { get; }

            public StateMatrix Matrix { get; }

            public List<string> Messages { get; } = [];

            public WriteRecordingApiConn DbApi { get; }

            private readonly Caller caller;

            public Fixture(Caller caller, int memberStateId, bool withAutomaticTask)
            {
                this.caller = caller;
                Handler = CreateHandler(CreateApi(), Messages, new(VisibilityBased: true, SystemContext: caller != Caller.Ui,
                    ActsForCaller: caller is Caller.Button or Caller.StateEvent));
                Handler.userConfig.User.Dn = kUserDn;
                Handler.userConfig.ReqConsiderBundling = true;
                Matrix = Handler.StateMatrix(kTaskType);
                foreach (StateMatrix matrix in new[] { Matrix, Handler.MasterStateMatrix })
                {
                    matrix.Matrix[kOpenState] = [kOpenState, kHiddenState, kInWorkState, kImplementedState];
                    matrix.Matrix[kInWorkState] = [kInWorkState, kHiddenInWorkState, kImplementedState];
                    matrix.Matrix[kHiddenInWorkState] = [kHiddenInWorkState, kImplementedState];
                    matrix.StateVisibilityGroupIds[kInWorkState] = [kVisibleGroupId];
                    matrix.StateVisibilityGroupIds[kHiddenInWorkState] = [kHiddenGroupId];
                }

                WfReqTask reqTask1 = withAutomaticTask
                    ? ReqTask(1, kOpenState, kManualManagementId, kAutomaticManagementId)
                    : ReqTask(1, kOpenState, kManualManagementId);
                WfReqTask reqTask2 = ReqTask(2, memberStateId, kAutomaticManagementId);
                reqTask1.SetAddInfo(AdditionalInfoKeys.FlowBundleId, kBundleId);
                reqTask2.SetAddInfo(AdditionalInfoKeys.FlowBundleId, kBundleId);
                List<WfReqTask> storedTasks = [StoredCopyOf(reqTask1), StoredCopyOf(reqTask2)];
                // the UI leaves out what the person cannot see
                Ticket = caller == Caller.Ui
                    ? WfHandlerSelectivePromotionTest.Ticket(Handler, reqTask1)
                    : WfHandlerSelectivePromotionTest.Ticket(Handler, reqTask1, reqTask2);
                DbApi = new WriteRecordingApiConn(Ticket, storedTasks);
                SetDbAccess(Handler, DbApi);
            }

            public async Task<bool> Run(Promotion promotion)
            {
                if (caller != Caller.StateEvent)
                {
                    return await Promote(promotion);
                }
                using (Handler.BeginStateEventActions())
                {
                    return await Promote(promotion);
                }
            }

            private async Task<bool> Promote(Promotion promotion)
            {
                WfReqTask reqTask1 = Ticket.Tasks.Single(task => task.Id == 1);
                if (promotion == Promotion.RequestTaskManual)
                {
                    return await Handler.AutoPromote(reqTask1, WfObjectScopes.RequestTask, kInWorkState, AutoPromoteTaskSelection.Manual);
                }
                WfImplTask implTask = reqTask1.ImplementationTasks.Single(task => task.Id == kPromotedImplTaskId);
                return await Handler.AutoPromote(implTask, WfObjectScopes.ImplementationTask, kInWorkState);
            }
        }
    }
}
