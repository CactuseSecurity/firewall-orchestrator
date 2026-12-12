using System.Reflection;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Data;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Workflow;
using FWO.Services.Workflow;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Tests that the workflow handler leaves managements and gateways ignored in workflows out of the selection lists,
    /// the gateways of access and rule tasks, the targets of object tasks and the rerouting to an external ticket system,
    /// and that it names gateways it drops in a comment.
    /// </summary>
    [TestFixture]
    internal class WfHandlerIgnoreInWorkflowsTest
    {
        private const int kManagementId = 20;
        private const int kIgnoredManagementId = 21;
        private const int kFirstGatewayId = 1;
        private const int kSecondGatewayId = 2;
        private const int kIgnoredManagementGatewayId = 3;
        private const int kOpenStateId = 4;
        private const int kCompletedStateId = 10;

        private static readonly DeviceType kCheckPoint = new() { Id = 9, Name = "Check Point", Version = "R8x" };
        private static readonly List<int> kBothGateways = [kFirstGatewayId, kSecondGatewayId];
        private static readonly List<int> kSecondGateway = [kSecondGatewayId];
        private static readonly List<int> kNoGateway = [];
        private static readonly List<int> kAllDevicesMarker = [WfReqTaskBase.kAllDevicesId];
        private static readonly List<int?> kFirstGatewayTask = [kFirstGatewayId];
        private static readonly List<int?> kFirstAndSecondGatewayTasks = [kFirstGatewayId, kSecondGatewayId];
        private static readonly List<int> kFirstAndSecondGatewayIds = [kFirstGatewayId, kSecondGatewayId];

        private static InMemoryDeviceSpecificSettingsApiConnection CreateApi()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = new();
            Management management = IgnoreInWorkflowsTestData.AddManagement(api, kManagementId, "cp1", kCheckPoint);
            Management ignoredManagement = IgnoreInWorkflowsTestData.AddManagement(api, kIgnoredManagementId, "lab", kCheckPoint);
            IgnoreInWorkflowsTestData.AddGateway(api, management, kFirstGatewayId, "gw-1");
            IgnoreInWorkflowsTestData.AddGateway(api, management, kSecondGatewayId, "gw-2");
            IgnoreInWorkflowsTestData.AddGateway(api, ignoredManagement, kIgnoredManagementGatewayId, "lab-gw");
            IgnoreInWorkflowsTestData.SetIgnoredGlobally(api, false);
            api.SetValue(api.Nodes[0].Id, DeviceSpecificSettingKeys.AutoPlanImplementationForRules, true);
            IgnoreInWorkflowsTestData.SetIgnored(api, ignoredManagement, true);
            return api;
        }

        private static WfHandler CreateHandler(InMemoryDeviceSpecificSettingsApiConnection api, WorkflowIgnoreList ignoreList,
            ReqDeviceInputOptions deviceInput = ReqDeviceInputOptions.enterInReqTask)
        {
            WfHandler handler = new(new SimulatedUserConfig { ReqDeviceInput = deviceInput }, api, WorkflowPhases.planning, null)
            {
                Devices = [.. api.Gateways],
                IgnoredInWorkflows = ignoreList
            };
            SetMatrix(handler, WfTaskType.access.ToString());
            SetMatrix(handler, WfTaskType.group_create.ToString());
            return handler;
        }

        private static WorkflowIgnoreList IgnoringSecondGateway()
        {
            return new([kIgnoredManagementId], [kSecondGatewayId, kIgnoredManagementGatewayId]);
        }

        private static WfReqTask CreateAccessTask(List<int> enteredDeviceIds, int? managementId = kManagementId)
        {
            WfReqTask reqTask = new() { Id = 8, TicketId = 5, TaskType = WfTaskType.access.ToString(), StateId = kOpenStateId, Title = "Access", ManagementId = managementId };
            reqTask.SetDeviceList(enteredDeviceIds);
            reqTask.Elements.Add(new WfReqElement { Field = ElemFieldType.source.ToString(), IpString = "10.0.0.1" });
            reqTask.Elements.Add(new WfReqElement { Field = ElemFieldType.destination.ToString(), IpString = "10.0.1.1" });
            return reqTask;
        }

        private static WfReqTask CreateRuleDeleteTask(int deviceId)
        {
            WfReqTask reqTask = new() { Id = 9, TicketId = 5, TaskType = WfTaskType.rule_delete.ToString(), StateId = kOpenStateId, Title = "Delete" };
            reqTask.Elements.Add(new WfReqElement { Field = ElemFieldType.rule.ToString(), DeviceId = deviceId, RuleUid = "uid-1" });
            return reqTask;
        }

        private static async Task InvokeAutoCreateImplTasks(WfHandler handler, WfReqTask reqTask)
        {
            await InvokePrivate(handler, "AutoCreateImplTasks", reqTask);
        }

        private static async Task InvokePrivate(WfHandler handler, string methodName, params object[] arguments)
        {
            MethodInfo method = typeof(WfHandler).GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingMethodException(nameof(WfHandler), methodName);
            await (Task)method.Invoke(handler, arguments)!;
        }

        private static void SetMatrix(WfHandler handler, string taskType)
        {
            FieldInfo field = typeof(WfHandler).GetField("stateMatrixDict", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingFieldException(nameof(WfHandler), "stateMatrixDict");
            ((StateMatrixDict)field.GetValue(handler)!).Matrices[taskType] = new StateMatrix { MinTicketCompleted = kCompletedStateId };
        }

        private static List<int?> DeviceIds(WfReqTask reqTask)
        {
            return [.. reqTask.ImplementationTasks.Select(implTask => implTask.DeviceId)];
        }

        [TestCase(ReqDeviceInputOptions.enterInReqTask)]
        [TestCase(ReqDeviceInputOptions.oneTaskForAllDevices)]
        public async Task AccessTask_AllSelectedGatewaysIgnored_CreatesNoTask(ReqDeviceInputOptions input)
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            WorkflowIgnoreList ignored = new([kManagementId, kIgnoredManagementId], api.Gateways.Select(gateway => gateway.Id));
            WfHandler handler = CreateHandler(api, ignored, input);
            WfReqTask reqTask = CreateAccessTask(kAllDevicesMarker);

            await InvokeAutoCreateImplTasks(handler, reqTask);

            Assert.That(reqTask.ImplementationTasks, Is.Empty);
        }

        [TestCase(ReqDeviceInputOptions.enterInReqTask)]
        [TestCase(ReqDeviceInputOptions.oneTaskForAllDevices)]
        public async Task AccessTask_AllSelectedWithoutGateways_KeepsMissingTargetFallback(ReqDeviceInputOptions input)
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            api.Gateways.Clear();
            WfHandler handler = CreateHandler(api, WorkflowIgnoreList.None, input);
            WfReqTask reqTask = CreateAccessTask(kAllDevicesMarker);

            await InvokeAutoCreateImplTasks(handler, reqTask);

            Assert.That(DeviceIds(reqTask), Is.EqualTo(new List<int?> { null }));
        }

        [Test]
        public async Task InitForActionExecution_LoadsExclusionsBeforeRuleTaskCreation()
        {
            InMemoryDeviceSpecificSettingsApiConnection settings = CreateApi();
            ActionInitializationApi api = new(settings);
            WfHandler handler = new(new SimulatedUserConfig(), api, WorkflowPhases.planning, null);
            WfReqTask reqTask = CreateRuleDeleteTask(kIgnoredManagementGatewayId);

            bool initialized = await handler.InitForActionExecution();
            await InvokeAutoCreateImplTasks(handler, reqTask);

            Assert.Multiple(() =>
            {
                Assert.That(initialized, Is.True);
                Assert.That(handler.Devices, Has.Count.EqualTo(settings.Gateways.Count));
                Assert.That(handler.IgnoredInWorkflows.IsManagementIgnored(kIgnoredManagementId), Is.True);
                Assert.That(handler.IgnoredInWorkflows.IsGatewayIgnored(kIgnoredManagementGatewayId), Is.True);
                Assert.That(handler.IgnoredInWorkflows.IsGatewayIgnored(kFirstGatewayId), Is.False);
                Assert.That(reqTask.ImplementationTasks, Is.Empty);
            });
        }

        private sealed class ActionInitializationApi(InMemoryDeviceSpecificSettingsApiConnection settings) : SimulatedApiConnection
        {
            public override Task<T> SendQueryAsync<T>(string query, object? variables = null, string? operationName = null,
                QueryChunkingOptions? chunkingOptions = null)
            {
                if (query == RequestQueries.getStates)
                {
                    return Task.FromResult((T)(object)new List<WfState>());
                }
                if (query == RequestQueries.getActiveStateMatrixConfiguration
                    || query == RequestQueries.getActiveStateMatrixConfigurationAllTaskTypes)
                {
                    return Task.FromResult((T)(object)new List<WorkflowConfiguration> { new() { Id = 1, Name = "current" } });
                }
                return settings.SendQueryAsync<T>(query, variables, operationName, chunkingOptions);
            }
        }

        [Test]
        public async Task AccessTask_EnteredIgnoredGateway_GetsNoTaskAndIsNamedInAComment()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            WfHandler handler = CreateHandler(api, IgnoringSecondGateway());
            WfReqTask reqTask = CreateAccessTask(kBothGateways);

            await InvokeAutoCreateImplTasks(handler, reqTask);

            Assert.Multiple(() =>
            {
                Assert.That(DeviceIds(reqTask), Is.EqualTo(kFirstGatewayTask));
                Assert.That(reqTask.Comments, Has.Count.EqualTo(1));
                Assert.That(reqTask.Comments[0].Comment.CommentText, Does.EndWith("ignored in workflows: gw-2"));
            });
        }

        [Test]
        public async Task AccessTask_OnlyIgnoredGatewaysFound_CreatesNoFallbackTask()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            WfHandler handler = CreateHandler(api, IgnoringSecondGateway(), ReqDeviceInputOptions.never);
            handler.PathAnalyzerOverride = new FixedPathAnalyzer(kSecondGateway);
            WfReqTask reqTask = CreateAccessTask(kNoGateway);

            await InvokeAutoCreateImplTasks(handler, reqTask);

            Assert.Multiple(() =>
            {
                Assert.That(reqTask.ImplementationTasks, Is.Empty, "an ignored gateway is no missing target");
                Assert.That(reqTask.Comments, Has.Count.EqualTo(1));
            });
        }

        [Test]
        public async Task AccessTask_AllDevicesSelected_LeavesIgnoredGatewaysOutWithoutComment()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            WfHandler handler = CreateHandler(api, new([kIgnoredManagementId], [kIgnoredManagementGatewayId]));
            WfReqTask reqTask = CreateAccessTask(kAllDevicesMarker);

            await InvokeAutoCreateImplTasks(handler, reqTask);

            Assert.Multiple(() =>
            {
                Assert.That(DeviceIds(reqTask), Is.EqualTo(kFirstAndSecondGatewayTasks));
                Assert.That(reqTask.Comments, Is.Empty, "all devices means the gateways taking part in workflows");
            });
        }

        [Test]
        public async Task AccessTask_WithoutIgnoredGateways_AddsNoComment()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            WfHandler handler = CreateHandler(api, WorkflowIgnoreList.None);
            WfReqTask reqTask = CreateAccessTask(kBothGateways);

            await InvokeAutoCreateImplTasks(handler, reqTask);

            Assert.Multiple(() =>
            {
                Assert.That(DeviceIds(reqTask), Is.EqualTo(kFirstAndSecondGatewayTasks));
                Assert.That(reqTask.Comments, Is.Empty);
            });
        }

        [Test]
        public async Task RuleTask_OnIgnoredGateway_GetsNoTask()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            WfHandler handler = CreateHandler(api, IgnoringSecondGateway());
            WfReqTask ignoredTask = CreateRuleDeleteTask(kSecondGatewayId);
            WfReqTask otherTask = CreateRuleDeleteTask(kFirstGatewayId);

            await InvokeAutoCreateImplTasks(handler, ignoredTask);
            await InvokeAutoCreateImplTasks(handler, otherTask);

            Assert.Multiple(() =>
            {
                Assert.That(ignoredTask.ImplementationTasks, Is.Empty);
                Assert.That(otherTask.ImplementationTasks, Has.Count.EqualTo(1));
            });
        }

        [Test]
        public async Task ObjectTask_OnIgnoredManagement_GetsNoTask()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            WfHandler handler = CreateHandler(api, IgnoringSecondGateway());
            WfReqTask ignoredTask = new() { Id = 7, TicketId = 5, TaskType = WfTaskType.group_create.ToString(), StateId = kOpenStateId, Title = "Group", ManagementId = kIgnoredManagementId };
            WfReqTask otherTask = new() { Id = 6, TicketId = 5, TaskType = WfTaskType.group_create.ToString(), StateId = kOpenStateId, Title = "Group", ManagementId = kManagementId };

            await InvokeAutoCreateImplTasks(handler, ignoredTask);
            await InvokeAutoCreateImplTasks(handler, otherTask);

            Assert.Multiple(() =>
            {
                Assert.That(ignoredTask.ImplementationTasks, Is.Empty, "no fallback task either");
                Assert.That(otherTask.ImplementationTasks.Select(implTask => implTask.ManagementId), Is.EqualTo(new List<int?> { kManagementId }));
            });
        }

        [Test]
        public async Task ObjectTarget_IgnoredOnlyInTheHandlerList_GetsNoTask()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            WfHandler handler = CreateHandler(api, new([kManagementId], []));
            WfReqTask reqTask = new() { Id = 6, TicketId = 5, TaskType = WfTaskType.group_create.ToString(), StateId = kOpenStateId, Title = "Group", ManagementId = kManagementId };

            await InvokeAutoCreateImplTasks(handler, reqTask);

            Assert.That(reqTask.ImplementationTasks, Is.Empty);
        }

        [Test]
        public async Task RequestTaskOfIgnoredManagement_IsNotHandedToTheExternalTicketSystem()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            long ignoredManagementNodeId = api.Nodes.Single(node => node.ObjectKey == kIgnoredManagementId.ToString()).Id;
            api.SetValue(ignoredManagementNodeId, DeviceSpecificSettingKeys.ImplementationModeForRules, ProvisioningRuleImplementationMode.RerouteToExternalTicketSystem);
            api.SetValue(ignoredManagementNodeId, DeviceSpecificSettingKeys.RerouteToExternalTicketSystem, ExternalTicketSystemKind.TufinSecureChange);
            WfReqTask reqTask = CreateAccessTask(kNoGateway, kIgnoredManagementId);
            WfHandler ignoringHandler = CreateHandler(api, IgnoringSecondGateway());
            WfHandler notIgnoringHandler = CreateHandler(api, WorkflowIgnoreList.None);

            bool handedWhenIgnored = await InvokeIsHanded(ignoringHandler, reqTask);
            bool handedOtherwise = await InvokeIsHanded(notIgnoringHandler, reqTask);

            Assert.Multiple(() =>
            {
                Assert.That(handedWhenIgnored, Is.False);
                Assert.That(handedOtherwise, Is.True);
            });
        }

        private static async Task<bool> InvokeIsHanded(WfHandler handler, WfReqTask reqTask)
        {
            MethodInfo method = typeof(WfHandler).GetMethod("IsHandedToSelectedExternalTicketSystem", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingMethodException(nameof(WfHandler), "IsHandedToSelectedExternalTicketSystem");
            object[] arguments = [reqTask];
            return await (Task<bool>)method.Invoke(handler, arguments)!;
        }

        [Test]
        public void SelectionLists_LeaveIgnoredManagementsAndGatewaysOut()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            WfHandler handler = CreateHandler(api, IgnoringSecondGateway());

            Assert.Multiple(() =>
            {
                Assert.That(handler.WorkflowDevices.Select(device => device.Id), Is.EqualTo(new List<int> { kFirstGatewayId }));
                Assert.That(handler.WorkflowManagements(api.Managements).Select(management => management.Id), Is.EqualTo(new List<int> { kManagementId }));
                Assert.That(handler.Devices, Has.Count.EqualTo(3), "the devices of open tasks stay known");
            });
        }

        [Test]
        public async Task DropIgnoredGateways_OfPathAnalysisResult_KeepsTheOthersAndComments()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            WfHandler handler = CreateHandler(api, IgnoringSecondGateway());
            WfReqTask reqTask = CreateAccessTask(kNoGateway);
            List<Device> found = [.. api.Gateways.Where(gateway => gateway.Management.Id == kManagementId)];

            List<Device> kept = await handler.DropIgnoredGateways(reqTask, found);

            Assert.Multiple(() =>
            {
                Assert.That(kept.Select(gateway => gateway.Id), Is.EqualTo(new List<int> { kFirstGatewayId }));
                Assert.That(reqTask.Comments, Has.Count.EqualTo(1));
            });
        }

        [Test]
        public async Task LoadIgnoredInWorkflows_ReadsTheSettingsOfAllDevicesAndManagements()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            Device secondGateway = api.Gateways.Single(gateway => gateway.Id == kSecondGatewayId);
            IgnoreInWorkflowsTestData.SetIgnored(api, secondGateway, true);
            WfHandler handler = CreateHandler(api, WorkflowIgnoreList.None);

            await InvokePrivate(handler, "LoadIgnoredInWorkflows", api);

            Assert.Multiple(() =>
            {
                Assert.That(handler.IgnoredInWorkflows.IgnoredManagementIds, Is.EquivalentTo((List<int>)[kIgnoredManagementId]),
                    "the managements are loaded although the handler has none, as in the middleware");
                Assert.That(handler.IgnoredInWorkflows.IgnoredGatewayIds, Is.EquivalentTo((List<int>)[kSecondGatewayId, kIgnoredManagementGatewayId]));
                Assert.That(handler.WorkflowDevices.Select(device => device.Id), Is.EqualTo(new List<int> { kFirstGatewayId }));
            });
        }

        [Test]
        public async Task LoadIgnoredInWorkflows_UsesTheLoadedManagements()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            WfHandler handler = CreateHandler(api, WorkflowIgnoreList.None);
            handler.Managements = [.. api.Managements.Where(management => management.Id == kManagementId)];

            await InvokePrivate(handler, "LoadIgnoredInWorkflows", api);

            Assert.Multiple(() =>
            {
                Assert.That(handler.IgnoredInWorkflows.IsManagementIgnored(kIgnoredManagementId), Is.True, "the management of a loaded gateway is checked as well");
                Assert.That(handler.WorkflowDevices.Select(device => device.Id), Is.EquivalentTo(kFirstAndSecondGatewayIds));
            });
        }
    }
}
