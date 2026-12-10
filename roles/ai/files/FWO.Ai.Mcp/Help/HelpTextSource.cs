using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using Newtonsoft.Json;
using System.Text.Json.Serialization;

namespace FWO.Ai.Mcp.Help;

/// <summary>
/// A text of the UI as stored in the database (tables txt and customtxt).
/// </summary>
internal sealed class HelpText
{
    /// <summary>Key of the text.</summary>
    [JsonProperty("id"), JsonPropertyName("id")]
    public string Id { get; set; } = "";

    /// <summary>Language of the text, e.g. English.</summary>
    [JsonProperty("language"), JsonPropertyName("language")]
    public string Language { get; set; } = "";

    /// <summary>The text, which may hold HTML.</summary>
    [JsonProperty("txt"), JsonPropertyName("txt")]
    public string Txt { get; set; } = "";
}

/// <summary>
/// Reads the texts of the help pages from the FWO API with the JWT of the calling user, see
/// <see cref="CallerApiConnectionFactory"/>. Like the UI, it prefers a customized text (table customtxt) to the text of
/// the language (table txt), and takes the English text if the language has none.
/// </summary>
/// <param name="connections">Connects to the API with the JWT of the caller</param>
internal sealed class HelpTextSource(CallerApiConnectionFactory connections)
{
    /// <summary>Most text keys read at once; the help pages hold far fewer, also all titles together.</summary>
    internal const int kMaxKeys = 500;

    /// <summary>
    /// Returns the texts with the given keys in the given language, by key; a key without text is left out.
    /// </summary>
    /// <param name="keys">Keys of the texts</param>
    /// <param name="language">Language of the texts, e.g. English</param>
    /// <param name="cancellationToken">Stops waiting for the API</param>
    /// <exception cref="ArgumentOutOfRangeException">More than <see cref="kMaxKeys"/> keys are given.</exception>
    internal async Task<Dictionary<string, string>> GetTextsAsync(IReadOnlyCollection<string> keys, string language,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentException.ThrowIfNullOrWhiteSpace(language);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(keys.Count, kMaxKeys, nameof(keys));
        if (keys.Count == 0)
        {
            return [];
        }
        List<string> languages = language == GlobalConst.kEnglish ? [language] : [language, GlobalConst.kEnglish];
        using ApiConnection connection = connections.Connect();
        // the API client takes no cancellation token, so a cancelled call stops waiting and the connection is disposed
        List<HelpText> texts = await connection.SendQueryAsync<List<HelpText>>(AiQueries.getHelpTexts, new { keys, languages })
            .WaitAsync(cancellationToken);
        List<HelpText> customTexts = await connection.SendQueryAsync<List<HelpText>>(AiQueries.getHelpCustomTexts, new { keys, language })
            .WaitAsync(cancellationToken);
        return MergeTexts(texts, customTexts, language);
    }

    /// <summary>
    /// Returns for each key the customized text of the language, else the text of the language, else the English text.
    /// </summary>
    internal static Dictionary<string, string> MergeTexts(List<HelpText> texts, List<HelpText> customTexts, string language)
    {
        Dictionary<string, string> mergedTexts = [];
        foreach (HelpText text in texts.Where(text => text.Language == GlobalConst.kEnglish))
        {
            mergedTexts[text.Id] = text.Txt;
        }
        foreach (HelpText text in texts.Concat(customTexts).Where(text => text.Language == language))
        {
            mergedTexts[text.Id] = text.Txt;
        }
        return mergedTexts;
    }
}
