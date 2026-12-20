using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Data;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Workflow;
using FWO.Services;
using FWO.Services.Workflow;
using NUnit.Framework;
using System.Reflection;

namespace FWO.Test
{
    /// <summary>
    /// Tests the promotion of a part of the tasks of a ticket or request task: the task selection "manual" of the
    /// auto-forward, which only promotes the tasks a person implements, and the restriction of a user's promotion to the
    /// tasks the user can see.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class WfHandlerSelectivePromotionTest
    {
        private const long kGlobalNodeId = 1;
        private const long kDeviceTypeNodeId = 2;
        private const long kAutomaticManagementNodeId = 3;
        private const long kExternalManagementNodeId = 4;
        private const long kManualManagementNodeId = 5;
        private const int kDeviceTypeId = 9;
        internal const int kAutomaticManagementId = 20;
        private const int kExternalManagementId = 30;
        internal const int kManualManagementId = 40;
        internal const long kTicketId = 5;
        private const int kApprovedState = 99;
        internal const int kOpenState = 210;
        internal const int kHiddenState = 211;
        internal const int kImplementedState = 249;
        internal const int kVisibleGroupId = 1;
        internal const int kHiddenGroupId = 2;
        private const string kAssignedGroupDn = "cn=implementers,ou=groups,dc=fworch,dc=internal";
        internal static readonly string kTaskType = WfTaskType.group_create.ToString();

        internal static InMemoryDeviceSpecificSettingsApiConnection CreateApi()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = new();
            DeviceType deviceType = new() { Id = kDeviceTypeId, Name = "Check Point", Version = "R8x" };
            api.Managements.Add(new Management { Id = kAutomaticManagementId, Name = "cp1", DeviceType = deviceType });
            api.Managements.Add(new Management { Id = kExternalManagementId, Name = "cp2", DeviceType = deviceType });
            api.Managements.Add(new Management { Id = kManualManagementId, Name = "cp3", DeviceType = deviceType });
            api.AddNode(kGlobalNodeId, DeviceSpecificScopeType.Global, DeviceSpecificScopePath.GlobalObjectKey, displayName: "Global");
            api.AddNode(kDeviceTypeNodeId, DeviceSpecificScopeType.DeviceType, kDeviceTypeId.ToString(), kGlobalNodeId);
            api.AddNode(kAutomaticManagementNodeId, DeviceSpecificScopeType.Management, kAutomaticManagementId.ToString(), kDeviceTypeNodeId);
            api.AddNode(kExternalManagementNodeId, DeviceSpecificScopeType.Management, kExternalManagementId.ToString(), kDeviceTypeNodeId);
            api.AddNode(kManualManagementNodeId, DeviceSpecificScopeType.Management, kManualManagementId.ToString(), kDeviceTypeNodeId);
            api.SetValue(kExternalManagementNodeId, DeviceSpecificSettingKeys.ImplementationMode, ProvisioningImplementationMode.RerouteToExternalTicketSystem);
            api.SetValue(kExternalManagementNodeId, DeviceSpecificSettingKeys.RerouteToExternalTicketSystem, ExternalTicketSystemKind.TufinSecureChange);
            api.SetValue(kManualManagementNodeId, DeviceSpecificSettingKeys.ImplementationMode, ProvisioningImplementationMode.Manual);
            return api;
        }

        private static StateMatrix CreateMatrix(bool withVisibilityGroups = false)
        {
            StateMatrix matrix = new()
            {
                Matrix = new()
                {
                    [kOpenState] = [kOpenState, kHiddenState, kImplementedState],
                    [kHiddenState] = [kHiddenState, kImplementedState],
                    [kImplementedState] = [kImplementedState]
                },
                LowestInputState = kApprovedState,
                LowestStartedState = kOpenState,
                LowestEndState = kImplementedState,
                ImplementationLowestEndState = kImplementedState,
                ApprovalLowestEndState = kApprovedState,
                HighestPhaseEndState = kImplementedState,
                MinTicketCompleted = kImplementedState,
                PhaseActive = new() { { WorkflowPhases.approval, false } }
            };
            if (withVisibilityGroups)
            {
                matrix.StateVisibilityGroupIds = new()
                {
                    [kOpenState] = [kVisibleGroupId],
                    [kHiddenState] = [kHiddenGroupId],
                    [kImplementedState] = [kVisibleGroupId]
                };
            }
            return matrix;
        }

        internal sealed record HandlerOptions(WorkflowPhases Phase = WorkflowPhases.implementation, bool VisibilityBased = false,
            bool SystemContext = false, bool ActsForCaller = false);

        internal static WfHandler CreateHandler(InMemoryDeviceSpecificSettingsApiConnection api, List<string> messages, HandlerOptions options)
        {
            SimulatedUserConfig userConfig = new() { ReqVisibilityBased = options.VisibilityBased };
            userConfig.User.WorkflowVisibilityGroupIds = [kVisibleGroupId];
            WfHandler handler = new(userConfig, api, options.Phase, null, null, (_, _, message, _) => messages.Add(message))
            {
                SystemContext = options.SystemContext,
                ActsForCaller = options.ActsForCaller,
                MasterStateMatrix = CreateMatrix(options.VisibilityBased)
            };
            FieldInfo field = typeof(WfHandler).GetField("stateMatrixDict", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingFieldException(nameof(WfHandler), "stateMatrixDict");
            ((StateMatrixDict)field.GetValue(handler)!).Matrices[kTaskType] = CreateMatrix(options.VisibilityBased);
            return handler;
        }

        /// <summary>A request task with one implementation task per given management, all in the given state.</summary>
        internal static WfReqTask ReqTask(long id, int stateId, params int[] implTaskManagementIds)
        {
            WfReqTask reqTask = new() { Id = id, TicketId = kTicketId, TaskNumber = (int)id, TaskType = kTaskType, StateId = stateId };
            if (implTaskManagementIds.Length == 1)
            {
                reqTask.ManagementId = implTaskManagementIds[0];
            }
            foreach (int managementId in implTaskManagementIds)
            {
                reqTask.ImplementationTasks.Add(new WfImplTask
                {
                    Id = id * 10 + reqTask.ImplementationTasks.Count,
                    TicketId = kTicketId,
                    ReqTaskId = id,
                    TaskNumber = reqTask.ImplementationTasks.Count + 1,
                    TaskType = kTaskType,
                    ManagementId = managementId,
                    StateId = stateId
                });
            }
            return reqTask;
        }

        internal static WfTicket Ticket(WfHandler handler, params WfReqTask[] reqTasks)
        {
            WfTicket ticket = new() { Id = kTicketId, StateId = kOpenState, Tasks = [.. reqTasks] };
            // loaded objects start without state change, as after reading them from the database
            ticket.ResetStateChanged();
            foreach (WfReqTask reqTask in reqTasks)
            {
                reqTask.ResetStateChanged();
                reqTask.ImplementationTasks.ForEach(implTask => implTask.ResetStateChanged());
            }
            handler.TicketList.Add(ticket);
            return ticket;
        }

        internal static int ImplTaskState(WfTicket ticket, long implTaskId)
        {
            return ticket.Tasks.SelectMany(reqTask => reqTask.ImplementationTasks).Single(implTask => implTask.Id == implTaskId).StateId;
        }

        internal static int ReqTaskState(WfTicket ticket, long reqTaskId)
        {
            return ticket.Tasks.Single(reqTask => reqTask.Id == reqTaskId).StateId;
        }

        [Test]
        public async Task ManualSelection_TicketScope_PromotesOnlyTasksImplementedByAPerson()
        {
            List<string> messages = [];
            WfHandler handler = CreateHandler(CreateApi(), messages, new());
            WfTicket ticket = Ticket(handler,
                ReqTask(1, kOpenState, kAutomaticManagementId),
                ReqTask(2, kOpenState, kExternalManagementId),
                ReqTask(3, kOpenState, kManualManagementId));

            bool promoted = await handler.AutoPromote(ticket, WfObjectScopes.Ticket, kImplementedState, AutoPromoteTaskSelection.Manual);

            Assert.Multiple(() =>
            {
                Assert.That(promoted, Is.True);
                Assert.That(ImplTaskState(handler.ActTicket, 30), Is.EqualTo(kImplementedState));
                Assert.That(ReqTaskState(handler.ActTicket, 3), Is.EqualTo(kImplementedState));
                Assert.That(ImplTaskState(handler.ActTicket, 10), Is.EqualTo(kOpenState));
                Assert.That(ReqTaskState(handler.ActTicket, 1), Is.EqualTo(kOpenState));
                Assert.That(ImplTaskState(handler.ActTicket, 20), Is.EqualTo(kOpenState));
                Assert.That(ReqTaskState(handler.ActTicket, 2), Is.EqualTo(kOpenState));
                Assert.That(handler.ActTicket.StateId, Is.EqualTo(kOpenState), "the ticket waits for the automatic tasks");
                Assert.That(messages, Is.Empty);
            });
        }

        [Test]
        public async Task ManualSelection_TicketScope_AllTasksManual_TicketReachesTargetState()
        {
            List<string> messages = [];
            WfHandler handler = CreateHandler(CreateApi(), messages, new());
            WfTicket ticket = Ticket(handler, ReqTask(1, kOpenState, kManualManagementId), ReqTask(2, kOpenState, kManualManagementId));

            bool promoted = await handler.AutoPromote(ticket, WfObjectScopes.Ticket, kImplementedState, AutoPromoteTaskSelection.Manual);

            Assert.Multiple(() =>
            {
                Assert.That(promoted, Is.True);
                Assert.That(handler.ActTicket.Tasks.Select(reqTask => reqTask.StateId), Is.All.EqualTo(kImplementedState));
                Assert.That(handler.ActTicket.StateId, Is.EqualTo(kImplementedState));
            });
        }

        [Test]
        public async Task ManualSelection_RequestTaskWithoutImplTasks_IsPromotedAsAWhole()
        {
            List<string> messages = [];
            WfHandler handler = CreateHandler(CreateApi(), messages, new());
            WfReqTask withoutImplTasks = ReqTask(1, kOpenState);
            withoutImplTasks.ManagementId = kManualManagementId;
            WfTicket ticket = Ticket(handler, withoutImplTasks, ReqTask(2, kOpenState, kAutomaticManagementId));

            bool promoted = await handler.AutoPromote(ticket, WfObjectScopes.Ticket, kImplementedState, AutoPromoteTaskSelection.Manual);

            Assert.Multiple(() =>
            {
                Assert.That(promoted, Is.True);
                Assert.That(ReqTaskState(handler.ActTicket, 1), Is.EqualTo(kImplementedState));
                Assert.That(ReqTaskState(handler.ActTicket, 2), Is.EqualTo(kOpenState));
            });
        }

        [Test]
        public async Task ManualSelection_NothingManual_PromotesNothingAndTellsTheUser()
        {
            List<string> messages = [];
            WfHandler handler = CreateHandler(CreateApi(), messages, new());
            WfTicket ticket = Ticket(handler, ReqTask(1, kOpenState, kAutomaticManagementId));

            bool promoted = await handler.AutoPromote(ticket, WfObjectScopes.Ticket, kImplementedState, AutoPromoteTaskSelection.Manual);

            Assert.Multiple(() =>
            {
                Assert.That(promoted, Is.False);
                Assert.That(ReqTaskState(handler.ActTicket, 1), Is.EqualTo(kOpenState));
                Assert.That(handler.ActTicket.StateId, Is.EqualTo(kOpenState));
                Assert.That(handler.ActTicket.StateChanged(), Is.False);
                Assert.That(messages, Has.Count.EqualTo(1));
            });
        }

        [Test]
        public async Task ManualSelection_NothingManualInSystemJob_OnlyLogs()
        {
            List<string> messages = [];
            WfHandler handler = CreateHandler(CreateApi(), messages, new(SystemContext: true));
            WfTicket ticket = Ticket(handler, ReqTask(1, kOpenState, kAutomaticManagementId));

            bool promoted = await handler.AutoPromote(ticket, WfObjectScopes.Ticket, kImplementedState, AutoPromoteTaskSelection.Manual);

            Assert.Multiple(() =>
            {
                Assert.That(promoted, Is.False);
                Assert.That(messages, Is.Empty);
            });
        }

        /// <summary>
        /// Refused without a fixed target state, in another scope, or for a ticket that has not passed the approval yet.
        /// </summary>
        [TestCase(null, kOpenState, WfObjectScopes.Ticket)]
        [TestCase(kImplementedState, kApprovedState - 1, WfObjectScopes.Ticket)]
        [TestCase(kImplementedState, kOpenState, WfObjectScopes.Approval)]
        public async Task ManualSelection_UnsupportedConfiguration_PromotesNothing(int? targetState, int ticketState, WfObjectScopes scope)
        {
            List<string> messages = [];
            WfHandler handler = CreateHandler(CreateApi(), messages, new());
            WfTicket ticket = Ticket(handler, ReqTask(1, kOpenState, kManualManagementId));
            ticket.StateId = ticketState;
            ticket.ResetStateChanged();

            bool promoted = await handler.AutoPromote(ticket, scope, targetState, AutoPromoteTaskSelection.Manual);

            Assert.Multiple(() =>
            {
                Assert.That(promoted, Is.False);
                Assert.That(ticket.StateId, Is.EqualTo(ticketState));
                Assert.That(ReqTaskState(ticket, 1), Is.EqualTo(kOpenState));
            });
        }

        /// <summary>
        /// The actions of a state run in a handler of any phase, e.g. the OnSet actions of "approved" in the approval or
        /// those of the provisioning in the request phase: the selection decides by the state of the object.
        /// </summary>
        [TestCase(WorkflowPhases.request)]
        [TestCase(WorkflowPhases.approval)]
        public async Task ManualSelection_ApprovedTicketInAHandlerOfAnEarlierPhase_IsPromoted(WorkflowPhases phase)
        {
            List<string> messages = [];
            WfHandler handler = CreateHandler(CreateApi(), messages, new(Phase: phase));
            WfTicket ticket = Ticket(handler, ReqTask(1, kApprovedState, kManualManagementId));
            ticket.StateId = kApprovedState;
            ticket.ResetStateChanged();

            bool promoted = await handler.AutoPromote(ticket, WfObjectScopes.Ticket, kImplementedState, AutoPromoteTaskSelection.Manual);

            Assert.Multiple(() =>
            {
                Assert.That(promoted, Is.True);
                Assert.That(ImplTaskState(handler.ActTicket, 10), Is.EqualTo(kImplementedState));
            });
        }

        [Test]
        public async Task ManualSelection_RequestTaskScope_PromotesOnlyItsManualImplTasks()
        {
            List<string> messages = [];
            WfHandler handler = CreateHandler(CreateApi(), messages, new());
            WfReqTask mixedTask = ReqTask(1, kOpenState, kAutomaticManagementId, kManualManagementId);
            WfReqTask otherTask = ReqTask(2, kOpenState, kManualManagementId);
            WfTicket ticket = Ticket(handler, mixedTask, otherTask);
            handler.SetTicketEnv(ticket);

            bool promoted = await handler.AutoPromote(mixedTask, WfObjectScopes.RequestTask, kImplementedState, AutoPromoteTaskSelection.Manual);

            Assert.Multiple(() =>
            {
                Assert.That(promoted, Is.True);
                Assert.That(ImplTaskState(handler.ActTicket, 11), Is.EqualTo(kImplementedState));
                Assert.That(ImplTaskState(handler.ActTicket, 10), Is.EqualTo(kOpenState));
                Assert.That(ReqTaskState(handler.ActTicket, 1), Is.EqualTo(kOpenState), "the request task waits for its automatic task");
                Assert.That(ImplTaskState(handler.ActTicket, 20), Is.EqualTo(kOpenState), "other request tasks are out of scope");
                Assert.That(handler.ActTicket.StateId, Is.EqualTo(kOpenState));
            });
        }

        [Test]
        public async Task ManualSelection_RequestTaskScope_NothingManual_ReturnsFalse()
        {
            List<string> messages = [];
            WfHandler handler = CreateHandler(CreateApi(), messages, new());
            WfReqTask automaticTask = ReqTask(1, kOpenState, kAutomaticManagementId);
            WfTicket ticket = Ticket(handler, automaticTask);
            handler.SetTicketEnv(ticket);

            bool promoted = await handler.AutoPromote(automaticTask, WfObjectScopes.RequestTask, kImplementedState, AutoPromoteTaskSelection.Manual);

            Assert.Multiple(() =>
            {
                Assert.That(promoted, Is.False);
                Assert.That(ImplTaskState(handler.ActTicket, 10), Is.EqualTo(kOpenState));
                Assert.That(messages, Has.Count.EqualTo(1));
            });
        }

        [Test]
        public async Task ManualSelection_SkipsManualTasksTheCallerCannotSee()
        {
            List<string> messages = [];
            WfHandler handler = CreateHandler(CreateApi(), messages, new(VisibilityBased: true, SystemContext: true, ActsForCaller: true));
            WfTicket ticket = Ticket(handler, ReqTask(1, kOpenState, kManualManagementId), ReqTask(2, kHiddenState, kManualManagementId));

            bool promoted = await handler.AutoPromote(ticket, WfObjectScopes.Ticket, kImplementedState, AutoPromoteTaskSelection.Manual);

            Assert.Multiple(() =>
            {
                Assert.That(promoted, Is.True);
                Assert.That(ImplTaskState(handler.ActTicket, 10), Is.EqualTo(kImplementedState));
                Assert.That(ImplTaskState(handler.ActTicket, 20), Is.EqualTo(kHiddenState));
                Assert.That(handler.ActTicket.StateId, Is.Not.EqualTo(kImplementedState));
            });
        }

        [Test]
        public async Task AllSelection_CallerContext_PromotesOnlyVisibleTasksAndDerivesTicket()
        {
            List<string> messages = [];
            WfHandler handler = CreateHandler(CreateApi(), messages, new(VisibilityBased: true, SystemContext: true, ActsForCaller: true));
            WfTicket ticket = Ticket(handler, ReqTask(1, kOpenState, kAutomaticManagementId), ReqTask(2, kHiddenState, kAutomaticManagementId));

            bool promoted = await handler.AutoPromote(ticket, WfObjectScopes.Ticket, kImplementedState);

            Assert.Multiple(() =>
            {
                Assert.That(promoted, Is.True);
                Assert.That(ReqTaskState(handler.ActTicket, 1), Is.EqualTo(kImplementedState));
                Assert.That(ReqTaskState(handler.ActTicket, 2), Is.EqualTo(kHiddenState));
                Assert.That(handler.ActTicket.StateId, Is.LessThan(kImplementedState), "the ticket follows the task left behind");
            });
        }

        [Test]
        public async Task AllSelection_SystemJob_PromotesAllTasks()
        {
            List<string> messages = [];
            WfHandler handler = CreateHandler(CreateApi(), messages, new(VisibilityBased: true, SystemContext: true));
            WfTicket ticket = Ticket(handler, ReqTask(1, kOpenState, kAutomaticManagementId), ReqTask(2, kHiddenState, kAutomaticManagementId));

            bool promoted = await handler.AutoPromote(ticket, WfObjectScopes.Ticket, kImplementedState);

            Assert.Multiple(() =>
            {
                Assert.That(promoted, Is.True);
                Assert.That(handler.ActTicket.Tasks.Select(reqTask => reqTask.StateId), Is.All.EqualTo(kImplementedState));
                Assert.That(handler.ActTicket.StateId, Is.EqualTo(kImplementedState));
            });
        }

        [Test]
        public async Task AllSelection_WithoutVisibilityRestriction_PromotesAllTasks()
        {
            List<string> messages = [];
            WfHandler handler = CreateHandler(CreateApi(), messages, new(ActsForCaller: true));
            WfTicket ticket = Ticket(handler, ReqTask(1, kOpenState, kAutomaticManagementId), ReqTask(2, kHiddenState, kAutomaticManagementId));

            bool promoted = await handler.AutoPromote(ticket, WfObjectScopes.Ticket, kImplementedState);

            Assert.Multiple(() =>
            {
                Assert.That(promoted, Is.True);
                Assert.That(handler.ActTicket.Tasks.Select(reqTask => reqTask.StateId), Is.All.EqualTo(kImplementedState));
                Assert.That(handler.ActTicket.StateId, Is.EqualTo(kImplementedState));
            });
        }

        [Test]
        public async Task AllSelection_NoVisibleTask_PromotesNothing()
        {
            List<string> messages = [];
            WfHandler handler = CreateHandler(CreateApi(), messages, new(VisibilityBased: true, SystemContext: true, ActsForCaller: true));
            WfTicket ticket = Ticket(handler, ReqTask(1, kHiddenState, kAutomaticManagementId));

            bool promoted = await handler.AutoPromote(ticket, WfObjectScopes.Ticket, kImplementedState);

            Assert.Multiple(() =>
            {
                Assert.That(promoted, Is.False);
                Assert.That(ReqTaskState(handler.ActTicket, 1), Is.EqualTo(kHiddenState));
                Assert.That(messages, Has.Count.EqualTo(1));
            });
        }

        [Test]
        public async Task AllSelection_TaskAssignedToCallerGroup_IsPromotedAfterResolvingTheGroups()
        {
            List<string> messages = [];
            WfHandler handler = CreateHandler(CreateApi(), messages, new(VisibilityBased: true, SystemContext: true, ActsForCaller: true));
            int resolverCalls = 0;
            handler.CallerGroupResolver = () =>
            {
                ++resolverCalls;
                return Task.FromResult<List<string>>([kAssignedGroupDn]);
            };
            WfReqTask assignedTask = ReqTask(2, kHiddenState, kAutomaticManagementId);
            assignedTask.AssignedGroup = kAssignedGroupDn;
            // an implementation task the caller does not see would keep its request task back
            assignedTask.ImplementationTasks[0].AssignedGroup = kAssignedGroupDn;
            WfTicket ticket = Ticket(handler, ReqTask(1, kOpenState, kAutomaticManagementId), assignedTask);

            bool promoted = await handler.AutoPromote(ticket, WfObjectScopes.Ticket, kImplementedState);

            Assert.Multiple(() =>
            {
                Assert.That(promoted, Is.True);
                Assert.That(resolverCalls, Is.EqualTo(1));
                Assert.That(handler.ActTicket.Tasks.Select(reqTask => reqTask.StateId), Is.All.EqualTo(kImplementedState));
                Assert.That(handler.ActTicket.StateId, Is.EqualTo(kImplementedState));
            });
        }

        [Test]
        public async Task AllSelection_FailingGroupResolver_KeepsTheTaskOnlyVisibleByGroup()
        {
            List<string> messages = [];
            WfHandler handler = CreateHandler(CreateApi(), messages, new(VisibilityBased: true, SystemContext: true, ActsForCaller: true));
            handler.CallerGroupResolver = () => throw new InvalidOperationException("ldap down");
            WfReqTask assignedTask = ReqTask(2, kHiddenState, kAutomaticManagementId);
            assignedTask.AssignedGroup = kAssignedGroupDn;
            WfTicket ticket = Ticket(handler, ReqTask(1, kOpenState, kAutomaticManagementId), assignedTask);

            bool promoted = await handler.AutoPromote(ticket, WfObjectScopes.Ticket, kImplementedState);

            Assert.Multiple(() =>
            {
                Assert.That(promoted, Is.True);
                Assert.That(ReqTaskState(handler.ActTicket, 1), Is.EqualTo(kImplementedState));
                Assert.That(ReqTaskState(handler.ActTicket, 2), Is.EqualTo(kHiddenState));
            });
        }

        [Test]
        public async Task ManualSelection_ImplTaskOfAnUnknownTaskType_IsNotPromoted()
        {
            List<string> messages = [];
            WfHandler handler = CreateHandler(CreateApi(), messages, new());
            WfReqTask reqTask = ReqTask(1, kOpenState, kManualManagementId, kManualManagementId);
            // no state matrix is known for this task type
            reqTask.ImplementationTasks[1].TaskType = WfTaskType.rule_delete.ToString();
            WfTicket ticket = Ticket(handler, reqTask);

            bool promoted = await handler.AutoPromote(ticket, WfObjectScopes.Ticket, kImplementedState, AutoPromoteTaskSelection.Manual);

            Assert.Multiple(() =>
            {
                Assert.That(promoted, Is.True);
                Assert.That(ImplTaskState(handler.ActTicket, 10), Is.EqualTo(kImplementedState));
                Assert.That(ImplTaskState(handler.ActTicket, 11), Is.EqualTo(kOpenState));
            });
        }

        /// <summary>
        /// A request task without implementation tasks the caller cannot see is not promoted, neither by its own state
        /// nor by an approval assigned to a group the caller is not a member of.
        /// </summary>
        [Test]
        public async Task ManualSelection_HiddenRequestTaskWithoutImplTasks_IsNotPromoted()
        {
            List<string> messages = [];
            WfHandler handler = CreateHandler(CreateApi(), messages, new(VisibilityBased: true, SystemContext: true, ActsForCaller: true));
            int resolverCalls = 0;
            handler.CallerGroupResolver = () =>
            {
                ++resolverCalls;
                return Task.FromResult<List<string>>([]);
            };
            WfReqTask hiddenTask = ReqTask(1, kHiddenState);
            hiddenTask.ManagementId = kManualManagementId;
            hiddenTask.Approvals = [new WfApproval { Id = 7, TaskId = 1, StateId = kHiddenState, ApproverGroup = kAssignedGroupDn }];
            WfTicket ticket = Ticket(handler, hiddenTask, ReqTask(2, kOpenState, kManualManagementId));

            bool promoted = await handler.AutoPromote(ticket, WfObjectScopes.Ticket, kImplementedState, AutoPromoteTaskSelection.Manual);

            Assert.Multiple(() =>
            {
                Assert.That(promoted, Is.True);
                Assert.That(resolverCalls, Is.EqualTo(1), "the approval is assigned to a group");
                Assert.That(ReqTaskState(handler.ActTicket, 1), Is.EqualTo(kHiddenState));
                Assert.That(ImplTaskState(handler.ActTicket, 20), Is.EqualTo(kImplementedState));
            });
        }

        [Test]
        public async Task ManualSelection_SeveralManualTasks_WritesTheTicketStateOnce()
        {
            List<string> messages = [];
            WfHandler handler = CreateHandler(CreateApi(), messages, new());
            WfTicket ticket = Ticket(handler,
                ReqTask(1, kOpenState, kManualManagementId),
                ReqTask(2, kOpenState, kManualManagementId),
                ReqTask(3, kOpenState, kManualManagementId, kManualManagementId));
            WorkflowWriteCountingApiConn dbApi = new(ticket);
            SetDbAccess(handler, dbApi);

            bool promoted = await handler.AutoPromote(ticket, WfObjectScopes.Ticket, kImplementedState, AutoPromoteTaskSelection.Manual);

            Assert.Multiple(() =>
            {
                Assert.That(promoted, Is.True);
                Assert.That(dbApi.WrittenImplTaskCount, Is.EqualTo(4));
                Assert.That(dbApi.WrittenTicketStates, Is.EqualTo(new List<int> { kImplementedState }));
                Assert.That(handler.ActTicket.StateId, Is.EqualTo(kImplementedState));
            });
        }

        [Test]
        public async Task ManualSelection_RequestTaskScope_WritesTheTicketStateOnce()
        {
            List<string> messages = [];
            WfHandler handler = CreateHandler(CreateApi(), messages, new());
            WfReqTask reqTask = ReqTask(1, kOpenState, kManualManagementId, kManualManagementId, kManualManagementId);
            WfTicket ticket = Ticket(handler, reqTask);
            handler.SetTicketEnv(ticket);
            WorkflowWriteCountingApiConn dbApi = new(ticket);
            SetDbAccess(handler, dbApi);

            bool promoted = await handler.AutoPromote(reqTask, WfObjectScopes.RequestTask, kImplementedState, AutoPromoteTaskSelection.Manual);

            Assert.Multiple(() =>
            {
                Assert.That(promoted, Is.True);
                Assert.That(dbApi.WrittenImplTaskCount, Is.EqualTo(3));
                Assert.That(dbApi.WrittenTicketStates, Is.EqualTo(new List<int> { kImplementedState }));
            });
        }

        /// <summary>
        /// A request task whose implementation task the user does not see, e.g. as the provisioning writes it, is not
        /// set to the target state with the ticket: in the planning its visible implementation task is promoted, like the
        /// implementation tasks of the other request tasks, and it follows both; in the other phases the promotion of the
        /// ticket leaves implementation tasks alone, so it keeps following them unchanged.
        /// </summary>
        [TestCase(WorkflowPhases.planning, kImplementedState)]
        [TestCase(WorkflowPhases.implementation, kOpenState)]
        public async Task AllSelection_RequestTaskWithUnloadedOpenImplTask_FollowsItsTasks(WorkflowPhases phase, int expectedVisibleImplTaskState)
        {
            List<string> messages = [];
            WfHandler handler = CreateHandler(CreateApi(), messages, new(Phase: phase));
            WfTicket ticket = Ticket(handler, ReqTask(1, kOpenState, kManualManagementId), ReqTask(2, kOpenState, kManualManagementId));
            WorkflowWriteCountingApiConn dbApi = new(ticket,
                [ReqTask(1, kOpenState, kManualManagementId, kAutomaticManagementId), ReqTask(2, kOpenState, kManualManagementId)]);
            SetDbAccess(handler, dbApi);

            bool promoted = await handler.AutoPromote(ticket, WfObjectScopes.Ticket, kImplementedState);

            Assert.Multiple(() =>
            {
                Assert.That(promoted, Is.True);
                Assert.That(ImplTaskState(handler.ActTicket, 10), Is.EqualTo(expectedVisibleImplTaskState));
                Assert.That(ReqTaskState(handler.ActTicket, 1), Is.LessThan(kImplementedState), "the hidden task 11 is still open");
                Assert.That(ReqTaskState(handler.ActTicket, 2), Is.EqualTo(kImplementedState));
                Assert.That(handler.ActTicket.StateId, Is.LessThan(kImplementedState), "the ticket waits for the hidden task");
            });
        }

        [Test]
        public async Task AllSelection_OnlyRequestTaskWithoutVisibleOpenImplTask_PromotesNothing()
        {
            List<string> messages = [];
            WfHandler handler = CreateHandler(CreateApi(), messages, new());
            WfReqTask loaded = ReqTask(1, kOpenState);
            WfTicket ticket = Ticket(handler, loaded);
            WorkflowWriteCountingApiConn dbApi = new(ticket, [ReqTask(1, kOpenState, kAutomaticManagementId)]);
            SetDbAccess(handler, dbApi);

            bool promoted = await handler.AutoPromote(ticket, WfObjectScopes.Ticket, kImplementedState);

            Assert.Multiple(() =>
            {
                Assert.That(promoted, Is.False);
                Assert.That(ReqTaskState(handler.ActTicket, 1), Is.EqualTo(kOpenState));
                Assert.That(dbApi.WrittenTicketStates, Is.Empty);
                Assert.That(messages, Is.Not.Empty);
            });
        }

        /// <summary>
        /// The decision whether a request task has implementation tasks follows the stored ticket: a request task whose
        /// implementation tasks are all hidden from the user is not promoted as a whole.
        /// </summary>
        [Test]
        public async Task ManualSelection_RequestTaskWithOnlyUnloadedImplTasks_IsNotPromotedAsAWhole()
        {
            List<string> messages = [];
            WfHandler handler = CreateHandler(CreateApi(), messages, new());
            WfTicket ticket = Ticket(handler, ReqTask(1, kOpenState), ReqTask(2, kOpenState, kManualManagementId));
            WorkflowWriteCountingApiConn dbApi = new(ticket,
                [ReqTask(1, kOpenState, kManualManagementId), ReqTask(2, kOpenState, kManualManagementId)]);
            SetDbAccess(handler, dbApi);

            bool promoted = await handler.AutoPromote(ticket, WfObjectScopes.Ticket, kImplementedState, AutoPromoteTaskSelection.Manual);

            Assert.Multiple(() =>
            {
                Assert.That(promoted, Is.True);
                Assert.That(ReqTaskState(handler.ActTicket, 1), Is.EqualTo(kOpenState));
                Assert.That(ImplTaskState(handler.ActTicket, 20), Is.EqualTo(kImplementedState));
                Assert.That(handler.ActTicket.StateId, Is.Not.EqualTo(kImplementedState));
            });
        }

        /// <summary>
        /// The task selection "manual" at request task scope keeps a bundle together: the request tasks bundled with it
        /// are promoted as well, the others are out of scope.
        /// </summary>
        [Test]
        public async Task ManualSelection_RequestTaskScope_PromotesTheBundledRequestTasks()
        {
            List<string> messages = [];
            WfHandler handler = CreateHandler(CreateApi(), messages, new());
            handler.userConfig.ReqConsiderBundling = true;
            WfReqTask[] reqTasks = [ReqTask(1, kOpenState), ReqTask(2, kOpenState), ReqTask(3, kOpenState)];
            foreach (WfReqTask reqTask in reqTasks)
            {
                reqTask.ManagementId = kManualManagementId;
            }
            reqTasks[0].SetAddInfo(AdditionalInfoKeys.FlowBundleId, "bundle-1-2");
            reqTasks[1].SetAddInfo(AdditionalInfoKeys.FlowBundleId, "bundle-1-2");
            WfTicket ticket = Ticket(handler, reqTasks);
            handler.SetTicketEnv(ticket);

            bool promoted = await handler.AutoPromote(reqTasks[0], WfObjectScopes.RequestTask, kImplementedState, AutoPromoteTaskSelection.Manual);

            Assert.Multiple(() =>
            {
                Assert.That(promoted, Is.True);
                Assert.That(ReqTaskState(handler.ActTicket, 1), Is.EqualTo(kImplementedState));
                Assert.That(ReqTaskState(handler.ActTicket, 2), Is.EqualTo(kImplementedState), "the bundle stays together");
                Assert.That(ReqTaskState(handler.ActTicket, 3), Is.EqualTo(kOpenState), "not bundled, out of scope");
            });
        }

        /// <summary>
        /// The task selection "manual" leaves the tasks to the provisioning that it writes under a release by a button:
        /// the work list of the selection knows no release, but the tasks carry their mark. This holds for the actions of
        /// a state event as well.
        /// </summary>
        [Test]
        public async Task ManualSelection_ManualTargetTaskMarkedAsWrittenAutomatically_IsLeftToTheProvisioning()
        {
            List<string> messages = [];
            WfHandler handler = CreateHandler(CreateApi(), messages, new());
            WfReqTask reqTask = ReqTask(1, kOpenState, kManualManagementId, kManualManagementId);
            reqTask.ImplementationTasks[1].SetImplementedAutomatically(true);
            reqTask.ImplementationTasks[1].ProvisioningRunning = true;
            WfTicket ticket = Ticket(handler, reqTask);

            bool promoted;
            using (handler.BeginStateEventActions())
            {
                promoted = await handler.AutoPromote(ticket, WfObjectScopes.Ticket, kImplementedState, AutoPromoteTaskSelection.Manual);
            }

            Assert.Multiple(() =>
            {
                Assert.That(promoted, Is.True);
                Assert.That(ImplTaskState(handler.ActTicket, 10), Is.EqualTo(kImplementedState));
                Assert.That(ImplTaskState(handler.ActTicket, 11), Is.EqualTo(kOpenState), "the provisioning writes it");
                Assert.That(ReqTaskState(handler.ActTicket, 1), Is.LessThan(kImplementedState));
            });
        }

        /// <summary>
        /// Only what the user does directly, a promotion or a button, is narrowed to the tasks the user can see; an
        /// auto-forward of a state event moves all tasks, so that a chain of auto-forwards does not stop at states of
        /// other groups.
        /// </summary>
        [Test]
        public async Task AllSelection_AutoForwardOfAStateEvent_PromotesAllTasks()
        {
            List<string> messages = [];
            WfHandler handler = CreateHandler(CreateApi(), messages, new(VisibilityBased: true, SystemContext: true, ActsForCaller: true));
            WfTicket ticket = Ticket(handler, ReqTask(1, kOpenState, kAutomaticManagementId), ReqTask(2, kHiddenState, kAutomaticManagementId));
            bool promoted;
            using (handler.BeginStateEventActions())
            {
                promoted = await handler.AutoPromote(ticket, WfObjectScopes.Ticket, kImplementedState);
            }
            WfTicket nextTicket = Ticket(handler, ReqTask(3, kOpenState, kAutomaticManagementId), ReqTask(4, kHiddenState, kAutomaticManagementId));
            nextTicket.Id = kTicketId + 1;
            bool promotedByButton = await handler.AutoPromote(nextTicket, WfObjectScopes.Ticket, kImplementedState);

            Assert.Multiple(() =>
            {
                Assert.That(promoted, Is.True);
                Assert.That(ReqTaskState(ticket, 1), Is.EqualTo(kImplementedState));
                Assert.That(ReqTaskState(ticket, 2), Is.EqualTo(kImplementedState));
                Assert.That(ticket.StateId, Is.EqualTo(kImplementedState));
                Assert.That(promotedByButton, Is.True);
                Assert.That(ReqTaskState(nextTicket, 4), Is.EqualTo(kHiddenState), "after the event, a button of the user is narrowed again");
            });
        }

        /// <summary>
        /// In the middleware every task is loaded: a request task with an implementation task in a state the caller does
        /// not see is not set to the target state as a whole; in the planning its visible task is promoted, and it follows
        /// both, in the implementation phase its implementation tasks are left alone.
        /// </summary>
        [TestCase(WorkflowPhases.planning, kImplementedState)]
        [TestCase(WorkflowPhases.implementation, kOpenState)]
        public async Task AllSelection_CallerContext_ImplTaskTheCallerCannotSee_KeepsTheRequestTaskBack(WorkflowPhases phase, int expectedVisibleImplTaskState)
        {
            List<string> messages = [];
            WfHandler handler = CreateHandler(CreateApi(), messages, new(phase, VisibilityBased: true, SystemContext: true, ActsForCaller: true));
            WfReqTask reqTask = ReqTask(1, kOpenState, kManualManagementId, kManualManagementId);
            reqTask.ImplementationTasks[1].StateId = kHiddenState;
            WfTicket ticket = Ticket(handler, reqTask, ReqTask(2, kOpenState, kManualManagementId));

            bool promoted = await handler.AutoPromote(ticket, WfObjectScopes.Ticket, kImplementedState);

            Assert.Multiple(() =>
            {
                Assert.That(promoted, Is.True);
                Assert.That(ImplTaskState(handler.ActTicket, 10), Is.EqualTo(expectedVisibleImplTaskState));
                Assert.That(ImplTaskState(handler.ActTicket, 11), Is.EqualTo(kHiddenState));
                Assert.That(ReqTaskState(handler.ActTicket, 1), Is.LessThan(kImplementedState));
                Assert.That(ReqTaskState(handler.ActTicket, 2), Is.EqualTo(kImplementedState));
                Assert.That(handler.ActTicket.StateId, Is.LessThan(kImplementedState));
            });
        }

        /// <summary>
        /// A promotion that moves nothing sets the ticket back to the state it was read in: no request task the user can
        /// see, or only request tasks whose promotable implementation tasks are already in the target state.
        /// </summary>
        [TestCase(false)]
        [TestCase(true)]
        public async Task AllSelection_NothingMoved_TicketKeepsItsReadState(bool visibleTaskAlreadyThere)
        {
            List<string> messages = [];
            WfHandler handler = CreateHandler(CreateApi(), messages, new(VisibilityBased: true, SystemContext: true, ActsForCaller: true));
            WfReqTask reqTask = ReqTask(1, visibleTaskAlreadyThere ? kOpenState : kHiddenState, kManualManagementId, kManualManagementId);
            if (visibleTaskAlreadyThere)
            {
                reqTask.ImplementationTasks[0].StateId = kImplementedState;
                reqTask.ImplementationTasks[1].StateId = kHiddenState;
            }
            WfTicket ticket = Ticket(handler, reqTask);

            bool promoted = await handler.AutoPromote(ticket, WfObjectScopes.Ticket, kImplementedState);

            Assert.Multiple(() =>
            {
                Assert.That(promoted, Is.False);
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(handler.ActTicket.StateId, Is.EqualTo(kOpenState));
                Assert.That(handler.ActTicket.StateChanged(), Is.False);
            });
        }

        /// <summary>
        /// A button of a person leaves a task the provisioning is writing to the provisioning, also where every task is
        /// loaded: its request task is not promoted, and its other implementation tasks are left alone in the implementation
        /// phase, so nothing is promoted and the person is told. The actions of a state event move it like any other task.
        /// </summary>
        [TestCase(false, true)]
        [TestCase(true, true)]
        [TestCase(false, false)]
        public async Task AllSelection_ImplTaskBeingWrittenAutomatically_IsLeftToTheProvisioning(bool stateEvent, bool provisioningRunning)
        {
            List<string> messages = [];
            WfHandler handler = CreateHandler(CreateApi(), messages, new(SystemContext: true, ActsForCaller: true));
            WfReqTask reqTask = ReqTask(1, kOpenState, kManualManagementId, kAutomaticManagementId);
            reqTask.ImplementationTasks[1].SetImplementedAutomatically(true);
            reqTask.ImplementationTasks[1].ProvisioningRunning = provisioningRunning;
            WfTicket ticket = Ticket(handler, reqTask);
            // a mark a stopped provisioning left behind does not count
            bool leftToTheProvisioning = !stateEvent && provisioningRunning;

            bool promoted;
            using (stateEvent ? handler.BeginStateEventActions() : null)
            {
                promoted = await handler.AutoPromote(ticket, WfObjectScopes.Ticket, kImplementedState);
            }

            Assert.Multiple(() =>
            {
                Assert.That(promoted, Is.EqualTo(!leftToTheProvisioning));
                if (!leftToTheProvisioning)
                {
                    Assert.That(ReqTaskState(handler.ActTicket, 1), Is.EqualTo(kImplementedState), "the request task is promoted as a whole");
                    return;
                }
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(ImplTaskState(handler.ActTicket, 10), Is.EqualTo(kOpenState), "not set to implemented as if a person had implemented it");
                Assert.That(ImplTaskState(handler.ActTicket, 11), Is.EqualTo(kOpenState));
                Assert.That(ReqTaskState(handler.ActTicket, 1), Is.LessThan(kImplementedState));
            });
        }

        /// <summary>
        /// A planner promotes the tasks of a request task sent back to the planning, even if they still carry a mark: the
        /// provisioning does not write a task that is being planned.
        /// </summary>
        [Test]
        public async Task AllSelection_PlanningPhase_MarkedTaskIsPromotedByThePlanner()
        {
            List<string> messages = [];
            WfHandler handler = CreateHandler(CreateApi(), messages, new(Phase: WorkflowPhases.planning));
            WfReqTask reqTask = ReqTask(1, kOpenState, kAutomaticManagementId);
            reqTask.ImplementationTasks[0].SetImplementedAutomatically(true);
            reqTask.ImplementationTasks[0].ProvisioningRunning = true;
            WfTicket ticket = Ticket(handler, reqTask);

            bool promoted = await handler.AutoPromote(ticket, WfObjectScopes.Ticket, kImplementedState);

            Assert.Multiple(() =>
            {
                Assert.That(promoted, Is.True);
                Assert.That(ReqTaskState(handler.ActTicket, 1), Is.EqualTo(kImplementedState));
                Assert.That(handler.ActTicket.StateId, Is.EqualTo(kImplementedState));
            });
        }

        /// <summary>
        /// A request task the user does not see that already reached the end state of the phase does not keep the
        /// ticket from the target state.
        /// </summary>
        [Test]
        public async Task AllSelection_UnloadedFinishedRequestTask_DoesNotHoldTheTicketBack()
        {
            List<string> messages = [];
            WfHandler handler = CreateHandler(CreateApi(), messages, new());
            WfTicket ticket = Ticket(handler, ReqTask(1, kOpenState, kManualManagementId));
            WorkflowWriteCountingApiConn dbApi = new(ticket,
                [ReqTask(1, kOpenState, kManualManagementId), ReqTask(2, kImplementedState, kAutomaticManagementId)]);
            SetDbAccess(handler, dbApi);

            bool promoted = await handler.AutoPromote(ticket, WfObjectScopes.Ticket, kImplementedState);

            Assert.Multiple(() =>
            {
                Assert.That(promoted, Is.True);
                Assert.That(handler.ActTicket.StateId, Is.EqualTo(kImplementedState));
                Assert.That(dbApi.WrittenTicketStates, Does.Contain(kImplementedState));
            });
        }

        /// <summary>
        /// A request task gets its stop only when it is finished as a whole: while an implementation task the user does not
        /// see is still open, finishing the visible one neither finishes nor stops the request task.
        /// </summary>
        [TestCase(kOpenState, false)]
        [TestCase(kImplementedState, true)]
        public async Task AllSelection_PlanningPhase_UnloadedImplTask_DecidesTheStopOfTheRequestTask(int unloadedTaskState, bool finished)
        {
            List<string> messages = [];
            WfHandler handler = CreateHandler(CreateApi(), messages, new(Phase: WorkflowPhases.planning));
            WfTicket ticket = Ticket(handler, ReqTask(1, kOpenState, kManualManagementId));
            WfReqTask stored = ReqTask(1, kOpenState, kManualManagementId, kAutomaticManagementId);
            stored.ImplementationTasks[1].StateId = unloadedTaskState;
            WorkflowWriteCountingApiConn dbApi = new(ticket, [stored]);
            SetDbAccess(handler, dbApi);

            bool promoted = await handler.AutoPromote(ticket, WfObjectScopes.Ticket, kImplementedState);

            WfReqTask reqTask = handler.ActTicket.Tasks.Single();
            Assert.Multiple(() =>
            {
                Assert.That(promoted, Is.True);
                Assert.That(ImplTaskState(handler.ActTicket, 10), Is.EqualTo(kImplementedState));
                Assert.That(reqTask.StateId, finished ? Is.EqualTo(kImplementedState) : Is.LessThan(kImplementedState));
                Assert.That(reqTask.Stop, finished ? Is.Not.Null : Is.Null);
            });
        }

        /// <summary>
        /// A request task promoted through its visible implementation tasks in the planning phase is planned by the user,
        /// so that the four eyes principle keeps the user from reviewing it.
        /// </summary>
        [Test]
        public async Task AllSelection_PlanningPhase_RecordsThePlannerOfAPartlyPromotedRequestTask()
        {
            List<string> messages = [];
            WfHandler handler = CreateHandler(CreateApi(), messages, new(Phase: WorkflowPhases.planning));
            handler.userConfig.User.Dn = "uid=planner,ou=users,dc=fworch,dc=internal";
            WfTicket ticket = Ticket(handler, ReqTask(1, kOpenState, kManualManagementId));
            WorkflowWriteCountingApiConn dbApi = new(ticket, [ReqTask(1, kOpenState, kManualManagementId, kAutomaticManagementId)]);
            SetDbAccess(handler, dbApi);

            bool promoted = await handler.AutoPromote(ticket, WfObjectScopes.Ticket, kImplementedState);

            Assert.Multiple(() =>
            {
                Assert.That(promoted, Is.True);
                Assert.That(ImplTaskState(handler.ActTicket, 10), Is.EqualTo(kImplementedState));
                Assert.That(handler.ActTicket.Tasks[0].GetAddInfoValue(AdditionalInfoKeys.Planner), Is.EqualTo(handler.userConfig.User.Dn));
            });
        }

        /// <summary>
        /// Gives the handler a database access on its own api connection, like production does after loading; the device
        /// specific settings keep coming from the handler's connection.
        /// </summary>
        internal static void SetDbAccess(WfHandler handler, ApiConnection dbApi)
        {
            ActionHandler actionHandler = new(dbApi, handler);
            actionHandler.Init([]).GetAwaiter().GetResult();
            handler.ActionHandler = actionHandler;
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, handler.userConfig, dbApi, actionHandler, true, WorkflowPhases.implementation);
            typeof(WfHandler).GetField("dbAcc", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(handler, dbAccess);
        }

        /// <summary>
        /// Stores the ticket state written last and counts the writes of ticket and implementation task states. The
        /// stored ticket has the request tasks of the live ticket, or the given ones, e.g. with tasks the user does not see.
        /// </summary>
        internal sealed class WorkflowWriteCountingApiConn(WfTicket liveTicket, List<WfReqTask>? storedTasks = null) : SimulatedApiConnection
        {
            private int storedTicketState = liveTicket.StateId;

            public List<int> WrittenTicketStates { get; } = [];

            public int WrittenImplTaskCount { get; private set; }

            public override Task<T> SendQueryAsync<T>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                if (query == RequestQueries.getTicketById && typeof(T) == typeof(WfTicket))
                {
                    WfTicket storedTicket = new() { Id = liveTicket.Id, StateId = storedTicketState, Tasks = storedTasks ?? liveTicket.Tasks };
                    return Task.FromResult((T)(object)storedTicket);
                }
                if (query == RequestQueries.updateTicketStateIfUnchanged)
                {
                    storedTicketState = Convert.ToInt32(variables?.GetType().GetProperty("state")?.GetValue(variables));
                    WrittenTicketStates.Add(storedTicketState);
                    return Task.FromResult((T)(object)new ReturnId { AffectedRows = 1 });
                }
                if (query == RequestQueries.updateImplementationTaskState)
                {
                    ++WrittenImplTaskCount;
                }
                if (typeof(T) == typeof(ReturnId))
                {
                    return Task.FromResult((T)(object)new ReturnId { UpdatedIdLong = 1, AffectedRows = 1 });
                }
                if (typeof(T) == typeof(ReturnIdWrapper))
                {
                    // change history
                    return Task.FromResult((T)(object)new ReturnIdWrapper());
                }
                throw new AssertionException($"Unexpected query: {query}");
            }
        }
    }
}
