using FWO.Api.Client.Queries;
using FWO.Data;
using FWO.Data.DeviceSpecificSettings;
using FWO.Services.Workflow;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Tests the shared check of the device specific setting ignoreInWorkflows: its inheritance from management to
    /// gateway, the gateway override, the filters with kept entries and the fallback when the settings cannot be read.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class WorkflowIgnoreListTest
    {
        private const int kIgnoredManagementId = 10;
        private const int kOtherManagementId = 11;
        private const int kManagementWithoutGatewaysId = 12;
        private const int kInheritingGatewayId = 101;
        private const int kOverridingGatewayId = 102;
        private const int kOtherGatewayId = 103;
        private const int kIgnoredOnlyGatewayId = 104;
        private const int kUnplacedGatewayId = 105;

        private static readonly DeviceType kCheckPoint = new() { Id = 9, Name = "Check Point", Version = "R8x" };
        private static readonly List<int> kIgnoredManagementOnly = [kIgnoredManagementId];
        private static readonly List<int> kInheritingAndIgnoredOnlyGateways = [kInheritingGatewayId, kIgnoredOnlyGatewayId];

        private static InMemoryDeviceSpecificSettingsApiConnection CreateApi()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = new();
            Management ignoredManagement = IgnoreInWorkflowsTestData.AddManagement(api, kIgnoredManagementId, "lab", kCheckPoint);
            Management otherManagement = IgnoreInWorkflowsTestData.AddManagement(api, kOtherManagementId, "prod", kCheckPoint);
            IgnoreInWorkflowsTestData.AddManagement(api, kManagementWithoutGatewaysId, "empty", kCheckPoint);
            IgnoreInWorkflowsTestData.AddGateway(api, ignoredManagement, kInheritingGatewayId, "lab-gw-1");
            Device overridingGateway = IgnoreInWorkflowsTestData.AddGateway(api, ignoredManagement, kOverridingGatewayId, "lab-gw-2");
            IgnoreInWorkflowsTestData.AddGateway(api, otherManagement, kOtherGatewayId, "prod-gw-1");
            Device ignoredOnlyGateway = IgnoreInWorkflowsTestData.AddGateway(api, otherManagement, kIgnoredOnlyGatewayId, "prod-gw-2");
            IgnoreInWorkflowsTestData.SetIgnored(api, ignoredManagement, true);
            IgnoreInWorkflowsTestData.SetIgnored(api, overridingGateway, false);
            IgnoreInWorkflowsTestData.SetIgnored(api, ignoredOnlyGateway, true);
            return api;
        }

        [Test]
        public async Task LoadAll_GatewaysInheritTheSettingOfTheirManagementUnlessOverridden()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();

            WorkflowIgnoreList ignoreList = await WorkflowIgnoreList.LoadAll(api);

            Assert.Multiple(() =>
            {
                Assert.That(ignoreList.IgnoredManagementIds, Is.EquivalentTo(kIgnoredManagementOnly));
                Assert.That(ignoreList.IgnoredGatewayIds, Is.EquivalentTo(kInheritingAndIgnoredOnlyGateways),
                    "the first gateway inherits, the second overrides with false, a gateway of another management may be ignored alone");
                Assert.That(api.Calls.Count(call => call.Query == DeviceSpecificSettingsQueries.getNodesByNaturalKeys), Is.EqualTo(1),
                    "all levels are resolved with one settings query");
            });
        }

        [Test]
        public async Task LoadAll_GlobalSettingIgnoresEveryManagementAndGateway()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = new();
            Management management = IgnoreInWorkflowsTestData.AddManagement(api, kOtherManagementId, "prod", kCheckPoint);
            IgnoreInWorkflowsTestData.AddGateway(api, management, kOtherGatewayId, "prod-gw-1");
            IgnoreInWorkflowsTestData.SetIgnoredGlobally(api, true);

            WorkflowIgnoreList ignoreList = await WorkflowIgnoreList.LoadAll(api);

            Assert.Multiple(() =>
            {
                Assert.That(ignoreList.IsManagementIgnored(kOtherManagementId), Is.True);
                Assert.That(ignoreList.IsGatewayIgnored(kOtherGatewayId), Is.True);
            });
        }

        [Test]
        public async Task LoadAll_WithoutStoredSetting_IgnoresNothing()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = new();
            Management management = IgnoreInWorkflowsTestData.AddManagement(api, kOtherManagementId, "prod", kCheckPoint);
            IgnoreInWorkflowsTestData.AddGateway(api, management, kOtherGatewayId, "prod-gw-1");

            WorkflowIgnoreList ignoreList = await WorkflowIgnoreList.LoadAll(api);

            Assert.Multiple(() =>
            {
                Assert.That(ignoreList.IgnoredManagementIds, Is.Empty);
                Assert.That(ignoreList.IgnoredGatewayIds, Is.Empty);
            });
        }

        [Test]
        public async Task LoadAll_UnreadableSettings_IgnoresNothing()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            api.FailingQuery = DeviceSpecificSettingsQueries.getNodesByNaturalKeys;

            WorkflowIgnoreList ignoreList = await WorkflowIgnoreList.LoadAll(api);

            Assert.That(ignoreList, Is.SameAs(WorkflowIgnoreList.None), "without the settings the workflows behave as before");
        }

        [Test]
        public async Task LoadAll_UnreadableDevices_IgnoresNothing()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            api.FailingQuery = DeviceQueries.getDeviceDetails;

            WorkflowIgnoreList ignoreList = await WorkflowIgnoreList.LoadAll(api);

            Assert.That(ignoreList, Is.SameAs(WorkflowIgnoreList.None));
        }

        [Test]
        public async Task Load_ResolvesTheManagementsOfTheGatewaysAndSkipsGatewaysWithoutManagement()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            List<Device> gateways = [.. api.Gateways, new Device { Id = kUnplacedGatewayId, Name = "unplaced" }];
            List<Management> noManagements = [];

            WorkflowIgnoreList ignoreList = await WorkflowIgnoreList.Load(api, gateways, noManagements);

            Assert.Multiple(() =>
            {
                Assert.That(ignoreList.IsManagementIgnored(kIgnoredManagementId), Is.True);
                Assert.That(ignoreList.IsGatewayIgnored(kInheritingGatewayId), Is.True);
                Assert.That(ignoreList.IsGatewayIgnored(kUnplacedGatewayId), Is.False);
            });
        }

        [Test]
        public async Task Load_WithoutGatewaysAndManagements_SendsNoQuery()
        {
            InMemoryDeviceSpecificSettingsApiConnection api = new();
            List<Device> noGateways = [];
            List<Management> noManagements = [];

            WorkflowIgnoreList ignoreList = await WorkflowIgnoreList.Load(api, noGateways, noManagements);

            Assert.Multiple(() =>
            {
                Assert.That(ignoreList, Is.SameAs(WorkflowIgnoreList.None));
                Assert.That(api.Calls, Is.Empty);
            });
        }

        [Test]
        public void IsIgnored_WithoutId_IsFalse()
        {
            WorkflowIgnoreList ignoreList = new([kIgnoredManagementId], [kInheritingGatewayId]);

            Assert.Multiple(() =>
            {
                Assert.That(ignoreList.IsManagementIgnored(null), Is.False);
                Assert.That(ignoreList.IsGatewayIgnored(null), Is.False);
                Assert.That(ignoreList.IsManagementIgnored(kIgnoredManagementId), Is.True);
                Assert.That(ignoreList.IsGatewayIgnored(kInheritingGatewayId), Is.True);
                Assert.That(ignoreList.IsGatewayIgnored(kOtherGatewayId), Is.False);
            });
        }

        [Test]
        public void WithoutIgnoredGateways_KeepsOrderAndKeptGateways()
        {
            WorkflowIgnoreList ignoreList = new([], [kInheritingGatewayId, kIgnoredOnlyGatewayId]);
            List<Device> gateways =
            [
                new() { Id = kOtherGatewayId },
                new() { Id = kInheritingGatewayId },
                new() { Id = kIgnoredOnlyGatewayId },
                new() { Id = kOverridingGatewayId }
            ];

            List<int> withoutIgnored = [.. ignoreList.WithoutIgnoredGateways(gateways).Select(gateway => gateway.Id)];
            List<int> keepingSelected = [.. ignoreList.WithoutIgnoredGateways(gateways, [kIgnoredOnlyGatewayId]).Select(gateway => gateway.Id)];

            Assert.Multiple(() =>
            {
                Assert.That(withoutIgnored, Is.EqualTo(new List<int> { kOtherGatewayId, kOverridingGatewayId }));
                Assert.That(keepingSelected, Is.EqualTo(new List<int> { kOtherGatewayId, kIgnoredOnlyGatewayId, kOverridingGatewayId }),
                    "a gateway already selected in an open task stays selectable");
            });
        }

        [Test]
        public void WithoutIgnoredManagements_KeepsOrderAndKeptManagements()
        {
            WorkflowIgnoreList ignoreList = new([kIgnoredManagementId], []);
            List<Management> managements =
            [
                new() { Id = kIgnoredManagementId },
                new() { Id = kOtherManagementId }
            ];

            List<int> withoutIgnored = [.. ignoreList.WithoutIgnoredManagements(managements).Select(management => management.Id)];
            List<int> keepingSelected = [.. ignoreList.WithoutIgnoredManagements(managements, [kIgnoredManagementId]).Select(management => management.Id)];

            Assert.Multiple(() =>
            {
                Assert.That(withoutIgnored, Is.EqualTo(new List<int> { kOtherManagementId }));
                Assert.That(keepingSelected, Is.EqualTo(new List<int> { kIgnoredManagementId, kOtherManagementId }));
            });
        }

        [Test]
        public void IsIgnored_ReadsTheSetting()
        {
            Assert.Multiple(() =>
            {
                Assert.That(WorkflowIgnoreList.IsIgnored(new GlobalDeviceSpecificSettings()), Is.False, "the compiled default is false");
                Assert.That(WorkflowIgnoreList.IsIgnored(new GlobalDeviceSpecificSettings { IgnoreInWorkflows = true }), Is.True);
                Assert.That(() => WorkflowIgnoreList.IsIgnored(null!), Throws.ArgumentNullException);
            });
        }
    }
}
