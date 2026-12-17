using Newtonsoft.Json;
using System.Text.Json.Serialization;

namespace FWO.Data.Flow
{
    public class FlowNwObject : IFlowCatalogItem
    {
        /// <inheritdoc />
        [Newtonsoft.Json.JsonIgnore, System.Text.Json.Serialization.JsonIgnore]
        public int MappedManagementCount { get; set; }

        [JsonProperty("nwobj_id"), JsonPropertyName("nwobj_id")]
        public long Id { get; set; }

        [JsonProperty("name"), JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonProperty("ip_start"), JsonPropertyName("ip_start")]
        public string? IpStart { get; set; }

        [JsonProperty("ip_end"), JsonPropertyName("ip_end")]
        public string? IpEnd { get; set; }

        [JsonProperty("nwobj_hash"), JsonPropertyName("nwobj_hash")]
        public string Hash { get; set; } = "";

        [JsonProperty("state"), JsonPropertyName("state")]
        public string State { get; set; } = FlowState.Requested;

        [JsonProperty("removed_date"), JsonPropertyName("removed_date")]
        public DateTime? RemovedDate { get; set; }

        [JsonProperty("show_in_request_module"), JsonPropertyName("show_in_request_module")]
        public bool ShowInRequestModule { get; set; }

        [JsonProperty("objects"), JsonPropertyName("objects")]
        public List<NetworkObject>? Objects { get; set; }

        public string? TryCalculateHash()
        {
            try
            {
                return FlowHashGenerator.GenerateNwObjectHash(IpStart, IpEnd);
            }
            catch (ArgumentException)
            {
                // Cannot generate deterministic hash for this object (e.g. FQDN or dynamic object)
                return null;
            }
        }
    }

    public class FlowNwObjectInsert
    {
        [JsonProperty("name"), JsonPropertyName("name")]
        public string? Name { get; set; }
        [JsonProperty("ip_start"), JsonPropertyName("ip_start")]
        public string? IpStart { get; set; }
        [JsonProperty("ip_end"), JsonPropertyName("ip_end")]
        public string? IpEnd { get; set; }
        [JsonProperty("show_in_request_module"), JsonPropertyName("show_in_request_module")]
        public bool ShowInRequestModule { get; set; }
        [JsonProperty("nwobj_hash"), JsonPropertyName("nwobj_hash")]
        public string? NwObjHash { get; set; }

        [JsonProperty("state"), JsonPropertyName("state")]
        public string? State { get; set; }

        [JsonProperty("removed_date"), JsonPropertyName("removed_date")]
        public DateTime? RemovedDate { get; set; }
    }

    public class FlowNwObjectInsertResult
    {
        [JsonProperty("returning"), JsonPropertyName("returning")]
        public List<FlowNwObject> Returning { get; set; } = [];
    }
}
