using FWO.Data;
using FWO.ExternalSystems.FirewallWrite;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    [Parallelizable]
    internal class CheckPointLoginDomainTest
    {
        private static Management Management(int deviceTypeId, string? domainUid, string? configPath) => new()
        {
            DomainUid = domainUid,
            ConfigPath = configPath,
            DeviceType = new DeviceType { Id = deviceTypeId, Name = "type" }
        };

        [TestCase(FirewallVendors.kCheckPointMds, "domain-uid", "Domain1", ExpectedResult = "domain-uid")]
        [TestCase(FirewallVendors.kCheckPointMds, "", "Domain1", ExpectedResult = "Domain1")]
        [TestCase(FirewallVendors.kCheckPointMds, null, "Domain1", ExpectedResult = "Domain1")]
        [TestCase(FirewallVendors.kCheckPointMds, "", "", ExpectedResult = "Global")]
        [TestCase(FirewallVendors.kCheckPointMds, null, null, ExpectedResult = "Global")]
        [TestCase(FirewallVendors.kCheckPointR8x, "", "", ExpectedResult = "")]
        [TestCase(FirewallVendors.kCheckPointR8x, "", "Domain1", ExpectedResult = "Domain1")]
        public string LoginDomain_IsTheDomainOfTheManagementOrGlobalForTheMdsItself(int deviceTypeId, string? domainUid, string? configPath)
        {
            return CheckPointWriteClient.LoginDomain(Management(deviceTypeId, domainUid, configPath));
        }

        [Test]
        public void LoginDomain_NeedsAManagement()
        {
            Assert.Throws<ArgumentNullException>(() => CheckPointWriteClient.LoginDomain(null!));
        }
    }
}
