using Newtonsoft.Json;
using System.Text.Json.Serialization;

namespace FWO.Data
{
    public class ZoneWrapper
    {
        [JsonProperty("zone"), JsonPropertyName("zone")]
        public FirewallZone Content { get; set; } = new FirewallZone();
    }
}
