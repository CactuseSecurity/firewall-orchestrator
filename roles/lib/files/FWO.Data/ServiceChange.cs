using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace FWO.Data
{
    public class ServiceChange
    {
        [JsonProperty("import"), JsonPropertyName("import")]
        public ChangeImport ChangeImport { get; set; } = new ChangeImport();

        [JsonProperty("change_action"), JsonPropertyName("change_action")]
        public char ChangeAction { get; set; }

        /// <summary>
        /// Version before the change, null for an added service.
        /// </summary>
        [JsonProperty("old"), JsonPropertyName("old")]
        public NetworkService? OldService { get; set; }

        /// <summary>
        /// Version after the change, null for a deleted service.
        /// </summary>
        [JsonProperty("new"), JsonPropertyName("new")]
        public NetworkService? NewService { get; set; }

        /// <summary>
        /// The version before the change, or an empty service if the change has none (added service).
        /// </summary>
        /// <returns>The old version or an empty service for display.</returns>
        public NetworkService OldServiceOrEmpty()
        {
            return OldService ?? new NetworkService();
        }

        /// <summary>
        /// The version after the change, or an empty service if the change has none (deleted service).
        /// </summary>
        /// <returns>The new version or an empty service for display.</returns>
        public NetworkService NewServiceOrEmpty()
        {
            return NewService ?? new NetworkService();
        }
    }
}
