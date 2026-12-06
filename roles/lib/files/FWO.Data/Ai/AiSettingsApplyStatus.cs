using System.Text.Json.Serialization;

namespace FWO.Data.Ai
{
    /// <summary>
    /// State of the AI settings in the AI harness (FWO.Ai.Harness) after it read them, sent as name by its settings
    /// refresh (see <see cref="AiSettingsApplyResult"/>).
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter<AiSettingsApplyStatus>))]
    public enum AiSettingsApplyStatus
    {
        /// <summary>The settings are in effect: the AI functions run with them.</summary>
        Applied,

        /// <summary>No AI provider is configured; the AI functions are not available.</summary>
        NotConfigured,

        /// <summary>The settings cannot be used, see <see cref="AiSettingsApplyResult.Detail"/>; the AI functions are not available.</summary>
        Invalid,

        /// <summary>
        /// The settings could not be read, e.g. as the API was not reachable; the settings in effect before stay, and the
        /// harness reads them again at its next periodic reading.
        /// </summary>
        ReadFailed
    }
}
