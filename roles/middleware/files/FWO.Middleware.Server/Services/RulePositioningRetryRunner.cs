using System.Text.Json.Serialization;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Data.RulePositioning;
using FWO.Data.Workflow;
using FWO.Logging;
using FWO.Services.RulePositioning;
using Newtonsoft.Json;

namespace FWO.Middleware.Server.Services
{
    /// <summary>
    /// Calculates the rule positions that a workflow operation could not finish: positions that timed out, and attempts
    /// the middleware stopped during. One run handles a bounded number of implementation tasks, ticket by ticket, with
    /// the lock of the ticket, so that it never works on a ticket that a workflow action request is changing.
    /// </summary>
    public sealed class RulePositioningRetryRunner
    {
        /// <summary>Implementation tasks handled by one run at most.</summary>
        internal const int kMaxTasksPerRun = 100;

        /// <summary>Owner name of the ticket locks taken by the runner.</summary>
        internal const string kTicketLockOwner = "rule positioning retry";

        /// <summary>
        /// A retry may take this many times the time limit of a workflow operation, as nobody waits for it.
        /// </summary>
        internal const int kRetryTimeLimitFactor = 10;

        /// <summary>Upper bound of the time limit of one retried ticket.</summary>
        internal static readonly TimeSpan kMaximumRetryTimeLimit = TimeSpan.FromHours(2);

        /// <summary>Margin after which a pending attempt is taken as interrupted.</summary>
        internal static readonly TimeSpan kPendingMargin = TimeSpan.FromMinutes(10);

        private const string kLogTitle = "Rule positioning retry";

        private readonly ApiConnection apiConnection;
        private readonly IRulePositioningWorkflowCaller positioningCaller;
        private readonly WorkflowTicketLocks ticketLocks;
        private readonly TimeProvider timeProvider;

        /// <summary>
        /// Gets the time limit of the positioning of one retried ticket.
        /// </summary>
        public TimeSpan RetryTimeLimit { get; }

        /// <summary>
        /// Creates the runner.
        /// </summary>
        /// <param name="apiConnection">API connection of the middleware server.</param>
        /// <param name="positioningCaller">Calculates and stores one position.</param>
        /// <param name="ticketLocks">Per-ticket locks shared with the workflow action endpoint.</param>
        /// <param name="operationTimeLimit">Configured time limit of the rule positioning of one workflow operation.</param>
        /// <param name="timeProvider">Clock; the system clock if null.</param>
        public RulePositioningRetryRunner(ApiConnection apiConnection, IRulePositioningWorkflowCaller positioningCaller,
            WorkflowTicketLocks ticketLocks, TimeSpan operationTimeLimit, TimeProvider? timeProvider = null)
        {
            this.apiConnection = apiConnection;
            this.positioningCaller = positioningCaller;
            this.ticketLocks = ticketLocks;
            this.timeProvider = timeProvider ?? TimeProvider.System;
            TimeSpan retryTimeLimit = operationTimeLimit * kRetryTimeLimitFactor;
            RetryTimeLimit = retryTimeLimit < kMaximumRetryTimeLimit ? retryTimeLimit : kMaximumRetryTimeLimit;
        }

        /// <summary>
        /// A pending attempt older than this has ended without recording its result, e.g. because the middleware stopped.
        /// No attempt runs longer than the time limit of a retry, which is at least the one of a workflow operation.
        /// </summary>
        internal TimeSpan StalePendingAge => RetryTimeLimit + kPendingMargin;

        /// <summary>
        /// Retries the positioning of the implementation tasks that wait for it.
        /// </summary>
        /// <param name="cancellationToken">Stops the run; a calculation it stops is recorded as timed out.</param>
        /// <returns>Number of implementation tasks whose positioning was attempted.</returns>
        public async Task<int> Run(CancellationToken cancellationToken)
        {
            DateTime staleBefore = timeProvider.GetUtcNow().UtcDateTime - StalePendingAge;
            List<AwaitingImplTask> awaitingTasks = await apiConnection.SendQueryAsync<List<AwaitingImplTask>>(
                RequestQueries.getImplTasksAwaitingRulePositioning,
                new { staleBefore, maxAttempts = RulePositioningTaskStatus.kMaxAttempts, limit = kMaxTasksPerRun });
            int attempted = 0;
            foreach (IGrouping<long, AwaitingImplTask> ticketTasks in awaitingTasks
                .Where(task => task.ReqTask?.TicketId > 0)
                .GroupBy(task => task.ReqTask!.TicketId))
            {
                cancellationToken.ThrowIfCancellationRequested();
                attempted += await RetryTicket(ticketTasks.Key, [.. ticketTasks.Select(task => task.Id)], cancellationToken);
            }
            return attempted;
        }

        /// <summary>Retries the waiting tasks of one ticket within one time limit, if the ticket is not busy.</summary>
        private async Task<int> RetryTicket(long ticketId, HashSet<long> implTaskIds, CancellationToken cancellationToken)
        {
            using IDisposable? ticketLock = ticketLocks.TryAcquireImmediately(ticketId, kTicketLockOwner);
            if (ticketLock == null)
            {
                Log.WriteDebug(kLogTitle, $"Ticket {ticketId} is currently processed by a workflow action request; its rule positions are retried in the next run.");
                return 0;
            }

            WfTicket? ticket = await apiConnection.SendQueryAsync<WfTicket>(RequestQueries.getTicketById, new { id = ticketId });
            if (ticket?.Tasks == null)
            {
                return 0;
            }

            using IDisposable operationScope = RulePositioningOperationScope.Begin();
            using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(
                RulePositioningOperationScope.GetDeadline(RetryTimeLimit), cancellationToken);
            int attempted = 0;
            foreach (WfReqTask reqTask in ticket.Tasks)
            {
                foreach (WfImplTask implTask in reqTask.ImplementationTasks.Where(implTask => implTaskIds.Contains(implTask.Id)))
                {
                    RulePositioningWorkflowOutcome outcome = await positioningCaller.CalculateAndPersistAsync(reqTask, implTask, stop.Token);
                    ++attempted;
                    LogGivingUp(implTask, outcome);
                }
            }
            return attempted;
        }

        /// <summary>Logs a task whose last allowed attempt timed out, as it is not retried any more.</summary>
        private static void LogGivingUp(WfImplTask implTask, RulePositioningWorkflowOutcome outcome)
        {
            if (outcome.Status == RulePositioningWorkflowStatus.TimedOut && implTask.RulePositioningAttempts + 1 >= RulePositioningTaskStatus.kMaxAttempts)
            {
                Log.WriteWarning(kLogTitle, $"The rule position of implementation task {implTask.Id} could not be calculated in " +
                    $"{RulePositioningTaskStatus.kMaxAttempts} attempts and is not retried any more; its new rule is not written to the firewall automatically.");
            }
        }

        /// <summary>Implementation task waiting for its rule position, with the ticket of its request task.</summary>
        internal sealed class AwaitingImplTask
        {
            /// <summary>Id of the implementation task.</summary>
            [JsonProperty("id"), JsonPropertyName("id")]
            public long Id { get; set; }

            /// <summary>Request task of the implementation task.</summary>
            [JsonProperty("reqtask"), JsonPropertyName("reqtask")]
            public AwaitingReqTask? ReqTask { get; set; }
        }

        /// <summary>Ticket reference of a request task.</summary>
        internal sealed class AwaitingReqTask
        {
            /// <summary>Id of the ticket.</summary>
            [JsonProperty("ticket_id"), JsonPropertyName("ticket_id")]
            public long TicketId { get; set; }
        }
    }
}
