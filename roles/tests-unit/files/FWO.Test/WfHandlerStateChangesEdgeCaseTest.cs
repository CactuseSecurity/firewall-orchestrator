using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Data;
using FWO.Data.Workflow;
using FWO.Services;
using FWO.Services.Workflow;
using NUnit.Framework;
using System.Security.Claims;
using static FWO.Test.WfHandlerTestAccess;

namespace FWO.Test
{
    /// <summary>
    /// Covers error paths, bundled request tasks, monitoring cascades and helper fallbacks of the state changes in <see cref="WfHandler"/>.
    /// </summary>
    [TestFixture]
    internal class WfHandlerStateChangesEdgeCaseTest
    {
        private const long kTicketId = 7;
        private const string kBundleId = "bundle";
        private const int kRequested = 49;
        private const int kApprovalPending = 60;
        private const int kApproved = 99;
        private const int kInPlanning = 210;
        private const int kImplemented = 249;
        private static readonly string kAccessTaskType = WfTaskType.access.ToString();
        private static readonly HashSet<int> kApprovalOutcomeStates = [kApproved, 610];

        private static StateMatrix CreateApprovalPhaseMatrix()
        {
            return new StateMatrix
            {
                LowestInputState = kRequested,
                LowestStartedState = kApprovalPending,
                LowestEndState = kApproved,
                ApprovalLowestEndState = kApproved,
                HighestPhaseEndState = 349,
                ApprovalEndStates = [.. kApprovalOutcomeStates]
            };
        }

        private static StateMatrix CreateImplementationPhaseMatrix()
        {
            return new StateMatrix
            {
                LowestInputState = kApproved,
                LowestStartedState = kInPlanning,
                LowestEndState = kImplemented,
                ImplementationLowestEndState = kImplemented,
                ApprovalLowestEndState = kApproved,
                HighestPhaseEndState = 349,
                ApprovalEndStates = [.. kApprovalOutcomeStates]
            };
        }

        private static WfHandler CreateHandler(StateMatrix matrix, WorkflowPhases phase)
        {
            WfHandler handler = new() { Phase = phase, MasterStateMatrix = matrix, ActStateMatrix = matrix };
            SetMatrix(handler, kAccessTaskType, matrix);
            return handler;
        }

        private static WfReqTask CreateReqTask(long id, int stateId, string? bundleId = null)
        {
            WfReqTask reqTask = new() { Id = id, TicketId = kTicketId, TaskType = kAccessTaskType, StateId = stateId };
            if (bundleId != null)
            {
                reqTask.SetAddInfo(AdditionalInfoKeys.FlowBundleId, bundleId);
            }
            return reqTask;
        }

        private static WfImplTask CreateImplTask(long id, WfReqTask reqTask, int stateId)
        {
            return new WfImplTask { Id = id, TicketId = kTicketId, ReqTaskId = reqTask.Id, TaskType = kAccessTaskType, StateId = stateId };
        }

        private static WfTicket SetTicket(WfHandler handler, int stateId, params WfReqTask[] reqTasks)
        {
            WfTicket ticket = new() { Id = kTicketId, StateId = stateId, Tasks = [.. reqTasks] };
            handler.ActTicket = ticket;
            handler.TicketList = [ticket];
            return ticket;
        }

        [Test]
        public async Task PromoteTicket_WhenUpdateThrows_ReportsErrorAndReturnsFalse()
        {
            WfHandler handler = CreateHandler(CreateApprovalPhaseMatrix(), WorkflowPhases.approval);
            List<string> messages = CaptureMessages(handler);
            SetTicket(handler, kRequested);
            handler.TicketList = null!;
            handler.DisplayPromoteTicketMode = true;

            bool promoted = await handler.PromoteTicket(new WfStatefulObject { StateId = kApproved });

            Assert.Multiple(() =>
            {
                Assert.That(promoted, Is.False);
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(messages[0], Does.StartWith(nameof(NullReferenceException)));
                Assert.That(handler.DisplayPromoteTicketMode, Is.True);
            });
        }

        [Test]
        public async Task PromoteTasksAndTicket_WhenRequestTasksCannotFollow_ReportsErrorAndEndsEmailBundle()
        {
            WfHandler handler = CreateHandler(CreateApprovalPhaseMatrix(), WorkflowPhases.approval);
            handler.ActionHandler = new ActionHandler(new RecordingWorkflowApiConn(), handler);
            List<string> messages = CaptureMessages(handler);
            WfReqTask taskWithoutMatrix = CreateReqTask(11, kRequested);
            taskWithoutMatrix.TaskType = "unknown";
            SetTicket(handler, kRequested, taskWithoutMatrix);

            bool promoted = await handler.PromoteTasksAndTicket(new WfStatefulObject { StateId = kApproved });

            Assert.Multiple(() =>
            {
                Assert.That(promoted, Is.False);
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(messages[0], Does.StartWith(nameof(KeyNotFoundException)));
                Assert.That(handler.WorkflowEmailBundleId, Is.Null);
                Assert.That(handler.ActTicket.StateId, Is.EqualTo(kRequested));
            });
        }

        [Test]
        public async Task PromoteReqTask_WhenTicketCannotBeUpdated_ReportsErrorAndKeepsDialogOpen()
        {
            WfHandler handler = CreateHandler(CreateApprovalPhaseMatrix(), WorkflowPhases.approval);
            List<string> messages = CaptureMessages(handler);
            WfReqTask reqTask = CreateReqTask(11, kRequested);
            SetTicket(handler, kRequested, reqTask);
            handler.SetReqTaskEnv(reqTask);
            handler.TicketList = null!;
            handler.DisplayPromoteReqTaskMode = true;

            await handler.PromoteReqTask(new WfStatefulObject { StateId = kApprovalPending });

            Assert.Multiple(() =>
            {
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(messages[0], Does.StartWith(nameof(NullReferenceException)));
                Assert.That(handler.DisplayPromoteReqTaskMode, Is.True);
            });
        }

        [Test]
        public async Task PromoteReqTask_InPlanningWithBundledTask_PersistsBundledTaskAndRaisesItsImplTasks()
        {
            RecordingWorkflowApiConn apiConn = new();
            WfHandler handler = CreateHandler(CreateImplementationPhaseMatrix(), WorkflowPhases.planning);
            handler.userConfig.ReqConsiderBundling = true;
            SetDbAccess(handler, apiConn, WorkflowPhases.planning);
            WfReqTask selectedTask = CreateReqTask(11, kApproved, kBundleId);
            WfReqTask bundledTask = CreateReqTask(12, kApproved, kBundleId);
            WfImplTask bundledImplTask = CreateImplTask(22, bundledTask, kApproved);
            bundledTask.ImplementationTasks = [bundledImplTask];
            SetTicket(handler, kApproved, selectedTask, bundledTask);
            handler.SetReqTaskEnv(selectedTask);
            handler.DisplayPromoteReqTaskMode = true;

            await handler.PromoteReqTask(new WfStatefulObject { StateId = kInPlanning });

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActTicket.Tasks.Select(task => task.StateId), Is.All.EqualTo(kInPlanning));
                Assert.That(bundledTask.Start, Is.Not.Null);
                Assert.That(bundledImplTask.StateId, Is.EqualTo(kInPlanning));
                Assert.That(apiConn.Count(RequestQueries.updateRequestTaskState), Is.EqualTo(2));
                Assert.That(apiConn.Count(RequestQueries.updateImplementationTaskState), Is.EqualTo(1));
                Assert.That(handler.DisplayPromoteReqTaskMode, Is.False);
            });
        }

        [Test]
        public async Task PromoteLaggingBundledRequestTasks_TakesOverStartOnlyIfBundledTaskHasNone()
        {
            WfHandler handler = CreateHandler(CreateApprovalPhaseMatrix(), WorkflowPhases.approval);
            handler.userConfig.ReqConsiderBundling = true;
            DateTime ownStart = new(2026, 1, 1);
            WfReqTask selectedTask = CreateReqTask(11, kApprovalPending, kBundleId);
            WfReqTask startedTask = CreateReqTask(12, kRequested, kBundleId);
            startedTask.Start = ownStart;
            WfReqTask unstartedTask = CreateReqTask(13, kRequested, kBundleId);
            SetTicket(handler, kRequested, selectedTask, startedTask, unstartedTask);
            handler.SetReqTaskEnv(selectedTask);
            UiUser currentHandler = new() { DbId = 4, Name = "handler" };

            // no hidden followers: without visibility the bundle follows as a whole
            await InvokePrivateAsync(handler, "PromoteLaggingBundledRequestTasks", kApprovalPending, currentHandler, null);

            Assert.Multiple(() =>
            {
                Assert.That(startedTask.StateId, Is.EqualTo(kApprovalPending));
                Assert.That(startedTask.Start, Is.EqualTo(ownStart));
                Assert.That(unstartedTask.StateId, Is.EqualTo(kApprovalPending));
                // The selected task has not started either, so there is no start to take over.
                Assert.That(unstartedTask.Start, Is.Null);
                Assert.That(unstartedTask.CurrentHandler, Is.SameAs(currentHandler));
            });
        }

        [Test]
        public async Task PromoteImplTask_WhenTicketCannotBeUpdated_ReportsErrorAndKeepsDialogOpen()
        {
            WfHandler handler = CreateHandler(CreateImplementationPhaseMatrix(), WorkflowPhases.implementation);
            List<string> messages = CaptureMessages(handler);
            WfReqTask reqTask = CreateReqTask(11, kInPlanning);
            WfImplTask implTask = CreateImplTask(21, reqTask, kInPlanning);
            reqTask.ImplementationTasks = [implTask];
            SetTicket(handler, kInPlanning, reqTask);
            handler.SetImplTaskEnv(implTask);
            handler.TicketList = null!;
            handler.DisplayPromoteImplTaskMode = true;

            await handler.PromoteImplTask(new WfStatefulObject { StateId = kImplemented });

            Assert.Multiple(() =>
            {
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(messages[0], Does.StartWith(nameof(NullReferenceException)));
                Assert.That(handler.DisplayPromoteImplTaskMode, Is.True);
            });
        }

        [Test]
        public async Task PromoteImplTask_WithBundledTask_PersistsBundledTaskAndKeepsItsStop()
        {
            RecordingWorkflowApiConn apiConn = new();
            WfHandler handler = CreateHandler(CreateImplementationPhaseMatrix(), WorkflowPhases.implementation);
            handler.userConfig.ReqConsiderBundling = true;
            SetDbAccess(handler, apiConn, WorkflowPhases.implementation);
            DateTime bundledStop = new(2026, 1, 1);
            WfReqTask reqTask = CreateReqTask(11, kInPlanning, kBundleId);
            WfImplTask implTask = CreateImplTask(21, reqTask, kInPlanning);
            reqTask.ImplementationTasks = [implTask];
            WfReqTask bundledTask = CreateReqTask(12, kInPlanning, kBundleId);
            bundledTask.Stop = bundledStop;
            WfTicket ticket = SetTicket(handler, kInPlanning, reqTask, bundledTask);
            handler.SetImplTaskEnv(implTask);

            await handler.PromoteImplTask(new WfStatefulObject { StateId = kImplemented });

            Assert.Multiple(() =>
            {
                Assert.That(reqTask.StateId, Is.EqualTo(kImplemented));
                Assert.That(reqTask.Stop, Is.Not.Null);
                Assert.That(bundledTask.StateId, Is.EqualTo(kImplemented));
                Assert.That(bundledTask.Stop, Is.EqualTo(bundledStop));
                Assert.That(ticket.StateId, Is.EqualTo(kImplemented));
                Assert.That(apiConn.Count(RequestQueries.updateRequestTaskState), Is.EqualTo(2));
            });
        }

        [Test]
        public async Task AutoPromote_ApprovalScope_WithoutPendingStoredApproval_PromotesNothing()
        {
            WfHandler handler = CreateHandler(CreateApprovalPhaseMatrix(), WorkflowPhases.approval);
            WfReqTask reqTask = CreateReqTask(11, kApprovalPending);
            reqTask.Approvals = [new WfApproval { Id = 1, TaskId = 11, StateId = kApprovalPending }];
            SetTicket(handler, kApprovalPending, reqTask);
            WfApproval unknownApproval = new() { Id = 2, TaskId = 11, StateId = kApprovalPending };
            WfApproval approvalOfUnknownTask = new() { Id = 3, TaskId = 99, StateId = kApprovalPending };

            bool noApproval = await handler.AutoPromote(new WfStatefulObject { StateId = kApprovalPending }, WfObjectScopes.Approval, kApproved);
            bool unknownTask = await handler.AutoPromote(approvalOfUnknownTask, WfObjectScopes.Approval, kApproved);
            bool notStored = await handler.AutoPromote(unknownApproval, WfObjectScopes.Approval, kApproved);

            Assert.Multiple(() =>
            {
                Assert.That(noApproval, Is.False);
                Assert.That(unknownTask, Is.False);
                Assert.That(notStored, Is.False);
                Assert.That(reqTask.Approvals.Single().StateId, Is.EqualTo(kApprovalPending));
                Assert.That(unknownApproval.StateId, Is.EqualTo(kApprovalPending));
            });
        }

        [Test]
        public async Task PromoteApproval_WithUnknownRequestTask_LeavesApprovalUnchanged()
        {
            WfHandler handler = CreateHandler(CreateApprovalPhaseMatrix(), WorkflowPhases.approval);
            SetTicket(handler, kApprovalPending);
            WfApproval approval = new() { Id = 3, TaskId = 99, StateId = kApprovalPending };

            await InvokePrivateAsync(handler, "PromoteApproval", approval);

            Assert.That(approval.StateId, Is.EqualTo(kApprovalPending));
        }

        [Test]
        public async Task ChangeImplTaskStateForMonitoring_CascadingParents_UpdatesRequestTaskAndTicket()
        {
            WfHandler handler = CreateHandler(CreateImplementationPhaseMatrix(), WorkflowPhases.implementation);
            WfReqTask reqTask = CreateReqTask(11, kInPlanning);
            WfImplTask implTask = CreateImplTask(21, reqTask, kInPlanning);
            reqTask.ImplementationTasks = [implTask];
            WfTicket ticket = SetTicket(handler, kInPlanning, reqTask);

            await handler.ChangeImplTaskStateForMonitoring(ticket, reqTask, implTask, kImplemented, MonitoringStateChangeMode.CascadeParents);

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActImplTask.StateId, Is.EqualTo(kImplemented));
                Assert.That(reqTask.StateId, Is.EqualTo(kImplemented));
                Assert.That(handler.ActTicket.StateId, Is.EqualTo(kImplemented));
            });
        }

        [Test]
        public async Task ChangeApprovalStateForMonitoring_CascadingParents_ApprovesAndUpdatesRequestTaskAndTicket()
        {
            WfHandler handler = CreateHandler(CreateApprovalPhaseMatrix(), WorkflowPhases.approval);
            handler.userConfig.User.Dn = "cn=admin";
            WfApproval approval = new() { Id = 1, TaskId = 11, StateId = kApprovalPending };
            WfReqTask reqTask = CreateReqTask(11, kApprovalPending);
            reqTask.Approvals = [approval];
            WfTicket ticket = SetTicket(handler, kApprovalPending, reqTask);

            await handler.ChangeApprovalStateForMonitoring(ticket, reqTask, approval, kApproved, MonitoringStateChangeMode.CascadeParents);

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActApproval.StateId, Is.EqualTo(kApproved));
                Assert.That(handler.ActApproval.ApprovalDate, Is.Not.Null);
                Assert.That(handler.ActApproval.ApproverDn, Is.EqualTo("cn=admin"));
                Assert.That(handler.ActReqTask.StateId, Is.EqualTo(kApproved));
                Assert.That(handler.ActTicket.StateId, Is.EqualTo(kApproved));
            });
        }

        [Test]
        public void MonitoringActor_UsesFirstKnownIdentity()
        {
            WfHandler handler = new();
            handler.userConfig.User.DbId = 0;
            handler.userConfig.User.Name = "";
            handler.userConfig.User.Dn = "";
            string unknown = (string)InvokePrivate(handler, "MonitoringActor")!;
            handler.userConfig.User.DbId = 4;
            string userId = (string)InvokePrivate(handler, "MonitoringActor")!;
            handler.userConfig.User.Dn = "cn=user";
            string userDn = (string)InvokePrivate(handler, "MonitoringActor")!;
            handler.userConfig.User.Name = "user";
            string userName = (string)InvokePrivate(handler, "MonitoringActor")!;
            // An authenticated user without identity or uuid claim does not change the result.
            handler.AuthUser = new ClaimsPrincipal();
            string withoutIdentity = (string)InvokePrivate(handler, "MonitoringActor")!;
            handler.AuthUser = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "identity")], "test"));
            string identityName = (string)InvokePrivate(handler, "MonitoringActor")!;
            handler.AuthUser = new ClaimsPrincipal(new ClaimsIdentity([new Claim("x-hasura-uuid", "cn=uuid")], "test"));
            string uuid = (string)InvokePrivate(handler, "MonitoringActor")!;

            Assert.Multiple(() =>
            {
                Assert.That(unknown, Is.EqualTo("unknown"));
                Assert.That(userId, Is.EqualTo("4"));
                Assert.That(userDn, Is.EqualTo("cn=user"));
                Assert.That(userName, Is.EqualTo("user"));
                Assert.That(withoutIdentity, Is.EqualTo("user"));
                Assert.That(identityName, Is.EqualTo("identity"));
                Assert.That(uuid, Is.EqualTo("cn=uuid"));
            });
        }

        [Test]
        public void CurrentUserDn_PrefersAuthenticatedUserAndFallsBackToSystemUser()
        {
            WfHandler handler = new();
            handler.userConfig.User.Dn = "";
            string systemUser = (string)InvokePrivate(handler, "CurrentUserDn")!;
            handler.userConfig.User.Dn = "cn=user";
            string userDn = (string)InvokePrivate(handler, "CurrentUserDn")!;
            handler.AuthUser = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "identity")], "test"));
            string withoutUuid = (string)InvokePrivate(handler, "CurrentUserDn")!;
            handler.AuthUser = new ClaimsPrincipal(new ClaimsIdentity([new Claim("x-hasura-uuid", "cn=uuid")], "test"));
            string authenticatedDn = (string)InvokePrivate(handler, "CurrentUserDn")!;

            Assert.Multiple(() =>
            {
                Assert.That(systemUser, Is.EqualTo(GlobalConst.kSystemUser));
                Assert.That(userDn, Is.EqualTo("cn=user"));
                Assert.That(withoutUuid, Is.EqualTo("cn=user"));
                Assert.That(authenticatedDn, Is.EqualTo("cn=uuid"));
            });
        }

        [Test]
        public void GetStatefulObjectId_OfPlainStatefulObject_IsEmpty()
        {
            Assert.That(InvokePrivateStatic("GetStatefulObjectId", new WfStatefulObject()), Is.EqualTo(""));
        }

        [Test]
        public void GetBundledRequestTasks_WithoutBundleIdOrOtherState_ReturnsOnlyMatchingTasks()
        {
            WfHandler handler = new();
            handler.userConfig.ReqConsiderBundling = true;
            WfReqTask unbundledTask = CreateReqTask(10, kRequested);
            WfReqTask bundledTask = CreateReqTask(11, kRequested, kBundleId);
            WfReqTask movedBundledTask = CreateReqTask(12, kApproved, kBundleId);
            SetTicket(handler, kRequested, unbundledTask, bundledTask, movedBundledTask);

            List<WfReqTask> withoutBundle = (List<WfReqTask>)InvokePrivate(handler, "GetBundledRequestTasks", unbundledTask, null)!;
            List<WfReqTask> wholeBundle = (List<WfReqTask>)InvokePrivate(handler, "GetBundledRequestTasks", bundledTask, null)!;
            List<WfReqTask> bundleInState = (List<WfReqTask>)InvokePrivate(handler, "GetBundledRequestTasks", bundledTask, kRequested)!;

            Assert.Multiple(() =>
            {
                Assert.That(withoutBundle.Single(), Is.SameAs(unbundledTask));
                Assert.That(wholeBundle, Is.EqualTo(new List<WfReqTask> { bundledTask, movedBundledTask }));
                Assert.That(bundleInState.Single(), Is.SameAs(bundledTask));
            });
        }

        [Test]
        public void SyncReqTaskStartTime_TakesTheEarliestImplTaskStartAndKeepsAnExistingStart()
        {
            DateTime existingStart = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            DateTime earlyImplStart = new(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc);
            DateTime lateImplStart = new(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc);
            WfReqTask startedTask = CreateReqTask(11, kImplemented);
            startedTask.Start = existingStart;
            startedTask.ImplementationTasks = [new WfImplTask { Id = 21, Start = earlyImplStart }];
            WfReqTask unstartedTask = CreateReqTask(12, kImplemented);
            unstartedTask.ImplementationTasks =
            [
                new WfImplTask { Id = 22, Start = lateImplStart },
                new WfImplTask { Id = 23 },
                new WfImplTask { Id = 24, Start = earlyImplStart }
            ];
            WfReqTask taskWithoutStartedImplTasks = CreateReqTask(13, kImplemented);
            taskWithoutStartedImplTasks.ImplementationTasks = [new WfImplTask { Id = 25 }];
            WfReqTask taskWithoutImplTasks = CreateReqTask(14, kImplemented);

            WfHandler.SyncReqTaskStartTime(startedTask);
            WfHandler.SyncReqTaskStartTime(unstartedTask);
            WfHandler.SyncReqTaskStartTime(taskWithoutStartedImplTasks);
            WfHandler.SyncReqTaskStartTime(taskWithoutImplTasks);

            Assert.Multiple(() =>
            {
                Assert.That(startedTask.Start, Is.EqualTo(existingStart));
                Assert.That(unstartedTask.Start, Is.EqualTo(earlyImplStart));
                Assert.That(taskWithoutStartedImplTasks.Start, Is.Null);
                Assert.That(taskWithoutImplTasks.Start, Is.Null);
            });
        }
    }
}
