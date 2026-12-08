using FWO.Api.Client.Queries;
using FWO.Data;
using FWO.Data.Workflow;
using FWO.Services.Workflow;
using NUnit.Framework;
using static FWO.Test.WfHandlerTestAccess;

namespace FWO.Test
{
    /// <summary>
    /// Covers the state a pending approval takes when its request task moves on without the approval being decided. With the
    /// seeded configuration, a request task discarded in the request phase must not leave an approval that appears approved.
    /// </summary>
    [TestFixture]
    internal class WfHandlerApprovalOutcomeTest
    {
        private const long kTicketId = 7;
        private const long kReqTaskId = 11;
        private const long kApprovalId = 21;
        private const int kDraft = 0;
        private const int kRequested = 49;
        private const int kApproved = 99;
        private const int kInPlanning = 110;
        private const int kImplemented = 249;
        private const int kRecertified = 349;
        private const int kDecertified = 400;
        private const int kRejected = 610;
        private const int kDiscarded = 620;
        private const int kCustomStateOutsideWorkflow = 700;
        private const string kAdminDn = "cn=admin";
        private static readonly string kAccessTaskType = WfTaskType.access.ToString();

        /// <summary>Request phase matrix of the seeded configuration, with the phase-wide values StateMatrix.Init sets.</summary>
        private static StateMatrix CreateSeededRequestPhaseMatrix()
        {
            return new StateMatrix
            {
                Matrix = { [kDraft] = [kDraft, kRequested, kDiscarded], [kRequested] = [kRequested, kDiscarded], [kDiscarded] = [kDiscarded] },
                DerivedStates = { [kDraft] = kDraft, [kRequested] = kRequested, [kDiscarded] = kDiscarded },
                LowestInputState = kDraft,
                LowestStartedState = kRequested,
                LowestEndState = kRequested,
                PhaseActive = { [WorkflowPhases.request] = true, [WorkflowPhases.approval] = true, [WorkflowPhases.implementation] = true },
                IsLastActivePhase = false,
                ApprovalLowestEndState = kApproved,
                ApprovalEndStates = [kApproved, kRejected],
                HighestPhaseEndState = kRecertified
            };
        }

        private static (WfHandler Handler, RecordingWorkflowApiConn ApiConn) CreateRequestPhaseHandler()
        {
            RecordingWorkflowApiConn apiConn = new() { StoredTicket = _ => CreateStoredTicket() };
            StateMatrix matrix = CreateSeededRequestPhaseMatrix();
            WfHandler handler = new() { Phase = WorkflowPhases.request, MasterStateMatrix = matrix, ActStateMatrix = matrix };
            handler.userConfig.User.Dn = kAdminDn;
            SetMatrix(handler, kAccessTaskType, matrix);
            SetDbAccess(handler, apiConn, WorkflowPhases.request);
            return (handler, apiConn);
        }

        private static WfTicket CreateRequestedTicket()
        {
            WfReqTask reqTask = new()
            {
                Id = kReqTaskId,
                TicketId = kTicketId,
                TaskType = kAccessTaskType,
                StateId = kRequested,
                Approvals = [new WfApproval { Id = kApprovalId, TaskId = kReqTaskId, StateId = kRequested }]
            };
            return new WfTicket { Id = kTicketId, StateId = kRequested, Tasks = [reqTask] };
        }

        /// <summary>The ticket as stored after its discard: the ticket actions have run, the request task follows afterwards.</summary>
        private static WfTicket CreateStoredTicket()
        {
            WfTicket storedTicket = CreateRequestedTicket();
            storedTicket.StateId = kDiscarded;
            return storedTicket;
        }

        private static void SetActiveTicket(WfHandler handler, WfTicket ticket)
        {
            handler.ActTicket = ticket;
            handler.TicketList = [ticket];
        }

        private static void AssertApprovalNotMadeUp(WfApproval approval, RecordingWorkflowApiConn apiConn)
        {
            Assert.Multiple(() =>
            {
                Assert.That(approval.StateId, Is.EqualTo(kDiscarded));
                Assert.That(approval.ApprovalDate, Is.Null);
                Assert.That(approval.ApproverDn, Is.Null.Or.Empty);
                Assert.That(approval.Comments, Is.Empty);
                Assert.That(apiConn.VariableValues(RequestQueries.updateApproval, "state"), Is.EqualTo(new List<object?> { kDiscarded }));
                Assert.That(apiConn.VariableValues(RequestQueries.updateApproval, "approver"), Has.None.EqualTo(kAdminDn));
            });
        }

        [Test]
        public async Task PromoteReqTask_DiscardInRequestPhase_DoesNotApprovePendingApproval()
        {
            (WfHandler handler, RecordingWorkflowApiConn apiConn) = CreateRequestPhaseHandler();
            WfTicket ticket = CreateRequestedTicket();
            SetActiveTicket(handler, ticket);
            handler.SetReqTaskEnv(ticket.Tasks[0]);

            await handler.PromoteReqTask(new WfStatefulObject { StateId = kDiscarded });

            Assert.That(handler.ActReqTask.StateId, Is.EqualTo(kDiscarded));
            AssertApprovalNotMadeUp(handler.ActReqTask.Approvals.Single(), apiConn);
        }

        [Test]
        public async Task PromoteTicketAndTasks_DiscardInRequestPhase_DoesNotApprovePendingApproval()
        {
            (WfHandler handler, RecordingWorkflowApiConn apiConn) = CreateRequestPhaseHandler();
            WfTicket ticket = CreateRequestedTicket();
            SetActiveTicket(handler, ticket);

            bool promoted = await handler.PromoteTicketAndTasks(new WfStatefulObject { StateId = kDiscarded });

            WfReqTask reqTask = handler.ActTicket.Tasks.Single();
            Assert.Multiple(() =>
            {
                Assert.That(promoted, Is.True);
                Assert.That(reqTask.StateId, Is.EqualTo(kDiscarded));
            });
            AssertApprovalNotMadeUp(reqTask.Approvals.Single(), apiConn);
        }

        [Test]
        public async Task ChangeApprovalStateForMonitoring_ToDiscarded_KeepsStateWithoutApprover()
        {
            (WfHandler handler, RecordingWorkflowApiConn apiConn) = CreateRequestPhaseHandler();
            WfTicket ticket = CreateRequestedTicket();
            SetActiveTicket(handler, ticket);
            WfReqTask reqTask = ticket.Tasks[0];

            await handler.ChangeApprovalStateForMonitoring(ticket, reqTask, reqTask.Approvals[0], kDiscarded, MonitoringStateChangeMode.LocalOnly);

            AssertApprovalNotMadeUp(handler.ActApproval, apiConn);
        }

        [Test]
        public async Task ChangeApprovalStateForMonitoring_ToLaterPhaseState_ApprovesWithApprover()
        {
            (WfHandler handler, RecordingWorkflowApiConn apiConn) = CreateRequestPhaseHandler();
            WfTicket ticket = CreateRequestedTicket();
            SetActiveTicket(handler, ticket);
            WfReqTask reqTask = ticket.Tasks[0];

            await handler.ChangeApprovalStateForMonitoring(ticket, reqTask, reqTask.Approvals[0], kImplemented, MonitoringStateChangeMode.LocalOnly);

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActApproval.StateId, Is.EqualTo(kApproved));
                Assert.That(handler.ActApproval.ApprovalDate, Is.Not.Null);
                Assert.That(handler.ActApproval.ApproverDn, Is.EqualTo(kAdminDn));
                Assert.That(apiConn.VariableValues(RequestQueries.updateApproval, "state"), Is.EqualTo(new List<object?> { kApproved }));
            });
        }

        [TestCase(kRequested, kRequested, TestName = "BeforeApprovalEnd_IsTakenOver")]
        [TestCase(kApproved, kApproved, TestName = "Approved_IsTakenOver")]
        [TestCase(kRejected, kRejected, TestName = "ApprovalOutcomeRejected_IsTakenOver")]
        [TestCase(kInPlanning, kApproved, TestName = "PlanningState_IsApproved")]
        [TestCase(kImplemented, kApproved, TestName = "ImplementationState_IsApproved")]
        [TestCase(kRecertified, kApproved, TestName = "HighestPhaseEndState_IsApproved")]
        [TestCase(kDecertified, kDecertified, TestName = "StateAboveAllPhaseEndStates_IsTakenOver")]
        [TestCase(kDiscarded, kDiscarded, TestName = "Discarded_IsTakenOver")]
        [TestCase(kCustomStateOutsideWorkflow, kCustomStateOutsideWorkflow, TestName = "CustomStateOutsideWorkflow_IsTakenOver")]
        public void GetApprovalStateForRequestTask_UsesConfiguredPhasesOnly(int requestTaskState, int expectedApprovalState)
        {
            Assert.That(CreateSeededRequestPhaseMatrix().GetApprovalStateForRequestTask(requestTaskState), Is.EqualTo(expectedApprovalState));
        }

        [Test]
        public void GetApprovalStateForRequestTask_KeepsApprovalOutcomeNumberedWithinLaterPhases()
        {
            const int customRejection = 105;
            StateMatrix matrix = CreateSeededRequestPhaseMatrix();
            matrix.ApprovalEndStates = [kApproved, customRejection];

            Assert.Multiple(() =>
            {
                Assert.That(matrix.GetApprovalStateForRequestTask(customRejection), Is.EqualTo(customRejection));
                Assert.That(matrix.GetApprovalStateForRequestTask(kInPlanning), Is.EqualTo(kApproved));
            });
        }

        [Test]
        public void IsApprovalDecision_OnlyForApprovalOutcomes()
        {
            StateMatrix matrix = CreateSeededRequestPhaseMatrix();

            Assert.Multiple(() =>
            {
                Assert.That(matrix.IsApprovalDecision(kApproved), Is.True);
                Assert.That(matrix.IsApprovalDecision(kRejected), Is.True);
                Assert.That(matrix.IsApprovalDecision(kDiscarded), Is.False);
                Assert.That(matrix.IsApprovalDecision(kRequested), Is.False);
            });
        }

        [Test]
        public async Task StateMatrixInit_SetsHighestEndStateOfAllPhases()
        {
            Func<GlobalStateMatrix> originalFactory = GlobalStateMatrix.Factory;
            GlobalStateMatrix.Factory = () => new SeededPhasesGlobalStateMatrix();
            try
            {
                StateMatrix matrix = new();

                await matrix.Init(WorkflowPhases.request, new RecordingWorkflowApiConn(), []);

                Assert.Multiple(() =>
                {
                    // the inactive recertification phase counts as well
                    Assert.That(matrix.HighestPhaseEndState, Is.EqualTo(kRecertified));
                    Assert.That(matrix.ApprovalLowestEndState, Is.EqualTo(kApproved));
                });
            }
            finally
            {
                GlobalStateMatrix.Factory = originalFactory;
            }
        }

        private sealed class SeededPhasesGlobalStateMatrix : GlobalStateMatrix
        {
            public override Task Init(FWO.Api.Client.ApiConnection apiConnection, WfTaskType taskType = WfTaskType.master)
            {
                GlobalMatrix = new Dictionary<WorkflowPhases, StateMatrix>
                {
                    [WorkflowPhases.request] = new StateMatrix { LowestInputState = kDraft, LowestStartedState = kRequested, LowestEndState = kRequested, Active = true },
                    [WorkflowPhases.approval] = new StateMatrix { LowestInputState = kRequested, LowestEndState = kApproved, Active = true, Matrix = { [kApproved] = [kApproved] } },
                    [WorkflowPhases.implementation] = new StateMatrix { LowestInputState = kApproved, LowestEndState = kImplemented, Active = true },
                    [WorkflowPhases.recertification] = new StateMatrix { LowestInputState = 299, LowestEndState = kRecertified, Active = false }
                };
                return Task.CompletedTask;
            }
        }
    }
}
