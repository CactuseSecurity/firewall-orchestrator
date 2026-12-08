using AGUI.Abstractions;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using System.Runtime.CompilerServices;

namespace FWO.Ai.Harness.Hosting;

/// <summary>
/// Keeps the AG-UI event stream of a run alive while the agent sends nothing, e.g. while the history is compacted, while
/// the model reads a long conversation before its first token, or while a tool runs: after an interval without an update
/// (<see cref="kDefaultInterval"/>) it sends an AG-UI CUSTOM event named <see cref="kEventName"/>, and again after each
/// further interval. A client can therefore end a run after a short idle timeout (the FWO UI after 60 seconds, four
/// intervals) without ending runs whose model takes long; the request timeout of the AI settings bounds the model.
/// The AG-UI protocol defines no heartbeat, and SSE comment lines are the usual keep-alive. The AG-UI hosting, however,
/// starts the response only with the first update of the agent and writes nothing but events, so the keep-alive is an
/// event, which clients ignore. The first keep-alive also starts the response (RUN_STARTED).
/// </summary>
internal sealed class KeepAliveAgent : DelegatingAIAgent
{
    /// <summary>Name of the CUSTOM event keeping the event stream alive.</summary>
    internal const string kEventName = "keepalive";

    /// <summary>
    /// Time without an update after which a keep-alive event is sent; a quarter of the idle timeout of the FWO UI
    /// (FwoAgentChatClientFactory.kDefaultIdleTimeout), keep both in step.
    /// </summary>
    internal static readonly TimeSpan kDefaultInterval = TimeSpan.FromSeconds(15);

    private readonly TimeSpan interval;

    /// <summary>
    /// Wraps the agent of a request.
    /// </summary>
    /// <param name="innerAgent">Agent running the turn</param>
    /// <param name="interval">Time without an update after which a keep-alive event is sent; must be positive</param>
    /// <exception cref="ArgumentOutOfRangeException">The interval is not positive.</exception>
    internal KeepAliveAgent(AIAgent innerAgent, TimeSpan interval) : base(innerAgent)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(interval, TimeSpan.Zero);
        this.interval = interval;
    }

    /// <summary>
    /// Runs a streaming turn on the inner agent, adding a keep-alive update after each interval without an update.
    /// </summary>
    protected override IAsyncEnumerable<AgentResponseUpdate> RunCoreStreamingAsync(IEnumerable<ChatMessage> messages,
        AgentSession? session = null, AgentRunOptions? options = null, CancellationToken cancellationToken = default)
    {
        return WithKeepAliveAsync(InnerAgent.RunStreamingAsync(messages, session, options, cancellationToken), interval, cancellationToken);
    }

    /// <summary>
    /// Returns the updates, with a keep-alive update after each interval without an update. The updates are read one at
    /// a time, as by a caller; a keep-alive update is returned while the next update is still awaited. An update that
    /// arrives in time restarts the interval.
    /// </summary>
    /// <param name="updates">Updates of the run</param>
    /// <param name="interval">Time without an update after which a keep-alive update is returned</param>
    /// <param name="cancellationToken">Cancels the run. The updates are disposed only once their pending move has ended,
    /// which a cancellation of the run ends.</param>
    internal static async IAsyncEnumerable<AgentResponseUpdate> WithKeepAliveAsync(IAsyncEnumerable<AgentResponseUpdate> updates,
        TimeSpan interval, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using IAsyncEnumerator<AgentResponseUpdate> enumerator = updates.GetAsyncEnumerator(cancellationToken);
        Task<bool>? pendingMove = null;
        try
        {
            while (true)
            {
                pendingMove ??= enumerator.MoveNextAsync().AsTask();
                if (!await HasCompletedWithinAsync(pendingMove, interval, cancellationToken))
                {
                    yield return CreateUpdate();
                    continue;
                }
                bool hasNext = await pendingMove;
                pendingMove = null;
                if (!hasNext)
                {
                    yield break;
                }
                yield return enumerator.Current;
            }
        }
        finally
        {
            if (pendingMove != null)
            {
                // an async enumerator must not be disposed while a move is pending; its outcome was already passed on or
                // is no longer wanted
                await ((Task)pendingMove).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }

    /// <summary>
    /// Creates a keep-alive update: an update without contents whose raw representation is the CUSTOM event, which
    /// the AG-UI hosting sends as it is.
    /// </summary>
    internal static AgentResponseUpdate CreateUpdate()
    {
        return new AgentResponseUpdate(new ChatResponseUpdate { RawRepresentation = new CustomEvent { Name = kEventName } });
    }

    /// <summary>
    /// Waits until the move has completed, at most for the interval.
    /// </summary>
    /// <returns>Whether the move has completed; its result or failure is read by the caller.</returns>
    /// <exception cref="OperationCanceledException">The run was cancelled while the move was pending.</exception>
    private static async Task<bool> HasCompletedWithinAsync(Task<bool> pendingMove, TimeSpan interval, CancellationToken cancellationToken)
    {
        await ((Task)pendingMove).WaitAsync(interval, cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if (!pendingMove.IsCompleted)
        {
            cancellationToken.ThrowIfCancellationRequested();
        }
        return pendingMove.IsCompleted;
    }
}
