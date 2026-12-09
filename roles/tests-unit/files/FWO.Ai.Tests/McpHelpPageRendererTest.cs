using FWO.Ai.Mcp.Help;
using NUnit.Framework;

namespace FWO.Ai.Tests;

/// <summary>
/// Tests rendering a help page as Markdown with the texts of the user's language.
/// </summary>
[TestFixture]
[Parallelizable]
internal class McpHelpPageRendererTest
{
    private const string kLanguage = "German";
    private const string kPath = "reporting/filter";

    private static readonly HelpPageRenderer kRenderer = new(McpTestServer.kMiddlewareServerUri);
    private static readonly List<string> kNoTextKeys = [];
    private static readonly List<string> kUnknownCode = ["@DateTime.Now", "@(Model.Value)", "@if(x){"];
    private static readonly Dictionary<string, string> kBlankTitleTexts = new() { ["empty"] = "<b> </b>" };

    private static readonly Dictionary<string, string> kTexts = new()
    {
        ["title"] = "Filter &amp; <b>Suche</b>",
        ["H1"] = "<li>Alle Filter sind schreibungsunabh&auml;ngig, z.B. <code>src=cactus</code>.</li>",
        ["payload"] = "<img src=x onerror=\"alert(1)\"> \"quoted\" & 'single'"
    };

    private static readonly List<TestCaseData> kRenderings =
    [
        new TestCaseData("<h3>@userConfig.GetText(\"title\")</h3>", "### Filter & <b>Suche</b>").SetName("Render_EncodedText_IsShownAsText"),
        new TestCaseData("<h4>@(userConfig.GetText(\"payload\"))</h4>", "#### <img src=x onerror=\"alert(1)\"> \"quoted\" & 'single'")
            .SetName("Render_EncodedTextWithMarkup_IsShownAsText"),
        new TestCaseData("<ul>@(Html.Raw(userConfig.GetText(\"H1\")))</ul>", "- Alle Filter sind schreibungsunabhängig, z.B. `src=cactus`.")
            .SetName("Render_RawText_IsConvertedFromHtml"),
        new TestCaseData("<p>@(Html.Raw(userConfig.GetText(\"payload\")))</p>", "\"quoted\" & 'single'").SetName("Render_RawTextWithImage_LeavesOutImage"),
        new TestCaseData("<a href=\"/help/reporting/?lang=@($\"{userConfig.GetUserLanguage()}\")\">Reporting</a>", "[Reporting](/help/reporting)")
            .SetName("Render_LinkWithUserLanguage_KeepsHelpPath"),
        new TestCaseData("<a href=\"https://x.test/?lang=@($\"{userConfig.User.Language}\")\">x</a>", "[x](https://x.test/?lang=German)")
            .SetName("Render_OtherLinkWithUserLanguage_NamesLanguage"),
        new TestCaseData("<a href=\"@(ConfigFile.MiddlewareServerUri)api-docs/v1.json\">@(ConfigFile.MiddlewareServerUri)api-docs/v1.json</a>",
            $"<{McpTestServer.kMiddlewareServerUri}api-docs/v1.json>").SetName("Render_MiddlewareServerUri"),
        new TestCaseData("<span class=\"@Icons.Settings\"></span> mail: support@@example.com @userConfig.GetText(\"missing\")",
            "mail: support@example.com").SetName("Render_LeavesOutIconsAndMissingTexts")
    ];

    /// <summary>
    /// Verifies the Markdown of the Razor code the help pages use.
    /// </summary>
    [TestCaseSource(nameof(kRenderings))]
    public void Render_ReplacesRazorCode(string content, string expectedMarkdown)
    {
        HelpPageSource page = new(kPath, null, content, kNoTextKeys);

        Assert.That(kRenderer.Render(page, kTexts, kLanguage), Is.EqualTo(expectedMarkdown));
    }

    /// <summary>
    /// Verifies that the title is the plain text of the title text, and the path if the page has no title text.
    /// </summary>
    [Test]
    public void GetTitle_ReturnsTitleTextOrPath()
    {
        Assert.Multiple(() =>
        {
            Assert.That(HelpPageRenderer.GetTitle(new HelpPageSource(kPath, "title", "", kNoTextKeys), kTexts), Is.EqualTo("Filter & Suche"));
            Assert.That(HelpPageRenderer.GetTitle(new HelpPageSource(kPath, "missing", "", kNoTextKeys), kTexts), Is.EqualTo(kPath));
            Assert.That(HelpPageRenderer.GetTitle(new HelpPageSource(kPath, null, "", kNoTextKeys), kTexts), Is.EqualTo(kPath));
            Assert.That(HelpPageRenderer.GetTitle(new HelpPageSource(kPath, "empty", "", kNoTextKeys), kBlankTitleTexts),
                Is.EqualTo(kPath));
        });
    }

    /// <summary>
    /// Verifies that Razor code the renderer does not know is found, but not an email address or known code.
    /// </summary>
    [Test]
    public void FindUnknownCode_FindsOnlyUnknownCode()
    {
        const string content = "@DateTime.Now <b>@(Model.Value)</b> user@example.com @@ @userConfig.GetText(\"x\") @Icons.Help @if(x){";

        Assert.That(HelpPageRenderer.FindUnknownCode(content), Is.EqualTo(kUnknownCode));
    }
}
