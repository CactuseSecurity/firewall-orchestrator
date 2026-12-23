using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Workflow;
using FWO.Services;
using FWO.Services.Workflow;
using NUnit.Framework;
using System.Reflection;
using static FWO.Test.WfHandlerTestAccess;

namespace FWO.Test
{
    /// <summary>
    /// Covers error paths, the saving of new and promoted tickets, and visibility guards of the ticket handling in <see cref="WfHandler"/>.
    /// </summary>
    [TestFixture]
    internal class WfHandlerTicketsEdgeCaseTest
    {
        private const long kTicketId = 7;
        private const int kVisibleGroupId = 3;
        private const int kOtherGroupId = 5;
        private static readonly string kAccessTaskType = WfTaskType.access.ToString();

        private sealed class EdgeCaseApiConn : SimulatedApiConnection
        {
            public WfTicket Ticket { get; set; } = new() { Id = kTicketId };
            public int TicketReadCount { get; private set; }
            public int NewTicketCount { get; private set; }

            public override Task<T> SendQueryAsync<T>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                if (query == RequestQueries.getTicketById)
                {
                    TicketReadCount++;
                    return Task.FromResult((T)(object)Ticket);
                }
                if (query == RequestQueries.updateTicket)
                {
                    return Task.FromResult((T)(object)new ReturnId { UpdatedIdLong = Ticket.Id });
                }
                if (query == RequestQueries.newTicket)
                {
                    NewTicketCount++;
                    return Task.FromResult((T)(object)new ReturnIdWrapper { ReturnIds = null });
                }
                if (query == RequestQueries.getTicketsByParameters)
                {
                    return Task.FromResult((T)(object)new List<WfTicket>());
                }
                if (query == ModellingQueries.addHistoryEntry || query == ModellingQueries.addHistoryEntryAsService)
                {
                    return Task.FromResult((T)(object)new ReturnIdWrapper { ReturnIds = [] });
                }
                throw new AssertionException($"Unexpected query: {query}");
            }
        }

        private static WfHandler CreateHandler(EdgeCaseApiConn apiConn, WorkflowPhases phase = WorkflowPhases.request, UserConfig? userConfig = null)
        {
            WfHandler handler = new() { userConfig = userConfig ?? new UserConfig(), Phase = phase };
            SetDbAccess(handler, apiConn, phase);
            return handler;
        }

        private static UserConfig CreateVisibilityUserConfig()
        {
            UserConfig userConfig = new() { ReqVisibilityBased = true };
            userConfig.User.WorkflowVisibilityGroupIds = [kOtherGroupId];
            return userConfig;
        }

        private static StateMatrix CreateGroupTaggedMatrix()
        {
            return new StateMatrix
            {
                StateVisibilityGroupIds =
                {
                    [1] = [kVisibleGroupId],
                    [2] = [kOtherGroupId]
                }
            };
        }

        [Test]
        public async Task HandleInjectedTicketId_WithoutLaterActivePhase_ReturnsEmptyAndDoesNotOpenTicket()
        {
            EdgeCaseApiConn apiConn = new() { Ticket = new WfTicket { Id = kTicketId, StateId = 12 } };
            WfHandler handler = new();
            SetDbAccess(handler, apiConn, WorkflowPhases.request);
            handler.MasterStateMatrix.LowestEndState = 10;
            handler.MasterStateMatrix.IsLastActivePhase = false;

            string phase = await handler.HandleInjectedTicketId(WorkflowPhases.request, kTicketId);

            Assert.Multiple(() =>
            {
                Assert.That(phase, Is.Empty);
                Assert.That(handler.ActTicket.Id, Is.EqualTo(kTicketId));
                Assert.That(handler.DisplayTicketMode, Is.False);
            });
        }

        [Test]
        public async Task GetOpenTickets_WithUnsupportedInterval_Throws()
        {
            WfHandler handler = CreateHandler(new EdgeCaseApiConn());
            SetMatrix(handler, kAccessTaskType, new StateMatrix());

            await Assert.ThrowsAsync<NotSupportedException>(async () => await handler.GetOpenTickets(kAccessTaskType, 1, SchedulerInterval.Hours));
        }

        [Test]
        public async Task SelectTicket_WithReload_UsesReloadedTicket()
        {
            WfTicket reloadedTicket = new() { Id = kTicketId, Title = "Reloaded" };
            WfHandler handler = CreateHandler(new EdgeCaseApiConn { Ticket = reloadedTicket });
            typeof(WfHandler).GetField("ReloadTasks", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(handler, true);
            WfTicket oldTicket = new() { Id = kTicketId, Title = "Old" };
            handler.TicketList = [oldTicket];

            await handler.SelectTicket(oldTicket, ObjAction.edit, true);

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActTicket, Is.SameAs(reloadedTicket));
                Assert.That(handler.TicketList.Single(), Is.SameAs(reloadedTicket));
                Assert.That(handler.EditTicketMode, Is.True);
            });
        }

        [Test]
        public async Task ReloadTicket_WithoutDbAccess_ReturnsNull()
        {
            WfHandler handler = new();

            Task<WfTicket?> reload = (Task<WfTicket?>)InvokePrivate(handler, "ReloadTicket", new WfTicket { Id = kTicketId }, null)!;

            Assert.That(await reload, Is.Null);
        }

        [Test]
        public async Task TryReloadActTicket_WhenReloadThrows_ReportsErrorAndMarksTicketOutdated()
        {
            WfHandler handler = CreateHandler(new EdgeCaseApiConn());
            List<string> messages = CaptureMessages(handler);
            WfTicket actTicket = new() { Id = kTicketId };
            handler.ActTicket = actTicket;
            handler.TicketList = null!;

            TicketReloadResult result = await handler.TryReloadActTicket();

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.EqualTo(TicketReloadResult.ReadFailed));
                Assert.That(handler.ActTicket, Is.SameAs(actTicket));
                Assert.That(handler.ActTicketOutdated, Is.True);
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(messages[0], Does.StartWith(nameof(NullReferenceException)));
            });
        }

        [Test]
        public async Task SaveTicket_TicketNotInTicketList_SavesWithoutError()
        {
            WfHandler handler = CreateHandler(new EdgeCaseApiConn());
            List<string> messages = CaptureMessages(handler);
            // A direct-link ticket saved before the ticket list has loaded is not in the list yet.
            handler.ActTicket = new WfTicket { Id = kTicketId, StateId = 1 };
            handler.TicketList = [];

            long ticketId = await handler.SaveTicket(new WfStatefulObject { StateId = 1 });

            Assert.Multiple(() =>
            {
                Assert.That(ticketId, Is.EqualTo(kTicketId));
                Assert.That(messages, Is.Empty);
                Assert.That(handler.TicketList, Is.Empty);
            });
        }

        [Test]
        public async Task SaveTicket_PromotedOutsideRequestPhase_SynchronizesBeforeSavingWithoutReadingAgain()
        {
            EdgeCaseApiConn apiConn = new() { Ticket = new WfTicket { Id = kTicketId, StateId = 1 } };
            WfHandler handler = CreateHandler(apiConn, WorkflowPhases.approval);
            WfTicket ticket = new() { Id = kTicketId, StateId = 1 };
            handler.ActTicket = ticket;
            handler.TicketList = [ticket];
            handler.DisplaySaveTicketMode = true;

            long ticketId = await handler.SaveTicket(new WfStatefulObject { StateId = 5 });

            Assert.Multiple(() =>
            {
                Assert.That(ticketId, Is.EqualTo(kTicketId));
                Assert.That(handler.ActTicket.StateId, Is.EqualTo(5));
                // Only the update reads the stored ticket; the stored states are not taken over afterwards.
                Assert.That(apiConn.TicketReadCount, Is.EqualTo(1));
                Assert.That(handler.DisplaySaveTicketMode, Is.False);
            });
        }

        [Test]
        public async Task SaveTicket_NewTicketWithUnstoredRequester_UsesCurrentUserAsRequester()
        {
            EdgeCaseApiConn apiConn = new();
            WfHandler handler = CreateHandler(apiConn);
            handler.userConfig.User.DbId = 3;
            handler.SetTicketOpt(ObjAction.add);
            handler.ActTicket = new WfTicket { StateId = 0, Requester = new UiUser { DbId = 0, Name = "unstored" } };

            DateTime before = DateTime.UtcNow;
            await handler.SaveTicket(new WfStatefulObject { StateId = 0 });

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.NewTicketCount, Is.EqualTo(1));
                Assert.That(handler.ActTicket.Requester, Is.SameAs(handler.userConfig.User));
                Assert.That(handler.ActTicket.CreationDate.Kind, Is.EqualTo(DateTimeKind.Utc));
                Assert.That(handler.ActTicket.CreationDate, Is.InRange(before, DateTime.UtcNow));
                Assert.That(handler.TicketList, Has.Member(handler.ActTicket));
                Assert.That(handler.AddTicketMode, Is.False);
            });
        }

        [Test]
        public async Task SaveTicket_NewTicketWithoutAnyStoredUser_KeepsGivenRequester()
        {
            EdgeCaseApiConn apiConn = new();
            WfHandler handler = CreateHandler(apiConn);
            handler.userConfig.User.DbId = 0;
            handler.SetTicketOpt(ObjAction.add);
            UiUser requester = new() { DbId = 0, Name = "unstored" };
            handler.ActTicket = new WfTicket { StateId = 0, Requester = requester };

            await handler.SaveTicket(new WfStatefulObject { StateId = 0 });

            Assert.That(handler.ActTicket.Requester, Is.SameAs(requester));
        }

        [Test]
        public async Task SaveTicket_NewTicketWithoutRequester_UsesCurrentUser()
        {
            EdgeCaseApiConn apiConn = new();
            WfHandler handler = CreateHandler(apiConn);
            handler.SetTicketOpt(ObjAction.add);
            handler.ActTicket = new WfTicket { StateId = 0, Requester = null };

            await handler.SaveTicket(new WfStatefulObject { StateId = 0 });

            Assert.That(handler.ActTicket.Requester, Is.SameAs(handler.userConfig.User));
        }

        [Test]
        public async Task UpdateRequestTasksAndTicket_WhenRequestTaskMoved_DerivesTicketState()
        {
            WfHandler handler = new()
            {
                Phase = WorkflowPhases.planning,
                MasterStateMatrix = new StateMatrix
                {
                    LowestInputState = 0,
                    LowestStartedState = 10,
                    LowestEndState = 20,
                    DerivedStates = { [15] = 16 }
                }
            };
            SetMatrix(handler, kAccessTaskType, new StateMatrix { LowestInputState = 0, LowestStartedState = 10, LowestEndState = 20 });
            WfReqTask reqTask = new() { Id = 11, TicketId = kTicketId, TaskType = kAccessTaskType, StateId = 5 };
            handler.ActTicket = new WfTicket { Id = kTicketId, StateId = 15, Tasks = [reqTask] };

            await InvokePrivateAsync(handler, "UpdateRequestTasksAndTicket", [null]);

            Assert.Multiple(() =>
            {
                Assert.That(reqTask.StateId, Is.EqualTo(15));
                Assert.That(handler.ActTicket.StateId, Is.EqualTo(16));
            });
        }

        [Test]
        public async Task UpdateRequestTasksAndTicket_InRequestPhase_KeepsTicketState()
        {
            WfHandler handler = new()
            {
                Phase = WorkflowPhases.request,
                MasterStateMatrix = new StateMatrix { LowestStartedState = 10, LowestEndState = 20, DerivedStates = { [15] = 16 } }
            };
            SetMatrix(handler, kAccessTaskType, new StateMatrix { LowestStartedState = 10, LowestEndState = 20 });
            WfReqTask reqTask = new() { Id = 11, TicketId = kTicketId, TaskType = kAccessTaskType, StateId = 5 };
            handler.ActTicket = new WfTicket { Id = kTicketId, StateId = 15, Tasks = [reqTask] };

            await InvokePrivateAsync(handler, "UpdateRequestTasksAndTicket", [null]);

            Assert.Multiple(() =>
            {
                Assert.That(reqTask.StateId, Is.EqualTo(15));
                Assert.That(handler.ActTicket.StateId, Is.EqualTo(15));
            });
        }

        [Test]
        public void VisibilityChecks_WithoutVisibilityBasedWorkflow_AllowEverything()
        {
            WfHandler handler = new();
            WfReqTask hiddenTask = new() { Id = 11, TaskType = kAccessTaskType, StateId = 1 };
            WfTicket ticket = new() { Id = kTicketId, StateId = 1, Tasks = [hiddenTask] };

            bool objectVisible = (bool)InvokePrivate(handler, "CanViewStatefulObject", hiddenTask, CreateGroupTaggedMatrix(),
                "request-task", "11", new HashSet<int>())!;
            bool ticketVisible = (bool)InvokePrivate(handler, "ApplyVisibilityRestrictions", ticket)!;

            Assert.Multiple(() =>
            {
                Assert.That(objectVisible, Is.True);
                Assert.That(ticketVisible, Is.True);
                Assert.That(ticket.Tasks.Single(), Is.SameAs(hiddenTask));
            });
        }

        [Test]
        public void CanViewApproval_DecidesByStateVisibility()
        {
            WfHandler handler = new() { userConfig = CreateVisibilityUserConfig() };
            StateMatrix matrix = CreateGroupTaggedMatrix();

            bool visible = (bool)InvokePrivate(handler, "CanViewApproval", new WfApproval { Id = 1, StateId = 2 }, matrix, new HashSet<int>())!;
            bool hidden = (bool)InvokePrivate(handler, "CanViewApproval", new WfApproval { Id = 2, StateId = 1 }, matrix, new HashSet<int>())!;

            Assert.Multiple(() =>
            {
                Assert.That(visible, Is.True);
                Assert.That(hidden, Is.False);
            });
        }

        [Test]
        public void IsAssignedToCurrentUserGroup_MatchesUserDnAndGroups()
        {
            WfHandler handler = new();
            handler.userConfig.User.Dn = "cn=user,dc=test";
            handler.userConfig.User.Groups = ["cn=group,dc=test"];

            Assert.Multiple(() =>
            {
                Assert.That((bool)InvokePrivate(handler, "IsAssignedToCurrentUserGroup", "cn=user,dc=test")!, Is.True);
                Assert.That((bool)InvokePrivate(handler, "IsAssignedToCurrentUserGroup", "cn=group,dc=test")!, Is.True);
                Assert.That((bool)InvokePrivate(handler, "IsAssignedToCurrentUserGroup", "cn=other,dc=test")!, Is.False);
                Assert.That((bool)InvokePrivate(handler, "IsAssignedToCurrentUserGroup", " ")!, Is.False);
            });
        }

        [Test]
        public void IsExplicitlyAssigned_ChecksApproverOnlyForApprovals()
        {
            WfHandler handler = new();
            handler.userConfig.User.DbId = 4;
            handler.userConfig.User.Dn = "cn=user,dc=test";

            Assert.Multiple(() =>
            {
                Assert.That((bool)InvokePrivate(handler, "IsExplicitlyAssigned", new WfApproval { ApproverDn = "cn=user,dc=test" })!, Is.True);
                Assert.That((bool)InvokePrivate(handler, "IsExplicitlyAssigned", new WfApproval { ApproverDn = "cn=other,dc=test" })!, Is.False);
                Assert.That((bool)InvokePrivate(handler, "IsExplicitlyAssigned", new WfReqTask { AssignedGroup = "cn=other,dc=test" })!, Is.False);
                Assert.That((bool)InvokePrivate(handler, "IsExplicitlyAssigned",
                    new WfReqTask { CurrentHandler = new UiUser { DbId = 4 } })!, Is.True);
            });
        }

        [Test]
        public void IsAnyTaskOfTicketVisible_WithoutMatrixOfTaskType_ReturnsFalse()
        {
            WfHandler handler = new();
            WfTicket ticket = new()
            {
                Tasks = [new WfReqTask { TaskType = "unknown", StateId = 2 }]
            };

            Assert.That(handler.IsAnyTaskOfTicketVisible(ticket, [kOtherGroupId]), Is.False);
        }

        [Test]
        public void IsAnyTaskOfTicketVisible_IgnoresImplementationTasksWithoutMatrix_AndAcceptsVisibleApproval()
        {
            WfHandler handler = new();
            SetMatrix(handler, kAccessTaskType, CreateGroupTaggedMatrix());
            WfReqTask reqTask = new()
            {
                TaskType = kAccessTaskType,
                StateId = 1,
                ImplementationTasks = [new WfImplTask { TaskType = "unknown", StateId = 2 }]
            };
            WfTicket ticket = new() { Tasks = [reqTask] };

            bool visibleWithoutApproval = handler.IsAnyTaskOfTicketVisible(ticket, [kOtherGroupId]);
            reqTask.Approvals = [new WfApproval { StateId = 2 }];
            bool visibleWithApproval = handler.IsAnyTaskOfTicketVisible(ticket, [kOtherGroupId]);

            Assert.Multiple(() =>
            {
                Assert.That(visibleWithoutApproval, Is.False);
                Assert.That(visibleWithApproval, Is.True);
            });
        }

        [Test]
        public void PrepareTicketData_InAddMode_RaisesLowerRequestTaskStatesAndSetsPriorityDeadline()
        {
            WfHandler handler = new() { PrioList = [new WfPriority { NumPrio = 2, TicketDeadline = 3 }] };
            handler.SetTicketOpt(ObjAction.add);
            WfReqTask lowerTask = new() { StateId = 2 };
            WfReqTask higherTask = new() { StateId = 7 };
            handler.ActTicket = new WfTicket { StateId = 5, Priority = 2, Tasks = [lowerTask, higherTask] };

            InvokePrivate(handler, "PrepareTicketData");

            Assert.Multiple(() =>
            {
                Assert.That(lowerTask.StateId, Is.EqualTo(5));
                Assert.That(higherTask.StateId, Is.EqualTo(7));
                Assert.That(handler.ActTicket.DeadlineDate, Is.EqualTo(handler.userConfig.Today().AddDays(3)));
            });
        }

        [Test]
        public void PrepareTicketData_WithoutPriorityDeadline_LeavesDeadlineEmpty()
        {
            WfHandler handler = new() { PrioList = [new WfPriority { NumPrio = 2, TicketDeadline = 0 }] };
            WfReqTask reqTask = new() { StateId = 2 };
            handler.ActTicket = new WfTicket { StateId = 5, Priority = 2, Tasks = [reqTask] };

            InvokePrivate(handler, "PrepareTicketData");
            DateTime? deadlineWithZeroDays = handler.ActTicket.Deadline;
            handler.ActTicket.Priority = 9;
            InvokePrivate(handler, "PrepareTicketData");

            Assert.Multiple(() =>
            {
                Assert.That(deadlineWithZeroDays, Is.Null);
                Assert.That(handler.ActTicket.Deadline, Is.Null);
                // Outside of the add mode the request task states are left to the request task synchronization.
                Assert.That(reqTask.StateId, Is.EqualTo(2));
            });
        }

        [Test]
        public void PrepareTicketData_KeepsExistingDeadline()
        {
            DateTime deadline = new(2030, 1, 1);
            WfHandler handler = new() { PrioList = [new WfPriority { NumPrio = 2, TicketDeadline = 3 }] };
            handler.ActTicket = new WfTicket { Priority = 2, Deadline = deadline };

            InvokePrivate(handler, "PrepareTicketData");

            Assert.That(handler.ActTicket.Deadline, Is.EqualTo(deadline));
        }
    }
}
