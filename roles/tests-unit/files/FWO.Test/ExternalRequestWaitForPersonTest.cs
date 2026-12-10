using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Config.Api.Data;
using FWO.Data;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Workflow;
using FWO.ExternalSystems.FirewallWrite;
using FWO.Middleware.Server;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Tests the requests the provisioning of a ticket waits with for a person: the handler creates one for an entry a
    /// person implements, the sender checks it in every cycle by building the work list anew, and the end of the wait
    /// continues the provisioning, or rejects the tasks behind it if the awaited task was rejected.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    internal class ExternalRequestWaitForPersonTest
    {
        private const long kTicketId = 60;
        private const long kRequestId = 4;
        private const long kFirstReqTaskId = 201;
        private const long kSecondReqTaskId = 202;
        private const long kImplTaskId = 10;
        private const long kSecondReqTaskImplTaskId = 20;
        private const int kManagementId = 1;
        private const int kOpenStateId = 210;
        private const int kDoneStateId = 631;
        private const int kRejectedStateId = 700;

        /// <summary>Marks a request the provisioning waits with for a person, see <see cref="ExternalVarKeys.WaitForPerson"/>.</summary>
        private const string kWaitMarker = "\"WaitForPerson\":[1]";

        private static readonly List<WfExtState> kExtStates =
        [
            new() { Id = 1, Name = ExtStates.ExtReqInitialized.ToString(), StateId = 1 },
            new() { Id = 2, Name = ExtStates.ExtReqRequested.ToString(), StateId = 3 },
            new() { Id = 3, Name = ExtStates.ExtReqDone.ToString(), StateId = kDoneStateId },
            new() { Id = 4, Name = ExtStates.ExtReqRejected.ToString(), StateId = kRejectedStateId }
        ];

        /// <summary>
        /// Returns the ticket of the test and the open requests, keeps the task states written in the ticket, and
        /// records all calls.
        /// </summary>
        private sealed class WaitApiConn(WfTicket ticket) : ExtTicketHandlerTestApiConn
        {
            public List<ExternalRequest> OpenRequests { get; } = [];

            /// <summary>Requests of the ticket without finish date.</summary>
            public List<ExternalRequest> UnfinishedRequests { get; } = [];

            /// <summary>Descriptions of the alerts raised.</summary>
            public List<string> AlertDescriptions { get; } = [];

            public List<(string Query, object? Variables)> Calls { get; } = [];

            public override async Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                Calls.Add((query, variables));
                if (query == ExtRequestQueries.getAndLockOpenRequests)
                {
                    return (QueryResponseType)(object)new ExternalRequestDataHelper { ExternalRequests = OpenRequests };
                }
                if (query == ExtRequestQueries.getUnfinishedRequestsOfTicket)
                {
                    return (QueryResponseType)(object)UnfinishedRequests;
                }
                if (query == MonitorQueries.getOpenAlerts)
                {
                    return (QueryResponseType)(object)new List<Alert>();
                }
                if (query == MonitorQueries.addAlert)
                {
                    AlertDescriptions.Add(Variable(variables, "description")?.ToString() ?? "");
                    return (QueryResponseType)(object)new ReturnIdWrapper();
                }
                if (query == DeviceQueries.getManagementHierarchy)
                {
                    return (QueryResponseType)(object)new List<Management> { new() { Id = kManagementId } };
                }
                if (typeof(QueryResponseType) == typeof(WfTicket))
                {
                    return (QueryResponseType)(object)ticket;
                }
                if (typeof(QueryResponseType) == typeof(List<WfExtState>))
                {
                    return (QueryResponseType)(object)kExtStates;
                }
                if (typeof(QueryResponseType) == typeof(ConfigItem[]))
                {
                    return (QueryResponseType)(object)SimulatedUserConfig.GetAsConfigs();
                }
                if (typeof(QueryResponseType) == typeof(List<UiText>))
                {
                    return (QueryResponseType)(object)new List<UiText>();
                }
                if (query == RequestQueries.updateImplementationTaskState || query == RequestQueries.updateRequestTaskState)
                {
                    return (QueryResponseType)(object)new ReturnId { UpdatedIdLong = ApplyState(query, variables) };
                }
                return await base.SendQueryAsync<QueryResponseType>(query, variables, operationName, chunkingOptions);
            }

            public List<object> VariablesOf(string query)
            {
                return [.. Calls.Where(call => call.Query == query && call.Variables != null).Select(call => call.Variables!)];
            }

            private long ApplyState(string query, object? variables)
            {
                long id = Convert.ToInt64(Variable(variables, "id") ?? 0L);
                int stateId = Convert.ToInt32(Variable(variables, "state") ?? 0);
                WfStatefulObject? task = query == RequestQueries.updateImplementationTaskState
                    ? ticket.Tasks.SelectMany(reqTask => reqTask.ImplementationTasks).FirstOrDefault(implTask => implTask.Id == id)
                    : ticket.Tasks.FirstOrDefault(reqTask => reqTask.Id == id);
                if (task != null)
                {
                    task.StateId = stateId;
                }
                return id;
            }
        }

        /// <summary>Two request tasks with one implementation task each, the first one in the given state.</summary>
        private static WfTicket Ticket(int firstImplTaskStateId = kOpenStateId)
        {
            WfReqTask first = ReqTask(kFirstReqTaskId, 1);
            AddImplTask(first, kImplTaskId, firstImplTaskStateId);
            WfReqTask second = ReqTask(kSecondReqTaskId, 2);
            AddImplTask(second, kSecondReqTaskImplTaskId, kOpenStateId);
            return new WfTicket { Id = kTicketId, Title = "Ticket", StateId = kOpenStateId, Tasks = [first, second] };
        }

        private static WfReqTask ReqTask(long id, int taskNumber)
        {
            return new WfReqTask
            {
                Id = id,
                Title = $"Group {taskNumber}",
                TicketId = kTicketId,
                TaskNumber = taskNumber,
                TaskType = WfTaskType.group_create.ToString(),
                ManagementId = kManagementId,
                StateId = kOpenStateId
            };
        }

        private static void AddImplTask(WfReqTask reqTask, long id, int stateId)
        {
            reqTask.ImplementationTasks.Add(new WfImplTask
            {
                Id = id,
                Title = $"Implementation {id}",
                ReqTaskId = reqTask.Id,
                TicketId = kTicketId,
                TaskNumber = 1,
                TaskType = reqTask.TaskType,
                ManagementId = kManagementId,
                StateId = stateId
            });
        }

        private static GlobalDeviceSpecificSettings ManualSettings() => new() { ImplementationMode = ProvisioningImplementationMode.Manual };

        private static ExternalRequestHandler CreateHandler(WaitApiConn apiConnection, GlobalDeviceSpecificSettings? settings = null)
        {
            return new ExternalRequestHandler(new SimulatedUserConfig(), apiConnection, null).WithProvisioningSettings(settings ?? ManualSettings());
        }

        /// <summary>The request the provisioning waits with for the first implementation task, or for the first request task as a whole.</summary>
        private static ExternalRequest WaitRequest(long? implTaskId = kImplTaskId, string? state = null)
        {
            return new ExternalRequest
            {
                Id = kRequestId,
                TicketId = kTicketId,
                TaskNumber = 1,
                ImplTaskId = implTaskId,
                ExtRequestType = WfTaskType.group_create.ToString(),
                ExtRequestState = state ?? ExtStates.ExtReqInitialized.ToString(),
                ExtQueryVariables = "{\"WaitForPerson\":[1],\"ManagementId\":[1]}",
                Locked = true
            };
        }

        /// <summary>Runs the sender on the request; nothing may be written to a firewall.</summary>
        private static async Task RunSender(WaitApiConn apiConnection, ExternalRequest request, GlobalDeviceSpecificSettings? settings = null)
        {
            apiConnection.OpenRequests.Add(request);
            List<long> writtenImplTaskIds = [];
            Task<ModifyFirewallResult> Write(WfImplTask implTask, IReadOnlyList<int>? installOnGatewayIds, bool forceInstallOnGateways)
            {
                writtenImplTaskIds.Add(implTask.Id);
                return Task.FromResult(ModifyFirewallResult.Succeeded("written", []));
            }
            using ExternalRequestSender sender = new(apiConnection, new SimulatedGlobalConfig(), null, Write)
            {
                HandlerFactory = () => CreateHandler(apiConnection, settings)
            };
            List<string> failedRequests = await sender.Run();
            using (Assert.EnterMultipleScope())
            {
                Assert.That(failedRequests, Is.Empty);
                Assert.That(writtenImplTaskIds, Is.Empty);
            }
        }

        private static object? Variable(object? variables, string name)
        {
            return variables?.GetType().GetProperty(name)?.GetValue(variables);
        }

        private static List<string?> States(WaitApiConn apiConnection, string query)
        {
            return [.. apiConnection.VariablesOf(query).Select(variables => Variable(variables, "extRequestState")?.ToString())];
        }

        [Test]
        public async Task StartProvisioning_TaskOfAPerson_CreatesARequestWaitingForIt()
        {
            WaitApiConn apiConnection = new(Ticket());
            using ExternalRequestHandler handler = CreateHandler(apiConnection);

            bool result = await handler.StartProvisioning(kTicketId);

            List<object> created = apiConnection.VariablesOf(ExtRequestQueries.addExtRequest);
            using (Assert.EnterMultipleScope())
            {
                Assert.That(result, Is.True);
                Assert.That(created, Has.Count.EqualTo(1));
                Assert.That(Variable(created[0], "extQueryVariables")?.ToString(), Does.Contain(kWaitMarker));
                Assert.That(Variable(created[0], "implTaskId"), Is.EqualTo(kImplTaskId));
                Assert.That(Variable(created[0], "taskNumber"), Is.EqualTo(1));
                Assert.That(Variable(created[0], "extTaskType"), Is.EqualTo(WfTaskType.group_create.ToString()), "the task type of the awaited task");
                Assert.That(Variable(created[0], "extTicketSystem"), Is.EqualTo(""));
                Assert.That(Variable(created[0], "extTaskContent")?.ToString(), Does.Contain("request task 1, implementation task 1, which is implemented by a person"));
            }
        }

        [Test]
        public async Task StartProvisioning_RequestTaskWithoutImplementationTasks_WaitsForTheRequestTask()
        {
            WfTicket ticket = Ticket();
            ticket.Tasks[0].ImplementationTasks.Clear();
            WaitApiConn apiConnection = new(ticket);
            using ExternalRequestHandler handler = CreateHandler(apiConnection);

            await handler.StartProvisioning(kTicketId);

            List<object> created = apiConnection.VariablesOf(ExtRequestQueries.addExtRequest);
            using (Assert.EnterMultipleScope())
            {
                Assert.That(created, Has.Count.EqualTo(1));
                Assert.That(Variable(created[0], "extQueryVariables")?.ToString(), Does.Contain(kWaitMarker));
                Assert.That(Variable(created[0], "implTaskId"), Is.Null);
                Assert.That(Variable(created[0], "taskNumber"), Is.EqualTo(1));
            }
        }

        [Test]
        public async Task CheckWaitForPersonRequest_TaskStillOpen_KeepsWaiting()
        {
            WaitApiConn apiConnection = new(Ticket());
            using ExternalRequestHandler handler = CreateHandler(apiConnection);

            WaitForPersonCheck check = await handler.CheckWaitForPersonRequest(WaitRequest());

            using (Assert.EnterMultipleScope())
            {
                Assert.That(check.State, Is.EqualTo(ExtStates.ExtReqInProgress));
                Assert.That(check.Message, Does.Contain("implemented by a person"));
                Assert.That(apiConnection.VariablesOf(MonitorQueries.addAlert), Is.Empty, "a gap is not reported again in every cycle");
            }
        }

        [Test]
        public async Task CheckWaitForPersonRequest_RequestTaskStillOpen_KeepsWaiting()
        {
            WfTicket ticket = Ticket();
            ticket.Tasks[0].ImplementationTasks.Clear();
            WaitApiConn apiConnection = new(ticket);
            using ExternalRequestHandler handler = CreateHandler(apiConnection);

            WaitForPersonCheck check = await handler.CheckWaitForPersonRequest(WaitRequest(null));

            Assert.That(check.State, Is.EqualTo(ExtStates.ExtReqInProgress));
        }

        [Test]
        public async Task CheckWaitForPersonRequest_TaskDone_EndsTheWait()
        {
            WaitApiConn apiConnection = new(Ticket(kDoneStateId));
            using ExternalRequestHandler handler = CreateHandler(apiConnection);

            WaitForPersonCheck check = await handler.CheckWaitForPersonRequest(WaitRequest());

            using (Assert.EnterMultipleScope())
            {
                Assert.That(check.State, Is.EqualTo(ExtStates.ExtReqDone));
                Assert.That(check.Message, Does.Contain("is finished"));
            }
        }

        [Test]
        public async Task CheckWaitForPersonRequest_TaskRejected_RejectsTheWait()
        {
            WaitApiConn apiConnection = new(Ticket(kRejectedStateId));
            using ExternalRequestHandler handler = CreateHandler(apiConnection);

            WaitForPersonCheck check = await handler.CheckWaitForPersonRequest(WaitRequest());

            Assert.That(check.State, Is.EqualTo(ExtStates.ExtReqRejected));
        }

        [Test]
        public async Task CheckWaitForPersonRequest_TaskDeleted_DiscardsTheWait()
        {
            WaitApiConn apiConnection = new(Ticket());
            using ExternalRequestHandler handler = CreateHandler(apiConnection);

            WaitForPersonCheck check = await handler.CheckWaitForPersonRequest(WaitRequest(99));

            Assert.That(check.State, Is.EqualTo(ExtStates.ExtReqDiscarded));
        }

        [Test]
        public async Task CheckWaitForPersonRequest_TargetSetToAutomatic_EndsTheWait()
        {
            WaitApiConn apiConnection = new(Ticket());
            using ExternalRequestHandler handler = CreateHandler(apiConnection, new GlobalDeviceSpecificSettings());

            WaitForPersonCheck check = await handler.CheckWaitForPersonRequest(WaitRequest());

            using (Assert.EnterMultipleScope())
            {
                Assert.That(check.State, Is.EqualTo(ExtStates.ExtReqDone));
                Assert.That(check.Message, Does.Contain("no longer waited for"));
            }
        }

        [Test]
        public async Task Run_TaskStillOpen_SetsTheRequestInProgressOnly()
        {
            WaitApiConn apiConnection = new(Ticket());

            await RunSender(apiConnection, WaitRequest());

            using (Assert.EnterMultipleScope())
            {
                Assert.That(States(apiConnection, ExtRequestQueries.updateExtRequestProcess), Is.EqualTo(new List<string?> { ExtStates.ExtReqInProgress.ToString() }));
                Assert.That(apiConnection.VariablesOf(ExtRequestQueries.updateExtRequestFinal), Is.Empty);
                Assert.That(apiConnection.VariablesOf(ExtRequestQueries.addExtRequest), Is.Empty);
            }
        }

        [Test]
        public async Task Run_TaskStillOpenAndAlreadyInProgress_StoresNothing()
        {
            WaitApiConn apiConnection = new(Ticket());
            using ExternalRequestHandler handler = CreateHandler(apiConnection);
            ExternalRequest request = WaitRequest(state: ExtStates.ExtReqInProgress.ToString());
            request.LastProcessingResponse = (await handler.CheckWaitForPersonRequest(request)).Message;
            apiConnection.Calls.Clear();

            await RunSender(apiConnection, request);

            Assert.That(apiConnection.VariablesOf(ExtRequestQueries.updateExtRequestProcess), Is.Empty);
        }

        [Test]
        public async Task Run_TaskDone_AcknowledgesAndContinuesWithTheNextEntry()
        {
            WaitApiConn apiConnection = new(Ticket(kDoneStateId));

            await RunSender(apiConnection, WaitRequest());

            List<object> created = apiConnection.VariablesOf(ExtRequestQueries.addExtRequest);
            using (Assert.EnterMultipleScope())
            {
                Assert.That(States(apiConnection, ExtRequestQueries.updateExtRequestFinal), Does.Contain(ExtStates.ExtReqAcknowledged.ToString()));
                Assert.That(created, Has.Count.EqualTo(1));
                Assert.That(Variable(created[0], "implTaskId"), Is.EqualTo(kSecondReqTaskImplTaskId), "the next manual task is waited for");
                Assert.That(Variable(created[0], "extQueryVariables")?.ToString(), Does.Contain(kWaitMarker));
            }
        }

        [Test]
        public async Task Run_TaskDoneAndNextOneAutomatic_WritesTheNextOne()
        {
            WaitApiConn apiConnection = new(Ticket(kDoneStateId));

            await RunSender(apiConnection, WaitRequest(), new GlobalDeviceSpecificSettings());

            List<object> created = apiConnection.VariablesOf(ExtRequestQueries.addExtRequest);
            using (Assert.EnterMultipleScope())
            {
                Assert.That(created, Has.Count.EqualTo(1));
                Assert.That(Variable(created[0], "implTaskId"), Is.EqualTo(kSecondReqTaskImplTaskId));
                Assert.That(Variable(created[0], "extQueryVariables")?.ToString(), Does.Not.Contain(kWaitMarker), "the next task is written");
            }
        }

        /// <summary>
        /// The target of the awaited task was set to automatic: the wait is done while the task is still open, and FWO
        /// writes it; this is no finished write of an unfinished task, so nothing stops the provisioning.
        /// </summary>
        [Test]
        public async Task Run_TargetSetToAutomatic_EndsTheWaitAndWritesTheTask()
        {
            WaitApiConn apiConnection = new(Ticket());

            await RunSender(apiConnection, WaitRequest(), new GlobalDeviceSpecificSettings());

            List<object> created = apiConnection.VariablesOf(ExtRequestQueries.addExtRequest);
            using (Assert.EnterMultipleScope())
            {
                Assert.That(States(apiConnection, ExtRequestQueries.updateExtRequestFinal), Does.Contain(ExtStates.ExtReqAcknowledged.ToString()));
                Assert.That(created, Has.Count.EqualTo(1));
                Assert.That(Variable(created[0], "implTaskId"), Is.EqualTo(kImplTaskId));
                Assert.That(Variable(created[0], "extQueryVariables")?.ToString(), Does.Not.Contain(kWaitMarker), "the task is written");
                Assert.That(apiConnection.AlertDescriptions, Is.Empty);
            }
        }

        [Test]
        public async Task Run_TaskRejected_RejectsTheFollowingTasksAndCreatesNothing()
        {
            WfTicket ticket = Ticket(kRejectedStateId);
            WaitApiConn apiConnection = new(ticket);

            await RunSender(apiConnection, WaitRequest());

            using (Assert.EnterMultipleScope())
            {
                Assert.That(States(apiConnection, ExtRequestQueries.updateExtRequestFinal), Does.Contain(ExtStates.ExtReqAckRejected.ToString()));
                Assert.That(ticket.Tasks[1].StateId, Is.EqualTo(kRejectedStateId));
                Assert.That(apiConnection.VariablesOf(ExtRequestQueries.addExtRequest), Is.Empty);
            }
        }

        /// <summary>
        /// With an active planning phase the implementation tasks of a rejected request task do not follow its state by
        /// themselves; they are rejected explicitly, so that nothing writes them later.
        /// </summary>
        [Test]
        public async Task Run_TaskRejectedWithPlanning_RejectsTheOpenImplementationTasksOfTheFollowingTasks()
        {
            WfTicket ticket = Ticket(kRejectedStateId);
            WaitApiConn apiConnection = new(ticket) { PlanningPhaseActive = true };

            await RunSender(apiConnection, WaitRequest());

            using (Assert.EnterMultipleScope())
            {
                Assert.That(ticket.Tasks[1].StateId, Is.EqualTo(kRejectedStateId));
                Assert.That(ticket.Tasks[1].ImplementationTasks[0].StateId, Is.EqualTo(kRejectedStateId));
                Assert.That(apiConnection.History, Has.Some.Contains($"Implementation {kSecondReqTaskImplTaskId} on").And.Contains("not processed, request task 1 was rejected"));
            }
        }

        [Test]
        public async Task Run_TaskDeleted_DiscardsTheRequestAndContinues()
        {
            WaitApiConn apiConnection = new(Ticket(kDoneStateId));

            await RunSender(apiConnection, WaitRequest(99));

            using (Assert.EnterMultipleScope())
            {
                Assert.That(States(apiConnection, ExtRequestQueries.updateExtRequestFinal), Does.Contain(ExtStates.ExtReqDiscarded.ToString()));
                Assert.That(apiConnection.VariablesOf(ExtRequestQueries.addExtRequest), Has.Count.EqualTo(1));
            }
        }

        [Test]
        public async Task PatchState_RejectedByAnAdministrator_RejectsTheOpenAwaitedTaskAndTheFollowingTasks()
        {
            WfTicket ticket = Ticket();
            WaitApiConn apiConnection = new(ticket);
            using ExternalRequestHandler handler = CreateHandler(apiConnection);

            bool result = await handler.PatchState(WaitRequest(state: ExtStates.ExtReqRejected.ToString()));

            using (Assert.EnterMultipleScope())
            {
                Assert.That(result, Is.True);
                Assert.That(ticket.Tasks[0].ImplementationTasks[0].StateId, Is.EqualTo(kRejectedStateId));
                Assert.That(ticket.Tasks[1].StateId, Is.EqualTo(kRejectedStateId));
                Assert.That(apiConnection.VariablesOf(ExtRequestQueries.addExtRequest), Is.Empty);
            }
        }

        /// <summary>A firewall write of the implementation task of the second request task, written by a button while the ticket waited.</summary>
        private static ExternalRequest SingleWriteThatEndedAWait(string state)
        {
            return new ExternalRequest
            {
                Id = kRequestId + 1,
                TicketId = kTicketId,
                TaskNumber = 2,
                ImplTaskId = kSecondReqTaskImplTaskId,
                ExtRequestType = WfTaskType.group_create.ToString(),
                ExtRequestState = state,
                ExtQueryVariables = "{\"ManagementId\":[1],\"SingleImplTask\":[1],\"ResumeProvisioning\":[1]}"
            };
        }

        private static List<string?> FinalStatesOfTheWait(WaitApiConn apiConnection)
        {
            return [.. apiConnection.VariablesOf(ExtRequestQueries.updateExtRequestFinal)
                .Where(variables => Convert.ToInt64(Variable(variables, "id")) == kRequestId)
                .Select(variables => Variable(variables, "extRequestState")?.ToString())];
        }

        [Test]
        public async Task StartProvisioning_WhileWaiting_KeepsWaiting()
        {
            WaitApiConn apiConnection = new(Ticket());
            apiConnection.UnfinishedRequests.Add(UnlockedWait());
            using ExternalRequestHandler handler = CreateHandler(apiConnection);

            bool result = await handler.StartProvisioning(kTicketId);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(result, Is.True);
                Assert.That(FinalStatesOfTheWait(apiConnection), Is.Empty);
                Assert.That(apiConnection.VariablesOf(ExtRequestQueries.addExtRequest), Is.Empty);
            }
        }

        [Test]
        public async Task StartProvisioning_ButtonWritingManualTargetsWhileWaiting_EndsTheWaitAndWritesTheManualTask()
        {
            WaitApiConn apiConnection = new(Ticket());
            apiConnection.UnfinishedRequests.Add(UnlockedWait());
            using ExternalRequestHandler handler = CreateHandler(apiConnection);

            bool result = await handler.StartProvisioning(kTicketId, null, null, true);

            List<object> created = apiConnection.VariablesOf(ExtRequestQueries.addExtRequest);
            using (Assert.EnterMultipleScope())
            {
                Assert.That(result, Is.True);
                Assert.That(FinalStatesOfTheWait(apiConnection), Is.EqualTo(new List<string?> { ExtStates.ExtReqDiscarded.ToString() }));
                Assert.That(created, Has.Count.EqualTo(1));
                Assert.That(Variable(created[0], "implTaskId"), Is.EqualTo(kImplTaskId));
                Assert.That(Variable(created[0], "extQueryVariables")?.ToString(), Does.Not.Contain(kWaitMarker).And.Contain("\"ButtonRelease\":[0]"));
            }
        }

        [Test]
        public async Task StartProvisioning_ButtonWritingManualTargetsWhileTheSenderChecksTheWait_CreatesNothing()
        {
            WaitApiConn apiConnection = new(Ticket());
            apiConnection.UnfinishedRequests.Add(WaitRequest(state: ExtStates.ExtReqInProgress.ToString()));
            using ExternalRequestHandler handler = CreateHandler(apiConnection);

            await handler.StartProvisioning(kTicketId, null, null, true);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(FinalStatesOfTheWait(apiConnection), Is.Empty);
                Assert.That(apiConnection.VariablesOf(ExtRequestQueries.addExtRequest), Is.Empty);
            }
        }

        /// <summary>
        /// A wait created while a scope was released keeps the release: once its task can be written under the release, the
        /// wait is over.
        /// </summary>
        [Test]
        public async Task CheckWaitForPersonRequest_WaitCarryingARelease_EndsWhenTheReleasedTaskIsWritten()
        {
            WaitApiConn apiConnection = new(Ticket());
            using ExternalRequestHandler handler = CreateHandler(apiConnection);
            ExternalRequest request = WaitRequest();
            request.ExtQueryVariables = "{\"WaitForPerson\":[1],\"ManagementId\":[1],\"ButtonRelease\":[1]}";

            WaitForPersonCheck check = await handler.CheckWaitForPersonRequest(request);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(check.State, Is.EqualTo(ExtStates.ExtReqDone));
                Assert.That(check.Message, Does.Contain("no longer waited for"));
            }
        }

        [Test]
        public async Task ProvisionImplTask_ByButtonWhileTheSenderChecksTheWait_IsNotWritten()
        {
            WaitApiConn apiConnection = new(Ticket());
            ExternalRequest lockedWait = WaitRequest(state: ExtStates.ExtReqInProgress.ToString());
            apiConnection.UnfinishedRequests.Add(lockedWait);
            using ExternalRequestHandler handler = CreateHandler(apiConnection);

            bool result = await handler.ProvisionImplTask(kTicketId, kImplTaskId, true);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(result, Is.False);
                Assert.That(lockedWait.Locked, Is.True);
                Assert.That(FinalStatesOfTheWait(apiConnection), Is.Empty);
                Assert.That(apiConnection.VariablesOf(ExtRequestQueries.addExtRequest), Is.Empty);
            }
        }

        [Test]
        public async Task ProvisionImplTask_ByButtonWhileAnotherRequestRuns_IsNotWritten()
        {
            WaitApiConn apiConnection = new(Ticket());
            apiConnection.UnfinishedRequests.Add(new ExternalRequest { Id = 9, TicketId = kTicketId, ExtRequestType = WfTaskType.group_create.ToString() });
            using ExternalRequestHandler handler = CreateHandler(apiConnection);

            bool result = await handler.ProvisionImplTask(kTicketId, kImplTaskId, true);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(result, Is.False);
                Assert.That(apiConnection.VariablesOf(ExtRequestQueries.addExtRequest), Is.Empty);
                Assert.That(apiConnection.AlertDescriptions, Has.Some.Contains("still being processed"));
            }
        }

        [Test]
        public async Task ProvisionImplTask_ByButtonOnTheAwaitedTask_WritesItAndResumesAfterTheWrite()
        {
            WaitApiConn apiConnection = new(Ticket());
            apiConnection.UnfinishedRequests.Add(UnlockedWait());
            using ExternalRequestHandler handler = CreateHandler(apiConnection);

            bool result = await handler.ProvisionImplTask(kTicketId, kImplTaskId, true);

            List<object> created = apiConnection.VariablesOf(ExtRequestQueries.addExtRequest);
            using (Assert.EnterMultipleScope())
            {
                Assert.That(result, Is.True);
                Assert.That(FinalStatesOfTheWait(apiConnection), Is.EqualTo(new List<string?> { ExtStates.ExtReqDiscarded.ToString() }));
                Assert.That(created, Has.Count.EqualTo(1));
                Assert.That(Variable(created[0], "implTaskId"), Is.EqualTo(kImplTaskId));
                Assert.That(Variable(created[0], "extQueryVariables")?.ToString(), Does.Not.Contain(kWaitMarker), "the manual task is written");
                Assert.That(Variable(created[0], "extQueryVariables")?.ToString(), Does.Contain("\"ResumeProvisioning\":[1]"));
            }
        }

        [Test]
        public async Task ProvisionImplTask_ByButtonWhileWaiting_EndsTheWaitAndResumesAfterTheWrite()
        {
            WaitApiConn apiConnection = new(Ticket());
            apiConnection.UnfinishedRequests.Add(UnlockedWait());
            using ExternalRequestHandler handler = CreateHandler(apiConnection);

            bool result = await handler.ProvisionImplTask(kTicketId, kSecondReqTaskImplTaskId, true);

            List<object> created = apiConnection.VariablesOf(ExtRequestQueries.addExtRequest);
            using (Assert.EnterMultipleScope())
            {
                Assert.That(result, Is.True);
                Assert.That(FinalStatesOfTheWait(apiConnection), Is.EqualTo(new List<string?> { ExtStates.ExtReqDiscarded.ToString() }));
                Assert.That(created, Has.Count.EqualTo(1));
                Assert.That(Variable(created[0], "implTaskId"), Is.EqualTo(kSecondReqTaskImplTaskId));
                Assert.That(Variable(created[0], "extQueryVariables")?.ToString(), Does.Contain("\"SingleImplTask\":[1]").And.Contain("\"ResumeProvisioning\":[1]"));
            }
        }

        /// <summary>
        /// A wait created while the ticket was released by a button keeps the release when the button of an implementation
        /// task ends it, so that the provisioning after the write still writes the released manual tasks.
        /// </summary>
        [Test]
        public async Task ProvisionImplTask_ByButtonEndingAWaitWithARelease_KeepsTheRelease()
        {
            WaitApiConn apiConnection = new(Ticket());
            ExternalRequest wait = UnlockedWait();
            wait.ExtQueryVariables = "{\"WaitForPerson\":[1],\"ManagementId\":[1],\"ButtonRelease\":[0]}";
            apiConnection.UnfinishedRequests.Add(wait);
            using ExternalRequestHandler handler = CreateHandler(apiConnection);

            await handler.ProvisionImplTask(kTicketId, kImplTaskId, true);

            List<object> created = apiConnection.VariablesOf(ExtRequestQueries.addExtRequest);
            Assert.That(created, Has.Count.EqualTo(1));
            Assert.That(Variable(created[0], "extQueryVariables")?.ToString(), Does.Contain("\"ButtonRelease\":[0]").And.Contain("\"ResumeProvisioning\":[1]"));
        }

        [Test]
        public async Task ProvisionImplTask_WithoutButtonWhileWaiting_IsNotWrittenAndReported()
        {
            WaitApiConn apiConnection = new(Ticket());
            apiConnection.UnfinishedRequests.Add(UnlockedWait());
            using ExternalRequestHandler handler = CreateHandler(apiConnection, new GlobalDeviceSpecificSettings());

            bool result = await handler.ProvisionImplTask(kTicketId, kSecondReqTaskImplTaskId);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(result, Is.False);
                Assert.That(FinalStatesOfTheWait(apiConnection), Is.Empty);
                Assert.That(apiConnection.VariablesOf(ExtRequestQueries.addExtRequest), Is.Empty);
                Assert.That(apiConnection.AlertDescriptions, Has.Some.Contains("waits for a person"));
            }
        }

        [Test]
        public async Task ProvisionImplTask_ByButtonForAFinishedTask_KeepsTheWait()
        {
            WfTicket ticket = Ticket();
            ticket.Tasks[1].ImplementationTasks[0].StateId = kDoneStateId;
            WaitApiConn apiConnection = new(ticket);
            apiConnection.UnfinishedRequests.Add(UnlockedWait());
            using ExternalRequestHandler handler = CreateHandler(apiConnection);

            await handler.ProvisionImplTask(kTicketId, kSecondReqTaskImplTaskId, true);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(FinalStatesOfTheWait(apiConnection), Is.Empty);
                Assert.That(apiConnection.VariablesOf(ExtRequestQueries.addExtRequest), Is.Empty);
            }
        }

        [TestCase(nameof(ExtStates.ExtReqDone))]
        [TestCase(nameof(ExtStates.ExtReqRejected))]
        public async Task HandleStateChange_SingleTaskThatEndedAWait_ContinuesTheProvisioning(string state)
        {
            WfTicket ticket = Ticket();
            WaitApiConn apiConnection = new(ticket);
            using ExternalRequestHandler handler = CreateHandler(apiConnection);

            await handler.HandleStateChange(SingleWriteThatEndedAWait(state));

            List<object> created = apiConnection.VariablesOf(ExtRequestQueries.addExtRequest);
            using (Assert.EnterMultipleScope())
            {
                Assert.That(created, Has.Count.EqualTo(1), "the provisioning waits again for the open manual task");
                Assert.That(Variable(created[0], "implTaskId"), Is.EqualTo(kImplTaskId));
                Assert.That(Variable(created[0], "extQueryVariables")?.ToString(), Does.Contain(kWaitMarker));
                Assert.That(ticket.Tasks[0].StateId, Is.EqualTo(kOpenStateId), "the task before it stays open");
            }
        }

        /// <summary>
        /// The button wrote the awaited task itself and the write was rejected: as in the order, the following tasks are
        /// rejected, so that none of them overtakes it, and nothing is left to continue with.
        /// </summary>
        [Test]
        public async Task HandleStateChange_RejectedButtonWriteOfTheAwaitedTask_RejectsTheFollowingTasks()
        {
            WfTicket ticket = Ticket();
            WaitApiConn apiConnection = new(ticket);
            using ExternalRequestHandler handler = CreateHandler(apiConnection);
            ExternalRequest request = SingleWriteThatEndedAWait(ExtStates.ExtReqRejected.ToString());
            request.TaskNumber = 1;
            request.ImplTaskId = kImplTaskId;

            await handler.HandleStateChange(request);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(ticket.Tasks[0].ImplementationTasks[0].StateId, Is.EqualTo(kRejectedStateId));
                Assert.That(ticket.Tasks[1].StateId, Is.EqualTo(kRejectedStateId), "the following task does not overtake the rejected one");
                Assert.That(apiConnection.VariablesOf(ExtRequestQueries.addExtRequest), Is.Empty);
            }
        }

        /// <summary>
        /// The button wrote a task behind the awaited one and the write was rejected: the tasks after it are rejected, and
        /// the provisioning waits again for the awaited task before it.
        /// </summary>
        [Test]
        public async Task HandleStateChange_RejectedButtonWriteOfALaterTask_RejectsTheTasksAfterItAndWaitsAgain()
        {
            WfTicket ticket = Ticket();
            WfReqTask third = ReqTask(kSecondReqTaskId + 1, 3);
            AddImplTask(third, kSecondReqTaskImplTaskId + 10, kOpenStateId);
            ticket.Tasks.Add(third);
            WaitApiConn apiConnection = new(ticket);
            using ExternalRequestHandler handler = CreateHandler(apiConnection);

            await handler.HandleStateChange(SingleWriteThatEndedAWait(ExtStates.ExtReqRejected.ToString()));

            List<object> created = apiConnection.VariablesOf(ExtRequestQueries.addExtRequest);
            using (Assert.EnterMultipleScope())
            {
                Assert.That(third.StateId, Is.EqualTo(kRejectedStateId));
                Assert.That(ticket.Tasks[0].StateId, Is.EqualTo(kOpenStateId));
                Assert.That(created, Has.Count.EqualTo(1));
                Assert.That(Variable(created[0], "implTaskId"), Is.EqualTo(kImplTaskId));
                Assert.That(Variable(created[0], "extQueryVariables")?.ToString(), Does.Contain(kWaitMarker));
            }
        }

        [Test]
        public async Task HandleStateChange_SingleTaskWithoutWait_LetsNothingFollow()
        {
            WaitApiConn apiConnection = new(Ticket());
            using ExternalRequestHandler handler = CreateHandler(apiConnection);
            ExternalRequest request = SingleWriteThatEndedAWait(ExtStates.ExtReqDone.ToString());
            request.ExtQueryVariables = "{\"ManagementId\":[1],\"SingleImplTask\":[1]}";

            await handler.HandleStateChange(request);

            Assert.That(apiConnection.VariablesOf(ExtRequestQueries.addExtRequest), Is.Empty);
        }

        /// <summary>A request waiting for the first implementation task the sender is not checking right now.</summary>
        private static ExternalRequest UnlockedWait()
        {
            ExternalRequest request = WaitRequest(state: ExtStates.ExtReqInProgress.ToString());
            request.Locked = false;
            return request;
        }

        [Test]
        public async Task PatchState_DoneByAnAdministratorWhileTheTaskIsOpen_WaitsAgain()
        {
            WaitApiConn apiConnection = new(Ticket());
            using ExternalRequestHandler handler = CreateHandler(apiConnection);

            await handler.PatchState(WaitRequest(state: ExtStates.ExtReqDone.ToString()));

            List<object> created = apiConnection.VariablesOf(ExtRequestQueries.addExtRequest);
            using (Assert.EnterMultipleScope())
            {
                Assert.That(created, Has.Count.EqualTo(1));
                Assert.That(Variable(created[0], "implTaskId"), Is.EqualTo(kImplTaskId));
                Assert.That(Variable(created[0], "extQueryVariables")?.ToString(), Does.Contain(kWaitMarker));
            }
        }
    }
}
