using Newtonsoft.Json;
using System.Text.Json.Serialization;

namespace FWO.Data
{
    /// <summary>
    /// Logged flow of an owner as stored in the logging schema.
    /// </summary>
    public class OwnerFirewallLogEntry : FirewallLogEntry
    {
        private const int kIpV4MaskLength = 32;
        private const int kIpV6MaskLength = 128;

        [JsonProperty("id"), JsonPropertyName("id")]
        public long Id { get; set; }

        [JsonProperty("protocol_name"), JsonPropertyName("protocol_name")]
        public NetworkProtocol? Protocol { get; set; }

        [JsonProperty("source_metadata"), JsonPropertyName("source_metadata")]
        public IpMetadata? SourceMetadata { get; set; }

        [JsonProperty("destination_metadata"), JsonPropertyName("destination_metadata")]
        public IpMetadata? DestinationMetadata { get; set; }

        public string SourceAppIdsDisplay => string.Join(", ", SourceMetadata?.AppIds ?? []);

        public string DestinationAppIdsDisplay => string.Join(", ", DestinationMetadata?.AppIds ?? []);

        public string SourceAreaIdsDisplay => string.Join(", ", SourceMetadata?.AreaIds ?? []);

        public string DestinationAreaIdsDisplay => string.Join(", ", DestinationMetadata?.AreaIds ?? []);

        public string SourceDnsDisplay => SourceMetadata?.Dns ?? "";

        public string DestinationDnsDisplay => DestinationMetadata?.Dns ?? "";

        /// <summary>
        /// Source address without the single host mask the logging schema enforces.
        /// </summary>
        public string SourceDisplay => RemoveHostMask(Source);

        /// <summary>
        /// Destination address without the single host mask the logging schema enforces.
        /// </summary>
        public string DestinationDisplay => RemoveHostMask(Destination);

        /// <summary>
        /// Protocol of the logged flow, e.g. "TCP" or the protocol number when the log data names
        /// a protocol the database does not know. Empty when the source reported none.
        /// Protocol and port are displayed as two columns on purpose: a combined "TCP/443" would
        /// sort its ports as text, which puts TCP/1024 before TCP/443.
        /// </summary>
        public string ProtocolDisplay
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(Protocol?.Name))
                {
                    return Protocol.Name.ToUpperInvariant();
                }
                return ServiceProtocol is null ? "" : ServiceProtocol.Value.ToString();
            }
        }

        /// <summary>The log table filters and sorts on the same personal clock it displays.</summary>
        [Newtonsoft.Json.JsonIgnore, System.Text.Json.Serialization.JsonIgnore]
        public TimeZoneInfo DisplayZone { get; set; } = TimeZoneInfo.Utc;

        [Newtonsoft.Json.JsonIgnore, System.Text.Json.Serialization.JsonIgnore]
        public DateTime LogTimeLocal => TimeZoneInfo.ConvertTime(LogTime, DisplayZone).DateTime;


        private static string RemoveHostMask(string address)
        {
            int maskSeparator = address.IndexOf('/');
            if (maskSeparator < 0)
            {
                return address;
            }

            string mask = address[(maskSeparator + 1)..];
            return mask == kIpV4MaskLength.ToString() || mask == kIpV6MaskLength.ToString()
                ? address[..maskSeparator]
                : address;
        }
    }
}
