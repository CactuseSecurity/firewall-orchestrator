using FWO.Api.Client.Queries;
using FWO.Data;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Workflow;
using FWO.Middleware.Server;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Tests that the external request handler marks the implementation tasks the provisioning writes itself also while
    /// another request of the ticket runs, and removes the marks of the tasks it hands back to a person while the
    /// provisioning goes on (#6040). A provisioning that stops leaves its marks behind, as they count only while a request
    /// of the ticket carries the provisioning on (impltask_provisioning_running).
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    internal class ExternalRequestHandlerHandBackTest
    {
        private const long kTicketId = 64;
        private const long kRequestId = 8;
        private const long kReqTaskId = 601;
        private const long kImplTaskId = 80;
        private const long kOtherImplTaskId = 81;
        private const int kOpenStateId = 210;
        private const string kSingleImplTaskVariables = "{\"ManagementId\":[1],\"SingleImplTask\":[1]}";

        /// <summary>A ticket with a request task of two open implementation tasks, both marked as written automatically.</summary>
        private static WfTicket MarkedTicket(bool marked = true)
        {
            WfReqTask reqTask = new()
            {
                Id = kReqTaskId,
                Title = "Group",
                TicketId = kTicketId,
                TaskNumber = 1,
                TaskType = WfTaskType.group_create.ToString(),
                ManagementId = WaitForPersonTestApiConn.kManagementId,
                StateId = kOpenStateId
            };
            foreach (long implTaskId in new[] { kImplTaskId, kOtherImplTaskId })
            {
                WfImplTask implTask = new()
                {
                    Id = implTaskId,
                    Title = $"Implementation {implTaskId}",
                    ReqTaskId = kReqTaskId,
                    TicketId = kTicketId,
                    TaskNumber = reqTask.ImplementationTasks.Count + 1,
                    TaskType = reqTask.TaskType,
                    ManagementId = WaitForPersonTestApiConn.kManagementId,
                    StateId = kOpenStateId
                };
                implTask.SetImplementedAutomatically(marked);
                reqTask.ImplementationTasks.Add(implTask);
            }
            return new WfTicket { Id = kTicketId, Title = "Ticket", StateId = kOpenStateId, Tasks = [reqTask] };
        }

        private static ExternalRequest Request(string state, string extQueryVariables = "{\"ManagementId\":[1]}")
        {
            return new ExternalRequest
            {
                Id = kRequestId,
                TicketId = kTicketId,
                TaskNumber = 1,
                ImplTaskId = kImplTaskId,
                ExtRequestType = WfTaskType.group_create.ToString(),
                ExtRequestState = state,
                ExtQueryVariables = extQueryVariables
            };
        }

        private static ExternalRequestHandler CreateHandler(WaitForPersonTestApiConn apiConnection)
        {
            return new ExternalRequestHandler(new SimulatedUserConfig(), apiConnection, null).WithProvisioningSettings(new GlobalDeviceSpecificSettings());
        }

        private static bool IsMarked(WfTicket ticket, long implTaskId)
        {
            return ticket.Tasks.SelectMany(reqTask => reqTask.ImplementationTasks).Single(implTask => implTask.Id == implTaskId).IsImplementedAutomatically();
        }

        [Test]
        public async Task StartProvisioning_WhileAnotherRequestRuns_MarksTheTasksItWritesLater()
        {
            WfTicket ticket = MarkedTicket(false);
            WaitForPersonTestApiConn apiConnection = new(ticket);
            apiConnection.UnfinishedRequests.Add(new ExternalRequest { Id = 99, TicketId = kTicketId, ExtRequestState = ExtStates.ExtReqRequested.ToString() });
            using ExternalRequestHandler handler = CreateHandler(apiConnection);

            bool result = await handler.StartProvisioning(kTicketId);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(result, Is.True);
                Assert.That(apiConnection.VariablesOf(ExtRequestQueries.addExtRequest), Is.Empty, "the running request goes first");
                Assert.That(IsMarked(ticket, kImplTaskId), Is.True);
                Assert.That(IsMarked(ticket, kOtherImplTaskId), Is.True);
            }
        }

        /// <summary>
        /// Nothing follows a single implementation task written by its button, so a provisioning blocked by it marks
        /// nothing: no request would ever write the marked tasks. One that ended a wait resumes the provisioning.
        /// </summary>
        [TestCase(false, false)]
        [TestCase(true, true)]
        public async Task StartProvisioning_BlockedBySingleImplTaskRequest_MarksOnlyIfTheProvisioningResumes(bool resumes, bool expectedMarked)
        {
            WfTicket ticket = MarkedTicket(false);
            WaitForPersonTestApiConn apiConnection = new(ticket);
            string variables = resumes
                ? $"{{\"{ExternalVarKeys.SingleImplTask}\":[1],\"{ExternalVarKeys.ResumeProvisioning}\":[1]}}"
                : $"{{\"{ExternalVarKeys.SingleImplTask}\":[1]}}";
            apiConnection.UnfinishedRequests.Add(new ExternalRequest
            {
                Id = 99,
                TicketId = kTicketId,
                ExtRequestState = ExtStates.ExtReqRequested.ToString(),
                ExtQueryVariables = variables
            });
            using ExternalRequestHandler handler = CreateHandler(apiConnection);

            bool result = await handler.StartProvisioning(kTicketId);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(result, Is.True);
                Assert.That(apiConnection.VariablesOf(ExtRequestQueries.addExtRequest), Is.Empty);
                Assert.That(IsMarked(ticket, kImplTaskId), Is.EqualTo(expectedMarked));
                Assert.That(IsMarked(ticket, kOtherImplTaskId), Is.EqualTo(expectedMarked));
            }
        }

        /// <summary>
        /// The provisioning continuing after a finished write, blocked by a single implementation task a person pressed
        /// the button of meanwhile, writes no marks: the marks of the earlier run do not count while only that request runs,
        /// and one that resumes the provisioning keeps them.
        /// </summary>
        [TestCase(false)]
        [TestCase(true)]
        public async Task StartProvisioning_FollowUpBlockedBySingleImplTaskRequest_LeavesTheMarksOfEarlierRuns(bool resumes)
        {
            WfTicket ticket = MarkedTicket();
            WfImplTask writtenTask = ticket.Tasks[0].ImplementationTasks[0];
            writtenTask.StateId = WaitForPersonTestApiConn.kDoneStateId;
            writtenTask.SetImplementedAutomatically(false);
            WaitForPersonTestApiConn apiConnection = new(ticket);
            string variables = resumes
                ? $"{{\"{ExternalVarKeys.SingleImplTask}\":[1],\"{ExternalVarKeys.ResumeProvisioning}\":[1]}}"
                : $"{{\"{ExternalVarKeys.SingleImplTask}\":[1]}}";
            apiConnection.UnfinishedRequests.Add(new ExternalRequest
            {
                Id = 99,
                TicketId = kTicketId,
                ExtRequestState = ExtStates.ExtReqRequested.ToString(),
                ExtQueryVariables = variables
            });
            using ExternalRequestHandler handler = CreateHandler(apiConnection);

            bool result = await handler.StartProvisioning(kTicketId, null, Request(ExtStates.ExtReqDone.ToString()));

            using (Assert.EnterMultipleScope())
            {
                Assert.That(result, Is.True);
                Assert.That(apiConnection.VariablesOf(ExtRequestQueries.addExtRequest), Is.Empty);
                Assert.That(apiConnection.AlertDescriptions, Is.Empty, "the written task is finished, the provisioning does not stop");
                Assert.That(apiConnection.VariablesOf(RequestQueries.updateImplementationTaskAdditionalInfo), Is.Empty);
                Assert.That(IsMarked(ticket, kOtherImplTaskId), Is.True);
            }
        }

        /// <summary>
        /// The tasks on Manual targets a button released for the running request stay marked: FWO writes them after it.
        /// </summary>
        [Test]
        public async Task StartProvisioning_WhileAReleasedRequestRuns_KeepsTheMarksOfTheReleasedTasks()
        {
            WfTicket ticket = MarkedTicket();
            WaitForPersonTestApiConn apiConnection = new(ticket);
            apiConnection.UnfinishedRequests.Add(new ExternalRequest
            {
                Id = 99,
                TicketId = kTicketId,
                ExtRequestState = ExtStates.ExtReqRequested.ToString(),
                ExtQueryVariables = $"{{\"{ExternalVarKeys.ButtonRelease}\":[0]}}"
            });
            using ExternalRequestHandler handler = new ExternalRequestHandler(new SimulatedUserConfig(), apiConnection, null)
                .WithProvisioningSettings(new GlobalDeviceSpecificSettings { ImplementationMode = ProvisioningImplementationMode.Manual });

            bool result = await handler.StartProvisioning(kTicketId);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(result, Is.True);
                Assert.That(IsMarked(ticket, kImplTaskId), Is.True);
                Assert.That(IsMarked(ticket, kOtherImplTaskId), Is.True);
            }
        }

        /// <summary>
        /// A button writing manual targets that is blocked by a running request releases nothing: no request takes its
        /// release over, so the tasks on manual targets stay with a person and are not marked.
        /// </summary>
        [Test]
        public async Task StartProvisioning_BlockedButtonWritingManualTargets_DoesNotMarkTheManualTasks()
        {
            WfTicket ticket = MarkedTicket(false);
            WaitForPersonTestApiConn apiConnection = new(ticket);
            apiConnection.UnfinishedRequests.Add(new ExternalRequest { Id = 99, TicketId = kTicketId, ExtRequestState = ExtStates.ExtReqInProgress.ToString() });
            using ExternalRequestHandler handler = new ExternalRequestHandler(new SimulatedUserConfig(), apiConnection, null)
                .WithProvisioningSettings(new GlobalDeviceSpecificSettings { ImplementationMode = ProvisioningImplementationMode.Manual });

            bool result = await handler.StartProvisioning(kTicketId, writeManualTargets: true);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(result, Is.True);
                Assert.That(apiConnection.VariablesOf(ExtRequestQueries.addExtRequest), Is.Empty);
                Assert.That(IsMarked(ticket, kImplTaskId), Is.False);
                Assert.That(IsMarked(ticket, kOtherImplTaskId), Is.False);
            }
        }

        /// <summary>
        /// Tasks marked for a request that could not be created keep their marks: without a running request they no
        /// longer count, so nothing needs to be cleaned up.
        /// </summary>
        [Test]
        public async Task StartProvisioning_RequestCannotBeCreated_LeavesTheMarksWithoutARunningRequest()
        {
            WfTicket ticket = MarkedTicket(false);
            WaitForPersonTestApiConn apiConnection = new(ticket);
            apiConnection.FailingQueries.Add(ExtRequestQueries.addExtRequest);
            using ExternalRequestHandler handler = CreateHandler(apiConnection);

            bool result = await handler.StartProvisioning(kTicketId);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(result, Is.False);
                Assert.That(apiConnection.UnfinishedRequests, Is.Empty, "no request runs, so the marks do not count");
                Assert.That(apiConnection.VariablesOf(RequestQueries.updateImplementationTaskAdditionalInfo), Has.Count.EqualTo(2), "marked only");
                Assert.That(IsMarked(ticket, kImplTaskId), Is.True);
                Assert.That(IsMarked(ticket, kOtherImplTaskId), Is.True);
            }
        }

        /// <summary>
        /// A failure after the request was stored, e.g. a lost answer, leaves the marks: the request writes the tasks.
        /// </summary>
        [Test]
        public async Task StartProvisioning_FailureAfterTheRequestWasStored_KeepsTheMarks()
        {
            WfTicket ticket = MarkedTicket(false);
            WaitForPersonTestApiConn apiConnection = new(ticket) { FailedRequestIsStored = true };
            apiConnection.FailingQueries.Add(ExtRequestQueries.addExtRequest);
            using ExternalRequestHandler handler = CreateHandler(apiConnection);

            bool result = await handler.StartProvisioning(kTicketId);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(result, Is.False);
                Assert.That(apiConnection.UnfinishedRequests, Has.Count.EqualTo(1));
                Assert.That(IsMarked(ticket, kImplTaskId), Is.True);
                Assert.That(IsMarked(ticket, kOtherImplTaskId), Is.True);
            }
        }

        /// <summary>
        /// The provisioning stopping after a write whose task stays open leaves the marks: as no request of the ticket runs
        /// then, they no longer count.
        /// </summary>
        [Test]
        public async Task StartProvisioning_StopAfterAWriteWhoseTaskStaysOpen_LeavesTheMarks()
        {
            WfTicket ticket = MarkedTicket();
            WaitForPersonTestApiConn apiConnection = new(ticket);
            using ExternalRequestHandler handler = CreateHandler(apiConnection);

            bool result = await handler.StartProvisioning(kTicketId, null, Request(ExtStates.ExtReqDone.ToString()));

            using (Assert.EnterMultipleScope())
            {
                Assert.That(result, Is.False);
                Assert.That(apiConnection.AlertDescriptions, Has.Some.Contain("not written again"));
                Assert.That(apiConnection.VariablesOf(ExtRequestQueries.addExtRequest), Is.Empty);
                Assert.That(apiConnection.VariablesOf(RequestQueries.updateImplementationTaskAdditionalInfo), Is.Empty);
            }
        }

        /// <summary>
        /// A rejected task loses its mark, so that it can be changed when it is set back to an open state to be corrected,
        /// even while the provisioning writes other tasks of the ticket.
        /// </summary>
        [Test]
        public async Task PatchState_Rejected_RemovesTheMarksOfTheRejectedTasks()
        {
            WfTicket ticket = MarkedTicket();
            WaitForPersonTestApiConn apiConnection = new(ticket);
            using ExternalRequestHandler handler = CreateHandler(apiConnection);

            bool result = await handler.PatchState(Request(ExtStates.ExtReqRejected.ToString()));

            WfImplTask rejected = ticket.Tasks[0].ImplementationTasks[0];
            using (Assert.EnterMultipleScope())
            {
                Assert.That(result, Is.True);
                Assert.That(rejected.StateId, Is.EqualTo(WaitForPersonTestApiConn.kRejectedStateId));
                Assert.That(IsMarked(ticket, kImplTaskId), Is.False);
                Assert.That(IsMarked(ticket, kOtherImplTaskId), Is.False, "rejected with it");
            }
        }

        [Test]
        public async Task DiscardNotWritableRequest_SingleTask_HandsOnlyThisTaskBack()
        {
            WfTicket ticket = MarkedTicket();
            WaitForPersonTestApiConn apiConnection = new(ticket);
            using ExternalRequestHandler handler = CreateHandler(apiConnection);
            ExternalRequest request = Request(ExtStates.ExtReqInitialized.ToString(), kSingleImplTaskVariables);
            (WfImplTask? implTask, _) = await handler.LoadImplTaskOfRequest(request);

            await handler.DiscardNotWritableRequest(request, implTask!, "it has a placeholder.");

            using (Assert.EnterMultipleScope())
            {
                Assert.That(apiConnection.AlertDescriptions, Has.Some.Contain("not written"));
                Assert.That(IsMarked(ticket, kImplTaskId), Is.False, "the person told to correct the task can change it");
                Assert.That(IsMarked(ticket, kOtherImplTaskId), Is.True);
            }
        }
    }
}
