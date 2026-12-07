using FWO.Api.Client.Queries;
using FWO.Data;
using FWO.Data.Workflow;
using FWO.Services;
using FWO.Services.Workflow;
using NUnit.Framework;
using static FWO.Test.WfHandlerTestAccess;

namespace FWO.Test
{
    /// <summary>
    /// Covers database writes, error paths, ticket resolution and action parameters of the request task handling in <see cref="WfHandler"/>.
    /// </summary>
    [TestFixture]
    internal class WfHandlerReqTasksEdgeCaseTest
    {
        private const long kTicketId = 7;
        private const int kRequested = 49;
        private const int kApprovalPending = 60;
        private const int kApproved = 99;
        private const string kInvalidAdditionalInfo = "{not json";
        private static readonly string kAccessTaskType = WfTaskType.access.ToString();

        private static StateMatrix CreateApprovalPhaseMatrix()
        {
            return new StateMatrix
            {
                LowestInputState = kRequested,
                LowestStartedState = kApprovalPending,
                LowestEndState = kApproved,
                Matrix =
                {
                    [0] = [kRequested],
                    [kRequested] = [kApprovalPending],
                    [kApprovalPending] = [kApprovalPending, kApproved],
                    [kApprovalPending + 1] = [kApproved]
                }
            };
        }

        private static WfHandler CreateHandler(WorkflowPhases phase = WorkflowPhases.approval)
        {
            StateMatrix matrix = CreateApprovalPhaseMatrix();
            WfHandler handler = new() { Phase = phase, MasterStateMatrix = matrix, ActStateMatrix = matrix };
            SetMatrix(handler, kAccessTaskType, matrix);
            return handler;
        }

        private static WfHandler CreateHandlerWithDb(RecordingWorkflowApiConn apiConn)
        {
            WfHandler handler = CreateHandler();
            SetDbAccess(handler, apiConn, WorkflowPhases.approval);
            return handler;
        }

        private static WfReqTask CreateReqTask(long id, int stateId = kRequested)
        {
            return new WfReqTask { Id = id, TicketId = kTicketId, TaskNumber = (int)id, TaskType = kAccessTaskType, StateId = stateId };
        }

        private static WfReqTask SetTicketWithActReqTask(WfHandler handler, WfReqTask reqTask)
        {
            WfTicket ticket = new() { Id = kTicketId, StateId = reqTask.StateId, Tasks = [reqTask] };
            handler.ActTicket = ticket;
            handler.TicketList = [ticket];
            handler.SetReqTaskEnv(reqTask);
            return handler.ActReqTask;
        }

        private static Task<WfReqTask> LoadReqTaskDetails(WfHandler handler, WfReqTask reqTask)
        {
            return (Task<WfReqTask>)InvokePrivate(handler, "LoadReqTaskDetails", reqTask, true)!;
        }

        [Test]
        public async Task LoadReqTaskDetails_ReplacesListedTicketWithReloadedTicket()
        {
            WfReqTask reloadedTask = CreateReqTask(11);
            WfTicket reloadedTicket = new() { Id = kTicketId, Title = "Reloaded", Tasks = [reloadedTask] };
            RecordingWorkflowApiConn apiConn = new() { StoredTicket = _ => reloadedTicket };
            WfHandler handler = CreateHandlerWithDb(apiConn);
            WfReqTask listedTask = CreateReqTask(11);
            handler.TicketList = [new WfTicket { Id = kTicketId, Title = "Listed", Tasks = [listedTask] }];

            WfReqTask loadedTask = await LoadReqTaskDetails(handler, listedTask);

            Assert.Multiple(() =>
            {
                Assert.That(loadedTask, Is.SameAs(reloadedTask));
                Assert.That(handler.TicketList.Single(), Is.SameAs(reloadedTicket));
                Assert.That(handler.ActTicket, Is.SameAs(reloadedTicket));
            });
        }

        [Test]
        public async Task LoadReqTaskDetails_WithRequestTaskMissingInReloadedTicket_KeepsGivenTask()
        {
            RecordingWorkflowApiConn apiConn = new() { StoredTicket = id => new WfTicket { Id = id, Tasks = [CreateReqTask(12)] } };
            WfHandler handler = CreateHandlerWithDb(apiConn);
            WfReqTask givenTask = CreateReqTask(11);

            WfReqTask loadedTask = await LoadReqTaskDetails(handler, givenTask);

            Assert.That(loadedTask, Is.SameAs(givenTask));
        }

        [Test]
        public async Task LoadReqTaskDetails_WhenReloadThrows_ReportsErrorAndKeepsGivenTask()
        {
            WfHandler handler = CreateHandlerWithDb(new RecordingWorkflowApiConn());
            List<string> messages = CaptureMessages(handler);
            handler.TicketList = null!;
            WfReqTask givenTask = CreateReqTask(11);

            WfReqTask loadedTask = await LoadReqTaskDetails(handler, givenTask);

            Assert.Multiple(() =>
            {
                Assert.That(loadedTask, Is.SameAs(givenTask));
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(messages[0], Does.StartWith(nameof(NullReferenceException)));
            });
        }

        [Test]
        public void ResolveTicketForReqTask_WithoutActiveTicket_SearchesTicketList()
        {
            WfHandler handler = CreateHandler();
            WfReqTask unsavedTask = new() { Id = 11, TicketId = 0, TaskType = kAccessTaskType };
            WfTicket listedTicket = new() { Id = kTicketId, Tasks = [new WfReqTask { Id = 11 }] };
            handler.TicketList = [listedTicket];
            handler.ActTicket = null!;

            object? byTaskId = InvokePrivate(handler, "ResolveTicketForReqTask", unsavedTask);
            object? byTicketId = InvokePrivate(handler, "ResolveTicketForReqTask", CreateReqTask(12));
            object? notListed = InvokePrivate(handler, "ResolveTicketForReqTask", new WfReqTask { Id = 13, TicketId = 0 });

            Assert.Multiple(() =>
            {
                Assert.That(byTaskId, Is.SameAs(listedTicket));
                Assert.That(byTicketId, Is.SameAs(listedTicket));
                Assert.That(notListed, Is.Null);
            });
        }

        [Test]
        public async Task StartWorkOnReqTask_InApprovalPhase_StartsPendingApprovalOnlyIntoSingleStartedState()
        {
            WfHandler handler = CreateHandler();
            WfApproval approvalWithChoice = new() { Id = 1, TaskId = 11, StateId = kApprovalPending };
            WfApproval approvalBeforeStart = new() { Id = 2, TaskId = 12, StateId = 0 };
            WfApproval approvalBeforeEnd = new() { Id = 3, TaskId = 13, StateId = kApprovalPending + 1 };
            WfReqTask taskWithChoice = CreateReqTask(11);
            taskWithChoice.Approvals = [approvalWithChoice];
            WfReqTask taskBeforeStart = CreateReqTask(12);
            taskBeforeStart.Approvals = [approvalBeforeStart];
            WfReqTask taskBeforeEnd = CreateReqTask(13);
            taskBeforeEnd.Approvals = [approvalBeforeEnd];
            WfTicket ticket = new() { Id = kTicketId, StateId = kRequested, Tasks = [taskWithChoice, taskBeforeStart, taskBeforeEnd] };
            handler.ActTicket = ticket;
            handler.TicketList = [ticket];

            await handler.StartWorkOnReqTask(taskWithChoice, ObjAction.approve);
            int stateWithChoice = handler.ActApproval.StateId;
            await handler.StartWorkOnReqTask(taskBeforeStart, ObjAction.approve);
            int stateBeforeStart = handler.ActApproval.StateId;
            await handler.StartWorkOnReqTask(taskBeforeEnd, ObjAction.approve);
            int stateBeforeEnd = handler.ActApproval.StateId;

            Assert.Multiple(() =>
            {
                // The request tasks start, but each approval has no single next state within the started states.
                Assert.That(ticket.Tasks.Select(task => task.StateId), Is.All.EqualTo(kApprovalPending));
                Assert.That(stateWithChoice, Is.EqualTo(kApprovalPending));
                Assert.That(stateBeforeStart, Is.EqualTo(0));
                Assert.That(stateBeforeEnd, Is.EqualTo(kApprovalPending + 1));
                Assert.That(handler.ApproveReqTaskMode, Is.True);
            });
        }

        [Test]
        public async Task AssignReqTaskGroup_WithActionHandler_PersistsAndRemembersCurrentUserAsRecentHandler()
        {
            WfHandler handler = CreateHandler();
            handler.ActionHandler = new ActionHandler(new RecordingWorkflowApiConn(), handler);
            WfReqTask actReqTask = SetTicketWithActReqTask(handler, CreateReqTask(11));
            actReqTask.CurrentHandler = null;
            handler.DisplayAssignReqTaskMode = true;

            await handler.AssignReqTaskGroup(new WfStatefulObject { AssignedGroup = "cn=group" });

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActReqTask.AssignedGroup, Is.EqualTo("cn=group"));
                Assert.That(handler.ActReqTask.RecentHandler, Is.SameAs(handler.userConfig.User));
                Assert.That(handler.ActTicket.Tasks.Single(), Is.SameAs(handler.ActReqTask));
                Assert.That(handler.DisplayAssignReqTaskMode, Is.False);
            });
        }

        [Test]
        public async Task AssignReqTaskBack_WithActionHandlerAndWithoutRecentHandler_ClearsGroupAndRemembersCurrentHandler()
        {
            WfHandler handler = CreateHandler();
            handler.ActionHandler = new ActionHandler(new RecordingWorkflowApiConn(), handler);
            WfReqTask actReqTask = SetTicketWithActReqTask(handler, CreateReqTask(11));
            UiUser currentHandler = new() { DbId = 4, Name = "current" };
            actReqTask.AssignedGroup = "cn=group";
            actReqTask.RecentHandler = null;
            actReqTask.CurrentHandler = currentHandler;
            handler.DisplayAssignReqTaskMode = true;

            await handler.AssignReqTaskBack();

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActReqTask.AssignedGroup, Is.Null);
                Assert.That(handler.ActReqTask.RecentHandler, Is.SameAs(currentHandler));
                Assert.That(handler.DisplayAssignReqTaskMode, Is.False);
            });
        }

        [Test]
        public async Task ChangeReqTask_WithStoredTask_UpdatesTaskInDatabaseAndTicket()
        {
            RecordingWorkflowApiConn apiConn = new();
            WfHandler handler = CreateHandlerWithDb(apiConn);
            WfReqTask actReqTask = SetTicketWithActReqTask(handler, CreateReqTask(11));
            actReqTask.Title = "changed";

            await handler.ChangeReqTask();

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.Count(RequestQueries.updateRequestTask), Is.EqualTo(1));
                Assert.That(handler.ActTicket.Tasks.Single(), Is.SameAs(actReqTask));
            });
        }

        [Test]
        public async Task ChangeReqTask_WhenStoredComplianceResultsCannotBeRead_StillChangesTask()
        {
            WfHandler handler = CreateHandler();
            handler.ActionHandler = new ActionHandler(new RecordingWorkflowApiConn(), handler);
            WfReqTask actReqTask = SetTicketWithActReqTask(handler, CreateReqTask(11));
            handler.ActTicket.Tasks.Add(new WfReqTask { Id = 12, TaskNumber = 12, AdditionalInfo = kInvalidAdditionalInfo });
            actReqTask.Title = "changed";

            await handler.ChangeReqTask();

            Assert.That(handler.ActTicket.Tasks[0], Is.SameAs(actReqTask));
        }

        [Test]
        public async Task ChangeOwner_WithStoredTask_AssignsNewOwnerInDatabase()
        {
            RecordingWorkflowApiConn apiConn = new();
            WfHandler handler = CreateHandlerWithDb(apiConn);
            WfReqTask actReqTask = SetTicketWithActReqTask(handler, CreateReqTask(11));
            actReqTask.NewOwners = [new FwoOwner { Id = 5 }];

            await handler.ChangeOwner();

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.Count(RequestQueries.addOwnerToReqTask), Is.EqualTo(1));
                Assert.That(handler.ActTicket.Tasks.Single().Owners.Single().Owner.Id, Is.EqualTo(5));
            });
        }

        [Test]
        public async Task ConfDeleteReqTask_WithStoredTask_DeletesTaskInDatabaseAndTicket()
        {
            RecordingWorkflowApiConn apiConn = new();
            WfHandler handler = CreateHandlerWithDb(apiConn);
            SetTicketWithActReqTask(handler, CreateReqTask(11));
            handler.DisplayDeleteReqTaskMode = true;

            await handler.ConfDeleteReqTask();

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.Count(RequestQueries.deleteRequestTask), Is.EqualTo(1));
                Assert.That(handler.ActTicket.Tasks, Is.Empty);
                Assert.That(handler.DisplayDeleteReqTaskMode, Is.False);
            });
        }

        [Test]
        public async Task LoadReqTaskDetails_WhenTicketIsNoLongerReadable_KeepsGivenTask()
        {
            // A read returning another ticket id counts as failed, so no ticket is resolved.
            RecordingWorkflowApiConn apiConn = new() { StoredTicket = _ => new WfTicket { Id = 0 } };
            WfHandler handler = CreateHandlerWithDb(apiConn);
            WfTicket actTicket = new() { Id = 99 };
            handler.ActTicket = actTicket;
            WfReqTask givenTask = CreateReqTask(11);

            WfReqTask loadedTask = await LoadReqTaskDetails(handler, givenTask);

            Assert.Multiple(() =>
            {
                Assert.That(loadedTask, Is.SameAs(givenTask));
                Assert.That(handler.ActTicket, Is.SameAs(actTicket));
            });
        }

        [Test]
        public async Task AssignReqTaskBack_WithoutCurrentHandler_RemembersCurrentUser()
        {
            WfHandler handler = CreateHandler();
            WfReqTask actReqTask = SetTicketWithActReqTask(handler, CreateReqTask(11));
            actReqTask.RecentHandler = new UiUser { Dn = "cn=recent" };
            actReqTask.CurrentHandler = null;

            await handler.AssignReqTaskBack();

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActReqTask.AssignedGroup, Is.EqualTo("cn=recent"));
                Assert.That(handler.ActReqTask.RecentHandler, Is.SameAs(handler.userConfig.User));
            });
        }

        [Test]
        public async Task ChangeOwnerAndDelete_WithStoredTaskButWithoutDb_OnlyChangeTicket()
        {
            WfHandler handler = CreateHandler();
            WfReqTask actReqTask = SetTicketWithActReqTask(handler, CreateReqTask(11));
            actReqTask.Title = "changed";

            await handler.ChangeOwner();
            WfReqTask changedTask = handler.ActTicket.Tasks.Single();
            await handler.ConfDeleteReqTask();

            Assert.Multiple(() =>
            {
                Assert.That(changedTask, Is.SameAs(actReqTask));
                Assert.That(handler.ActTicket.Tasks, Is.Empty);
            });
        }

        [Test]
        public void GetRequestingOwner_WithUnknownOwner_IsEmpty()
        {
            WfHandler handler = CreateHandler();
            handler.AllOwners = [new FwoOwner { Id = 5, Name = "known" }];
            handler.ActReqTask = CreateReqTask(11);
            handler.ActReqTask.SetAddInfo(AdditionalInfoKeys.ReqOwner, "9");

            Assert.That(handler.GetRequestingOwner(), Is.Empty);
        }

        [Test]
        public async Task SetAddInfoInReqTask_WithUnreadableAdditionalInfo_ReportsError()
        {
            WfHandler handler = CreateHandler();
            List<string> messages = CaptureMessages(handler);
            WfReqTask reqTask = new() { Id = 11, AdditionalInfo = kInvalidAdditionalInfo };

            await handler.SetAddInfoInReqTask(reqTask, AdditionalInfoKeys.ReqOwner, "5");

            Assert.Multiple(() =>
            {
                Assert.That(reqTask.AdditionalInfo, Is.EqualTo(kInvalidAdditionalInfo));
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(messages[0], Does.Contain("JsonException"));
            });
        }

        [Test]
        public async Task RemoveAddInfoInReqTask_WithDb_RemovesKeyAndStoresAdditionalInfo()
        {
            RecordingWorkflowApiConn apiConn = new();
            WfHandler handler = CreateHandlerWithDb(apiConn);
            WfReqTask reqTask = CreateReqTask(11);
            reqTask.SetAddInfo(AdditionalInfoKeys.ReqOwner, "5");

            await handler.RemoveAddInfoInReqTask(reqTask, AdditionalInfoKeys.ReqOwner);

            Assert.Multiple(() =>
            {
                Assert.That(reqTask.GetAddInfoValue(AdditionalInfoKeys.ReqOwner), Is.Empty);
                Assert.That(apiConn.Count(RequestQueries.updateRequestTaskAdditionalInfo), Is.EqualTo(1));
            });
        }

        [Test]
        public async Task RemoveAddInfoInReqTask_WithUnreadableAdditionalInfo_ReportsError()
        {
            WfHandler handler = CreateHandler();
            List<string> messages = CaptureMessages(handler);
            WfReqTask reqTask = new() { Id = 11, AdditionalInfo = kInvalidAdditionalInfo };

            await handler.RemoveAddInfoInReqTask(reqTask, AdditionalInfoKeys.ReqOwner);

            Assert.Multiple(() =>
            {
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(messages[0], Does.Contain("JsonException"));
            });
        }

        [Test]
        public async Task HandlePathAnalysisAction_WithUnparsableParams_ReportsError()
        {
            WfHandler handler = CreateHandler();
            List<string> messages = CaptureMessages(handler);

            await handler.HandlePathAnalysisAction("null");

            Assert.Multiple(() =>
            {
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(messages[0], Does.StartWith("JsonException"));
                Assert.That(handler.DisplayPathAnalysisMode, Is.False);
            });
        }

        [Test]
        public async Task HandlePathAnalysisAction_WriteToDeviceList_StoresFoundDevicesOnlyWithApiConnection()
        {
            WfHandler handler = CreateHandler();
            handler.ActReqTask = CreateReqTask(11);
            handler.ActReqTask.SetDeviceList([1]);
            string extParams = System.Text.Json.JsonSerializer.Serialize(new PathAnalysisActionParams { Option = PathAnalysisOptions.WriteToDeviceList });

            await handler.HandlePathAnalysisAction(extParams);
            List<int> devicesWithoutApiConnection = [.. handler.ActReqTask.GetDeviceList()];
            SetApiConnection(handler, new RecordingWorkflowApiConn());
            await handler.HandlePathAnalysisAction(extParams);

            Assert.Multiple(() =>
            {
                Assert.That(devicesWithoutApiConnection, Is.EqualTo(new List<int> { 1 }));
                // Without elements no device is on the path.
                Assert.That(handler.ActReqTask.GetDeviceList(), Is.Empty);
                Assert.That(handler.DisplayPathAnalysisMode, Is.False);
            });
        }

        [Test]
        public async Task HandlePathAnalysisAction_WithUnknownOption_DoesNothing()
        {
            WfHandler handler = CreateHandler();
            List<string> messages = CaptureMessages(handler);

            await handler.HandlePathAnalysisAction("{\"option\":5}");

            Assert.Multiple(() =>
            {
                Assert.That(messages, Is.Empty);
                Assert.That(handler.DisplayPathAnalysisMode, Is.False);
            });
        }
    }
}
