using FWO.Ai.Harness.Providers;
using FWO.Data.Ai;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using System.Text;

namespace FWO.Ai.Tests;

/// <summary>
/// Tests the log entry of an error answer of the AI provider, and of an answer to a streamed request that is no event
/// stream: it names provider, model, request and status with the content of the answer, and neither the credentials a
/// URL may carry nor line breaks or format characters of the answer or the model get into the log.
/// </summary>
[TestFixture]
internal class HarnessProviderErrorLogTest
{
    private const string kModel = "test-model";
    private const string kMethod = "POST";
    private const int kNotFoundStatus = 404;
    private const int kOkStatus = 200;
    private const string kHtmlContentType = "text/html; charset=utf-8";
    private const string kGatewayPage = "<html>blocked</html>";
    private const string kRequestUrl = "https://llm.example.com:8443/v1/chat/completions";
    private const string kUrlPassword = "url-password";
    private const string kQuerySecret = "query-secret";
    private const string kFragmentSecret = "fragment-secret";
    private const string kUrlWithSecrets = $"https://user:{kUrlPassword}@llm.example.com:8443/v1/chat/completions?key={kQuerySecret}#{kFragmentSecret}";
    private const string kRelativeUrl = "v1/chat/completions";
    private const string kErrorContent = """{"error":{"message":"The model `test-model` does not exist","code":"model_not_found"}}""";
    private const string kForgedEntry = "warn: forged entry";
    private const char kRightToLeftOverride = '\u202E';
    private const char kZeroWidthSpace = '\u200B';
    private const string kEmoji = "\U0001F600";
    private const string kTail = "tail";
    private const char kFiller = 'x';
    private const string kUmlauts = "üß";
    private const string kUtf8WebName = "utf-8";

    /// <summary>
    /// Verifies the warning of an error answer: provider, method, URL, model, status with its reason phrase and the
    /// content of the answer.
    /// </summary>
    [Test]
    public void LogErrorAnswer_LogsWarningWithRequestStatusAndContent()
    {
        RecordingLogger logger = new();
        ProviderErrorLog errorLog = new(logger, AiProvider.OpenAi, kModel);

        errorLog.LogErrorAnswer(kMethod, new Uri(kRequestUrl), kNotFoundStatus, kErrorContent);

        (LogLevel level, string message) = logger.Entries.Single();
        Assert.Multiple(() =>
        {
            Assert.That(level, Is.EqualTo(LogLevel.Warning));
            Assert.That(message, Is.EqualTo(
                $"The AI provider OpenAi answered {kMethod} {kRequestUrl} for the model {kModel} with HTTP 404 Not Found: {kErrorContent}"));
        });
    }

    /// <summary>
    /// Verifies that an answer without content, or whose content could not be read, is logged with a note saying so.
    /// </summary>
    [TestCase("", ProviderErrorLog.kNoContent)]
    [TestCase(" \r\n\t", ProviderErrorLog.kNoContent)]
    [TestCase(null, ProviderErrorLog.kUnreadableContent)]
    public void LogErrorAnswer_WithoutContent_LogsNote(string? content, string expectedNote)
    {
        RecordingLogger logger = new();
        ProviderErrorLog errorLog = new(logger, AiProvider.Google, kModel);

        errorLog.LogErrorAnswer(kMethod, new Uri(kRequestUrl), kNotFoundStatus, content);

        Assert.That(logger.Entries.Single().Message, Does.EndWith($"HTTP 404 Not Found: {expectedNote}"));
    }

    /// <summary>
    /// Verifies the warning of a successful answer to a streamed request that is no event stream: provider, method, URL
    /// without credentials, model, status with its reason phrase, content type and the content of the answer.
    /// </summary>
    [Test]
    public void LogAnswerWithoutEventStream_LogsWarningWithRequestStatusContentTypeAndContent()
    {
        RecordingLogger logger = new();
        ProviderErrorLog errorLog = new(logger, AiProvider.OpenAi, kModel);

        errorLog.LogAnswerWithoutEventStream(kMethod, new Uri(kUrlWithSecrets), kOkStatus, kHtmlContentType, kGatewayPage);

        (LogLevel level, string message) = logger.Entries.Single();
        Assert.Multiple(() =>
        {
            Assert.That(level, Is.EqualTo(LogLevel.Warning));
            Assert.That(message, Is.EqualTo($"The AI provider OpenAi answered the streamed request {kMethod} {kRequestUrl} for the model {kModel} "
                + $"with HTTP 200 OK and the content type {kHtmlContentType} instead of text/event-stream: {kGatewayPage}"));
            Assert.That(message, Does.Not.Contain(kUrlPassword));
        });
    }

    /// <summary>
    /// Verifies that a missing or blank content type is logged with a note, and one spanning lines on one line.
    /// </summary>
    [TestCase(null, ProviderErrorLog.kNoContentType)]
    [TestCase(" \t", ProviderErrorLog.kNoContentType)]
    [TestCase($"text/html\r\n{kForgedEntry}", $"text/html {kForgedEntry}")]
    public void DescribeContentType_ReturnsNoteOrSingleLine(string? contentType, string expected)
    {
        Assert.That(ProviderErrorLog.DescribeContentType(contentType), Is.EqualTo(expected));
    }

    /// <summary>
    /// Verifies that the URL is logged without user info, query and fragment, which may carry credentials.
    /// </summary>
    [Test]
    public void LogErrorAnswer_LogsUrlWithoutUserInfoQueryAndFragment()
    {
        RecordingLogger logger = new();
        ProviderErrorLog errorLog = new(logger, AiProvider.OpenAi, kModel);

        errorLog.LogErrorAnswer(kMethod, new Uri(kUrlWithSecrets), kNotFoundStatus, kErrorContent);

        string message = logger.Entries.Single().Message;
        Assert.Multiple(() =>
        {
            Assert.That(message, Does.Contain($" {kRequestUrl} "));
            Assert.That(message, Does.Not.Contain(kUrlPassword));
            Assert.That(message, Does.Not.Contain(kQuerySecret));
            Assert.That(message, Does.Not.Contain(kFragmentSecret));
        });
    }

    /// <summary>
    /// Verifies that a request without absolute URL is logged with a note instead of the URL.
    /// </summary>
    [Test]
    public void DescribeUrl_WithoutAbsoluteUrl_ReturnsNote()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ProviderErrorLog.DescribeUrl(null), Is.EqualTo(ProviderErrorLog.kNoUrl));
            Assert.That(ProviderErrorLog.DescribeUrl(new Uri(kRelativeUrl, UriKind.Relative)), Is.EqualTo(ProviderErrorLog.kNoUrl));
        });
    }

    /// <summary>
    /// Verifies that line breaks, tabs, control and format characters (e.g. a right-to-left override) of the content
    /// become single spaces, so that an answer cannot forge log lines.
    /// </summary>
    [Test]
    public void DescribeContent_PutsContentOnOneLine()
    {
        string content = $"first line\r\n{kForgedEntry}\n\t{kRightToLeftOverride}evil{kZeroWidthSpace}end\0";

        string described = ProviderErrorLog.DescribeContent(content);

        Assert.That(described, Is.EqualTo($"first line {kForgedEntry} evil end"));
    }

    /// <summary>
    /// Verifies that content longer than the maximum is cut and marked as cut.
    /// </summary>
    [Test]
    public void DescribeContent_CutsLongContent()
    {
        string content = new(kFiller, ProviderErrorLog.kMaxContentLength + kTail.Length);

        string described = ProviderErrorLog.DescribeContent(content);

        Assert.That(described, Is.EqualTo(new string(kFiller, ProviderErrorLog.kMaxContentLength) + ProviderErrorLog.kTruncationMark));
    }

    /// <summary>
    /// Verifies that content of the maximum length, also followed by white space only, is not marked as cut.
    /// </summary>
    [TestCase("")]
    [TestCase(" \r\n")]
    public void DescribeContent_WithContentOfMaximumLength_KeepsIt(string trailingSpace)
    {
        string fullContent = new(kFiller, ProviderErrorLog.kMaxContentLength);

        string described = ProviderErrorLog.DescribeContent(fullContent + trailingSpace);

        Assert.That(described, Is.EqualTo(fullContent));
    }

    /// <summary>
    /// Verifies that the cut does not split a character made of two UTF-16 code units.
    /// </summary>
    [Test]
    public void DescribeContent_CutWithinCharacter_DropsWholeCharacter()
    {
        string fillerBeforeEmoji = new(kFiller, ProviderErrorLog.kMaxContentLength - 1);

        string described = ProviderErrorLog.DescribeContent(fillerBeforeEmoji + kEmoji + kTail);

        Assert.That(described, Is.EqualTo(fillerBeforeEmoji + ProviderErrorLog.kTruncationMark));
    }

    /// <summary>
    /// Verifies that content not longer than the decoded maximum is decoded as a whole.
    /// </summary>
    [Test]
    public void DecodeContentStart_WithShortContent_DecodesAll()
    {
        byte[] content = Encoding.UTF8.GetBytes(kErrorContent + kUmlauts);

        string decoded = ProviderErrorLog.DecodeContentStart(content, content.Length, Encoding.UTF8);

        Assert.That(decoded, Is.EqualTo(kErrorContent + kUmlauts));
    }

    /// <summary>
    /// Verifies that only the start of longer content is decoded and marked as cut, and that the first byte of a
    /// character the cut split is dropped instead of decoded as invalid character.
    /// </summary>
    [Test]
    public void DecodeContentStart_WithLongContent_DecodesStartWithoutSplitCharacter()
    {
        string fillerBeforeUmlaut = new(kFiller, ProviderErrorLog.kMaxDecodedContentLength - 1);
        byte[] content = Encoding.UTF8.GetBytes(fillerBeforeUmlaut + kUmlauts + kTail);

        string decoded = ProviderErrorLog.DecodeContentStart(content, content.Length, Encoding.UTF8);

        Assert.That(decoded, Is.EqualTo(fillerBeforeUmlaut + ProviderErrorLog.kTruncationMark));
    }

    /// <summary>
    /// Verifies that the start of content, as the handler reads it, is marked as cut if the content is longer.
    /// </summary>
    [Test]
    public void DecodeContentStart_WithStartOfLongerContent_MarksCut()
    {
        byte[] contentStart = Encoding.UTF8.GetBytes(kErrorContent);

        string decoded = ProviderErrorLog.DecodeContentStart(contentStart, contentStart.Length + kTail.Length, Encoding.UTF8);

        Assert.That(decoded, Is.EqualTo(kErrorContent + ProviderErrorLog.kTruncationMark));
    }

    /// <summary>
    /// Verifies the encoding of the content: the one the charset names, also quoted, and UTF-8 for none or an unknown one.
    /// </summary>
    [TestCase(null, kUtf8WebName)]
    [TestCase(" ", kUtf8WebName)]
    [TestCase("ISO-8859-1", "iso-8859-1")]
    [TestCase("\"utf-16\"", "utf-16")]
    [TestCase("no-such-charset", kUtf8WebName)]
    public void GetContentEncoding_ReturnsEncodingOfCharsetOrUtf8(string? charset, string expectedWebName)
    {
        Assert.That(ProviderErrorLog.GetContentEncoding(charset).WebName, Is.EqualTo(expectedWebName));
    }

    /// <summary>
    /// Verifies that only content stating a length above the maximum is described as not read.
    /// </summary>
    [TestCase(null, null)]
    [TestCase(ProviderErrorLog.kMaxReadContentLength, null)]
    [TestCase(ProviderErrorLog.kMaxReadContentLength + 1, "(content of 1048577 bytes not read)")]
    public void DescribeTooLongContent_ReturnsNoteForTooLongContentOnly(long? contentLength, string? expectedNote)
    {
        Assert.That(ProviderErrorLog.DescribeTooLongContent(contentLength), Is.EqualTo(expectedNote));
    }

    /// <summary>
    /// Verifies that the model, set by an admin, is logged on one line as well.
    /// </summary>
    [Test]
    public void LogErrorAnswer_WithModelSpanningLines_LogsItOnOneLine()
    {
        RecordingLogger logger = new();
        ProviderErrorLog errorLog = new(logger, AiProvider.Ollama, $"{kModel}\r\n{kForgedEntry}");

        errorLog.LogErrorAnswer(kMethod, new Uri(kRequestUrl), kNotFoundStatus, kErrorContent);

        string message = logger.Entries.Single().Message;
        Assert.Multiple(() =>
        {
            Assert.That(message, Does.Contain($"for the model {kModel} {kForgedEntry} with"));
            Assert.That(message, Does.Not.Contain("\n"));
            Assert.That(message, Does.Not.Contain("\r"));
        });
    }

    /// <summary>
    /// Verifies which HTTP status counts as error: 4xx and 5xx.
    /// </summary>
    [TestCase(200, false)]
    [TestCase(302, false)]
    [TestCase(399, false)]
    [TestCase(400, true)]
    [TestCase(404, true)]
    [TestCase(500, true)]
    [TestCase(503, true)]
    public void IsErrorStatus_ReturnsWhetherStatusIsError(int status, bool expectedError)
    {
        Assert.That(ProviderErrorLog.IsErrorStatus(status), Is.EqualTo(expectedError));
    }

    /// <summary>
    /// Verifies that the log is enabled as far as its logger writes warnings.
    /// </summary>
    [Test]
    public void IsEnabled_FollowsWarningLevelOfLogger()
    {
        Assert.Multiple(() =>
        {
            Assert.That(new ProviderErrorLog(new RecordingLogger(), AiProvider.OpenAi, kModel).IsEnabled, Is.True);
            Assert.That(new ProviderErrorLog(NullLogger.Instance, AiProvider.OpenAi, kModel).IsEnabled, Is.False);
        });
    }

    /// <summary>
    /// Verifies that the log needs a logger and a model.
    /// </summary>
    [Test]
    public void Ctor_WithoutLoggerOrModel_Throws()
    {
        Assert.Multiple(() =>
        {
            Assert.Throws<ArgumentNullException>(() => _ = new ProviderErrorLog(null!, AiProvider.OpenAi, kModel));
            Assert.Throws<ArgumentNullException>(() => _ = new ProviderErrorLog(new RecordingLogger(), AiProvider.OpenAi, null!));
        });
    }
}
