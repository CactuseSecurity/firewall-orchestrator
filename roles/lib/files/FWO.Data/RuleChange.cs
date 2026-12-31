using System.Text.Json.Serialization;
using Newtonsoft.Json;

namespace FWO.Data
{
    public class RuleChange
    {
        [JsonProperty("import"), JsonPropertyName("import")]
        public ChangeImport ChangeImport { get; set; } = new ChangeImport();

        [JsonProperty("change_action"), JsonPropertyName("change_action")]
        public char ChangeAction { get; set; }

        /// <summary>
        /// Version before the change, null for an added rule.
        /// </summary>
        [JsonProperty("old"), JsonPropertyName("old")]
        public Rule? OldRule { get; set; }

        /// <summary>
        /// Version after the change, null for a deleted rule.
        /// </summary>
        [JsonProperty("new"), JsonPropertyName("new")]
        public Rule? NewRule { get; set; }

        /// <summary>
        /// The version before the change, or an empty rule if the change has none (added rule).
        /// </summary>
        /// <returns>The old version or an empty rule for display.</returns>
        public Rule OldRuleOrEmpty()
        {
            return OldRule ?? new Rule();
        }

        /// <summary>
        /// The version after the change, or an empty rule if the change has none (deleted rule).
        /// </summary>
        /// <returns>The new version or an empty rule for display.</returns>
        public Rule NewRuleOrEmpty()
        {
            return NewRule ?? new Rule();
        }

        public string RulebaseName { get; set; } = "";
    }
}
