using FWO.Api.Client.Queries;
using FWO.Data;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Workflow;
using FWO.Services.Workflow;
using NUnit.Framework;
using System.Reflection;
using System.Text.Json;

namespace FWO.Test
{
    /// <summary>
    /// Tests how the action "Create implementation tasks" applies the implementation modes: only Automatic targets get
    /// implementation tasks, request tasks handed to an external ticket system get none, gateways of such a management
    /// are left to it or reported, and the scope of the action.
    /// </summary>
    [TestFixture]
    internal class WfHandlerImplementationModeTest
    {
        private const long kGlobalNodeId = 1;
        private const long kDeviceTypeNodeId = 2;
        private const long kManagementNodeId = 3;
        private const long kGatewayNodeId = 4;
        private const long kExternalManagementNodeId = 5;
        private const long kSuperManagementNodeId = 6;
        private const long kSubManagementNodeId = 7;
        private const long kSuperDeviceTypeNodeId = 8;
        private const int kDeviceTypeId = 9;
        private const int kSuperDeviceTypeId = 13;
        private const int kManagementId = 20;
        private const int kExternalManagementId = 30;
        private const int kSuperManagementId = 40;
        private const int kSubManagementId = 41;
        private const int kOtherSubManagementId = 42;
        private const int kFirstGatewayId = 1;
        private const int kSecondGatewayId = 2;
        private const int kExternalGatewayId = 3;
        private const int kOpenStateId = 4;
        private const int kApprovedStateId = 5;
        private const int kCompletedStateId = 10;
        private const string kBundleId = "bundle-1";

        private static readonly List<int> kNoGateway = [];
        private static readonly List<int> kFirstGateway = [kFirstGatewayId];
        private static readonly List<int> kAllGateways = [kFirstGatewayId, kSecondGatewayId, kExternalGatewayId];
        private static readonly List<int?> kFirstGatewayTask = [kFirstGatewayId];
        private static readonly List<int?> kInternalGatewayTasks = [kFirstGatewayId, kSecondGatewayId];
        private static readonly List<int> kInternalGateways = [kFirstGatewayId, kSecondGatewayId];
        private static readonly List<int?> kSecondGatewayTask = [kSecondGatewayId];
        private static readonly List<int?> kSuperManagementTask = [kSuperManagementId];
        private static readonly List<int?> kAutomaticManagementTasks = [kManagementId, kSuperManagementId];

        private static InMemoryDeviceSpecificSettingsApiConnection CreateApi()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = new();
            foreach (Management management in CreateManagements())
            {
                api.Managements.Add(management);
            }
            api.AddNode(kGlobalNodeId, DeviceSpecificScopeType.Global, DeviceSpecificScopePath.GlobalObjectKey, displayName: "Global");
            api.AddNode(kDeviceTypeNodeId, DeviceSpecificScopeType.DeviceType, kDeviceTypeId.ToString(), kGlobalNodeId);
            api.AddNode(kSuperDeviceTypeNodeId, DeviceSpecificScopeType.DeviceType, kSuperDeviceTypeId.ToString(), kGlobalNodeId);
            api.AddNode(kManagementNodeId, DeviceSpecificScopeType.Management, kManagementId.ToString(), kDeviceTypeNodeId);
            api.AddNode(kGatewayNodeId, DeviceSpecificScopeType.Gateway, kFirstGatewayId.ToString(), kManagementNodeId);
            api.AddNode(kExternalManagementNodeId, DeviceSpecificScopeType.Management, kExternalManagementId.ToString(), kDeviceTypeNodeId);
            api.AddNode(kSuperManagementNodeId, DeviceSpecificScopeType.Management, kSuperManagementId.ToString(), kSuperDeviceTypeNodeId);
            api.AddNode(kSubManagementNodeId, DeviceSpecificScopeType.Management, kSubManagementId.ToString(), kDeviceTypeNodeId);
            api.SetValue(kGlobalNodeId, DeviceSpecificSettingKeys.AutoPlanImplementationForRules, true);
            return api;
        }

        private static void SetExternalTicketSystem(InMemoryDeviceSpecificSettingsApiConnection api, long nodeId, bool withSystem = true)
        {
            api.SetValue(nodeId, DeviceSpecificSettingKeys.ImplementationModeForRules, ProvisioningRuleImplementationMode.RerouteToExternalTicketSystem);
            api.SetValue(nodeId, DeviceSpecificSettingKeys.ImplementationMode, ProvisioningImplementationMode.RerouteToExternalTicketSystem);
            if (withSystem)
            {
                api.SetValue(nodeId, DeviceSpecificSettingKeys.RerouteToExternalTicketSystem, ExternalTicketSystemKind.TufinSecureChange);
            }
        }

        private static DeviceType CreateDeviceType()
        {
            return new DeviceType { Id = kDeviceTypeId, Name = "Check Point", Version = "R8x" };
        }

        private static List<Management> CreateManagements()
        {
            DeviceType superType = new() { Id = kSuperDeviceTypeId, Name = "Check Point MDS", Version = "R8x" };
            return
            [
                new Management { Id = kManagementId, Name = "cp1", DeviceType = CreateDeviceType() },
                new Management { Id = kExternalManagementId, Name = "cp2", DeviceType = CreateDeviceType() },
                new Management { Id = kSuperManagementId, Name = "mds", DeviceType = superType, IsSupermanager = true },
                new Management { Id = kSubManagementId, Name = "domain-a", DeviceType = CreateDeviceType(), SuperManagerId = kSuperManagementId },
                new Management { Id = kOtherSubManagementId, Name = "domain-b", DeviceType = CreateDeviceType(), SuperManagerId = kSuperManagementId }
            ];
        }

        private static List<Device> CreateDevices()
        {
            Management management = new() { Id = kManagementId, Name = "cp1", DeviceType = CreateDeviceType() };
            Management externalManagement = new() { Id = kExternalManagementId, Name = "cp2", DeviceType = CreateDeviceType() };
            return
            [
                new Device { Id = kFirstGatewayId, Name = "gw-1", Management = management },
                new Device { Id = kSecondGatewayId, Name = "gw-2", Management = management },
                new Device { Id = kExternalGatewayId, Name = "gw-tufin", Management = externalManagement }
            ];
        }

        private static WfHandler CreateHandler(InMemoryDeviceSpecificSettingsApiConnection api, bool considerBundling = false)
        {
            WfHandler handler = new(new SimulatedUserConfig { ReqConsiderBundling = considerBundling }, api, WorkflowPhases.planning, null)
            {
                Devices = CreateDevices(),
                PathAnalyzerOverride = new FixedPathAnalyzer(kAllGateways)
            };
            SetMatrix(handler, WfTaskType.access.ToString());
            SetMatrix(handler, WfTaskType.group_create.ToString());
            return handler;
        }

        private static WfReqTask CreateAccessTask(long id, int? managementId, List<int> enteredDeviceIds)
        {
            WfReqTask reqTask = new() { Id = id, TicketId = 5, TaskType = WfTaskType.access.ToString(), StateId = kOpenStateId, Title = "Access", ManagementId = managementId };
            reqTask.SetDeviceList(enteredDeviceIds);
            reqTask.Elements.Add(new WfReqElement { Field = ElemFieldType.source.ToString(), IpString = "10.0.0.1" });
            reqTask.Elements.Add(new WfReqElement { Field = ElemFieldType.destination.ToString(), IpString = "10.0.1.1" });
            return reqTask;
        }

        private static WfReqTask CreateGroupTask(long id, int? managementId, string bundleId = "")
        {
            WfReqTask reqTask = new() { Id = id, TicketId = 5, TaskType = WfTaskType.group_create.ToString(), StateId = kOpenStateId, Title = "Group", ManagementId = managementId };
            if (bundleId.Length > 0)
            {
                Dictionary<string, string> addInfo = new() { { AdditionalInfoKeys.FlowBundleId, bundleId } };
                reqTask.AdditionalInfo = JsonSerializer.Serialize(addInfo);
            }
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
            MethodInfo method = typeof(WfHandler).GetMethod("AutoCreateImplTasks", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingMethodException(nameof(WfHandler), "AutoCreateImplTasks");
            object[] arguments = [reqTask];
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

        private static List<int?> ManagementIds(WfReqTask reqTask)
        {
            return [.. reqTask.ImplementationTasks.Select(implTask => implTask.ManagementId)];
        }

        private static bool AlertRaised(InMemoryDeviceSpecificSettingsApiConnection api)
        {
            return api.Calls.Any(call => call.Query == MonitorQueries.getOpenAlerts);
        }

        private static List<string> AlertDescriptions(InMemoryDeviceSpecificSettingsApiConnection api)
        {
            return [.. api.Calls.Where(call => call.Query == MonitorQueries.addAlert)
                .Select(call => call.Variables?.GetType().GetProperty("description")?.GetValue(call.Variables) as string ?? "")];
        }

        [Test]
        public async Task AccessTask_GatewayWithManualRuleMode_GetsNoTask()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            api.SetValue(kGatewayNodeId, DeviceSpecificSettingKeys.ImplementationModeForRules, ProvisioningRuleImplementationMode.Manual);
            WfHandler handler = CreateHandler(api);
            WfReqTask reqTask = CreateAccessTask(8, kManagementId, kInternalGateways);

            await InvokeAutoCreateImplTasks(handler, reqTask);

            Assert.That(DeviceIds(reqTask), Is.EqualTo(kSecondGatewayTask));
        }

        [Test]
        public async Task AccessTask_ManualGatewayBesideAnAutomaticOne_RaisesAnAlertForIt()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            api.SetValue(kGatewayNodeId, DeviceSpecificSettingKeys.ImplementationModeForRules, ProvisioningRuleImplementationMode.Manual);
            WfHandler handler = CreateHandler(api);
            WfReqTask reqTask = CreateAccessTask(8, kManagementId, kInternalGateways);

            await InvokeAutoCreateImplTasks(handler, reqTask);

            List<string> alerts = AlertDescriptions(api);
            Assert.Multiple(() =>
            {
                Assert.That(DeviceIds(reqTask), Is.EqualTo(kSecondGatewayTask));
                Assert.That(alerts, Has.Count.EqualTo(1));
                Assert.That(alerts[0], Does.Contain($"gateway {kFirstGatewayId} is set to manual, while other gateways of the request task get implementation tasks"));
            });
        }

        [Test]
        public async Task AccessTask_ManualGatewaysOnly_RaisesNoAlert()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            api.SetValue(kManagementNodeId, DeviceSpecificSettingKeys.ImplementationModeForRules, ProvisioningRuleImplementationMode.Manual);
            WfHandler handler = CreateHandler(api);
            WfReqTask reqTask = CreateAccessTask(8, kManagementId, kInternalGateways);

            await InvokeAutoCreateImplTasks(handler, reqTask);

            Assert.Multiple(() =>
            {
                Assert.That(reqTask.ImplementationTasks, Is.Empty);
                Assert.That(AlertDescriptions(api), Is.Empty, "the request task stays open and is waited for as a whole");
            });
        }

        [Test]
        public async Task AccessTask_ManualGatewayByButton_GetsATaskAndRaisesNoAlert()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            api.SetValue(kGatewayNodeId, DeviceSpecificSettingKeys.ImplementationModeForRules, ProvisioningRuleImplementationMode.Manual);
            WfHandler handler = CreateHandler(api);
            WfTicket ticket = new() { Id = 5, Tasks = [CreateAccessTask(8, kManagementId, kInternalGateways)] };

            await handler.CreateMissingImplTasksForTicket(ticket, null, true);

            Assert.Multiple(() =>
            {
                Assert.That(DeviceIds(handler.ActTicket.Tasks.Single()), Is.EquivalentTo(kInternalGatewayTasks));
                Assert.That(AlertDescriptions(api), Is.Empty);
            });
        }

        [Test]
        public async Task GroupTaskWithoutManagement_ManualTargetBesideAutomaticOnes_RaisesAnAlertForIt()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            api.SetValue(kManagementNodeId, DeviceSpecificSettingKeys.ImplementationMode, ProvisioningImplementationMode.Manual);
            WfHandler handler = CreateHandler(api);
            WfTicket ticket = new() { Id = 5, Tasks = [CreateGroupTask(7, null)] };

            await handler.CreateMissingImplTasksForTicket(ticket);

            List<string> alerts = AlertDescriptions(api);
            Assert.Multiple(() =>
            {
                Assert.That(ManagementIds(handler.ActTicket.Tasks.Single()), Is.Not.Empty.And.Not.Contain(kManagementId));
                Assert.That(alerts, Has.Count.EqualTo(1));
                Assert.That(alerts[0], Does.Contain($"target management {kManagementId} is set to manual"));
            });
        }

        [Test]
        public async Task AccessTask_ObjectModeDoesNotApplyToRules()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            api.SetValue(kGlobalNodeId, DeviceSpecificSettingKeys.ImplementationMode, ProvisioningImplementationMode.Manual);
            WfHandler handler = CreateHandler(api);
            WfReqTask reqTask = CreateAccessTask(8, kManagementId, kInternalGateways);

            await InvokeAutoCreateImplTasks(handler, reqTask);

            Assert.That(DeviceIds(reqTask), Is.EqualTo(kInternalGatewayTasks));
        }

        [Test]
        public async Task GroupTask_RuleModeDoesNotApplyToObjects()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            api.SetValue(kGlobalNodeId, DeviceSpecificSettingKeys.ImplementationModeForRules, ProvisioningRuleImplementationMode.Manual);
            WfHandler handler = CreateHandler(api);
            WfReqTask reqTask = CreateGroupTask(7, kManagementId);

            await InvokeAutoCreateImplTasks(handler, reqTask);

            Assert.That(ManagementIds(reqTask).Single(), Is.EqualTo(kManagementId));
        }

        [Test]
        public async Task GroupTask_ManualObjectModeOnTarget_GetsNoTask()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            api.SetValue(kManagementNodeId, DeviceSpecificSettingKeys.ImplementationMode, ProvisioningImplementationMode.Manual);
            WfHandler handler = CreateHandler(api);
            WfReqTask reqTask = CreateGroupTask(7, kManagementId);

            await InvokeAutoCreateImplTasks(handler, reqTask);

            Assert.Multiple(() =>
            {
                Assert.That(reqTask.ImplementationTasks, Is.Empty);
                Assert.That(AlertRaised(api), Is.False, "manual implementation is intended");
            });
        }

        [Test]
        public async Task GroupTaskWithoutManagement_ExternalTargetWithoutTaskOfItsManagement_RaisesAlert()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            SetExternalTicketSystem(api, kExternalManagementNodeId);
            WfHandler handler = CreateHandler(api);
            WfTicket ticket = new() { Id = 5, Tasks = [CreateGroupTask(7, null)] };

            await handler.CreateMissingImplTasksForTicket(ticket);

            Assert.Multiple(() =>
            {
                Assert.That(ManagementIds(handler.ActTicket.Tasks.Single()), Is.EquivalentTo(kAutomaticManagementTasks));
                Assert.That(AlertRaised(api), Is.True, "nobody creates the object on the external management");
            });
        }

        [Test]
        public async Task GroupTaskWithoutManagement_ExternalTargetWithTaskOfItsManagement_IsLeftToThatTask()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            SetExternalTicketSystem(api, kExternalManagementNodeId);
            WfHandler handler = CreateHandler(api);
            WfReqTask allManagementsTask = CreateGroupTask(7, null);
            WfReqTask externalTask = CreateGroupTask(8, kExternalManagementId);
            WfTicket ticket = new() { Id = 5, Tasks = [allManagementsTask, externalTask] };

            await handler.CreateMissingImplTasksForTicket(ticket);

            Assert.Multiple(() =>
            {
                Assert.That(ManagementIds(handler.ActTicket.Tasks.Single(task => task.Id == allManagementsTask.Id)), Is.EquivalentTo(kAutomaticManagementTasks));
                Assert.That(handler.ActTicket.Tasks.Single(task => task.Id == externalTask.Id).ImplementationTasks, Is.Empty);
                Assert.That(AlertRaised(api), Is.False);
            });
        }

        [Test]
        public async Task GroupTaskWithoutManagement_ExternalTargetWithoutSystem_AlertNamesTheMissingSystem()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            SetExternalTicketSystem(api, kExternalManagementNodeId, withSystem: false);
            WfHandler handler = CreateHandler(api);
            WfTicket ticket = new() { Id = 5, Tasks = [CreateGroupTask(7, null), CreateGroupTask(8, kExternalManagementId)] };

            await handler.CreateMissingImplTasksForTicket(ticket);

            List<string> descriptions = AlertDescriptions(api);
            Assert.Multiple(() =>
            {
                Assert.That(descriptions, Has.Count.EqualTo(2), "one alert for the task on the management, one for the target of the other task");
                Assert.That(descriptions, Has.All.Contains("no external ticket system is selected"));
            });
        }

        [Test]
        public async Task AccessTaskWithoutManagement_ExternalGatewayWithoutSystem_AlertNamesTheMissingSystem()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            SetExternalTicketSystem(api, kExternalManagementNodeId, withSystem: false);
            WfHandler handler = CreateHandler(api);
            WfTicket ticket = new() { Id = 5, Tasks = [CreateAccessTask(8, null, kNoGateway)] };

            await handler.CreateMissingImplTasksForTicket(ticket);

            Assert.That(AlertDescriptions(api).Single(), Does.Contain("no external ticket system is selected"));
        }

        [Test]
        public async Task GroupTaskOnSubManagement_ExternalSuperManagementTarget_RaisesAlert()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            SetExternalTicketSystem(api, kSuperManagementNodeId);
            WfHandler handler = CreateHandler(api);
            WfReqTask reqTask = CreateGroupTask(7, kSubManagementId);

            await InvokeAutoCreateImplTasks(handler, reqTask);

            Assert.Multiple(() =>
            {
                Assert.That(reqTask.ImplementationTasks, Is.Empty, "the sub-management creates on its external super-management");
                Assert.That(AlertRaised(api), Is.True);
            });
        }

        [Test]
        public async Task GroupTask_TargetDecides_SubWithSupermanagerSettingFollowsModeOfSuperManagement()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            api.SetValue(kSubManagementNodeId, DeviceSpecificSettingKeys.ImplementationMode, ProvisioningImplementationMode.Manual);
            WfHandler automaticSuperHandler = CreateHandler(api);
            WfReqTask automaticSuperTask = CreateGroupTask(7, kSubManagementId);
            InMemoryDeviceSpecificSettingsApiConnection manualSuperApi = CreateApi();
            manualSuperApi.SetValue(kSuperManagementNodeId, DeviceSpecificSettingKeys.ImplementationMode, ProvisioningImplementationMode.Manual);
            WfHandler manualSuperHandler = CreateHandler(manualSuperApi);
            WfReqTask manualSuperTask = CreateGroupTask(7, kSubManagementId);

            await InvokeAutoCreateImplTasks(automaticSuperHandler, automaticSuperTask);
            await InvokeAutoCreateImplTasks(manualSuperHandler, manualSuperTask);

            Assert.Multiple(() =>
            {
                Assert.That(ManagementIds(automaticSuperTask), Is.EqualTo(kSuperManagementTask), "the mode of the source does not matter");
                Assert.That(manualSuperTask.ImplementationTasks, Is.Empty, "the mode of the target decides");
            });
        }

        [Test]
        public async Task GroupTask_SubmanagerSettingFollowsModeOfEachSubManagement()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            api.SetValue(kGlobalNodeId, DeviceSpecificSettingKeys.AddressObjectCreation, ProvisioningObjectCreationMode.Submanager);
            api.SetValue(kSuperManagementNodeId, DeviceSpecificSettingKeys.ImplementationMode, ProvisioningImplementationMode.Manual);
            WfHandler handler = CreateHandler(api);
            WfReqTask reqTask = CreateGroupTask(7, kSuperManagementId);
            api.SetValue(kSubManagementNodeId, DeviceSpecificSettingKeys.ImplementationMode, ProvisioningImplementationMode.Manual);

            await InvokeAutoCreateImplTasks(handler, reqTask);

            Assert.That(ManagementIds(reqTask).Single(), Is.EqualTo(kOtherSubManagementId));
        }

        [Test]
        public async Task GroupTask_WithoutManagementGoesToEveryAutomaticManagement()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            SetExternalTicketSystem(api, kExternalManagementNodeId);
            WfHandler handler = CreateHandler(api);
            WfReqTask reqTask = CreateGroupTask(7, null);

            await InvokeAutoCreateImplTasks(handler, reqTask);

            Assert.That(ManagementIds(reqTask), Is.EquivalentTo(kAutomaticManagementTasks));
        }

        [Test]
        public async Task RequestTaskOfExternalTicketSystemManagement_GetsNoTaskAndNoPathAnalysis()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            SetExternalTicketSystem(api, kExternalManagementNodeId);
            WfHandler handler = CreateHandler(api);
            FixedPathAnalyzer analyzer = new(kAllGateways);
            handler.PathAnalyzerOverride = analyzer;
            WfReqTask accessTask = CreateAccessTask(8, kExternalManagementId, kNoGateway);
            WfReqTask groupTask = CreateGroupTask(7, kExternalManagementId);

            await InvokeAutoCreateImplTasks(handler, accessTask);
            await InvokeAutoCreateImplTasks(handler, groupTask);

            Assert.Multiple(() =>
            {
                Assert.That(accessTask.ImplementationTasks, Is.Empty);
                Assert.That(groupTask.ImplementationTasks, Is.Empty);
                Assert.That(analyzer.Requests, Is.Empty);
                Assert.That(AlertRaised(api), Is.False);
            });
        }

        [Test]
        public async Task RequestTaskOfExternalModeWithoutSystem_GetsNoTaskAndRaisesAlert()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            SetExternalTicketSystem(api, kExternalManagementNodeId, withSystem: false);
            WfHandler handler = CreateHandler(api);
            WfReqTask reqTask = CreateAccessTask(8, kExternalManagementId, kNoGateway);

            await InvokeAutoCreateImplTasks(handler, reqTask);

            Assert.Multiple(() =>
            {
                Assert.That(reqTask.ImplementationTasks, Is.Empty);
                Assert.That(AlertRaised(api), Is.True);
            });
        }

        [Test]
        public async Task GatewayOfExternalManagement_IsLeftToTheRequestTaskOfThatManagement()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            SetExternalTicketSystem(api, kExternalManagementNodeId);
            WfHandler handler = CreateHandler(api);
            WfReqTask internalTask = CreateAccessTask(8, kManagementId, kNoGateway);
            WfReqTask externalTask = CreateAccessTask(9, kExternalManagementId, kNoGateway);
            WfTicket ticket = new() { Id = 5, Tasks = [internalTask, externalTask] };

            await handler.CreateMissingImplTasksForTicket(ticket);

            Assert.Multiple(() =>
            {
                Assert.That(DeviceIds(handler.ActTicket.Tasks.Single(task => task.Id == internalTask.Id)), Is.EqualTo(kInternalGatewayTasks));
                Assert.That(handler.ActTicket.Tasks.Single(task => task.Id == externalTask.Id).ImplementationTasks, Is.Empty);
                Assert.That(AlertRaised(api), Is.False);
            });
        }

        [Test]
        public async Task GatewayOfExternalManagementWithoutRequestTask_IsSkippedWithAlert()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            SetExternalTicketSystem(api, kExternalManagementNodeId);
            WfHandler handler = CreateHandler(api);
            WfTicket ticket = new() { Id = 5, Tasks = [CreateAccessTask(8, null, kNoGateway)] };

            await handler.CreateMissingImplTasksForTicket(ticket);

            Assert.Multiple(() =>
            {
                Assert.That(DeviceIds(handler.ActTicket.Tasks.Single()), Is.EqualTo(kInternalGatewayTasks));
                Assert.That(AlertRaised(api), Is.True);
            });
        }

        [Test]
        public async Task AccessTaskWithoutManagement_IsDecidedPerGatewayNotByTheGlobalExternalMode()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            SetExternalTicketSystem(api, kGlobalNodeId);
            api.SetValue(kManagementNodeId, DeviceSpecificSettingKeys.ImplementationModeForRules, ProvisioningRuleImplementationMode.Automatic);
            WfHandler handler = CreateHandler(api);
            WfTicket ticket = new() { Id = 5, Tasks = [CreateAccessTask(8, null, kNoGateway)] };

            await handler.CreateMissingImplTasksForTicket(ticket);

            Assert.Multiple(() =>
            {
                Assert.That(DeviceIds(handler.ActTicket.Tasks.Single()), Is.EqualTo(kInternalGatewayTasks), "the gateways of the automatic management");
                Assert.That(AlertRaised(api), Is.True, "the gateway of the external management is implemented by nobody");
            });
        }

        [Test]
        public async Task GroupTaskWithoutManagement_IsDecidedPerTargetNotByTheGlobalExternalMode()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            SetExternalTicketSystem(api, kGlobalNodeId);
            api.SetValue(kManagementNodeId, DeviceSpecificSettingKeys.ImplementationMode, ProvisioningImplementationMode.Automatic);
            WfHandler handler = CreateHandler(api);
            WfReqTask reqTask = CreateGroupTask(7, null);

            await InvokeAutoCreateImplTasks(handler, reqTask);

            Assert.That(ManagementIds(reqTask).Single(), Is.EqualTo(kManagementId));
        }

        private static List<string> CommentTexts(WfReqTask reqTask)
        {
            return [.. reqTask.Comments.Select(comment => comment.Comment.CommentText)];
        }

        /// <summary>
        /// A gateway whose new rules are implemented by hand and provisioned disabled gets the hint on the request task, once,
        /// also when the action runs again.
        /// </summary>
        [Test]
        public async Task AccessTask_ManualGatewayWithNewRulesDisabled_GetsTheHintOnce()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            api.SetValue(kGatewayNodeId, DeviceSpecificSettingKeys.ImplementationModeForNewRules, ProvisioningNewRuleImplementationMode.Manual);
            api.SetValue(kManagementNodeId, DeviceSpecificSettingKeys.ProvisionNewRulesDisabled, true);
            WfHandler handler = CreateHandler(api);
            WfReqTask reqTask = CreateAccessTask(8, kManagementId, kInternalGateways);

            await InvokeAutoCreateImplTasks(handler, reqTask);
            await InvokeAutoCreateImplTasks(handler, reqTask);

            Assert.Multiple(() =>
            {
                Assert.That(DeviceIds(reqTask), Does.Contain(kSecondGatewayId));
                Assert.That(CommentTexts(reqTask), Is.EqualTo(new List<string> { "Please create the new rule disabled on: gw-1" }));
            });
        }

        [Test]
        public async Task AccessTask_AutomaticGatewaysWithNewRulesDisabled_GetNoHint()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            api.SetValue(kGlobalNodeId, DeviceSpecificSettingKeys.ProvisionNewRulesDisabled, true);
            WfHandler handler = CreateHandler(api);
            WfReqTask reqTask = CreateAccessTask(8, kManagementId, kInternalGateways);

            await InvokeAutoCreateImplTasks(handler, reqTask);

            Assert.That(reqTask.Comments, Is.Empty, "the firewall write creates the rules disabled itself");
        }

        [Test]
        public async Task AccessTask_ManualGatewayWithoutNewRulesDisabled_GetsNoHint()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            api.SetValue(kGatewayNodeId, DeviceSpecificSettingKeys.ImplementationModeForRules, ProvisioningRuleImplementationMode.Manual);
            WfHandler handler = CreateHandler(api);
            WfReqTask reqTask = CreateAccessTask(8, kManagementId, kInternalGateways);

            await InvokeAutoCreateImplTasks(handler, reqTask);

            Assert.That(reqTask.Comments, Is.Empty);
        }

        [Test]
        public async Task RuleDeleteTask_ManualGatewayWithNewRulesDisabled_GetsNoHint()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            api.SetValue(kGatewayNodeId, DeviceSpecificSettingKeys.ImplementationModeForRules, ProvisioningRuleImplementationMode.Manual);
            api.SetValue(kGlobalNodeId, DeviceSpecificSettingKeys.ProvisionNewRulesDisabled, true);
            WfHandler handler = CreateHandler(api);
            WfReqTask reqTask = CreateRuleDeleteTask(kFirstGatewayId);

            await InvokeAutoCreateImplTasks(handler, reqTask);

            Assert.That(reqTask.Comments, Is.Empty, "only new rules are provisioned disabled");
        }

        /// <summary>An access task handed to an external ticket system gets the hint naming its management; an object task does not.</summary>
        [Test]
        public async Task AccessTaskHandedToExternalTicketSystemWithNewRulesDisabled_GetsTheHint()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            SetExternalTicketSystem(api, kExternalManagementNodeId);
            api.SetValue(kExternalManagementNodeId, DeviceSpecificSettingKeys.ProvisionNewRulesDisabled, true);
            WfHandler handler = CreateHandler(api);
            WfReqTask accessTask = CreateAccessTask(8, kExternalManagementId, kNoGateway);
            WfReqTask groupTask = CreateGroupTask(7, kExternalManagementId);

            await InvokeAutoCreateImplTasks(handler, accessTask);
            await InvokeAutoCreateImplTasks(handler, groupTask);

            Assert.Multiple(() =>
            {
                Assert.That(accessTask.ImplementationTasks, Is.Empty);
                Assert.That(CommentTexts(accessTask), Is.EqualTo(new List<string> { "Please create the new rule disabled on: cp2" }));
                Assert.That(groupTask.Comments, Is.Empty);
            });
        }

        [Test]
        public async Task AccessTaskHandedToExternalTicketSystemWithoutNewRulesDisabled_GetsNoHint()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            SetExternalTicketSystem(api, kExternalManagementNodeId);
            WfHandler handler = CreateHandler(api);
            WfReqTask accessTask = CreateAccessTask(8, kExternalManagementId, kNoGateway);

            await InvokeAutoCreateImplTasks(handler, accessTask);

            Assert.That(accessTask.Comments, Is.Empty);
        }

        /// <summary>
        /// A manual gateway gets the hint also when rules are not auto planned (the default), as a planner then creates its
        /// implementation task by hand and someone implements the rule by hand.
        /// </summary>
        [Test]
        public async Task AccessTask_ManualGatewayNotAutoPlannedWithNewRulesDisabled_GetsTheHint()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            api.SetValue(kGlobalNodeId, DeviceSpecificSettingKeys.AutoPlanImplementationForRules, false);
            api.SetValue(kGatewayNodeId, DeviceSpecificSettingKeys.ImplementationModeForNewRules, ProvisioningNewRuleImplementationMode.Manual);
            api.SetValue(kManagementNodeId, DeviceSpecificSettingKeys.ProvisionNewRulesDisabled, true);
            WfHandler handler = CreateHandler(api);
            WfReqTask reqTask = CreateAccessTask(8, kManagementId, kInternalGateways);

            await InvokeAutoCreateImplTasks(handler, reqTask);

            Assert.Multiple(() =>
            {
                Assert.That(reqTask.ImplementationTasks, Is.Empty, "rules are not auto planned");
                Assert.That(CommentTexts(reqTask), Is.EqualTo(new List<string> { "Please create the new rule disabled on: gw-1" }));
            });
        }

        /// <summary>
        /// An access task handed to an external ticket system names the gateways of its management for which new rules are
        /// provisioned disabled at gateway level, when the management itself does not provision them disabled.
        /// </summary>
        [Test]
        public async Task AccessTaskHandedToExternalTicketSystem_GatewayWithNewRulesDisabled_GetsTheHintNamingTheGateway()
        {
            const long kExternalGatewayNodeId = 11;
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            SetExternalTicketSystem(api, kExternalManagementNodeId);
            api.AddNode(kExternalGatewayNodeId, DeviceSpecificScopeType.Gateway, kExternalGatewayId.ToString(), kExternalManagementNodeId);
            api.SetValue(kExternalGatewayNodeId, DeviceSpecificSettingKeys.ProvisionNewRulesDisabled, true);
            WfHandler handler = CreateHandler(api);
            WfReqTask accessTask = CreateAccessTask(8, kExternalManagementId, kNoGateway);

            await InvokeAutoCreateImplTasks(handler, accessTask);

            Assert.Multiple(() =>
            {
                Assert.That(accessTask.ImplementationTasks, Is.Empty);
                Assert.That(CommentTexts(accessTask), Is.EqualTo(new List<string> { "Please create the new rule disabled on: gw-tufin" }));
            });
        }

        /// <summary>Only the selected gateway's effective setting determines the external handoff hint.</summary>
        [TestCase(true, false, kFirstGatewayId, null)]
        [TestCase(false, true, kSecondGatewayId, null)]
        [TestCase(false, true, kFirstGatewayId, "gw-1")]
        [TestCase(true, false, kSecondGatewayId, "gw-2")]
        [TestCase(true, true, kFirstGatewayId, "gw-1")]
        [TestCase(true, false, WfReqTaskBase.kAllDevicesId, "gw-2")]
        [TestCase(true, true, kExternalGatewayId, null)]
        public async Task ExternalTicketHint_RespectsGatewaySelectionAndOverrides(bool managementDisabled, bool firstDisabled,
            int selectedGateway, string? expectedTarget)
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            SetExternalTicketSystem(api, kManagementNodeId);
            api.SetValue(kManagementNodeId, DeviceSpecificSettingKeys.ProvisionNewRulesDisabled, managementDisabled);
            api.SetValue(kGatewayNodeId, DeviceSpecificSettingKeys.ProvisionNewRulesDisabled, firstDisabled);
            WfHandler handler = CreateHandler(api);
            WfReqTask task = CreateAccessTask(8, kManagementId, [selectedGateway]);

            await InvokeAutoCreateImplTasks(handler, task);
            await InvokeAutoCreateImplTasks(handler, task);

            List<string> expected = expectedTarget == null ? [] : [$"Please create the new rule disabled on: {expectedTarget}"];
            Assert.That(CommentTexts(task), Is.EqualTo(expected));
        }

        /// <summary>Without explicit targets the management-wide fallback still respects gateway opt-outs.</summary>
        [Test]
        public async Task ExternalTicketHint_NoSelectionNamesOnlyParticipatingGateways()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            SetExternalTicketSystem(api, kManagementNodeId);
            api.SetValue(kManagementNodeId, DeviceSpecificSettingKeys.ProvisionNewRulesDisabled, true);
            api.SetValue(kGatewayNodeId, DeviceSpecificSettingKeys.ProvisionNewRulesDisabled, false);
            WfHandler handler = CreateHandler(api);
            WfReqTask task = CreateAccessTask(8, kManagementId, kNoGateway);

            await InvokeAutoCreateImplTasks(handler, task);

            Assert.That(CommentTexts(task), Is.EqualTo(new List<string> { "Please create the new rule disabled on: gw-2" }));
        }

        [Test]
        public async Task RuleDeleteTask_GatewayWithManualRuleMode_GetsNoTask()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            api.SetValue(kGatewayNodeId, DeviceSpecificSettingKeys.ImplementationModeForRules, ProvisioningRuleImplementationMode.Manual);
            WfHandler handler = CreateHandler(api);
            WfReqTask manualTask = CreateRuleDeleteTask(kFirstGatewayId);
            WfReqTask automaticTask = CreateRuleDeleteTask(kSecondGatewayId);

            await InvokeAutoCreateImplTasks(handler, manualTask);
            await InvokeAutoCreateImplTasks(handler, automaticTask);

            Assert.Multiple(() =>
            {
                Assert.That(manualTask.ImplementationTasks, Is.Empty);
                Assert.That(automaticTask.ImplementationTasks, Has.Count.EqualTo(1));
            });
        }

        [Test]
        public async Task AccessTask_GatewayWithManualNewRuleMode_GetsNoTask()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            api.SetValue(kGatewayNodeId, DeviceSpecificSettingKeys.ImplementationModeForNewRules, ProvisioningNewRuleImplementationMode.Manual);
            WfHandler handler = CreateHandler(api);
            WfReqTask reqTask = CreateAccessTask(8, kManagementId, kInternalGateways);

            await InvokeAutoCreateImplTasks(handler, reqTask);

            Assert.That(DeviceIds(reqTask), Is.EqualTo(kSecondGatewayTask));
        }

        [Test]
        public async Task RuleDeleteTask_ManualNewRuleModeOfTheDeviceType_DoesNotApply()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            api.SetValue(kDeviceTypeNodeId, DeviceSpecificSettingKeys.ImplementationModeForNewRules, ProvisioningNewRuleImplementationMode.Manual);
            WfHandler handler = CreateHandler(api);
            WfReqTask deleteTask = CreateRuleDeleteTask(kFirstGatewayId);
            WfReqTask accessTask = CreateAccessTask(8, kManagementId, kInternalGateways);

            await InvokeAutoCreateImplTasks(handler, deleteTask);
            await InvokeAutoCreateImplTasks(handler, accessTask);

            Assert.Multiple(() =>
            {
                Assert.That(deleteTask.ImplementationTasks, Has.Count.EqualTo(1));
                Assert.That(accessTask.ImplementationTasks, Is.Empty);
            });
        }

        [Test]
        public async Task AccessTask_AutomaticNewRuleModeOverridesManualRuleMode()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            api.SetValue(kDeviceTypeNodeId, DeviceSpecificSettingKeys.ImplementationModeForRules, ProvisioningRuleImplementationMode.Manual);
            api.SetValue(kDeviceTypeNodeId, DeviceSpecificSettingKeys.ImplementationModeForNewRules, ProvisioningNewRuleImplementationMode.Automatic);
            WfHandler handler = CreateHandler(api);
            WfReqTask accessTask = CreateAccessTask(8, kManagementId, kInternalGateways);
            WfReqTask deleteTask = CreateRuleDeleteTask(kFirstGatewayId);

            await InvokeAutoCreateImplTasks(handler, accessTask);
            await InvokeAutoCreateImplTasks(handler, deleteTask);

            Assert.Multiple(() =>
            {
                Assert.That(DeviceIds(accessTask), Is.EqualTo(kInternalGatewayTasks));
                Assert.That(deleteTask.ImplementationTasks, Is.Empty);
            });
        }

        [Test]
        public async Task AccessTask_NoGatewayFoundWithManualGlobalRuleMode_CreatesNoFallback()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            api.SetValue(kGlobalNodeId, DeviceSpecificSettingKeys.ImplementationModeForRules, ProvisioningRuleImplementationMode.Manual);
            api.SetValue(kManagementNodeId, DeviceSpecificSettingKeys.ImplementationModeForRules, ProvisioningRuleImplementationMode.Automatic);
            WfHandler handler = CreateHandler(api);
            handler.PathAnalyzerOverride = new FixedPathAnalyzer(kNoGateway);
            WfReqTask reqTask = CreateAccessTask(8, kManagementId, kNoGateway);

            await InvokeAutoCreateImplTasks(handler, reqTask);

            Assert.That(reqTask.ImplementationTasks, Is.Empty);
        }

        [Test]
        public async Task RequestTaskScope_CreatesTasksOnlyForThatRequestTask()
        {
            WfHandler handler = CreateHandler(CreateApi());
            WfReqTask approvedTask = CreateAccessTask(8, kManagementId, kFirstGateway);
            approvedTask.StateId = kApprovedStateId;
            WfReqTask otherTask = CreateAccessTask(9, kManagementId, kFirstGateway);
            WfTicket ticket = new() { Id = 5, Tasks = [approvedTask, otherTask] };
            ActionHandler actionHandler = new(CreateApi(), handler);
            handler.SetTicketEnv(ticket);

            await actionHandler.CreateImplTasks(new WfStateAction { Name = "create" }, approvedTask, WfObjectScopes.RequestTask);

            Assert.Multiple(() =>
            {
                Assert.That(DeviceIds(handler.ActTicket.Tasks.Single(task => task.Id == approvedTask.Id)), Is.EqualTo(kFirstGatewayTask));
                Assert.That(handler.ActTicket.Tasks.Single(task => task.Id == otherTask.Id).ImplementationTasks, Is.Empty);
            });
        }

        [Test]
        public async Task RequestTaskScope_BundleWaitsUntilEveryMemberReachedTheState()
        {
            WfHandler handler = CreateHandler(CreateApi(), considerBundling: true);
            WfReqTask firstMember = CreateGroupTask(7, kManagementId, kBundleId);
            WfReqTask secondMember = CreateGroupTask(8, kManagementId, kBundleId);
            WfTicket ticket = new() { Id = 5, Tasks = [firstMember, secondMember] };
            firstMember.StateId = kApprovedStateId;

            int createdWhileWaiting = await handler.CreateMissingImplTasksForTicket(ticket, firstMember);
            secondMember.StateId = kApprovedStateId;
            int createdForBundle = await handler.CreateMissingImplTasksForTicket(handler.ActTicket, secondMember);

            Assert.Multiple(() =>
            {
                Assert.That(createdWhileWaiting, Is.Zero);
                Assert.That(createdForBundle, Is.EqualTo(1), "one merged implementation task for the bundle");
            });
        }

        [TestCase(ProvisioningImplementationMode.Undefined, ProvisioningImplementationMode.Automatic)]
        [TestCase(ProvisioningImplementationMode.Automatic, ProvisioningImplementationMode.Automatic)]
        [TestCase(ProvisioningImplementationMode.Manual, ProvisioningImplementationMode.Manual)]
        [TestCase(ProvisioningImplementationMode.RerouteToExternalTicketSystem, ProvisioningImplementationMode.RerouteToExternalTicketSystem)]
        public void GetImplementationMode_ObjectsUseImplementationMode(ProvisioningImplementationMode objectMode, ProvisioningImplementationMode expected)
        {
            GlobalDeviceSpecificSettings settings = new()
            {
                ImplementationMode = objectMode,
                ImplementationModeForRules = ProvisioningRuleImplementationMode.Manual
            };

            Assert.That(settings.GetImplementationMode(false), Is.EqualTo(expected));
        }

        [TestCase(ProvisioningRuleImplementationMode.Undefined, ProvisioningImplementationMode.Automatic)]
        [TestCase(ProvisioningRuleImplementationMode.Automatic, ProvisioningImplementationMode.Automatic)]
        [TestCase(ProvisioningRuleImplementationMode.Manual, ProvisioningImplementationMode.Manual)]
        [TestCase(ProvisioningRuleImplementationMode.RerouteToExternalTicketSystem, ProvisioningImplementationMode.RerouteToExternalTicketSystem)]
        public void GetImplementationMode_RulesUseOnlyTheRuleSetting(ProvisioningRuleImplementationMode ruleMode, ProvisioningImplementationMode expected)
        {
            GlobalDeviceSpecificSettings settings = new()
            {
                ImplementationMode = ProvisioningImplementationMode.Manual,
                ImplementationModeForRules = ruleMode
            };

            Assert.Multiple(() =>
            {
                Assert.That(settings.GetImplementationMode(true), Is.EqualTo(expected));
                Assert.That(settings.UsesExternalTicketSystem(true), Is.EqualTo(expected == ProvisioningImplementationMode.RerouteToExternalTicketSystem));
            });
        }

        [TestCase(ProvisioningRuleImplementationMode.Automatic, ProvisioningNewRuleImplementationMode.Undefined, ProvisioningImplementationMode.Automatic)]
        [TestCase(ProvisioningRuleImplementationMode.Manual, ProvisioningNewRuleImplementationMode.Undefined, ProvisioningImplementationMode.Manual)]
        [TestCase(ProvisioningRuleImplementationMode.Undefined, ProvisioningNewRuleImplementationMode.Undefined, ProvisioningImplementationMode.Automatic)]
        [TestCase(ProvisioningRuleImplementationMode.Automatic, ProvisioningNewRuleImplementationMode.Manual, ProvisioningImplementationMode.Manual)]
        [TestCase(ProvisioningRuleImplementationMode.Manual, ProvisioningNewRuleImplementationMode.Automatic, ProvisioningImplementationMode.Automatic)]
        [TestCase(ProvisioningRuleImplementationMode.RerouteToExternalTicketSystem, ProvisioningNewRuleImplementationMode.Automatic, ProvisioningImplementationMode.RerouteToExternalTicketSystem)]
        [TestCase(ProvisioningRuleImplementationMode.RerouteToExternalTicketSystem, ProvisioningNewRuleImplementationMode.Manual, ProvisioningImplementationMode.RerouteToExternalTicketSystem)]
        public void GetRuleImplementationMode_NewRulesFollowTheirOwnSettingUnlessHandedToAnExternalSystem(ProvisioningRuleImplementationMode ruleMode,
            ProvisioningNewRuleImplementationMode newRuleMode, ProvisioningImplementationMode expectedForNewRules)
        {
            GlobalDeviceSpecificSettings settings = new()
            {
                ImplementationModeForRules = ruleMode,
                ImplementationModeForNewRules = newRuleMode
            };

            Assert.Multiple(() =>
            {
                Assert.That(settings.GetRuleImplementationMode(true), Is.EqualTo(expectedForNewRules));
                Assert.That(settings.GetRuleImplementationMode(false), Is.EqualTo(settings.GetImplementationMode(true)));
            });
        }

        [TestCase(nameof(WfTaskType.access), true)]
        [TestCase(nameof(WfTaskType.rule_modify), false)]
        [TestCase(nameof(WfTaskType.rule_delete), false)]
        [TestCase(nameof(WfTaskType.group_create), false)]
        public void IsNewRuleTaskType_OnlyAccessTasksOrderNewRules(string taskType, bool expected)
        {
            Assert.That(WfHandler.IsNewRuleTaskType(taskType), Is.EqualTo(expected));
        }
    }
}
