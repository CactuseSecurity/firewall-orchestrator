using FWO.Api.Client.Queries;
using FWO.Data;
using FWO.Data.Workflow;
using FWO.Services.Workflow;
using NUnit.Framework;
using static FWO.Test.WfHandlerTestAccess;

namespace FWO.Test
{
    /// <summary>
    /// Covers the recording of the start and stop times of request and implementation tasks in <see cref="WfHandler"/>: a time
    /// is recorded at the event that starts or finishes a task and is never overwritten; a task finished without recorded work
    /// keeps an empty start.
    /// </summary>
    [TestFixture]
    internal class WfHandlerTaskTimesTest
    {
        private const long kTicketId = 7;
        private const long kReqTaskId = 11;
        private const long kImplTaskId = 21;
        private const long kOtherImplTaskId = 22;
        private const int kApproved = 99;
        private const int kInImplementation = 210;
        private const int kImplemented = 249;
        private const int kVerified = 299;
        private const int kRejected = 610;
        private static readonly string kAccessTaskType = WfTaskType.access.ToString();
        private static readonly DateTime kEarlierStart = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        private static StateMatrix CreateImplementationPhaseMatrix()
        {
            return new StateMatrix
            {
                LowestInputState = kApproved,
                LowestStartedState = kInImplementation,
                LowestEndState = kImplemented,
                ImplementationLowestEndState = kImplemented
            };
        }

        private static WfHandler CreateHandler(RecordingWorkflowApiConn apiConn, WorkflowPhases phase = WorkflowPhases.implementation)
        {
            StateMatrix matrix = CreateImplementationPhaseMatrix();
            WfHandler handler = new() { Phase = phase, MasterStateMatrix = matrix, ActStateMatrix = matrix };
            SetMatrix(handler, kAccessTaskType, matrix);
            SetDbAccess(handler, apiConn, phase);
            return handler;
        }

        /// <summary>Creates a request task as loaded from the database, i.e. without a pending state change.</summary>
        private static WfReqTask CreateReqTask(int stateId)
        {
            WfReqTask reqTask = new() { Id = kReqTaskId, TicketId = kTicketId, TaskType = kAccessTaskType, StateId = stateId };
            reqTask.ResetStateChanged();
            return reqTask;
        }

        /// <summary>Creates an implementation task of the request task as loaded from the database.</summary>
        private static WfImplTask AddImplTask(WfReqTask reqTask, long id, int stateId)
        {
            WfImplTask implTask = new() { Id = id, TicketId = kTicketId, ReqTaskId = reqTask.Id, TaskType = kAccessTaskType, StateId = stateId };
            implTask.ResetStateChanged();
            reqTask.ImplementationTasks.Add(implTask);
            return implTask;
        }

        private static void SetTicket(WfHandler handler, WfReqTask reqTask)
        {
            WfTicket ticket = new() { Id = kTicketId, StateId = reqTask.StateId, Tasks = [reqTask] };
            handler.ActTicket = ticket;
            handler.TicketList = [ticket];
        }

        [Test]
        public void RecordWorkStart_TaskMovedIntoAWorkingState_GetsAStart()
        {
            WfImplTask implTask = new() { StateId = kApproved };
            implTask.ResetStateChanged();
            implTask.StateId = kInImplementation;

            WfHandler.RecordWorkStart(implTask, CreateImplementationPhaseMatrix());

            Assert.That(implTask.Start, Is.Not.Null);
        }

        [Test]
        public void RecordWorkStart_TaskMovedDirectlyIntoAnEndState_KeepsAnEmptyStart()
        {
            WfImplTask implTask = new() { StateId = kApproved };
            implTask.ResetStateChanged();
            implTask.StateId = kImplemented;

            WfHandler.RecordWorkStart(implTask, CreateImplementationPhaseMatrix());

            Assert.That(implTask.Start, Is.Null);
        }

        [Test]
        public void RecordWorkStart_TaskAlreadyStarted_KeepsItsStart()
        {
            WfImplTask implTask = new() { StateId = kApproved, Start = kEarlierStart };
            implTask.ResetStateChanged();
            implTask.StateId = kInImplementation;

            WfHandler.RecordWorkStart(implTask, CreateImplementationPhaseMatrix());

            Assert.That(implTask.Start, Is.EqualTo(kEarlierStart));
        }

        [Test]
        public void RecordWorkStart_TaskWithoutStateChange_KeepsAnEmptyStart()
        {
            WfImplTask implTask = new() { StateId = kInImplementation };
            implTask.ResetStateChanged();

            WfHandler.RecordWorkStart(implTask, CreateImplementationPhaseMatrix());

            Assert.That(implTask.Start, Is.Null);
        }

        [Test]
        public async Task RecordProcessingStart_RecordsAndStoresTheStartOfBothTasksOnce()
        {
            RecordingWorkflowApiConn apiConn = new();
            WfHandler handler = CreateHandler(apiConn);
            WfReqTask reqTask = CreateReqTask(kApproved);
            WfImplTask implTask = AddImplTask(reqTask, kImplTaskId, kApproved);

            await handler.RecordProcessingStart(reqTask, implTask);
            DateTime? firstImplStart = implTask.Start;
            await handler.RecordProcessingStart(reqTask, implTask);

            Assert.Multiple(() =>
            {
                Assert.That(implTask.Start, Is.Not.Null);
                Assert.That(reqTask.Start, Is.EqualTo(implTask.Start));
                Assert.That(implTask.Start, Is.EqualTo(firstImplStart), "a later processing keeps the first start");
                Assert.That(implTask.Stop, Is.Null);
                Assert.That(apiConn.VariableValues(RequestQueries.updateImplementationTaskState, "start"), Is.EqualTo(new List<object?> { firstImplStart }));
                Assert.That(apiConn.VariableValues(RequestQueries.updateRequestTaskState, "start"), Is.EqualTo(new List<object?> { firstImplStart }));
                Assert.That(implTask.StateId, Is.EqualTo(kApproved), "the state is left as it is");
            });
        }

        [Test]
        public async Task RecordProcessingStart_RequestTaskAlone_LeavesItsImplementationTasks()
        {
            RecordingWorkflowApiConn apiConn = new();
            WfHandler handler = CreateHandler(apiConn);
            WfReqTask reqTask = CreateReqTask(kApproved);
            WfImplTask implTask = AddImplTask(reqTask, kImplTaskId, kApproved);

            await handler.RecordProcessingStart(reqTask);

            Assert.Multiple(() =>
            {
                Assert.That(reqTask.Start, Is.Not.Null);
                Assert.That(implTask.Start, Is.Null);
                Assert.That(apiConn.Count(RequestQueries.updateImplementationTaskState), Is.Zero);
            });
        }

        [Test]
        public async Task PromoteImplTask_IntoAWorkingState_RecordsTheStartOfBothTasksButNoStop()
        {
            RecordingWorkflowApiConn apiConn = new();
            WfHandler handler = CreateHandler(apiConn);
            WfReqTask reqTask = CreateReqTask(kApproved);
            WfImplTask implTask = AddImplTask(reqTask, kImplTaskId, kApproved);
            SetTicket(handler, reqTask);
            handler.SetImplTaskEnv(implTask);

            await handler.PromoteImplTask(new WfStatefulObject { StateId = kInImplementation });

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActImplTask.Start, Is.Not.Null);
                Assert.That(handler.ActImplTask.Stop, Is.Null);
                Assert.That(reqTask.Start, Is.EqualTo(handler.ActImplTask.Start), "the request task starts with its first implementation task");
                Assert.That(reqTask.Stop, Is.Null);
            });
        }

        [Test]
        public async Task PromoteImplTask_DirectlyIntoAnEndState_RecordsTheStopButNoStart()
        {
            RecordingWorkflowApiConn apiConn = new();
            WfHandler handler = CreateHandler(apiConn);
            WfReqTask reqTask = CreateReqTask(kApproved);
            WfImplTask implTask = AddImplTask(reqTask, kImplTaskId, kApproved);
            SetTicket(handler, reqTask);
            handler.SetImplTaskEnv(implTask);

            await handler.PromoteImplTask(new WfStatefulObject { StateId = kImplemented });

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActImplTask.Start, Is.Null, "the begin of the work is unknown");
                Assert.That(handler.ActImplTask.Stop, Is.Not.Null);
                Assert.That(reqTask.StateId, Is.EqualTo(kImplemented));
                Assert.That(reqTask.Start, Is.Null);
                Assert.That(reqTask.Stop, Is.Not.Null);
            });
        }

        [Test]
        public async Task PromoteImplTask_FinishingOneOfTwoImplTasks_LeavesTheRequestTaskOpen()
        {
            RecordingWorkflowApiConn apiConn = new();
            WfHandler handler = CreateHandler(apiConn);
            WfReqTask reqTask = CreateReqTask(kInImplementation);
            WfImplTask implTask = AddImplTask(reqTask, kImplTaskId, kInImplementation);
            implTask.Start = kEarlierStart;
            AddImplTask(reqTask, kOtherImplTaskId, kInImplementation);
            SetTicket(handler, reqTask);
            handler.SetImplTaskEnv(implTask);

            await handler.PromoteImplTask(new WfStatefulObject { StateId = kImplemented });

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActImplTask.Start, Is.EqualTo(kEarlierStart));
                Assert.That(handler.ActImplTask.Stop, Is.Not.Null);
                Assert.That(reqTask.Start, Is.EqualTo(kEarlierStart));
                Assert.That(reqTask.Stop, Is.Null, "the request task is finished with its last implementation task");
            });
        }

        [Test]
        public async Task PromoteImplTask_TaskFinishedBefore_GetsNoInventedStop()
        {
            RecordingWorkflowApiConn apiConn = new();
            WfHandler handler = CreateHandler(apiConn, WorkflowPhases.review);
            WfReqTask reqTask = CreateReqTask(kImplemented);
            WfImplTask implTask = AddImplTask(reqTask, kImplTaskId, kImplemented);
            SetTicket(handler, reqTask);
            handler.SetImplTaskEnv(implTask);

            await handler.PromoteImplTask(new WfStatefulObject { StateId = kVerified });

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActImplTask.StateId, Is.EqualTo(kVerified));
                Assert.That(handler.ActImplTask.Stop, Is.Null, "the task was finished before, when its stop is unknown");
                Assert.That(handler.ActImplTask.Start, Is.Null);
            });
        }

        [Test]
        public async Task PromoteReqTask_WithoutStartingWork_RecordsTheStopButNeitherStartNorHandler()
        {
            RecordingWorkflowApiConn apiConn = new();
            WfHandler handler = CreateHandler(apiConn);
            WfReqTask reqTask = CreateReqTask(kApproved);
            SetTicket(handler, reqTask);
            handler.SetReqTaskEnv(reqTask);
            reqTask.StateId = kRejected;

            await handler.PromoteReqTask(reqTask, false);

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActReqTask.StateId, Is.EqualTo(kRejected));
                Assert.That(handler.ActReqTask.Stop, Is.Not.Null);
                Assert.That(handler.ActReqTask.Start, Is.Null);
                Assert.That(handler.ActReqTask.CurrentHandler, Is.Null);
            });
        }

        [Test]
        public async Task PromoteReqTask_IntoAWorkingState_RecordsTheStartAndTheHandler()
        {
            RecordingWorkflowApiConn apiConn = new();
            WfHandler handler = CreateHandler(apiConn);
            WfReqTask reqTask = CreateReqTask(kApproved);
            SetTicket(handler, reqTask);
            handler.SetReqTaskEnv(reqTask);
            reqTask.StateId = kInImplementation;

            await handler.PromoteReqTask(reqTask);

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActReqTask.StateId, Is.EqualTo(kInImplementation));
                Assert.That(handler.ActReqTask.Start, Is.Not.Null);
                Assert.That(handler.ActReqTask.Stop, Is.Null);
                Assert.That(handler.ActReqTask.CurrentHandler, Is.SameAs(handler.userConfig.User));
            });
        }

        [Test]
        public async Task PromoteReqTask_StraightIntoAFinishedState_RecordsTheStopAndTheHandlerButNoStart()
        {
            RecordingWorkflowApiConn apiConn = new();
            WfHandler handler = CreateHandler(apiConn);
            WfReqTask reqTask = CreateReqTask(kApproved);
            SetTicket(handler, reqTask);
            handler.SetReqTaskEnv(reqTask);
            reqTask.StateId = kRejected;

            await handler.PromoteReqTask(reqTask);

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActReqTask.StateId, Is.EqualTo(kRejected));
                Assert.That(handler.ActReqTask.Start, Is.Null, "the begin of the work is unknown");
                Assert.That(handler.ActReqTask.Stop, Is.Not.Null);
                Assert.That(handler.ActReqTask.CurrentHandler, Is.SameAs(handler.userConfig.User), "the handler is set as before");
            });
        }

        [Test]
        public async Task RequestTaskFinishedFromApprovals_ImplementationTasksFollowingIntoTheEndGetAStop()
        {
            RecordingWorkflowApiConn apiConn = new();
            WfHandler handler = CreateHandler(apiConn, WorkflowPhases.approval);
            WfReqTask reqTask = CreateReqTask(kApproved);
            WfImplTask implTask = AddImplTask(reqTask, kImplTaskId, kApproved);
            SetTicket(handler, reqTask);
            handler.ActReqTask = reqTask;
            reqTask.StateId = kRejected;

            await InvokePrivateAsync(handler, "UpdateActReqTaskStateFromApprovals", false);

            Assert.Multiple(() =>
            {
                Assert.That(reqTask.Stop, Is.Not.Null);
                Assert.That(implTask.StateId, Is.EqualTo(kRejected));
                Assert.That(implTask.Stop, Is.Not.Null);
                Assert.That(implTask.Start, Is.Null, "nobody worked on the implementation task");
                Assert.That(apiConn.VariableValues(RequestQueries.updateImplementationTaskState, "stop"), Has.All.Not.Null);
            });
        }
    }
}
