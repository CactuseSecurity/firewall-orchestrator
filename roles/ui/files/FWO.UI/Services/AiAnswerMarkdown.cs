using System.Text;
using FWO.Encoders;
using Markdig;
using Markdig.Extensions.EmphasisExtras;
using Markdig.Renderers;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace FWO.Ui.Services
{
    /// <summary>
    /// Renders the Markdown of an AI answer as html for the chat panel (<c>AiChatPanel</c>).
    /// An answer is untrusted text: the model writes what the question, the help pages and the results of its tools
    /// (e.g. rule names and comments from imports) lead it to. The html can therefore only format. Raw html in the answer
    /// stays visible text, and only extensions are used that take no attributes, class names or ids from the text. Images
    /// are never loaded, and a link only stays a link when it points to a page of this application. Every other link is
    /// shown as text followed by its address, so an answer can neither run a script, nor load a resource, nor lead to
    /// another site with a single click. The Content-Security-Policy of the UI stays a second line of defence.
    /// A link to the online help opens in a new tab, as <c>HelpLink</c> does: the help pages are no Blazor pages, so
    /// opening one in the tab of the chat would end the circuit and with it the conversation.
    /// </summary>
    public static class AiAnswerMarkdown
    {
        private const string kHelpRoute = "help";
        private const string kHelpRoutePrefix = kHelpRoute + "/";

        /// <summary>
        /// Tables, strikethrough and task lists on top of CommonMark. Line breaks inside a paragraph are kept, as the
        /// model writes them for the reader. Extensions such as generic attributes, custom containers, media links or
        /// heading ids are left out on purpose, because they copy attributes or class names from the text into the html.
        /// </summary>
        private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
            .UsePipeTables()
            .UseEmphasisExtras(EmphasisExtraOptions.Strikethrough)
            .UseTaskLists()
            .UseSoftlineBreakAsHardlineBreak()
            .DisableHtml()
            .Build();

        /// <summary>
        /// Renders an AI answer.
        /// </summary>
        /// <param name="markdown">The answer, null is treated as empty.</param>
        /// <returns>Html with formatting and links to pages of this application only, safe to place between tags.</returns>
        public static string ToHtml(string? markdown)
        {
            if (string.IsNullOrEmpty(markdown))
            {
                return "";
            }

            MarkdownDocument document = Markdown.Parse(markdown, Pipeline);
            ReplaceAutolinks(document);
            ReplaceForeignLinksAndImages(document);

            using StringWriter writer = new();
            HtmlRenderer renderer = new(writer);
            Pipeline.Setup(renderer);
            renderer.Render(document);
            writer.Flush();
            return writer.ToString();
        }

        /// <summary>
        /// Shows autolinks (&lt;https://...&gt;, &lt;name@host&gt;) as text: they always name a scheme or a mail address.
        /// </summary>
        private static void ReplaceAutolinks(MarkdownDocument document)
        {
            List<AutolinkInline> autolinks = [.. document.Descendants<AutolinkInline>()];
            foreach (AutolinkInline autolink in autolinks)
            {
                autolink.ReplaceBy(new LiteralInline(autolink.Url));
            }
        }

        /// <summary>
        /// Keeps links to pages of this application and shows every image and every other link as text.
        /// The address is judged as the browser would read it, see <see cref="HtmlOutputEncoder.ValidateLocalUrl"/>.
        /// </summary>
        private static void ReplaceForeignLinksAndImages(MarkdownDocument document)
        {
            List<LinkInline> links = [.. document.Descendants<LinkInline>()];
            foreach (LinkInline link in links)
            {
                string url = link.GetDynamicUrl?.Invoke() ?? link.Url ?? "";
                string localUrl = HtmlOutputEncoder.ValidateLocalUrl(url);
                if (link.IsImage || localUrl == HtmlOutputEncoder.kBlockedUrlReplacement)
                {
                    ReplaceByText(link, url);
                }
                else
                {
                    link.Url = localUrl;
                    link.GetDynamicUrl = null;
                    OpenHelpPageInNewTab(link, localUrl);
                }
            }
        }

        /// <summary>
        /// Lets a link to a page of the online help open in a new tab, without access to the tab of the chat.
        /// </summary>
        private static void OpenHelpPageInNewTab(LinkInline link, string localUrl)
        {
            if (!IsHelpPage(localUrl))
            {
                return;
            }

            HtmlAttributes attributes = link.GetAttributes();
            attributes.AddPropertyIfNotExist("target", "_blank");
            attributes.AddPropertyIfNotExist("rel", "noopener noreferrer");
        }

        /// <summary>
        /// Tells whether a local address leads to the online help (/help, /help/..., also relative to the base address).
        /// </summary>
        private static bool IsHelpPage(string localUrl)
        {
            string path = localUrl.Split(['?', '#'])[0].TrimStart('/');
            return path.Equals(kHelpRoute, StringComparison.OrdinalIgnoreCase)
                || path.StartsWith(kHelpRoutePrefix, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Puts the text of a link or image in its place, followed by the address in brackets unless the text already
        /// is the address.
        /// </summary>
        private static void ReplaceByText(LinkInline link, string url)
        {
            string text = GetPlainText(link);
            Inline? child = link.FirstChild;
            while (child != null)
            {
                Inline? nextChild = child.NextSibling;
                child.Remove();
                link.InsertBefore(child);
                child = nextChild;
            }

            if (url.Length > 0 && text != url)
            {
                string address = text.Length > 0 ? $" ({url})" : url;
                link.InsertBefore(new LiteralInline(address));
            }
            link.Remove();
        }

        private static string GetPlainText(ContainerInline container)
        {
            StringBuilder text = new();
            foreach (Inline inline in container.Descendants<Inline>())
            {
                if (inline is LiteralInline literal)
                {
                    text.Append(literal.Content.ToString());
                }
                else if (inline is CodeInline code)
                {
                    text.Append(code.Content);
                }
            }
            return text.ToString();
        }
    }
}
