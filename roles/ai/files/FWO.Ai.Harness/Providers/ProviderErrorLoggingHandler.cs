namespace FWO.Ai.Harness.Providers;

/// <summary>
/// HTTP handler of the Ollama, Anthropic and Google clients that logs every error answer of the provider (4xx or 5xx, see
/// <see cref="ProviderErrorLog"/>). The content of such an answer is buffered for the log, so that the SDK still reads it
/// for its exception. Requests that fail without answer, or are cancelled, are not logged here; the failed run is logged
/// with its exception. Only the asynchronous path logs, as the chat clients send asynchronously only.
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
    /// Buffers the content of the answer and returns it as text; null if it could not be read, e.g. because the
    /// connection broke, in which case the SDK fails to read it as well.
    /// </summary>
    private static async Task<string?> ReadContentAsync(HttpContent content, CancellationToken cancellationToken)
    {
        try
        {
            await content.LoadIntoBufferAsync(cancellationToken);
            return await content.ReadAsStringAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or InvalidOperationException)
        {
            // an error answer is logged without its content if the content cannot be read or decoded
            return null;
        }
    }
}
