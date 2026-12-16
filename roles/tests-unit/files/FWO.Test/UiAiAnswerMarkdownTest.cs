using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using FWO.Ui.Services;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Tests of the Markdown rendering of AI answers: formatting, raw html, links, images and the extensions that would
    /// copy attributes from the text.
    /// </summary>
    [TestFixture]
    internal class UiAiAnswerMarkdownTest
    {
        private const string kLinkText = "klick";

        private static readonly List<string> kRawHtmlPayloads =
        [
            "<img src=x onerror=alert(1)>",
            "\"><script>alert(1)</script>",
            "' onmouseover='x",
            "<a href=\"javascript:alert(1)\">x</a>"
        ];

        private static readonly List<string> kForeignUrls =
        [
            "javascript:alert(document.cookie)",
            "JaVaScRiPt:alert(1)",
            "jav&#x09;ascript:alert(1)",
            "data:text/html;base64,PHNjcmlwdD5hbGVydCgxKTwvc2NyaXB0Pg==",
            "vbscript:msgbox(1)",
            "https://evil.example/login",
            "//evil.example/login",
            "mailto:someone@evil.example"
        ];

        private static readonly List<string> kTableCells = ["7", "accept"];
        private static readonly List<string> kLocalLinkTargets = ["/help/ai", "settings/ai", "#top"];
        private static readonly List<string> kLocalLinkTexts = ["the AI help", "settings", "the top"];

        private static readonly List<string> kInjectedAttributes = ["onerror", "onmouseover", "onclick", "style", "id", "class", "src", "href"];

        /// <summary>Deeper than the 128 levels Markdig allows.</summary>
        private const int kTooDeepNesting = 200;

        /// <summary>Deep, but still within the levels Markdig allows.</summary>
        private const int kDeepNesting = 100;

        private static readonly List<string> kPlainTextClasses = [AiAnswerMarkdown.kPlainTextClass];

        /// <summary>A second line after the nesting, with markup that must stay text.</summary>
        private const string kSecondLine = "\n<img src=x onerror=alert(1)> & \"done\"";

        private static readonly List<string> kTooDeeplyNestedAnswers =
        [
            Repeat("> ", kTooDeepNesting) + "quote" + kSecondLine,
            Repeat("[", kTooDeepNesting) + "x" + kSecondLine,
            Repeat("- ", kTooDeepNesting) + "item" + kSecondLine,
            string.Concat(Enumerable.Range(0, kTooDeepNesting).Select(level => new string(' ', 2 * level) + "- item\n")) + kSecondLine,
            Repeat("*a ", kTooDeepNesting) + "x" + Repeat(" a*", kTooDeepNesting) + kSecondLine
        ];

        [TestCase(null)]
        [TestCase("")]
        public void ToHtml_ReturnsNothingForNoAnswer(string? markdown)
        {
            Assert.That(AiAnswerMarkdown.ToHtml(markdown), Is.Empty);
        }

        [Test]
        public void ToHtml_FormatsTheCommonMarkdownOfAnAnswer()
        {
            const string markdown = "## Rules\n\n**Rule 7** allows *ssh*, ~~telnet~~ is gone.\nSecond line.\n\n- one\n- [x] two\n\n"
                + "| Rule | Action |\n|---|---|\n| 7 | accept |\n\n```\nssh 10.0.0.1\n```\n\nUse `ping`.";

            IElement body = Parse(AiAnswerMarkdown.ToHtml(markdown));

            Assert.Multiple(() =>
            {
                Assert.That(body.QuerySelector("h2")?.TextContent, Is.EqualTo("Rules"));
                Assert.That(body.QuerySelector("strong")?.TextContent, Is.EqualTo("Rule 7"));
                Assert.That(body.QuerySelector("em")?.TextContent, Is.EqualTo("ssh"));
                Assert.That(body.QuerySelector("del")?.TextContent, Is.EqualTo("telnet"));
                Assert.That(body.QuerySelectorAll("p br"), Has.Length.EqualTo(1));
                Assert.That(body.QuerySelectorAll("ul li"), Has.Length.EqualTo(2));
                Assert.That(body.QuerySelector("li input[type=checkbox]")?.HasAttribute("checked"), Is.True);
                Assert.That(body.QuerySelectorAll("table td").Select(cell => cell.TextContent), Is.EqualTo(kTableCells));
                Assert.That(body.QuerySelector("pre code")?.TextContent, Is.EqualTo("ssh 10.0.0.1\n"));
                Assert.That(body.QuerySelector("p code")?.TextContent, Is.EqualTo("ping"));
            });
        }

        [TestCaseSource(nameof(kRawHtmlPayloads))]
        public void ToHtml_ShowsRawHtmlAsText(string payload)
        {
            IElement body = Parse(AiAnswerMarkdown.ToHtml(payload));

            Assert.Multiple(() =>
            {
                Assert.That(body.QuerySelector("p")?.TextContent, Is.EqualTo(payload));
                Assert.That(body.QuerySelectorAll("img, script, a"), Is.Empty);
                AssertNoInjectedAttributes(body);
            });
        }

        [Test]
        public void ToHtml_KeepsLinksToPagesOfTheApplication()
        {
            IElement body = Parse(AiAnswerMarkdown.ToHtml("See [the AI help](/help/ai), [settings](settings/ai \"AI settings\") and [the top](#top)."));

            IHtmlCollection<IElement> links = body.QuerySelectorAll("a");
            Assert.Multiple(() =>
            {
                Assert.That(links.Select(link => link.GetAttribute("href")), Is.EqualTo(kLocalLinkTargets));
                Assert.That(links.Select(link => link.TextContent), Is.EqualTo(kLocalLinkTexts));
                Assert.That(links[1].GetAttribute("title"), Is.EqualTo("AI settings"));
            });
        }

        [TestCase("/help/ai/chat")]
        [TestCase("help/ai")]
        [TestCase("/Help")]
        [TestCase("/help?lang=English#top")]
        public void ToHtml_OpensHelpPagesInANewTab(string url)
        {
            IElement body = Parse(AiAnswerMarkdown.ToHtml($"See [the help]({url})."));

            IElement? link = body.QuerySelector("a");
            Assert.Multiple(() =>
            {
                Assert.That(link?.GetAttribute("href"), Is.EqualTo(url));
                Assert.That(link?.GetAttribute("target"), Is.EqualTo("_blank"));
                Assert.That(link?.GetAttribute("rel"), Is.EqualTo("noopener noreferrer"));
            });
        }

        [TestCase("/settings/ai")]
        [TestCase("/helpdesk")]
        [TestCase("#help")]
        public void ToHtml_OpensOtherPagesOfTheApplicationInTheSameTab(string url)
        {
            IElement body = Parse(AiAnswerMarkdown.ToHtml($"See [the page]({url})."));

            IElement? link = body.QuerySelector("a");
            Assert.Multiple(() =>
            {
                Assert.That(link?.GetAttribute("href"), Is.EqualTo(url));
                Assert.That(link?.HasAttribute("target"), Is.False);
                Assert.That(link?.HasAttribute("rel"), Is.False);
            });
        }

        [Test]
        public void ToHtml_KeepsABackslashAfterTheLeadingSlashInThePath()
        {
            // Browsers read "/\host" like "//host"; the address must reach them with the backslash percent-encoded.
            IElement body = Parse(AiAnswerMarkdown.ToHtml($"Please [{kLinkText}](/\\evil.example/login) now."));

            Assert.That(body.QuerySelector("a")?.GetAttribute("href"), Is.EqualTo("/%5Cevil.example/login"));
        }

        [TestCaseSource(nameof(kForeignUrls))]
        public void ToHtml_ShowsOtherLinksAsTextWithTheirAddress(string url)
        {
            IElement body = Parse(AiAnswerMarkdown.ToHtml($"Please [{kLinkText}]({url}) now."));

            Assert.Multiple(() =>
            {
                Assert.That(body.QuerySelectorAll("a"), Is.Empty);
                Assert.That(body.TextContent.Trim(), Does.StartWith($"Please {kLinkText} ("));
                Assert.That(body.TextContent.Trim(), Does.EndWith(") now."));
            });
        }

        [Test]
        public void ToHtml_ShowsAReferenceLinkToAScriptAsText()
        {
            IElement body = Parse(AiAnswerMarkdown.ToHtml($"[{kLinkText}][r]\n\n[r]: javascript:alert(1)"));

            Assert.Multiple(() =>
            {
                Assert.That(body.QuerySelectorAll("a"), Is.Empty);
                Assert.That(body.TextContent.Trim(), Is.EqualTo($"{kLinkText} (javascript:alert(1))"));
            });
        }

        [TestCase("<javascript:alert(1)>", "javascript:alert(1)")]
        [TestCase("<https://evil.example/login>", "https://evil.example/login")]
        [TestCase("<someone@evil.example>", "someone@evil.example")]
        public void ToHtml_ShowsAutolinksAsText(string markdown, string expectedText)
        {
            IElement body = Parse(AiAnswerMarkdown.ToHtml(markdown));

            Assert.Multiple(() =>
            {
                Assert.That(body.QuerySelectorAll("a"), Is.Empty);
                Assert.That(body.TextContent.Trim(), Is.EqualTo(expectedText));
            });
        }

        [Test]
        public void ToHtml_DoesNotRepeatAnAddressThatIsTheLinkText()
        {
            IElement body = Parse(AiAnswerMarkdown.ToHtml("[https://example.com](https://example.com)"));

            Assert.That(body.TextContent.Trim(), Is.EqualTo("https://example.com"));
        }

        [TestCase("![logo](https://evil.example/x.png?d=secret)", "logo (https://evil.example/x.png?d=secret)")]
        [TestCase("![logo](/images/logo.png)", "logo (/images/logo.png)")]
        [TestCase("![](https://evil.example/x.png)", "https://evil.example/x.png")]
        [TestCase("![video](https://www.youtube.com/watch?v=dQw4w9WgXcQ)", "video (https://www.youtube.com/watch?v=dQw4w9WgXcQ)")]
        public void ToHtml_ShowsImagesAsText(string markdown, string expectedText)
        {
            IElement body = Parse(AiAnswerMarkdown.ToHtml(markdown));

            Assert.Multiple(() =>
            {
                Assert.That(body.QuerySelectorAll("img, iframe, video, audio"), Is.Empty);
                Assert.That(body.TextContent.Trim(), Is.EqualTo(expectedText));
            });
        }

        [Test]
        public void ToHtml_ShowsAnImageInsideALocalLinkAsText()
        {
            IElement body = Parse(AiAnswerMarkdown.ToHtml("[![logo](https://evil.example/x.png)](/help/ai)"));

            Assert.Multiple(() =>
            {
                Assert.That(body.QuerySelectorAll("img"), Is.Empty);
                Assert.That(body.QuerySelector("a")?.GetAttribute("href"), Is.EqualTo("/help/ai"));
                Assert.That(body.QuerySelector("a")?.TextContent, Is.EqualTo("logo (https://evil.example/x.png)"));
            });
        }

        [TestCase("**bold**{onmouseover=\"alert(1)\" style=\"position:fixed;inset:0\"}")]
        [TestCase("[x](/help/ai){href=\"javascript:alert(1)\" onclick=\"alert(1)\"}")]
        [TestCase("::: position-fixed top-0 w-100 h-100\nOverlay\n:::")]
        [TestCase("# Login {#app .d-none}")]
        public void ToHtml_TakesNoAttributesFromTheText(string markdown)
        {
            IElement body = Parse(AiAnswerMarkdown.ToHtml(markdown));

            Assert.Multiple(() =>
            {
                AssertNoInjectedAttributes(body, "a[href='/help/ai']");
                Assert.That(body.QuerySelectorAll("div"), Is.Empty);
            });
        }

        [Test]
        public void ToHtml_GivesHeadingsNoId()
        {
            IElement body = Parse(AiAnswerMarkdown.ToHtml("# Login"));

            Assert.Multiple(() =>
            {
                Assert.That(body.QuerySelector("h1")?.TextContent, Is.EqualTo("Login"));
                Assert.That(body.QuerySelectorAll("[id]"), Is.Empty);
            });
        }

        [TestCase("```d-none position-fixed top-0\nx\n```")]
        [TestCase("~~~d-none\nx\n~~~")]
        [TestCase("```x\"onmouseover=\"alert(1)\nx\n```")]
        [TestCase("```x&#32;d-none&#9;position-fixed\nx\n```")]
        public void ToHtml_GivesACodeBlockNoClassFromItsInfoString(string markdown)
        {
            // Markdig makes the info string of a fence a class "language-<info>". The prefix is no protection: entities
            // are decoded after the info string is split at whitespace, so "&#32;" would add the class "d-none".
            IElement body = Parse(AiAnswerMarkdown.ToHtml(markdown));

            Assert.Multiple(() =>
            {
                Assert.That(body.QuerySelector("pre code")?.TextContent, Is.EqualTo("x\n"));
                AssertNoInjectedAttributes(body);
            });
        }

        [TestCaseSource(nameof(kTooDeeplyNestedAnswers))]
        public void ToHtml_ShowsATooDeeplyNestedAnswerAsPlainText(string markdown)
        {
            string html = "";
            Assert.DoesNotThrow(() => html = AiAnswerMarkdown.ToHtml(markdown));

            IElement body = Parse(html);
            Assert.Multiple(() =>
            {
                Assert.That(body.Children.Select(element => element.ClassName), Is.EqualTo(kPlainTextClasses));
                Assert.That(body.QuerySelector("p")?.TextContent, Is.EqualTo(markdown));
                Assert.That(body.QuerySelectorAll("img, blockquote, ul, a, em"), Is.Empty);
            });
        }

        [Test]
        public void ToHtml_RendersDeepButAllowedNestingAsMarkdown()
        {
            IElement body = Parse(AiAnswerMarkdown.ToHtml(Repeat(">", kDeepNesting) + " quote"));

            Assert.Multiple(() =>
            {
                Assert.That(body.QuerySelectorAll("blockquote"), Has.Length.EqualTo(kDeepNesting));
                Assert.That(body.QuerySelectorAll($".{AiAnswerMarkdown.kPlainTextClass}"), Is.Empty);
            });
        }

        /// <summary>
        /// Repeats a piece of Markdown.
        /// </summary>
        private static string Repeat(string markdown, int count)
        {
            return string.Concat(Enumerable.Repeat(markdown, count));
        }

        /// <summary>
        /// Parses the html as the content of a body element.
        /// </summary>
        private static IElement Parse(string html)
        {
            return new HtmlParser().ParseDocument($"<body>{html}</body>").Body!;
        }

        /// <summary>
        /// Asserts that no element carries an attribute that the text could have set, except a kept local link.
        /// </summary>
        private static void AssertNoInjectedAttributes(IElement body, string? keptLinkSelector = null)
        {
            foreach (string attribute in kInjectedAttributes)
            {
                IEnumerable<IElement> carriers = body.QuerySelectorAll($"[{attribute}]")
                    .Where(element => keptLinkSelector == null || !element.Matches(keptLinkSelector) || attribute != "href");
                Assert.That(carriers, Is.Empty, $"injected attribute {attribute}");
            }
        }
    }
}
