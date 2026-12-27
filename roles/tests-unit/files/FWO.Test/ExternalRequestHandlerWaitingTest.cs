using FWO.Api.Client.Queries;
using FWO.Data;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Workflow;
using FWO.Middleware.Server;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Tests the edge cases of the requests the provisioning of a ticket waits with for a person
    /// (ExternalRequestHandlerWaiting): a ticket or awaited task that no longer exists, a wait that is not over, the
    /// rejection of a wait for a request task or for a deleted implementation task, and what a new wait stores and
    /// describes: the planning, the reason of a gap, its management and owner.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    internal class ExternalRequestHandlerWaitingTest
    {
        private const long kTicketId = 61;
        private const long kRequestId = 5;
        private const long kFirstReqTaskId = 301;
        private const long kSecondReqTaskId = 302;
        private const long kImplTaskId = 30;
        private const long kSecondReqTaskImplTaskId = 40;
        private const int kPlanningStateId = 110;
        private const int kOpenStateId = 210;
        private const int kDoneStateId = WaitForPersonTestApiConn.kDoneStateId;
        private const int kRejectedStateId = WaitForPersonTestApiConn.kRejectedStateId;
        private const string kWaitMarker = "\"WaitForPerson\":[1]";

        /// <summary>Two request tasks with one implementation task each.</summary>
        private static WfTicket Ticket()
        {
            return new WfTicket
            {
                Id = kTicketId,
                Title = "Ticket",
                StateId = kOpenStateId,
                Tasks = [ReqTask(kFirstReqTaskId, 1, kImplTaskId), ReqTask(kSecondReqTaskId, 2, kSecondReqTaskImplTaskId)]
            };
        }

        private static WfReqTask ReqTask(long id, int taskNumber, long implTaskId)
        {
            WfReqTask reqTask = new()
            {
                Id = id,
                Title = $"Group {taskNumber}",
                TicketId = kTicketId,
                TaskNumber = taskNumber,
                TaskType = WfTaskType.group_create.ToString(),
                ManagementId = WaitForPersonTestApiConn.kManagementId,
                StateId = kOpenStateId
            };
            reqTask.ImplementationTasks.Add(new WfImplTask
            {
                Id = implTaskId,
                Title = $"Implementation {implTaskId}",
                ReqTaskId = id,
                TicketId = kTicketId,
                TaskNumber = 1,
                TaskType = reqTask.TaskType,
                ManagementId = WaitForPersonTestApiConn.kManagementId,
                StateId = kOpenStateId
            });
            return reqTask;
        }

        private static ExternalRequestHandler CreateHandler(WaitForPersonTestApiConn apiConnection, GlobalDeviceSpecificSettings? settings = null)
        {
            return new ExternalRequestHandler(new SimulatedUserConfig(), apiConnection, null)
                .WithProvisioningSettings(settings ?? new GlobalDeviceSpecificSettings { ImplementationMode = ProvisioningImplementationMode.Manual });
        }

        /// <summary>The request the provisioning waits with, for an implementation task or, without one, for the request task with the given number.</summary>
        private static ExternalRequest WaitRequest(long? implTaskId, string state, int taskNumber = 1)
        {
            return new ExternalRequest
            {
                Id = kRequestId,
                TicketId = kTicketId,
                TaskNumber = taskNumber,
                ImplTaskId = implTaskId,
                ExtRequestType = WfTaskType.group_create.ToString(),
                ExtRequestState = state,
                ExtQueryVariables = "{\"WaitForPerson\":[1],\"ManagementId\":[1]}"
            };
        }

        private static object? Variable(object? variables, string name) => WaitForPersonTestApiConn.Variable(variables, name);

        [Test]
        public async Task CheckWaitForPersonRequest_TicketNoLongerExists_DiscardsTheWait()
        {
            WaitForPersonTestApiConn apiConnection = new(null);
            using ExternalRequestHandler handler = CreateHandler(apiConnection);

            WaitForPersonCheck check = await handler.CheckWaitForPersonRequest(WaitRequest(kImplTaskId, ExtStates.ExtReqInProgress.ToString()));

            using (Assert.EnterMultipleScope())
            {
                Assert.That(check.State, Is.EqualTo(ExtStates.ExtReqDiscarded));
                Assert.That(check.Message, Is.EqualTo($"Ticket {kTicketId} no longer exists."));
            }
        }

        [Test]
        public async Task CheckWaitForPersonRequest_AwaitedRequestTaskDeleted_NamesTheRequestTask()
        {
            WaitForPersonTestApiConn apiConnection = new(Ticket());
            using ExternalRequestHandler handler = CreateHandler(apiConnection);

            WaitForPersonCheck check = await handler.CheckWaitForPersonRequest(WaitRequest(null, ExtStates.ExtReqInProgress.ToString(), 9));

            using (Assert.EnterMultipleScope())
            {
                Assert.That(check.State, Is.EqualTo(ExtStates.ExtReqDiscarded));
                Assert.That(check.Message, Does.Contain("The awaited request task 9 no longer exists"));
            }
        }

        [Test]
        public async Task HandleStateChange_WaitNotOver_ChangesNothing()
        {
            WfTicket ticket = Ticket();
            WaitForPersonTestApiConn apiConnection = new(ticket);
            using ExternalRequestHandler handler = CreateHandler(apiConnection);

            await handler.HandleStateChange(WaitRequest(kImplTaskId, ExtStates.ExtReqInProgress.ToString()));

            using (Assert.EnterMultipleScope())
            {
                Assert.That(apiConnection.VariablesOf(ExtRequestQueries.updateExtRequestFinal), Is.Empty, "the wait is not acknowledged");
                Assert.That(apiConnection.VariablesOf(ExtRequestQueries.addExtRequest), Is.Empty);
                Assert.That(ticket.Tasks.Select(task => task.StateId), Is.All.EqualTo(kOpenStateId));
            }
        }

        [Test]
        public async Task PatchState_RejectedWaitForAnOpenRequestTask_RejectsItAndTheFollowingTasks()
        {
            WfTicket ticket = Ticket();
            ticket.Tasks[0].ImplementationTasks.Clear();
            WaitForPersonTestApiConn apiConnection = new(ticket);
            using ExternalRequestHandler handler = CreateHandler(apiConnection);

            bool result = await handler.PatchState(WaitRequest(null, ExtStates.ExtReqRejected.ToString()));

            using (Assert.EnterMultipleScope())
            {
                Assert.That(result, Is.True);
                Assert.That(ticket.Tasks[0].StateId, Is.EqualTo(kRejectedStateId), "the awaited request task");
                Assert.That(ticket.Tasks[1].StateId, Is.EqualTo(kRejectedStateId), "the following request task");
                Assert.That(apiConnection.VariablesOf(ExtRequestQueries.addExtRequest), Is.Empty);
            }
        }

        [Test]
        public async Task PatchState_RejectedWaitForAFinishedRequestTask_KeepsItsState()
        {
            WfTicket ticket = Ticket();
            ticket.Tasks[0].ImplementationTasks.Clear();
            ticket.Tasks[0].StateId = kDoneStateId;
            WaitForPersonTestApiConn apiConnection = new(ticket);
            using ExternalRequestHandler handler = CreateHandler(apiConnection);

            await handler.PatchState(WaitRequest(null, ExtStates.ExtReqRejected.ToString()));

            using (Assert.EnterMultipleScope())
            {
                Assert.That(ticket.Tasks[0].StateId, Is.EqualTo(kDoneStateId));
                Assert.That(ticket.Tasks[1].StateId, Is.EqualTo(kRejectedStateId));
            }
        }

        [Test]
        public async Task PatchState_RejectedWaitForADeletedRequestTask_RejectsTheFollowingTasks()
        {
            WfTicket ticket = Ticket();
            WaitForPersonTestApiConn apiConnection = new(ticket);
            using ExternalRequestHandler handler = CreateHandler(apiConnection);

            await handler.PatchState(WaitRequest(null, ExtStates.ExtReqRejected.ToString(), 0));

            Assert.That(ticket.Tasks.Select(task => task.StateId), Is.All.EqualTo(kRejectedStateId));
        }

        [Test]
        public async Task PatchState_RejectedWaitForADeletedImplTask_RejectsOnlyTheFollowingTasks()
        {
            WfTicket ticket = Ticket();
            WaitForPersonTestApiConn apiConnection = new(ticket);
            using ExternalRequestHandler handler = CreateHandler(apiConnection);

            bool result = await handler.PatchState(WaitRequest(99, ExtStates.ExtReqRejected.ToString()));

            using (Assert.EnterMultipleScope())
            {
                Assert.That(result, Is.True);
                Assert.That(ticket.Tasks[0].ImplementationTasks[0].StateId, Is.EqualTo(kOpenStateId));
                Assert.That(ticket.Tasks[1].StateId, Is.EqualTo(kRejectedStateId));
            }
        }

        [Test]
        public async Task StartProvisioning_RequestTaskStillBeingPlanned_WaitsForThePlanning()
        {
            WfTicket ticket = Ticket();
            ticket.Tasks[0].StateId = kPlanningStateId;
            WaitForPersonTestApiConn apiConnection = new(ticket) { PlanningPhaseActive = true };
            using ExternalRequestHandler handler = CreateHandler(apiConnection, new GlobalDeviceSpecificSettings());

            bool result = await handler.StartProvisioning(kTicketId);

            List<object> created = apiConnection.VariablesOf(ExtRequestQueries.addExtRequest);
            using (Assert.EnterMultipleScope())
            {
                Assert.That(result, Is.True);
                Assert.That(created, Has.Count.EqualTo(1));
                Assert.That(Variable(created[0], "implTaskId"), Is.EqualTo(kImplTaskId));
                Assert.That(Variable(created[0], "extQueryVariables")?.ToString(), Does.Contain(kWaitMarker).And.Contain("\"ManagementId\":[1]"));
                Assert.That(Variable(created[0], "extTaskContent"), Is.EqualTo("Waits for request task 1, implementation task 1, which is still being planned."));
            }
        }

        [Test]
        public async Task StartProvisioning_TargetReroutedWithoutExternalTicketSystem_DescribesTheGap()
        {
            WaitForPersonTestApiConn apiConnection = new(Ticket());
            using ExternalRequestHandler handler = CreateHandler(apiConnection,
                new GlobalDeviceSpecificSettings { ImplementationMode = ProvisioningImplementationMode.RerouteToExternalTicketSystem });

            await handler.StartProvisioning(kTicketId);

            List<object> created = apiConnection.VariablesOf(ExtRequestQueries.addExtRequest);
            using (Assert.EnterMultipleScope())
            {
                Assert.That(created, Has.Count.EqualTo(1));
                Assert.That(Variable(created[0], "implTaskId"), Is.Null, "no external ticket system is selected, so the request task is waited for");
                Assert.That(Variable(created[0], "extTaskContent")?.ToString(), Does.StartWith("Waits for request task 1, which is implemented by a person: " +
                    "management 1 is set to external ticket system, but no external ticket system is selected for it."), "the reason of the gap follows");
            }
        }

        [Test]
        public async Task StartProvisioning_WaitForATaskWithoutOwner_StoresTheOwnerOfTheTicket()
        {
            WfTicket ticket = Ticket();
            ticket.Tasks[0].StateId = kDoneStateId;
            ticket.Tasks[0].ImplementationTasks[0].StateId = kDoneStateId;
            ticket.Tasks[0].Owners = [new FwoOwnerDataHelper { Owner = new FwoOwner { Id = 6 } }];
            WaitForPersonTestApiConn apiConnection = new(ticket);
            using ExternalRequestHandler handler = CreateHandler(apiConnection);

            await handler.StartProvisioning(kTicketId);

            List<object> created = apiConnection.VariablesOf(ExtRequestQueries.addExtRequest);
            using (Assert.EnterMultipleScope())
            {
                Assert.That(created, Has.Count.EqualTo(1));
                Assert.That(Variable(created[0], "implTaskId"), Is.EqualTo(kSecondReqTaskImplTaskId));
                Assert.That(Variable(created[0], "ownerId"), Is.EqualTo(6), "the owner of the first task of the ticket");
            }
        }

        [Test]
        public async Task StartProvisioning_WaitForARequestTaskWithoutManagement_StoresNoManagementButItsOwner()
        {
            WfTicket ticket = Ticket();
            ticket.Tasks[0].ImplementationTasks.Clear();
            ticket.Tasks[0].ManagementId = null;
            ticket.Tasks[0].Owners = [new FwoOwnerDataHelper { Owner = new FwoOwner { Id = 5 } }];
            WaitForPersonTestApiConn apiConnection = new(ticket);
            using ExternalRequestHandler handler = CreateHandler(apiConnection);

            await handler.StartProvisioning(kTicketId);

            List<object> created = apiConnection.VariablesOf(ExtRequestQueries.addExtRequest);
            using (Assert.EnterMultipleScope())
            {
                Assert.That(created, Has.Count.EqualTo(1));
                Assert.That(Variable(created[0], "implTaskId"), Is.Null);
                Assert.That(Variable(created[0], "ownerId"), Is.EqualTo(5));
                Assert.That(Variable(created[0], "extQueryVariables")?.ToString(), Does.Contain(kWaitMarker).And.Not.Contain("ManagementId"));
            }
        }
    }
}
