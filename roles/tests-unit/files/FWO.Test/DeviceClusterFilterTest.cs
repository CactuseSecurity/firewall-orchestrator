using FWO.Data;
using FWO.Data.Workflow;
using FWO.Services.Workflow;
using FWO.Ui.Services;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class DeviceClusterFilterTest
    {
        private static readonly Management kManagementA = new() { Id = 4, Name = "Management A" };
        private static readonly Management kManagementB = new() { Id = 5, Name = "Management B" };

        private static Device Cluster() => new() { Id = 1, Name = "cluster", Management = kManagementA };
        private static Device Member(int id) => new() { Id = id, Name = $"member-{id}", Management = kManagementA, ClusterDeviceId = 1 };
        private static Device StandAlone() => new() { Id = 4, Name = "stand-alone", Management = kManagementA };
        private static Device OtherManagement() => new() { Id = 5, Name = "other", Management = kManagementB };

        [Test]
        public void WithoutClusterMembers_KeepsClustersStandAloneGatewaysAndKeptMembers()
        {
            Device cluster = Cluster();
            Device firstMember = Member(2);
            Device secondMember = Member(3);
            Device standAlone = StandAlone();
            List<Device> gateways = [cluster, firstMember, secondMember, standAlone];

            Assert.Multiple(() =>
            {
                Assert.That(DeviceClusterFilter.WithoutClusterMembers(gateways), Is.EqualTo(new List<Device> { cluster, standAlone }));
                Assert.That(DeviceClusterFilter.WithoutClusterMembers(gateways, [secondMember.Id]),
                    Is.EqualTo(new List<Device> { cluster, secondMember, standAlone }), "the member stored in a task stays selectable");
                Assert.That(firstMember.IsClusterMember, Is.True);
                Assert.That(cluster.IsClusterMember, Is.False);
            });
        }

        [Test]
        public void PossibleClusters_AreTheOtherNonMemberGatewaysOfTheSameManagement()
        {
            Device cluster = Cluster();
            Device member = Member(2);
            Device standAlone = StandAlone();
            Device other = OtherManagement();
            List<Device> gateways = [cluster, member, standAlone, other];

            Assert.Multiple(() =>
            {
                Assert.That(DeviceClusterFilter.PossibleClusters(standAlone, gateways), Is.EqualTo(new List<Device> { cluster }));
                Assert.That(DeviceClusterFilter.PossibleClusters(member, gateways), Is.EqualTo(new List<Device> { cluster, standAlone }));
                Assert.That(DeviceClusterFilter.PossibleClusters(other, gateways), Is.Empty);
            });
        }

        [Test]
        public void HasMembers_OnlyForSavedGatewaysReferencedAsCluster()
        {
            Device cluster = Cluster();
            List<Device> gateways = [cluster, Member(2), StandAlone()];

            Assert.Multiple(() =>
            {
                Assert.That(DeviceClusterFilter.HasMembers(cluster, gateways), Is.True);
                Assert.That(DeviceClusterFilter.HasMembers(StandAlone(), gateways), Is.False);
                Assert.That(DeviceClusterFilter.HasMembers(new Device { Id = 0 }, [new Device { Id = 2, ClusterDeviceId = 0 }]), Is.False,
                    "a new gateway has no members");
            });
        }

        [Test]
        public void HasMembersOnOtherManagement_WhenTheClusterIsMoved()
        {
            List<Device> gateways = [Cluster(), Member(2), StandAlone()];
            Device movedCluster = new(Cluster()) { Management = kManagementB };
            Device movedStandAlone = new(StandAlone()) { Management = kManagementB };

            Assert.Multiple(() =>
            {
                Assert.That(DeviceClusterFilter.HasMembersOnOtherManagement(Cluster(), gateways), Is.False);
                Assert.That(DeviceClusterFilter.HasMembersOnOtherManagement(movedCluster, gateways), Is.True);
                Assert.That(DeviceClusterFilter.HasMembersOnOtherManagement(movedStandAlone, gateways), Is.False);
                Assert.That(DeviceClusterFilter.HasMembersOnOtherManagement(new Device { Id = 0, Management = kManagementB }, gateways), Is.False);
            });
        }

        [Test]
        public void DeviceCopy_KeepsTheCluster()
        {
            Assert.That(new Device(Member(2)).ClusterDeviceId, Is.EqualTo(1));
        }

        [Test]
        public void Workflows_OfferNoClusterMembers()
        {
            Device cluster = Cluster();
            Device member = Member(2);
            Device ignored = StandAlone();
            WfHandler handler = new()
            {
                Devices = [cluster, member, ignored],
                IgnoredInWorkflows = new WorkflowIgnoreList([], [ignored.Id])
            };
            PlanningImplTaskDisplayLogic logic = new(handler, new SimulatedUserConfig(), [], [], []);

            Assert.Multiple(() =>
            {
                Assert.That(handler.WorkflowDevices, Is.EqualTo(new List<Device> { cluster }));
                Assert.That(handler.SelectableGateways(handler.Devices, [member.Id, ignored.Id]),
                    Is.EqualTo(new List<Device> { cluster, member, ignored }), "gateways stored in a task stay selectable");
                Assert.That(logic.AvailableDevices(new WfImplTask { ManagementId = kManagementA.Id }, new WfReqTask()),
                    Is.EqualTo(new List<Device> { cluster }));
                Assert.That(logic.AvailableDevices(new WfImplTask { ManagementId = kManagementA.Id, DeviceId = member.Id }, new WfReqTask()),
                    Is.EqualTo(new List<Device> { cluster, member }), "the member of an open task stays selectable");
            });
        }

        [Test]
        public void AllGatewaysOfARequestTask_ResolveToClustersOnly()
        {
            Device cluster = Cluster();
            Device member = Member(2);
            WfHandler handler = new() { Devices = [cluster, member] };
            WfReqTask requestTask = new();
            requestTask.SetDeviceList([WfReqTaskBase.kAllDevicesId]);

            Assert.That(requestTask.GetResolvedDeviceList(handler.WorkflowDevices), Is.EqualTo(new List<int> { cluster.Id }));
        }
    }
}
