using FWO.Data;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Workflow;
using FWO.Services.Workflow;
using NUnit.Framework;
using System.Reflection;

namespace FWO.Test
{
    /// <summary>
    /// Tests how the action "Create implementation tasks" completes the planning of request tasks whose implementation
    /// tasks were all created on targets with the device specific setting autoCompletePlanning, while the planning of
    /// request tasks on other targets stays a manual step.
    /// </summary>
    [TestFixture]
    internal class WfHandlerAutoCompletePlanningTest
    {
        private const long kGlobalNodeId = 1;
        private const long kAutoDeviceTypeNodeId = 2;
        private const long kManualDeviceTypeNodeId = 3;
        private const int kAutoDeviceTypeId = 98;
        private const int kManualDeviceTypeId = 9;
        private const int kAutoManagementId = 10;
        private const int kManualManagementId = 20;
        private const int kAutoGatewayId = 17;
        private const int kManualGatewayId = 27;
        private const long kTicketId = 5;
        private const int kInApprovalStateId = 60;
        private const int kApprovedStateId = 99;
        private const int kInPlanningStateId = 110;
        private const int kPlannedStateId = 149;
        private const int kImplementedStateId = 249;
        private const int kCompletedStateId = 299;

        private static readonly List<(long Id, int StateId)> kFirstTaskPlanned = [(7, kPlannedStateId)];
        private static readonly List<int> kAutoGateway = [kAutoGatewayId];

        private static InMemoryDeviceSpecificSettingsApiConnection CreateApi()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = new();
            DeviceType autoType = new() { Id = kAutoDeviceTypeId, Name = "Auto Planned", Version = "1" };
            DeviceType manualType = new() { Id = kManualDeviceTypeId, Name = "Check Point", Version = "R8x" };
            api.Managements.Add(new Management { Id = kAutoManagementId, Name = "auto", DeviceType = autoType });
            api.Managements.Add(new Management { Id = kManualManagementId, Name = "manual", DeviceType = manualType });
            api.AddNode(kGlobalNodeId, DeviceSpecificScopeType.Global, DeviceSpecificScopePath.GlobalObjectKey, displayName: "Global");
            api.AddNode(kAutoDeviceTypeNodeId, DeviceSpecificScopeType.DeviceType, kAutoDeviceTypeId.ToString(), kGlobalNodeId);
            api.AddNode(kManualDeviceTypeNodeId, DeviceSpecificScopeType.DeviceType, kManualDeviceTypeId.ToString(), kGlobalNodeId);
            api.SetValue(kGlobalNodeId, DeviceSpecificSettingKeys.AutoPlanImplementationForRules, true);
            api.SetValue(kAutoDeviceTypeNodeId, DeviceSpecificSettingKeys.AutoCompletePlanning, true);
            return api;
        }

        private static List<Device> CreateDevices()
        {
            Management autoManagement = new() { Id = kAutoManagementId, Name = "auto", DeviceType = new DeviceType { Id = kAutoDeviceTypeId } };
            Management manualManagement = new() { Id = kManualManagementId, Name = "manual", DeviceType = new DeviceType { Id = kManualDeviceTypeId } };
            return
            [
                new Device { Id = kAutoGatewayId, Name = "auto-gw", Management = autoManagement },
                new Device { Id = kManualGatewayId, Name = "manual-gw", Management = manualManagement }
            ];
        }

        private static WfHandler CreateHandler(InMemoryDeviceSpecificSettingsApiConnection api, List<(long Id, int StateId)> promotions,
            bool planningActive = true, List<int>? foundGateways = null, bool bundling = false)
        {
            WfHandler handler = new(new SimulatedUserConfig { ReqConsiderBundling = bundling }, api, WorkflowPhases.planning, null)
            {
                Devices = CreateDevices(),
                PathAnalyzerOverride = new FixedPathAnalyzer(foundGateways ?? []),
                ReqTaskPromotionOverride = (reqTask, stateId) =>
                {
                    promotions.Add((reqTask.Id, stateId));
                    return Task.CompletedTask;
                }
            };
            SetMatrix(handler, WfTaskType.access.ToString(), planningActive);
            SetMatrix(handler, WfTaskType.group_create.ToString(), planningActive);
            return handler;
        }

        /// <summary>Matrix in the default numbering, with or without active planning phase.</summary>
        private static void SetMatrix(WfHandler handler, string taskType, bool planningActive)
        {
            FieldInfo field = typeof(WfHandler).GetField("stateMatrixDict", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingFieldException(nameof(WfHandler), "stateMatrixDict");
            ((StateMatrixDict)field.GetValue(handler)!).Matrices[taskType] = new StateMatrix
            {
                MinTicketCompleted = kCompletedStateId,
                ApprovalLowestEndState = kApprovedStateId,
                PlanningLowestEndState = planningActive ? kPlannedStateId : null,
                MinImplTasksNeeded = kApprovedStateId,
                ImplementationReadyState = planningActive ? kPlannedStateId : kApprovedStateId,
                ImplementationLowestEndState = kImplementedStateId
            };
        }

        private static WfReqTask CreateAccessTask(long id, int stateId, int taskNumber, params int?[] gatewayIds)
        {
            WfReqTask reqTask = new() { Id = id, TicketId = kTicketId, TaskNumber = taskNumber, TaskType = WfTaskType.access.ToString(), StateId = stateId, Title = "Access" };
            foreach (int? gatewayId in gatewayIds)
            {
                reqTask.ImplementationTasks.Add(new WfImplTask { ReqTaskId = id, TaskType = reqTask.TaskType, StateId = stateId, DeviceId = gatewayId });
            }
            return reqTask;
        }

        private static WfReqTask CreateGroupTask(long id, int stateId, int managementId)
        {
            WfReqTask reqTask = new() { Id = id, TicketId = kTicketId, TaskNumber = 1, TaskType = WfTaskType.group_create.ToString(), StateId = stateId, Title = "Group", ManagementId = managementId };
            reqTask.ImplementationTasks.Add(new WfImplTask { ReqTaskId = id, TaskType = reqTask.TaskType, StateId = stateId, ManagementId = managementId });
            return reqTask;
        }

        private static WfTicket CreateTicket(params WfReqTask[] reqTasks)
        {
            return new() { Id = kTicketId, Tasks = [.. reqTasks] };
        }

        [Test]
        public async Task AccessTaskOnAutoCompletingGateway_IsPromotedToTheEndOfThePlanning()
        {
            List<(long Id, int StateId)> promotions = [];
            WfHandler handler = CreateHandler(CreateApi(), promotions);

            int promoted = await handler.CompletePlanningOfAutomaticRequestTasks(CreateTicket(CreateAccessTask(7, kApprovedStateId, 1, kAutoGatewayId)), null);

            Assert.Multiple(() =>
            {
                Assert.That(promoted, Is.EqualTo(1));
                Assert.That(promotions, Is.EqualTo(kFirstTaskPlanned));
            });
        }

        [Test]
        public async Task AccessTaskOnGatewayWithoutTheSetting_StaysForThePlanner()
        {
            List<(long Id, int StateId)> promotions = [];
            WfHandler handler = CreateHandler(CreateApi(), promotions);

            int promoted = await handler.CompletePlanningOfAutomaticRequestTasks(CreateTicket(CreateAccessTask(7, kApprovedStateId, 1, kManualGatewayId)), null);

            Assert.Multiple(() =>
            {
                Assert.That(promoted, Is.Zero);
                Assert.That(promotions, Is.Empty);
            });
        }

        [Test]
        public async Task AccessTaskWithOneGatewayWithoutTheSetting_StaysForThePlanner()
        {
            List<(long Id, int StateId)> promotions = [];
            WfHandler handler = CreateHandler(CreateApi(), promotions);

            await handler.CompletePlanningOfAutomaticRequestTasks(CreateTicket(CreateAccessTask(7, kApprovedStateId, 1, kAutoGatewayId, kManualGatewayId)), null);

            Assert.That(promotions, Is.Empty);
        }

        [Test]
        public async Task AccessTaskWithImplementationTaskWithoutGateway_StaysForThePlanner()
        {
            List<(long Id, int StateId)> promotions = [];
            WfHandler handler = CreateHandler(CreateApi(), promotions);

            await handler.CompletePlanningOfAutomaticRequestTasks(CreateTicket(CreateAccessTask(7, kApprovedStateId, 1, kAutoGatewayId, null)), null);

            Assert.That(promotions, Is.Empty);
        }

        [Test]
        public async Task AccessTaskWithoutImplementationTasks_StaysForThePlanner()
        {
            List<(long Id, int StateId)> promotions = [];
            WfHandler handler = CreateHandler(CreateApi(), promotions);

            await handler.CompletePlanningOfAutomaticRequestTasks(CreateTicket(CreateAccessTask(7, kApprovedStateId, 1)), null);

            Assert.That(promotions, Is.Empty);
        }

        [Test]
        public async Task GroupTaskOnAutoCompletingManagement_IsPromotedOtherManagementIsNot()
        {
            List<(long Id, int StateId)> autoPromotions = [];
            List<(long Id, int StateId)> manualPromotions = [];
            WfHandler autoHandler = CreateHandler(CreateApi(), autoPromotions);
            WfHandler manualHandler = CreateHandler(CreateApi(), manualPromotions);

            await autoHandler.CompletePlanningOfAutomaticRequestTasks(CreateTicket(CreateGroupTask(7, kApprovedStateId, kAutoManagementId)), null);
            await manualHandler.CompletePlanningOfAutomaticRequestTasks(CreateTicket(CreateGroupTask(7, kApprovedStateId, kManualManagementId)), null);

            Assert.Multiple(() =>
            {
                Assert.That(autoPromotions, Is.EqualTo(kFirstTaskPlanned));
                Assert.That(manualPromotions, Is.Empty);
            });
        }

        [TestCase(kInApprovalStateId)]
        [TestCase(kPlannedStateId)]
        [TestCase(kImplementedStateId)]
        public async Task TaskNotApprovedOrAlreadyPlanned_IsNotPromoted(int stateId)
        {
            List<(long Id, int StateId)> promotions = [];
            WfHandler handler = CreateHandler(CreateApi(), promotions);

            await handler.CompletePlanningOfAutomaticRequestTasks(CreateTicket(CreateAccessTask(7, stateId, 1, kAutoGatewayId)), null);

            Assert.That(promotions, Is.Empty);
        }

        [Test]
        public async Task TaskInPlanning_IsPromoted()
        {
            List<(long Id, int StateId)> promotions = [];
            WfHandler handler = CreateHandler(CreateApi(), promotions);

            await handler.CompletePlanningOfAutomaticRequestTasks(CreateTicket(CreateAccessTask(7, kInPlanningStateId, 1, kAutoGatewayId)), null);

            Assert.That(promotions, Is.EqualTo(kFirstTaskPlanned));
        }

        [Test]
        public async Task WithoutActivePlanning_NothingIsPromoted()
        {
            List<(long Id, int StateId)> promotions = [];
            WfHandler handler = CreateHandler(CreateApi(), promotions, planningActive: false);

            await handler.CompletePlanningOfAutomaticRequestTasks(CreateTicket(CreateAccessTask(7, kApprovedStateId, 1, kAutoGatewayId)), null);

            Assert.That(promotions, Is.Empty);
        }

        [Test]
        public async Task BundledTaskWithTaskForThePlanner_IsNotPromoted()
        {
            List<(long Id, int StateId)> promotions = [];
            WfHandler handler = CreateHandler(CreateApi(), promotions, bundling: true);
            WfReqTask autoTask = CreateAccessTask(7, kApprovedStateId, 1, kAutoGatewayId);
            WfReqTask manualTask = CreateAccessTask(8, kApprovedStateId, 2, kManualGatewayId);
            WfReqTask notApprovedTask = CreateAccessTask(9, kInApprovalStateId, 3, kAutoGatewayId);
            WfReqTask otherAutoTask = CreateAccessTask(10, kApprovedStateId, 4, kAutoGatewayId);
            autoTask.SetAddInfo(AdditionalInfoKeys.FlowBundleId, "bundle-7-8");
            manualTask.SetAddInfo(AdditionalInfoKeys.FlowBundleId, "bundle-7-8");
            notApprovedTask.SetAddInfo(AdditionalInfoKeys.FlowBundleId, "bundle-9-10");
            otherAutoTask.SetAddInfo(AdditionalInfoKeys.FlowBundleId, "bundle-9-10");

            int promoted = await handler.CompletePlanningOfAutomaticRequestTasks(CreateTicket(autoTask, manualTask, notApprovedTask, otherAutoTask), null);

            Assert.Multiple(() =>
            {
                Assert.That(promoted, Is.Zero);
                Assert.That(promotions, Is.Empty);
            });
        }

        [Test]
        public async Task BundleOfAutoCompletingTasks_IsPromotedOnce()
        {
            List<(long Id, int StateId)> promotions = [];
            WfHandler handler = CreateHandler(CreateApi(), promotions, bundling: true);
            WfReqTask firstTask = CreateAccessTask(7, kApprovedStateId, 1, kAutoGatewayId);
            WfReqTask secondTask = CreateAccessTask(8, kApprovedStateId, 2, kAutoGatewayId);
            firstTask.SetAddInfo(AdditionalInfoKeys.FlowBundleId, "bundle-7-8");
            secondTask.SetAddInfo(AdditionalInfoKeys.FlowBundleId, "bundle-7-8");
            // the promotion of a bundled task moves the whole bundle, as PromoteReqTask does
            handler.ReqTaskPromotionOverride = (reqTask, stateId) =>
            {
                promotions.Add((reqTask.Id, stateId));
                firstTask.StateId = stateId;
                secondTask.StateId = stateId;
                return Task.CompletedTask;
            };

            int promoted = await handler.CompletePlanningOfAutomaticRequestTasks(CreateTicket(firstTask, secondTask), null);

            Assert.Multiple(() =>
            {
                Assert.That(promoted, Is.EqualTo(1));
                Assert.That(promotions, Is.EqualTo(kFirstTaskPlanned));
            });
        }

        [Test]
        public async Task RequestTaskScope_PromotesOnlyThatTask()
        {
            List<(long Id, int StateId)> promotions = [];
            WfHandler handler = CreateHandler(CreateApi(), promotions);
            WfReqTask scopeTask = CreateAccessTask(7, kApprovedStateId, 1, kAutoGatewayId);
            WfReqTask otherTask = CreateAccessTask(8, kApprovedStateId, 2, kAutoGatewayId);

            await handler.CompletePlanningOfAutomaticRequestTasks(CreateTicket(scopeTask, otherTask), scopeTask);

            Assert.That(promotions, Is.EqualTo(kFirstTaskPlanned));
        }

        [Test]
        public async Task Action_CreatesTheImplementationTaskAndCompletesThePlanning()
        {
            List<(long Id, int StateId)> promotions = [];
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            WfHandler handler = CreateHandler(api, promotions, foundGateways: kAutoGateway);
            WfReqTask accessTask = CreateAccessTask(7, kApprovedStateId, 1);
            accessTask.Elements.Add(new WfReqElement { Field = ElemFieldType.source.ToString(), IpString = "10.0.0.1" });
            accessTask.Elements.Add(new WfReqElement { Field = ElemFieldType.destination.ToString(), IpString = "10.0.1.1" });
            WfTicket ticket = CreateTicket(accessTask);
            handler.SetTicketEnv(ticket);
            ActionHandler actionHandler = new(api, handler);

            await actionHandler.CreateImplTasks(new WfStateAction { Name = "plan" }, ticket, WfObjectScopes.Ticket);

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActTicket.Tasks.Single().ImplementationTasks.Select(implTask => implTask.DeviceId), Is.EqualTo(new List<int?> { kAutoGatewayId }));
                Assert.That(promotions, Is.EqualTo(kFirstTaskPlanned));
            });
        }
    }
}
