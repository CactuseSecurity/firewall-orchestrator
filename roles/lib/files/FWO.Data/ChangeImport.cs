using System.Text.Json.Serialization;
using Newtonsoft.Json;

namespace FWO.Data
{
    public class ChangeImport
    {
        [JsonProperty("time"), JsonPropertyName("time")]
        public DateTime Time { get; set; }

        public ChangeImport() { }

        public ChangeImport(ChangeImport changeImport)
        {
            Time = changeImport.Time;
        }
    }
}
