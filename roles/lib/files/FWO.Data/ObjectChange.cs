using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace FWO.Data
{
    public class ObjectChange
    {
        [JsonProperty("import"), JsonPropertyName("import")]
        public ChangeImport ChangeImport { get; set; } = new ChangeImport();

        [JsonProperty("change_action"), JsonPropertyName("change_action")]
        public char ChangeAction { get; set; }

        /// <summary>
        /// Version before the change, null for an added object.
        /// </summary>
        [JsonProperty("old"), JsonPropertyName("old")]
        public NetworkObject? OldObject { get; set; }

        /// <summary>
        /// Version after the change, null for a deleted object.
        /// </summary>
        [JsonProperty("new"), JsonPropertyName("new")]
        public NetworkObject? NewObject { get; set; }

        /// <summary>
        /// The version before the change, or an empty object if the change has none (added object).
        /// </summary>
        /// <returns>The old version or an empty object for display.</returns>
        public NetworkObject OldObjectOrEmpty()
        {
            return OldObject ?? new NetworkObject();
        }

        /// <summary>
        /// The version after the change, or an empty object if the change has none (deleted object).
        /// </summary>
        /// <returns>The new version or an empty object for display.</returns>
        public NetworkObject NewObjectOrEmpty()
        {
            return NewObject ?? new NetworkObject();
        }
    }
}
