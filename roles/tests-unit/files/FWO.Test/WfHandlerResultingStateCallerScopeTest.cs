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

        /// <summary>Scope of the auto-forward with the task selection "manual" that promotes the manual tasks of request task 1.</summary>
        public enum ManualScope
        {
            RequestTask,
            Ticket
        }

        /// <summary>The implementation tasks of request task 1.</summary>
        public enum ReqTask1Tasks
        {
            /// <summary>The manual task 10 in "open".</summary>
            Manual,
            /// <summary>The manual task 10 and the task 11 FWO writes, both in "open".</summary>
            ManualAndAutomatic,
            /// <summary>The manual task 10 in "open" and the manual task 11 in "in work".</summary>
            ManualAndManualInWork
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
            Fixture fixture = new(caller, kHiddenInWorkState, ReqTask1Tasks.Manual);
            fixture.Matrix.DerivedStates[kInWorkState] = kImplementedState;

            bool promoted = await fixture.Run(() => fixture.Promote(promotion));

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
            Fixture fixture = new(caller, kHiddenState, ReqTask1Tasks.ManualAndAutomatic);

            bool promoted = await fixture.Run(() => fixture.Promote(promotion));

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
        /// Request task 1 has the manual tasks 10 in "open" and 11 in "in work"; request task 2 of its bundle has the task 20
        /// FWO is still writing, in a state the person cannot see. Both manual tasks are promoted into "implemented", one after
        /// the other, and each is persisted with its request task and bundle: after task 10 request task 1 is "in work", after
        /// task 11 "implemented". Request task 2 does not follow into "implemented" while task 20 is being written, but from
        /// below "in work" it follows the intermediate "in work". So there the person's promotion is refused and nothing is
        /// written, in the UI and by a button alike, while a job and a state event write request task 2 in "in work". From
        /// above "in work" request task 2 follows neither step, so everyone promotes without writing it.
        /// </summary>
        [Test]
        public async Task ManualTasksPromotedInSequence_ChecksEveryStep([Values] ManualScope scope,
            [Values(kHiddenState, kHiddenInWorkState)] int memberStateId, [Values] Caller caller)
        {
            Fixture fixture = new(caller, memberStateId, ReqTask1Tasks.ManualAndManualInWork, memberTaskBeingWritten: true);

            bool promoted = await fixture.Run(() => fixture.PromoteManualTasks(scope, kImplementedState));

            bool followsIntermediateStep = memberStateId < kInWorkState;
            bool expectPromotion = !followsIntermediateStep || caller is Caller.Job or Caller.StateEvent;
            using (Assert.EnterMultipleScope())
            {
                Assert.That(promoted, Is.EqualTo(expectPromotion));
                Assert.That(fixture.DbApi.WroteAnything, Is.EqualTo(expectPromotion));
                Assert.That(StatesWritten(fixture.DbApi, 1), expectPromotion ? Is.EqualTo(new[] { kInWorkState, kImplementedState }) : Is.Empty);
                Assert.That(StatesWritten(fixture.DbApi, 2), expectPromotion && followsIntermediateStep ? Is.EqualTo(new[] { kInWorkState }) : Is.Empty);
                Assert.That(fixture.Messages, expectPromotion ? Is.Empty : Is.EqualTo(new[] { WfHandler.kPromotionBeyondCallerTextKey }));
            }
        }

        /// <summary>Every state written for the request task, in order.</summary>
        private static List<int> StatesWritten(WriteRecordingApiConn dbApi, long reqTaskId)
        {
            return [.. dbApi.ReqTaskWriteHistory.Where(write => write.Id == reqTaskId).Select(write => write.State)];
        }

        /// <summary>
        /// A visibility based ticket in the implementation: request task 1 with the given implementation tasks; request task 2
        /// of its bundle in the given state the person cannot see, with its own task 20 in that state on an automatic target,
        /// which FWO is writing if asked. The UI does not load request task 2; it is only stored.
        /// </summary>
        private sealed class Fixture
        {
            public WfHandler Handler { get; }

            public WfTicket Ticket { get; }

            public StateMatrix Matrix { get; }

            public List<string> Messages { get; } = [];

            public WriteRecordingApiConn DbApi { get; }

            private readonly Caller caller;

            public Fixture(Caller caller, int memberStateId, ReqTask1Tasks reqTask1Tasks, bool memberTaskBeingWritten = false)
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

                WfReqTask reqTask1 = reqTask1Tasks switch
                {
                    ReqTask1Tasks.ManualAndAutomatic => ReqTask(1, kOpenState, kManualManagementId, kAutomaticManagementId),
                    ReqTask1Tasks.ManualAndManualInWork => ReqTask(1, kOpenState, kManualManagementId, kManualManagementId),
                    _ => ReqTask(1, kOpenState, kManualManagementId)
                };
                if (reqTask1Tasks == ReqTask1Tasks.ManualAndManualInWork)
                {
                    reqTask1.ImplementationTasks[1].StateId = kInWorkState;
                }
                WfReqTask reqTask2 = ReqTask(2, memberStateId, kAutomaticManagementId);
                if (memberTaskBeingWritten)
                {
                    reqTask2.ImplementationTasks[0].SetImplementedAutomatically(true);
                    reqTask2.ImplementationTasks[0].ProvisioningRunning = true;
                }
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

            public async Task<bool> Run(Func<Task<bool>> promotion)
            {
                if (caller != Caller.StateEvent)
                {
                    return await promotion();
                }
                using (Handler.BeginStateEventActions())
                {
                    return await promotion();
                }
            }

            /// <summary>Auto-forwards the manual tasks of request task 1, or of the ticket, into the target state.</summary>
            public async Task<bool> PromoteManualTasks(ManualScope scope, int targetStateId)
            {
                return scope == ManualScope.Ticket
                    ? await Handler.AutoPromote(Ticket, WfObjectScopes.Ticket, targetStateId, AutoPromoteTaskSelection.Manual)
                    : await Handler.AutoPromote(Ticket.Tasks.Single(task => task.Id == 1), WfObjectScopes.RequestTask, targetStateId,
                        AutoPromoteTaskSelection.Manual);
            }

            public async Task<bool> Promote(Promotion promotion)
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
