using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace FWO.Data
{
    public class UserChange
    {
        [JsonProperty("import"), JsonPropertyName("import")]
        public ChangeImport ChangeImport { get; set; } = new ChangeImport();

        [JsonProperty("change_action"), JsonPropertyName("change_action")]
        public char ChangeAction { get; set; }

        /// <summary>
        /// Version before the change, null for an added user.
        /// </summary>
        [JsonProperty("old"), JsonPropertyName("old")]
        public NetworkUser? OldUser { get; set; }

        /// <summary>
        /// Version after the change, null for a deleted user.
        /// </summary>
        [JsonProperty("new"), JsonPropertyName("new")]
        public NetworkUser? NewUser { get; set; }

        /// <summary>
        /// The version before the change, or an empty user if the change has none (added user).
        /// </summary>
        /// <returns>The old version or an empty user for display.</returns>
        public NetworkUser OldUserOrEmpty()
        {
            return OldUser ?? new NetworkUser();
        }

        /// <summary>
        /// The version after the change, or an empty user if the change has none (deleted user).
        /// </summary>
        /// <returns>The new version or an empty user for display.</returns>
        public NetworkUser NewUserOrEmpty()
        {
            return NewUser ?? new NetworkUser();
        }
    }
}
