using FWO.Ai.Harness.Hosting;
using FWO.Data.Ai;

namespace FWO.Ai.Harness.Settings;

/// <summary>
/// Reads the AI settings at startup and again every <see cref="HarnessSettings.SettingsRefreshSeconds"/>, so that a
/// change on the AI settings page of the UI, or of the credential of the API key, applies without a restart. A request
/// of the <see cref="AiSettingsRefreshTrigger"/>, sent by the UI after saving, starts the next reading at once and gets
/// its result; the periodic reading applies changes made in other ways.
/// </summary>
public sealed class AiSettingsRefreshService : BackgroundService
{
    private readonly AiSettingsRefresher refresher;
    private readonly AiSettingsRefreshTrigger trigger;
    private readonly TimeSpan refreshInterval;
    private readonly TimeProvider timeProvider;

    /// <summary>
    /// Creates the service.
    /// </summary>
    /// <param name="refresher">Reads and applies the settings</param>
    /// <param name="trigger">Requests to read the settings at once, answered with the result of the reading</param>
    /// <param name="refreshInterval">Longest time between two readings; must be positive</param>
    /// <param name="timeProvider">Clock of the interval; the system clock if null</param>
    public AiSettingsRefreshService(AiSettingsRefresher refresher, AiSettingsRefreshTrigger trigger, TimeSpan refreshInterval,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(refresher);
        ArgumentNullException.ThrowIfNull(trigger);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(refreshInterval, TimeSpan.Zero);
        this.refresher = refresher;
        this.trigger = trigger;
        this.refreshInterval = refreshInterval;
        this.timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>
    /// Reads the settings until the service stops: after each interval, or at once when a reading is requested. A failed
    /// reading is logged by the refresher and retried after the interval. Requests still open when the service stops
    /// are cancelled.
    /// </summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        List<TaskCompletionSource<AiSettingsApplyResult>> requests = [];
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                requests = trigger.TakeRequests();
                AiSettingsApplyResult result = await refresher.RefreshAsync(stoppingToken);
                AiSettingsRefreshTrigger.Answer(requests, result);
                await trigger.WaitForRequestAsync(refreshInterval, timeProvider, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // the service stops
        }
        finally
        {
            trigger.CancelRequests(requests);
        }
    }
}
