using System.ClientModel.Primitives;
using System.Diagnostics.CodeAnalysis;

namespace FWO.Ai.Harness.Providers;

/// <summary>
/// Pipeline policy of the OpenAI client that logs every error answer of the provider (4xx or 5xx, see
/// <see cref="ProviderErrorLog"/>). Added per try, so it runs after the retry and the authentication policy and logs each
/// attempt, also an answer 401 after which <see cref="OAuthBearerPolicy"/> sends the request again with a new token. The
/// content of such an answer is buffered for the log, so that the SDK still reads it for its exception. Requests that fail
/// without answer are not logged here; the failed run is logged with its exception.
/// </summary>
internal sealed class ProviderErrorLoggingPolicy : PipelinePolicy
{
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
        if (TryGetErrorAnswer(message, out PipelineResponse? response))
        {
            string? content = ReadContent(response, message.CancellationToken);
            errorLog.LogErrorAnswer(message.Request.Method, message.Request.Uri, response.Status, content);
        }
    }

    /// <inheritdoc />
    public override async ValueTask ProcessAsync(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int currentIndex)
    {
        await ProcessNextAsync(message, pipeline, currentIndex);
        if (TryGetErrorAnswer(message, out PipelineResponse? response))
        {
            string? content = await ReadContentAsync(response, message.CancellationToken);
            errorLog.LogErrorAnswer(message.Request.Method, message.Request.Uri, response.Status, content);
        }
    }

    /// <summary>
    /// Returns the answer of the request if it is an error that is to be logged.
    /// </summary>
    private bool TryGetErrorAnswer(PipelineMessage message, [NotNullWhen(true)] out PipelineResponse? response)
    {
        response = message.Response;
        return response != null && ProviderErrorLog.IsErrorStatus(response.Status) && errorLog.IsEnabled;
    }

    /// <summary>
    /// Buffers the content of the answer and returns it as text; null if it could not be read, e.g. because the
    /// connection broke, in which case the SDK fails to read it as well.
    /// </summary>
    private static string? ReadContent(PipelineResponse response, CancellationToken cancellationToken)
    {
        try
        {
            return response.BufferContent(cancellationToken).ToString();
        }
        catch (IOException)
        {
            // an error answer is logged without its content if the content cannot be read
            return null;
        }
    }

    /// <summary>
    /// Buffers the content of the answer and returns it as text; null if it could not be read.
    /// </summary>
    private static async Task<string?> ReadContentAsync(PipelineResponse response, CancellationToken cancellationToken)
    {
        try
        {
            BinaryData content = await response.BufferContentAsync(cancellationToken);
            return content.ToString();
        }
        catch (IOException)
        {
            // an error answer is logged without its content if the content cannot be read
            return null;
        }
    }
}
