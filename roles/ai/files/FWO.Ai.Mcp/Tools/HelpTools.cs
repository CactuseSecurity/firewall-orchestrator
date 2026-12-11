using FWO.Ai.Mcp.Help;
using FWO.Ai.Mcp.Prompts;
using FWO.Basics;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using System.ComponentModel;

namespace FWO.Ai.Mcp.Tools;

/// <summary>
/// A page of the FWO online help, as listed by <see cref="HelpTools.ListHelpPages"/>.
/// </summary>
/// <param name="Path">Path of the page below /help, to pass to get_help_page</param>
/// <param name="Title">Title of the page in the requested language</param>
internal record HelpPageInfo(string Path, string Title);

/// <summary>
/// MCP tools reading the FWO online help, which explains how to use FWO: its pages for reporting, workflow,
/// recertification, modelling, monitoring, settings, the AI functions and the API. The pages are those of the UI (see
/// <see cref="HelpPageCatalog"/>); their texts are read from the API with the JWT of the caller, in the requested
/// language, see <see cref="HelpTextSource"/>. Every FWO user may read the help.
/// </summary>
/// <param name="catalog">The help pages</param>
/// <param name="renderer">Renders a help page as Markdown</param>
/// <param name="textSource">Reads the texts of the help pages</param>
[Authorize]
internal class HelpTools(HelpPageCatalog catalog, HelpPageRenderer renderer, HelpTextSource textSource)
{
    /// <summary>Maximum length of the path of a help page.</summary>
    internal const int kMaxPathLength = 128;

    private const string kLanguageDescription = "Language of the help, e.g. English or German, as named in FWO; English if not given";

    private static readonly HashSet<char> kPathSeparators = ['/', '-', '_', '.'];

    /// <summary>
    /// Lists the pages of the online help with path and title.
    /// </summary>
    /// <param name="language">Language of the titles; English if not given</param>
    /// <param name="cancellationToken">Cancels reading the titles</param>
    /// <exception cref="McpException">The language is no language name.</exception>
    [McpServerTool(ReadOnly = true)]
    [Description("Lists the pages of the Firewall Orchestrator (FWO) online help, which explains how to use FWO: the path of each page, to pass to get_help_page, and its title.")]
    public async Task<List<HelpPageInfo>> ListHelpPages([Description(kLanguageDescription)] string? language = null,
        CancellationToken cancellationToken = default)
    {
        string helpLanguage = RequestApplicationPrompts.ValidateLanguage(language) ?? GlobalConst.kEnglish;
        List<string> titleKeys = catalog.Pages.Select(page => page.TitleKey).OfType<string>().Distinct().ToList();
        Dictionary<string, string> titles = await textSource.GetTextsAsync(titleKeys, helpLanguage, cancellationToken);
        return catalog.Pages.Select(page => new HelpPageInfo(page.Path, HelpPageRenderer.GetTitle(page, titles))).ToList();
    }

    /// <summary>
    /// Returns a page of the online help as Markdown.
    /// </summary>
    /// <param name="path">Path of the page, as listed by <see cref="ListHelpPages"/></param>
    /// <param name="language">Language of the page; English if not given</param>
    /// <param name="cancellationToken">Cancels reading the texts of the page</param>
    /// <exception cref="McpException">The path is no path of a help page, or the language is no language name.</exception>
    [McpServerTool(ReadOnly = true)]
    [Description("Returns a page of the Firewall Orchestrator (FWO) online help as Markdown. Links to other help pages have the form /help/<path>; pass the path to this tool to read them.")]
    public async Task<string> GetHelpPage(
        [Description("Path of the help page as listed by list_help_pages, e.g. reporting/filter")] string path,
        [Description(kLanguageDescription)] string? language = null,
        CancellationToken cancellationToken = default)
    {
        string helpLanguage = RequestApplicationPrompts.ValidateLanguage(language) ?? GlobalConst.kEnglish;
        string normalizedPath = NormalizePath(path);
        HelpPageSource page = catalog.Find(normalizedPath)
            ?? throw new McpException($"There is no help page \"{normalizedPath}\". Call list_help_pages for the paths of the help pages.");
        Dictionary<string, string> texts = await textSource.GetTextsAsync(page.TextKeys.ToList(), helpLanguage, cancellationToken);
        return renderer.Render(page, texts, helpLanguage);
    }

    /// <summary>
    /// Returns the path of a help page without surrounding whitespace and slashes and without the route of the help,
    /// so that also a link to a help page (/help/...) is accepted.
    /// </summary>
    /// <exception cref="McpException">The path is longer than <see cref="kMaxPathLength"/> or holds other characters
    /// than ASCII letters, digits and "/", "-", "_" and ".".</exception>
    internal static string NormalizePath(string? path)
    {
        string trimmedPath = (path ?? "").Trim().Trim('/');
        string helpPrefix = HelpPageCatalog.kHelpRoute.TrimStart('/') + "/";
        if (trimmedPath.StartsWith(helpPrefix, StringComparison.OrdinalIgnoreCase))
        {
            trimmedPath = trimmedPath[helpPrefix.Length..];
        }
        if (trimmedPath.Length == 0 || trimmedPath.Length > kMaxPathLength || !trimmedPath.All(IsPathCharacter))
        {
            throw new McpException($"The path must be the path of a help page of at most {kMaxPathLength} letters, digits, \"/\", \"-\", \"_\" and \".\", as listed by list_help_pages.");
        }
        return trimmedPath;
    }

    /// <summary>
    /// Tells whether a character may be part of the path of a help page.
    /// </summary>
    private static bool IsPathCharacter(char character)
    {
        return char.IsAsciiLetterOrDigit(character) || kPathSeparators.Contains(character);
    }
}
