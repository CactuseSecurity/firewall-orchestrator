using FWO.Api.Client;
using FWO.Api.Client.ExceptionHandling;
using FWO.Config.Api;
using FWO.Config.Api.Data;
using FWO.Logging;
using Quartz;

namespace FWO.Middleware.Server.Services
{
    /// <summary>
    /// Shared Quartz scheduler service logic for config-driven jobs.
    /// </summary>
    public abstract class QuartzSchedulerServiceBase<TJob> : IAsyncDisposable where TJob : IJob
    {
        private readonly ISchedulerFactory schedulerFactory;
        private readonly ApiConnection apiConnection;
        /// <summary>
        /// Global configuration for scheduler settings.
        /// </summary>
        protected readonly GlobalConfig globalConfig;
        /// <summary>
        /// Clock used for schedule calculations.
        /// </summary>
        protected readonly TimeProvider timeProvider;
        private readonly QuartzSchedulerOptions options;
        private GraphQlApiSubscription<List<ConfigItem>>? configSubscription;
        private IScheduler? scheduler;
        private ScheduleFingerprint? lastAppliedSchedule;
        private bool disposed;

        /// <summary>
        /// Initializes the scheduler service base.
        /// </summary>
        /// <param name="schedulerFactory">Quartz scheduler factory.</param>
        /// <param name="apiConnection">GraphQL API connection.</param>
        /// <param name="globalConfig">Global configuration.</param>
        /// <param name="appLifetime">Application lifetime for startup hook.</param>
        /// <param name="options">Options for scheduler identifiers and subscription.</param>
        /// <param name="timeProvider">Clock used for schedule calculations.</param>
        protected QuartzSchedulerServiceBase(
            ISchedulerFactory schedulerFactory,
            ApiConnection apiConnection,
            GlobalConfig globalConfig,
            IHostApplicationLifetime appLifetime,
            QuartzSchedulerOptions options,
            TimeProvider? timeProvider = null)
        {
            this.schedulerFactory = schedulerFactory;
            this.apiConnection = apiConnection;
            this.globalConfig = globalConfig;
            this.options = options;
            this.timeProvider = timeProvider ?? TimeProvider.System;

            // Attach after application started
            appLifetime.ApplicationStarted.Register(OnStarted);
        }

        /// <summary>
        /// Configured sleep time for this scheduler.
        /// </summary>
        protected abstract int SleepTime { get; }

        /// <summary>
        /// Installation clock reading, or null for polling jobs that start immediately after scheduling.
        /// </summary>
        protected abstract DateTime? StartAt { get; }

        /// <summary>
        /// Interval for this scheduler based on configuration.
        /// </summary>
        protected abstract TimeSpan Interval { get; }

        /// <summary>
        /// Flag to decide whether the scheduler is active.
        /// </summary>
        protected virtual bool IsActive => true;

        /// <summary>
        /// Log suffix for the interval (e.g., "h", "m", "s").
        /// </summary>
        protected virtual string IntervalLogSuffix => "h";

        /// <summary>
        /// Log message when scheduler is disabled.
        /// </summary>
        protected virtual string DisabledLogMessage =>
            "Job disabled (sleep time <= 0) - job kept without trigger for manual runs";

        /// <summary>
        /// Schedules further triggers of the job that do not depend on the configured interval, e.g. a frequent check.
        /// Called on every reschedule once the durable job exists, also when the interval trigger is disabled.
        /// </summary>
        /// <param name="scheduler">The Quartz scheduler.</param>
        /// <param name="jobKey">Key of the durable job.</param>
        protected virtual Task ScheduleAdditionalTriggersAsync(IScheduler scheduler, JobKey jobKey)
        {
            return Task.CompletedTask;
        }

        private void OnStarted()
        {
            FireAndForget(HandleStartedAsync(), "Startup failed");
        }

        private async Task HandleStartedAsync()
        {
            try
            {
                scheduler = await schedulerFactory.GetScheduler();
                configSubscription = apiConnection.GetSubscription<List<ConfigItem>>(
                    GraphqlExceptionHandler.Handle,
                    OnGlobalConfigChange,
                    options.ConfigSubscriptionQuery);
                Log.WriteInfo(options.SchedulerName, "Listener started");
            }
            catch (Exception ex)
            {
                Log.WriteError(options.SchedulerName, "Startup failed", ex);
            }
        }

        private void OnGlobalConfigChange(List<ConfigItem> config)
        {
            FireAndForget(HandleGlobalConfigChangeAsync(config), "Failed to reschedule job");
        }

        private async Task HandleGlobalConfigChangeAsync(List<ConfigItem> config)
        {
            try
            {
                globalConfig.SubscriptionUpdateHandler([.. config]);
                ScheduleFingerprint scheduleKey = GetScheduleFingerprint();
                if (scheduleKey == lastAppliedSchedule)
                {
                    Log.WriteDebug(options.SchedulerName, "Config emission with unchanged schedule - skipping reschedule.");
                    return;
                }

                await ScheduleJob();
                lastAppliedSchedule = scheduleKey;
                Log.WriteInfo(options.SchedulerName, "Job rescheduled due to config change");
            }
            catch (Exception ex)
            {
                Log.WriteError(options.SchedulerName, "Failed to reschedule job", ex);
            }
        }

        private ScheduleFingerprint GetScheduleFingerprint()
        {
            return new ScheduleFingerprint(IsActive, SleepTime, StartAt, Interval, globalConfig.InstallationTimeZone);
        }

        private async Task ScheduleJob()
        {
            if (scheduler == null)
            {
                Log.WriteWarning(options.SchedulerName, "Scheduler not initialized");
                return;
            }

            var jobKey = new JobKey(options.JobKeyName);
            var triggerKey = new TriggerKey(options.TriggerKeyName);

            // Ensure durable job exists for manual triggering
            if (!await scheduler.Exists(jobKey))
            {
                IJobDetail durableJob = JobBuilder.Create<TJob>()
                    .WithIdentity(jobKey)
                    .StoreDurably()
                    .Build();
                await scheduler.AddJob(durableJob, new AddJobOptions { Replace = true });
                Log.WriteInfo(options.SchedulerName, "Added durable job for manual triggering");
            }

            await ScheduleAdditionalTriggersAsync(scheduler, jobKey);

            // Remove existing trigger (if any) but keep the job
            await scheduler.UnscheduleJob(WallClockSchedule.FirstRunKey(triggerKey));
            bool unscheduled = await scheduler.UnscheduleJob(triggerKey);
            if (unscheduled)
            {
                Log.WriteInfo(options.SchedulerName, "Removed existing trigger");
            }

            if (!IsActive || SleepTime <= 0)
            {
                Log.WriteInfo(options.SchedulerName, DisabledLogMessage);
                return;
            }

            DateTimeOffset now = timeProvider.GetUtcNow();
            TimeZoneInfo zone = globalConfig.InstallationZone(timeProvider.LocalTimeZone);
            DateTime? start = StartAt;
            ITrigger trigger = start.HasValue
                ? WallClockSchedule.CreateTrigger(triggerKey, jobKey, start.Value, Interval, now, zone)
                : CreatePollingTrigger(triggerKey, jobKey, now);

            await scheduler.ScheduleJob(trigger);
            ITrigger? firstRun = start.HasValue ? WallClockSchedule.FirstRunInGap(trigger, start.Value, Interval, now, zone) : null;
            if (firstRun != null)
            {
                await scheduler.ScheduleJob(firstRun);
            }

            WallClockScheduleKind kind = start.HasValue ? WallClockSchedule.GetScheduleKind(Interval) : WallClockScheduleKind.FixedInterval;
            Log.WriteInfo(
                options.SchedulerName,
                $"Trigger scheduled. Start: {WallClockSchedule.FormatNextFireTime(firstRun ?? trigger, now, zone)}, " +
                $"Interval: {SleepTime}{IntervalLogSuffix}, Schedule: {kind}");
        }

        /// <summary>Poll after one second and repeat in elapsed time, independent of host and installation clocks.</summary>
        private ITrigger CreatePollingTrigger(TriggerKey triggerKey, JobKey jobKey, DateTimeOffset now) =>
            TriggerBuilder.Create()
                .WithIdentity(triggerKey)
                .ForJob(jobKey)
                .StartAt(now.AddSeconds(1))
                .WithSimpleSchedule(schedule => schedule.WithInterval(Interval).RepeatForever())
                .Build();

        private void FireAndForget(Task task, string failureMessage)
        {
            _ = task.ContinueWith(
                continuation =>
                {
                    if (continuation.Exception != null)
                    {
                        Log.WriteError(options.SchedulerName, failureMessage, continuation.Exception);
                    }
                },
                TaskContinuationOptions.OnlyOnFaulted);
        }

        /// <summary>
        /// Releases resources used by the service.
        /// Disposes the scheduler and configuration subscription.
        /// </summary>
        public virtual ValueTask DisposeAsync()
        {
            if (!disposed)
            {
                try
                {
                    configSubscription?.Dispose();
                    // Scheduler lifecycle is managed by QuartzHostedService
                    disposed = true;
                }
                catch (Exception ex)
                {
                    Log.WriteError(options.SchedulerName, "Error during disposal", ex);
                }
            }
            GC.SuppressFinalize(this);
            return ValueTask.CompletedTask;
        }

        private readonly record struct ScheduleFingerprint(bool IsActive, int SleepTime, DateTime? StartAt, TimeSpan Interval, string Zone);
    }
}
