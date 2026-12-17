using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Config.Api;
using Quartz;

namespace FWO.Middleware.Server.Services
{
    /// <summary>
    /// Scheduler of the job that retries rule positions that workflow operations could not finish in time
    /// (no BackgroundService). The job runs every few minutes; it follows changes of the rule positioning time limit.
    /// </summary>
    public class RulePositioningRetrySchedulerService : QuartzSchedulerServiceBase<Jobs.RulePositioningRetryJob>
    {
        /// <summary>Interval of the job in minutes.</summary>
        internal const int kIntervalMinutes = 5;

        private const string JobKeyName = "RulePositioningRetryJob";
        private const string TriggerKeyName = "RulePositioningRetryTrigger";
        private const string SchedulerName = "RulePositioningRetryScheduler";

        /// <summary>
        /// Fixed wall-clock anchor the interval is counted from, as there is no configurable start time.
        /// </summary>
        private static readonly DateTime kIntervalAnchor = new(2000, 1, 1, 0, 0, 0, DateTimeKind.Unspecified);

        /// <summary>
        /// Initializes the scheduler service of the rule positioning retries.
        /// </summary>
        /// <param name="schedulerFactory">Quartz scheduler factory.</param>
        /// <param name="apiConnection">GraphQL API connection.</param>
        /// <param name="globalConfig">Global configuration.</param>
        /// <param name="appLifetime">Application lifetime for startup hook.</param>
        public RulePositioningRetrySchedulerService(
            ISchedulerFactory schedulerFactory,
            ApiConnection apiConnection,
            GlobalConfig globalConfig,
            IHostApplicationLifetime appLifetime)
            : base(
                schedulerFactory,
                apiConnection,
                globalConfig,
                appLifetime,
                new QuartzSchedulerOptions(
                    SchedulerName,
                    JobKeyName,
                    TriggerKeyName,
                    ConfigQueries.subscribeRulePositioningConfigChanges))
        { }

        /// <inheritdoc/>
        protected override int SleepTime => kIntervalMinutes;

        /// <inheritdoc/>
        protected override DateTime? StartAt => kIntervalAnchor;

        /// <inheritdoc/>
        protected override TimeSpan Interval => TimeSpan.FromMinutes(kIntervalMinutes);

        /// <inheritdoc/>
        protected override string IntervalLogSuffix => "m";
    }
}
