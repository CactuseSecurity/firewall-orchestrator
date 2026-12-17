using FWO.Data;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class DeviceTypeTest
    {
        private static readonly Management kApiManagement = new() { Hostname = "manager.example.com" };
        private static readonly Management kFileManagement = new() { Hostname = "file:///tmp/config.json" };

        [TestCase(DeviceTypeIds.kFirepowerDomain, DeviceTypeIds.kFirepowerManagementCenter)]
        [TestCase(DeviceTypeIds.kPaloAltoManagement, DeviceTypeIds.kPaloAltoPanorama)]
        [TestCase(DeviceTypeIds.kCheckPointR8x, 13)]
        [TestCase(11, 12)]
        public void SubManagementTypes_HaveTheirSupermanager(int subManagementTypeId, int superManagementTypeId)
        {
            DeviceType subManagementType = new() { Id = subManagementTypeId };
            DeviceType superManagementType = new() { Id = superManagementTypeId };

            Assert.Multiple(() =>
            {
                Assert.That(subManagementType.CanHaveSupermanager(), Is.True);
                Assert.That(subManagementType.GetSupermanagerId(), Is.EqualTo(superManagementTypeId));
                Assert.That(superManagementType.CanBeSupermanager(), Is.True);
                Assert.That(superManagementType.GetManagementTypeId(), Is.EqualTo(subManagementTypeId));
            });
        }

        [TestCase(DeviceTypeIds.kFirepowerManagementCenter, DeviceTypeIds.kFirepowerGateway)]
        [TestCase(DeviceTypeIds.kPaloAltoPanorama, DeviceTypeIds.kPaloAltoFirewall)]
        public void SuperManagementTypes_HaveTheirGatewayType(int superManagementTypeId, int gatewayTypeId)
        {
            Assert.That(new DeviceType { Id = superManagementTypeId }.GetGatewayTypeId(), Is.EqualTo(gatewayTypeId));
        }

        [TestCase(DeviceTypeIds.kFirepowerManagementCenter)]
        [TestCase(DeviceTypeIds.kPaloAltoPanorama)]
        public void SuperManagementsWithoutAutodiscovery_AreNotAutodiscovered(int superManagementTypeId)
        {
            DeviceType superManagementType = new() { Id = superManagementTypeId };

            Assert.Multiple(() =>
            {
                Assert.That(superManagementType.CanBeSupermanager(), Is.True);
                Assert.That(superManagementType.CanBeAutodiscovered(kApiManagement), Is.False);
                Assert.That(superManagementType.SupportsAutodiscovery(kApiManagement), Is.False);
            });
        }

        [Test]
        public void SupportsAutodiscovery_KeepsExistingManagementTypes()
        {
            DeviceType fortiManager = new() { Id = 12 };
            DeviceType checkPointMds = new() { Id = 13 };
            DeviceType checkPointManager = new() { Id = DeviceTypeIds.kCheckPointR8x };
            DeviceType azure = new() { Id = DeviceType.kAzureManagementTypeId };
            DeviceType firepowerDomain = new() { Id = DeviceTypeIds.kFirepowerDomain };

            Assert.Multiple(() =>
            {
                Assert.That(fortiManager.SupportsAutodiscovery(kApiManagement), Is.True);
                Assert.That(fortiManager.SupportsAutodiscovery(kFileManagement), Is.True);
                Assert.That(checkPointMds.SupportsAutodiscovery(kApiManagement), Is.True);
                Assert.That(checkPointManager.SupportsAutodiscovery(kApiManagement), Is.True);
                Assert.That(checkPointManager.SupportsAutodiscovery(new Management { Hostname = "cp", SuperManagerId = 1 }), Is.False);
                Assert.That(azure.SupportsAutodiscovery(kApiManagement), Is.True);
                Assert.That(azure.SupportsAutodiscovery(kFileManagement), Is.False);
                Assert.That(firepowerDomain.SupportsAutodiscovery(kApiManagement), Is.False);
            });
        }
    }
}
