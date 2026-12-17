using FWO.Logging;
using System.Reflection;
using System.Text.RegularExpressions;

namespace FWO.Ai.Mcp.Help;

/// <summary>
/// A page of the FWO online help, read from its Razor source in the UI (FWO.UI/Pages/Help).
/// </summary>
/// <param name="Path">Path of the page below /help, e.g. "reporting/filter"</param>
/// <param name="TitleKey">Text key of the first heading of the page, its title; null if the heading has no text key</param>
/// <param name="Content">Razor markup of the page without directives, code blocks, sections and comments, see
/// <see cref="HelpPageRenderer"/></param>
/// <param name="TextKeys">Keys of the texts the page shows, each once, in the order of the page</param>
internal sealed record HelpPageSource(string Path, string? TitleKey, string Content, IReadOnlyList<string> TextKeys);

/// <summary>
/// The pages of the FWO online help, read from the Razor sources of the UI that are embedded into this server (see the
/// project file). A page is a source with a <c>@page "/help/..."</c> directive; the start page (<c>/help</c>), the layout
/// and the sidebars are left out, as they only link to the other pages. The page itself holds the structure (headings,
/// lists, code samples) and the keys of its texts, which come from the API in the language of the user, see
/// <see cref="HelpPageRenderer"/>.
/// </summary>
internal sealed partial class HelpPageCatalog
{
    /// <summary>Prefix of the names of the embedded help pages; keep in step with the project file.</summary>
    internal const string kResourcePrefix = "FWO.Ai.Mcp.HelpPages.";

    /// <summary>Route of the online help in the UI, the start of the route of every help page.</summary>
    internal const string kHelpRoute = "/help";

    private const string kLogTitle = "MCP help pages";
    private const string kRazorExtension = ".cshtml";
    private const int kRegexTimeoutMilliseconds = 1000;

    private readonly Dictionary<string, HelpPageSource> pagesByPath;

    /// <summary>
    /// Creates the catalog of the given pages.
    /// </summary>
    /// <param name="pages">Pages of the catalog, with distinct paths</param>
    internal HelpPageCatalog(IEnumerable<HelpPageSource> pages)
    {
        pagesByPath = new Dictionary<string, HelpPageSource>(StringComparer.OrdinalIgnoreCase);
        foreach (HelpPageSource page in pages)
        {
            pagesByPath[page.Path] = page;
        }
        Pages = pagesByPath.Values.OrderBy(page => page.Path, StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// The pages, ordered by path.
    /// </summary>
    internal IReadOnlyList<HelpPageSource> Pages { get; }

    /// <summary>
    /// Returns the page with the given path, ignoring case; null if there is none.
    /// </summary>
    internal HelpPageSource? Find(string path)
    {
        return pagesByPath.GetValueOrDefault(path);
    }

    /// <summary>
    /// Reads the help pages embedded into this server. A page that cannot be read is left out and logged.
    /// </summary>
    internal static HelpPageCatalog LoadEmbedded()
    {
        Assembly assembly = typeof(HelpPageCatalog).Assembly;
        List<HelpPageSource> pages = [];
        foreach (string resourceName in assembly.GetManifestResourceNames().Where(IsHelpPageResource))
        {
            using Stream stream = assembly.GetManifestResourceStream(resourceName)
                ?? throw new InvalidOperationException($"The embedded help page {resourceName} cannot be read.");
            using StreamReader reader = new(stream);
            HelpPageSource? page = ParseLogged(resourceName, reader.ReadToEnd());
            if (page != null)
            {
                pages.Add(page);
            }
        }
        if (pages.Count == 0)
        {
            Log.WriteWarning(kLogTitle, "No help pages are embedded into the MCP server, the help tools find no page.");
        }
        return new HelpPageCatalog(pages);
    }

    /// <summary>
    /// Reads a help page from its Razor source: the path from its <c>@page</c> directive, the title from its first
    /// heading, and the content without directives, code blocks (<c>@{ ... }</c>), sections (the sidebar) and comments.
    /// </summary>
    /// <param name="source">Razor source of the page</param>
    /// <returns>The page; null if the source is no help page or the start page of the help.</returns>
    /// <exception cref="FormatException">A code block or section of the source is not closed.</exception>
    internal static HelpPageSource? Parse(string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        Match route = PageDirectiveRegex().Match(source);
        if (!route.Success || !route.Groups["route"].Value.StartsWith(kHelpRoute, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        string path = route.Groups["route"].Value[kHelpRoute.Length..].Trim('/');
        if (path.Length == 0)
        {
            return null;
        }
        string content = RemoveCodeBlocks(DirectiveLineRegex().Replace(CommentRegex().Replace(source, ""), "")).Trim();
        List<string> textKeys = TextKeyRegex().Matches(content).Select(match => match.Groups["key"].Value).Distinct().ToList();
        return new HelpPageSource(path, GetTitleKey(content), content, textKeys);
    }

    /// <summary>
    /// Tells whether an embedded resource is a help page.
    /// </summary>
    private static bool IsHelpPageResource(string resourceName)
    {
        return resourceName.StartsWith(kResourcePrefix, StringComparison.Ordinal)
            && resourceName.EndsWith(kRazorExtension, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Reads a help page, logging a page that cannot be read or holds Razor code the renderer does not know.
    /// </summary>
    private static HelpPageSource? ParseLogged(string resourceName, string source)
    {
        try
        {
            HelpPageSource? page = Parse(source);
            List<string> unknownCode = page == null ? [] : HelpPageRenderer.FindUnknownCode(page.Content);
            if (unknownCode.Count > 0)
            {
                Log.WriteWarning(kLogTitle, $"The help page {resourceName} holds Razor code the MCP server does not render: {string.Join(", ", unknownCode)}");
            }
            return page;
        }
        catch (FormatException exception)
        {
            Log.WriteError(kLogTitle, $"The help page {resourceName} cannot be read and is left out.", exception);
            return null;
        }
    }

    /// <summary>
    /// Returns the key of the first text of the first heading, null if the page has no heading with a text key.
    /// </summary>
    private static string? GetTitleKey(string content)
    {
        Match heading = HeadingRegex().Match(content);
        if (!heading.Success)
        {
            return null;
        }
        Match key = TextKeyRegex().Match(heading.Groups["heading"].Value);
        return key.Success ? key.Groups["key"].Value : null;
    }

    /// <summary>
    /// Removes the code blocks (<c>@{ ... }</c>) and sections (<c>@section name { ... }</c>) with all they hold.
    /// </summary>
    /// <exception cref="FormatException">A code block or section is not closed.</exception>
    private static string RemoveCodeBlocks(string content)
    {
        string remaining = content;
        Match block = CodeBlockStartRegex().Match(remaining);
        while (block.Success)
        {
            int blockEnd = FindClosingBrace(remaining, block.Index + block.Length - 1);
            remaining = remaining.Remove(block.Index, blockEnd + 1 - block.Index);
            block = CodeBlockStartRegex().Match(remaining);
        }
        return remaining;
    }

    /// <summary>
    /// Returns the index of the brace closing the one at the given index.
    /// </summary>
    /// <exception cref="FormatException">The brace is not closed.</exception>
    private static int FindClosingBrace(string content, int openingBraceIndex)
    {
        int depth = 0;
        for (int index = openingBraceIndex; index < content.Length; index++)
        {
            depth += content[index] switch
            {
                '{' => 1,
                '}' => -1,
                _ => 0
            };
            if (depth == 0)
            {
                return index;
            }
        }
        throw new FormatException("A code block or section of the help page is not closed.");
    }

    /// <summary>Matches the <c>@page</c> directive and captures the route.</summary>
    [GeneratedRegex(@"^\s*@page\s+""(?<route>[^""]*)""", RegexOptions.Multiline | RegexOptions.CultureInvariant, kRegexTimeoutMilliseconds)]
    private static partial Regex PageDirectiveRegex();

    /// <summary>Matches a line holding a directive without content: page, model, using, inject, layout.</summary>
    [GeneratedRegex(@"^[ \t]*@(?:page|model|using|inject|layout)\b[^\r\n]*\r?\n?", RegexOptions.Multiline | RegexOptions.CultureInvariant, kRegexTimeoutMilliseconds)]
    private static partial Regex DirectiveLineRegex();

    /// <summary>Matches a Razor comment.</summary>
    [GeneratedRegex(@"@\*.*?\*@", RegexOptions.Singleline | RegexOptions.CultureInvariant, kRegexTimeoutMilliseconds)]
    private static partial Regex CommentRegex();

    /// <summary>Matches the start of a code block or section up to its opening brace.</summary>
    [GeneratedRegex(@"@(?:section\s+\w+\s*)?\{", RegexOptions.CultureInvariant, kRegexTimeoutMilliseconds)]
    private static partial Regex CodeBlockStartRegex();

    /// <summary>Matches the text key of a call of GetText.</summary>
    [GeneratedRegex(@"userConfig\.GetText\(""(?<key>[^""]+)""\)", RegexOptions.CultureInvariant, kRegexTimeoutMilliseconds)]
    internal static partial Regex TextKeyRegex();

    /// <summary>Matches the first heading and captures its content.</summary>
    [GeneratedRegex(@"<h[1-6][^>]*>(?<heading>.*?)</h[1-6]\s*>", RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, kRegexTimeoutMilliseconds)]
    private static partial Regex HeadingRegex();
}
