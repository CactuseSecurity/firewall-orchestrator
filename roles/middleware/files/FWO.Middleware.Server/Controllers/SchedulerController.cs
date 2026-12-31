using FWO.Basics;
using FWO.Data;
using FWO.Data.Middleware;
using FWO.Logging;
using FWO.Middleware.Server.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Quartz;

namespace FWO.Middleware.Server.Controllers
{
    /// <summary>Controller exposing Quartz jobs for manual triggering.</summary>
    [Authorize]
    [ApiController]
    [Route("api/[controller]")]
    public class SchedulerController : ControllerBase
    {
        /// <summary>The calling user, named in the audit log.</summary>
        private AuditActor Caller => AuditActor.FromClaims(User);

        private readonly ISchedulerFactory schedulerFactory;
        private readonly JobExecutionTracker executionTracker;

        /// <summary>
        /// Initializes a new instance of the SchedulerController class.
        /// </summary>
        /// <param name="schedulerFactory">The scheduler factory for accessing Quartz jobs.</param>
        /// <param name="executionTracker">The tracker for job execution results.</param>
        public SchedulerController(ISchedulerFactory schedulerFactory, JobExecutionTracker executionTracker)
        {
            this.schedulerFactory = schedulerFactory;
            this.executionTracker = executionTracker;
        }

        /// <summary>
        /// Retrieves information about all scheduled jobs.
        /// </summary>
        /// <returns>A collection of scheduler job information.</returns>
        /// <remarks>Readable by admins and auditors. The set of jobs is fixed by the middleware, so the result needs no paging.</remarks>
        [HttpGet]
        [Authorize(Roles = $"{Roles.Admin}, {Roles.Auditor}")]
        public async Task<IEnumerable<SchedulerJobInfo>> GetJobs()
        {
            IScheduler scheduler = await schedulerFactory.GetScheduler();
            PagedResult<JobHeader> jobHeaders = await scheduler.QueryJobs(new JobQuery { Group = GroupMatcher<JobKey>.AnyGroup(), Take = PagedQuery.All });

            List<SchedulerJobInfo> jobs = [];
            foreach (JobKey jobKey in jobHeaders.Items.Select(jobHeader => jobHeader.Key).OrderBy(jk => jk.Name))
            {
                IReadOnlyCollection<ITrigger> triggers = await scheduler.GetTriggersOfJob(jobKey);

                DateTimeOffset? nextFire = triggers
                    .Select(trigger => trigger.NextFireTimeUtc)
                    .Where(fireTime => fireTime.HasValue)
                    .Select(fireTime => (DateTimeOffset?)fireTime!.Value)
                    .OrderBy(fireTime => fireTime)
                    .FirstOrDefault();

                DateTimeOffset? lastFire = triggers
                    .Select(trigger => trigger.PreviousFireTimeUtc)
                    .Where(fireTime => fireTime.HasValue)
                    .Select(fireTime => (DateTimeOffset?)fireTime!.Value)
                    .OrderByDescending(fireTime => fireTime)
                    .FirstOrDefault();

                string intervalDescription = DescribeTriggers(triggers);

                JobExecutionResult? lastResult = executionTracker.GetLastResult(jobKey.Name);

                DateTimeOffset? actualLastFire = lastResult?.ExecutedAt ?? lastFire;

                SchedulerJobExecutionStatus jobExecutionStatus = new();
                string jobError = "";

                if (lastResult is not null)
                {
                    jobExecutionStatus = lastResult.Success ? SchedulerJobExecutionStatus.Success : SchedulerJobExecutionStatus.Failed;
                    jobError = lastResult.ErrorMessage;
                }

                jobs.Add(new SchedulerJobInfo
                {
                    JobName = jobKey.Name,
                    Group = jobKey.Group,
                    NextFireTimeUtc = nextFire,
                    LastFireTimeUtc = actualLastFire,
                    IntervalDescription = intervalDescription,
                    LastExecutionStatus = jobExecutionStatus,
                    LastExecutionError = jobError
                });
            }

            return jobs;
        }

        /// <summary>
        /// Manually triggers a scheduled job.
        /// </summary>
        /// <param name="parameters">The parameters specifying which job to run.</param>
        /// <returns>True if the job was triggered successfully; otherwise, an error response.</returns>
        [HttpPost("Run")]
        [Authorize(Roles = $"{Roles.Admin}")]
        public async Task<ActionResult<bool>> Run([FromBody] SchedulerJobTriggerParameters parameters)
        {
            if (string.IsNullOrWhiteSpace(parameters.JobName))
            {
                return BadRequest("Job name missing.");
            }

            IScheduler scheduler = await schedulerFactory.GetScheduler();
            JobKey jobKey = new(parameters.JobName);

            if (!await scheduler.Exists(jobKey))
            {
                return NotFound("Job not found.");
            }

            await scheduler.TriggerJob(jobKey);

            Log.WriteAudit("Scheduler", $"Manual trigger for {jobKey.Name}.", Caller.Name, Caller.Dn);
            return true;
        }

        /// <summary>
        /// Describes the repeat interval of the first recurring trigger, falling back to its cron expression.
        /// </summary>
        private static string DescribeTriggers(IEnumerable<ITrigger> triggers)
        {
            foreach (ITrigger trigger in triggers)
            {
                if (trigger is ISimpleTrigger simple && simple.RepeatInterval > TimeSpan.Zero)
                {
                    return FormatInterval(simple.RepeatInterval);
                }

                if (trigger is ICalendarIntervalTrigger calendar && calendar.RepeatInterval > 0)
                {
                    return FormatCalendarInterval(calendar);
                }

                if (trigger is ICronTrigger cron)
                {
                    if (cron.JobDataMap.TryGetValue(WallClockSchedule.kIntervalTicks, out object? value)
                        && value is long intervalTicks && intervalTicks > 0)
                    {
                        return FormatInterval(TimeSpan.FromTicks(intervalTicks));
                    }
                    return cron.CronExpressionString ?? "";
                }
            }

            return "";
        }

        /// <summary>
        /// Formats a calendar interval using the same duration units as a simple trigger.
        /// </summary>
        private static string FormatCalendarInterval(ICalendarIntervalTrigger trigger)
        {
            return trigger.RepeatIntervalUnit switch
            {
                IntervalUnit.Second => FormatInterval(TimeSpan.FromSeconds(trigger.RepeatInterval)),
                IntervalUnit.Minute => FormatInterval(TimeSpan.FromMinutes(trigger.RepeatInterval)),
                IntervalUnit.Hour => FormatInterval(TimeSpan.FromHours(trigger.RepeatInterval)),
                IntervalUnit.Day => FormatInterval(TimeSpan.FromDays(trigger.RepeatInterval)),
                _ => $"{trigger.RepeatInterval} {trigger.RepeatIntervalUnit}"
            };
        }

        private static string FormatInterval(TimeSpan interval)
        {
            if (interval.TotalDays >= 1)
            {
                return $"{interval.TotalDays:g}d";
            }
            if (interval.TotalHours >= 1)
            {
                return $"{interval.TotalHours:g}h";
            }
            if (interval.TotalMinutes >= 1)
            {
                return $"{interval.TotalMinutes:g}m";
            }
            return $"{interval.TotalSeconds:g}s";
        }
    }
}
