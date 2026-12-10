namespace FWO.Ai.Client.AgUi;

/// <summary>
/// Idle timeout of a run: cancels the run once the harness sent nothing for the timeout, while the client waits for
/// the response headers or for the next bytes of the response. Every byte read restarts it, also those of an SSE
/// comment or of a keep-alive event of the harness, so that a run whose model takes long is not ended, but a run whose
/// harness or connection is gone is.
/// </summary>
internal sealed class RunIdleTimeout : IDisposable
{
    private readonly CancellationTokenSource cancellation;
    private readonly CancellationToken callerToken;

    /// <summary>
    /// Starts the idle timeout of a run.
    /// </summary>
    /// <param name="timeout">Longest time the harness may send nothing</param>
    /// <param name="callerToken">Cancellation token of the caller, which also cancels the run</param>
    internal RunIdleTimeout(TimeSpan timeout, CancellationToken callerToken)
    {
        Timeout = timeout;
        this.callerToken = callerToken;
        cancellation = CancellationTokenSource.CreateLinkedTokenSource(callerToken);
        cancellation.CancelAfter(timeout);
    }

    /// <summary>Longest time the harness may send nothing.</summary>
    internal TimeSpan Timeout { get; }

    /// <summary>Cancelled once the idle timeout expired or the caller cancelled the run.</summary>
    internal CancellationToken Token => cancellation.Token;

    /// <summary>Whether the run was cancelled by the idle timeout, not by the caller.</summary>
    internal bool HasExpired => cancellation.IsCancellationRequested && !callerToken.IsCancellationRequested;

    /// <summary>
    /// Restarts the idle timeout, as the harness sent something; has no effect once the run is cancelled.
    /// </summary>
    internal void Restart()
    {
        cancellation.CancelAfter(Timeout);
    }

    /// <summary>
    /// Creates the failure of a run ended by the idle timeout.
    /// </summary>
    /// <param name="cause">Exception the cancellation caused</param>
    internal AgentClientException CreateTimeoutException(Exception cause)
    {
        return new AgentClientException(AgentClientFailure.Timeout, $"The AI harness sent nothing for {Timeout}.", innerException: cause);
    }

    /// <summary>
    /// Stops the idle timeout.
    /// </summary>
    public void Dispose()
    {
        cancellation.Dispose();
    }
}
