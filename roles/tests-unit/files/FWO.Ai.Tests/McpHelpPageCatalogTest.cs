using FWO.Ai.Mcp.Help;
using NUnit.Framework;

namespace FWO.Ai.Tests;

/// <summary>
/// Tests reading the help pages of the UI embedded into the MCP server: the pages of the catalog, and how a Razor
/// source is read.
/// </summary>
[TestFixture]
[Parallelizable]
internal class McpHelpPageCatalogTest
{
    private const int kMinimumPageCount = 50;

    private const string kPageSource = """
        @page "/help/reporting/filter"
        @model FWO.Ui.Pages.Help.MainModel
        @{
            Layout = "HelpLayout";
        }
        @section sidebar{
            @{
                await Html.RenderPartialAsync("HelpReportingSidebar.cshtml");
            }
        }
        @using FWO.Config.Api
        @inject UserConfig userConfig

        <div class="p-2">
            <h3><span class="@Icons.Reporting"></span> @userConfig.GetText("filter_syntax")</h3>
            @* <li>@(Html.Raw(userConfig.GetText("H1100")))</li> *@
            <ul>
                @(Html.Raw(userConfig.GetText("H1101")))
                @(Html.Raw(userConfig.GetText("H1101")))
            </ul>
            <h4>@(userConfig.GetText("keywords"))</h4>
        </div>
        """;

    private static readonly List<string> kKnownPaths = ["reporting/filter", "ai/chat", "settings/ai", "API/query", "modelling/connections"];
    private static readonly List<string> kExpectedTextKeys = ["filter_syntax", "H1101", "keywords"];
    private static readonly List<string> kLeftOutCode = ["@page", "@model", "@using", "@inject", "@section", "Layout", "RenderPartialAsync", "@*"];

    private static readonly List<TestCaseData> kNoHelpPages =
    [
        new TestCaseData("<nav>sidebar without route</nav>").SetName("Parse_WithoutPageDirective_ReturnsNull"),
        new TestCaseData("@page \"/report/generation\"\n<div>other page</div>").SetName("Parse_OtherRoute_ReturnsNull"),
        new TestCaseData("@page \"/help\"\n<h2>@userConfig.GetText(\"help\")</h2>").SetName("Parse_StartPage_ReturnsNull"),
        new TestCaseData("@page \"/help/\"\n<h2>@userConfig.GetText(\"help\")</h2>").SetName("Parse_StartPageWithSlash_ReturnsNull")
    ];

    private static HelpPageCatalog catalog = null!;

    /// <summary>
    /// Reads the embedded help pages once.
    /// </summary>
    [OneTimeSetUp]
    public void LoadCatalog()
    {
        catalog = HelpPageCatalog.LoadEmbedded();
    }

    /// <summary>
    /// Verifies that the help pages of the UI are embedded, ordered by path, without the start page.
    /// </summary>
    [Test]
    public void LoadEmbedded_HoldsTheHelpPagesOfTheUi()
    {
        List<string> paths = catalog.Pages.Select(page => page.Path).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(paths, Has.Count.GreaterThan(kMinimumPageCount));
            Assert.That(paths, Is.SupersetOf(kKnownPaths));
            Assert.That(paths, Is.Ordered.Using((IComparer<string>)StringComparer.Ordinal));
            Assert.That(paths, Has.None.Empty);
            Assert.That(paths, Is.Unique);
        });
    }

    /// <summary>
    /// Verifies that every page has a title and texts and holds no Razor code the renderer would show as text, so that
    /// a help page using new Razor code is noticed.
    /// </summary>
    [Test]
    public void LoadEmbedded_PagesHaveTitleTextsAndOnlyKnownCode()
    {
        Assert.Multiple(() =>
        {
            foreach (HelpPageSource page in catalog.Pages)
            {
                Assert.That(page.TitleKey, Is.Not.Null, page.Path);
                Assert.That(page.TextKeys, Is.Not.Empty, page.Path);
                Assert.That(HelpPageRenderer.FindUnknownCode(page.Content), Is.Empty, page.Path);
                Assert.That(kLeftOutCode.Where(code => page.Content.Contains(code, StringComparison.Ordinal)), Is.Empty, page.Path);
            }
        });
    }

    /// <summary>
    /// Verifies that a page is found by its path, ignoring case, and that an unknown path finds none.
    /// </summary>
    [Test]
    public void Find_ByPath_IgnoresCase()
    {
        Assert.Multiple(() =>
        {
            Assert.That(catalog.Find("REPORTING/Filter")?.Path, Is.EqualTo("reporting/filter"));
            Assert.That(catalog.Find("api/query")?.Path, Is.EqualTo("API/query"));
            Assert.That(catalog.Find("reporting/unknown"), Is.Null);
        });
    }

    /// <summary>
    /// Verifies that a page is read with its path, the key of its first heading as title, its texts once each, and
    /// without directives, code blocks, the sidebar section and comments.
    /// </summary>
    [Test]
    public void Parse_HelpPage_ReadsPathTitleTextsAndContent()
    {
        HelpPageSource? page = HelpPageCatalog.Parse(kPageSource);

        Assert.That(page, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(page!.Path, Is.EqualTo("reporting/filter"));
            Assert.That(page.TitleKey, Is.EqualTo("filter_syntax"));
            Assert.That(page.TextKeys, Is.EqualTo(kExpectedTextKeys));
            Assert.That(page.Content, Does.StartWith("<div class=\"p-2\">"));
            Assert.That(kLeftOutCode.Where(code => page.Content.Contains(code, StringComparison.Ordinal)), Is.Empty);
            Assert.That(page.Content, Does.Not.Contain("H1100"));
        });
    }

    /// <summary>
    /// Verifies that a page without heading text has no title key.
    /// </summary>
    [Test]
    public void Parse_PageWithoutHeadingText_HasNoTitleKey()
    {
        HelpPageSource? page = HelpPageCatalog.Parse("@page \"/help/x\"\n<h3>Fixed title</h3>@userConfig.GetText(\"H1\")");

        Assert.Multiple(() =>
        {
            Assert.That(page?.TitleKey, Is.Null);
            Assert.That(HelpPageCatalog.Parse("@page \"/help/x\"\n<p>@userConfig.GetText(\"H1\")</p>")?.TitleKey, Is.Null);
        });
    }

    /// <summary>
    /// Verifies that sources which are no help page, and the start page of the help, are not read as pages.
    /// </summary>
    [TestCaseSource(nameof(kNoHelpPages))]
    public void Parse_NoHelpPage(string source)
    {
        Assert.That(HelpPageCatalog.Parse(source), Is.Null);
    }

    /// <summary>
    /// Verifies that a code block that is not closed is refused.
    /// </summary>
    [Test]
    public void Parse_UnclosedCodeBlock_Throws()
    {
        Assert.Throws<FormatException>(() => HelpPageCatalog.Parse("@page \"/help/x\"\n@section sidebar{ @{ x } \n<h3>title</h3>"));
    }
}
