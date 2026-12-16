using System.Text.Json.Serialization;
using Newtonsoft.Json;

namespace FWO.Data
{
    public class OwnerRecertification
    {
        [JsonProperty("id"), JsonPropertyName("id")]
        public long Id { get; set; }

        [JsonProperty("owner_id"), JsonPropertyName("owner_id")]
        public int OwnerId { get; set; }

        [JsonProperty("user_dn"), JsonPropertyName("user_dn")]
        public string? RecertifierDn { get; set; }

        [JsonProperty("recert_date"), JsonPropertyName("recert_date")]
        public DateTime? RecertDate { get; set; }

        [JsonProperty("recertified"), JsonPropertyName("recertified")]
        public bool Recertified { get; set; } = false;

        [JsonProperty("next_recert_date"), JsonPropertyName("next_recert_date")]
        public DateOnly? NextRecertDay { get; set; }

        /// <summary>Calendar value for existing date editors and workflow helpers.</summary>
        [Newtonsoft.Json.JsonIgnore, System.Text.Json.Serialization.JsonIgnore]
        public DateTime? NextRecertDate
        {
            get => NextRecertDay?.ToDateTime(TimeOnly.MinValue);
            set => NextRecertDay = FWO.Basics.FwoTime.CalendarDate(value);
        }

        [JsonProperty("comment"), JsonPropertyName("comment")]
        public string Comment { get; set; } = "";

        [JsonProperty("report_id"), JsonPropertyName("report_id")]
        public long? ReportId { get; set; }
    }
}
