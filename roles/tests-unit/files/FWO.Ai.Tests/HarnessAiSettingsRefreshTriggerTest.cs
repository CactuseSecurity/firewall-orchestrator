using FWO.Ai.Harness.Settings;
using FWO.Data.Ai;
using NUnit.Framework;

namespace FWO.Ai.Tests;

/// <summary>
/// Tests the requests to read the AI settings at once: a request gets the result of the next reading that starts after
/// it, requests before a reading share it, a request wakes up the waiting reading service, and open requests are
/// cancelled when the service stops.
/// </summary>
[TestFixture]
[Parallelizable]
internal class HarnessAiSettingsRefreshTriggerTest
{
    private const string kReason = "The credential 5 of the AI provider was not found.";
    private static readonly TimeSpan kWaitTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan kLongWait = TimeSpan.FromHours(1);
    private static readonly TimeSpan kShortWait = TimeSpan.FromMilliseconds(50);

    /// <summary>
    /// Verifies that requests made before a reading starts all get the result of that reading.
    /// </summary>
    [Test]
    public async Task RequestRefresh_BeforeReadingStarts_GetsResultOfThatReading()
    {
        AiSettingsRefreshTrigger trigger = new();
        Task<AiSettingsApplyResult> firstRequest = trigger.RequestRefreshAsync();
        Task<AiSettingsApplyResult> secondRequest = trigger.RequestRefreshAsync();

        List<TaskCompletionSource<AiSettingsApplyResult>> takenRequests = trigger.TakeRequests();
        bool answeredBeforeReading = firstRequest.IsCompleted || secondRequest.IsCompleted;
        AiSettingsRefreshTrigger.Answer(takenRequests, AiSettingsApplyResult.Invalid(kReason));

        Assert.That(answeredBeforeReading, Is.False);
        Assert.That(takenRequests, Has.Count.EqualTo(2));
        Assert.That((await firstRequest.WaitAsync(kWaitTimeout)).Detail, Is.EqualTo(kReason));
        Assert.That((await secondRequest.WaitAsync(kWaitTimeout)).Status, Is.EqualTo(AiSettingsApplyStatus.Invalid));
    }

    /// <summary>
    /// Verifies that a request made while a reading goes on waits for the next reading, which sees what was saved before
    /// the request.
    /// </summary>
    [Test]
    public async Task RequestRefresh_DuringReading_GetsResultOfNextReading()
    {
        AiSettingsRefreshTrigger trigger = new();
        List<TaskCompletionSource<AiSettingsApplyResult>> readingGoingOn = trigger.TakeRequests();
        Task<AiSettingsApplyResult> request = trigger.RequestRefreshAsync();

        AiSettingsRefreshTrigger.Answer(readingGoingOn, AiSettingsApplyResult.ReadFailed);
        bool answeredByReadingGoingOn = request.IsCompleted;
        AiSettingsRefreshTrigger.Answer(trigger.TakeRequests(), AiSettingsApplyResult.Applied);

        Assert.That(answeredByReadingGoingOn, Is.False);
        Assert.That((await request.WaitAsync(kWaitTimeout)).Status, Is.EqualTo(AiSettingsApplyStatus.Applied));
    }

    /// <summary>
    /// Verifies that the reading service waiting for its next reading wakes up at once for a request, also for one made
    /// before it started waiting.
    /// </summary>
    [Test]
    public async Task WaitForRequest_WithRequest_ReturnsAtOnce()
    {
        AiSettingsRefreshTrigger trigger = new();
        Task waitingBeforeRequest = trigger.WaitForRequestAsync(kLongWait, TimeProvider.System, CancellationToken.None);
        bool wokeUpWithoutRequest = waitingBeforeRequest.IsCompleted;

        _ = trigger.RequestRefreshAsync();
        await waitingBeforeRequest.WaitAsync(kWaitTimeout);
        await trigger.WaitForRequestAsync(kLongWait, TimeProvider.System, CancellationToken.None).WaitAsync(kWaitTimeout);

        Assert.That(wokeUpWithoutRequest, Is.False);
    }

    /// <summary>
    /// Verifies that the reading service waits for the interval once the requests are taken, and then returns.
    /// </summary>
    [Test]
    public async Task WaitForRequest_AfterRequestsWereTaken_WaitsForTheInterval()
    {
        AiSettingsRefreshTrigger trigger = new();
        _ = trigger.RequestRefreshAsync();
        trigger.TakeRequests();

        Task waiting = trigger.WaitForRequestAsync(kShortWait, TimeProvider.System, CancellationToken.None);
        bool returnedAtOnce = waiting.IsCompleted;
        await waiting.WaitAsync(kWaitTimeout);

        Assert.That(returnedAtOnce, Is.False);
    }

    /// <summary>
    /// Verifies that the waiting of a stopping service is cancelled.
    /// </summary>
    [Test]
    public async Task WaitForRequest_WhenCancelled_Throws()
    {
        AiSettingsRefreshTrigger trigger = new();
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();

        await Assert.CatchAsync<OperationCanceledException>(() => trigger.WaitForRequestAsync(kLongWait, TimeProvider.System, cancellation.Token));
    }

    /// <summary>
    /// Verifies that the requests of an unfinished reading and those still waiting for a reading are cancelled, while an
    /// answered request keeps its result.
    /// </summary>
    [Test]
    public async Task CancelRequests_CancelsTakenAndPendingButNotAnsweredRequests()
    {
        AiSettingsRefreshTrigger trigger = new();
        Task<AiSettingsApplyResult> answered = trigger.RequestRefreshAsync();
        AiSettingsRefreshTrigger.Answer(trigger.TakeRequests(), AiSettingsApplyResult.Applied);
        Task<AiSettingsApplyResult> taken = trigger.RequestRefreshAsync();
        List<TaskCompletionSource<AiSettingsApplyResult>> takenRequests = trigger.TakeRequests();
        Task<AiSettingsApplyResult> pending = trigger.RequestRefreshAsync();

        trigger.CancelRequests(takenRequests);

        Assert.That((await answered).Status, Is.EqualTo(AiSettingsApplyStatus.Applied));
        await Assert.CatchAsync<OperationCanceledException>(async () => await taken.WaitAsync(kWaitTimeout));
        await Assert.CatchAsync<OperationCanceledException>(async () => await pending.WaitAsync(kWaitTimeout));
        Assert.That(trigger.TakeRequests(), Is.Empty);
    }
}
