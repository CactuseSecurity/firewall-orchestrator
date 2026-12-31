using System.Net;
using System.Text.RegularExpressions;

namespace FWO.Ai.Mcp.Help;

/// <summary>
/// Renders a help page (see <see cref="HelpPageCatalog"/>) as Markdown: replaces the Razor code of the page with the
/// texts of the user's language and converts the HTML to Markdown (see <see cref="HtmlMarkdownConverter"/>). It knows
/// the code the help pages use: the texts (<c>userConfig.GetText</c>, raw or encoded), the language of the user in the
/// links, the address of the middleware server and the icons, which are left out. Keep it in step with the help pages;
/// <see cref="FindUnknownCode"/> names other code, which the unit tests check for.
/// </summary>
/// <param name="middlewareServerUri">Address of the middleware server, which some pages of the API help name</param>
internal sealed partial class HelpPageRenderer(string middlewareServerUri)
{
    private const int kRegexTimeoutMilliseconds = 1000;

    /// <summary>
    /// Returns the page as Markdown with the given texts. A text missing from the given texts is left out.
    /// </summary>
    /// <param name="page">The page to render</param>
    /// <param name="texts">Texts of the page by key, as stored in the database (HTML)</param>
    /// <param name="language">Language of the texts, used in the links of the page</param>
    internal string Render(HelpPageSource page, IReadOnlyDictionary<string, string> texts, string language)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(texts);
        string html = KnownCodeRegex().Replace(page.Content, code => ReplaceCode(code, texts, language));
        return HtmlMarkdownConverter.Convert(html);
    }

    /// <summary>
    /// Returns the title of a page: its title text, the path of the page if it has none.
    /// </summary>
    /// <param name="page">The page</param>
    /// <param name="texts">Texts by key, as stored in the database (HTML)</param>
    internal static string GetTitle(HelpPageSource page, IReadOnlyDictionary<string, string> texts)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(texts);
        if (page.TitleKey == null || !texts.TryGetValue(page.TitleKey, out string? title))
        {
            return page.Path;
        }
        string plainTitle = HtmlMarkdownConverter.ConvertToPlainText(title);
        return plainTitle.Length > 0 ? plainTitle : page.Path;
    }

    /// <summary>
    /// Returns the Razor code of the content of a page that the renderer does not know, which would be shown as text.
    /// </summary>
    /// <param name="content">Content of a page, see <see cref="HelpPageSource.Content"/></param>
    internal static List<string> FindUnknownCode(string content)
    {
        ArgumentNullException.ThrowIfNull(content);
        string withoutKnownCode = KnownCodeRegex().Replace(content, "");
        return UnknownCodeRegex().Matches(withoutKnownCode).Select(match => match.Value).Distinct().ToList();
    }

    /// <summary>
    /// Returns the replacement of a known piece of Razor code: a raw text as HTML, an encoded text as text, the
    /// language for a link, the address of the middleware server, an "@" for "@@", and nothing for an icon.
    /// </summary>
    private string ReplaceCode(Match code, IReadOnlyDictionary<string, string> texts, string language)
    {
        if (code.Groups["raw"].Success)
        {
            return texts.GetValueOrDefault(code.Groups["raw"].Value, "");
        }
        if (code.Groups["encoded"].Success)
        {
            string text = WebUtility.HtmlDecode(texts.GetValueOrDefault(code.Groups["encoded"].Value, ""));
            return WebUtility.HtmlEncode(text);
        }
        if (code.Groups["language"].Success)
        {
            return Uri.EscapeDataString(language);
        }
        if (code.Groups["middleware"].Success)
        {
            return WebUtility.HtmlEncode(middlewareServerUri);
        }
        return code.Groups["at"].Success ? "@" : "";
    }

    /// <summary>
    /// Matches the Razor code the help pages use: a raw text (group raw), an encoded text (group encoded), the language
    /// of the user (group language), the address of the middleware server (group middleware), an icon (group icon) and
    /// an escaped "@" (group at).
    /// </summary>
    [GeneratedRegex("""
        @\(Html\.Raw\(userConfig\.GetText\("(?<raw>[^"]+)"\)\)\)
        |@\(userConfig\.GetText\("(?<encoded>[^"]+)"\)\)
        |@userConfig\.GetText\("(?<encoded>[^"]+)"\)
        |@\(\$"\{userConfig\.(?:GetUserLanguage\(\)|User\.Language)\}"\)(?<language>)
        |@\(ConfigFile\.MiddlewareServerUri\)(?<middleware>)
        |@Icons\.\w+(?<icon>)
        |@@(?<at>)
        """, RegexOptions.IgnorePatternWhitespace | RegexOptions.CultureInvariant, kRegexTimeoutMilliseconds)]
    private static partial Regex KnownCodeRegex();

    /// <summary>
    /// Matches the start of other Razor code: an "@" followed by a letter, an underscore, "(", "{", or "*", unless it is
    /// part of a word such as an email address.
    /// </summary>
    [GeneratedRegex(@"(?<![\w.])@[\w({*][^\s<""]*", RegexOptions.CultureInvariant, kRegexTimeoutMilliseconds)]
    private static partial Regex UnknownCodeRegex();
}
