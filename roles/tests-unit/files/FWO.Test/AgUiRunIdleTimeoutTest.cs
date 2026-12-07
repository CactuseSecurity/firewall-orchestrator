using FWO.Ai.Client;
using FWO.Ai.Client.AgUi;
using NUnit.Framework;

namespace FWO.Test;

/// <summary>
/// Tests the idle timeout of a run: its expiry cancels the run and is told apart from a cancellation by the caller,
/// a restart postpones it, and a restart after the cancellation has no effect.
/// </summary>
[TestFixture]
[Parallelizable]
internal class AgUiRunIdleTimeoutTest
{
    private const int kShortTimeoutMilliseconds = 50;
    private const int kWaitSeconds = 10;

    private static readonly TimeSpan kLongTimeout = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan kWaitLimit = TimeSpan.FromSeconds(kWaitSeconds);

    /// <summary>
    /// Verifies that the expiry of the idle timeout cancels the run, counts as expiry, and is reported as timeout naming
    /// the timeout, also after a restart, which has no effect once the run is cancelled.
    /// </summary>
    [Test]
    public void Expiry_CancelsRunAsTimeout()
    {
        TimeSpan shortTimeout = TimeSpan.FromMilliseconds(kShortTimeoutMilliseconds);
        using RunIdleTimeout runIdleTimeout = new(shortTimeout, CancellationToken.None);
        OperationCanceledException cause = new();

        bool cancelled = runIdleTimeout.Token.WaitHandle.WaitOne(kWaitLimit);
        runIdleTimeout.Restart();
        AgentClientException exception = runIdleTimeout.CreateTimeoutException(cause);

        Assert.That(cancelled, Is.True);
        Assert.That(runIdleTimeout.Token.IsCancellationRequested, Is.True);
        Assert.That(runIdleTimeout.HasExpired, Is.True);
        Assert.That(runIdleTimeout.Timeout, Is.EqualTo(shortTimeout));
        Assert.That(exception.Failure, Is.EqualTo(AgentClientFailure.Timeout));
        Assert.That(exception.InnerException, Is.SameAs(cause));
        Assert.That(exception.Message, Does.Contain(shortTimeout.ToString()));
    }

    /// <summary>
    /// Verifies that a cancellation by the caller cancels the run but does not count as expiry, also after a restart.
    /// </summary>
    [Test]
    public void CallerCancellation_CancelsRunWithoutExpiry()
    {
        using CancellationTokenSource callerCancellation = new();
        using RunIdleTimeout runIdleTimeout = new(kLongTimeout, callerCancellation.Token);

        callerCancellation.Cancel();
        runIdleTimeout.Restart();

        Assert.That(runIdleTimeout.Token.IsCancellationRequested, Is.True);
        Assert.That(runIdleTimeout.HasExpired, Is.False);
    }

    /// <summary>
    /// Verifies that a running idle timeout neither cancels the run nor counts as expired before it elapses.
    /// </summary>
    [Test]
    public void RunningTimeout_KeepsRun()
    {
        using RunIdleTimeout runIdleTimeout = new(kLongTimeout, CancellationToken.None);

        runIdleTimeout.Restart();

        Assert.That(runIdleTimeout.Token.IsCancellationRequested, Is.False);
        Assert.That(runIdleTimeout.HasExpired, Is.False);
    }
}
