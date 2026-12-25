using FWO.Basics;
using FWO.ExternalSystems.FirewallWrite;
using NUnit.Framework;
using System.Text.Json.Nodes;

namespace FWO.Test
{
    /// <summary>
    /// The entries of Illumio IP lists: written as CIDR blocks or ranges, compared by their addresses without the excluded ones,
    /// exclusions kept unless they take out target addresses.
    /// </summary>
    [TestFixture]
    internal class IllumioIpRangesTest
    {
        private static readonly List<string> kReadIntervals = ["10.0.0.0/8", "192.168.1.10-192.168.1.20"];
        private static readonly List<string> kReplacedRanges = ["10.0.0.2/32", "10.0.0.3/32", "10.0.0.9/32"];
        private static readonly List<string> kModifiedRanges = ["10.0.0.1/32", "10.0.0.3/32"];
        private static readonly List<string> kSplitRanges = ["10.0.0.0/32", "10.0.0.2/31"];
        private static readonly List<string> kRestoredRanges = ["10.0.0.0/24"];
        private static readonly List<string> kExcludedIntervals = ["10.1.0.0/16"];

        private static IpInterval Interval(string notation)
        {
            Assert.That(IpAddressSet.TryParseInterval(notation, out IpInterval interval), Is.True, notation);
            return interval;
        }

        private static List<IpInterval> Intervals(params string[] notations) => [.. notations.Select(Interval)];

        private static JsonObject IpList(params JsonObject[] entries) => new() { ["ip_ranges"] = new JsonArray([.. entries]) };

        private static JsonObject Entry(string fromIp, string? toIp = null, bool exclusion = false)
        {
            JsonObject entry = new() { ["from_ip"] = fromIp, ["exclusion"] = exclusion };
            if (toIp != null)
            {
                entry["to_ip"] = toIp;
            }
            return entry;
        }

        private static List<string> Notations(JsonArray? entries) =>
            [.. entries!.Select(entry => entry!["to_ip"] is JsonNode toIp
                ? $"{entry["from_ip"]!.GetValue<string>()}-{toIp.GetValue<string>()}"
                : entry["from_ip"]!.GetValue<string>())];

        [Test]
        public void ToEntry_WritesCidrBlocksAsFromIpAndOtherRangesWithToIp()
        {
            Assert.Multiple(() =>
            {
                Assert.That(IllumioIpRanges.ToEntry(Interval("10.0.0.5")).ToJsonString(), Is.EqualTo("""{"from_ip":"10.0.0.5/32"}"""));
                Assert.That(IllumioIpRanges.ToEntry(Interval("10.0.1.0/24")).ToJsonString(), Is.EqualTo("""{"from_ip":"10.0.1.0/24"}"""));
                Assert.That(IllumioIpRanges.ToEntry(Interval("10.0.0.1-10.0.0.9")).ToJsonString(),
                    Is.EqualTo("""{"from_ip":"10.0.0.1","to_ip":"10.0.0.9"}"""));
                Assert.That(IllumioIpRanges.ToEntry(Interval("2001:db8::1-2001:db8::3")).ToJsonString(),
                    Is.EqualTo("""{"from_ip":"2001:db8::1","to_ip":"2001:db8::3"}"""));
            });
        }

        [Test]
        public void CreationJson_LeavesOutMembersCoveredByAnEarlierOne()
        {
            string json = IllumioIpRanges.CreationJson(Intervals("10.0.0.0/24", "10.0.0.5", "192.168.1.1"));

            Assert.That(json, Is.EqualTo("""[{"from_ip":"10.0.0.0/24"},{"from_ip":"192.168.1.1/32"}]"""));
        }

        [Test]
        public void Read_SplitsIncludedEntriesFromExclusionsAndUnreadableEntries()
        {
            JsonObject ipList = IpList(Entry("10.0.0.0/8"), Entry("10.1.0.0/16", exclusion: true), Entry("not-an-ip"), Entry("192.168.1.10", "192.168.1.20"));

            IllumioIpRanges.Entries entries = IllumioIpRanges.Read(ipList);

            Assert.Multiple(() =>
            {
                Assert.That(entries.Included.Select(entry => IpAddressSet.Format(entry.Interval)), Is.EqualTo(kReadIntervals));
                Assert.That(entries.Excluded.Select(entry => IpAddressSet.Format(entry.Interval)), Is.EqualTo(kExcludedIntervals));
                Assert.That(entries.Kept, Has.Count.EqualTo(1));
                Assert.That(IllumioIpRanges.Addresses(ipList).Contains(Interval("10.0.2.3")), Is.True);
                Assert.That(IllumioIpRanges.Addresses(ipList).Overlaps(Interval("10.1.2.3")), Is.False, "the importer imports a list without its excluded addresses");
            });
        }

        [Test]
        public void TargetEntries_IsNullIfTheListAlreadyHasTheAddressesInAnyNotation()
        {
            JsonObject ipList = IpList(Entry("10.0.0.0", "10.0.0.255"));

            Assert.That(IllumioIpRanges.TargetEntries(ipList, Intervals("10.0.0.0/24"), [], true), Is.Null);
        }

        [Test]
        public void TargetEntries_ReplaceGivesExactlyTheMembersAndKeepsExclusions()
        {
            JsonObject ipList = IpList(Entry("10.0.0.1/32"), Entry("10.0.0.9/32", exclusion: true));

            JsonArray? entries = IllumioIpRanges.TargetEntries(ipList, Intervals("10.0.0.2", "10.0.0.3"), [], true);

            Assert.Multiple(() =>
            {
                Assert.That(Notations(entries), Is.EqualTo(kReplacedRanges));
                Assert.That(entries![2]!["exclusion"]!.GetValue<bool>(), Is.True);
            });
        }

        [Test]
        public void TargetEntries_IsNullIfTheListWithoutItsExclusionsHasTheTarget()
        {
            JsonObject ipList = IpList(Entry("10.0.0.0/30"), Entry("10.0.0.3/32", exclusion: true));

            Assert.That(IllumioIpRanges.TargetEntries(ipList, Intervals("10.0.0.0-10.0.0.2"), [], true), Is.Null);
        }

        [Test]
        public void TargetEntries_DropsAnExclusionThatTakesOutATargetAddress()
        {
            JsonObject ipList = IpList(Entry("10.0.0.0/24"), Entry("10.0.0.5/32", exclusion: true));

            JsonArray? entries = IllumioIpRanges.TargetEntries(ipList, Intervals("10.0.0.5"), [], false);

            Assert.That(Notations(entries), Is.EqualTo(kRestoredRanges), "else the list would be requested again on every run");
        }

        [Test]
        public void TargetEntries_ModifyKeepsCurrentEntriesAndAddsAndRemovesMembers()
        {
            JsonObject ipList = IpList(Entry("10.0.0.1/32"), Entry("10.0.0.2/32"));

            JsonArray? entries = IllumioIpRanges.TargetEntries(ipList, Intervals("10.0.0.3"), Intervals("10.0.0.2"), false);

            Assert.That(Notations(entries), Is.EqualTo(kModifiedRanges));
        }

        [Test]
        public void TargetEntries_SplitsAnEntryPartlyRemoved()
        {
            JsonObject ipList = IpList(Entry("10.0.0.0/30"));

            JsonArray? entries = IllumioIpRanges.TargetEntries(ipList, [], Intervals("10.0.0.1"), false);

            Assert.That(Notations(entries), Is.EqualTo(kSplitRanges));
        }
    }
}
