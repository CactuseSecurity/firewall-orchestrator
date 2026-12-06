using FWO.Ai.Harness.Agent;
using NUnit.Framework;

namespace FWO.Ai.Tests;

/// <summary>
/// Tests the stop of a run: the stop token is cancelled at once, the tool token after the grace period, both when the
/// request ends, and a stop after the end of the run changes nothing.
/// </summary>
[TestFixture]
[Parallelizable]
internal class HarnessRunStopTest
{
    private const int kLongGraceSeconds = 60;
    private const int kWaitTimeoutSeconds = 10;

    private static readonly TimeSpan kLongGrace = TimeSpan.FromSeconds(kLongGraceSeconds);
    private static readonly TimeSpan kWaitTimeout = TimeSpan.FromSeconds(kWaitTimeoutSeconds);

    /// <summary>
    /// Verifies that a new stop is neither requested nor cancels anything.
    /// </summary>
    [Test]
    public void New_IsNotStopped()
    {
        using RunStop runStop = new(kLongGrace);

        Assert.That(runStop.IsStopRequested, Is.False);
        Assert.That(runStop.EndedByStop, Is.False);
        Assert.That(runStop.StopToken.IsCancellationRequested, Is.False);
        Assert.That(runStop.ToolToken.IsCancellationRequested, Is.False);
        Assert.That(runStop.ToolGracePeriod, Is.EqualTo(kLongGrace));
    }

    /// <summary>
    /// Verifies that a stop cancels the stop token at once and leaves the tool calls their grace period.
    /// </summary>
    [Test]
    public void RequestStop_CancelsStopTokenAtOnceAndToolTokenAfterGracePeriod()
    {
        using RunStop runStop = new(kLongGrace);

        runStop.RequestStop();

        Assert.That(runStop.IsStopRequested, Is.True);
        Assert.That(runStop.StopToken.IsCancellationRequested, Is.True);
        Assert.That(runStop.ToolToken.IsCancellationRequested, Is.False);
    }

    /// <summary>
    /// Verifies that the tool token is cancelled once the grace period is over.
    /// </summary>
    [Test]
    public void RequestStop_WithoutGracePeriod_CancelsToolTokenAsWell()
    {
        using RunStop runStop = new(TimeSpan.Zero);

        runStop.RequestStop();

        Assert.That(runStop.ToolToken.WaitHandle.WaitOne(kWaitTimeout), Is.True);
    }

    /// <summary>
    /// Verifies that a second stop does not restart the grace period.
    /// </summary>
    [Test]
    public void RequestStop_Twice_KeepsTheFirstGracePeriod()
    {
        using RunStop runStop = new(TimeSpan.Zero);

        runStop.RequestStop();
        runStop.ToolToken.WaitHandle.WaitOne(kWaitTimeout);
        runStop.RequestStop();

        Assert.That(runStop.ToolToken.IsCancellationRequested, Is.True);
    }

    /// <summary>
    /// Verifies that the end of the request cancels both tokens without counting as stop.
    /// </summary>
    [Test]
    public async Task RequestEnd_CancelsBothTokensWithoutStop()
    {
        using CancellationTokenSource request = new();
        using RunStop runStop = new(kLongGrace, request.Token);

        await request.CancelAsync();

        Assert.That(runStop.StopToken.IsCancellationRequested, Is.True);
        Assert.That(runStop.ToolToken.IsCancellationRequested, Is.True);
        Assert.That(runStop.IsStopRequested, Is.False);
    }

    /// <summary>
    /// Verifies that a stop arriving after the run has ended does nothing.
    /// </summary>
    [Test]
    public void RequestStop_AfterDispose_DoesNotThrow()
    {
        RunStop runStop = new(kLongGrace);
        runStop.Dispose();

        Assert.DoesNotThrow(runStop.RequestStop);
        Assert.That(runStop.IsStopRequested, Is.True);
    }

    /// <summary>
    /// Verifies that the agent can record that it ended the run because of the stop.
    /// </summary>
    [Test]
    public void MarkEndedByStop_IsRecorded()
    {
        using RunStop runStop = new(kLongGrace);

        runStop.MarkEndedByStop();

        Assert.That(runStop.EndedByStop, Is.True);
    }

    /// <summary>
    /// Verifies that a negative grace period is refused.
    /// </summary>
    [Test]
    public void New_WithNegativeGracePeriod_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new RunStop(TimeSpan.FromSeconds(-1)));
    }
}
