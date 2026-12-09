using FWO.Ai.Client.ReasonChecks;

namespace FWO.Ai.Client;

/// <summary>
/// The language the user has chosen in the FWO UI, sent with a run of the AI chat in the forwarded properties of the
/// AG-UI run (<c>forwardedProps.language</c>), e.g. <c>"German"</c>. The harness passes it to the instructions of the
/// agent, so that the model answers in it and reads the online help in it. The harness only accepts a language name of
/// letters, spaces and hyphens of at most <see cref="kMaxLanguageLength"/> characters; keep the rules in step with
/// UiLanguage of the harness.
/// </summary>
public static class AgentUiLanguage
{
    /// <summary>Forwarded property naming the language. Keep in step with UiLanguage of the harness.</summary>
    internal const string kLanguageProperty = "language";

    /// <summary>Maximum length of a language name. Keep in step with UiLanguage of the harness.</summary>
    public const int kMaxLanguageLength = ReasonCheckLimits.kMaxLanguageLength;

    /// <summary>
    /// Tells whether a language can be sent to the harness: a name of letters, spaces and hyphens, starting with a letter,
    /// of at most <see cref="kMaxLanguageLength"/> characters, e.g. English.
    /// </summary>
    /// <param name="language">Language name as the UI names it</param>
    public static bool IsValid(string? language)
    {
        return language != null && language.Length <= kMaxLanguageLength && ReasonCheckPatterns.LanguageRegex().IsMatch(language);
    }
}
