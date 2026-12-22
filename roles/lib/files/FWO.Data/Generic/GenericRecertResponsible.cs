using System.Text.Json.Serialization;
using Newtonsoft.Json;

namespace FWO.Data.Generic
{
    /// <summary>
    /// An owner responsible that may recertify the generic config items of one device type of its owner
    /// (view generic.recert_responsible_dev_type): its active, recertifying responsible type allows the device type.
    /// </summary>
    public class GenericRecertResponsible
    {
        [JsonProperty("owner_responsible_id"), JsonPropertyName("owner_responsible_id")]
        public int OwnerResponsibleId { get; set; }

        [JsonProperty("owner_id"), JsonPropertyName("owner_id")]
        public int OwnerId { get; set; }

        [JsonProperty("dev_typ_id"), JsonPropertyName("dev_typ_id")]
        public int DevTypId { get; set; }
    }
}
