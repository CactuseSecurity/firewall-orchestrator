using FWO.Ai.Client;
using FWO.Config.Api;
using FWO.Data.Ai;
using FWO.Logging;

namespace FWO.Ui.Services
{
    /// <summary>
    /// Message about how the AI harness applied the AI settings after they were saved, to show with DisplayMessageInUi.
    /// </summary>
    /// <param name="TextKey">Key of the localized text</param>
    /// <param name="Detail">Reason of the harness why the settings cannot be used, in English; null if there is none</param>
    /// <param name="IsWarning">Whether the message is a warning: the settings are saved but not in effect</param>
    public sealed record AiSettingsApplyMessage(string TextKey, string? Detail, bool IsWarning)
    {
        /// <summary>
        /// Returns the text of the message: the localized text, followed by the reason of the harness if there is one.
        /// The text is a data value and must be shown as text, not as markup.
        /// </summary>
        /// <param name="userConfig">Config of the user, holding the texts of the user's language</param>
        public string GetText(UserConfig userConfig)
        {
            string text = userConfig.GetText(TextKey);
            return string.IsNullOrWhiteSpace(Detail) ? text : $"{text} {Detail}";
        }
    }

    /// <summary>
    /// Has the AI harness read the AI settings at once after they, or the credential they reference, were saved, instead
    /// of at its next periodic reading, and tells how the harness applied them. The request is sent with the JWT of the
    /// user, so only admins may send it, as only they may save the settings.
    /// </summary>
    public sealed class AiSettingsApplyService
    {
        /// <summary>Text of settings in effect.</summary>
        internal const string kAppliedTextKey = "U5333";

        /// <summary>Text of settings without AI provider.</summary>
        internal const string kNotConfiguredTextKey = "U5334";

        /// <summary>Text of settings the harness cannot use, followed by its reason.</summary>
        internal const string kInvalidTextKey = "E5369";

        /// <summary>Text of settings the harness could not read.</summary>
        internal const string kReadFailedTextKey = "E5370";

        /// <summary>Text of a refresh the harness did not answer, e.g. as it is not reachable.</summary>
        internal const string kNotConfirmedTextKey = "E5371";

        private const string kLogTitle = "AI Settings";

        private readonly IAiSettingsRefreshClient refreshClient;
        private readonly IAccessTokenSource accessTokenSource;

        /// <summary>
        /// Creates the service.
        /// </summary>
        /// <param name="refreshClient">Sends the settings refresh to the harness</param>
        /// <param name="accessTokenSource">Returns the JWT of the user of the UI session</param>
        public AiSettingsApplyService(IAiSettingsRefreshClient refreshClient, IAccessTokenSource accessTokenSource)
        {
            ArgumentNullException.ThrowIfNull(refreshClient);
            ArgumentNullException.ThrowIfNull(accessTokenSource);
            this.refreshClient = refreshClient;
            this.accessTokenSource = accessTokenSource;
        }

        /// <summary>
        /// Has the harness read the saved settings and returns the message about how it applied them. A harness that does
        /// not answer is no error of saving: it applies the settings at its next periodic reading, so the failure is
        /// logged and returned as warning.
        /// </summary>
        /// <param name="cancellationToken">Cancels the request</param>
        /// <returns>The message to show.</returns>
        public async Task<AiSettingsApplyMessage> ApplyAsync(CancellationToken cancellationToken = default)
        {
            try
            {
                AiSettingsApplyResult result = await refreshClient.RefreshSettingsAsync(_ => accessTokenSource.GetAccessToken(), cancellationToken);
                return ToMessage(result);
            }
            catch (AgentClientException exception)
            {
                Log.WriteWarning(kLogTitle, $"The AI harness did not confirm applying the AI settings ({exception.Failure}): {exception.Message}");
                return new AiSettingsApplyMessage(kNotConfirmedTextKey, null, true);
            }
        }

        /// <summary>
        /// Returns the message about a result of the harness.
        /// </summary>
        /// <param name="result">How the harness applied the settings</param>
        internal static AiSettingsApplyMessage ToMessage(AiSettingsApplyResult result)
        {
            return result.Status switch
            {
                AiSettingsApplyStatus.Applied => new AiSettingsApplyMessage(kAppliedTextKey, null, false),
                AiSettingsApplyStatus.NotConfigured => new AiSettingsApplyMessage(kNotConfiguredTextKey, null, false),
                AiSettingsApplyStatus.Invalid => new AiSettingsApplyMessage(kInvalidTextKey, result.Detail, true),
                AiSettingsApplyStatus.ReadFailed => new AiSettingsApplyMessage(kReadFailedTextKey, null, true),
                _ => new AiSettingsApplyMessage(kNotConfirmedTextKey, null, true)
            };
        }
    }
}
