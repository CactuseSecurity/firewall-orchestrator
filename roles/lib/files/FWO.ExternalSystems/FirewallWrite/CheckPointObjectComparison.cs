using FWO.Basics;
using FWO.Basics.Comparer;
using FWO.Data.DeviceSpecificSettings;
using NetTools;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;

namespace FWO.ExternalSystems.FirewallWrite
{
    /// <summary>
    /// Compares an object a Check Point create call should create with the object of the same name read from the
    /// management: hosts, networks and address ranges must have the requested addresses, a group or service group the
    /// requested members, a service the requested ports or protocol without protocol type, a time object the requested
    /// period every day and all day. Missing or unreadable values never count as equal.
    /// </summary>
    public static class CheckPointObjectComparison
    {
        private const int kBitsPerByte = 8;
        private const string kDateTimeFormat = "dd-MMM-yyyy HH:mm";
        private const string kDailyRecurrence = "Daily";
        private const string kStartNow = "start-now";
        private const string kEndNever = "end-never";

        /// <summary>Whether the existing object is the one the create operation requests; false for operations without comparison.</summary>
        /// <param name="operation">The create operation.</param>
        /// <param name="requested">Body of the create call.</param>
        /// <param name="existing">Answer of the show call of the object of the same name.</param>
        public static bool Matches(FirewallWriteOperation operation, JsonNode? requested, JsonNode? existing) => operation switch
        {
            FirewallWriteOperation.HostCreate or FirewallWriteOperation.Ipv6HostCreate => HostMatches(requested, existing),
            FirewallWriteOperation.NetworkCreate or FirewallWriteOperation.Ipv6NetworkCreate => NetworkMatches(requested, existing),
            FirewallWriteOperation.AddressRangeCreate or FirewallWriteOperation.Ipv6AddressRangeCreate => AddressRangeMatches(requested, existing),
            FirewallWriteOperation.GroupCreate or FirewallWriteOperation.ServiceGroupCreate => GroupMatches(requested, existing),
            FirewallWriteOperation.ServiceCreate => ServiceMatches(requested, existing),
            FirewallWriteOperation.ProtocolServiceCreate => ProtocolServiceMatches(requested, existing),
            FirewallWriteOperation.TimeCreate => TimeMatches(requested, existing),
            _ => false
        };

        /// <summary>
        /// Whether the existing TCP or UDP service has the requested port or port range and no protocol type: a service
        /// with a protocol type (e.g. HTTP) inspects the traffic and is not the plain service requested.
        /// </summary>
        /// <param name="requested">Body of the add-service-tcp or add-service-udp call.</param>
        /// <param name="existing">Answer of the matching show call.</param>
        public static bool ServiceMatches(JsonNode? requested, JsonNode? existing)
        {
            string? requestedPort = Text(requested, "port");
            string? existingPort = Text(existing, "port");
            return requestedPort != null && existingPort != null && requestedPort.Trim() == existingPort.Trim() && Text(existing, "protocol") == null;
        }

        /// <summary>Whether the existing service of another protocol matches the requested IP protocol.</summary>
        /// <param name="requested">Body of the add-service-other call.</param>
        /// <param name="existing">Answer of show-service-other.</param>
        public static bool ProtocolServiceMatches(JsonNode? requested, JsonNode? existing)
        {
            int? requestedProtocol = Number(requested, "ip-protocol");
            return requestedProtocol != null && requestedProtocol == Number(existing, "ip-protocol");
        }

        /// <summary>
        /// Whether the existing time object has the requested start and end (or starts now, ends never) and applies every
        /// day and all day: a time object with recurrence or hour ranges is not the one requested.
        /// </summary>
        /// <param name="requested">Body of the add-time call.</param>
        /// <param name="existing">Answer of show-time.</param>
        public static bool TimeMatches(JsonNode? requested, JsonNode? existing)
        {
            if (requested == null || existing == null || !AppliesAllTheTime(existing))
            {
                return false;
            }
            return SameBoundary(requested, existing, kStartNow, "start") && SameBoundary(requested, existing, kEndNever, "end");
        }

        /// <summary>Whether a time object has no recurrence other than daily and no enabled hour range.</summary>
        private static bool AppliesAllTheTime(JsonNode existing)
        {
            string? pattern = Text(existing["recurrence"], "pattern");
            bool everyDay = pattern == null || pattern.Equals(kDailyRecurrence, StringComparison.OrdinalIgnoreCase);
            bool allDay = existing["hours-ranges"] is not JsonArray ranges || ranges.All(range => Flag(range, "enabled") != true);
            return everyDay && allDay;
        }

        /// <summary>
        /// Whether start (or end) of two time objects are the same: both start now (end never), or both have the same
        /// date and time to the minute.
        /// </summary>
        private static bool SameBoundary(JsonNode requested, JsonNode existing, string openFlag, string boundary)
        {
            bool? requestedOpen = Flag(requested, openFlag);
            bool? existingOpen = Flag(existing, openFlag);
            if (requestedOpen == null || existingOpen == null || requestedOpen != existingOpen)
            {
                return false;
            }
            if (requestedOpen.Value)
            {
                return true;
            }
            DateTime? requestedMoment = Moment(requested[boundary]);
            return requestedMoment != null && requestedMoment == Moment(existing[boundary]);
        }

        /// <summary>
        /// The moment of a start or end, to the minute: from "iso-8601" as Check Point answers it, else from "date"
        /// ("15-Dec-2026") and "time" ("23:59") as the call body gives it. Null if it cannot be read.
        /// </summary>
        private static DateTime? Moment(JsonNode? boundary)
        {
            string? iso = Text(boundary, "iso-8601");
            if (iso != null && DateTime.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime parsed))
            {
                return new DateTime(parsed.Year, parsed.Month, parsed.Day, parsed.Hour, parsed.Minute, 0, DateTimeKind.Unspecified);
            }
            string? date = Text(boundary, "date");
            string? time = Text(boundary, "time");
            return date != null && time != null
                && DateTime.TryParseExact($"{date} {time}", kDateTimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime exact)
                ? exact
                : null;
        }

        /// <summary>A boolean property, given as JSON boolean or as text "true"/"false"; null if it is missing or no boolean.</summary>
        private static bool? Flag(JsonNode? node, string propertyName)
        {
            if (node?[propertyName] is not JsonValue value)
            {
                return null;
            }
            if (value.TryGetValue(out bool flag))
            {
                return flag;
            }
            return value.TryGetValue(out string? text) && bool.TryParse(text, out bool parsed) ? parsed : null;
        }

        /// <summary>Whether the existing host has the requested address.</summary>
        /// <param name="requested">Body of the add-host call.</param>
        /// <param name="existing">Answer of show-host.</param>
        public static bool HostMatches(JsonNode? requested, JsonNode? existing)
        {
            IPAddress? requestedAddress = ParseAddress(Text(requested, "ip-address"));
            IPAddress? existingAddress = ParseAddress(Text(existing, "ipv4-address") ?? Text(existing, "ipv6-address"));
            return requestedAddress != null && existingAddress != null && new IPAdressComparer().Compare(existingAddress, requestedAddress) == 0;
        }

        /// <summary>Whether the existing network has the requested subnet and mask length.</summary>
        /// <param name="requested">Body of the add-network call.</param>
        /// <param name="existing">Answer of show-network.</param>
        public static bool NetworkMatches(JsonNode? requested, JsonNode? existing)
        {
            IPAddress? requestedSubnet = ParseAddress(Text(requested, "subnet"));
            int? requestedMaskLength = Number(requested, "mask-length");
            if (requestedSubnet == null || requestedMaskLength == null || existing == null)
            {
                return false;
            }
            bool isIpv6 = requestedSubnet.AddressFamily == AddressFamily.InterNetworkV6;
            IPAddress? existingSubnet = ParseAddress(isIpv6 ? Text(existing, "subnet6") : Text(existing, "subnet4") ?? Text(existing, "subnet"));
            int? existingMaskLength = isIpv6 ? Number(existing, "mask-length6") : Number(existing, "mask-length4") ?? Number(existing, "mask-length");
            if (!isIpv6 && existingMaskLength == null)
            {
                existingMaskLength = PrefixLength(ParseAddress(Text(existing, "subnet-mask")));
            }
            return existingSubnet != null && existingMaskLength == requestedMaskLength
                && new IPAdressComparer().Compare(existingSubnet, requestedSubnet) == 0;
        }

        /// <summary>Whether the existing address range has the requested first and last address.</summary>
        /// <param name="requested">Body of the add-address-range call.</param>
        /// <param name="existing">Answer of show-address-range.</param>
        public static bool AddressRangeMatches(JsonNode? requested, JsonNode? existing)
        {
            IPAddress? requestedFirst = ParseAddress(Text(requested, "ip-address-first"));
            IPAddress? requestedLast = ParseAddress(Text(requested, "ip-address-last"));
            IPAddress? existingFirst = ParseAddress(Text(existing, "ipv4-address-first") ?? Text(existing, "ipv6-address-first") ?? Text(existing, "ip-address-first"));
            IPAddress? existingLast = ParseAddress(Text(existing, "ipv4-address-last") ?? Text(existing, "ipv6-address-last") ?? Text(existing, "ip-address-last"));
            if (requestedFirst == null || requestedLast == null || existingFirst == null || existingLast == null)
            {
                return false;
            }
            IPAddressRange requestedRange = new(requestedFirst, requestedLast);
            IPAddressRange existingRange = new(existingFirst, existingLast);
            return new IPAddressRangeComparer().Compare(existingRange, requestedRange) == 0;
        }

        /// <summary>
        /// Whether the existing group has exactly the requested members, compared by name regardless of case and order.
        /// A group of the same name with other members is not the requested one, so its members are not taken over.
        /// </summary>
        /// <param name="requested">Body of the add-group call.</param>
        /// <param name="existing">Answer of show-group.</param>
        public static bool GroupMatches(JsonNode? requested, JsonNode? existing)
        {
            HashSet<string>? requestedMembers = MemberNames(requested);
            HashSet<string>? existingMembers = MemberNames(existing);
            return requestedMembers != null && existingMembers != null && requestedMembers.SetEquals(existingMembers);
        }

        /// <summary>
        /// The names of the members of a group: plain names in a call body, member objects with a name in a show-group
        /// answer. Null if the members cannot be read.
        /// </summary>
        private static HashSet<string>? MemberNames(JsonNode? group)
        {
            if (group?["members"] is not JsonArray members)
            {
                return null;
            }
            HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
            foreach (JsonNode? member in members)
            {
                string? name = member is JsonObject memberObject ? Text(memberObject, "name") : Text(member);
                if (name == null)
                {
                    return null;
                }
                names.Add(name);
            }
            return names;
        }

        /// <summary>The text of a JSON value; null if it is no non-empty string.</summary>
        private static string? Text(JsonNode? node)
        {
            return node is JsonValue value && value.TryGetValue(out string? text) && !string.IsNullOrWhiteSpace(text) ? text : null;
        }

        /// <summary>The text of a JSON property; null if it is missing or no non-empty string.</summary>
        private static string? Text(JsonNode? node, string propertyName)
        {
            return node?[propertyName] is JsonValue value && value.TryGetValue(out string? text) && !string.IsNullOrWhiteSpace(text) ? text : null;
        }

        /// <summary>The integer of a JSON property, given as number or as text; null if it is missing or no integer.</summary>
        private static int? Number(JsonNode? node, string propertyName)
        {
            if (node?[propertyName] is not JsonValue value)
            {
                return null;
            }
            if (value.TryGetValue(out int number))
            {
                return number;
            }
            return value.TryGetValue(out string? text) && int.TryParse(text, out int parsed) ? parsed : null;
        }

        /// <summary>The IP address of a text, without a netmask suffix; null if it is no valid address.</summary>
        private static IPAddress? ParseAddress(string? text)
        {
            return text != null && IPAddress.TryParse(text.StripOffNetmask(), out IPAddress? address) ? address : null;
        }

        /// <summary>The prefix length of a subnet mask as the number of its set bits, e.g. 24 for 255.255.255.0; null without mask.</summary>
        private static int? PrefixLength(IPAddress? subnetMask)
        {
            if (subnetMask == null)
            {
                return null;
            }
            int prefixLength = 0;
            foreach (byte maskByte in subnetMask.GetAddressBytes())
            {
                for (int bit = 0; bit < kBitsPerByte; bit++)
                {
                    prefixLength += (maskByte >> bit) & 1;
                }
            }
            return prefixLength;
        }
    }
}
