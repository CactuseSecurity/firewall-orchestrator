namespace FWO.Ai.Harness.Agent;

/// <summary>
/// Stop of a run requested by its user (see <see cref="Hosting.RunStopEndpoint"/>). A stop ends only what the agent has
/// not finished: the model request going on (an answer, a reasoning step, the summary of a compaction) is cancelled at
/// once and discarded, a tool call going on gets <see cref="ToolGracePeriod"/> to finish and keep its result, and is
/// cancelled after it (through MCP, notifications/cancelled). Tool calls not started yet do not run. Everything the run
/// finished before stays in its conversation (see <see cref="ConversationSnapshot.CreateStopped"/>). Both tokens are
/// also cancelled when the request ends, e.g. because the client dropped the connection.
/// </summary>
public sealed class RunStop : IDisposable
{
    private readonly CancellationTokenSource stopCancellation;
    private readonly CancellationTokenSource toolCancellation;
    private int stopRequested;
    private int endedByStop;

    /// <summary>
    /// Creates the stop of a run.
    /// </summary>
    /// <param name="toolGracePeriod">Time a tool call going on gets to finish after the stop; zero cancels it at once</param>
    /// <param name="requestToken">Cancelled when the request of the run ends, e.g. as the client dropped the connection</param>
    /// <exception cref="ArgumentOutOfRangeException">The grace period is negative.</exception>
    public RunStop(TimeSpan toolGracePeriod, CancellationToken requestToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(toolGracePeriod, TimeSpan.Zero);
        ToolGracePeriod = toolGracePeriod;
        stopCancellation = CancellationTokenSource.CreateLinkedTokenSource(requestToken);
        toolCancellation = CancellationTokenSource.CreateLinkedTokenSource(requestToken);
    }

    /// <summary>Time a tool call going on gets to finish after the stop.</summary>
    public TimeSpan ToolGracePeriod { get; }

    /// <summary>Whether the user asked to stop the run.</summary>
    public bool IsStopRequested => Volatile.Read(ref stopRequested) != 0;

    /// <summary>
    /// Whether the agent ended the run because of the stop, before its answer was complete; set by the agent. A stop
    /// that arrives after the answer was complete leaves the run as it is.
    /// </summary>
    public bool EndedByStop => Volatile.Read(ref endedByStop) != 0;

    /// <summary>
    /// Cancelled at the stop and at the end of the request: the requests to the model and the preparation of the turn,
    /// and the tool calls still waiting to start.
    /// </summary>
    public CancellationToken StopToken => stopCancellation.Token;

    /// <summary>
    /// Cancelled <see cref="ToolGracePeriod"/> after the stop and at the end of the request: the tool calls going on.
    /// </summary>
    public CancellationToken ToolToken => toolCancellation.Token;

    /// <summary>
    /// Stops the run; a second request changes nothing. Does nothing once the run has ended.
    /// </summary>
    public void RequestStop()
    {
        if (Interlocked.Exchange(ref stopRequested, 1) != 0)
        {
            return;
        }
        try
        {
            toolCancellation.CancelAfter(ToolGracePeriod);
            stopCancellation.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // the run has ended in the meantime
        }
    }

    /// <summary>
    /// Records that the agent ended the run because of the stop.
    /// </summary>
    internal void MarkEndedByStop()
    {
        Volatile.Write(ref endedByStop, 1);
    }

    /// <summary>
    /// Frees the cancellation of the run once its request has ended.
    /// </summary>
    public void Dispose()
    {
        stopCancellation.Dispose();
        toolCancellation.Dispose();
    }
}
