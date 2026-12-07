using Microsoft.Extensions.AI;
using System.Runtime.CompilerServices;

namespace FWO.Ai.Harness.Agent;

/// <summary>
/// Chat client between the agent loop and the provider client of one run: a stop of the run (see <see cref="RunStop"/>)
/// cancels the model request going on at once, and a request the agent loop would send after the stop is not sent.
/// The answer of a cancelled request is incomplete, so it is discarded: the request ends with an
/// <see cref="OperationCanceledException"/>, also if the provider ended its stream at the stop without failing. The
/// agent loop above passes the tokens of the request on unchanged, so the tool calls of the run keep their own
/// cancellation (see <see cref="StoppableTool"/>).
/// </summary>
internal sealed class StoppableModelClient : DelegatingChatClient
{
    private readonly RunStop runStop;

    /// <summary>
    /// Wraps the provider client for one run.
    /// </summary>
    /// <param name="providerClient">Chat client of the AI provider, shared by all runs; not disposed with this client</param>
    /// <param name="runStop">Stop of the run</param>
    internal StoppableModelClient(IChatClient providerClient, RunStop runStop) : base(providerClient)
    {
        this.runStop = runStop;
    }

    /// <summary>
    /// Sends the request unless the run was stopped, and cancels it at the stop.
    /// </summary>
    /// <exception cref="OperationCanceledException">The run was stopped before or while the request was sent.</exception>
    public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        runStop.StopToken.ThrowIfCancellationRequested();
        using CancellationTokenSource requestCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, runStop.StopToken);
        ChatResponse response = await base.GetResponseAsync(messages, options, requestCancellation.Token);
        runStop.StopToken.ThrowIfCancellationRequested();
        return response;
    }

    /// <summary>
    /// Streams the request unless the run was stopped, and cancels it at the stop.
    /// </summary>
    /// <exception cref="OperationCanceledException">The run was stopped before or while the request was sent.</exception>
    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        runStop.StopToken.ThrowIfCancellationRequested();
        using CancellationTokenSource requestCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, runStop.StopToken);
        IAsyncEnumerable<ChatResponseUpdate> updates = base.GetStreamingResponseAsync(messages, options, requestCancellation.Token);
        await foreach (ChatResponseUpdate update in updates.WithCancellation(requestCancellation.Token))
        {
            yield return update;
        }
        runStop.StopToken.ThrowIfCancellationRequested();
    }

    /// <summary>
    /// Leaves the provider client to the factory, which shares it between the runs and disposes it.
    /// </summary>
    protected override void Dispose(bool disposing)
    {
        // the provider client is shared by all runs and disposed by the agent factory
    }
}
