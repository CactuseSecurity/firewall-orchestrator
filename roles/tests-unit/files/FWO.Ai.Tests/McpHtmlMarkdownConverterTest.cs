using FWO.Ai.Mcp.Help;
using NUnit.Framework;

namespace FWO.Ai.Tests;

/// <summary>
/// Tests the conversion of the HTML of the help pages to Markdown.
/// </summary>
[TestFixture]
[Parallelizable]
internal class McpHtmlMarkdownConverterTest
{
    private static readonly List<TestCaseData> kConversions =
    [
        new TestCaseData("<h3>Filter</h3><p>All filters.</p><h4>Keywords</h4>", "### Filter\n\nAll filters.\n\n#### Keywords")
            .SetName("Convert_HeadingsAndParagraphs"),
        new TestCaseData("  Some   text\n   on\tlines  ", "Some text on lines").SetName("Convert_CollapsesWhitespace"),
        new TestCaseData("first<br>second<br><br>third", "first\nsecond\n\nthird").SetName("Convert_LineBreaks"),
        new TestCaseData("<ul><li>one</li><li>two<ul><li>nested</li></ul></li></ul>after", "- one\n- two\n  - nested\n\nafter")
            .SetName("Convert_NestedList"),
        new TestCaseData("<ol><li>first</li><li>second</li></ol>", "1. first\n2. second").SetName("Convert_OrderedList"),
        new TestCaseData("<li> item without list</li><li>next</li>", "- item without list\n- next").SetName("Convert_ListItemOutsideOfList"),
        new TestCaseData("<ul><li><p>para</p><p>more</p></li><li></li><li>last</li></ul>", "- para\n\n  more\n-\n- last")
            .SetName("Convert_BlocksInListItem"),
        new TestCaseData("see <a href=\"https://example.com/x\">the docs</a>.", "see [the docs](https://example.com/x).").SetName("Convert_Link"),
        new TestCaseData("see<a href=\"https://example.com/x\"> the docs </a>now", "see [the docs](https://example.com/x) now")
            .SetName("Convert_LinkWithSpacesInItsText"),
        new TestCaseData("<a href=\"https://example.com\">https://example.com</a>", "<https://example.com>").SetName("Convert_LinkNamedByItsTarget"),
        new TestCaseData("<a href=\"/help/settings/ai/?lang=German#top\">AI settings</a>", "[AI settings](/help/settings/ai)")
            .SetName("Convert_LinkToHelpPageWithoutQuery"),
        new TestCaseData("<a href=\"#top\">top</a> and <a href=\"javascript:alert(1)\">click</a> <a>plain</a>", "top and click plain")
            .SetName("Convert_LinkWithoutUsableTarget"),
        new TestCaseData("<a href=\"https://x.test\">a [b] c</a>", "[a [b\\] c](https://x.test)").SetName("Convert_LinkTextWithBracket"),
        new TestCaseData("a<b> bold </b>and <i>italic</i> <strong>strong</strong><em>em</em>", "a **bold** and *italic* **strong***em*")
            .SetName("Convert_Emphasis"),
        new TestCaseData("run <code> ls  -l </code> or <code>a`b</code><code> </code>", "run `ls -l` or ``a`b``").SetName("Convert_InlineCode"),
        new TestCaseData("<pre class=\"code-block\" data-lang=\"bash\">\n<code>\ncurl --header 'x: &lt;pwd&gt;' \\\n    --data '{}'\n</code>\n</pre>",
            "```bash\ncurl --header 'x: <pwd>' \\\n    --data '{}'\n```").SetName("Convert_CodeBlock"),
        new TestCaseData("<pre class=\"code-block\">\n<code>\n  {\n\n    \"data\": 1\n  }\n</code>\n    </pre>", "```\n  {\n\n    \"data\": 1\n  }\n```")
            .SetName("Convert_CodeBlockWithoutBlankLinesAtStartAndEnd"),
        new TestCaseData("<ul><li>Example:<pre>a\nb</pre></li></ul>", "- Example:\n\n  ```\n  a\n  b\n  ```").SetName("Convert_CodeBlockInListItem"),
        new TestCaseData("<table><thead><tr><th>Key</th><th>Value</th></tr></thead><tbody><tr><td>a|b</td><td><b>c</b></td></tr><tr><td>d</td></tr></tbody></table>",
            "| Key | Value |\n| --- | --- |\n| a\\|b | **c** |\n| d |  |").SetName("Convert_Table"),
        new TestCaseData("above<hr>below", "above\n\n---\n\nbelow").SetName("Convert_Rule"),
        new TestCaseData("<span class=\"x\">icon</span> <img src=\"x.png\"><script>alert(1)</script><style>p{}</style>text<!-- comment -->",
            "icon text").SetName("Convert_LeavesOutImagesScriptsStylesAndComments"),
        new TestCaseData("Gr&ouml;&szlig;e &amp; &quot;Wert&quot; &lt;b&gt;", "Größe & \"Wert\" <b>").SetName("Convert_DecodesEntities"),
        new TestCaseData("<div>one</div><div>two</div><small>three</small>", "one\ntwo\nthree").SetName("Convert_Divisions"),
        new TestCaseData("<table></table>text<pre> </pre>", "text").SetName("Convert_EmptyTableAndCodeBlock"),
        new TestCaseData("<h2> </h2><b> </b>text", "text").SetName("Convert_EmptyHeadingAndEmphasis")
    ];

    /// <summary>
    /// Verifies the Markdown of the elements of the help pages.
    /// </summary>
    [TestCaseSource(nameof(kConversions))]
    public void Convert_ReturnsMarkdown(string html, string expectedMarkdown)
    {
        Assert.That(HtmlMarkdownConverter.Convert(html), Is.EqualTo(expectedMarkdown));
    }

    /// <summary>
    /// Verifies that elements nested deeper than the maximum depth are left out instead of overflowing the stack.
    /// </summary>
    [Test]
    public void Convert_DeeplyNestedElements_LeavesOutTheDeepestOnes()
    {
        int depth = HtmlMarkdownConverter.kMaxDepth * 2;
        string html = string.Concat(Enumerable.Repeat("<span>", depth)) + "deep" + string.Concat(Enumerable.Repeat("</span>", depth)) + "top";

        Assert.That(HtmlMarkdownConverter.Convert(html), Is.EqualTo("top"));
    }

    /// <summary>
    /// Verifies that the plain text of HTML is its text in one line, without markup.
    /// </summary>
    [Test]
    public void ConvertToPlainText_ReturnsTextInOneLine()
    {
        Assert.That(HtmlMarkdownConverter.ConvertToPlainText(" <b>Report</b>\n  &amp; <i>Filter</i> "), Is.EqualTo("Report & Filter"));
    }
}
