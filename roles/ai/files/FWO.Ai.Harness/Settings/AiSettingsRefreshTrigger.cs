using FWO.Data.Ai;

namespace FWO.Ai.Harness.Settings;

/// <summary>
/// Requests to read the AI settings at once, e.g. by the UI right after it saved them (see
/// <see cref="Hosting.AiSettingsRefreshEndpoint"/>). A request wakes up the <see cref="AiSettingsRefreshService"/> waiting
/// for its next periodic reading and gets the result of the next reading that starts after the request, so that this
/// reading sees what was saved before. Requests arriving before a reading starts share it. Thread-safe.
/// </summary>
public sealed class AiSettingsRefreshTrigger
{
    private readonly Lock sync = new();
    private List<TaskCompletionSource<AiSettingsApplyResult>> pendingRequests = [];
    private TaskCompletionSource wakeUp = CreateWakeUp();

    /// <summary>
    /// Requests to read the settings at once.
    /// </summary>
    /// <returns>The result of the next reading that starts after the request; cancelled if the reading service stops
    /// before.</returns>
    public Task<AiSettingsApplyResult> RequestRefreshAsync()
    {
        TaskCompletionSource<AiSettingsApplyResult> request = new(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (sync)
        {
            pendingRequests.Add(request);
            wakeUp.TrySetResult();
        }
        return request.Task;
    }

    /// <summary>
    /// Waits until a reading is requested, at most for the given time; returns at once if one was requested since the
    /// last call of <see cref="TakeRequests"/>.
    /// </summary>
    /// <param name="maxWaitTime">Longest time to wait, i.e. the interval of the periodic reading</param>
    /// <param name="timeProvider">Clock of the wait time</param>
    /// <param name="cancellationToken">Cancels the waiting</param>
    /// <exception cref="OperationCanceledException">The waiting was cancelled.</exception>
    internal async Task WaitForRequestAsync(TimeSpan maxWaitTime, TimeProvider timeProvider, CancellationToken cancellationToken)
    {
        Task requested;
        lock (sync)
        {
            requested = wakeUp.Task;
        }
        await requested.WaitAsync(maxWaitTime, timeProvider, cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        cancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>
    /// Takes the requests that a reading starting now answers; later requests wait for the next reading.
    /// </summary>
    /// <returns>The requests to answer with <see cref="Answer"/>.</returns>
    internal List<TaskCompletionSource<AiSettingsApplyResult>> TakeRequests()
    {
        lock (sync)
        {
            List<TaskCompletionSource<AiSettingsApplyResult>> takenRequests = pendingRequests;
            pendingRequests = [];
            if (wakeUp.Task.IsCompleted)
            {
                wakeUp = CreateWakeUp();
            }
            return takenRequests;
        }
    }

    /// <summary>
    /// Answers the requests with the result of their reading.
    /// </summary>
    /// <param name="requests">Requests taken before the reading</param>
    /// <param name="result">Result of the reading</param>
    internal static void Answer(List<TaskCompletionSource<AiSettingsApplyResult>> requests, AiSettingsApplyResult result)
    {
        foreach (TaskCompletionSource<AiSettingsApplyResult> request in requests)
        {
            request.TrySetResult(result);
        }
    }

    /// <summary>
    /// Cancels the given requests that are not answered yet, and all pending requests, as the reading service stops.
    /// </summary>
    /// <param name="takenRequests">Requests taken before a reading that did not finish</param>
    internal void CancelRequests(List<TaskCompletionSource<AiSettingsApplyResult>> takenRequests)
    {
        foreach (TaskCompletionSource<AiSettingsApplyResult> request in takenRequests.Concat(TakeRequests()))
        {
            request.TrySetCanceled();
        }
    }

    /// <summary>
    /// Creates the signal that wakes up the waiting reading service, completing its waiters asynchronously so that a
    /// request does not run the reading on its own thread.
    /// </summary>
    private static TaskCompletionSource CreateWakeUp()
    {
        return new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
