using System.Text;
using NetTools;
using FWO.Logging;
using System.Net;
using FWO.Basics;
using FWO.Encoders;

namespace FWO.Data
{
    public static class DisplayBase
    {
        public static StringBuilder DisplayGateway(Device gateway, bool isTechReport, string? gatewayName = null)
        {
            StringBuilder result = new();
            result.Append($" {gateway.Name}");
            return result;
        }
        public static StringBuilder DisplayService(NetworkService service, bool isTechReport, string? serviceName = null)
        {
            StringBuilder result = new();
            string ports = service.DestinationPortEnd == null || service.DestinationPortEnd == 0 || service.DestinationPort == service.DestinationPortEnd ?
                $"{service.DestinationPort}" : $"{service.DestinationPort}-{service.DestinationPortEnd}";
            bool displayPorts = IpProtocol.HasPorts(service.Protocol?.Id) && service.DestinationPort != null;
            if (isTechReport)
            {
                if (displayPorts)
                {
                    result.Append($"{ports}/{service.Protocol?.Name}");
                }
                else
                {
                    result.Append(ShouldDisplayProtocolName(service) ? $"{service.Protocol?.Name}" : $"{service.Name}");
                }
            }
            else
            {
                result.Append($"{serviceName ?? service.Name}");
                result.Append(DisplayServiceDetails(service));
            }
            return result;
        }

        /// <summary>
        /// Builds the port and protocol part that follows the service name in a non-technical display,
        /// e.g. " (443/tcp)". Html output prepends the encoded name or a link to it.
        /// </summary>
        /// <param name="service">The service to describe.</param>
        /// <returns>The plain text suffix, empty if neither ports nor protocol are shown.</returns>
        public static string DisplayServiceDetails(NetworkService service)
        {
            string ports = service.DestinationPortEnd == null || service.DestinationPortEnd == 0 || service.DestinationPort == service.DestinationPortEnd ?
                $"{service.DestinationPort}" : $"{service.DestinationPort}-{service.DestinationPortEnd}";
            if (IpProtocol.HasPorts(service.Protocol?.Id) && service.DestinationPort != null)
            {
                return $" ({ports}/{service.Protocol?.Name})";
            }
            if (ShouldDisplayProtocolName(service))
            {
                return $" ({service.Protocol?.Name})";
            }
            return "";
        }

        public static string DisplayService(Workflow.NwServiceElement svcElem, List<IpProtocol> IpProtos)
        {
            IpProtocol? ipProt = svcElem.HasProtocol
                ? IpProtos.FirstOrDefault(p => p.Id == svcElem.ProtoId)
                : null;
            NetworkService svc = new()
            {
                DestinationPort = svcElem.Port,
                DestinationPortEnd = svcElem.PortEnd,
                Protocol = ipProt != null ? new NetworkProtocol(ipProt) : new NetworkProtocol()
            };
            return DisplayService(svc, true).ToString();
        }

        public static List<IpProtocol> CustomSortProtocols(List<IpProtocol> ListIn)
        {
            return ProtocolDisplayHelper.CustomSortProtocols(ListIn, null, false);
        }

        public static string DisplayIpWithName(NetworkObject elem)
        {
            if (elem.Name != null && elem.Name != "")
            {
                return elem.Name + DisplayIp(elem.IP ?? "", elem.IpEnd ?? "", true);
            }
            return DisplayIp(elem.IP ?? "", elem.IpEnd ?? "");
        }

        /// <summary>
        /// Displays the name of a network object, or its ip if it has no name (e.g. app servers stored without a name).
        /// </summary>
        /// <param name="elem">The network object to display.</param>
        /// <returns>The plain text name or ip. Html output has to encode it.</returns>
        public static string DisplayNameOrIp(NetworkObject elem)
        {
            return string.IsNullOrWhiteSpace(elem.Name) ? DisplayIp(elem.IP ?? "", elem.IpEnd ?? "") : elem.Name;
        }

        public static string DisplayIp(string ip1, string ip2, bool inBrackets = false)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(ip1) && string.IsNullOrWhiteSpace(ip2))
                {
                    return "";
                }
                if (string.IsNullOrEmpty(ip1) && !string.IsNullOrEmpty(ip2))
                {
                    ip1 = ip2;
                }
                if (ip2 == "")
                {
                    ip2 = ip1;
                }

                string nwObjType = IpOperations.GetObjectType(ip1, ip2);
                return DisplayIp(ip1, ip2, nwObjType, inBrackets);
            }
            catch (Exception exc)
            {
                Log.WriteError("Ip displaying", $"Exception thrown: {exc.Message}");
                return "";
            }
        }

        public static string DisplayIp(string ip1, string ip2, string nwObjType, bool inBrackets = false)
        {
            if (nwObjType == ObjectType.Group)
            {
                return "";
            }
            if (string.IsNullOrEmpty(ip2))
            {
                ip2 = ip1;
            }
            if (string.IsNullOrEmpty(ip1))
            {
                Log.WriteDebug("Ip displaying", $"Nessessary parameter {nameof(ip1)} is empty.");
                return "";
            }
            if (!HaveValidIpFamilies(ip1, ip2))
            {
                return "";
            }

            string ipStart = ip1.StripOffUnnecessaryNetmask();
            string ipEnd = ip2.StripOffUnnecessaryNetmask();
            string prefix = inBrackets ? " (" : "";
            string suffix = inBrackets ? ")" : "";
            try
            {
                if (nwObjType == ObjectType.Network && ipStart.GetNetmask() == "" && ipStart.IsGreater(ipEnd))
                {
                    Log.WriteWarning("Ip displaying", $"Wrong ip format {ipStart} - {ipEnd} - swapping values");
                    (ipStart, ipEnd) = (ipEnd, ipStart);
                }
                return prefix + FormatIpObject(ipStart, ipEnd, nwObjType) + suffix;
            }
            catch (Exception exc)
            {
                Log.WriteWarning("Ip displaying", $"Wrong ip format {ipStart} - {ipEnd}\nMessage: {exc.Message}");
                // we display the incorrect ip data nevertheless without throwing errors
                return $"{prefix}{ipStart}-{ipEnd}{suffix}";
            }
        }

        /// <summary>
        /// Formats an ip range like <see cref="DisplayIp(string, string, bool)"/>, but shows a network given as
        /// start and end ip as a range.
        /// </summary>
        /// <returns>The plain text range, or an empty string if the ips have no valid or different ip families.
        /// An end ip that cannot be parsed is shown unformatted, as in <see cref="DisplayIp(string, string, string, bool)"/>.</returns>
        public static string DisplayIpRange(string ip1, string ip2, bool inBrackets = false)
        {
            if (ip2 == "")
            {
                ip2 = ip1;
            }
            // check the families first: the object type of a mixed pair cannot be determined
            if (!HaveValidIpFamilies(ip1, ip2))
            {
                return "";
            }

            string ipStart = ip1.StripOffUnnecessaryNetmask();
            string ipEnd = ip2.StripOffUnnecessaryNetmask();
            string prefix = inBrackets ? " (" : "";
            string suffix = inBrackets ? ")" : "";
            try
            {
                string nwObjType = IpOperations.GetObjectType(ip1, ip2);
                return prefix + FormatIpRange(ipStart, ipEnd, nwObjType) + suffix;
            }
            catch (Exception exc)
            {
                Log.WriteError("Ip displaying", $"Wrong ip format {ipStart} - {ipEnd}\nMessage: {exc.Message}");
                // like DisplayIp: show the incorrect ip data nevertheless, with both brackets
                return $"{prefix}{ipStart}-{ipEnd}{suffix}";
            }
        }

        /// <summary>
        /// Checks that the first ip has a known family and that the second ip does not belong to the other family.
        /// A second ip of no known family is not a mixed pair: it is shown unformatted. Logs an error otherwise.
        /// </summary>
        private static bool HaveValidIpFamilies(string ip1, string ip2)
        {
            if (!ip1.IsV4Address() && !ip1.IsV6Address())
            {
                Log.WriteError("Ip displaying", $"Found undefined IP family: {ip1} - {ip2}");
                return false;
            }
            // an ipv6 address can contain an embedded ipv4 address (e.g. ::ffff:10.0.0.1), so ':' decides the family
            bool ip1IsV6 = ip1.IsV6Address();
            bool ip2IsV6 = ip2.IsV6Address();
            bool ip2IsV4 = !ip2IsV6 && ip2.IsV4Address();
            if (ip1IsV6 ? ip2IsV4 : ip2IsV6)
            {
                Log.WriteError("Ip displaying", $"Found mixed IP family: {ip1} - {ip2}");
                return false;
            }
            return true;
        }

        /// <summary>
        /// Formats a host, range or network. A network given as start and end ip is shown in cidr notation if possible.
        /// </summary>
        private static string FormatIpObject(string ipStart, string ipEnd, string nwObjType)
        {
            if (nwObjType == ObjectType.Network)
            {
                return ipStart.GetNetmask() == "" ? FormatNetworkAsCidr(ipStart, ipEnd) : ipStart;
            }
            return nwObjType == ObjectType.IPRange ? $"{ipStart}-{ipEnd}" : ipStart;
        }

        /// <summary>
        /// Converts a network given as start and end ip to cidr notation, or shows the range if it is not a network.
        /// </summary>
        private static string FormatNetworkAsCidr(string ipStart, string ipEnd)
        {
            IPAddressRange ipRange = new(IPAddress.Parse(ipStart), IPAddress.Parse(ipEnd));
            try
            {
                return ipRange.ToCidrString();
            }
            catch (Exception exc)
            {
                Log.WriteWarning("Ip displaying", $"Wrong ip format {ipStart} - {ipEnd} is not a network\nMessage: {exc.Message}");
                // we display the incorrect ip data nevertheless without throwing errors
                return $"{ipStart}-{ipEnd}";
            }
        }

        /// <summary>
        /// Formats a host, range or network. A network given as start and end ip is shown as range.
        /// </summary>
        private static string FormatIpRange(string ipStart, string ipEnd, string nwObjType)
        {
            if (nwObjType == ObjectType.Network)
            {
                if (ipStart.GetNetmask() != "")
                {
                    return ipStart;
                }
                IPAddressRange ipRange = new(IPAddress.Parse(ipStart), IPAddress.Parse(ipEnd));
                return $"{ipRange.Begin}-{ipRange.End}";
            }
            return nwObjType == ObjectType.IPRange ? $"{ipStart}-{ipEnd}" : ipStart;
        }

        public static string DisplayPort(int? port, int? portEnd, bool inBrackets = false, string? proto = null)
        {
            string result = "";
            if (port != null)
            {
                result = inBrackets ? " (" : "";
                if (portEnd == null || portEnd == 0 || port == portEnd)
                {
                    result += $"{port}";
                }
                else
                {
                    result += $"{port}-{portEnd}";
                }
                result += proto != null ? $"/{proto}" : "";
                result += inBrackets ? ")" : "";
            }
            return result;
        }

        public static string MemberNamesAsJson(string MemberNames)
        {
            // Falls MemberNames leer ist, leeres Array zurückgeben
            if (string.IsNullOrEmpty(MemberNames))
                return "[]";

            // Splitten, trimmen
            var members = MemberNames
                .Split('|', StringSplitOptions.RemoveEmptyEntries)
                .Select(m => m.Trim())
                .ToArray();

            // Wenn nach Split nichts übrig bleibt, leeres Array
            if (members.Length == 0)
                return "[]";

            // Jedes Element in Anführungszeichen setzen
            var quoted = members.Select(m => $"\"{m}\"");

            // Mit Komma verbinden und in eckige Klammern setzen
            return $"[{string.Join(",", quoted)}]";
        }

        /// <summary>
        /// Renders the members of a group as the cell of a report table.
        /// The member names are imported values, so each one is encoded before the separators this method
        /// adds itself are put between them - the break is markup this code means, the name is not.
        /// </summary>
        /// <param name="MemberNames">The member names as the importer stored them, separated by '|'.</param>
        /// <returns>The table cell holding the member names.</returns>
        public static string MemberNamesAsHtml(string MemberNames)
        {
            return $"<td>{MemberNamesWithoutHtml(MemberNames)}</td>";
        }

        /// <summary>
        /// Renders the members of a group without the surrounding table cell, for callers that place them
        /// in markup of their own. The member names are encoded, only the line breaks between them are markup.
        /// </summary>
        /// <param name="MemberNames">The member names as the importer stored them, separated by '|'.</param>
        /// <returns>The member names, one per line.</returns>
        public static string MemberNamesWithoutHtml(string MemberNames)
        {
            if (MemberNames == null)
            {
                return "";
            }

            return string.Join("<br>", MemberNames.Split('|').Select(HtmlOutputEncoder.EncodeText));
        }

        public static string MemberNamesAsCSV(string MemberNames)
        {
            if (MemberNames != null && MemberNames.Contains('|'))
            {
                return $"{string.Join(",", MemberNames.Split('|'))}";
            }
            else
            {
                return $"{MemberNames}";
            }
        }

        private static bool ShouldDisplayProtocolName(NetworkService service)
        {
            return service.Protocol?.Name != null &&
                   !(service.Protocol.Id == 0 &&
                     (service.Name.Equals("Any") || service.Name.Equals("ALL")));
        }
    }
}
