using System.Text.Json.Serialization;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Data.RulePositioning;
using FWO.Data.Workflow;
using FWO.Logging;
using FWO.Services.RulePositioning;
using FWO.Services.Workflow;
using Newtonsoft.Json;

namespace FWO.Middleware.Server.Services
{
    /// <summary>
    /// Calculates the rule positions that a workflow operation could not finish: positions that timed out, and attempts
    /// the middleware stopped during. One run handles a bounded number of implementation tasks, ticket by ticket. It
    /// reads a ticket only while holding its lock, so that it never reads a ticket that a workflow action request is
    /// changing, and releases the lock before the calculation, so that workflow actions do not wait for it.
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
        private readonly bool considerBundling;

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
        /// <param name="considerBundling">
        /// Whether bundles are considered, see the workflow setting: the implementation tasks of a bundle are then positioned
        /// for all its request tasks, as when they were created.
        /// </param>
        public RulePositioningRetryRunner(ApiConnection apiConnection, IRulePositioningWorkflowCaller positioningCaller,
            WorkflowTicketLocks ticketLocks, TimeSpan operationTimeLimit, TimeProvider? timeProvider = null, bool considerBundling = false)
        {
            this.apiConnection = apiConnection;
            this.positioningCaller = positioningCaller;
            this.ticketLocks = ticketLocks;
            this.timeProvider = timeProvider ?? TimeProvider.System;
            this.considerBundling = considerBundling;
            TimeSpan retryTimeLimit = operationTimeLimit * kRetryTimeLimitFactor;
            RetryTimeLimit = retryTimeLimit < kMaximumRetryTimeLimit ? retryTimeLimit : kMaximumRetryTimeLimit;
        }

        /// <summary>
        /// A pending attempt older than this has ended without recording its result, e.g. because the middleware stopped.
        /// No attempt runs longer than the time limit of a retry, which is at least the one of a workflow operation.
        /// </summary>
        internal TimeSpan StalePendingAge => RetryTimeLimit + kPendingMargin;

        /// <summary>
        /// Retries the positioning of the implementation tasks that wait for it. Tasks the retry cannot handle are given
        /// up, so that they do not stay at the head of the queue.
        /// </summary>
        /// <param name="cancellationToken">Stops the run; a calculation it stops is recorded as timed out.</param>
        /// <returns>Number of implementation tasks whose positioning was attempted.</returns>
        public async Task<int> Run(CancellationToken cancellationToken)
        {
            DateTime staleBefore = timeProvider.GetUtcNow().UtcDateTime - StalePendingAge;
            List<AwaitingImplTask> awaitingTasks = await apiConnection.SendQueryAsync<List<AwaitingImplTask>>(
                RequestQueries.getImplTasksAwaitingRulePositioning,
                new { staleBefore, maxAttempts = RulePositioningTaskStatus.kMaxAttempts, limit = kMaxTasksPerRun });
            foreach (AwaitingImplTask taskWithoutTicket in awaitingTasks.Where(task => !HasTicket(task)))
            {
                await GiveUp(taskWithoutTicket.Id, taskWithoutTicket.Target, "has no ticket");
            }

            int attempted = 0;
            foreach (IGrouping<long, AwaitingImplTask> ticketTasks in awaitingTasks.Where(HasTicket).GroupBy(task => task.ReqTask!.TicketId))
            {
                cancellationToken.ThrowIfCancellationRequested();
                attempted += await RetryTicket(ticketTasks.Key, ticketTasks.ToDictionary(task => task.Id, task => task.Target), cancellationToken);
            }
            return attempted;
        }

        /// <summary>Checks whether the request task of an awaiting implementation task belongs to a ticket.</summary>
        private static bool HasTicket(AwaitingImplTask task) => task.ReqTask?.TicketId > 0;

        /// <summary>Retries the waiting tasks of one ticket within one time limit, if the ticket is not busy.</summary>
        /// <param name="ticketId">Ticket of the tasks.</param>
        /// <param name="awaitingTargets">Gateway and management of each waiting implementation task, by task id.</param>
        /// <param name="cancellationToken">Stops the run.</param>
        private async Task<int> RetryTicket(long ticketId, Dictionary<long, RulePositioningTarget> awaitingTargets, CancellationToken cancellationToken)
        {
            List<(WfReqTask ReqTask, WfImplTask ImplTask)>? tasksToRetry = await LoadTasksToRetry(ticketId, awaitingTargets);
            if (tasksToRetry == null)
            {
                return 0;
            }

            using IDisposable operationScope = RulePositioningOperationScope.Begin();
            using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(
                RulePositioningOperationScope.GetDeadline(RetryTimeLimit), cancellationToken);
            int attempted = 0;
            foreach ((WfReqTask reqTask, WfImplTask implTask) in tasksToRetry)
            {
                RulePositioningWorkflowOutcome outcome = await positioningCaller.CalculateAndPersistAsync(reqTask, implTask, stop.Token);
                if (outcome.Status == RulePositioningWorkflowStatus.NotApplicable)
                {
                    await GiveUp(implTask.Id, RulePositioningTarget.Of(implTask), "does not need a rule position any more");
                    continue;
                }
                ++attempted;
                LogGivingUp(implTask, outcome);
            }
            return attempted;
        }

        /// <summary>
        /// Loads the waiting tasks of a ticket while holding its lock, so that the snapshot is not taken while a workflow
        /// action changes the ticket. Each task gets the request-task context it was created for, a merged bundle task if
        /// it implements a bundle. Gives up the tasks that are not part of the ticket any more. The lock is released
        /// before the calculation, which may take up to <see cref="RetryTimeLimit"/>: a workflow action on the ticket must
        /// not wait for it. A planner may change the gateway or management of a task meanwhile, which does not take the
        /// lock either. The calculation therefore writes the positioning columns only while the task still has the gateway
        /// and management it was loaded with; the change itself discards the position and makes the task wait for a new
        /// calculation. The retry job does not run concurrently with itself.
        /// </summary>
        /// <returns>The tasks to retry with their request task, or null if a workflow action holds the ticket lock.</returns>
        private async Task<List<(WfReqTask ReqTask, WfImplTask ImplTask)>?> LoadTasksToRetry(long ticketId, Dictionary<long, RulePositioningTarget> awaitingTargets)
        {
            using IDisposable? ticketLock = ticketLocks.TryAcquireImmediately(ticketId, kTicketLockOwner);
            if (ticketLock == null)
            {
                Log.WriteDebug(kLogTitle, $"Ticket {ticketId} is currently processed by a workflow action request; its rule positions are retried in the next run.");
                return null;
            }

            WfTicket? ticket = await apiConnection.SendQueryAsync<WfTicket>(RequestQueries.getTicketById, new { id = ticketId });
            List<(WfReqTask ReqTask, WfImplTask ImplTask)> tasksToRetry = [.. (ticket?.Tasks ?? [])
                .SelectMany(reqTask => reqTask.ImplementationTasks
                    .Where(implTask => awaitingTargets.ContainsKey(implTask.Id))
                    .Select(implTask => (ResolveRequestTask(ticket!, reqTask, implTask), implTask)))];
            foreach (long missingImplTaskId in awaitingTargets.Keys.Except(tasksToRetry.Select(task => task.ImplTask.Id)))
            {
                await GiveUp(missingImplTaskId, awaitingTargets[missingImplTaskId], $"is not part of ticket {ticketId}");
            }
            return tasksToRetry;
        }

        /// <summary>
        /// Resolves the request-task context of an implementation task the same way as the workflow does when it creates
        /// it; the request task holding it if the context cannot be resolved, which the calculation then refuses.
        /// </summary>
        private WfReqTask ResolveRequestTask(WfTicket ticket, WfReqTask holdingReqTask, WfImplTask implTask)
        {
            return WfHandler.ResolveRulePositioningRequestTask(ticket, implTask, considerBundling) ?? holdingReqTask;
        }

        /// <summary>
        /// Marks a task the retry cannot handle as failed, so that it is not selected again, unless its gateway or
        /// management was changed in the meantime.
        /// </summary>
        private async Task GiveUp(long implTaskId, RulePositioningTarget target, string reason)
        {
            Log.WriteWarning(kLogTitle, $"Implementation task {implTaskId} {reason}; its rule position is not retried any more.");
            if (!await positioningCaller.RecordNotRetriedAsync(implTaskId, target))
            {
                Log.WriteWarning(kLogTitle, $"The end of the rule positioning retries of implementation task {implTaskId} could not be recorded.");
            }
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

            /// <summary>Gateway of the implementation task; null if it has none.</summary>
            [JsonProperty("device_id"), JsonPropertyName("device_id")]
            public int? DeviceId { get; set; }

            /// <summary>Management of the implementation task; null if it has none.</summary>
            [JsonProperty("mgm_id"), JsonPropertyName("mgm_id")]
            public int? ManagementId { get; set; }

            /// <summary>Gateway and management the task waits for its position for.</summary>
            internal RulePositioningTarget Target => new(DeviceId, ManagementId);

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
