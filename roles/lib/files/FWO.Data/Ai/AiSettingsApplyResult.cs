using System.Text.Json.Serialization;

namespace FWO.Data.Ai
{
    /// <summary>
    /// Answer of the settings refresh of the AI harness (<c>POST /agui/settings/refresh</c>): how the harness applied the
    /// AI settings it read.
    /// </summary>
    public sealed class AiSettingsApplyResult
    {
        /// <summary>Settings in effect.</summary>
        public static readonly AiSettingsApplyResult Applied = new() { Status = AiSettingsApplyStatus.Applied };

        /// <summary>No AI provider configured.</summary>
        public static readonly AiSettingsApplyResult NotConfigured = new() { Status = AiSettingsApplyStatus.NotConfigured };

        /// <summary>Settings not read.</summary>
        public static readonly AiSettingsApplyResult ReadFailed = new() { Status = AiSettingsApplyStatus.ReadFailed };

        /// <summary>State of the settings in the harness.</summary>
        [JsonPropertyName("status")]
        public AiSettingsApplyStatus Status { get; init; }

        /// <summary>
        /// Why the settings cannot be used, in English, for <see cref="AiSettingsApplyStatus.Invalid"/>; null otherwise.
        /// Never contains a secret, but may contain values of the settings such as the credential id or the endpoint, so
        /// it is shown as text only.
        /// </summary>
        [JsonPropertyName("detail")]
        public string? Detail { get; init; }

        /// <summary>
        /// Creates the result of settings that cannot be used.
        /// </summary>
        /// <param name="reason">Why the settings cannot be used; must not contain a secret</param>
        public static AiSettingsApplyResult Invalid(string reason)
        {
            return new AiSettingsApplyResult { Status = AiSettingsApplyStatus.Invalid, Detail = reason };
        }
    }
}
