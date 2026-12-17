using System.Text.Json;
using System.Text.RegularExpressions;

namespace FWO.Ai.Harness.Agent;

/// <summary>
/// The language the user has chosen in the FWO UI, which a run names in the forwarded properties of its AG-UI input,
/// e.g. <c>"forwardedProps": { "language": "German" }</c>. The harness passes it to the MCP prompt holding the
/// instructions of the agent (see <see cref="FwoUserAgent.kInstructionsLanguageArgument"/>), which tells the model to
/// answer in it and to read the online help in it. The language comes from the client, so the harness accepts only a
/// short language name of letters, spaces and hyphens; keep the rules in step with AgentUiLanguage of FWO.Ai.Client and
/// RequestApplicationPrompts of the MCP server.
/// </summary>
internal static partial class UiLanguage
{
    /// <summary>Forwarded property naming the language.</summary>
    internal const string kLanguageProperty = "language";

    /// <summary>Maximum length of a language name.</summary>
    internal const int kMaxLanguageLength = 32;

    /// <summary>Pattern of a language name: letters, spaces and hyphens, starting with a letter.</summary>
    private const string kLanguagePattern = @"\A\p{L}[\p{L} \-]*\z";

    /// <summary>Longest time the language pattern may take to match; it runs in linear time.</summary>
    private const int kLanguageMatchTimeoutMilliseconds = 1000;

    /// <summary>
    /// Reads the language from the forwarded properties of an AG-UI input.
    /// </summary>
    /// <param name="forwardedProperties">Forwarded properties of the AG-UI input; none if null</param>
    /// <returns>The language name; null if the forwarded properties name none</returns>
    /// <exception cref="ArgumentException">The language is no string, longer than <see cref="kMaxLanguageLength"/> or no
    /// language name.</exception>
    internal static string? FromForwardedProperties(JsonElement? forwardedProperties)
    {
        if (forwardedProperties is not { ValueKind: JsonValueKind.Object } properties
            || !properties.TryGetProperty(kLanguageProperty, out JsonElement languageElement))
        {
            return null;
        }
        if (languageElement.ValueKind != JsonValueKind.String)
        {
            throw new ArgumentException("The language must be a string.", nameof(forwardedProperties));
        }
        string language = languageElement.GetString() ?? "";
        if (language.Length > kMaxLanguageLength || !LanguageRegex().IsMatch(language))
        {
            throw new ArgumentException($"The language must be a language name of letters, spaces and hyphens of at most {kMaxLanguageLength} characters, e.g. English.",
                nameof(forwardedProperties));
        }
        return language;
    }

    /// <summary>Matches a language name, see <see cref="kLanguagePattern"/>.</summary>
    [GeneratedRegex(kLanguagePattern, RegexOptions.CultureInvariant, kLanguageMatchTimeoutMilliseconds)]
    private static partial Regex LanguageRegex();
}
