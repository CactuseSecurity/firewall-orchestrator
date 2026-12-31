using HtmlAgilityPack;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace FWO.Ai.Mcp.Help;

/// <summary>
/// Converts the HTML of a help page to Markdown, which an AI model reads with fewer tokens than HTML. It knows the
/// elements of the help pages and their texts: headings, paragraphs, line breaks, lists, links, bold and italic text,
/// code, code blocks, tables and rules. Other elements are replaced by their content; images, scripts, styles and the
/// head of a document are left out. Links to other help pages keep their path (<c>/help/...</c>) without query.
/// </summary>
internal sealed partial class HtmlMarkdownConverter
{
    /// <summary>Deepest nesting of elements that is converted; deeper elements are left out.</summary>
    internal const int kMaxDepth = 100;

    private const string kHelpRoute = HelpPageCatalog.kHelpRoute;
    private const string kListIndent = "  ";
    private const string kCodeFence = "```";
    private const int kRegexTimeoutMilliseconds = 1000;

    /// <summary>Line break requested before the next content: none, a new line, or a blank line.</summary>
    private const int kNoBreak = 0;
    private const int kLineBreak = 1;
    private const int kBlankLine = 2;

    /// <summary>Characters starting the query or fragment of a link target.</summary>
    private static readonly char[] kQueryStartCharacters = ['?', '#'];

    private static readonly Dictionary<string, Action<HtmlMarkdownConverter, HtmlNode>> kElementWriters = new(StringComparer.OrdinalIgnoreCase)
    {
        ["h1"] = (converter, element) => converter.WriteHeading(element, 1),
        ["h2"] = (converter, element) => converter.WriteHeading(element, 2),
        ["h3"] = (converter, element) => converter.WriteHeading(element, 3),
        ["h4"] = (converter, element) => converter.WriteHeading(element, 4),
        ["h5"] = (converter, element) => converter.WriteHeading(element, 5),
        ["h6"] = (converter, element) => converter.WriteHeading(element, 6),
        ["p"] = (converter, element) => converter.WriteBlock(element, kBlankLine),
        ["div"] = (converter, element) => converter.WriteBlock(element, kLineBreak),
        ["nav"] = (converter, element) => converter.WriteBlock(element, kLineBreak),
        ["br"] = (converter, _) => converter.RequestAdditionalBreak(),
        ["hr"] = (converter, _) => converter.WriteRule(),
        ["ul"] = (converter, element) => converter.WriteList(element, false),
        ["ol"] = (converter, element) => converter.WriteList(element, true),
        ["li"] = (converter, element) => converter.WriteListItem(element),
        ["a"] = (converter, element) => converter.WriteLink(element),
        ["b"] = (converter, element) => converter.WriteEmphasis(element, "**"),
        ["strong"] = (converter, element) => converter.WriteEmphasis(element, "**"),
        ["i"] = (converter, element) => converter.WriteEmphasis(element, "*"),
        ["em"] = (converter, element) => converter.WriteEmphasis(element, "*"),
        ["code"] = (converter, element) => converter.WriteInlineCode(element),
        ["pre"] = (converter, element) => converter.WriteCodeBlock(element),
        ["table"] = (converter, element) => converter.WriteTable(element),
        ["img"] = (_, _) => { },
        ["script"] = (_, _) => { },
        ["style"] = (_, _) => { },
        ["head"] = (_, _) => { }
    };

    private readonly StringBuilder output = new();
    private readonly List<ListState> lists = [];
    private readonly int baseDepth;
    private int depth;
    private int pendingBreak = kNoBreak;
    private bool afterListMarker;

    /// <summary>
    /// Creates a converter for elements nested at the given depth.
    /// </summary>
    private HtmlMarkdownConverter(int baseDepth)
    {
        this.baseDepth = baseDepth;
    }

    /// <summary>
    /// Returns the given HTML as Markdown.
    /// </summary>
    internal static string Convert(string html)
    {
        HtmlMarkdownConverter converter = new(0);
        converter.WriteChildren(LoadHtml(html));
        return converter.Finish();
    }

    /// <summary>
    /// Returns the text of the given HTML in one line, without markup, e.g. for a title.
    /// </summary>
    internal static string ConvertToPlainText(string html)
    {
        string text = WebUtility.HtmlDecode(LoadHtml(html).InnerText);
        return WhitespaceRegex().Replace(text, " ").Trim();
    }

    /// <summary>
    /// Parses the given HTML.
    /// </summary>
    private static HtmlNode LoadHtml(string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        HtmlDocument document = new();
        document.LoadHtml(html);
        return document.DocumentNode;
    }

    /// <summary>
    /// Returns the Markdown written: without blank lines at its start and end, without spaces at the end of a line and
    /// without more than one blank line in a row.
    /// </summary>
    private string Finish()
    {
        string markdown = TrailingSpacesRegex().Replace(output.ToString(), "");
        return MultipleBlankLinesRegex().Replace(markdown, "\n\n").Trim('\n');
    }

    /// <summary>
    /// Writes the children of a node, unless they are nested too deep.
    /// </summary>
    private void WriteChildren(HtmlNode node)
    {
        if (baseDepth + depth >= kMaxDepth)
        {
            return;
        }
        depth++;
        foreach (HtmlNode child in node.ChildNodes)
        {
            WriteNode(child);
        }
        depth--;
    }

    /// <summary>
    /// Writes a text or an element; comments are left out.
    /// </summary>
    private void WriteNode(HtmlNode node)
    {
        if (node is HtmlTextNode textNode)
        {
            WriteText(WebUtility.HtmlDecode(textNode.Text));
        }
        else if (node.NodeType == HtmlNodeType.Element)
        {
            Action<HtmlMarkdownConverter, HtmlNode> writeElement = kElementWriters.GetValueOrDefault(node.Name, (converter, element) => converter.WriteChildren(element));
            writeElement(this, node);
        }
    }

    /// <summary>
    /// Writes a text with its whitespace collapsed to single spaces; whitespace at the start of a line or after a space
    /// is left out.
    /// </summary>
    private void WriteText(string text)
    {
        string collapsedText = WhitespaceRegex().Replace(text, " ");
        bool afterSpace = output.Length > 0 && output[^1] == ' ';
        if (output.Length == 0 || afterSpace || afterListMarker || pendingBreak > kNoBreak)
        {
            collapsedText = collapsedText.TrimStart();
        }
        if (collapsedText.Length > 0)
        {
            WriteRaw(collapsedText);
        }
    }

    /// <summary>
    /// Writes text as it is, after the line break requested before it, indented to the content of the current list
    /// item.
    /// </summary>
    private void WriteRaw(string text)
    {
        StartContent(ContentIndent);
        output.Append(text);
    }

    /// <summary>
    /// Writes the line break requested before the next content followed by the given indent of the new line; a break at
    /// the start of the output is left out.
    /// </summary>
    private void StartContent(string indent)
    {
        if (output.Length == 0)
        {
            output.Append(indent);
        }
        else if (pendingBreak > kNoBreak)
        {
            output.Append('\n', pendingBreak).Append(indent);
        }
        pendingBreak = kNoBreak;
        afterListMarker = false;
    }

    /// <summary>Indent of a line holding content of the current list item.</summary>
    private string ContentIndent => string.Concat(Enumerable.Repeat(kListIndent, lists.Count));

    /// <summary>
    /// Requests at least the given line break before the next content, for a paragraph or a division. Right after the
    /// marker of a list item it is ignored, so that the content starts on the line of the marker.
    /// </summary>
    private void RequestBreak(int lineBreak)
    {
        if (!afterListMarker)
        {
            pendingBreak = Math.Max(pendingBreak, lineBreak);
        }
    }

    /// <summary>
    /// Requests one more line break before the next content, for a line break element: two in a row leave a blank line.
    /// Right after the marker of a list item it is ignored, like <see cref="RequestBreak"/>.
    /// </summary>
    private void RequestAdditionalBreak()
    {
        if (!afterListMarker)
        {
            pendingBreak = Math.Min(pendingBreak + 1, kBlankLine);
        }
    }

    /// <summary>
    /// Requests at least the given line break before the next content, also right after the marker of a list item, for
    /// content that has to start a line of its own: a heading, a list, a list item, a code block, a table or a rule.
    /// </summary>
    private void ForceBreak(int lineBreak)
    {
        pendingBreak = Math.Max(pendingBreak, lineBreak);
        afterListMarker = false;
    }

    /// <summary>
    /// Writes a heading of the given level in a block of its own.
    /// </summary>
    private void WriteHeading(HtmlNode element, int level)
    {
        string heading = ConvertInline(element);
        if (heading.Length == 0)
        {
            return;
        }
        ForceBreak(kBlankLine);
        StartContent("");
        output.Append('#', level).Append(' ').Append(heading);
        ForceBreak(kBlankLine);
    }

    /// <summary>
    /// Writes the content of a block element, separated from the content around it by the given line break.
    /// </summary>
    private void WriteBlock(HtmlNode element, int lineBreak)
    {
        RequestBreak(lineBreak);
        WriteChildren(element);
        RequestBreak(lineBreak);
    }

    /// <summary>
    /// Writes a horizontal rule.
    /// </summary>
    private void WriteRule()
    {
        ForceBreak(kBlankLine);
        WriteRaw("---");
        ForceBreak(kBlankLine);
    }

    /// <summary>
    /// Writes a list; its items are numbered if it is ordered.
    /// </summary>
    private void WriteList(HtmlNode element, bool ordered)
    {
        ForceBreak(lists.Count == 0 ? kBlankLine : kLineBreak);
        lists.Add(new ListState(ordered));
        WriteChildren(element);
        lists.RemoveAt(lists.Count - 1);
        ForceBreak(lists.Count == 0 ? kBlankLine : kLineBreak);
    }

    /// <summary>
    /// Writes a list item on a line of its own, with the marker of its list; an item outside of a list is written as
    /// item of an unordered list. The items follow each other without blank line, also after a paragraph in an item.
    /// </summary>
    private void WriteListItem(HtmlNode element)
    {
        bool outsideOfList = lists.Count == 0;
        if (outsideOfList)
        {
            lists.Add(new ListState(false));
        }
        ListState list = lists[^1];
        list.ItemCount++;
        ForceBreak(kLineBreak);
        if (list.ItemCount > 1)
        {
            pendingBreak = kLineBreak;
        }
        StartContent(string.Concat(Enumerable.Repeat(kListIndent, lists.Count - 1)));
        output.Append(list.Ordered ? $"{list.ItemCount}. " : "- ");
        afterListMarker = true;
        WriteChildren(element);
        ForceBreak(kLineBreak);
        if (outsideOfList)
        {
            lists.RemoveAt(lists.Count - 1);
        }
    }

    /// <summary>
    /// Writes a link with its text and target; a link to another help page keeps its path without query, a link without
    /// usable target only its text.
    /// </summary>
    private void WriteLink(HtmlNode element)
    {
        string text = ConvertInline(element);
        string target = NormalizeLinkTarget(WebUtility.HtmlDecode(element.GetAttributeValue("href", "")).Trim());
        if (target.Length == 0)
        {
            WriteText(text);
            return;
        }
        WriteSpaceBefore(element);
        WriteRaw(text.Length == 0 || text == target ? $"<{target}>" : $"[{text.Replace("]", "\\]")}]({target})");
        WriteSpaceAfter(element);
    }

    /// <summary>
    /// Returns the target of a link: the path of a link to a help page without query and fragment, nothing for a link to
    /// the same page or a script.
    /// </summary>
    private static string NormalizeLinkTarget(string target)
    {
        if (target.StartsWith('#') || target.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase))
        {
            return "";
        }
        if (!target.StartsWith(kHelpRoute, StringComparison.OrdinalIgnoreCase))
        {
            return target;
        }
        int queryStart = target.IndexOfAny(kQueryStartCharacters);
        string path = queryStart < 0 ? target : target[..queryStart];
        return path.Length > kHelpRoute.Length ? path.TrimEnd('/') : path;
    }

    /// <summary>
    /// Writes bold or italic text with the given marker.
    /// </summary>
    private void WriteEmphasis(HtmlNode element, string marker)
    {
        string text = ConvertInline(element);
        if (text.Length == 0)
        {
            return;
        }
        WriteSpaceBefore(element);
        WriteRaw($"{marker}{text}{marker}");
        WriteSpaceAfter(element);
    }

    /// <summary>
    /// Writes inline code, in a single line.
    /// </summary>
    private void WriteInlineCode(HtmlNode element)
    {
        string code = WhitespaceRegex().Replace(WebUtility.HtmlDecode(element.InnerText), " ").Trim();
        if (code.Length == 0)
        {
            return;
        }
        string fence = code.Contains('`') ? "``" : "`";
        WriteSpaceBefore(element);
        WriteRaw($"{fence}{code}{fence}");
        WriteSpaceAfter(element);
    }

    /// <summary>
    /// Writes a block of preformatted code as fenced code block, keeping its lines without the blank lines at its start
    /// and end; the language is taken from the data-lang attribute.
    /// </summary>
    private void WriteCodeBlock(HtmlNode element)
    {
        IEnumerable<string> lines = WebUtility.HtmlDecode(element.InnerText).Replace("\r\n", "\n").Split('\n');
        List<string> codeLines = lines.SkipWhile(string.IsNullOrWhiteSpace).Reverse().SkipWhile(string.IsNullOrWhiteSpace).Reverse().ToList();
        if (codeLines.Count == 0)
        {
            return;
        }
        string indent = ContentIndent;
        string language = element.GetAttributeValue("data-lang", "");
        ForceBreak(kBlankLine);
        StartContent(indent);
        output.Append(kCodeFence).Append(language).Append('\n');
        foreach (string line in codeLines)
        {
            output.Append(indent).Append(line).Append('\n');
        }
        output.Append(indent).Append(kCodeFence);
        ForceBreak(kBlankLine);
    }

    /// <summary>
    /// Writes a table as Markdown table, taking its first row as header.
    /// </summary>
    private void WriteTable(HtmlNode element)
    {
        List<List<string>> rows = element.Descendants("tr")
            .Select(row => row.ChildNodes.Where(IsTableCell).Select(cell => ConvertInline(cell).Replace("|", "\\|")).ToList())
            .Where(cells => cells.Count > 0)
            .ToList();
        if (rows.Count == 0)
        {
            return;
        }
        int columnCount = rows.Max(cells => cells.Count);
        ForceBreak(kBlankLine);
        StartContent("");
        output.Append(FormatTableRow(rows[0], columnCount)).Append('\n');
        output.Append(FormatTableRow(Enumerable.Repeat("---", columnCount).ToList(), columnCount));
        foreach (List<string> cells in rows.Skip(1))
        {
            output.Append('\n').Append(FormatTableRow(cells, columnCount));
        }
        ForceBreak(kBlankLine);
    }

    /// <summary>
    /// Tells whether a node is a cell of a table row.
    /// </summary>
    private static bool IsTableCell(HtmlNode node)
    {
        return node.Name.Equals("td", StringComparison.OrdinalIgnoreCase) || node.Name.Equals("th", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Returns a row of a Markdown table with the given number of columns; missing cells are left empty.
    /// </summary>
    private static string FormatTableRow(List<string> cells, int columnCount)
    {
        IEnumerable<string> paddedCells = cells.Concat(Enumerable.Repeat("", columnCount - cells.Count));
        return $"| {string.Join(" | ", paddedCells)} |";
    }

    /// <summary>
    /// Returns the content of an element as Markdown in a single line, e.g. for a heading, a link text or a table cell.
    /// </summary>
    private string ConvertInline(HtmlNode element)
    {
        HtmlMarkdownConverter converter = new(baseDepth + depth);
        converter.WriteChildren(element);
        return WhitespaceRegex().Replace(converter.Finish(), " ").Trim();
    }

    /// <summary>
    /// Writes a space before inline markup if the element starts with whitespace, which the markup does not keep.
    /// </summary>
    private void WriteSpaceBefore(HtmlNode element)
    {
        string text = element.InnerText;
        if (text.Length > 0 && char.IsWhiteSpace(text[0]))
        {
            WriteText(" ");
        }
    }

    /// <summary>
    /// Writes a space after inline markup if the element ends with whitespace, which the markup does not keep.
    /// </summary>
    private void WriteSpaceAfter(HtmlNode element)
    {
        string text = element.InnerText;
        if (text.Length > 0 && char.IsWhiteSpace(text[^1]))
        {
            WriteText(" ");
        }
    }

    /// <summary>Matches a run of whitespace.</summary>
    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant, kRegexTimeoutMilliseconds)]
    private static partial Regex WhitespaceRegex();

    /// <summary>Matches spaces and tabs at the end of a line.</summary>
    [GeneratedRegex(@"[ \t]+(?=\n|\z)", RegexOptions.CultureInvariant, kRegexTimeoutMilliseconds)]
    private static partial Regex TrailingSpacesRegex();

    /// <summary>Matches more than one blank line.</summary>
    [GeneratedRegex(@"\n{3,}", RegexOptions.CultureInvariant, kRegexTimeoutMilliseconds)]
    private static partial Regex MultipleBlankLinesRegex();

    /// <summary>
    /// State of a list being written: whether it is ordered and how many items it has so far.
    /// </summary>
    private sealed class ListState(bool ordered)
    {
        /// <summary>Whether the items are numbered.</summary>
        internal bool Ordered { get; } = ordered;

        /// <summary>Number of items written so far.</summary>
        internal int ItemCount { get; set; }
    }
}
