using FWO.Basics;
using FWO.Data;
using System.Globalization;

namespace FWO.Compliance
{
    /// <summary>
    /// Parsed content of a forbidden service criterion: a comma-separated list of service UIDs and port/protocol
    /// definitions ("22/6", "20-23/TCP", "*/47" for a whole protocol).
    /// </summary>
    public sealed class ForbiddenServiceContent
    {
        /// <summary>
        /// Port part that stands for all ports, i.e. the protocol as a whole.
        /// </summary>
        public const string kAllPortsToken = "*";

        private const char kEntrySeparator = ',';
        private const char kProtocolSeparator = '/';
        private const char kPortRangeSeparator = '-';
        private const int kMinPortNumber = 1;
        private const int kLowestPortOfWholeProtocol = 0;

        /// <summary>
        /// Valid port/protocol definitions.
        /// </summary>
        public List<ForbiddenPortRange> PortRanges { get; } = [];

        /// <summary>
        /// Service UIDs, compared exactly with the UIDs of imported services.
        /// </summary>
        public HashSet<string> Uids { get; } = new(StringComparer.Ordinal);

        /// <summary>
        /// Port/protocol definitions that cannot be evaluated: invalid ports, an unknown protocol, or a port for a
        /// protocol without ports.
        /// </summary>
        public List<string> InvalidEntries { get; } = [];

        /// <summary>
        /// True if the content holds no entry at all.
        /// </summary>
        public bool IsEmpty => PortRanges.Count == 0 && Uids.Count == 0 && InvalidEntries.Count == 0;

        /// <summary>
        /// Parses the content of a forbidden service criterion. An entry whose part before the first slash consists of a
        /// port or port range is a port/protocol definition; every other entry is a service UID.
        /// </summary>
        /// <param name="content">Criterion content.</param>
        /// <param name="protocolCatalog">Catalog resolving protocol names and numbers.</param>
        /// <returns>The parsed content.</returns>
        public static ForbiddenServiceContent Parse(string? content, IpProtocolCatalog protocolCatalog)
        {
            ForbiddenServiceContent parsedContent = new();
            List<string> entries = [.. (content ?? "").Split(kEntrySeparator)
                .Select(entry => entry.Trim())
                .Where(entry => entry.Length > 0)];

            foreach (string entry in entries)
            {
                if (!IsPortDefinition(entry))
                {
                    parsedContent.Uids.Add(entry);
                }
                else if (ParsePortDefinition(entry, protocolCatalog, out ForbiddenPortRange portRange) == ForbiddenServiceEntryError.None)
                {
                    parsedContent.PortRanges.Add(portRange);
                }
                else
                {
                    parsedContent.InvalidEntries.Add(entry);
                }
            }

            return parsedContent;
        }

        /// <summary>
        /// Checks a single entry the way <see cref="Parse"/> does. Service UIDs are always valid.
        /// </summary>
        /// <param name="entry">Entry of the criterion content.</param>
        /// <param name="protocolCatalog">Catalog resolving protocol names and numbers.</param>
        /// <returns>Why the entry cannot be evaluated, or <see cref="ForbiddenServiceEntryError.None"/>.</returns>
        public static ForbiddenServiceEntryError ValidateEntry(string entry, IpProtocolCatalog protocolCatalog)
        {
            string trimmedEntry = entry.Trim();
            return IsPortDefinition(trimmedEntry)
                ? ParsePortDefinition(trimmedEntry, protocolCatalog, out _)
                : ForbiddenServiceEntryError.None;
        }

        /// <summary>
        /// Checks whether a service is forbidden by this content: by its UID, or by protocol and destination ports.
        /// The canonical any service matches every port/protocol definition, a service without destination port
        /// stands for all ports of its protocol.
        /// </summary>
        /// <param name="service">Service to check.</param>
        /// <param name="protocolCatalog">Catalog resolving the protocol of the service.</param>
        /// <returns>True if the service is forbidden.</returns>
        public bool Matches(NetworkService service, IpProtocolCatalog protocolCatalog)
        {
            if (!string.IsNullOrEmpty(service.Uid) && Uids.Contains(service.Uid))
            {
                return true;
            }

            if (PortRanges.Count == 0)
            {
                return false;
            }

            if (IsCanonicalAnyService(service))
            {
                return true;
            }

            int? serviceProtocolId = protocolCatalog.GetProtocolId(service);
            if (serviceProtocolId == null)
            {
                return false;
            }

            return PortRanges.Any(portRange => portRange.Matches(serviceProtocolId.Value, service.DestinationPort, service.DestinationPortEnd));
        }

        /// <summary>
        /// Checks whether an entry is meant as port/protocol definition: the part before the first slash holds only a
        /// port, a port range or the all ports token.
        /// </summary>
        /// <param name="entry">Trimmed entry.</param>
        public static bool IsPortDefinition(string entry)
        {
            int separatorIndex = entry.IndexOf(kProtocolSeparator);
            if (separatorIndex <= 0)
            {
                return false;
            }

            string portPart = entry[..separatorIndex];
            if (portPart.Trim() == kAllPortsToken)
            {
                return true;
            }

            bool hasDigit = portPart.Any(char.IsDigit);
            bool hasOnlyPortCharacters = portPart.All(character => char.IsDigit(character) || character == kPortRangeSeparator || char.IsWhiteSpace(character));
            return hasDigit && hasOnlyPortCharacters;
        }

        /// <summary>
        /// Parses a definition in the form port/protocol, start-end/protocol or */protocol for the protocol as a whole.
        /// The protocol is a number or a name. Only TCP, UDP and SCTP take a port; every other protocol is forbidden as
        /// a whole with */protocol.
        /// </summary>
        /// <param name="entry">Entry that has the shape of a port/protocol definition.</param>
        /// <param name="protocolCatalog">Catalog resolving the protocol token.</param>
        /// <param name="portRange">Parsed definition.</param>
        /// <returns>Why the entry cannot be evaluated, or <see cref="ForbiddenServiceEntryError.None"/>.</returns>
        private static ForbiddenServiceEntryError ParsePortDefinition(string entry, IpProtocolCatalog protocolCatalog, out ForbiddenPortRange portRange)
        {
            portRange = default;
            int separatorIndex = entry.IndexOf(kProtocolSeparator);
            string portPart = entry[..separatorIndex];
            string protocolPart = entry[(separatorIndex + 1)..];

            if (!TryParsePorts(portPart, out int rangeStart, out int rangeEnd))
            {
                return ForbiddenServiceEntryError.InvalidPort;
            }

            if (!protocolCatalog.TryResolve(protocolPart, out int protocolId))
            {
                return ForbiddenServiceEntryError.UnknownProtocol;
            }

            bool isWholeProtocol = portPart.Trim() == kAllPortsToken;
            if (!isWholeProtocol && !IpProtocolCatalog.HasPorts(protocolId))
            {
                return ForbiddenServiceEntryError.PortWithoutPortProtocol;
            }

            portRange = new ForbiddenPortRange(protocolId, rangeStart, rangeEnd);
            return ForbiddenServiceEntryError.None;
        }

        /// <summary>
        /// Parses a port or a port range with ports from 1 to the maximum port number.
        /// </summary>
        /// <param name="portPart">Port or port range.</param>
        /// <param name="rangeStart">First port.</param>
        /// <param name="rangeEnd">Last port.</param>
        private static bool TryParsePorts(string portPart, out int rangeStart, out int rangeEnd)
        {
            rangeStart = 0;
            rangeEnd = 0;

            if (portPart.Trim() == kAllPortsToken)
            {
                rangeStart = kLowestPortOfWholeProtocol;
                rangeEnd = GlobalConst.kMaxPortNumber;
                return true;
            }

            // Empty parts are kept, so that "1024-", "-22" and "20--23" are rejected instead of read as other ports.
            string[] ports = portPart.Split(kPortRangeSeparator, StringSplitOptions.TrimEntries);

            if (ports.Length is < 1 or > 2
                || !int.TryParse(ports[0], NumberStyles.None, CultureInfo.InvariantCulture, out rangeStart)
                || !int.TryParse(ports[^1], NumberStyles.None, CultureInfo.InvariantCulture, out rangeEnd))
            {
                return false;
            }

            return IsValidPort(rangeStart) && IsValidPort(rangeEnd) && rangeStart <= rangeEnd;
        }

        private static bool IsValidPort(int port)
        {
            return port is >= kMinPortNumber and <= GlobalConst.kMaxPortNumber;
        }

        /// <summary>
        /// Determines whether a service represents the imported, protocol-agnostic ANY service.
        /// </summary>
        /// <param name="service">Service to evaluate.</param>
        private static bool IsCanonicalAnyService(NetworkService service)
        {
            return (service.ProtoId ?? service.Protocol?.Id) == GlobalConst.kAnyIpProtocolId
                && service.DestinationPort == null
                && service.DestinationPortEnd == null;
        }
    }

    /// <summary>
    /// Why an entry of a forbidden service criterion cannot be evaluated.
    /// </summary>
    public enum ForbiddenServiceEntryError
    {
        /// <summary>The entry is valid.</summary>
        None,
        /// <summary>The port or port range is not valid.</summary>
        InvalidPort,
        /// <summary>The protocol is neither a valid number nor the name of exactly one protocol.</summary>
        UnknownProtocol,
        /// <summary>A port is given for a protocol without ports; such a protocol is only forbidden as a whole.</summary>
        PortWithoutPortProtocol
    }

    /// <summary>
    /// Forbidden destination ports of one IP protocol.
    /// </summary>
    /// <param name="ProtocolId">IP protocol number.</param>
    /// <param name="PortStart">First forbidden port.</param>
    /// <param name="PortEnd">Last forbidden port.</param>
    public readonly record struct ForbiddenPortRange(int ProtocolId, int PortStart, int PortEnd)
    {
        /// <summary>
        /// Checks whether a service of the given protocol and destination ports overlaps this range. A service without
        /// destination port stands for all ports.
        /// </summary>
        /// <param name="serviceProtocolId">IP protocol number of the service.</param>
        /// <param name="servicePortStart">First destination port of the service, null for all ports.</param>
        /// <param name="servicePortEnd">Last destination port of the service, null for a single port.</param>
        public bool Matches(int serviceProtocolId, int? servicePortStart, int? servicePortEnd)
        {
            if (serviceProtocolId != ProtocolId)
            {
                return false;
            }

            if (servicePortStart == null)
            {
                return true;
            }

            int serviceRangeEnd = servicePortEnd ?? servicePortStart.Value;
            return servicePortStart.Value <= PortEnd && serviceRangeEnd >= PortStart;
        }
    }
}
