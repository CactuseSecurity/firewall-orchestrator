using Microsoft.Extensions.AI;
using System.Runtime.CompilerServices;

namespace FWO.Ai.Tests;

/// <summary>
/// Provider client of the harness tests whose streamed request of the given index starts an answer and then waits until
/// it is cancelled, as a model the user stops while it writes; all other requests are answered by the inner client.
/// </summary>
internal sealed class PartialAnswerChatClient : DelegatingChatClient
{
    /// <summary>Message id of the partial answer.</summary>
    internal const string kPartialMessageId = "partial-answer";

    private readonly TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly int partialRequestIndex;
    private readonly string partialText;
    private int streamedRequests;

    /// <summary>
    /// Wraps the client answering the other requests.
    /// </summary>
    /// <param name="innerClient">Client answering the other requests, e.g. a <see cref="ScriptedChatClient"/></param>
    /// <param name="partialRequestIndex">Index of the streamed request that writes a partial answer, counting from zero</param>
    /// <param name="partialText">Text of the partial answer</param>
    internal PartialAnswerChatClient(IChatClient innerClient, int partialRequestIndex, string partialText) : base(innerClient)
    {
        this.partialRequestIndex = partialRequestIndex;
        this.partialText = partialText;
    }

    /// <summary>Completes once the partial answer was sent.</summary>
    internal Task Started => started.Task;

    /// <summary>Number of streamed requests received.</summary>
    internal int StreamedRequests => Volatile.Read(ref streamedRequests);

    /// <summary>
    /// Writes the partial answer for the request of the index and waits for the cancellation; passes on all others.
    /// </summary>
    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        int requestIndex = Interlocked.Increment(ref streamedRequests) - 1;
        if (requestIndex != partialRequestIndex)
        {
            await foreach (ChatResponseUpdate update in base.GetStreamingResponseAsync(messages, options, cancellationToken))
            {
                yield return update;
            }
            yield break;
        }
        yield return new ChatResponseUpdate(ChatRole.Assistant, partialText) { MessageId = kPartialMessageId };
        started.TrySetResult();
        await Task.Delay(Timeout.Infinite, cancellationToken);
    }
}
