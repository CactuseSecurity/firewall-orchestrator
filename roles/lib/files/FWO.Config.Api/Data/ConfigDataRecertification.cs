using Newtonsoft.Json;
using System.Text.Json.Serialization;
using FWO.Data;

namespace FWO.Config.Api.Data
{
    /// <summary>The settings of the recertification, including the tickets deleting rules and the recertification check mails.</summary>
    public partial class ConfigData
    {
        [JsonProperty("recertificationMode"), JsonPropertyName("recertificationMode")]
        public RecertificationMode RecertificationMode { get; set; } = RecertificationMode.RuleByRule;

        [JsonProperty("recertificationPeriod"), JsonPropertyName("recertificationPeriod")]
        public int RecertificationPeriod { get; set; } = 365;

        [JsonProperty("initialRecertificationPeriod"), JsonPropertyName("initialRecertificationPeriod")]
        public int InitialRecertificationPeriod { get; set; } = 365;

        [JsonProperty("initialRecertifier"), JsonPropertyName("initialRecertifier")]
        public string InitialRecertifier { get; set; } = "";

        [JsonProperty("recertificationNoticePeriod"), JsonPropertyName("recertificationNoticePeriod")]
        public int RecertificationNoticePeriod { get; set; } = 30;

        [JsonProperty("recertificationDisplayPeriod"), JsonPropertyName("recertificationDisplayPeriod"), UserConfigData]
        public int RecertificationDisplayPeriod { get; set; } = 30;

        [JsonProperty("ruleRemovalGracePeriod"), JsonPropertyName("ruleRemovalGracePeriod")]
        public int RuleRemovalGracePeriod { get; set; } = 60;

        [JsonProperty("commentRequired"), JsonPropertyName("commentRequired")]
        public bool CommentRequired { get; set; } = false;

        [JsonProperty("recAutocreateDeleteTicket"), JsonPropertyName("recAutocreateDeleteTicket")]
        public bool RecAutoCreateDeleteTicket { get; set; } = false;

        [JsonProperty("recDeleteRuleTicketTitle"), JsonPropertyName("recDeleteRuleTicketTitle")]
        public string RecDeleteRuleTicketTitle { get; set; } = "";

        [JsonProperty("recDeleteRuleTicketReason"), JsonPropertyName("recDeleteRuleTicketReason")]
        public string RecDeleteRuleTicketReason { get; set; } = "";

        [JsonProperty("recDeleteRuleReqTaskTitle"), JsonPropertyName("recDeleteRuleReqTaskTitle")]
        public string RecDeleteRuleReqTaskTitle { get; set; } = "";

        [JsonProperty("recDeleteRuleReqTaskReason"), JsonPropertyName("recDeleteRuleReqTaskReason")]
        public string RecDeleteRuleReqTaskReason { get; set; } = "";

        [JsonProperty("recDeleteRuleTicketPriority"), JsonPropertyName("recDeleteRuleTicketPriority")]
        public int RecDeleteRuleTicketPriority { get; set; } = 3;

        [JsonProperty("recDeleteRuleInitState"), JsonPropertyName("recDeleteRuleInitState")]
        public int RecDeleteRuleInitState { get; set; } = 0;

        [JsonProperty("recCheckActive"), JsonPropertyName("recCheckActive")]
        public bool RecCheckActive { get; set; } = false;

        [JsonProperty("recCheckParams"), JsonPropertyName("recCheckParams")]
        public string RecCheckParams { get; set; } = System.Text.Json.JsonSerializer.Serialize(new RecertCheckParams());

        [JsonProperty("recCheckEmailSubject"), JsonPropertyName("recCheckEmailSubject")]
        [Obsolete("Migrated to notification subjects in version 9.5.3.")]
        public string RecCheckEmailSubject { get; set; } = "";

        [JsonProperty("recCheckEmailUpcomingText"), JsonPropertyName("recCheckEmailUpcomingText")]
        public string RecCheckEmailUpcomingText { get; set; } = "";

        [JsonProperty("recCheckEmailOverdueText"), JsonPropertyName("recCheckEmailOverdueText")]
        public string RecCheckEmailOverdueText { get; set; } = "";

        [JsonProperty("recRefreshStartup"), JsonPropertyName("recRefreshStartup")]
        public bool RecRefreshStartup { get; set; } = false;

        [JsonProperty("recRefreshDaily"), JsonPropertyName("recRefreshDaily")]
        public bool RecRefreshDaily { get; set; } = false;
    }
}
