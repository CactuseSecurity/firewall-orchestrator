using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Data;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Modelling;
using FWO.Data.RulePositioning.CheckPoint;
using FWO.Data.Workflow;
using FWO.ExternalSystems.FirewallWrite;
using FWO.Services.Workflow;
using NUnit.Framework;
using System.Reflection;
using System.Text.Json;

namespace FWO.Test
{
    /// <summary>
    /// Tests how the workflow handler builds the provisioning work list of a ticket from the implementation modes in
    /// effect: per management, with alerts for tasks nobody implements, without provisioning when the settings cannot
    /// be resolved, and limited to the scope of the action.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class WfHandlerProvisioningTest
    {
        private const long kGlobalNodeId = 1;
        private const long kDeviceTypeNodeId = 2;
        private const long kAutomaticManagementNodeId = 3;
        private const long kExternalManagementNodeId = 4;
        private const long kManualManagementNodeId = 5;
        private const long kManualGatewayNodeId = 6;
        private const int kManualGatewayId = 1;
        private const int kAutomaticGatewayId = 2;
        private const int kOtherVendorGatewayId = 3;
        private const int kOtherVendorDeviceTypeId = 99;
        private const int kDeviceTypeId = 9;
        private const int kAutomaticManagementId = 20;
        private const int kExternalManagementId = 30;
        private const int kManualManagementId = 40;
        private const int kSubManagementId = 21;
        private const long kSubManagementNodeId = 7;
        private const int kManagementOfUnknownHierarchyId = 77;
        private const long kTicketId = 5;
        private const int kOpenStateId = 210;
        private const int kEndStateId = 249;
        private const string kBundleId = "bundle-1";

        private static readonly List<ProvisioningWay> kWriteExternalThenWait = [ProvisioningWay.FirewallWrite, ProvisioningWay.ExternalTicketSystem, ProvisioningWay.WaitForPerson];
        private static readonly List<long> kBundleReqTaskIds = [1, 2];
        private static readonly List<long> kSecondReqTaskId = [2];
        private static readonly List<long?> kAutomaticGatewayImplTask = [kAutomaticGatewayId * 100];
        private static readonly CheckPointRulePosition kPosition =
            new("layer-uid", CheckPointPositionAnchorKind.Bottom, null, ProvisioningPositioningAlgorithm.DefaultEndOfRulebase);

        private static InMemoryDeviceSpecificSettingsApiConnection CreateApi()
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

        private static WfHandler CreateHandler(InMemoryDeviceSpecificSettingsApiConnection api, bool considerBundling = false)
        {
            WfHandler handler = new(new SimulatedUserConfig { ReqConsiderBundling = considerBundling }, api, WorkflowPhases.request, null);
            FieldInfo field = typeof(WfHandler).GetField("stateMatrixDict", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingFieldException(nameof(WfHandler), "stateMatrixDict");
            StateMatrixDict matrices = (StateMatrixDict)field.GetValue(handler)!;
            matrices.Matrices[WfTaskType.group_create.ToString()] = new StateMatrix { ImplementationLowestEndState = kEndStateId };
            return handler;
        }

        private static WfReqTask ReqTask(long id, int taskNumber, int managementId, string bundleId = "", int stateId = kOpenStateId)
        {
            WfReqTask reqTask = new()
            {
                Id = id,
                TicketId = kTicketId,
                TaskNumber = taskNumber,
                TaskType = WfTaskType.group_create.ToString(),
                ManagementId = managementId,
                StateId = stateId
            };
            if (bundleId.Length > 0)
            {
                Dictionary<string, string> addInfo = new() { { AdditionalInfoKeys.FlowBundleId, bundleId } };
                reqTask.AdditionalInfo = JsonSerializer.Serialize(addInfo);
            }
            reqTask.ImplementationTasks.Add(new WfImplTask
            {
                Id = id * 10,
                ReqTaskId = id,
                TaskNumber = 1,
                TaskType = reqTask.TaskType,
                ManagementId = managementId,
                StateId = kOpenStateId
            });
            return reqTask;
        }

        /// <summary>
        /// A handler knowing three gateways of the automatic management: one with the implementation mode Manual for
        /// rules, one inheriting Automatic, and one whose management has a device type rules are not written to.
        /// </summary>
        private static WfHandler CreateRuleHandler(InMemoryDeviceSpecificSettingsApiConnection api)
        {
            api.AddNode(kManualGatewayNodeId, DeviceSpecificScopeType.Gateway, kManualGatewayId.ToString(), kAutomaticManagementNodeId);
            api.SetValue(kManualGatewayNodeId, DeviceSpecificSettingKeys.ImplementationModeForRules, ProvisioningRuleImplementationMode.Manual);
            WfHandler handler = CreateHandler(api);
            FieldInfo field = typeof(WfHandler).GetField("stateMatrixDict", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingFieldException(nameof(WfHandler), "stateMatrixDict");
            ((StateMatrixDict)field.GetValue(handler)!).Matrices[WfTaskType.access.ToString()] = new StateMatrix { ImplementationLowestEndState = kEndStateId };
            Management checkPoint = new() { Id = kAutomaticManagementId, Name = "cp1", DeviceType = new DeviceType { Id = kDeviceTypeId, Name = "Check Point", Version = "R8x" } };
            Management otherVendor = new() { Id = kAutomaticManagementId, Name = "cp1", DeviceType = new DeviceType { Id = kOtherVendorDeviceTypeId, Name = "Other" } };
            handler.Devices =
            [
                new Device { Id = kManualGatewayId, Name = "gw-manual", Management = checkPoint },
                new Device { Id = kAutomaticGatewayId, Name = "gw-automatic", Management = checkPoint },
                new Device { Id = kOtherVendorGatewayId, Name = "gw-other", Management = otherVendor }
            ];
            return handler;
        }

        private static WfReqTask AccessTask(params int[] gatewayIds)
        {
            WfReqTask reqTask = new()
            {
                Id = 7,
                TicketId = kTicketId,
                TaskNumber = 1,
                TaskType = WfTaskType.access.ToString(),
                ManagementId = kAutomaticManagementId,
                StateId = kOpenStateId
            };
            foreach (int gatewayId in gatewayIds)
            {
                reqTask.ImplementationTasks.Add(new WfImplTask
                {
                    Id = gatewayId * 100,
                    ReqTaskId = reqTask.Id,
                    TaskNumber = reqTask.ImplementationTasks.Count + 1,
                    TaskType = reqTask.TaskType,
                    ManagementId = kAutomaticManagementId,
                    DeviceId = gatewayId,
                    StateId = kOpenStateId,
                    RulePosition = kPosition
                });
            }
            return reqTask;
        }

        private static WfTicket Ticket(params WfReqTask[] reqTasks)
        {
            return new WfTicket { Id = kTicketId, Tasks = reqTasks.ToList() };
        }

        /// <summary>The entries the work list writes to the firewall, without those a person implements.</summary>
        private static List<ProvisioningWorkItem> WrittenEntries(ProvisioningWorkList workList)
        {
            return [.. workList.Items.Where(item => item.Way == ProvisioningWay.FirewallWrite)];
        }

        private static List<string> AlertDescriptions(InMemoryDeviceSpecificSettingsApiConnection api)
        {
            return [.. api.Calls.Where(call => call.Query == MonitorQueries.addAlert)
                .Select(call => call.Variables?.GetType().GetProperty("description")?.GetValue(call.Variables) as string ?? "")];
        }

        [Test]
        public async Task BuildProvisioningWorkList_TakesTheModeOfEachManagement()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            WfHandler handler = CreateHandler(api);
            WfTicket ticket = Ticket(ReqTask(1, 1, kAutomaticManagementId), ReqTask(2, 2, kExternalManagementId), ReqTask(3, 3, kManualManagementId));

            ProvisioningWorkList workList = await handler.BuildProvisioningWorkList(ticket);

            Assert.Multiple(() =>
            {
                Assert.That(workList.Items.Select(item => item.Way), Is.EqualTo(kWriteExternalThenWait));
                Assert.That(workList.Items[2].ImplTask?.Id, Is.EqualTo(30));
                Assert.That(workList.Items[0].ImplTask?.Id, Is.EqualTo(10));
                Assert.That(workList.Items[1].ExternalTicketSystem, Is.EqualTo(ExternalTicketSystemKind.TufinSecureChange));
                Assert.That(AlertDescriptions(api), Is.Empty);
            });
        }

        [Test]
        public async Task BuildProvisioningWorkList_FollowsAChangedMode()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            WfHandler handler = CreateHandler(api);
            WfTicket ticket = Ticket(ReqTask(1, 1, kAutomaticManagementId));
            await handler.BuildProvisioningWorkList(ticket);
            api.SetValue(kAutomaticManagementNodeId, DeviceSpecificSettingKeys.ImplementationMode, ProvisioningImplementationMode.Manual);

            ProvisioningWorkList workList = await handler.BuildProvisioningWorkList(ticket);

            Assert.That(workList.Items.Single().Way, Is.EqualTo(ProvisioningWay.WaitForPerson));
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task BuildProvisioningWorkList_IgnoredManagementIsNotRerouted(bool isRuleTask)
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            api.SetValue(kExternalManagementNodeId, DeviceSpecificSettingKeys.ImplementationModeForRules,
                ProvisioningRuleImplementationMode.RerouteToExternalTicketSystem);
            api.SetValue(kExternalManagementNodeId, DeviceSpecificSettingKeys.IgnoreInWorkflows, true);
            WfHandler handler = CreateRuleHandler(api);
            WfReqTask reqTask = ReqTask(1, 1, kExternalManagementId);
            reqTask.TaskType = isRuleTask ? nameof(WfTaskType.access) : nameof(WfTaskType.group_create);
            reqTask.ImplementationTasks.Clear();
            WfTicket ticket = Ticket(reqTask);

            ProvisioningWorkList ignored = await handler.BuildProvisioningWorkList(ticket);
            api.SetValue(kExternalManagementNodeId, DeviceSpecificSettingKeys.IgnoreInWorkflows, false);
            ProvisioningWorkList allowed = await handler.BuildProvisioningWorkList(ticket);

            Assert.Multiple(() =>
            {
                Assert.That(ignored.Items, Is.Empty);
                Assert.That(ignored.Gaps, Is.Empty);
                Assert.That(allowed.Items.Single().Way, Is.EqualTo(ProvisioningWay.ExternalTicketSystem));
            });
        }

        [Test]
        public async Task BuildProvisioningWorkList_IgnoredManagementKeepsExistingImplementationTasks()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            api.SetValue(kAutomaticManagementNodeId, DeviceSpecificSettingKeys.IgnoreInWorkflows, true);
            WfHandler handler = CreateHandler(api);
            WfReqTask reqTask = ReqTask(1, 1, kAutomaticManagementId);

            ProvisioningWorkList result = await handler.BuildProvisioningWorkList(Ticket(reqTask));

            Assert.That(result.Items.Single().Way, Is.EqualTo(ProvisioningWay.FirewallWrite));
        }

        [Test]
        public async Task BuildProvisioningWorkList_ImplementationTaskOnAnExternalTarget_RaisesAnAlert()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            WfHandler handler = CreateHandler(api);
            WfReqTask reqTask = ReqTask(1, 1, kAutomaticManagementId);
            reqTask.ImplementationTasks[0].ManagementId = kExternalManagementId;

            ProvisioningWorkList workList = await handler.BuildProvisioningWorkList(Ticket(reqTask));

            List<string> descriptions = AlertDescriptions(api);
            Assert.Multiple(() =>
            {
                Assert.That(WrittenEntries(workList), Is.Empty);
                Assert.That(descriptions, Has.Count.EqualTo(1));
                Assert.That(descriptions[0], Does.Contain($"Ticket {kTicketId}, request task 1, implementation task 10: not provisioned"));
            });
        }

        /// <summary>
        /// The provisioning decides with the managements it loads itself: a target whose hierarchy it does not know counts
        /// as outside the request management, so it is not written but reported.
        /// </summary>
        [Test]
        public async Task BuildProvisioningWorkList_TargetOfUnknownHierarchy_IsNotWrittenButReported()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            WfHandler handler = CreateHandler(api);
            WfReqTask reqTask = ReqTask(1, 1, kAutomaticManagementId);
            reqTask.ImplementationTasks[0].ManagementId = kManagementOfUnknownHierarchyId;

            ProvisioningWorkList workList = await handler.BuildProvisioningWorkList(Ticket(reqTask));

            Assert.Multiple(() =>
            {
                Assert.That(WrittenEntries(workList), Is.Empty);
                Assert.That(workList.Items.Single().Way, Is.EqualTo(ProvisioningWay.WaitForPerson));
                Assert.That(AlertDescriptions(api), Has.Some.Contains($"management {kManagementOfUnknownHierarchyId} lies outside management {kAutomaticManagementId}"));
            });
        }

        /// <summary>
        /// An object task of a sub-management whose objects are created on its super-management stays within the
        /// request management and is written.
        /// </summary>
        [Test]
        public async Task BuildProvisioningWorkList_TargetOnSuperManagementOfRequestManagement_IsWritten()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            api.Managements.Add(new Management
            {
                Id = kSubManagementId,
                Name = "cp1-domain",
                SuperManagerId = kAutomaticManagementId,
                DeviceType = api.Managements[0].DeviceType
            });
            api.AddNode(kSubManagementNodeId, DeviceSpecificScopeType.Management, kSubManagementId.ToString(), kDeviceTypeNodeId);
            WfHandler handler = CreateHandler(api);
            WfReqTask reqTask = ReqTask(1, 1, kSubManagementId);
            reqTask.ImplementationTasks[0].ManagementId = kAutomaticManagementId;

            ProvisioningWorkList workList = await handler.BuildProvisioningWorkList(Ticket(reqTask));

            Assert.Multiple(() =>
            {
                Assert.That(WrittenEntries(workList).Single().ImplTask?.Id, Is.EqualTo(10));
                Assert.That(workList.Gaps, Is.Empty);
            });
        }

        [Test]
        public async Task BuildProvisioningWorkList_ManagementsCannotBeLoaded_ProvisionsNothing()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            api.FailingQuery = DeviceQueries.getManagementHierarchy;
            WfHandler handler = CreateHandler(api);

            InvalidOperationException? exception = await Assert.ThrowsAsync<InvalidOperationException>(
                () => handler.BuildProvisioningWorkList(Ticket(ReqTask(1, 1, kAutomaticManagementId))));

            Assert.That(exception?.Message, Is.EqualTo($"The managements could not be loaded; nothing of ticket {kTicketId} is provisioned."));
        }

        [Test]
        public async Task BuildProvisioningWorkList_RuleTasks_TakeTheModeOfTheirGateway()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            WfHandler handler = CreateRuleHandler(api);

            ProvisioningWorkList workList = await handler.BuildProvisioningWorkList(Ticket(AccessTask(kManualGatewayId, kAutomaticGatewayId)));

            Assert.Multiple(() =>
            {
                Assert.That(WrittenEntries(workList).Select(item => item.ImplTask?.Id), Is.EqualTo(kAutomaticGatewayImplTask));
                Assert.That(workList.Gaps, Is.Empty);
            });
        }

        [Test]
        public async Task BuildProvisioningWorkList_RuleTaskOfAnotherVendor_RaisesAnAlert()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            WfHandler handler = CreateRuleHandler(api);

            ProvisioningWorkList workList = await handler.BuildProvisioningWorkList(Ticket(AccessTask(kOtherVendorGatewayId)));

            Assert.Multiple(() =>
            {
                Assert.That(WrittenEntries(workList), Is.Empty);
                Assert.That(AlertDescriptions(api), Has.Some.Contains("rules are not written to the vendor of gateway 3"));
            });
        }

        /// <summary>A rule_delete task on the automatic gateway deleting the rule "r1".</summary>
        private static WfReqTask RuleDeleteTask(WfHandler handler)
        {
            FieldInfo field = typeof(WfHandler).GetField("stateMatrixDict", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingFieldException(nameof(WfHandler), "stateMatrixDict");
            ((StateMatrixDict)field.GetValue(handler)!).Matrices[WfTaskType.rule_delete.ToString()] = new StateMatrix { ImplementationLowestEndState = kEndStateId };
            WfReqTask reqTask = AccessTask(kAutomaticGatewayId);
            reqTask.TaskType = WfTaskType.rule_delete.ToString();
            WfImplTask implTask = reqTask.ImplementationTasks[0];
            implTask.TaskType = reqTask.TaskType;
            implTask.RulePosition = null;
            implTask.ImplElements.Add(new WfImplElement { Field = ElemFieldType.rule.ToString(), RuleUid = "r1" });
            return reqTask;
        }

        private static Rule EnforcedRule(params int[] gatewayIds) => new()
        {
            Uid = "r1",
            EnforcingGateways = [.. gatewayIds.Select(id => new DeviceWrapper { Content = new Device { Id = id, Name = $"gw-{id}" } })]
        };

        [Test]
        public async Task BuildProvisioningWorkList_ExistingRuleAlsoOnAManualGateway_IsLeftToAPerson()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            WfHandler handler = CreateRuleHandler(api);
            WfReqTask onAutomaticOnly = RuleDeleteTask(handler);
            api.EnforcingRules.Add(EnforcedRule(kAutomaticGatewayId));
            ProvisioningWorkList written = await handler.BuildProvisioningWorkList(Ticket(onAutomaticOnly));
            api.EnforcingRules.Clear();
            api.EnforcingRules.Add(EnforcedRule(kAutomaticGatewayId, kManualGatewayId));

            ProvisioningWorkList leftToAPerson = await handler.BuildProvisioningWorkList(Ticket(RuleDeleteTask(handler)));

            Assert.Multiple(() =>
            {
                Assert.That(written.Items.Select(item => item.ImplTask?.Id), Is.EqualTo(kAutomaticGatewayImplTask));
                Assert.That(WrittenEntries(leftToAPerson), Is.Empty);
                Assert.That(AlertDescriptions(api), Has.Some.Contains($"the rule also takes effect on gateway {kManualGatewayId}, which is set to manual"));
            });
        }

        private const int kSecondAutomaticGatewayId = 4;

        /// <summary>
        /// A new rule on two automatic gateways of the same layer, the task on the first gateway finished; the api returns
        /// the given finished writes of the ticket.
        /// </summary>
        private static (WfHandler Handler, WfTicket Ticket) SharedRuleWithFinishedFirstTask(InMemoryDeviceSpecificSettingsApiConnection api)
        {
            WfHandler handler = CreateRuleHandler(api);
            handler.Devices.Add(new Device { Id = kSecondAutomaticGatewayId, Name = "gw-automatic-2", Management = handler.Devices[1].Management });
            WfReqTask reqTask = AccessTask(kAutomaticGatewayId, kSecondAutomaticGatewayId);
            reqTask.ImplementationTasks[0].StateId = kEndStateId;
            return (handler, Ticket(reqTask));
        }

        private static ExternalRequest SharedRuleWrite(string state, string extQueryVariables = "{\"ManagementId\":[20],\"CoveredTasks\":[2]}") => new()
        {
            Id = 1,
            TicketId = kTicketId,
            ImplTaskId = kAutomaticGatewayId * 100,
            ExtRequestState = state,
            ExtQueryVariables = extQueryVariables
        };

        [Test]
        public async Task BuildProvisioningWorkList_TaskThatWroteASharedRule_IsTheWriterOfTheOthers()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            api.SharedRuleWrites.Add(SharedRuleWrite(ExtStates.ExtReqAcknowledged.ToString()));
            (WfHandler handler, WfTicket ticket) = SharedRuleWithFinishedFirstTask(api);

            ProvisioningWorkList workList = await handler.BuildProvisioningWorkList(ticket);

            Assert.That(workList.Items.Select(item => item.Rule?.WriterTaskNumber), Is.All.EqualTo(1));
        }

        [TestCase(nameof(ExtStates.ExtReqDiscarded), "{\"CoveredTasks\":[2]}")]
        [TestCase(nameof(ExtStates.ExtReqAckRejected), "{\"CoveredTasks\":[2]}")]
        [TestCase(nameof(ExtStates.ExtReqAcknowledged), "{\"CoveredTasks\":[]}")]
        public async Task BuildProvisioningWorkList_FinishedTaskWithoutWrittenSharedRule_DropsOut(string state, string extQueryVariables)
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            api.SharedRuleWrites.Add(SharedRuleWrite(state, extQueryVariables));
            (WfHandler handler, WfTicket ticket) = SharedRuleWithFinishedFirstTask(api);

            ProvisioningWorkList workList = await handler.BuildProvisioningWorkList(ticket);

            Assert.That(workList.Items.Select(item => item.Rule), Is.All.Null, "the open task writes its rule alone");
        }

        [Test]
        public async Task BuildProvisioningWorkList_WritesOfTheTicketCannotBeLoaded_ProvisionsNothing()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            api.FailingQuery = ExtRequestQueries.getSharedRuleWritesOfTicket;
            (WfHandler handler, WfTicket ticket) = SharedRuleWithFinishedFirstTask(api);

            await Assert.ThrowsAsync<InvalidOperationException>(() => handler.BuildProvisioningWorkList(ticket));
        }

        [Test]
        public async Task BuildProvisioningWorkList_NoFinishedNewRule_LoadsNoWrites()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            WfHandler handler = CreateRuleHandler(api);

            await handler.BuildProvisioningWorkList(Ticket(AccessTask(kAutomaticGatewayId)));

            Assert.That(api.Calls.Select(call => call.Query), Has.None.EqualTo(ExtRequestQueries.getSharedRuleWritesOfTicket));
        }

        [Test]
        public async Task BuildProvisioningWorkList_GatewaysOfTheRulesCannotBeLoaded_ProvisionsNothing()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            api.FailingQuery = RuleQueries.getRuleEnforcingGateways;
            WfHandler handler = CreateRuleHandler(api);

            await Assert.ThrowsAsync<InvalidOperationException>(() => handler.BuildProvisioningWorkList(Ticket(RuleDeleteTask(handler))));
        }

        [Test]
        public async Task BuildProvisioningWorkList_SettingsCannotBeResolved_ProvisionsNothing()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            api.FailingQuery = DeviceSpecificSettingsQueries.getNodesByNaturalKeys;
            WfHandler handler = CreateHandler(api);

            await Assert.ThrowsAsync<InvalidOperationException>(() => handler.BuildProvisioningWorkList(Ticket(ReqTask(1, 1, kExternalManagementId))));
        }

        [Test]
        public async Task BuildProvisioningWorkList_RequestTaskScope_OnlyThisTask()
        {
            WfHandler handler = CreateHandler(CreateApi());
            WfReqTask scopeTask = ReqTask(2, 2, kAutomaticManagementId);
            WfTicket ticket = Ticket(ReqTask(1, 1, kAutomaticManagementId), scopeTask);

            ProvisioningWorkList workList = await handler.BuildProvisioningWorkList(ticket, scopeTask);

            Assert.That(workList.Items.Select(item => item.ReqTask.Id), Is.EqualTo(kSecondReqTaskId));
        }

        [Test]
        public async Task BuildProvisioningWorkList_RequestTaskScope_TakesTheWholeBundle()
        {
            WfHandler handler = CreateHandler(CreateApi(), true);
            WfReqTask scopeTask = ReqTask(2, 2, kAutomaticManagementId, kBundleId);
            WfTicket ticket = Ticket(ReqTask(1, 1, kAutomaticManagementId, kBundleId), scopeTask, ReqTask(3, 3, kAutomaticManagementId));

            ProvisioningWorkList workList = await handler.BuildProvisioningWorkList(ticket, scopeTask);

            Assert.That(workList.Items.Select(item => item.ReqTask.Id), Is.EqualTo(kBundleReqTaskIds));
        }

        [Test]
        public async Task BuildProvisioningWorkList_RequestTaskScope_WaitsForTheBundle()
        {
            WfHandler handler = CreateHandler(CreateApi(), true);
            WfReqTask scopeTask = ReqTask(2, 2, kAutomaticManagementId, kBundleId);
            WfTicket ticket = Ticket(ReqTask(1, 1, kAutomaticManagementId, kBundleId, kOpenStateId - 1), scopeTask);

            ProvisioningWorkList workList = await handler.BuildProvisioningWorkList(ticket, scopeTask);

            Assert.That(workList.Items, Is.Empty);
        }

        private const int kOwnerId = 77;
        private const int kConnectionId = 300;
        private const int kInterfaceId = 301;
        private const int kUserAreaId = 5;
        private const int kSuperManagerId = 10;
        private const string kUserAreaName = "NA_Users";
        private static readonly List<string> kAccessRoles = ["a_testUser", "AR_Sales"];
        private static readonly List<string> kRequestedAccessRole = ["a_testUser"];

        /// <summary>
        /// A handler for a Check Point gateway writing rules, whose settings name one placeholder area for users, allowed
        /// in the source; the api knows that area, the connection of the owner with the given extra configurations, and
        /// the access roles imported from the management of the gateway.
        /// </summary>
        private static (WfHandler Handler, InMemoryDeviceSpecificSettingsApiConnection Api) CreatePlaceholderHandler(params ModellingExtraConfig[] extraConfigs)
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            api.NetworkAreas.Add(new ModellingNetworkArea { Id = kUserAreaId, IdString = kUserAreaName, Name = "Users" });
            api.Connections.Add(new ModellingConnection { Id = kConnectionId, AppId = kOwnerId, ExtraConfigs = extraConfigs.ToList() });
            foreach (string accessRole in kAccessRoles)
            {
                api.ImportedObjects.Add((kAutomaticManagementId, ImportedObject(accessRole, ObjectType.AccessRole)));
            }
            WfHandler handler = CreateRuleHandler(api);
            handler.userConfig.ModSpecUserAreas = $"[{{\"area_id\":{kUserAreaId},\"use_in_src\":true,\"use_in_dst\":false}}]";
            return (handler, api);
        }

        private static NetworkObject ImportedObject(string name, string type) => new() { Name = name, Type = new NetworkObjectType { Name = type } };

        /// <summary>
        /// An access request task of the owner for the connection, whose rule has the user placeholder in its source, with
        /// the extra configurations the connection has in the api saved as requested; none saved if requested is false.
        /// </summary>
        private static WfReqTask PlaceholderAccessTask(InMemoryDeviceSpecificSettingsApiConnection api, int ownerId = kOwnerId, bool requested = true)
        {
            WfReqTask reqTask = AccessTask(kAutomaticGatewayId);
            ModellingConnection connection = api.Connections.Single(c => c.Id == kConnectionId);
            Dictionary<string, string> addInfo = requested
                ? ModellingRequestExtraConfigs.AdditionalInfo(connection)
                : new() { { AdditionalInfoKeys.ConnId, kConnectionId.ToString() } };
            reqTask.AdditionalInfo = JsonSerializer.Serialize(addInfo);
            reqTask.Owners.Add(new FwoOwnerDataHelper { Owner = new FwoOwner { Id = ownerId } });
            reqTask.ImplementationTasks[0].ImplElements.Add(new WfImplElement { GroupName = kUserAreaName, Field = ElemFieldType.source.ToString() });
            reqTask.ImplementationTasks[0].ImplElements.Add(new WfImplElement { GroupName = "NA_Server", Field = ElemFieldType.destination.ToString() });
            return reqTask;
        }

        /// <summary>An access request task of the owner for the connection without saved extra configurations and without placeholder.</summary>
        private static WfReqTask AccessTaskWithoutPlaceholderOrSavedExtraConfigs(InMemoryDeviceSpecificSettingsApiConnection api)
        {
            WfReqTask reqTask = PlaceholderAccessTask(api, requested: false);
            reqTask.ImplementationTasks[0].ImplElements.RemoveAll(element => element.GroupName == kUserAreaName);
            return reqTask;
        }

        private static ModellingExtraConfig UserConfig(string name) => new() { ExtraConfigType = "IDA-User", ExtraConfigText = name };

        private static ModellingExtraConfig Nat() => new() { ExtraConfigType = "NAT" };

        private static List<string?> SourceNames(ModellingPlaceholderResult result) =>
            [.. result.ImplTask.ImplElements.Where(e => e.Field == ElemFieldType.source.ToString()).Select(e => e.GroupName)];

        [Test]
        public async Task BuildProvisioningWorkList_SubstitutablePlaceholder_IsWritten()
        {
            (WfHandler handler, InMemoryDeviceSpecificSettingsApiConnection api) = CreatePlaceholderHandler(UserConfig("a_testUser"), UserConfig("AR_Sales"));
            WfReqTask reqTask = PlaceholderAccessTask(api);

            ProvisioningWorkList workList = await handler.BuildProvisioningWorkList(Ticket(reqTask));
            ModellingPlaceholderResult result = await handler.SubstituteModellingPlaceholders(reqTask, reqTask.ImplementationTasks[0]);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(WrittenEntries(workList).Select(item => item.ImplTask?.Id), Is.EqualTo(kAutomaticGatewayImplTask));
                Assert.That(AlertDescriptions(api), Is.Empty);
                Assert.That(SourceNames(result), Is.EqualTo(kAccessRoles));
                Assert.That(result.Note, Does.Contain("NA_Users by a_testUser, AR_Sales"));
            }
        }

        [Test]
        public async Task SubstituteModellingPlaceholders_ConnectionChangedAfterTheRequest_WritesTheRequestedObjects()
        {
            (WfHandler handler, InMemoryDeviceSpecificSettingsApiConnection api) = CreatePlaceholderHandler(UserConfig("a_testUser"));
            WfReqTask reqTask = PlaceholderAccessTask(api);
            api.Connections[0].ExtraConfigs = [UserConfig("AR_Sales")];

            ModellingPlaceholderResult result = await handler.SubstituteModellingPlaceholders(reqTask, reqTask.ImplementationTasks[0]);

            Assert.That(SourceNames(result), Is.EqualTo(kRequestedAccessRole));
        }

        [Test]
        public async Task BuildProvisioningWorkList_NatRemovedAfterTheRequest_IsStillReported()
        {
            (WfHandler handler, InMemoryDeviceSpecificSettingsApiConnection api) = CreatePlaceholderHandler(UserConfig("a_testUser"), Nat());
            WfReqTask reqTask = PlaceholderAccessTask(api);
            api.Connections[0].ExtraConfigs = [UserConfig("a_testUser")];

            ProvisioningWorkList workList = await handler.BuildProvisioningWorkList(Ticket(reqTask));

            using (Assert.EnterMultipleScope())
            {
                Assert.That(WrittenEntries(workList), Is.Empty);
                Assert.That(workList.Gaps.Single().Reason, Does.Contain("'NAT'"));
            }
        }

        [Test]
        public async Task BuildProvisioningWorkList_ObjectNotImportedAsAccessRole_IsReportedAndNotWritten()
        {
            (WfHandler handler, InMemoryDeviceSpecificSettingsApiConnection api) = CreatePlaceholderHandler(UserConfig("a_testUser"), UserConfig("Any"));

            ProvisioningWorkList workList = await handler.BuildProvisioningWorkList(Ticket(PlaceholderAccessTask(api)));

            using (Assert.EnterMultipleScope())
            {
                Assert.That(WrittenEntries(workList), Is.Empty);
                Assert.That(workList.Gaps.Single().Reason, Does.Contain($"'Any' is no access role imported from management {kAutomaticManagementId}"));
            }
        }

        [Test]
        public async Task BuildProvisioningWorkList_AccessRoleOfTheSuperManager_IsWritten()
        {
            (WfHandler handler, InMemoryDeviceSpecificSettingsApiConnection api) = CreatePlaceholderHandler(UserConfig("AR_Global"));
            api.Managements.Single(management => management.Id == kAutomaticManagementId).SuperManagerId = kSuperManagerId;
            api.ImportedObjects.Add((kSuperManagerId, ImportedObject("AR_Global", ObjectType.AccessRole)));

            ProvisioningWorkList workList = await handler.BuildProvisioningWorkList(Ticket(PlaceholderAccessTask(api)));

            using (Assert.EnterMultipleScope())
            {
                Assert.That(WrittenEntries(workList).Select(item => item.ImplTask?.Id), Is.EqualTo(kAutomaticGatewayImplTask));
                Assert.That(api.ImportedObjectManagementIds.Single(), Does.Contain(kSuperManagerId));
            }
        }

        [Test]
        public async Task BuildProvisioningWorkList_RequestTaskWithoutSavedExtraConfigs_IsReportedAndNotWritten()
        {
            (WfHandler handler, InMemoryDeviceSpecificSettingsApiConnection api) = CreatePlaceholderHandler(UserConfig("a_testUser"));

            ProvisioningWorkList workList = await handler.BuildProvisioningWorkList(Ticket(PlaceholderAccessTask(api, requested: false)));

            Assert.That(workList.Gaps.Single().Reason, Does.Contain("created before the extra configurations were saved"));
        }

        [Test]
        public async Task BuildProvisioningWorkList_RequestTaskWithoutSavedExtraConfigs_ConnectionOfAnotherOwnerIsNotUsed()
        {
            (WfHandler handler, InMemoryDeviceSpecificSettingsApiConnection api) = CreatePlaceholderHandler(UserConfig("a_testUser"));

            ProvisioningWorkList workList = await handler.BuildProvisioningWorkList(Ticket(PlaceholderAccessTask(api, kOwnerId + 1, requested: false)));

            using (Assert.EnterMultipleScope())
            {
                Assert.That(WrittenEntries(workList), Is.Empty);
                Assert.That(workList.Gaps.Single().Reason, Does.Contain("no modelled connection"));
                Assert.That(AlertDescriptions(api).Single(), Does.Contain("NA_Users"));
            }
        }

        [Test]
        public async Task BuildProvisioningWorkList_RequestTaskWithoutSavedExtraConfigs_IsStoppedByTheInterfaceAsItIsNow()
        {
            (WfHandler handler, InMemoryDeviceSpecificSettingsApiConnection api) = CreatePlaceholderHandler();
            api.Connections[0].UsedInterfaceId = kInterfaceId;
            api.Connections.Add(new ModellingConnection { Id = kInterfaceId, AppId = kOwnerId + 1, ExtraConfigs = [Nat()] });

            ProvisioningWorkList workList = await handler.BuildProvisioningWorkList(Ticket(AccessTaskWithoutPlaceholderOrSavedExtraConfigs(api)));

            Assert.That(workList.Gaps.Single().Reason, Does.Contain("interface"));
        }

        [Test]
        public async Task BuildProvisioningWorkList_ConnectionWithNat_IsReportedAndNotWritten()
        {
            (WfHandler handler, InMemoryDeviceSpecificSettingsApiConnection api) = CreatePlaceholderHandler(UserConfig("a_testUser"), Nat());

            ProvisioningWorkList workList = await handler.BuildProvisioningWorkList(Ticket(PlaceholderAccessTask(api)));

            using (Assert.EnterMultipleScope())
            {
                Assert.That(WrittenEntries(workList), Is.Empty);
                Assert.That(workList.Gaps.Single().Reason, Does.Contain("'NAT'"));
            }
        }

        [Test]
        public async Task BuildProvisioningWorkList_ExtraConfigOfTheUsedInterface_IsReportedAndNotWritten()
        {
            (WfHandler handler, InMemoryDeviceSpecificSettingsApiConnection api) = CreatePlaceholderHandler(UserConfig("a_testUser"));
            api.Connections[0].ExtraConfigsFromInterface = [UserConfig("AR_Interface")];

            ProvisioningWorkList workList = await handler.BuildProvisioningWorkList(Ticket(PlaceholderAccessTask(api)));

            Assert.That(workList.Gaps.Single().Reason, Does.Contain("interface"));
        }

        [Test]
        public async Task BuildProvisioningWorkList_ImportedObjectsCannotBeLoaded_IsReportedAndNotWritten()
        {
            (WfHandler handler, InMemoryDeviceSpecificSettingsApiConnection api) = CreatePlaceholderHandler(UserConfig("a_testUser"));
            api.FailingQuery = ObjectQueries.getImportedObjectsOfTypes;

            ProvisioningWorkList workList = await handler.BuildProvisioningWorkList(Ticket(PlaceholderAccessTask(api)));

            using (Assert.EnterMultipleScope())
            {
                Assert.That(WrittenEntries(workList), Is.Empty);
                Assert.That(workList.Gaps.Single().Reason, Does.Contain("could not be loaded"));
            }
        }
    }
}
