using System.Text.Json.Serialization;
using Newtonsoft.Json;

namespace FWO.Data
{
    public class TicketId
    {
        [JsonProperty("ticket_id"), JsonPropertyName("ticket_id")]
        public long Id { get; set; }

        /// <summary>The owner the ticket is registered for; 0 if the query does not ask for it.</summary>
        [JsonProperty("owner_id"), JsonPropertyName("owner_id")]
        public int OwnerId { get; set; }
    }
}
