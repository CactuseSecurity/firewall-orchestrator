using FWO.Data;
using System.Collections.Immutable;
using System.Globalization;

namespace FWO.Compliance
{
    /// <summary>
    /// Resolves IP protocol tokens of compliance criteria and protocols of services to IP protocol numbers, so that a
    /// protocol given by name (e.g. TCP) and one given by number (e.g. 6) compare equal.
    /// </summary>
    public sealed class IpProtocolCatalog
    {
        /// <summary>
        /// Lowest valid IP protocol number.
        /// </summary>
        public const int kMinProtocolNumber = 0;

        /// <summary>
        /// Highest valid IP protocol number.
        /// </summary>
        public const int kMaxProtocolNumber = 255;

        /// <summary>
        /// Name of the protocol numbers that IANA has not assigned. It is used for many numbers and therefore names none.
        /// </summary>
        public const string kUnassignedProtocolName = "Unassigned";

        private const int kTcpProtocolId = 6;
        private const int kUdpProtocolId = 17;
        private const int kSctpProtocolId = 132;

        /// <summary>
        /// Protocols whose services are told apart by ports. A forbidden service entry for them needs a port, and they
        /// are listed first in selections, in this order.
        /// </summary>
        private static readonly ImmutableArray<int> kPortProtocolIds = [kTcpProtocolId, kUdpProtocolId, kSctpProtocolId];

        private readonly Dictionary<string, int> _protocolIdsByName = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Creates the catalog from the IP protocols of the database. Names used by more than one protocol are ignored,
        /// as they do not name a single protocol.
        /// </summary>
        /// <param name="protocols">IP protocols, usually from stm_ip_proto.</param>
        public IpProtocolCatalog(IEnumerable<IpProtocol>? protocols)
        {
            HashSet<string> ambiguousNames = new(StringComparer.OrdinalIgnoreCase);

            foreach (IpProtocol protocol in (protocols ?? []).Where(IsSelectableNumber))
            {
                string name = protocol.Name.Trim();
                if (string.IsNullOrEmpty(name) || ambiguousNames.Contains(name))
                {
                    continue;
                }

                if (!_protocolIdsByName.TryAdd(name, protocol.Id))
                {
                    _protocolIdsByName.Remove(name);
                    ambiguousNames.Add(name);
                }
            }
        }

        /// <summary>
        /// Resolves a protocol token to an IP protocol number. A token is either a number from 0 to 255, written with
        /// digits only, or the name of a protocol (case is ignored).
        /// </summary>
        /// <param name="token">Protocol token, e.g. "6" or "TCP".</param>
        /// <param name="protocolId">Resolved IP protocol number.</param>
        /// <returns>True if the token names exactly one IP protocol.</returns>
        public bool TryResolve(string? token, out int protocolId)
        {
            protocolId = 0;
            string trimmedToken = token?.Trim() ?? "";

            if (trimmedToken.Length == 0)
            {
                return false;
            }

            if (int.TryParse(trimmedToken, NumberStyles.None, CultureInfo.InvariantCulture, out int parsedId))
            {
                protocolId = parsedId;
                return IsSelectableNumber(parsedId);
            }

            return _protocolIdsByName.TryGetValue(trimmedToken, out protocolId);
        }

        /// <summary>
        /// Returns the IP protocol number of a service: its protocol id if set, else the number its protocol name stands for.
        /// </summary>
        /// <param name="service">Service whose protocol is requested.</param>
        /// <returns>The IP protocol number, or null if the service has no known protocol.</returns>
        public int? GetProtocolId(NetworkService service)
        {
            if (service.ProtoId.HasValue)
            {
                return service.ProtoId.Value;
            }

            if (service.Protocol == null)
            {
                return null;
            }

            if (string.IsNullOrWhiteSpace(service.Protocol.Name))
            {
                return service.Protocol.Id;
            }

            return TryResolve(service.Protocol.Name, out int protocolId) ? protocolId : null;
        }

        /// <summary>
        /// Orders protocols for a selection: TCP, UDP and SCTP first, then all others by name. Protocols without a valid
        /// number (e.g. ANY) and unassigned numbers are left out.
        /// </summary>
        /// <param name="protocols">IP protocols, usually from stm_ip_proto.</param>
        /// <returns>The selectable protocols in display order.</returns>
        public static List<IpProtocol> OrderForSelection(IEnumerable<IpProtocol>? protocols)
        {
            List<IpProtocol> selectableProtocols = [.. (protocols ?? [])
                .Where(IsSelectableNumber)
                .Where(protocol => !string.IsNullOrWhiteSpace(protocol.Name))
                .Where(protocol => !string.Equals(protocol.Name.Trim(), kUnassignedProtocolName, StringComparison.OrdinalIgnoreCase))
                .DistinctBy(protocol => protocol.Id)];

            List<IpProtocol> pinnedProtocols = [.. kPortProtocolIds
                .Select(pinnedId => selectableProtocols.FirstOrDefault(protocol => protocol.Id == pinnedId))
                .OfType<IpProtocol>()];

            List<IpProtocol> otherProtocols = [.. selectableProtocols
                .Where(protocol => !kPortProtocolIds.Contains(protocol.Id))
                .OrderBy(protocol => protocol.Name, StringComparer.OrdinalIgnoreCase)];

            return [.. pinnedProtocols, .. otherProtocols];
        }

        /// <summary>
        /// Checks whether services of a protocol are told apart by ports (TCP, UDP, SCTP). A forbidden service entry for
        /// such a protocol needs a port; for every other protocol it forbids the protocol as a whole.
        /// </summary>
        /// <param name="protocolId">IP protocol number.</param>
        public static bool HasPorts(int protocolId)
        {
            return kPortProtocolIds.Contains(protocolId);
        }

        private static bool IsSelectableNumber(IpProtocol protocol)
        {
            return IsSelectableNumber(protocol.Id);
        }

        private static bool IsSelectableNumber(int protocolId)
        {
            return protocolId is >= kMinProtocolNumber and <= kMaxProtocolNumber;
        }
    }
}
