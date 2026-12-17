using FWO.Ui.Services;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Tests of the html of an AI chat entry: it is rendered from the text and kept until the text changes.
    /// </summary>
    [TestFixture]
    internal class UiAiChatEntryTest
    {
        [Test]
        public void AnswerHtml_RendersTheMarkdownOfTheText()
        {
            AiChatEntry entry = new(AiChatEntryKind.Assistant, "**Rule 7**");

            Assert.That(entry.AnswerHtml, Is.EqualTo(AiAnswerMarkdown.ToHtml("**Rule 7**")));
        }

        [Test]
        public void AnswerHtml_IsKeptWhileTheTextStaysTheSame()
        {
            AiChatEntry entry = new(AiChatEntryKind.Assistant, "**Rule 7**");
            string firstHtml = entry.AnswerHtml;

            entry.Text = string.Concat("**Rule ", "7**");

            Assert.That(entry.AnswerHtml, Is.SameAs(firstHtml));
        }

        [Test]
        public void AnswerHtml_IsRenderedAgainAfterTheTextChanged()
        {
            AiChatEntry entry = new(AiChatEntryKind.Assistant, "**Rule 7**");
            string firstHtml = entry.AnswerHtml;

            entry.Text = "**Rule 7** allows *ssh*";

            Assert.Multiple(() =>
            {
                Assert.That(entry.AnswerHtml, Is.Not.SameAs(firstHtml));
                Assert.That(entry.AnswerHtml, Is.EqualTo(AiAnswerMarkdown.ToHtml("**Rule 7** allows *ssh*")));
            });
        }

        [Test]
        public void AnswerHtml_IsEmptyForAnEmptyText()
        {
            AiChatEntry entry = new(AiChatEntryKind.Assistant);

            Assert.That(entry.AnswerHtml, Is.Empty);
        }
    }
}
