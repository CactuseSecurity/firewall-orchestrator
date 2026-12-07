using System.ClientModel.Primitives;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;

namespace FWO.Ai.Harness.Providers;

/// <summary>
/// Pipeline policy of the OpenAI client that logs every error answer of the provider (4xx or 5xx, see
/// <see cref="ProviderErrorLog"/>), and every other answer to a streamed request that is no event stream
/// (text/event-stream), e.g. a page or a JSON document an API gateway sent with HTTP 200: the SDK reads such an answer as
/// a stream without data, see <see cref="StreamAnswerGuardChatClient"/>. Added per try, so it runs after the retry and the
/// authentication policy and logs each attempt, also an answer 401 after which <see cref="OAuthBearerPolicy"/> sends the
/// request again with a new token. The content of a logged answer is buffered for the log, so that the SDK still reads
/// it, and only its start is decoded; the content of an answer stating a length above
/// <see cref="ProviderErrorLog.kMaxReadContentLength"/> is not read. Requests that fail without answer are not logged
/// here; the failed run is logged with its exception.
/// </summary>
internal sealed class ProviderErrorLoggingPolicy : PipelinePolicy
{
    private const string kContentLengthHeader = "Content-Length";
    private const string kContentTypeHeader = "Content-Type";
    private const string kEventStreamMediaType = "text/event-stream";
    private const char kMediaTypeParameterSeparator = ';';

    private readonly ProviderErrorLog errorLog;

    /// <summary>
    /// Creates the policy.
    /// </summary>
    /// <param name="errorLog">Log of the errors of the provider client</param>
    internal ProviderErrorLoggingPolicy(ProviderErrorLog errorLog)
    {
        ArgumentNullException.ThrowIfNull(errorLog);
        this.errorLog = errorLog;
    }

    /// <inheritdoc />
    public override void Process(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int currentIndex)
    {
        ProcessNext(message, pipeline, currentIndex);
        if (TryGetAnswerToLog(message, out PipelineResponse? response))
        {
            string? content = ReadContent(response, message.CancellationToken);
            LogAnswer(message, response, content);
        }
    }

    /// <inheritdoc />
    public override async ValueTask ProcessAsync(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int currentIndex)
    {
        await ProcessNextAsync(message, pipeline, currentIndex);
        if (TryGetAnswerToLog(message, out PipelineResponse? response))
        {
            string? content = await ReadContentAsync(response, message.CancellationToken);
            LogAnswer(message, response, content);
        }
    }

    /// <summary>
    /// Tells whether the content type names an event stream (text/event-stream, with any parameters, ignoring case).
    /// </summary>
    /// <param name="contentType">Content type of the answer; null if it names none</param>
    internal static bool IsEventStream(string? contentType)
    {
        if (contentType == null)
        {
            return false;
        }
        string mediaType = contentType.Split(kMediaTypeParameterSeparator, 2)[0].Trim();
        return mediaType.Equals(kEventStreamMediaType, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Returns the answer of the request if it is to be logged: an error, or an answer to a streamed request (one whose
    /// answer the SDK does not buffer) that is no event stream.
    /// </summary>
    private bool TryGetAnswerToLog(PipelineMessage message, [NotNullWhen(true)] out PipelineResponse? response)
    {
        response = message.Response;
        if (response == null || !errorLog.IsEnabled)
        {
            return false;
        }
        return ProviderErrorLog.IsErrorStatus(response.Status) || (!message.BufferResponse && !IsEventStream(GetContentType(response)));
    }

    /// <summary>
    /// Logs the answer as error answer or as answer without event stream.
    /// </summary>
    private void LogAnswer(PipelineMessage message, PipelineResponse response, string? content)
    {
        if (ProviderErrorLog.IsErrorStatus(response.Status))
        {
            errorLog.LogErrorAnswer(message.Request.Method, message.Request.Uri, response.Status, content);
            return;
        }
        errorLog.LogAnswerWithoutEventStream(message.Request.Method, message.Request.Uri, response.Status, GetContentType(response), content);
    }

    /// <summary>
    /// Returns the content type of the answer; null if it names none.
    /// </summary>
    private static string? GetContentType(PipelineResponse response)
    {
        return response.Headers.TryGetValue(kContentTypeHeader, out string? contentType) ? contentType : null;
    }

    /// <summary>
    /// Returns the length the answer states for its content; null if it states none.
    /// </summary>
    private static long? GetContentLength(PipelineResponse response)
    {
        if (response.Headers.TryGetValue(kContentLengthHeader, out string? value)
            && long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long length))
        {
            return length;
        }
        return null;
    }

    /// <summary>
    /// Buffers the content of the answer and returns its start as text, or the note that it is too long to be read;
    /// null if it could not be read, e.g. because the connection broke, in which case the SDK fails to read it as well.
    /// </summary>
    private static string? ReadContent(PipelineResponse response, CancellationToken cancellationToken)
    {
        string? tooLongNote = ProviderErrorLog.DescribeTooLongContent(GetContentLength(response));
        if (tooLongNote != null)
        {
            return tooLongNote;
        }
        try
        {
            return DecodeContentStart(response.BufferContent(cancellationToken));
        }
        catch (IOException)
        {
            // an answer is logged without its content if the content cannot be read
            return null;
        }
    }

    /// <summary>
    /// Buffers the content of the answer and returns its start as text, or the note that it is too long to be read;
    /// null if it could not be read.
    /// </summary>
    private static async Task<string?> ReadContentAsync(PipelineResponse response, CancellationToken cancellationToken)
    {
        string? tooLongNote = ProviderErrorLog.DescribeTooLongContent(GetContentLength(response));
        if (tooLongNote != null)
        {
            return tooLongNote;
        }
        try
        {
            BinaryData content = await response.BufferContentAsync(cancellationToken);
            return DecodeContentStart(content);
        }
        catch (IOException)
        {
            // an answer is logged without its content if the content cannot be read
            return null;
        }
    }

    /// <summary>
    /// Decodes the start of the buffered content as UTF-8 (see <see cref="ProviderErrorLog.DecodeContentStart"/>), the
    /// encoding of the OpenAI API, without decoding the whole content.
    /// </summary>
    private static string DecodeContentStart(BinaryData content)
    {
        ReadOnlySpan<byte> bytes = content.ToMemory().Span;
        return ProviderErrorLog.DecodeContentStart(bytes, bytes.Length, Encoding.UTF8);
    }
}
