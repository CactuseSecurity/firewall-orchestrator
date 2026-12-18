using FWO.Data.Modelling;
using System.Collections.Frozen;
using System.Globalization;

namespace FWO.Data
{
    /// <summary>
    /// Builds the firewall name of a service from its values: protocol and ports in lower case, e.g. "tcp_8080",
    /// "udp_1000-1010", or "icmp_all" and "esp_all" for services without ports. Protocols other than TCP, UDP, ICMP and
    /// ESP are named by their number, e.g. "47_all" for GRE. The same values always give the same name, so a service is
    /// created only once per management. Used for every service requested from the modelling and for services of other
    /// requests that have no name, so that both end up with the same object.
    /// </summary>
    public static class ServiceNaming
    {
        private const int kIpProtoIcmp = 1;
        private const int kIpProtoTcp = 6;
        private const int kIpProtoUdp = 17;
        private const int kIpProtoEsp = 50;
        private const string kAllPorts = "all";
        private const char kNameSeparator = '_';
        private const char kRangeSeparator = '-';

        // fixed on purpose: a change of the configurable protocol list of the editors must not rename firewall objects
        private static readonly FrozenDictionary<int, string> ProtocolPartNames = new Dictionary<int, string>
        {
            { kIpProtoIcmp, ProtocolNames.Icmp },
            { kIpProtoTcp, ProtocolNames.Tcp },
            { kIpProtoUdp, ProtocolNames.Udp },
            { kIpProtoEsp, ProtocolNames.Esp }
        }.ToFrozenDictionary();

        /// <summary>The generated firewall name of a service with the given protocol and ports.</summary>
        /// <param name="protoId">The IP protocol number; a missing protocol is named "0".</param>
        /// <param name="port">The first port, null for a service without ports.</param>
        /// <param name="portEnd">The last port of a port range, null or equal to the first port for a single port.</param>
        public static string GeneratedName(int? protoId, int? port, int? portEnd)
        {
            string protocol = ProtocolPart(protoId);
            if (port == null)
            {
                return protocol + kNameSeparator + kAllPorts;
            }
            string firstPort = port.Value.ToString(CultureInfo.InvariantCulture);
            string ports = portEnd == null || portEnd == port
                ? firstPort
                : firstPort + kRangeSeparator + portEnd.Value.ToString(CultureInfo.InvariantCulture);
            return protocol + kNameSeparator + ports;
        }

        /// <summary>The generated firewall name of a modelled service.</summary>
        public static string GeneratedName(ModellingService service) =>
            GeneratedName(service.ProtoId ?? service.Protocol?.Id, service.Port, service.PortEnd);

        /// <summary>The protocol name in lower case for TCP, UDP, ICMP and ESP, the protocol number otherwise.</summary>
        private static string ProtocolPart(int? protoId)
        {
            int protocolNumber = protoId ?? 0;
            return ProtocolPartNames.TryGetValue(protocolNumber, out string? name) ? name : protocolNumber.ToString(CultureInfo.InvariantCulture);
        }
    }
}
