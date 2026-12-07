using System.Text;

namespace FWO.Ai.Harness.Providers;

/// <summary>
/// HTTP handler of the Ollama, Anthropic and Google clients that logs every error answer of the provider (4xx or 5xx, see
/// <see cref="ProviderErrorLog"/>). The content of such an answer is buffered for the log, so that the SDK still reads it
/// for its exception, and only its start is decoded; the content of an answer stating a length above
/// <see cref="ProviderErrorLog.kMaxReadContentLength"/> is not read. Requests that fail without answer, or are cancelled,
/// are not logged here; the failed run is logged with its exception. Only the asynchronous path logs, as the chat clients
/// send asynchronously only.
/// </summary>
internal sealed class ProviderErrorLoggingHandler : DelegatingHandler
{
    private readonly ProviderErrorLog errorLog;

    /// <summary>
    /// Creates the handler without inner handler, for an SDK that attaches it to its own HTTP client.
    /// </summary>
    /// <param name="errorLog">Log of the errors of the provider client</param>
    internal ProviderErrorLoggingHandler(ProviderErrorLog errorLog)
    {
        ArgumentNullException.ThrowIfNull(errorLog);
        this.errorLog = errorLog;
    }

    /// <summary>
    /// Creates the handler sending the requests with the given handler, which it disposes with itself.
    /// </summary>
    /// <param name="errorLog">Log of the errors of the provider client</param>
    /// <param name="innerHandler">Handler sending the requests</param>
    internal ProviderErrorLoggingHandler(ProviderErrorLog errorLog, HttpMessageHandler innerHandler) : base(innerHandler)
    {
        ArgumentNullException.ThrowIfNull(errorLog);
        this.errorLog = errorLog;
    }

    /// <inheritdoc />
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        HttpResponseMessage response = await base.SendAsync(request, cancellationToken);
        int status = (int)response.StatusCode;
        if (ProviderErrorLog.IsErrorStatus(status) && errorLog.IsEnabled)
        {
            string? content = await ReadContentAsync(response.Content, cancellationToken);
            errorLog.LogErrorAnswer(request.Method.Method, request.RequestUri, status, content);
        }
        return response;
    }

    /// <summary>
    /// Buffers the content of the answer and returns its start as text, or the note that it is too long to be read;
    /// null if it could not be read, e.g. because the connection broke, in which case the SDK fails to read it as well.
    /// </summary>
    private static async Task<string?> ReadContentAsync(HttpContent content, CancellationToken cancellationToken)
    {
        string? tooLongNote = ProviderErrorLog.DescribeTooLongContent(content.Headers.ContentLength);
        if (tooLongNote != null)
        {
            return tooLongNote;
        }
        try
        {
            await content.LoadIntoBufferAsync(cancellationToken);
            return await DecodeContentStartAsync(content, cancellationToken);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or InvalidOperationException)
        {
            // an error answer is logged without its content if the content cannot be read
            return null;
        }
    }

    /// <summary>
    /// Decodes the start of the buffered content (see <see cref="ProviderErrorLog.DecodeContentStart"/>) without copying
    /// the whole content. The content returns the same stream over its buffer to the SDK later, so the stream is neither
    /// disposed nor left behind the start.
    /// </summary>
    private static async Task<string> DecodeContentStartAsync(HttpContent content, CancellationToken cancellationToken)
    {
        Stream stream = await content.ReadAsStreamAsync(cancellationToken);
        byte[] contentStart = new byte[Math.Min(stream.Length, ProviderErrorLog.kMaxDecodedContentLength)];
        int readLength;
        try
        {
            readLength = await stream.ReadAtLeastAsync(contentStart, contentStart.Length, throwOnEndOfStream: false, cancellationToken);
        }
        finally
        {
            stream.Position = 0;
        }
        Encoding encoding = ProviderErrorLog.GetContentEncoding(content.Headers.ContentType?.CharSet);
        return ProviderErrorLog.DecodeContentStart(contentStart.AsSpan(0, readLength), stream.Length, encoding);
    }
}
