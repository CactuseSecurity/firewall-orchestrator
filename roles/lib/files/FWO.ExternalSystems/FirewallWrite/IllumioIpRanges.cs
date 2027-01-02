using System.Text.Json.Nodes;
using FWO.Basics;

namespace FWO.ExternalSystems.FirewallWrite
{
    /// <summary>
    /// The address entries of an Illumio IP list (<c>ip_ranges</c>): a single address or CIDR block in <c>from_ip</c>, or a
    /// range from <c>from_ip</c> to <c>to_ip</c>. An entry with <c>exclusion</c> takes its addresses out of the list, so the
    /// addresses of a list are its included entries without its exclusions, as the importer imports them. FWO writes no
    /// exclusions; it keeps those it finds unless they take out addresses the list is to hold, and keeps entries it cannot read.
    /// </summary>
    public static class IllumioIpRanges
    {
        private const string kFromIp = "from_ip";
        private const string kToIp = "to_ip";
        private const string kExclusion = "exclusion";
        private const string kRanges = "ip_ranges";
        private const char kRangeSeparator = '-';

        /// <summary>The entries of an IP list: included entries and exclusions with their addresses, and entries FWO cannot read.</summary>
        /// <param name="Included">Included entries with their addresses.</param>
        /// <param name="Excluded">Exclusions with their addresses.</param>
        /// <param name="Kept">Entries that are no address, written back unchanged.</param>
        public sealed record Entries(List<(JsonObject Entry, IpInterval Interval)> Included, List<(JsonObject Entry, IpInterval Interval)> Excluded,
            List<JsonNode> Kept)
        {
            /// <summary>The addresses of the list: those of the included entries without those of the exclusions.</summary>
            public IpAddressSet AddressesWithoutExclusions()
            {
                IpAddressSet addresses = IpAddressSet.Of(Included.Select(entry => entry.Interval));
                addresses.Remove(IpAddressSet.Of(Excluded.Select(entry => entry.Interval)));
                return addresses;
            }
        }

        /// <summary>Returns the entry of an interval: a CIDR block as from_ip alone, any other range with to_ip.</summary>
        public static JsonObject ToEntry(IpInterval interval)
        {
            string formatted = IpAddressSet.Format(interval);
            int separator = formatted.IndexOf(kRangeSeparator);
            return separator < 0
                ? new JsonObject { [kFromIp] = formatted }
                : new JsonObject { [kFromIp] = formatted[..separator], [kToIp] = formatted[(separator + 1)..] };
        }

        /// <summary>
        /// Returns the entries a new IP list is created with as JSON array: the members in their order, without those
        /// already covered by an earlier member.
        /// </summary>
        public static string CreationJson(IEnumerable<IpInterval> members)
        {
            JsonArray entries = [.. CreationEntries(members).Select(interval => (JsonNode?)ToEntry(interval))];
            return entries.ToJsonString();
        }

        /// <summary>Reads the entries of an IP list as returned by the PCE.</summary>
        public static Entries Read(JsonNode ipList)
        {
            ArgumentNullException.ThrowIfNull(ipList);
            Entries entries = new([], [], []);
            foreach (JsonNode? node in ipList[kRanges] as JsonArray ?? [])
            {
                if (node is not JsonObject entry)
                {
                    continue;
                }
                bool excluded = entry[kExclusion] is JsonValue exclusion && exclusion.TryGetValue(out bool isExcluded) && isExcluded;
                if (IpAddressSet.TryParseInterval(Text(entry[kFromIp]), Text(entry[kToIp]), out IpInterval interval))
                {
                    (excluded ? entries.Excluded : entries.Included).Add((entry, interval));
                }
                else
                {
                    entries.Kept.Add(entry.DeepClone());
                }
            }
            return entries;
        }

        /// <summary>The addresses of an IP list: its included entries without its exclusions.</summary>
        public static IpAddressSet Addresses(JsonNode ipList) => Read(ipList).AddressesWithoutExclusions();

        /// <summary>
        /// Returns the entries that give an existing IP list its target addresses, or null if it already has them. The
        /// target is the members to keep (<paramref name="replace"/>, e.g. for a newly created group), else the current
        /// addresses (without the excluded ones) without the members to remove plus the members to keep. Current entries
        /// inside the target stay as they are, missing members are added as one entry each, and addresses of the target
        /// that are still not covered (the rest of an entry that was partly removed) are added as further entries.
        /// Exclusions are kept unless they take out addresses of the target.
        /// </summary>
        /// <param name="ipList">The IP list as read from the PCE.</param>
        /// <param name="keep">Members the list is to hold.</param>
        /// <param name="remove">Members the list is no longer to hold.</param>
        /// <param name="replace">True to give the list exactly the members to keep.</param>
        public static JsonArray? TargetEntries(JsonNode ipList, List<IpInterval> keep, List<IpInterval> remove, bool replace)
        {
            Entries current = Read(ipList);
            IpAddressSet currentSet = current.AddressesWithoutExclusions();
            IpAddressSet target = replace ? new IpAddressSet() : currentSet.Copy();
            target.Remove(IpAddressSet.Of(remove));
            target.Add(IpAddressSet.Of(keep));
            if (target.SetEquals(currentSet))
            {
                return null;
            }

            List<(JsonObject Entry, IpInterval Interval)> kept = [.. current.Included.Where(entry => target.Contains(entry.Interval))];
            JsonArray entries = [.. kept.Select(entry => entry.Entry.DeepClone())];
            IpAddressSet covered = IpAddressSet.Of(kept.Select(entry => entry.Interval));
            foreach (IpInterval member in keep.Where(member => !covered.Contains(member)))
            {
                entries.Add(ToEntry(member));
                covered.Add(member);
            }
            IpAddressSet rest = target.Copy();
            rest.Remove(covered);
            foreach (IpInterval interval in rest.Intervals)
            {
                entries.Add(ToEntry(interval));
            }
            foreach ((JsonObject exclusion, IpInterval _) in current.Excluded.Where(entry => !target.Overlaps(entry.Interval)))
            {
                entries.Add(exclusion.DeepClone());
            }
            foreach (JsonNode keptEntry in current.Kept)
            {
                entries.Add(keptEntry.DeepClone());
            }
            return entries;
        }

        private static List<IpInterval> CreationEntries(IEnumerable<IpInterval> members)
        {
            IpAddressSet covered = new();
            List<IpInterval> entries = [];
            foreach (IpInterval member in members.Where(member => !covered.Contains(member)))
            {
                entries.Add(member);
                covered.Add(member);
            }
            return entries;
        }

        private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text : null;
    }
}
