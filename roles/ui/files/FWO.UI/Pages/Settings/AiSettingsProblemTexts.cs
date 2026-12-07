using FWO.Data.Ai;

namespace FWO.Ui.Pages.Settings
{
    /// <summary>
    /// Text keys of the messages the AI settings page shows for the problems of <see cref="AiSettings.Validate"/>.
    /// </summary>
    public static class AiSettingsProblemTexts
    {
        private static readonly Dictionary<AiSettingsProblem, string> kTextKeys = new()
        {
            [AiSettingsProblem.ModelMissing] = "E5350",
            [AiSettingsProblem.CredentialMissing] = "E5351",
            [AiSettingsProblem.EndpointInvalid] = "E5352",
            [AiSettingsProblem.EndpointNotSecure] = "E5353",
            [AiSettingsProblem.ContextWindowInvalid] = "E5354",
            [AiSettingsProblem.MaxOutputTokensInvalid] = "E5355",
            [AiSettingsProblem.MaxIterationsInvalid] = "E5356",
            [AiSettingsProblem.MaxConsecutiveErrorsInvalid] = "E5357",
            [AiSettingsProblem.CompactionReserveInvalid] = "E5358",
            [AiSettingsProblem.OAuthNotSupported] = "E5359",
            [AiSettingsProblem.OAuthEndpointMissing] = "E5360",
            [AiSettingsProblem.TokenUrlInvalid] = "E5361",
            [AiSettingsProblem.CustomHeadersUnreadable] = "E5362",
            [AiSettingsProblem.CustomHeadersTooMany] = "E5363",
            [AiSettingsProblem.CustomHeaderNameInvalid] = "E5364",
            [AiSettingsProblem.CustomHeaderNameReserved] = "E5365",
            [AiSettingsProblem.CustomHeaderNameDuplicate] = "E5366",
            [AiSettingsProblem.CustomHeaderValueInvalid] = "E5367",
            [AiSettingsProblem.RequestTimeoutInvalid] = "E5368"
        };

        /// <summary>
        /// Returns the text key of the message of a problem.
        /// </summary>
        /// <param name="problem">Problem found by the validation</param>
        /// <returns>The text key in the txt table.</returns>
        /// <exception cref="ArgumentOutOfRangeException">The problem has no message.</exception>
        public static string GetTextKey(AiSettingsProblem problem)
        {
            return kTextKeys.TryGetValue(problem, out string? textKey)
                ? textKey
                : throw new ArgumentOutOfRangeException(nameof(problem), problem, "The problem has no message.");
        }
    }
}
