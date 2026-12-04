using FWO.Data.Ai;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging;
using System.Globalization;
using System.Text;

namespace FWO.Ai.Harness.Providers;

/// <summary>
/// Logs an HTTP error the AI provider answers a request with, as warning: provider, model, method and URL of the request,
/// status of the answer and the start of its content on one line, e.g. the reason the provider or an API gateway in front
/// of it gives. The SDKs report such an error without the URL they built from the endpoint, so a path the server does not
/// know (HTTP 404) could not be told from a model it does not know otherwise. Likewise it logs a successful answer to a
/// streamed request that is no event stream, with its content type, which the SDKs read as a stream without data. The
/// URL is logged without user info, query and fragment, which may carry credentials; headers and the content of the
/// request are never logged. Only the start of the answer's content is decoded for the log, and the content of an answer
/// stating a length above <see cref="kMaxReadContentLength"/> is not read at all.
/// </summary>
internal sealed class ProviderErrorLog
{
    /// <summary>Maximum number of characters of the answer's content in the log entry.</summary>
    internal const int kMaxContentLength = 500;

    /// <summary>Maximum number of characters of the model name in the log entry.</summary>
    internal const int kMaxModelLength = 200;

    /// <summary>Text logged instead of the content if the answer has none.</summary>
    internal const string kNoContent = "(no content)";

    /// <summary>Text logged instead of the content if it could not be read.</summary>
    internal const string kUnreadableContent = "(content not readable)";

    /// <summary>Text logged instead of the URL if the request has no absolute one.</summary>
    internal const string kNoUrl = "(no URL)";

    /// <summary>Text logged instead of the content type if the answer names none.</summary>
    internal const string kNoContentType = "(none)";

    /// <summary>Appended to content cut at <see cref="kMaxContentLength"/>.</summary>
    internal const string kTruncationMark = "...";

    /// <summary>
    /// Maximum number of bytes decoded from the start of the answer's content: enough for <see cref="kMaxContentLength"/>
    /// characters in any encoding, also after white space, which the log entry drops.
    /// </summary>
    internal const int kMaxDecodedContentLength = 16 * 1024;

    /// <summary>
    /// Maximum length in bytes an answer may state for its content to have it read for the log entry. The content of a
    /// longer answer is not read, so that the log does not buffer it.
    /// </summary>
    internal const long kMaxReadContentLength = 1024 * 1024;

    private const int kFirstErrorStatus = 400;
    private const int kMaxContentTypeLength = 200;
    private const char kSeparator = ' ';
    private const char kCharsetQuote = '"';

    private readonly ILogger logger;
    private readonly AiProvider provider;
    private readonly string model;

    /// <summary>
    /// Creates the log of the errors of one provider client.
    /// </summary>
    /// <param name="logger">Logger to write the warnings to</param>
    /// <param name="provider">Provider the client talks to</param>
    /// <param name="model">Model the client requests</param>
    internal ProviderErrorLog(ILogger logger, AiProvider provider, string model)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(model);
        this.logger = logger;
        this.provider = provider;
        this.model = ToSingleLine(model, kMaxModelLength) ?? "";
    }

    /// <summary>
    /// Whether warnings are logged; if not, the content of an error is not read for the log.
    /// </summary>
    internal bool IsEnabled => logger.IsEnabled(LogLevel.Warning);

    /// <summary>
    /// Tells whether an HTTP status is an error of the client or the server (4xx or 5xx).
    /// </summary>
    /// <param name="status">HTTP status of the answer</param>
    internal static bool IsErrorStatus(int status)
    {
        return status >= kFirstErrorStatus;
    }

    /// <summary>
    /// Logs the error answer to a request as warning.
    /// </summary>
    /// <param name="method">HTTP method of the request</param>
    /// <param name="requestUri">URL of the request; logged without user info, query and fragment</param>
    /// <param name="status">HTTP status of the answer</param>
    /// <param name="content">Content of the answer or its start (see <see cref="DecodeContentStart"/>), or the note that it
    /// was not read (see <see cref="DescribeTooLongContent"/>); null if it could not be read</param>
    internal void LogErrorAnswer(string method, Uri? requestUri, int status, string? content)
    {
        logger.LogWarning("The AI provider {Provider} answered {Method} {Url} for the model {Model} with HTTP {Status} {ReasonPhrase}: {Content}",
            provider, method, DescribeUrl(requestUri), model, status, ReasonPhrases.GetReasonPhrase(status), DescribeContent(content));
    }

    /// <summary>
    /// Logs as warning a successful answer to a streamed request whose content type is not text/event-stream, e.g. a page
    /// or a JSON document of an API gateway in front of the model.
    /// </summary>
    /// <param name="method">HTTP method of the request</param>
    /// <param name="requestUri">URL of the request; logged without user info, query and fragment</param>
    /// <param name="status">HTTP status of the answer</param>
    /// <param name="contentType">Content type of the answer; null if it names none</param>
    /// <param name="content">Content of the answer or its start (see <see cref="DecodeContentStart"/>), or the note that it
    /// was not read (see <see cref="DescribeTooLongContent"/>); null if it could not be read</param>
    internal void LogAnswerWithoutEventStream(string method, Uri? requestUri, int status, string? contentType, string? content)
    {
        logger.LogWarning("The AI provider {Provider} answered the streamed request {Method} {Url} for the model {Model} with HTTP {Status} {ReasonPhrase} "
            + "and the content type {ContentType} instead of text/event-stream: {Content}",
            provider, method, DescribeUrl(requestUri), model, status, ReasonPhrases.GetReasonPhrase(status), DescribeContentType(contentType),
            DescribeContent(content));
    }

    /// <summary>
    /// Returns the content type to log: on one line and cut, or the note that the answer names none.
    /// </summary>
    /// <param name="contentType">Content type of the answer; null if it names none</param>
    internal static string DescribeContentType(string? contentType)
    {
        return contentType == null ? kNoContentType : ToSingleLine(contentType, kMaxContentTypeLength) ?? kNoContentType;
    }

    /// <summary>
    /// Returns the URL to log: scheme, host, port and path, without user info, query and fragment.
    /// </summary>
    /// <param name="requestUri">URL of the request</param>
    internal static string DescribeUrl(Uri? requestUri)
    {
        if (requestUri == null || !requestUri.IsAbsoluteUri)
        {
            return kNoUrl;
        }
        return requestUri.GetComponents(UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.UriEscaped);
    }

    /// <summary>
    /// Returns the content to log: on one line, cut at <see cref="kMaxContentLength"/> characters, or the note that there
    /// is none or that it could not be read.
    /// </summary>
    /// <param name="content">Content of the answer; null if it could not be read</param>
    internal static string DescribeContent(string? content)
    {
        if (content == null)
        {
            return kUnreadableContent;
        }
        return ToSingleLine(content, kMaxContentLength) ?? kNoContent;
    }

    /// <summary>
    /// Returns the note logged instead of the content of an answer that states a length above
    /// <see cref="kMaxReadContentLength"/>. Content without stated length is read, as the SDKs read it as well.
    /// </summary>
    /// <param name="contentLength">Length in bytes the answer states for its content; null if it states none</param>
    /// <returns>The note; null if the content is to be read.</returns>
    internal static string? DescribeTooLongContent(long? contentLength)
    {
        if (contentLength is not long length || length <= kMaxReadContentLength)
        {
            return null;
        }
        return string.Create(CultureInfo.InvariantCulture, $"(content of {length} bytes not read)");
    }

    /// <summary>
    /// Decodes the start of the answer's content, at most <see cref="kMaxDecodedContentLength"/> bytes, so that long
    /// content is not decoded as a whole only to be cut for the log entry. If the content is longer than the decoded
    /// start, the text ends with <see cref="kTruncationMark"/> and without the bytes of a character the cut split.
    /// </summary>
    /// <param name="contentStart">Bytes at the start of the content, possibly all of them</param>
    /// <param name="contentLength">Length of the whole content in bytes</param>
    /// <param name="encoding">Encoding of the content</param>
    internal static string DecodeContentStart(ReadOnlySpan<byte> contentStart, long contentLength, Encoding encoding)
    {
        ReadOnlySpan<byte> decodedBytes = contentStart.Length > kMaxDecodedContentLength ? contentStart[..kMaxDecodedContentLength] : contentStart;
        bool isCut = contentLength > decodedBytes.Length;
        // without flush, the decoder keeps back the bytes of a character the cut split instead of decoding them as invalid
        Decoder decoder = encoding.GetDecoder();
        char[] characters = new char[decoder.GetCharCount(decodedBytes, flush: !isCut)];
        int characterCount = decoder.GetChars(decodedBytes, characters, flush: !isCut);
        string text = new(characters, 0, characterCount);
        return isCut ? text + kTruncationMark : text;
    }

    /// <summary>
    /// Returns the encoding the charset of a content type names; UTF-8 if it names none or one that is not known.
    /// </summary>
    /// <param name="charset">Charset of the content type, possibly quoted; null if it names none</param>
    internal static Encoding GetContentEncoding(string? charset)
    {
        string? name = charset?.Trim(kCharsetQuote);
        if (string.IsNullOrWhiteSpace(name))
        {
            return Encoding.UTF8;
        }
        try
        {
            return Encoding.GetEncoding(name);
        }
        catch (ArgumentException)
        {
            // an unknown charset is decoded as UTF-8, the default of HTTP content
            return Encoding.UTF8;
        }
    }

    /// <summary>
    /// Returns the text on one line, so that it cannot add lines to the log: white space, control and format characters
    /// (e.g. line breaks and bidirectional overrides) become a single space. A text longer than the maximum is cut and
    /// ends with <see cref="kTruncationMark"/>.
    /// </summary>
    /// <param name="text">Text to log</param>
    /// <param name="maxLength">Maximum number of characters taken from the text</param>
    /// <returns>The text on one line; null if nothing but separators is left.</returns>
    internal static string? ToSingleLine(string text, int maxLength)
    {
        StringBuilder line = new();
        bool separatorPending = false;
        foreach (char character in text)
        {
            if (IsSeparator(character))
            {
                separatorPending = line.Length > 0;
                continue;
            }
            if (line.Length >= maxLength)
            {
                return CutAtCharacterBoundary(line) + kTruncationMark;
            }
            if (separatorPending)
            {
                line.Append(kSeparator);
                separatorPending = false;
            }
            line.Append(character);
        }
        return line.Length > 0 ? line.ToString() : null;
    }

    /// <summary>
    /// Tells whether a character only separates words or could change the log line: white space, control and format
    /// characters.
    /// </summary>
    private static bool IsSeparator(char character)
    {
        return char.IsWhiteSpace(character) || char.IsControl(character)
            || CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.Format;
    }

    /// <summary>
    /// Returns the cut text without the first half of a character the cut split.
    /// </summary>
    private static string CutAtCharacterBoundary(StringBuilder line)
    {
        int length = line.Length;
        if (char.IsHighSurrogate(line[length - 1]))
        {
            length--;
        }
        return line.ToString(0, length);
    }
}
