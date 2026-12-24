using FWO.Data;
using FWO.Data.Modelling;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Tests the names generated for services from protocol and ports, shared by the modelling and the firewall write
    /// library: named protocols for TCP, UDP, ICMP and ESP, numbers for all others.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class ServiceNamingTest
    {
        private const int kIcmp = 1;
        private const int kTcp = 6;
        private const int kUdp = 17;
        private const int kGre = 47;
        private const int kEsp = 50;

        [TestCase(kTcp, 8080, null, "tcp_8080")]
        [TestCase(kTcp, 443, 443, "tcp_443")]
        [TestCase(kUdp, 1000, 1010, "udp_1000-1010")]
        [TestCase(kIcmp, null, null, "icmp_all")]
        [TestCase(kEsp, null, null, "esp_all")]
        [TestCase(kGre, null, null, "47_all")]
        [TestCase(null, null, null, "0_all")]
        public void GeneratedName_IsBuiltFromProtocolAndPorts(int? protoId, int? port, int? portEnd, string expected)
        {
            Assert.That(ServiceNaming.GeneratedName(protoId, port, portEnd), Is.EqualTo(expected));
        }

        [Test]
        public void GeneratedName_OfAModelledService_IgnoresItsModelledName()
        {
            ModellingService service = new() { Name = "ChrisSSH", ProtoId = kTcp, Port = 22, Protocol = new() { Id = kTcp, Name = "TCP" } };

            Assert.That(ServiceNaming.GeneratedName(service), Is.EqualTo("tcp_22"));
        }

        [Test]
        public void GeneratedName_OfAModelledService_TakesTheProtocolNumberNotItsName()
        {
            ModellingService gre = new() { Name = "gre", ProtoId = null, Protocol = new() { Id = kGre, Name = "GRE" } };

            Assert.That(ServiceNaming.GeneratedName(gre), Is.EqualTo("47_all"));
        }
    }
}
