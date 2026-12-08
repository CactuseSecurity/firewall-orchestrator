using System.ClientModel.Primitives;
using System.Diagnostics.CodeAnalysis;

namespace FWO.Ai.Harness.Providers;

/// <summary>
/// Pipeline policy of the OpenAI client of the Responses API that rounds timestamps with fractional seconds
/// (created_at, completed_at) down to whole seconds before the OpenAI SDK reads the answer, see
/// <see cref="ResponsesTimestampNormalizer"/>: in the JSON of a buffered answer, and in the events of a streamed answer
/// (see <see cref="TimestampNormalizingEventStream"/>). Error answers, streamed answers that are no event stream and
/// answers without such a timestamp reach the SDK unchanged.
/// </summary>
internal sealed class ResponsesTimestampPolicy : PipelinePolicy
{
    private const string kContentTypeHeader = "Content-Type";

    /// <inheritdoc />
    public override void Process(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int currentIndex)
    {
        ProcessNext(message, pipeline, currentIndex);
        if (!TryGetAnswer(message, out PipelineResponse? response))
        {
            return;
        }
        if (message.BufferResponse)
        {
            ReplaceBufferedContent(response, response.BufferContent(message.CancellationToken));
            return;
        }
        WrapEventStream(response);
    }

    /// <inheritdoc />
    public override async ValueTask ProcessAsync(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int currentIndex)
    {
        await ProcessNextAsync(message, pipeline, currentIndex);
        if (!TryGetAnswer(message, out PipelineResponse? response))
        {
            return;
        }
        if (message.BufferResponse)
        {
            ReplaceBufferedContent(response, await response.BufferContentAsync(message.CancellationToken));
            return;
        }
        WrapEventStream(response);
    }

    /// <summary>
    /// Returns the answer of the request unless there is none or it is an error answer.
    /// </summary>
    private static bool TryGetAnswer(PipelineMessage message, [NotNullWhen(true)] out PipelineResponse? response)
    {
        response = message.Response;
        return response != null && !ProviderErrorLog.IsErrorStatus(response.Status);
    }

    /// <summary>
    /// Replaces the content of a buffered answer if one of its timestamps has fractional seconds.
    /// </summary>
    private static void ReplaceBufferedContent(PipelineResponse response, BinaryData content)
    {
        byte[]? normalizedContent = ResponsesTimestampNormalizer.Normalize(content.ToMemory().Span);
        if (normalizedContent != null)
        {
            response.ContentStream = new MemoryStream(normalizedContent, writable: false);
        }
    }

    /// <summary>
    /// Lets the SDK read an event stream through <see cref="TimestampNormalizingEventStream"/>.
    /// </summary>
    private static void WrapEventStream(PipelineResponse response)
    {
        string? contentType = response.Headers.TryGetValue(kContentTypeHeader, out string? value) ? value : null;
        if (ProviderErrorLoggingPolicy.IsEventStream(contentType) && response.ContentStream is Stream eventStream)
        {
            response.ContentStream = new TimestampNormalizingEventStream(eventStream);
        }
    }
}
