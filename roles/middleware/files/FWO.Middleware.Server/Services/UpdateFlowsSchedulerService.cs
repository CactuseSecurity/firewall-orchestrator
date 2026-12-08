using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Config.Api;
using FWO.Data;
using FWO.Logging;
using FWO.Services;
using FWO.Middleware.Server.Jobs;
using Quartz;

namespace FWO.Middleware.Server.Services
{
    /// <summary>
    /// Config listener and rescheduler for flow sync (no BackgroundService).
    /// Besides the configured interval trigger, the job gets a frequent trigger that only handles re-sync requests,
    /// e.g. after manual mappings (<see cref="FlowSyncRequestService"/>). That trigger also runs when the interval
    /// trigger is disabled, because the admin asked for the sync explicitly by mapping.
    /// </summary>
    public class UpdateFlowsSchedulerService : QuartzSchedulerServiceBase<UpdateFlowsJob>
    {
        private const string JobKeyName = "UpdateFlowsJob";
        private const string TriggerKeyName = "UpdateFlowsTrigger";
        private const string SchedulerName = "UpdateFlowsScheduler";

        /// <summary>
        /// How often the job checks for due re-sync requests. A check without due requests is a single small query.
        /// </summary>
        internal static readonly TimeSpan kRequestCheckInterval = TimeSpan.FromSeconds(30);

        private readonly ApiConnection apiConnection;
        private bool allManagementsRequested;

        /// <summary>
        /// Creates a new flow sync scheduler service.
        /// </summary>
        /// <param name="schedulerFactory">Quartz scheduler factory.</param>
        /// <param name="apiConnection">GraphQL API connection.</param>
        /// <param name="globalConfig">Global configuration.</param>
        /// <param name="appLifetime">Application lifetime handle.</param>
        /// <param name="timeProvider">Clock used for schedule calculations.</param>
        public UpdateFlowsSchedulerService(
            ISchedulerFactory schedulerFactory,
            ApiConnection apiConnection,
            GlobalConfig globalConfig,
            IHostApplicationLifetime appLifetime,
            TimeProvider? timeProvider = null)
            : base(
                schedulerFactory,
                apiConnection,
                globalConfig,
                appLifetime,
                new QuartzSchedulerOptions(
                    SchedulerName,
                    JobKeyName,
                    TriggerKeyName,
                    ConfigQueries.subscribeFlowSyncConfigChanges),
                timeProvider)
        {
            this.apiConnection = apiConnection;
        }

        /// <inheritdoc />
        protected override int SleepTime => globalConfig.FlowSyncSleepTime;

        /// <inheritdoc />
        protected override DateTime StartAt => timeProvider.GetUtcNow().LocalDateTime.AddSeconds(1);

        /// <inheritdoc />
        protected override DateTime? StartAtScheduleKey => null;

        /// <inheritdoc />
        protected override TimeSpan Interval => TimeSpan.FromSeconds(globalConfig.FlowSyncSleepTime);

        /// <inheritdoc />
        protected override string IntervalLogSuffix => "s";

        /// <inheritdoc />
        protected override string DisabledLogMessage =>
            "Regular flow sync after imports disabled (sleep time <= 0) - syncs requested in Settings > Flow still run";

        /// <summary>
        /// Schedules the frequent check for re-sync requests, and requests a sync of every management once when the
        /// flow sync is (or becomes) enabled, so that managements without a new import also get their skip causes and
        /// alert, e.g. after an upgrade.
        /// </summary>
        protected override async Task ScheduleAdditionalTriggersAsync(IScheduler scheduler, JobKey jobKey)
        {
            TriggerKey requestTriggerKey = new(UpdateFlowsJob.RequestTriggerKeyName);
            await scheduler.UnscheduleJob(requestTriggerKey);
            ITrigger requestTrigger = TriggerBuilder.Create()
                .WithIdentity(requestTriggerKey)
                .ForJob(jobKey)
                .StartAt(timeProvider.GetUtcNow().Add(kRequestCheckInterval))
                .WithSimpleSchedule(schedule => schedule
                    .WithInterval(kRequestCheckInterval)
                    .RepeatForever()
                    .WithMisfireInstruction(SimpleTriggerMisfireInstruction.NextWithRemainingCount))
                .Build();
            await scheduler.ScheduleJob(requestTrigger);

            await RequestAllManagementsOnceAsync();
        }

        /// <summary>
        /// Requests a sync of every management, once per middleware start and only while the flow sync is enabled.
        /// </summary>
        private async Task RequestAllManagementsOnceAsync()
        {
            if (allManagementsRequested || SleepTime <= 0)
            {
                return;
            }
            allManagementsRequested = true;
            try
            {
                List<Management> managements = await apiConnection.SendQueryAsync<List<Management>>(FlowQueries.getFlowSelectableManagements) ?? [];
                await FlowSyncRequestService.RequestAsync(apiConnection, managements.Select(management => management.Id));
                Log.WriteInfo(SchedulerName, $"Requested a flow sync of all {managements.Count} managements after the start of the middleware.");
            }
            catch (Exception exception)
            {
                Log.WriteError(SchedulerName, "Could not request a flow sync of all managements.", exception);
            }
        }
    }
}
