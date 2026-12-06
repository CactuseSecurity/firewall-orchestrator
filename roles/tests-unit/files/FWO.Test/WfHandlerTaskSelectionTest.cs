using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Data;
using FWO.Data.Workflow;
using FWO.Services.Workflow;
using NUnit.Framework;
using System.Reflection;

namespace FWO.Test
{
    /// <summary>
    /// The selection of the tickets and implementation tasks of the implementation and review pages by owner, gateway and
    /// assignment: only tasks in the phase, all filters apply, and the single owners together select what all owners select.
    /// </summary>
    [TestFixture]
    internal sealed class WfHandlerTaskSelectionTest
    {
        private const int kStateBeforePhase = 100;
        private const int kStateInPhase = 200;
        private const int kStateAfterPhase = 300;
        private const int kOwnerA = 1;
        private const int kOwnerB = 2;
        private const int kForeignOwner = 3;
        private static readonly int[] kMyOwners = [kOwnerA, kOwnerB];
        private static readonly int[] kOwnerAOnly = [kOwnerA];
        private static readonly int[] kOwnerBOnly = [kOwnerB];
        private static readonly long[] kTasksInOrAfterPhase = [2, 3];
        private static readonly long[] kTasksOfTicketInPhase = [12];
        private static readonly long[] kTaskInPhase = [11];

        private static WfHandler CreateHandler(PhaseVisibilityMode visibilityMode = PhaseVisibilityMode.AnyTask)
        {
            WfHandler handler = new()
            {
                userConfig = new SimulatedUserConfig { ReqOwnerBased = true },
                MasterStateMatrix = new StateMatrix
                {
                    LowestInputState = kStateInPhase,
                    LowestEndState = kStateAfterPhase,
                    VisibilityMode = visibilityMode
                }
            };
            FieldInfo? field = typeof(WfHandler).GetField("stateMatrixDict", BindingFlags.NonPublic | BindingFlags.Instance);
            StateMatrixDict matrices = (StateMatrixDict)field!.GetValue(handler)!;
            matrices.Matrices[WfTaskType.access.ToString()] = new StateMatrix { LowestInputState = kStateInPhase, LowestEndState = kStateAfterPhase };
            return handler;
        }

        private static WfImplTask CreateImplTask(long id, int stateId = kStateInPhase, int deviceId = 7)
        {
            return new WfImplTask { Id = id, StateId = stateId, DeviceId = deviceId, TaskType = WfTaskType.access.ToString() };
        }

        private static WfReqTask CreateReqTask(long id, int? ownerId, params WfImplTask[] implTasks)
        {
            return new WfReqTask
            {
                Id = id,
                Owners = ownerId == null ? [] : [new FwoOwnerDataHelper { Owner = new FwoOwner { Id = ownerId.Value } }],
                ImplementationTasks = [.. implTasks]
            };
        }

        private static WfTicket CreateTicket(long id, params WfReqTask[] reqTasks)
        {
            return new WfTicket { Id = id, StateId = kStateInPhase, Tasks = [.. reqTasks] };
        }

        private static List<long> TaskIds(WfHandler handler) => [.. handler.AllVisibleImplTasks.Select(task => task.Id)];

        private static List<long> TicketIds(WfHandler handler) => [.. handler.GetSelectedTickets().Select(ticket => ticket.Id)];

        [Test]
        public void SelectTasksByOwners_AllOwnersSelectWhatTheSingleOwnersSelect()
        {
            WfHandler handler = CreateHandler();
            handler.TicketList =
            [
                CreateTicket(1, CreateReqTask(10, kOwnerA, CreateImplTask(1))),
                CreateTicket(2, CreateReqTask(20, kOwnerB, CreateImplTask(2))),
                // visible to the user, e.g. as requester or admin, but neither of the owners of the user nor of any owner
                CreateTicket(3, CreateReqTask(30, kForeignOwner, CreateImplTask(3))),
                CreateTicket(4, CreateReqTask(40, null, CreateImplTask(4)))
            ];

            handler.SelectTasks(new WfTaskSelection { OwnerIds = kMyOwners });
            List<long> allTasks = TaskIds(handler);
            List<long> allTickets = TicketIds(handler);
            handler.SelectTasks(new WfTaskSelection { OwnerIds = kOwnerAOnly });
            List<long> tasksOfA = TaskIds(handler);
            handler.SelectTasks(new WfTaskSelection { OwnerIds = kOwnerBOnly });
            List<long> tasksOfB = TaskIds(handler);

            Assert.Multiple(() =>
            {
                Assert.That(allTasks, Is.EqualTo(tasksOfA.Concat(tasksOfB)));
                Assert.That(allTickets, Is.EqualTo(new List<long> { 1, 2 }));
                Assert.That(handler.AllVisibleImplTasks.All(task => task.TicketId == 2 && task.ReqTaskId == 20), Is.True);
            });
        }

        [Test]
        public void SelectTasksWithoutOwner_AllOwnersAlsoSelectTheTasksOfNoOwner()
        {
            WfHandler handler = CreateHandler();
            handler.TicketList =
            [
                CreateTicket(1, CreateReqTask(10, kOwnerA, CreateImplTask(1))),
                CreateTicket(3, CreateReqTask(30, kForeignOwner, CreateImplTask(3))),
                CreateTicket(4, CreateReqTask(40, null, CreateImplTask(4)))
            ];

            handler.SelectTasks(new WfTaskSelection { OwnerIds = kOwnerAOnly });
            List<long> ownedOnly = TicketIds(handler);
            handler.SelectTasks(new WfTaskSelection { OwnerIds = [], WithoutOwner = true });
            List<long> withoutOwner = TicketIds(handler);
            List<long> tasksWithoutOwner = TaskIds(handler);
            handler.SelectTasks(new WfTaskSelection { OwnerIds = kOwnerAOnly, WithoutOwner = true });

            Assert.Multiple(() =>
            {
                Assert.That(ownedOnly, Is.EqualTo(new List<long> { 1 }));
                // the ticket of a foreign owner belongs to an owner, so it is not selected without owner
                Assert.That(withoutOwner, Is.EqualTo(new List<long> { 4 }));
                Assert.That(tasksWithoutOwner, Is.EqualTo(new List<long> { 4 }));
                Assert.That(TicketIds(handler), Is.EqualTo(new List<long> { 1, 4 }));
            });
        }

        [Test]
        public void SelectTasksWithoutOwner_LeavesOutTasksRequestedByAnOwner()
        {
            WfHandler handler = CreateHandler();
            WfReqTask requestedByOwner = CreateReqTask(50, null, CreateImplTask(5));
            requestedByOwner.SetAddInfo(AdditionalInfoKeys.ReqOwner, kForeignOwner.ToString());
            handler.TicketList = [CreateTicket(5, requestedByOwner)];

            handler.SelectTasks(new WfTaskSelection { OwnerIds = [], WithoutOwner = true });

            Assert.That(TicketIds(handler), Is.Empty);
        }

        [Test]
        public async Task SelectTasksWithoutOwner_LeavesOutTicketsRegisteredForAnOwner()
        {
            WfHandler handler = CreateHandler();
            handler.TicketList = [CreateTicket(5, CreateReqTask(50, null, CreateImplTask(5)))];
            await LoadOwnerScope(handler, new OwnerTicketApiConnection(new TicketId { Id = 5, OwnerId = kOwnerA }), [.. kMyOwners]);

            handler.SelectTasks(new WfTaskSelection { OwnerIds = [], WithoutOwner = true });

            Assert.That(TicketIds(handler), Is.Empty);
        }

        /// <summary>Returns the tickets registered for owners (owner_ticket) and records the queries.</summary>
        private sealed class OwnerTicketApiConnection(params TicketId[] registrations) : SimulatedApiConnection
        {
            public List<string> Queries { get; } = [];

            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null,
                QueryChunkingOptions? chunkingOptions = null)
            {
                Queries.Add(query);
                return query == RequestQueries.getOwnerTicketIds
                    ? Task.FromResult((QueryResponseType)(object)registrations.ToList())
                    : throw new InvalidOperationException($"Unexpected query: {query}");
            }
        }

        private static Task LoadOwnerScope(WfHandler handler, ApiConnection apiConnection, List<int> ownerIds)
        {
            MethodInfo method = typeof(WfHandler).GetMethod("LoadOwnerScope", BindingFlags.NonPublic | BindingFlags.Instance)!;
            return (Task)method.Invoke(handler, [apiConnection, ownerIds])!;
        }

        [Test]
        public async Task SelectTasksByOwners_SelectsTicketsRegisteredForTheOwner()
        {
            WfHandler handler = CreateHandler();
            // registered for owner A, e.g. by the modelling, without request task of owner A
            handler.TicketList = [CreateTicket(5, CreateReqTask(50, null, CreateImplTask(5)))];
            await LoadOwnerScope(handler, new OwnerTicketApiConnection(new TicketId { Id = 5, OwnerId = kOwnerA }), [.. kMyOwners]);

            handler.SelectTasks(new WfTaskSelection { OwnerIds = kOwnerAOnly });
            List<long> ticketsOfA = TicketIds(handler);
            List<long> tasksOfA = TaskIds(handler);
            handler.SelectTasks(new WfTaskSelection { OwnerIds = kOwnerBOnly });
            List<long> ticketsOfB = TicketIds(handler);
            handler.SelectTasks(new WfTaskSelection { OwnerIds = kMyOwners });

            Assert.Multiple(() =>
            {
                Assert.That(ticketsOfA, Is.EqualTo(new List<long> { 5 }));
                Assert.That(tasksOfA, Is.EqualTo(new List<long> { 5 }));
                Assert.That(ticketsOfB, Is.Empty);
                Assert.That(TicketIds(handler), Is.EqualTo(new List<long> { 5 }));
                Assert.That(TaskIds(handler), Is.EqualTo(new List<long> { 5 }));
            });
        }

        [Test]
        public async Task LoadOwnerScope_LoadsTheRegistrationsOnlyForAnOwnerBasedWorkflow()
        {
            WfHandler handler = CreateHandler();
            handler.userConfig.ReqOwnerBased = false;
            OwnerTicketApiConnection apiConnection = new(new TicketId { Id = 5, OwnerId = kOwnerA });
            handler.TicketList = [CreateTicket(5, CreateReqTask(50, null, CreateImplTask(5)))];

            await LoadOwnerScope(handler, apiConnection, [.. kMyOwners]);
            handler.SelectTasks(new WfTaskSelection { OwnerIds = kOwnerAOnly });

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.Queries, Is.Empty);
                Assert.That(TicketIds(handler), Is.Empty);
            });
        }

        [Test]
        public void GetSelectedTickets_ShowsTheReloadedTicketsOfTheSelection()
        {
            WfHandler handler = CreateHandler();
            handler.TicketList = [CreateTicket(1, CreateReqTask(10, kOwnerA, CreateImplTask(1))), CreateTicket(2, CreateReqTask(20, kOwnerB, CreateImplTask(2)))];
            handler.SelectTasks(new WfTaskSelection { OwnerIds = kOwnerAOnly });
            // a reload replaces the ticket in the ticket list
            WfTicket reloaded = CreateTicket(1, CreateReqTask(10, kOwnerA, CreateImplTask(1, kStateAfterPhase)));
            reloaded.StateId = kStateAfterPhase;
            handler.TicketList[0] = reloaded;

            Assert.That(handler.GetSelectedTickets().Single(), Is.SameAs(reloaded));
        }

        [Test]
        public void SelectTasksByOwners_SelectsOnlyTheTasksOfTheOwnerInATicketOfSeveralOwners()
        {
            WfHandler handler = CreateHandler();
            handler.TicketList = [CreateTicket(1, CreateReqTask(10, kOwnerA, CreateImplTask(1)), CreateReqTask(11, kOwnerB, CreateImplTask(2)))];

            handler.SelectTasks(new WfTaskSelection { OwnerIds = kOwnerBOnly });

            Assert.Multiple(() =>
            {
                Assert.That(TaskIds(handler), Is.EqualTo(new List<long> { 2 }));
                Assert.That(TicketIds(handler), Is.EqualTo(new List<long> { 1 }));
            });
        }

        [Test]
        public void SelectTasksByOwners_SelectsTasksRequestedByTheOwner()
        {
            WfHandler handler = CreateHandler();
            WfReqTask reqTask = CreateReqTask(10, kForeignOwner, CreateImplTask(1));
            reqTask.SetAddInfo(AdditionalInfoKeys.ReqOwner, kOwnerA.ToString());
            handler.TicketList = [CreateTicket(1, reqTask)];

            handler.SelectTasks(new WfTaskSelection { OwnerIds = kOwnerAOnly });

            Assert.That(TaskIds(handler), Is.EqualTo(new List<long> { 1 }));
        }

        [Test]
        public void SelectTasksAssignedToMe_SelectsTheAssignedTasksAndTheirTickets()
        {
            WfHandler handler = CreateHandler();
            handler.userConfig.User.DbId = 42;
            handler.userConfig.User.Dn = "uid=me,dc=fwo";
            WfImplTask assignedTask = CreateImplTask(1);
            assignedTask.AssignedGroup = "uid=me,dc=fwo";
            WfImplTask handledTask = CreateImplTask(2);
            handledTask.CurrentHandler = new UiUser { DbId = 42 };
            WfTicket assignedTicket = CreateTicket(4, CreateReqTask(40, kOwnerA, CreateImplTask(4)));
            assignedTicket.CurrentHandler = new UiUser { DbId = 42 };
            handler.TicketList =
            [
                CreateTicket(1, CreateReqTask(10, kOwnerA, assignedTask, CreateImplTask(5))),
                CreateTicket(2, CreateReqTask(20, kOwnerA, handledTask)),
                CreateTicket(3, CreateReqTask(30, kOwnerA, CreateImplTask(3))),
                assignedTicket
            ];

            handler.SelectTasks(new WfTaskSelection { AssignedToMe = true });

            Assert.Multiple(() =>
            {
                Assert.That(TaskIds(handler), Is.EqualTo(new List<long> { 1, 2 }));
                Assert.That(TicketIds(handler), Is.EqualTo(new List<long> { 1, 2, 4 }));
            });
        }

        [Test]
        public void SelectTasksAssignedToMe_SelectsTasksAssignedToAGroupOfTheUser()
        {
            WfHandler handler = CreateHandler();
            handler.userConfig.User.DbId = 42;
            handler.userConfig.User.Groups = ["cn=reviewers,ou=groups,dc=fwo"];
            WfImplTask groupTask = CreateImplTask(1);
            groupTask.AssignedGroup = "CN=Reviewers,OU=Groups,DC=fwo";
            WfImplTask otherGroupTask = CreateImplTask(2);
            otherGroupTask.AssignedGroup = "cn=planners,ou=groups,dc=fwo";
            handler.TicketList = [CreateTicket(1, CreateReqTask(10, kOwnerA, groupTask)), CreateTicket(2, CreateReqTask(20, kOwnerA, otherGroupTask))];

            handler.SelectTasks(new WfTaskSelection { AssignedToMe = true });

            Assert.Multiple(() =>
            {
                Assert.That(TaskIds(handler), Is.EqualTo(new List<long> { 1 }));
                Assert.That(TicketIds(handler), Is.EqualTo(new List<long> { 1 }));
            });
        }

        [Test]
        public void SelectTasksByGateway_SelectsTheTasksOfTheGatewayAndTheirTickets()
        {
            WfHandler handler = CreateHandler();
            handler.TicketList =
            [
                CreateTicket(1, CreateReqTask(10, null, CreateImplTask(1, deviceId: 7), CreateImplTask(2, deviceId: 8))),
                CreateTicket(2, CreateReqTask(20, null, CreateImplTask(3, deviceId: 8))),
                CreateTicket(3, CreateReqTask(30, null))
            ];

            handler.SelectTasks(new WfTaskSelection { DeviceId = 7 });
            List<long> tasksOfGateway = TaskIds(handler);
            List<long> ticketsOfGateway = TicketIds(handler);
            handler.SelectTasks(new WfTaskSelection());

            Assert.Multiple(() =>
            {
                Assert.That(tasksOfGateway, Is.EqualTo(new List<long> { 1 }));
                Assert.That(ticketsOfGateway, Is.EqualTo(new List<long> { 1 }));
                Assert.That(TaskIds(handler), Is.EqualTo(new List<long> { 1, 2, 3 }));
                Assert.That(TicketIds(handler), Is.EqualTo(new List<long> { 1, 2, 3 }));
            });
        }

        [Test]
        public void SelectTasksByGateway_SelectsTheTaskForAllGatewaysOnEveryGateway()
        {
            WfHandler handler = CreateHandler();
            WfReqTask allGateways = CreateReqTask(10, null, new WfImplTask { Id = 1, StateId = kStateInPhase, TaskType = WfTaskType.access.ToString() });
            allGateways.SelectedDevices = $"[{WfReqTaskBase.kAllDevicesId}]";
            // e.g. the fallback task if no gateway was found
            WfReqTask withoutGateway = CreateReqTask(20, null, new WfImplTask { Id = 2, StateId = kStateInPhase, TaskType = WfTaskType.access.ToString() });
            handler.TicketList = [CreateTicket(1, allGateways), CreateTicket(2, withoutGateway)];

            handler.SelectTasks(new WfTaskSelection { DeviceId = 7 });

            Assert.Multiple(() =>
            {
                Assert.That(TaskIds(handler), Is.EqualTo(new List<long> { 1 }));
                Assert.That(TicketIds(handler), Is.EqualTo(new List<long> { 1 }));
            });
        }

        [Test]
        public void SelectTasks_CombinesOwnerGatewayAndAssignment()
        {
            WfHandler handler = CreateHandler();
            handler.userConfig.User.DbId = 42;
            WfImplTask assignedOnGateway = CreateImplTask(1, deviceId: 7);
            assignedOnGateway.CurrentHandler = new UiUser { DbId = 42 };
            WfImplTask assignedOnOtherGateway = CreateImplTask(2, deviceId: 8);
            assignedOnOtherGateway.CurrentHandler = new UiUser { DbId = 42 };
            WfImplTask assignedOfOtherOwner = CreateImplTask(4, deviceId: 7);
            assignedOfOtherOwner.CurrentHandler = new UiUser { DbId = 42 };
            handler.TicketList =
            [
                CreateTicket(1, CreateReqTask(10, kOwnerA, assignedOnGateway, assignedOnOtherGateway, CreateImplTask(3, deviceId: 7))),
                CreateTicket(2, CreateReqTask(20, kOwnerB, assignedOfOtherOwner)),
                CreateTicket(3, CreateReqTask(30, kOwnerA, CreateImplTask(5, deviceId: 7)))
            ];

            handler.SelectTasks(new WfTaskSelection { OwnerIds = kOwnerAOnly, DeviceId = 7, AssignedToMe = true });

            Assert.Multiple(() =>
            {
                Assert.That(TaskIds(handler), Is.EqualTo(new List<long> { 1 }));
                Assert.That(TicketIds(handler), Is.EqualTo(new List<long> { 1 }));
            });
        }

        [Test]
        public void SelectTasks_AssignedTicketNeedsATaskOnTheGateway()
        {
            WfHandler handler = CreateHandler();
            handler.userConfig.User.DbId = 42;
            WfTicket assignedTicket = CreateTicket(1, CreateReqTask(10, kOwnerA, CreateImplTask(1, deviceId: 8)));
            assignedTicket.CurrentHandler = new UiUser { DbId = 42 };
            WfTicket assignedOnGateway = CreateTicket(2, CreateReqTask(20, kOwnerA, CreateImplTask(2, deviceId: 7)));
            assignedOnGateway.CurrentHandler = new UiUser { DbId = 42 };
            handler.TicketList = [assignedTicket, assignedOnGateway];

            handler.SelectTasks(new WfTaskSelection { DeviceId = 7, AssignedToMe = true });

            Assert.Multiple(() =>
            {
                Assert.That(TicketIds(handler), Is.EqualTo(new List<long> { 2 }));
                // the ticket is assigned, its task is not
                Assert.That(TaskIds(handler), Is.Empty);
            });
        }

        [Test]
        public void SelectTasks_WithoutOwnersSelectsTheTasksOfAllOwners()
        {
            WfHandler handler = CreateHandler();
            handler.TicketList = [CreateTicket(1, CreateReqTask(10, kOwnerA, CreateImplTask(1))), CreateTicket(2, CreateReqTask(20, null, CreateImplTask(2)))];

            handler.SelectTasks(new WfTaskSelection());

            Assert.That(TaskIds(handler), Is.EqualTo(new List<long> { 1, 2 }));
        }

        [Test]
        public void Selection_LeavesOutTasksStillInAnEarlierPhase()
        {
            WfHandler handler = CreateHandler();
            handler.TicketList = [CreateTicket(1, CreateReqTask(10, kOwnerA,
                CreateImplTask(1, kStateBeforePhase), CreateImplTask(2, kStateInPhase), CreateImplTask(3, kStateAfterPhase)))];

            handler.SelectTasks(new WfTaskSelection { OwnerIds = kMyOwners });
            List<long> byOwner = TaskIds(handler);
            handler.SelectTasks(new WfTaskSelection());

            Assert.Multiple(() =>
            {
                Assert.That(byOwner, Is.EqualTo(kTasksInOrAfterPhase));
                Assert.That(TaskIds(handler), Is.EqualTo(kTasksInOrAfterPhase));
            });
        }

        [Test]
        public void TicketStateVisibility_OnlyListsTasksOfTicketsInThePhase()
        {
            WfHandler handler = CreateHandler(PhaseVisibilityMode.TicketState);
            WfTicket ticketBefore = CreateTicket(1, CreateReqTask(10, kOwnerA, CreateImplTask(11)));
            ticketBefore.StateId = kStateBeforePhase;
            WfTicket ticketAfter = CreateTicket(3, CreateReqTask(30, kOwnerA, CreateImplTask(13)));
            ticketAfter.StateId = kStateAfterPhase;
            handler.TicketList = [ticketBefore, CreateTicket(2, CreateReqTask(20, kOwnerA, CreateImplTask(12))), ticketAfter];

            handler.SelectTasks(new WfTaskSelection { OwnerIds = kMyOwners });
            List<long> byOwner = TaskIds(handler);
            handler.SelectTasks(new WfTaskSelection());

            Assert.Multiple(() =>
            {
                Assert.That(byOwner, Is.EqualTo(kTasksOfTicketInPhase));
                Assert.That(TaskIds(handler), Is.EqualTo(kTasksOfTicketInPhase));
            });
        }

        [Test]
        public void AnyTaskVisibility_ListsTasksInThePhaseAlsoIfTheTicketIsNot()
        {
            WfHandler handler = CreateHandler();
            WfTicket ticket = CreateTicket(1, CreateReqTask(10, kOwnerA, CreateImplTask(11)));
            ticket.StateId = kStateBeforePhase;
            handler.TicketList = [ticket];

            handler.SelectTasks(new WfTaskSelection { OwnerIds = kMyOwners });

            Assert.That(TaskIds(handler), Is.EqualTo(kTaskInPhase));
        }
    }
}
