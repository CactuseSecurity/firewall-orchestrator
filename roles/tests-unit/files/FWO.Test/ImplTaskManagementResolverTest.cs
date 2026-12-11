using FWO.Data;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Workflow;
using FWO.Services.Workflow;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class ImplTaskManagementResolverTest
    {
        private const int kSuperManagementId = 20;
        private const int kFirstSubManagementId = 21;
        private const int kSecondSubManagementId = 22;
        private const int kHiddenSubManagementId = 23;
        private const int kStandaloneManagementId = 30;
        private const int kUnknownManagementId = 99;
        private const int kMdsDeviceTypeId = 13;
        private const int kDomainDeviceTypeId = 9;
        private const long kGlobalNodeId = 1;
        private const long kDomainDeviceTypeNodeId = 2;
        private const long kSecondSubManagementNodeId = 3;

        private static readonly List<int> kSuperOnly = [kSuperManagementId];
        private static readonly List<int> kAllSubs = [kFirstSubManagementId, kSecondSubManagementId];
        private static readonly List<int> kSecondSubOnly = [kSecondSubManagementId];
        private static readonly List<int> kStandaloneOnly = [kStandaloneManagementId];
        private static readonly List<int> kUnknownOnly = [kUnknownManagementId];
        private static readonly List<int> kFirstSubOnly = [kFirstSubManagementId];
        private static readonly List<int> kNoTarget = [];
        private static readonly List<int> kAllSubsAndStandalone = [kFirstSubManagementId, kSecondSubManagementId, kStandaloneManagementId];
        private static readonly List<int> kSuperAndStandalone = [kSuperManagementId, kStandaloneManagementId];

        private static InMemoryDeviceSpecificSettingsApiConnection CreateApi()
        {
            DeviceType mdsType = new() { Id = kMdsDeviceTypeId, Name = "Check Point MDS", Version = "R8x" };
            DeviceType domainType = new() { Id = kDomainDeviceTypeId, Name = "Check Point", Version = "R8x" };
            InMemoryDeviceSpecificSettingsApiConnection api = new();
            api.Managements.Add(new Management { Id = kSuperManagementId, Name = "mds", DeviceType = mdsType, IsSupermanager = true });
            api.Managements.Add(new Management { Id = kSecondSubManagementId, Name = "domain-b", DeviceType = domainType, SuperManagerId = kSuperManagementId });
            api.Managements.Add(new Management { Id = kFirstSubManagementId, Name = "domain-a", DeviceType = domainType, SuperManagerId = kSuperManagementId });
            api.Managements.Add(new Management { Id = kHiddenSubManagementId, Name = "domain-hidden", DeviceType = domainType, SuperManagerId = kSuperManagementId, HideInUi = true });
            api.Managements.Add(new Management { Id = kStandaloneManagementId, Name = "sms", DeviceType = domainType });
            api.AddNode(kGlobalNodeId, DeviceSpecificScopeType.Global, DeviceSpecificScopePath.GlobalObjectKey, displayName: "Global");
            return api;
        }

        private static async Task<List<int>> Resolve(InMemoryDeviceSpecificSettingsApiConnection api, int managementId,
            ObjectTaskKind kind = ObjectTaskKind.Network)
        {
            List<Management> targets = await new ImplTaskManagementResolver(api).ResolveObjectTargets(managementId, kind);
            return [.. targets.Select(target => target.Id)];
        }

        [Test]
        public async Task ResolveObjectTargets_DefaultsToSuperManagement()
        {
            Assert.That(await Resolve(CreateApi(), kSuperManagementId), Is.EqualTo(kSuperOnly));
        }

        [Test]
        public async Task ResolveObjectTargets_SubmanagerSettingTargetsEveryVisibleSubManagementOrderedByName()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            api.SetValue(kGlobalNodeId, DeviceSpecificSettingKeys.AddressObjectCreation, ProvisioningObjectCreationMode.Submanager);

            Assert.That(await Resolve(api, kSuperManagementId), Is.EqualTo(kAllSubs));
        }

        [Test]
        public async Task ResolveObjectTargets_RequestOnSubManagementSetToSubmanagerTargetsOnlyThatSubManagement()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            api.SetValue(kGlobalNodeId, DeviceSpecificSettingKeys.AddressObjectCreation, ProvisioningObjectCreationMode.Submanager);

            Assert.That(await Resolve(api, kFirstSubManagementId), Is.EqualTo(kFirstSubOnly), "the sibling sub-managements are not regarded");
        }

        [Test]
        public async Task ResolveObjectTargets_RequestOnSubManagementSetToSupermanagerTargetsItsSuperManagement()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            api.AddNode(kDomainDeviceTypeNodeId, DeviceSpecificScopeType.DeviceType, kDomainDeviceTypeId.ToString(), kGlobalNodeId);
            api.AddNode(kSecondSubManagementNodeId, DeviceSpecificScopeType.Management, kSecondSubManagementId.ToString(), kDomainDeviceTypeNodeId);
            api.SetValue(kSecondSubManagementNodeId, DeviceSpecificSettingKeys.AddressObjectCreation, ProvisioningObjectCreationMode.Submanager);

            Assert.That(await Resolve(api, kFirstSubManagementId), Is.EqualTo(kSuperOnly), "the setting of the sibling has no effect");
        }

        [Test]
        public void ResolveSubManagementTarget_FollowsTheSettingOfTheSubManagement()
        {
            Management superManagement = new() { Id = kSuperManagementId, Name = "mds" };
            Management subManagement = new() { Id = kFirstSubManagementId, Name = "domain-a", SuperManagerId = kSuperManagementId };
            Dictionary<int, GlobalDeviceSpecificSettings> submanager = new() { { kFirstSubManagementId, new() { AddressObjectCreation = ProvisioningObjectCreationMode.Submanager } } };
            Dictionary<int, GlobalDeviceSpecificSettings> ignore = new() { { kFirstSubManagementId, new() { AddressObjectCreation = ProvisioningObjectCreationMode.Ignore } } };
            Dictionary<int, GlobalDeviceSpecificSettings> defaults = [];

            Assert.Multiple(() =>
            {
                Assert.That(ImplTaskManagementResolver.ResolveSubManagementTarget(subManagement, superManagement, submanager, ObjectTaskKind.Network)
                    .Select(target => target.Id), Is.EqualTo(kFirstSubOnly));
                Assert.That(ImplTaskManagementResolver.ResolveSubManagementTarget(subManagement, superManagement, ignore, ObjectTaskKind.Network), Is.Empty);
                Assert.That(ImplTaskManagementResolver.ResolveSubManagementTarget(subManagement, superManagement, defaults, ObjectTaskKind.Network)
                    .Select(target => target.Id), Is.EqualTo(kSuperOnly));
            });
        }

        [Test]
        public async Task ResolveObjectTargets_RequestOnSuperManagementFollowsItsOwnSetting()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            api.AddNode(kDomainDeviceTypeNodeId, DeviceSpecificScopeType.DeviceType, kDomainDeviceTypeId.ToString(), kGlobalNodeId);
            api.AddNode(kSecondSubManagementNodeId, DeviceSpecificScopeType.Management, kSecondSubManagementId.ToString(), kDomainDeviceTypeNodeId);
            api.SetValue(kSecondSubManagementNodeId, DeviceSpecificSettingKeys.AddressObjectCreation, ProvisioningObjectCreationMode.Submanager);

            List<int> fromSuper = await Resolve(api, kSuperManagementId);
            List<int> fromSub = await Resolve(api, kSecondSubManagementId);

            Assert.Multiple(() =>
            {
                Assert.That(fromSuper, Is.EqualTo(kSuperOnly), "the setting of a sub-management has no effect here");
                Assert.That(fromSub, Is.EqualTo(kSecondSubOnly), "a request on the sub-management follows its setting");
            });
        }

        [Test]
        public async Task ResolveObjectTargets_ServiceObjectsUseServiceSetting()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            api.SetValue(kGlobalNodeId, DeviceSpecificSettingKeys.AddressObjectCreation, ProvisioningObjectCreationMode.Submanager);

            List<int> serviceTargets = await Resolve(api, kSuperManagementId, ObjectTaskKind.Service);
            List<int> addressTargets = await Resolve(api, kSuperManagementId, ObjectTaskKind.Network);

            Assert.Multiple(() =>
            {
                Assert.That(serviceTargets, Is.EqualTo(kSuperOnly));
                Assert.That(addressTargets, Is.EqualTo(kAllSubs));
            });
        }

        [Test]
        public async Task ResolveObjectTargets_TimeObjectsUseTimeSetting()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            api.SetValue(kGlobalNodeId, DeviceSpecificSettingKeys.TimeObjectCreation, ProvisioningObjectCreationMode.Submanager);

            List<int> timeTargets = await Resolve(api, kSuperManagementId, ObjectTaskKind.Time);
            List<int> addressTargets = await Resolve(api, kSuperManagementId, ObjectTaskKind.Network);

            Assert.Multiple(() =>
            {
                Assert.That(timeTargets, Is.EqualTo(kAllSubs));
                Assert.That(addressTargets, Is.EqualTo(kSuperOnly));
            });
        }

        [Test]
        public async Task ResolveObjectTargets_IgnoreSkipsTheSubManagement()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            api.SetValue(kGlobalNodeId, DeviceSpecificSettingKeys.TimeObjectCreation, ProvisioningObjectCreationMode.Submanager);
            api.AddNode(kDomainDeviceTypeNodeId, DeviceSpecificScopeType.DeviceType, kDomainDeviceTypeId.ToString(), kGlobalNodeId);
            api.AddNode(kSecondSubManagementNodeId, DeviceSpecificScopeType.Management, kSecondSubManagementId.ToString(), kDomainDeviceTypeNodeId);
            api.SetValue(kSecondSubManagementNodeId, DeviceSpecificSettingKeys.TimeObjectCreation, ProvisioningObjectCreationMode.Ignore);

            Assert.That(await Resolve(api, kSuperManagementId, ObjectTaskKind.Time), Is.EqualTo(kFirstSubOnly));
        }

        [Test]
        public async Task ResolveObjectTargets_IgnoreEverywhereLeavesNoTarget()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            api.SetValue(kGlobalNodeId, DeviceSpecificSettingKeys.TimeObjectCreation, ProvisioningObjectCreationMode.Ignore);

            List<int> fromSuper = await Resolve(api, kSuperManagementId, ObjectTaskKind.Time);
            List<int> fromSub = await Resolve(api, kFirstSubManagementId, ObjectTaskKind.Time);

            Assert.Multiple(() =>
            {
                Assert.That(fromSuper, Is.EqualTo(kNoTarget));
                Assert.That(fromSub, Is.EqualTo(kNoTarget));
            });
        }

        [Test]
        public async Task ResolveObjectTargets_StandaloneManagementSetToIgnoreHasNoTarget()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            api.SetValue(kGlobalNodeId, DeviceSpecificSettingKeys.TimeObjectCreation, ProvisioningObjectCreationMode.Ignore);

            List<int> timeTargets = await Resolve(api, kStandaloneManagementId, ObjectTaskKind.Time);
            List<int> addressTargets = await Resolve(api, kStandaloneManagementId, ObjectTaskKind.Network);

            Assert.Multiple(() =>
            {
                Assert.That(timeTargets, Is.EqualTo(kNoTarget));
                Assert.That(addressTargets, Is.EqualTo(kStandaloneOnly));
            });
        }

        [Test]
        public void GetCreationSettingKey_MapsEveryKindToItsSetting()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ImplTaskManagementResolver.GetCreationSettingKey(ObjectTaskKind.Network), Is.EqualTo(DeviceSpecificSettingKeys.AddressObjectCreation));
                Assert.That(ImplTaskManagementResolver.GetCreationSettingKey(ObjectTaskKind.Service), Is.EqualTo(DeviceSpecificSettingKeys.ServiceObjectCreation));
                Assert.That(ImplTaskManagementResolver.GetCreationSettingKey(ObjectTaskKind.Time), Is.EqualTo(DeviceSpecificSettingKeys.TimeObjectCreation));
            });
        }

        [Test]
        public async Task ResolveObjectTargets_StandaloneManagementIsItsOwnTarget()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            api.SetValue(kGlobalNodeId, DeviceSpecificSettingKeys.AddressObjectCreation, ProvisioningObjectCreationMode.Submanager);

            Assert.That(await Resolve(api, kStandaloneManagementId), Is.EqualTo(kStandaloneOnly));
        }

        [Test]
        public async Task ResolveObjectTargets_UnknownManagementIsReturnedUnchanged()
        {
            Assert.That(await Resolve(CreateApi(), kUnknownManagementId), Is.EqualTo(kUnknownOnly));
        }

        [Test]
        public async Task ResolveObjectTargetsOfAllManagements_CombinesEveryVisibleHierarchyOrderedByName()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            api.SetValue(kGlobalNodeId, DeviceSpecificSettingKeys.AddressObjectCreation, ProvisioningObjectCreationMode.Submanager);

            List<Management> targets = await new ImplTaskManagementResolver(api).ResolveObjectTargetsOfAllManagements(ObjectTaskKind.Network);

            Assert.That(targets.Select(target => target.Id), Is.EqualTo(kAllSubsAndStandalone));
        }

        [Test]
        public async Task ResolveObjectTargetsOfAllManagements_SupermanagerSettingGivesOneTargetPerHierarchy()
        {
            List<Management> targets = await new ImplTaskManagementResolver(CreateApi()).ResolveObjectTargetsOfAllManagements(ObjectTaskKind.Network);

            Assert.That(targets.Select(target => target.Id), Is.EqualTo(kSuperAndStandalone));
        }

        [Test]
        public void ResolveTargets_FollowsTheSettingOfTheSuperManagement()
        {
            List<Management> managements = [.. CreateApi().Managements];
            Management superManagement = managements.Single(management => management.Id == kSuperManagementId);
            Dictionary<int, GlobalDeviceSpecificSettings> settings = new()
            {
                { kSuperManagementId, new GlobalDeviceSpecificSettings { AddressObjectCreation = ProvisioningObjectCreationMode.Submanager } }
            };

            List<Management> targets = ImplTaskManagementResolver.ResolveTargets(superManagement, managements, settings, ObjectTaskKind.Network);

            Assert.That(targets.Select(target => target.Id), Is.EqualTo(kAllSubs), "the sub-managements keep the default Supermanager");
        }

        [Test]
        public void IsImplementedAutomatically_OnlyForImplementationModeAutomatic()
        {
            Management target = new() { Id = kStandaloneManagementId };
            Dictionary<int, GlobalDeviceSpecificSettings> manual = new()
            {
                { kStandaloneManagementId, new GlobalDeviceSpecificSettings { ImplementationMode = ProvisioningImplementationMode.Manual } }
            };
            Dictionary<int, GlobalDeviceSpecificSettings> external = new()
            {
                { kStandaloneManagementId, new GlobalDeviceSpecificSettings { ImplementationMode = ProvisioningImplementationMode.RerouteToExternalTicketSystem } }
            };
            Dictionary<int, GlobalDeviceSpecificSettings> unknown = [];

            Assert.Multiple(() =>
            {
                Assert.That(ImplTaskManagementResolver.IsImplementedAutomatically(target, manual), Is.False);
                Assert.That(ImplTaskManagementResolver.IsImplementedAutomatically(target, external), Is.False);
                Assert.That(ImplTaskManagementResolver.IsImplementedAutomatically(target, unknown), Is.True, "the compiled default is Automatic");
            });
        }

        [Test]
        public async Task ResolveObjectTargets_ReturnsManagementNames()
        {
            List<Management> targets = await new ImplTaskManagementResolver(CreateApi()).ResolveObjectTargets(kSuperManagementId, ObjectTaskKind.Network);

            Assert.That(targets.Single().Name, Is.EqualTo("mds"));
        }

        [Test]
        public async Task ResolveObjectTargets_TakesTheLabelCreationSettingForManagementsThatWriteLabels()
        {
            const int guardicoreManagementId = 40;
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            api.Managements.Add(new Management { Id = guardicoreManagementId, Name = "guardicore", DeviceType = new() { Id = DeviceTypeIds.kGuardicoreManagement, Name = "Guardicore Management" } });
            List<int> byDefault = await Resolve(api, guardicoreManagementId);
            api.SetValue(kGlobalNodeId, DeviceSpecificSettingKeys.LabelCreation, ProvisioningObjectCreationMode.Ignore);
            List<int> withLabelsIgnored = await Resolve(api, guardicoreManagementId);
            List<int> servicesWithLabelsIgnored = await Resolve(api, guardicoreManagementId, ObjectTaskKind.Service);
            List<int> otherVendorWithLabelsIgnored = await Resolve(api, kStandaloneManagementId);
            Assert.Multiple(() =>
            {
                Assert.That(byDefault, Has.Count.EqualTo(1).And.Contains(guardicoreManagementId));
                Assert.That(withLabelsIgnored, Is.Empty);
                Assert.That(servicesWithLabelsIgnored, Has.Count.EqualTo(1));
                Assert.That(otherVendorWithLabelsIgnored, Is.EqualTo(kStandaloneOnly));
            });
        }


        private static Management ManagementOf(InMemoryDeviceSpecificSettingsApiConnection api, int managementId)
        {
            return api.Managements.Single(management => management.Id == managementId);
        }

        [Test]
        public async Task ResolveObjectTargets_RequestOnManagementIgnoredInWorkflowsHasNoTarget()
        {
            InMemoryDeviceSpecificSettingsApiConnection superIgnored = CreateApi();
            IgnoreInWorkflowsTestData.SetIgnored(superIgnored, ManagementOf(superIgnored, kSuperManagementId), true);
            InMemoryDeviceSpecificSettingsApiConnection subIgnored = CreateApi();
            IgnoreInWorkflowsTestData.SetIgnored(subIgnored, ManagementOf(subIgnored, kFirstSubManagementId), true);
            subIgnored.SetValue(kGlobalNodeId, DeviceSpecificSettingKeys.AddressObjectCreation, ProvisioningObjectCreationMode.Submanager);

            List<int> fromIgnoredSuper = await Resolve(superIgnored, kSuperManagementId);
            List<int> fromIgnoredSub = await Resolve(subIgnored, kFirstSubManagementId);
            List<int> fromSibling = await Resolve(subIgnored, kSecondSubManagementId);

            Assert.Multiple(() =>
            {
                Assert.That(fromIgnoredSuper, Is.EqualTo(kNoTarget));
                Assert.That(fromIgnoredSub, Is.EqualTo(kNoTarget));
                Assert.That(fromSibling, Is.EqualTo(kSecondSubOnly), "the sibling is not ignored");
            });
        }

        [Test]
        public async Task ResolveObjectTargets_SubmanagerSettingLeavesSubManagementsIgnoredInWorkflowsOut()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            api.SetValue(kGlobalNodeId, DeviceSpecificSettingKeys.AddressObjectCreation, ProvisioningObjectCreationMode.Submanager);
            IgnoreInWorkflowsTestData.SetIgnored(api, ManagementOf(api, kFirstSubManagementId), true);

            Assert.That(await Resolve(api, kSuperManagementId), Is.EqualTo(kSecondSubOnly));
        }

        [Test]
        public async Task ResolveObjectTargets_SupermanagerTargetIgnoredInWorkflowsGivesNoTarget()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            IgnoreInWorkflowsTestData.SetIgnored(api, ManagementOf(api, kSuperManagementId), true);

            Assert.That(await Resolve(api, kFirstSubManagementId), Is.EqualTo(kNoTarget),
                "a request on a sub-management set to Supermanager has no target when the super-management is ignored");
        }

        [Test]
        public async Task ResolveObjectTargetsOfAllManagements_LeavesManagementsIgnoredInWorkflowsOut()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            IgnoreInWorkflowsTestData.SetIgnored(api, ManagementOf(api, kStandaloneManagementId), true);

            List<Management> targets = await new ImplTaskManagementResolver(api).ResolveObjectTargetsOfAllManagements(ObjectTaskKind.Network);

            Assert.That(targets.Select(target => target.Id), Is.EqualTo(kSuperOnly));
        }

        [Test]
        public void IsIgnoredInWorkflows_MissingSettingsAreNotIgnored()
        {
            Management management = new() { Id = kStandaloneManagementId };
            Dictionary<int, GlobalDeviceSpecificSettings> ignored = new() { { kStandaloneManagementId, new() { IgnoreInWorkflows = true } } };
            Dictionary<int, GlobalDeviceSpecificSettings> missing = [];

            Assert.Multiple(() =>
            {
                Assert.That(ImplTaskManagementResolver.IsIgnoredInWorkflows(management, ignored), Is.True);
                Assert.That(ImplTaskManagementResolver.IsIgnoredInWorkflows(management, missing), Is.False);
            });
        }
    }
}
