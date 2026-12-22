using FWO.Api.Client;
using FWO.Config.Api;
using FWO.Logging;
using FWO.Middleware.Server.Services;
using FWO.Services.RulePositioning;
using Quartz;

namespace FWO.Middleware.Server.Jobs
{
    /// <summary>
    /// Quartz job calculating the rule positions that workflow operations could not finish in time, see
    /// <see cref="RulePositioningRetryRunner"/>.
    /// </summary>
    [DisallowConcurrentExecution]
    public class RulePositioningRetryJob : IJob
    {
        private const string kLogTitle = "Rule Positioning Retry Job";
        private readonly ApiConnection apiConnection;
        private readonly GlobalConfig globalConfig;
        private readonly WorkflowTicketLocks ticketLocks;
        private readonly IRulePositioningWorkflowCaller positioningCaller;

        /// <summary>
        /// Constructor with DI.
        /// </summary>
        /// <param name="apiConnection">GraphQL API connection.</param>
        /// <param name="globalConfig">Global configuration loaded at the middleware start; each run reads the current time limit with it.</param>
        /// <param name="ticketLocks">Per-ticket locks shared with the workflow action endpoint.</param>
        /// <param name="positioningCaller">Calculates and stores one position.</param>
        public RulePositioningRetryJob(ApiConnection apiConnection, GlobalConfig globalConfig, WorkflowTicketLocks ticketLocks,
            IRulePositioningWorkflowCaller positioningCaller)
        {
            this.apiConnection = apiConnection;
            this.globalConfig = globalConfig;
            this.ticketLocks = ticketLocks;
            this.positioningCaller = positioningCaller;
        }

        /// <summary>
        /// Execute the job.
        /// </summary>
        public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
        {
            try
            {
                using GlobalConfig currentGlobalConfig = await globalConfig.WithCurrentConfigItemsAsync(apiConnection);
                RulePositioningRetryRunner runner = new(apiConnection, positioningCaller, ticketLocks,
                    currentGlobalConfig.GetRulePositioningTimeLimit(), considerBundling: currentGlobalConfig.ReqConsiderBundling);
                int attempted = await runner.Run(cancellationToken);
                if (attempted > 0)
                {
                    Log.WriteInfo(kLogTitle, $"Retried the rule positioning of {attempted} implementation task(s).");
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                Log.WriteDebug(kLogTitle, $"{nameof(RulePositioningRetryJob)} stopped.");
            }
            catch (Exception exception)
            {
                Log.WriteError(kLogTitle, "Job failed", exception);
                throw new JobExecutionException(exception);
            }
        }
    }
}
