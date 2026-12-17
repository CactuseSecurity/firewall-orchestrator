using FWO.Api.Client.Queries;
using FWO.Data;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Workflow;
using FWO.ExternalSystems.FirewallWrite;
using FWO.Middleware.Server;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Tests that the external request handler marks the implementation tasks the provisioning writes itself also while
    /// another request of the ticket runs, and removes the marks of the tasks it hands back to a person, so that they
    /// are shown again in the implementation phase of the UI (#6040).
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
        /// release over, so the tasks on manual targets stay with a person and are not hidden.
        /// </summary>
        [Test]
        public async Task StartProvisioning_BlockedButtonWritingManualTargets_DoesNotHideTheManualTasks()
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

        /// <summary>Tasks marked for a request that could not be created are shown again, as nothing writes them.</summary>
        [Test]
        public async Task StartProvisioning_RequestCannotBeCreated_HandsTheMarkedTasksBack()
        {
            WfTicket ticket = MarkedTicket(false);
            WaitForPersonTestApiConn apiConnection = new(ticket);
            apiConnection.FailingQueries.Add(ExtRequestQueries.addExtRequest);
            using ExternalRequestHandler handler = CreateHandler(apiConnection);

            bool result = await handler.StartProvisioning(kTicketId);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(result, Is.False);
                Assert.That(apiConnection.VariablesOf(RequestQueries.updateImplementationTaskAdditionalInfo), Has.Count.EqualTo(4), "marked, then handed back");
                Assert.That(IsMarked(ticket, kImplTaskId), Is.False);
                Assert.That(IsMarked(ticket, kOtherImplTaskId), Is.False);
            }
        }

        /// <summary>
        /// A failure before the tasks are marked anew, e.g. a transient error reading the requests of the ticket, hands
        /// back the tasks marked by an earlier run as well: no request is created that would write them.
        /// </summary>
        [Test]
        public async Task StartProvisioning_FailsBeforeMarking_HandsBackTheMarksOfAnEarlierRun()
        {
            WfTicket ticket = MarkedTicket();
            WaitForPersonTestApiConn apiConnection = new(ticket);
            bool failed = false;
            apiConnection.QueryHook = query =>
            {
                if (query == ExtRequestQueries.getUnfinishedRequestsOfTicket && !failed)
                {
                    failed = true;
                    throw new InvalidOperationException("Transient failure.");
                }
            };
            using ExternalRequestHandler handler = CreateHandler(apiConnection);

            bool result = await handler.StartProvisioning(kTicketId);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(result, Is.False);
                Assert.That(apiConnection.VariablesOf(ExtRequestQueries.addExtRequest), Is.Empty);
                Assert.That(IsMarked(ticket, kImplTaskId), Is.False);
                Assert.That(IsMarked(ticket, kOtherImplTaskId), Is.False);
            }
        }

        /// <summary>
        /// A firewall write whose take-over into the ticket fails is not taken over later, so the provisioning of the
        /// ticket stops there: the marked tasks are handed back to a person.
        /// </summary>
        [Test]
        public async Task SenderRun_FollowUpOfAFirewallWriteFails_HandsTheMarkedTasksBack()
        {
            WfTicket ticket = MarkedTicket();
            WaitForPersonTestApiConn apiConnection = new(ticket);
            ExternalRequest request = Request(ExtStates.ExtReqInitialized.ToString());
            request.Locked = true;
            apiConnection.OpenRequests.Add(request);
            bool written = false;
            bool failed = false;
            Task<ModifyFirewallResult> Write(WfImplTask implTask, IReadOnlyList<int>? installOnGatewayIds, bool restrictToGateways)
            {
                written = true;
                return Task.FromResult(ModifyFirewallResult.Succeeded("written", []));
            }
            // the take-over starts with loading the ticket, which reads the ip protocols first
            apiConnection.QueryHook = query =>
            {
                if (written && !failed && query == StmQueries.getIpProtocols)
                {
                    failed = true;
                    throw new InvalidOperationException("Transient failure.");
                }
            };
            using ExternalRequestSender sender = new(apiConnection, new SimulatedGlobalConfig(), null, Write)
            {
                HandlerFactory = () => CreateHandler(apiConnection)
            };

            List<string> failedRequests = await sender.Run();

            using (Assert.EnterMultipleScope())
            {
                Assert.That(failedRequests, Is.Empty);
                Assert.That(failed, Is.True, "the take-over failed");
                Assert.That(request.ExtRequestState, Is.EqualTo(ExtStates.ExtReqDone.ToString()));
                Assert.That(IsMarked(ticket, kImplTaskId), Is.False);
                Assert.That(IsMarked(ticket, kOtherImplTaskId), Is.False);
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

        /// <summary>If the running requests cannot be read after a failure, the tasks are handed back, so that none stays hidden.</summary>
        [Test]
        public async Task StartProvisioning_FailureAndRunningRequestsUnreadable_HandsTheMarkedTasksBack()
        {
            WfTicket ticket = MarkedTicket(false);
            WaitForPersonTestApiConn apiConnection = new(ticket);
            apiConnection.FailingQueries.Add(ExtRequestQueries.addExtRequest);
            using ExternalRequestHandler handler = CreateHandler(apiConnection);
            int unfinishedQueries = 0;
            apiConnection.QueryHook = query =>
            {
                // the first read decides whether the provisioning is blocked, the second one fails
                if (query == ExtRequestQueries.getUnfinishedRequestsOfTicket && ++unfinishedQueries > 1)
                {
                    throw new InvalidOperationException("The query failed.");
                }
            };

            bool result = await handler.StartProvisioning(kTicketId);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(result, Is.False);
                Assert.That(IsMarked(ticket, kImplTaskId), Is.False);
                Assert.That(IsMarked(ticket, kOtherImplTaskId), Is.False);
            }
        }

        [Test]
        public async Task StartProvisioning_StopAfterAWriteWhoseTaskStaysOpen_HandsAllOpenTasksBack()
        {
            WfTicket ticket = MarkedTicket();
            WaitForPersonTestApiConn apiConnection = new(ticket);
            using ExternalRequestHandler handler = CreateHandler(apiConnection);

            bool result = await handler.StartProvisioning(kTicketId, null, Request(ExtStates.ExtReqDone.ToString()));

            using (Assert.EnterMultipleScope())
            {
                Assert.That(result, Is.False);
                Assert.That(apiConnection.AlertDescriptions, Has.Some.Contain("not written again"));
                Assert.That(IsMarked(ticket, kImplTaskId), Is.False);
                Assert.That(IsMarked(ticket, kOtherImplTaskId), Is.False, "nothing of the ticket is written any more");
            }
        }

        [TestCase(ExtStates.ExtReqDiscarded)]
        [TestCase(ExtStates.ExtReqAckRejected)]
        public async Task PatchStateByAdmin_RequestEndedWithoutResult_HandsAllOpenTasksBack(ExtStates state)
        {
            WfTicket ticket = MarkedTicket();
            WaitForPersonTestApiConn apiConnection = new(ticket);
            using ExternalRequestHandler handler = CreateHandler(apiConnection);

            bool result = await handler.PatchStateByAdmin(Request(state.ToString()));

            using (Assert.EnterMultipleScope())
            {
                Assert.That(result, Is.True);
                Assert.That(IsMarked(ticket, kImplTaskId), Is.False);
                Assert.That(IsMarked(ticket, kOtherImplTaskId), Is.False);
            }
        }

        /// <summary>
        /// A request the sender discards as no supported ticket system is given, e.g. of the former Check Point path,
        /// stopped the provisioning: nothing follows it, so the tasks marked while it blocked the ticket are handed back.
        /// </summary>
        [Test]
        public async Task SenderRun_UnsupportedRequestDiscarded_HandsTheMarkedTasksBack()
        {
            WfTicket ticket = MarkedTicket();
            WaitForPersonTestApiConn apiConnection = new(ticket);
            ExternalRequest request = Request(ExtStates.ExtReqRequested.ToString());
            request.ImplTaskId = null;
            request.ExtTicketSystem = "not json";
            request.Locked = true;
            apiConnection.OpenRequests.Add(request);
            using ExternalRequestSender sender = new(apiConnection, new SimulatedGlobalConfig())
            {
                HandlerFactory = () => CreateHandler(apiConnection)
            };

            List<string> failedRequests = await sender.Run();

            using (Assert.EnterMultipleScope())
            {
                Assert.That(failedRequests, Is.Empty);
                Assert.That(request.ExtRequestState, Is.EqualTo(ExtStates.ExtReqDiscarded.ToString()));
                Assert.That(IsMarked(ticket, kImplTaskId), Is.False);
                Assert.That(IsMarked(ticket, kOtherImplTaskId), Is.False);
            }
        }

        /// <summary>
        /// An admin closing a request while another request of the ticket carries the provisioning on, e.g. a request
        /// that had already finished, hands back only the task of the closed request; a single task written by its button
        /// carries nothing on, so all tasks are handed back beside it.
        /// </summary>
        [TestCase("{}", false)]
        [TestCase("{\"SingleImplTask\":[1]}", true)]
        public async Task PatchStateByAdmin_AnotherRequestRuns_HandsBackOnlyWhatNoRequestWrites(string runningVariables, bool allHandedBack)
        {
            WfTicket ticket = MarkedTicket();
            WaitForPersonTestApiConn apiConnection = new(ticket);
            apiConnection.UnfinishedRequests.Add(new ExternalRequest
            {
                Id = 99,
                TicketId = kTicketId,
                ExtRequestState = ExtStates.ExtReqInProgress.ToString(),
                ExtQueryVariables = runningVariables
            });
            using ExternalRequestHandler handler = CreateHandler(apiConnection);

            bool result = await handler.PatchStateByAdmin(Request(ExtStates.ExtReqDiscarded.ToString()));

            using (Assert.EnterMultipleScope())
            {
                Assert.That(result, Is.True);
                Assert.That(IsMarked(ticket, kImplTaskId), Is.False, "the task of the closed request");
                Assert.That(IsMarked(ticket, kOtherImplTaskId), Is.EqualTo(!allHandedBack));
            }
        }

        /// <summary>
        /// A state that keeps the request running, or a final state that could not be stored, leaves the tasks to the
        /// provisioning, which still writes them.
        /// </summary>
        [TestCase(ExtStates.ExtReqInProgress, false)]
        [TestCase(ExtStates.ExtReqRequested, false)]
        [TestCase(ExtStates.ExtReqDiscarded, true)]
        public async Task PatchStateByAdmin_RequestStillProcessed_KeepsTheMarks(ExtStates state, bool stateWriteFails)
        {
            WfTicket ticket = MarkedTicket();
            WaitForPersonTestApiConn apiConnection = new(ticket);
            if (stateWriteFails)
            {
                apiConnection.FailingQueries.Add(ExtRequestQueries.updateExtRequestFinal);
            }
            using ExternalRequestHandler handler = CreateHandler(apiConnection);

            await handler.PatchStateByAdmin(Request(state.ToString()));

            using (Assert.EnterMultipleScope())
            {
                Assert.That(IsMarked(ticket, kImplTaskId), Is.True);
                Assert.That(IsMarked(ticket, kOtherImplTaskId), Is.True);
                Assert.That(apiConnection.VariablesOf(RequestQueries.updateImplementationTaskAdditionalInfo), Is.Empty);
            }
        }

        /// <summary>A rejected task loses its mark, so that it is shown when it is set back to an open state to be corrected.</summary>
        [Test]
        public async Task PatchStateByAdmin_Rejected_RemovesTheMarksOfTheRejectedTasks()
        {
            WfTicket ticket = MarkedTicket();
            WaitForPersonTestApiConn apiConnection = new(ticket);
            using ExternalRequestHandler handler = CreateHandler(apiConnection);

            bool result = await handler.PatchStateByAdmin(Request(ExtStates.ExtReqRejected.ToString()));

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
        public async Task PatchStateByAdmin_TicketNoLongerExists_OnlyPatchesTheRequest()
        {
            WaitForPersonTestApiConn apiConnection = new(null);
            using ExternalRequestHandler handler = CreateHandler(apiConnection);

            bool result = await handler.PatchStateByAdmin(Request(ExtStates.ExtReqDiscarded.ToString()));

            using (Assert.EnterMultipleScope())
            {
                Assert.That(result, Is.True);
                Assert.That(apiConnection.VariablesOf(ExtRequestQueries.updateExtRequestFinal), Has.Count.EqualTo(1));
                Assert.That(apiConnection.VariablesOf(RequestQueries.updateImplementationTaskAdditionalInfo), Is.Empty);
            }
        }

        /// <summary>
        /// A ticket that cannot be loaded leaves the patch as it is: a rejection is not taken over, a discarded request
        /// stays discarded and the failure to hand back the tasks is only logged.
        /// </summary>
        [TestCase(ExtStates.ExtReqRejected, false)]
        [TestCase(ExtStates.ExtReqDiscarded, true)]
        public async Task PatchStateByAdmin_TicketCannotBeLoaded_HandsNothingBack(ExtStates state, bool expected)
        {
            WfTicket ticket = MarkedTicket();
            WaitForPersonTestApiConn apiConnection = new(ticket);
            apiConnection.FailingQueries.Add(StmQueries.getIpProtocols);
            using ExternalRequestHandler handler = CreateHandler(apiConnection);

            bool result = await handler.PatchStateByAdmin(Request(state.ToString()));

            using (Assert.EnterMultipleScope())
            {
                Assert.That(result, Is.EqualTo(expected));
                Assert.That(IsMarked(ticket, kImplTaskId), Is.True);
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
                Assert.That(IsMarked(ticket, kImplTaskId), Is.False, "the person told to correct the task sees it");
                Assert.That(IsMarked(ticket, kOtherImplTaskId), Is.True);
            }
        }
    }
}
