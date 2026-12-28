using FWO.Basics;
using FWO.Compliance;
using FWO.Data;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class IpProtocolCatalogTest
    {
        private static List<IpProtocol> CreateProtocols()
        {
            return
            [
                new IpProtocol { Id = GlobalConst.kAnyIpProtocolId, Name = "ANY" },
                new IpProtocol { Id = 1, Name = "ICMP" },
                new IpProtocol { Id = 6, Name = "TCP" },
                new IpProtocol { Id = 17, Name = "UDP" },
                new IpProtocol { Id = 47, Name = "GRE" },
                new IpProtocol { Id = 107, Name = "A/N" },
                new IpProtocol { Id = 132, Name = "SCTP" },
                new IpProtocol { Id = 150, Name = "Unassigned" },
                new IpProtocol { Id = 151, Name = "Unassigned" },
                new IpProtocol { Id = 152, Name = "Unassigned" }
            ];
        }

        [TestCase("6", 6)]
        [TestCase(" 17 ", 17)]
        [TestCase("TCP", 6)]
        [TestCase("tcp", 6)]
        [TestCase(" Udp ", 17)]
        [TestCase("A/N", 107)]
        [TestCase("0", 0)]
        [TestCase("255", 255)]
        public void TryResolve_ValidToken_ReturnsProtocolNumber(string token, int expectedId)
        {
            IpProtocolCatalog catalog = new(CreateProtocols());

            bool resolved = catalog.TryResolve(token, out int protocolId);

            Assert.That(resolved, Is.True);
            Assert.That(protocolId, Is.EqualTo(expectedId));
        }

        [TestCase("SSH")]
        [TestCase("")]
        [TestCase("   ")]
        [TestCase(null)]
        [TestCase("-1")]
        [TestCase("+6")]
        [TestCase("256")]
        [TestCase("ANY")]
        [TestCase("Unassigned")]
        public void TryResolve_InvalidToken_ReturnsFalse(string? token)
        {
            IpProtocolCatalog catalog = new(CreateProtocols());

            bool resolved = catalog.TryResolve(token, out _);

            Assert.That(resolved, Is.False);
        }

        [Test]
        public void TryResolve_WithoutProtocolList_ResolvesOnlyNumbers()
        {
            IpProtocolCatalog catalog = new(null);

            Assert.Multiple(() =>
            {
                Assert.That(catalog.TryResolve("6", out int protocolId), Is.True);
                Assert.That(protocolId, Is.EqualTo(6));
                Assert.That(catalog.TryResolve("TCP", out _), Is.False);
            });
        }

        [Test]
        public void GetProtocolId_ServiceWithProtocolIdOnly_ReturnsId()
        {
            IpProtocolCatalog catalog = new(CreateProtocols());
            NetworkService service = new() { ProtoId = 6 };

            Assert.That(catalog.GetProtocolId(service), Is.EqualTo(6));
        }

        [Test]
        public void GetProtocolId_ServiceWithProtocolNameOnly_ResolvesName()
        {
            IpProtocolCatalog catalog = new(CreateProtocols());
            NetworkService service = new() { Protocol = new NetworkProtocol { Id = 0, Name = "tcp" } };

            Assert.That(catalog.GetProtocolId(service), Is.EqualTo(6));
        }

        [Test]
        public void GetProtocolId_ServiceWithUnknownProtocolName_ReturnsNull()
        {
            IpProtocolCatalog catalog = new(CreateProtocols());
            NetworkService service = new() { Protocol = new NetworkProtocol { Id = 0, Name = "ssh" } };

            Assert.That(catalog.GetProtocolId(service), Is.Null);
        }

        [Test]
        public void GetProtocolId_ServiceWithProtocolObjectWithoutName_ReturnsProtocolObjectId()
        {
            IpProtocolCatalog catalog = new(CreateProtocols());
            NetworkService service = new() { Protocol = new NetworkProtocol { Id = 17 } };

            Assert.That(catalog.GetProtocolId(service), Is.EqualTo(17));
        }

        [Test]
        public void GetProtocolId_ServiceWithoutProtocol_ReturnsNull()
        {
            IpProtocolCatalog catalog = new(CreateProtocols());

            Assert.That(catalog.GetProtocolId(new NetworkService()), Is.Null);
        }

        [Test]
        public void OrderForSelection_PinsTcpUdpSctpAndOrdersOthersByName()
        {
            List<IpProtocol> ordered = IpProtocolCatalog.OrderForSelection(CreateProtocols());

            List<string> names = [.. ordered.Select(protocol => protocol.Name)];
            List<string> expectedNames = ["TCP", "UDP", "SCTP", "A/N", "GRE", "ICMP"];
            Assert.That(names, Is.EqualTo(expectedNames));
        }

        [TestCase(6, true)]
        [TestCase(17, true)]
        [TestCase(132, true)]
        [TestCase(1, false)]
        [TestCase(47, false)]
        [TestCase(GlobalConst.kAnyIpProtocolId, false)]
        public void HasPorts_OnlyTcpUdpAndSctp(int protocolId, bool expected)
        {
            Assert.That(IpProtocolCatalog.HasPorts(protocolId), Is.EqualTo(expected));
        }

        [Test]
        public void OrderForSelection_WithoutProtocols_ReturnsEmptyList()
        {
            Assert.That(IpProtocolCatalog.OrderForSelection(null), Is.Empty);
        }
    }
}
