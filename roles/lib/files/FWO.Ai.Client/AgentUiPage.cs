namespace FWO.Ai.Client;

/// <summary>
/// The page of the FWO UI the user is on, sent with a run of the AI chat in the forwarded properties of the AG-UI run
/// (<c>forwardedProps.page</c>), e.g. <c>"report/generation"</c>. The harness appends a note naming the page to the new
/// user message, so that the model knows which page the user refers to; the note comes back in the conversation of the
/// run. The harness only accepts a short path of ASCII letters, digits and the characters of <see cref="kPageSeparators"/>;
/// keep the rules in step with UiPage of the harness.
/// </summary>
public static class AgentUiPage
{
    /// <summary>Forwarded property naming the page. Keep in step with UiPage of the harness.</summary>
    internal const string kPageProperty = "page";

    /// <summary>Maximum length of a page path. Keep in step with UiPage of the harness.</summary>
    public const int kMaxPageLength = 128;

    /// <summary>Characters a page path may hold besides ASCII letters and digits. Keep in step with UiPage of the harness.</summary>
    private static readonly HashSet<char> kPageSeparators = ['/', '-', '_', '.'];

    /// <summary>
    /// Tells whether a page path can be sent to the harness: at most <see cref="kMaxPageLength"/> characters, only ASCII
    /// letters, digits and the characters of <see cref="kPageSeparators"/>. The empty path names the start page.
    /// </summary>
    /// <param name="page">Path of the page relative to the base of the UI, without query and fragment</param>
    public static bool IsValid(string? page)
    {
        return page != null && page.Length <= kMaxPageLength && page.All(IsPageCharacter);
    }

    /// <summary>
    /// Tells whether a character may be part of a page path.
    /// </summary>
    private static bool IsPageCharacter(char character)
    {
        return char.IsAsciiLetterOrDigit(character) || kPageSeparators.Contains(character);
    }
}
