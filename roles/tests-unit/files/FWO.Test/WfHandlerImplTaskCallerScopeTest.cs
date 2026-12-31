using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Data;
using FWO.Data.Workflow;
using FWO.Services.Workflow;
using NUnit.Framework;
using System.Reflection;
using static FWO.Test.WfHandlerSelectivePromotionTest;

namespace FWO.Test
{
    /// <summary>
    /// Tests that a person's promotion, in the UI or by a configured workflow button executed for the person in the middleware,
    /// does not write an implementation task the person cannot see that follows its request task: in the planning the
    /// implementation tasks of a promoted request task and of its bundle are raised to its state, and the decision of an
    /// approval sets the implementation tasks of its request task to the state of the request task. Jobs and the actions of
    /// state events write them.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class WfHandlerImplTaskCallerScopeTest
    {
        private const string kBundleId = "bundle-1-2";
        private const int kPendingApprovalState = 50;
        private const int kApprovalTargetState = 99;
        private const long kApprovalId = 7;
        private const long kHiddenImplTaskId = 11;
        private const long kMemberHiddenImplTaskId = 20;
        private const string kUserDn = "cn=caller";

        /// <summary>Who promotes.</summary>
        public enum Caller
        {
            /// <summary>A person in the UI, which does not load what the person cannot see.</summary>
            Ui,
            /// <summary>A configured workflow button, executed for the person in the middleware, which loads the whole ticket.</summary>
            Button,
            /// <summary>A job without a calling person.</summary>
            Job,
            /// <summary>The actions of a state event the person's button triggered.</summary>
            StateEvent
        }

        /// <summary>Ways of promoting request task 1 in the planning.</summary>
        public enum PlanningPromotion
        {
            RequestTaskAll,
            RequestTaskDialog
        }

        /// <summary>Ways of deciding approval 7 of request task 1.</summary>
        public enum ApprovalDecision
        {
            AutoForward,
            Dialog
        }

        /// <summary>
        /// In the planning, request task 1 is promoted into "implemented"; its implementation task 10 is visible, its task 11
        /// is in a state the person cannot see. Task 11 would follow its request task, so the person's promotion is refused,
        /// in the UI and by a button alike; a job and a state event promote, and task 11 follows.
        /// </summary>
        [Test]
        public async Task Planning_OwnImplTaskTheUserCannotSee_IsWrittenOnlyWithoutAPerson([Values] PlanningPromotion promotion, [Values] Caller caller)
        {
            Fixture fixture = new(caller, WorkflowPhases.planning, bundled: false);

            bool promoted = await fixture.Run(() => PromoteInPlanning(fixture.Handler, fixture.Ticket, promotion));

            fixture.AssertWritten(promoted, kHiddenImplTaskId, kImplementedState);
        }

        /// <summary>
        /// In the planning, request task 1 is promoted into "implemented"; request task 2 of its bundle is visible, but its
        /// implementation task 20 is in a state the person cannot see. Task 20 would follow request task 2, so the person's
        /// promotion is refused; a job and a state event promote, and task 20 follows.
        /// </summary>
        [Test]
        public async Task Planning_BundledImplTaskTheUserCannotSee_IsWrittenOnlyWithoutAPerson([Values] PlanningPromotion promotion, [Values] Caller caller)
        {
            Fixture fixture = new(caller, WorkflowPhases.planning, bundled: true);

            bool promoted = await fixture.Run(() => PromoteInPlanning(fixture.Handler, fixture.Ticket, promotion));

            fixture.AssertWritten(promoted, kMemberHiddenImplTaskId, kImplementedState);
        }

        /// <summary>
        /// In the approval phase, approval 7 of request task 1 is decided. Request task 1 follows its approvals, and its
        /// implementation tasks are set to its state, also task 11 the person cannot see. So the person's decision is refused,
        /// in the UI and by a button alike; a job and a state event decide, and task 11 follows.
        /// </summary>
        [Test]
        public async Task Approval_ImplTaskTheUserCannotSee_IsWrittenOnlyWithoutAPerson([Values] ApprovalDecision decision, [Values] Caller caller)
        {
            Fixture fixture = new(caller, WorkflowPhases.approval, bundled: false);

            await Decide(fixture, decision);

            bool expectWrite = caller is Caller.Job or Caller.StateEvent;
            using (Assert.EnterMultipleScope())
            {
                Assert.That(fixture.DbApi.WrittenApprovals, expectWrite ? Does.Contain(kApprovalId) : Is.Empty);
                Assert.That(fixture.DbApi.WrittenImplTasks.ContainsKey(kHiddenImplTaskId), Is.EqualTo(expectWrite));
                Assert.That(fixture.Messages, expectWrite ? Is.Empty : Is.EqualTo(new[] { WfHandler.kPromotionBeyondCallerTextKey }));
            }
        }

        /// <summary>
        /// A person decides approval 7 of request task 1, whose implementation tasks the person can see: the approval is
        /// decided and they follow their request task, in the UI and by a button alike.
        /// </summary>
        [Test]
        public async Task Approval_ImplTasksTheUserCanSee_AreWritten([Values] ApprovalDecision decision, [Values(Caller.Ui, Caller.Button)] Caller caller)
        {
            Fixture fixture = new(caller, WorkflowPhases.approval, bundled: false, withHiddenImplTask: false);

            await Decide(fixture, decision);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(fixture.DbApi.WrittenApprovals, Does.Contain(kApprovalId));
                Assert.That(fixture.DbApi.WrittenImplTasks.Keys, Is.EquivalentTo(new long[] { 10, kHiddenImplTaskId }));
                Assert.That(fixture.Messages, Is.Empty);
            }
        }

        private static async Task Decide(Fixture fixture, ApprovalDecision decision)
        {
            WfReqTask reqTask = fixture.Ticket.Tasks.Single(task => task.Id == 1);
            await fixture.Run(async () =>
            {
                WfApproval approval = reqTask.Approvals.Single();
                if (decision == ApprovalDecision.AutoForward)
                {
                    return await fixture.Handler.AutoPromote(approval, WfObjectScopes.Approval, kApprovalTargetState);
                }
                fixture.Handler.SetReqTaskEnv(reqTask);
                await fixture.Handler.SetApprovalEnv(approval, false);
                await fixture.Handler.ApproveTask(new WfApproval { Id = kApprovalId, StateId = kApprovalTargetState });
                return true;
            });
        }

        /// <summary>
        /// Should a person's promotion still reach the raising of the implementation tasks of a request task, e.g. when the
        /// approval phase ends without planning, only the implementation tasks the person can see follow it.
        /// </summary>
        [TestCase(Caller.Button, false)]
        [TestCase(Caller.Job, true)]
        public async Task RaisingImplTasks_ForAPerson_LeavesThoseTheUserCannotSee(Caller caller, bool hiddenTaskWritten)
        {
            Fixture fixture = new(caller, WorkflowPhases.planning, bundled: false);
            WfReqTask reqTask = fixture.Ticket.Tasks.Single(task => task.Id == 1);
            reqTask.StateId = kImplementedState;
            MethodInfo method = typeof(WfHandler).GetMethod("UpgradeImplTaskStatesToReqTask", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingMethodException(nameof(WfHandler), "UpgradeImplTaskStatesToReqTask");

            await (Task)method.Invoke(fixture.Handler, [reqTask])!;

            using (Assert.EnterMultipleScope())
            {
                Assert.That(fixture.DbApi.WrittenImplTasks.ContainsKey(10), Is.True, "the visible task follows");
                Assert.That(fixture.DbApi.WrittenImplTasks.ContainsKey(kHiddenImplTaskId), Is.EqualTo(hiddenTaskWritten));
            }
        }

        private static async Task<bool> PromoteInPlanning(WfHandler handler, WfTicket ticket, PlanningPromotion promotion)
        {
            WfReqTask reqTask = ticket.Tasks.Single(task => task.Id == 1);
            if (promotion == PlanningPromotion.RequestTaskAll)
            {
                return await handler.AutoPromote(reqTask, WfObjectScopes.RequestTask, kImplementedState);
            }
            handler.SetReqTaskEnv(reqTask);
            await handler.PromoteReqTask(new WfReqTask { Id = 1, StateId = kImplementedState });
            return ReqTaskState(handler.ActTicket, 1) == kImplementedState;
        }

        /// <summary>
        /// A visibility based ticket: request task 1 with the visible implementation task 10 and task 11 in a state the
        /// person cannot see; bundled, request task 2, visible, with task 20 in such a state instead of task 11. In the
        /// approval phase, request task 1 has the pending approval 7, which the person can see. The UI does not load the
        /// tasks the person cannot see; they are only stored.
        /// </summary>
        private sealed class Fixture
        {
            public WfHandler Handler { get; }

            public WfTicket Ticket { get; }

            public List<string> Messages { get; } = [];

            public WriteRecordingApiConn DbApi { get; }

            private readonly Caller caller;

            public Fixture(Caller caller, WorkflowPhases phase, bool bundled, bool withHiddenImplTask = true)
            {
                this.caller = caller;
                Handler = CreateHandler(CreateApi(), Messages, new(Phase: phase, VisibilityBased: true,
                    SystemContext: caller != Caller.Ui, ActsForCaller: caller is Caller.Button or Caller.StateEvent));
                Handler.userConfig.User.Dn = kUserDn;
                Handler.userConfig.ReqConsiderBundling = bundled;
                StateMatrix matrix = Handler.StateMatrix(kTaskType);
                matrix.StateVisibilityGroupIds[kPendingApprovalState] = [kVisibleGroupId];
                matrix.PhaseActive[WorkflowPhases.approval] = phase == WorkflowPhases.approval;
                Handler.MasterStateMatrix.PhaseActive[WorkflowPhases.planning] = phase == WorkflowPhases.planning;

                int reqTaskStateId = phase == WorkflowPhases.approval ? kPendingApprovalState : kOpenState;
                WfReqTask reqTask1 = ReqTask(1, reqTaskStateId, kManualManagementId, kManualManagementId);
                List<WfReqTask> reqTasks = [reqTask1];
                long hiddenImplTaskId = kHiddenImplTaskId;
                if (bundled)
                {
                    reqTask1.ImplementationTasks.RemoveAt(1);
                    WfReqTask reqTask2 = ReqTask(2, reqTaskStateId, kManualManagementId);
                    reqTask1.SetAddInfo(AdditionalInfoKeys.FlowBundleId, kBundleId);
                    reqTask2.SetAddInfo(AdditionalInfoKeys.FlowBundleId, kBundleId);
                    reqTasks.Add(reqTask2);
                    hiddenImplTaskId = kMemberHiddenImplTaskId;
                }
                WfImplTask hiddenImplTask = reqTasks.SelectMany(task => task.ImplementationTasks).Single(implTask => implTask.Id == hiddenImplTaskId);
                if (withHiddenImplTask)
                {
                    hiddenImplTask.StateId = kHiddenState;
                }
                if (phase == WorkflowPhases.approval)
                {
                    reqTask1.Approvals.Add(new WfApproval { Id = kApprovalId, TaskId = 1, StateId = kPendingApprovalState });
                }
                List<WfReqTask> storedTasks = [.. reqTasks.Select(StoredCopyOf)];
                if (caller == Caller.Ui && withHiddenImplTask)
                {
                    // the UI leaves out what the person cannot see
                    reqTasks.Single(task => task.Id == hiddenImplTask.ReqTaskId).ImplementationTasks.Remove(hiddenImplTask);
                }
                Ticket = WfHandlerSelectivePromotionTest.Ticket(Handler, [.. reqTasks]);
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

            /// <summary>Asserts that a person's promotion wrote nothing, and that the others wrote the hidden task.</summary>
            public void AssertWritten(bool promoted, long hiddenImplTaskId, int expectedHiddenTaskState)
            {
                bool expectWrite = caller is Caller.Job or Caller.StateEvent;
                using (Assert.EnterMultipleScope())
                {
                    Assert.That(promoted, Is.EqualTo(expectWrite));
                    Assert.That(DbApi.WrittenImplTasks.GetValueOrDefault(hiddenImplTaskId), Is.EqualTo(expectWrite ? expectedHiddenTaskState : 0));
                    Assert.That(DbApi.WrittenReqTasks, expectWrite ? Is.Not.Empty : Is.Empty);
                    Assert.That(Messages, expectWrite ? Is.Empty : Is.EqualTo(new[] { WfHandler.kPromotionBeyondCallerTextKey }));
                }
            }

        }

        /// <summary>A copy of the request task with copies of its implementation tasks and approvals, as stored.</summary>
        internal static WfReqTask StoredCopyOf(WfReqTask reqTask)
        {
            return new(reqTask)
            {
                ImplementationTasks = [.. reqTask.ImplementationTasks.Select(implTask => new WfImplTask(implTask))],
                Approvals = [.. reqTask.Approvals.Select(approval => new WfApproval(approval))]
            };
        }

        /// <summary>
        /// Serves copies of the stored request tasks and records the states written for the ticket, request tasks,
        /// implementation tasks and approvals: the last state of each, and every write of a request task state in order.
        /// </summary>
        internal sealed class WriteRecordingApiConn(WfTicket liveTicket, List<WfReqTask> storedTasks) : SimulatedApiConnection
        {
            private int storedTicketState = liveTicket.StateId;

            public Dictionary<long, int> WrittenReqTasks { get; } = [];

            public Dictionary<long, int> WrittenImplTasks { get; } = [];

            public List<long> WrittenApprovals { get; } = [];

            /// <summary>Every write of a request task state, in order, intermediate states included.</summary>
            public List<(long Id, int State)> ReqTaskWriteHistory { get; } = [];

            /// <summary>The states written for the ticket, by a state change or by saving the ticket.</summary>
            public List<int> WrittenTicketStates { get; } = [];

            /// <summary>Whether anything was written, the change history aside.</summary>
            public bool WroteAnything => WrittenTicketStates.Count > 0 || WrittenReqTasks.Count > 0 || WrittenImplTasks.Count > 0 || WrittenApprovals.Count > 0;

            public override Task<T> SendQueryAsync<T>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                if (query == RequestQueries.getTicketById && typeof(T) == typeof(WfTicket))
                {
                    WfTicket storedTicket = new()
                    {
                        Id = liveTicket.Id,
                        StateId = storedTicketState,
                        Tasks = [.. storedTasks.Select(reqTask => new WfReqTask(reqTask)
                        {
                            ImplementationTasks = [.. reqTask.ImplementationTasks.Select(implTask => new WfImplTask(implTask))],
                            Approvals = [.. reqTask.Approvals.Select(approval => new WfApproval(approval))]
                        })]
                    };
                    return Task.FromResult((T)(object)storedTicket);
                }
                long updatedId = Variable(variables, "id") is object id ? Convert.ToInt64(id) : 1;
                if (query == RequestQueries.updateTicketStateIfUnchanged)
                {
                    storedTicketState = Convert.ToInt32(Variable(variables, "state"));
                    WrittenTicketStates.Add(storedTicketState);
                    return Task.FromResult((T)(object)new ReturnId { AffectedRows = 1 });
                }
                if (query == RequestQueries.updateTicket)
                {
                    storedTicketState = Convert.ToInt32(Variable(variables, "state"));
                    WrittenTicketStates.Add(storedTicketState);
                }
                else if (query == RequestQueries.updateRequestTaskState)
                {
                    WrittenReqTasks[updatedId] = Convert.ToInt32(Variable(variables, "state"));
                    ReqTaskWriteHistory.Add((updatedId, WrittenReqTasks[updatedId]));
                }
                else if (query == RequestQueries.updateImplementationTaskState)
                {
                    WrittenImplTasks[updatedId] = Convert.ToInt32(Variable(variables, "state"));
                }
                else if (query == RequestQueries.updateApproval)
                {
                    WrittenApprovals.Add(updatedId);
                }
                if (typeof(T) == typeof(ReturnId))
                {
                    return Task.FromResult((T)(object)new ReturnId { UpdatedIdLong = updatedId, AffectedRows = 1 });
                }
                if (typeof(T) == typeof(ReturnIdWrapper))
                {
                    // change history
                    return Task.FromResult((T)(object)new ReturnIdWrapper());
                }
                throw new AssertionException($"Unexpected query: {query}");
            }

            private static object? Variable(object? variables, string name)
            {
                // saving a ticket passes its variables as a dictionary
                return variables is IDictionary<string, object?> dictionary
                    ? (dictionary.TryGetValue(name, out object? value) ? value : null)
                    : variables?.GetType().GetProperty(name)?.GetValue(variables);
            }
        }
    }
}
