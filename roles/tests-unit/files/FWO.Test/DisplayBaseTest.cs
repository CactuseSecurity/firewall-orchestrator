using NUnit.Framework;
using NUnit.Framework.Legacy;
using FWO.Basics;
using FWO.Data;
using FWO.Data.Workflow;

namespace FWO.Test
{
    [TestFixture]
    [Parallelizable]
    internal class DisplayBaseTest
    {

        static readonly string ip1 = "1.0.0.0";
        static readonly string ip2 = "1.0.0.0/32";
        static readonly string ip3 = "1.0.0.3/32";
        static readonly string ip4 = "1.0.1.3/32";
        static readonly string ip5 = "1.0.0.0/24";
        static readonly string ip6 = "1.0.0.0/31";
        static readonly string ip7 = "1.0.0.2/31";

        static readonly string ip11 = ":a:";
        static readonly string ip12 = ":a:/128";
        static readonly string ip13 = ":a:/111";

        static readonly NetworkService serv1 = new() { Name = "Serv1", DestinationPort = 1000, Protocol = new() { Id = 6, Name = "TCP" } };
        static readonly NetworkService serv2 = new() { Name = "Serv2", DestinationPort = 1000, DestinationPortEnd = 2000, Protocol = new() { Id = 17, Name = "UDP" } };
        static readonly NetworkService serv3 = new() { Name = "Serv3", Protocol = new() { Name = "ESP" } };
        static readonly NetworkService serv4 = new() { Name = "Any", Protocol = new() { Id = 0 } };
        static readonly NetworkService serv5 = new() { Name = "ALL", Protocol = new() { Id = 0 } };

        [SetUp]
        public void Initialize()
        { }

        [Test]
        public void TestGetNetmask()
        {
            ClassicAssert.AreEqual("", ip1.GetNetmask());
            ClassicAssert.AreEqual("32", ip2.GetNetmask());
            ClassicAssert.AreEqual("24", ip5.GetNetmask());
            ClassicAssert.AreEqual("", ip11.GetNetmask());
            ClassicAssert.AreEqual("111", ip13.GetNetmask());
        }

        [Test]
        public void TestAutoDetectType()
        {
            ClassicAssert.AreEqual(ObjectType.Host, IpOperations.GetObjectType(ip1, ip1));
            ClassicAssert.AreEqual(ObjectType.Host, IpOperations.GetObjectType(ip1, ip2));
            ClassicAssert.AreEqual(ObjectType.Host, IpOperations.GetObjectType(ip1, ""));
            ClassicAssert.AreEqual(ObjectType.Network, IpOperations.GetObjectType(ip2, ip3));
            ClassicAssert.AreEqual(ObjectType.IPRange, IpOperations.GetObjectType(ip2, ip4));
            ClassicAssert.AreEqual(ObjectType.Network, IpOperations.GetObjectType(ip5, ip5));
            // ClassicAssert.AreEqual(ObjectType.Network, IpOperations.GetObjectType(ip6, ip7)); // should detect this?
            ClassicAssert.AreEqual(ObjectType.IPRange, IpOperations.GetObjectType(ip6, ip7));

            ClassicAssert.AreEqual(ObjectType.Host, IpOperations.GetObjectType(ip11, ip11));
            ClassicAssert.AreEqual(ObjectType.Host, IpOperations.GetObjectType(ip11, ip12));
            ClassicAssert.AreEqual(ObjectType.Network, IpOperations.GetObjectType(ip13, ip13));
        }

        [Test]
        public void TestDisplayService()
        {
            ClassicAssert.AreEqual("Serv1 (1000/TCP)", DisplayBase.DisplayService(serv1, false).ToString());
            ClassicAssert.AreEqual("Serv2 (1000-2000/UDP)", DisplayBase.DisplayService(serv2, false).ToString());
            ClassicAssert.AreEqual("Serv3 (ESP)", DisplayBase.DisplayService(serv3, false).ToString());
            ClassicAssert.AreEqual("NewName (1000/TCP)", DisplayBase.DisplayService(serv1, false, "NewName").ToString());
            ClassicAssert.AreEqual("1000-2000/UDP", DisplayBase.DisplayService(serv2, true).ToString());
            ClassicAssert.AreEqual("ESP", DisplayBase.DisplayService(serv3, true).ToString());
            ClassicAssert.AreEqual("Any", DisplayBase.DisplayService(serv4, false).ToString());
            ClassicAssert.AreEqual("ALL", DisplayBase.DisplayService(serv5, true).ToString());
        }

        [Test]
        public void TestDisplayWorkflowServiceWithoutProtocolDoesNotUseProtocolZero()
        {
            NwServiceElement service = new()
            {
                Name = "service-group-member",
                Port = 53,
                ProtoId = 0,
                HasProtocol = false
            };
            List<IpProtocol> protocols = [new IpProtocol { Id = 0, Name = "HOPOPT" }];

            Assert.That(DisplayBase.DisplayService(service, protocols), Is.EqualTo(""));
        }

        [TestCase("10.0.0.1", "10.0.0.1", ObjectType.Group, false, "")]
        [TestCase("", "", ObjectType.Host, false, "")]
        [TestCase("no-ip", "no-ip", ObjectType.Host, false, "")]
        [TestCase("10.0.0.1", "::1", ObjectType.IPRange, false, "")]
        [TestCase("10.0.0.1/32", "10.0.0.1/32", ObjectType.Host, false, "10.0.0.1")]
        [TestCase("10.0.0.1", "", ObjectType.Host, true, " (10.0.0.1)")]
        [TestCase("10.0.0.1", "10.0.0.5", ObjectType.IPRange, true, " (10.0.0.1-10.0.0.5)")]
        [TestCase("10.0.0.0", "10.0.0.255", ObjectType.Network, false, "10.0.0.0/24")]
        [TestCase("10.0.0.255", "10.0.0.0", ObjectType.Network, false, "10.0.0.0/24")]
        [TestCase("10.0.0.1", "10.0.0.5", ObjectType.Network, false, "10.0.0.1-10.0.0.5")]
        [TestCase("10.0.0.0/24", "10.0.0.0/24", ObjectType.Network, true, " (10.0.0.0/24)")]
        public void DisplayIpFormatsByObjectType(string ip1, string ip2, string nwObjType, bool inBrackets, string expected)
        {
            Assert.That(DisplayBase.DisplayIp(ip1, ip2, nwObjType, inBrackets), Is.EqualTo(expected));
        }

        [TestCase("no-ip", "no-ip", false, "")]
        [TestCase("10.0.0.1/32", "10.0.0.1/32", false, "10.0.0.1")]
        [TestCase("10.0.0.1", "", true, " (10.0.0.1)")]
        [TestCase("10.0.0.1/32", "10.0.0.5/32", true, " (10.0.0.1-10.0.0.5)")]
        [TestCase("10.0.0.0/32", "10.0.0.255/32", false, "10.0.0.0-10.0.0.255")]
        [TestCase("10.0.0.0/24", "10.0.0.0/24", false, "10.0.0.0/24")]
        public void DisplayIpRangeFormatsByObjectType(string ip1, string ip2, bool inBrackets, string expected)
        {
            Assert.That(DisplayBase.DisplayIpRange(ip1, ip2, inBrackets), Is.EqualTo(expected));
        }

        [TestCase("server1", "10.0.0.1/32", "10.0.0.1/32", "server1")]
        [TestCase("", "10.0.0.1/32", "10.0.0.1/32", "10.0.0.1")]
        [TestCase(" ", "10.0.0.1/32", "", "10.0.0.1")]
        [TestCase(null, "10.0.0.1/32", "10.0.0.5/32", "10.0.0.1-10.0.0.5")]
        [TestCase("", null, null, "")]
        public void DisplayNameOrIpFallsBackToIp(string? name, string? ip, string? ipEnd, string expected)
        {
            NetworkObject networkObject = new() { Name = name!, IP = ip, IpEnd = ipEnd };

            Assert.That(DisplayBase.DisplayNameOrIp(networkObject), Is.EqualTo(expected));
        }

        [TestCase("10.0.0.1", "::1")]
        [TestCase("::1", "10.0.0.1")]
        public void DisplayIpRangeIsEmptyForMixedIpFamilies(string ip1, string ip2)
        {
            Assert.That(DisplayBase.DisplayIpRange(ip1, ip2), Is.EqualTo(""));
            Assert.That(DisplayBase.DisplayIpRange(ip1, ip2), Is.EqualTo(DisplayBase.DisplayIp(ip1, ip2)));
        }

        [TestCase("::1", "", "::1")]
        [TestCase("2001:db8::1/128", "2001:db8::5/128", "2001:db8::1-2001:db8::5")]
        public void DisplayIpRangeFormatsIpv6(string ip1, string ip2, string expected)
        {
            Assert.That(DisplayBase.DisplayIpRange(ip1, ip2), Is.EqualTo(expected));
        }

        [Test]
        public void DisplayIpRangeDoesNotThrowForAnInvalidEndIp()
        {
            Assert.That(() => DisplayBase.DisplayIpRange("10.0.0.1", "10.0.0.x", true), Throws.Nothing);
        }

        [TestCase(true, " (10.0.0.1-10.0.0.x)")]
        [TestCase(false, "10.0.0.1-10.0.0.x")]
        public void DisplayIpRangeShowsAnInvalidEndIpUnformattedWithBothBrackets(bool inBrackets, string expected)
        {
            Assert.That(DisplayBase.DisplayIpRange("10.0.0.1", "10.0.0.x", inBrackets), Is.EqualTo(expected));
        }

        // an end ip of no known family is shown unformatted for both families, not rejected as a mixed pair
        [TestCase("10.0.0.1", "garbage", "10.0.0.1-garbage")]
        [TestCase("2001:db8::1", "garbage", "2001:db8::1-garbage")]
        public void DisplayIpRangeShowsAnUnparsableEndIpUnformattedForBothFamilies(string ip1, string ip2, string expected)
        {
            Assert.That(DisplayBase.DisplayIpRange(ip1, ip2), Is.EqualTo(expected));
        }

        [Test]
        public void DisplayIpRangeTreatsAnIpv4MappedIpv6EndAsIpv6()
        {
            Assert.That(DisplayBase.DisplayIpRange("::ffff:10.0.0.1", "::ffff:10.0.0.5"), Is.EqualTo("::ffff:10.0.0.1-::ffff:10.0.0.5"));
        }
    }
}
