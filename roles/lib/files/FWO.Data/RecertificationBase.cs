using System.Text.Json.Serialization;
using Newtonsoft.Json;

namespace FWO.Data
{
    public class RecertificationBase
    {

        [JsonProperty("recert_date"), JsonPropertyName("recert_date")]
        public DateTime? RecertDate { get; set; }

        [JsonProperty("recertified"), JsonPropertyName("recertified")]
        public bool Recertified { get; set; } = false;

        [JsonProperty("ip_match"), JsonPropertyName("ip_match")]
        public string IpMatch { get; set; } = "";

        [JsonProperty("next_recert_date"), JsonPropertyName("next_recert_date")]
        public DateOnly? NextRecertDay { get; set; }

        /// <summary>Calendar value for existing date editors and workflow helpers.</summary>
        [Newtonsoft.Json.JsonIgnore, System.Text.Json.Serialization.JsonIgnore]
        public DateTime? NextRecertDate
        {
            get => NextRecertDay?.ToDateTime(TimeOnly.MinValue);
            set => NextRecertDay = FWO.Basics.FwoTime.CalendarDate(value);
        }

        [JsonProperty("owner_id"), JsonPropertyName("owner_id")]
        public int OwnerId { get; set; }

        [JsonProperty("comment"), JsonPropertyName("comment")]
        public string Comment { get; set; } = "";

        [JsonProperty("rule_id"), JsonPropertyName("rule_id")]
        public long RuleId { get; set; }

        [JsonProperty("rule_metadata_id"), JsonPropertyName("rule_metadata_id")]
        public long RuleMetadataId { get; set; }
    }

}
