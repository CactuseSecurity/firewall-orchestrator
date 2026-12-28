using FWO.Basics;
using FWO.Compliance;
using FWO.Data;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class ForbiddenServiceContentTest
    {
        private static readonly IpProtocolCatalog kCatalog = new(
        [
            new IpProtocol { Id = GlobalConst.kAnyIpProtocolId, Name = "ANY" },
            new IpProtocol { Id = 1, Name = "ICMP" },
            new IpProtocol { Id = 6, Name = "TCP" },
            new IpProtocol { Id = 17, Name = "UDP" },
            new IpProtocol { Id = 47, Name = "GRE" },
            new IpProtocol { Id = 107, Name = "A/N" }
        ]);

        private static NetworkService Service(int? protoId, int? port, int? portEnd = null, string uid = "")
        {
            return new NetworkService { Uid = uid, ProtoId = protoId, DestinationPort = port, DestinationPortEnd = portEnd };
        }

        [Test]
        public void Parse_MixedContent_SeparatesRangesUidsAndInvalidEntries()
        {
            ForbiddenServiceContent content = ForbiddenServiceContent.Parse(" 22/6, 20-23/TCP ,svc-uid,22/SSH,0/6,70000/6,30-20/6,HTTP/8080,22/A/N,,", kCatalog);
            List<ForbiddenPortRange> expectedPortRanges = [new(6, 22, 22), new(6, 20, 23)];
            List<string> expectedUids = ["svc-uid", "HTTP/8080"];
            List<string> expectedInvalidEntries = ["22/SSH", "0/6", "70000/6", "30-20/6", "22/A/N"];

            Assert.Multiple(() =>
            {
                Assert.That(content.PortRanges, Is.EqualTo(expectedPortRanges));
                Assert.That(content.Uids, Is.EquivalentTo(expectedUids));
                Assert.That(content.InvalidEntries, Is.EqualTo(expectedInvalidEntries));
                Assert.That(content.IsEmpty, Is.False);
            });
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase(" , ,")]
        public void Parse_EmptyContent_IsEmpty(string? rawContent)
        {
            ForbiddenServiceContent content = ForbiddenServiceContent.Parse(rawContent, kCatalog);

            Assert.That(content.IsEmpty, Is.True);
        }

        [TestCase(6, 22, null, true)]
        [TestCase(6, 21, 25, true)]
        [TestCase(6, 1, 1024, true)]
        [TestCase(6, null, null, true)]
        [TestCase(6, 24, 30, false)]
        [TestCase(17, 22, null, false)]
        [TestCase(null, 22, null, false)]
        public void Matches_PortRange_ChecksProtocolAndPortOverlap(int? protoId, int? port, int? portEnd, bool expected)
        {
            ForbiddenServiceContent content = ForbiddenServiceContent.Parse("20-23/6", kCatalog);

            Assert.That(content.Matches(Service(protoId, port, portEnd), kCatalog), Is.EqualTo(expected));
        }

        [Test]
        public void Matches_ProtocolNameInCriterionAndNumberInService_Matches()
        {
            ForbiddenServiceContent content = ForbiddenServiceContent.Parse("22/TCP", kCatalog);

            Assert.That(content.Matches(Service(6, 22), kCatalog), Is.True);
        }

        [Test]
        public void Matches_ProtocolNumberInCriterionAndNameInService_Matches()
        {
            ForbiddenServiceContent content = ForbiddenServiceContent.Parse("22/6", kCatalog);
            NetworkService service = new() { Protocol = new NetworkProtocol { Name = "tcp" }, DestinationPort = 22 };

            Assert.That(content.Matches(service, kCatalog), Is.True);
        }

        [Test]
        public void Matches_CanonicalAnyService_MatchesPortRanges()
        {
            ForbiddenServiceContent content = ForbiddenServiceContent.Parse("22/6", kCatalog);

            Assert.That(content.Matches(Service(GlobalConst.kAnyIpProtocolId, null), kCatalog), Is.True);
        }

        [Test]
        public void Matches_CanonicalAnyServiceWithUidsOnly_DoesNotMatch()
        {
            ForbiddenServiceContent content = ForbiddenServiceContent.Parse("svc-uid", kCatalog);

            Assert.That(content.Matches(Service(GlobalConst.kAnyIpProtocolId, null), kCatalog), Is.False);
        }

        [Test]
        public void Parse_WholeProtocolEntries_CoverAllPorts()
        {
            ForbiddenServiceContent content = ForbiddenServiceContent.Parse("*/47, * /ICMP ,*/6,*/SSH,*/A/N", kCatalog);
            List<ForbiddenPortRange> expectedPortRanges =
            [
                new(47, 0, GlobalConst.kMaxPortNumber),
                new(1, 0, GlobalConst.kMaxPortNumber),
                new(6, 0, GlobalConst.kMaxPortNumber),
                new(107, 0, GlobalConst.kMaxPortNumber)
            ];
            List<string> expectedInvalidEntries = ["*/SSH"];

            Assert.Multiple(() =>
            {
                Assert.That(content.PortRanges, Is.EqualTo(expectedPortRanges));
                Assert.That(content.InvalidEntries, Is.EqualTo(expectedInvalidEntries));
                Assert.That(content.Uids, Is.Empty);
            });
        }

        [TestCase(47, null, true)]
        [TestCase(47, 0, true)]
        [TestCase(GlobalConst.kAnyIpProtocolId, null, true)]
        [TestCase(1, null, false)]
        [TestCase(6, 22, false)]
        public void Matches_WholeProtocol_MatchesEveryServiceOfTheProtocol(int protoId, int? port, bool expected)
        {
            ForbiddenServiceContent content = ForbiddenServiceContent.Parse("*/47", kCatalog);

            Assert.That(content.Matches(Service(protoId, port), kCatalog), Is.EqualTo(expected));
        }

        [TestCase("*/47", true)]
        [TestCase("22/6", true)]
        [TestCase("20-23/TCP", true)]
        [TestCase("svc-uid", false)]
        [TestCase("HTTP/8080", false)]
        [TestCase("/6", false)]
        public void IsPortDefinition_RecognizesPortProtocolShape(string entry, bool expected)
        {
            Assert.That(ForbiddenServiceContent.IsPortDefinition(entry), Is.EqualTo(expected));
        }

        [Test]
        public void Parse_PortForProtocolWithoutPorts_IsInvalidAndMatchesNothing()
        {
            ForbiddenServiceContent content = ForbiddenServiceContent.Parse("22/ICMP,8/1,20-23/GRE", kCatalog);
            List<string> expectedInvalidEntries = ["22/ICMP", "8/1", "20-23/GRE"];

            Assert.Multiple(() =>
            {
                Assert.That(content.InvalidEntries, Is.EqualTo(expectedInvalidEntries));
                Assert.That(content.PortRanges, Is.Empty);
                Assert.That(content.Matches(Service(1, null), kCatalog), Is.False);
                Assert.That(content.Matches(Service(47, null), kCatalog), Is.False);
            });
        }

        [TestCase("22/6", ForbiddenServiceEntryError.None)]
        [TestCase(" 20-23/tcp ", ForbiddenServiceEntryError.None)]
        [TestCase("20 - 23/6", ForbiddenServiceEntryError.None)]
        [TestCase("*/47", ForbiddenServiceEntryError.None)]
        [TestCase("*/6", ForbiddenServiceEntryError.None)]
        [TestCase("*/A/N", ForbiddenServiceEntryError.None)]
        [TestCase("svc-uid", ForbiddenServiceEntryError.None)]
        [TestCase("HTTP/8080", ForbiddenServiceEntryError.None)]
        [TestCase("0/6", ForbiddenServiceEntryError.InvalidPort)]
        [TestCase("30-20/6", ForbiddenServiceEntryError.InvalidPort)]
        [TestCase("70000/SSH", ForbiddenServiceEntryError.InvalidPort)]
        [TestCase("1024-/6", ForbiddenServiceEntryError.InvalidPort)]
        [TestCase("-22/6", ForbiddenServiceEntryError.InvalidPort)]
        [TestCase("20--23/6", ForbiddenServiceEntryError.InvalidPort)]
        [TestCase("22/SSH", ForbiddenServiceEntryError.UnknownProtocol)]
        [TestCase("22/256", ForbiddenServiceEntryError.UnknownProtocol)]
        [TestCase("22/+6", ForbiddenServiceEntryError.UnknownProtocol)]
        [TestCase("*/ANY", ForbiddenServiceEntryError.UnknownProtocol)]
        [TestCase("22/ICMP", ForbiddenServiceEntryError.PortWithoutPortProtocol)]
        [TestCase("22/1", ForbiddenServiceEntryError.PortWithoutPortProtocol)]
        [TestCase("22/A/N", ForbiddenServiceEntryError.PortWithoutPortProtocol)]
        public void ValidateEntry_ReportsReason(string entry, ForbiddenServiceEntryError expected)
        {
            Assert.That(ForbiddenServiceContent.ValidateEntry(entry, kCatalog), Is.EqualTo(expected));
        }

        [Test]
        public void Matches_Uid_ComparesExactly()
        {
            ForbiddenServiceContent content = ForbiddenServiceContent.Parse("svc-uid", kCatalog);

            Assert.Multiple(() =>
            {
                Assert.That(content.Matches(Service(6, 443, uid: "svc-uid"), kCatalog), Is.True);
                Assert.That(content.Matches(Service(6, 443, uid: "SVC-UID"), kCatalog), Is.False);
                Assert.That(content.Matches(Service(6, 443), kCatalog), Is.False);
            });
        }
    }
}
