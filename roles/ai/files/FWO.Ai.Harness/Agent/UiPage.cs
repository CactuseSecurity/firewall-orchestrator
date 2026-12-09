using Microsoft.Extensions.AI;
using System.Globalization;
using System.Text.Json;

namespace FWO.Ai.Harness.Agent;

/// <summary>
/// The page of the FWO UI the user is on, which a run names in the forwarded properties of its AG-UI input, e.g.
/// <c>"forwardedProps": { "page": "report/generation" }</c>. The harness appends a note naming the page to the new user
/// message of the run (see <see cref="AddToMessage"/>), so that the model knows which page the user refers to. The note
/// stays in the conversation, so the model also knows the page of every earlier message, and the instructions stay the
/// same during a conversation. The page comes from the client, so the harness accepts only a short path of ASCII letters,
/// digits and the characters of <see cref="kPageSeparators"/>, and words the note itself; keep the rules in step with
/// AgentUiPage of FWO.Ai.Client.
/// </summary>
internal static class UiPage
{
    /// <summary>Forwarded property naming the page.</summary>
    internal const string kPageProperty = "page";

    /// <summary>Maximum length of a page path.</summary>
    internal const int kMaxPageLength = 128;

    /// <summary>Note appended to the user message naming the page; {0} is the path of the page.</summary>
    internal const string kPageNote =
        "<ui_page>The user sent this message from the page \"/{0}\" of the Firewall Orchestrator user interface. It may or may not be related to the message.</ui_page>";

    /// <summary>Separates the note from the text of the user.</summary>
    internal const string kPageNoteSeparator = "\n\n";

    /// <summary>Characters a page path may hold besides ASCII letters and digits.</summary>
    private static readonly HashSet<char> kPageSeparators = ['/', '-', '_', '.'];

    /// <summary>
    /// Reads the page from the forwarded properties of an AG-UI input.
    /// </summary>
    /// <param name="forwardedProperties">Forwarded properties of the AG-UI input; none if null</param>
    /// <returns>The path of the page, empty for the start page; null if the forwarded properties name none</returns>
    /// <exception cref="ArgumentException">The page is no string, longer than <see cref="kMaxPageLength"/> or holds
    /// other characters than a page path.</exception>
    internal static string? FromForwardedProperties(JsonElement? forwardedProperties)
    {
        if (forwardedProperties is not { ValueKind: JsonValueKind.Object } properties
            || !properties.TryGetProperty(kPageProperty, out JsonElement pageElement))
        {
            return null;
        }
        if (pageElement.ValueKind != JsonValueKind.String)
        {
            throw new ArgumentException("The page must be a string.", nameof(forwardedProperties));
        }
        string page = pageElement.GetString() ?? "";
        if (page.Length > kMaxPageLength)
        {
            throw new ArgumentException($"The page must not be longer than {kMaxPageLength} characters.", nameof(forwardedProperties));
        }
        if (!page.All(IsPageCharacter))
        {
            throw new ArgumentException("The page must be a path of letters, digits, \"/\", \"-\", \"_\" and \".\".", nameof(forwardedProperties));
        }
        return page;
    }

    /// <summary>
    /// Returns a copy of the user message followed by the note naming the page (<see cref="kPageNote"/>), as a text of
    /// its own after <see cref="kPageNoteSeparator"/>; the message itself if the run names no page.
    /// </summary>
    /// <param name="message">The new user message of the run</param>
    /// <param name="page">Path of the page, see <see cref="FromForwardedProperties"/>; no page if null</param>
    internal static ChatMessage AddToMessage(ChatMessage message, string? page)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (page == null)
        {
            return message;
        }
        string note = kPageNoteSeparator + string.Format(CultureInfo.InvariantCulture, kPageNote, page.Trim('/'));
        List<AIContent> contents = [.. message.Contents, new TextContent(note)];
        return new ChatMessage(message.Role, contents);
    }

    /// <summary>
    /// Tells whether a character may be part of a page path.
    /// </summary>
    private static bool IsPageCharacter(char character)
    {
        return char.IsAsciiLetterOrDigit(character) || kPageSeparators.Contains(character);
    }
}
