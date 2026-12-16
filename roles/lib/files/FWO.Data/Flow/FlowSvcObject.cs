using Newtonsoft.Json;
using System.Text.Json.Serialization;

namespace FWO.Data.Flow
{
    public class FlowSvcObject : IFlowCatalogItem
    {
        /// <inheritdoc />
        [Newtonsoft.Json.JsonIgnore, System.Text.Json.Serialization.JsonIgnore]
        public int MappedManagementCount { get; set; }

        [JsonProperty("svcobj_id"), JsonPropertyName("svcobj_id")]
        public long Id { get; set; }

        [JsonProperty("name"), JsonPropertyName("name")]
        public string Name { get; set; } = "";

        [JsonProperty("port_start"), JsonPropertyName("port_start")]
        public int? PortStart { get; set; }

        [JsonProperty("port_end"), JsonPropertyName("port_end")]
        public int? PortEnd { get; set; }

        [JsonProperty("ip_proto_id"), JsonPropertyName("ip_proto_id")]
        public int ProtoId { get; set; }

        [JsonProperty("svcobj_hash"), JsonPropertyName("svcobj_hash")]
        public string Hash { get; set; } = "";

        [JsonProperty("state"), JsonPropertyName("state")]
        public string State { get; set; } = FlowState.Requested;

        [JsonProperty("removed_date"), JsonPropertyName("removed_date")]
        public DateTime? RemovedDate { get; set; }

        [JsonProperty("show_in_request_module"), JsonPropertyName("show_in_request_module")]
        public bool ShowInRequestModule { get; set; }

        [JsonProperty("services"), JsonPropertyName("services")]
        public List<NetworkService>? Services { get; set; }

        public string? TryCalculateHash()
        {
            try
            {
                return FlowHashGenerator.GenerateSvcObjectHash(ProtoId, PortStart, PortEnd);
            }
            catch (ArgumentException)
            {
                // Cannot generate deterministic hash for this object (e.g. protocol-only object)
                return null;
            }
        }
    }

    public class FlowSvcObjectInsertResult
    {
        [JsonProperty("returning"), JsonPropertyName("returning")]
        public List<FlowSvcObject> Returning { get; set; } = [];
    }
}
