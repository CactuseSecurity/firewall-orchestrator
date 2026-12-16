namespace FWO.Data.Flow
{
    /// <summary>
    /// State of a requested or running update of the flow data of a management.
    /// </summary>
    public enum FlowSyncUpdateState
    {
        /// <summary>The update is requested and waits until no mapping was saved for a while.</summary>
        Waiting,
        /// <summary>The flow sync of the management is running.</summary>
        Running
    }

    /// <summary>
    /// A requested or running update of the flow data of a management.
    /// </summary>
    public class FlowSyncPendingUpdate
    {
        /// <summary>The management.</summary>
        public int ManagementId { get; init; }

        /// <summary>Waiting or running.</summary>
        public FlowSyncUpdateState State { get; init; }

        /// <summary>When a waiting update is due, or when a running update started (UTC).</summary>
        public DateTime TimeUtc { get; init; }
    }

    /// <summary>
    /// Progress of the flow data updates, as shown above the objects that keep rules out of the flow data: which
    /// managements wait for or run an update, when the last update finished, and which managements failed.
    /// </summary>
    public class FlowSyncProgress
    {
        /// <summary>
        /// A sync that started longer ago is not shown as running: the middleware was probably stopped during the sync.
        /// </summary>
        public static readonly TimeSpan kMaxRunningTime = TimeSpan.FromHours(1);

        /// <summary>Waiting and running updates, the running ones first.</summary>
        public List<FlowSyncPendingUpdate> PendingUpdates { get; init; } = [];

        /// <summary>End of the most recent sync of any management (UTC).</summary>
        public DateTime? LastFinishedUtc { get; init; }

        /// <summary>Managements whose last sync failed.</summary>
        public List<int> FailedManagementIds { get; init; } = [];

        /// <summary>True while an update waits or runs.</summary>
        public bool IsUpdating => PendingUpdates.Count > 0;

        /// <summary>
        /// Combines the open requests and the recorded syncs. A request is running once the sync of its management
        /// started after the request; a request saved during a sync waits for the next one.
        /// </summary>
        /// <param name="requests">Open re-sync requests.</param>
        /// <param name="statuses">Recorded syncs per management.</param>
        /// <param name="nowUtc">Current time (UTC).</param>
        public static FlowSyncProgress Build(IEnumerable<FlowSyncRequest> requests, IEnumerable<FlowSyncStatus> statuses, DateTime nowUtc)
        {
            Dictionary<int, FlowSyncStatus> statusByManagement = statuses
                .GroupBy(status => status.ManagementId)
                .ToDictionary(group => group.Key, group => group.First());
            List<FlowSyncPendingUpdate> pendingUpdates = [];
            HashSet<int> requestedManagementIds = [];
            foreach (FlowSyncRequest request in requests)
            {
                requestedManagementIds.Add(request.ManagementId);
                FlowSyncStatus? status = statusByManagement.GetValueOrDefault(request.ManagementId);
                pendingUpdates.Add(IsRunningSince(status, request.LastRequestedAt.ToUniversalTime(), nowUtc)
                    ? CreateRunning(status!)
                    : new FlowSyncPendingUpdate
                    {
                        ManagementId = request.ManagementId,
                        State = FlowSyncUpdateState.Waiting,
                        TimeUtc = FlowSyncRequestTiming.GetDueTimeUtc(request)
                    });
            }
            // syncs after an import run without a request
            pendingUpdates.AddRange(statusByManagement.Values
                .Where(status => !requestedManagementIds.Contains(status.ManagementId) && IsRunningSince(status, DateTime.MinValue, nowUtc))
                .Select(CreateRunning));

            List<DateTime> finishTimes = [.. statusByManagement.Values
                .Where(status => status.LastFinishedAt != null)
                .Select(status => status.LastFinishedAt!.Value.ToUniversalTime())];
            return new FlowSyncProgress
            {
                PendingUpdates = [.. pendingUpdates
                    .OrderBy(update => update.State == FlowSyncUpdateState.Running ? 0 : 1)
                    .ThenBy(update => update.TimeUtc)
                    .ThenBy(update => update.ManagementId)],
                LastFinishedUtc = finishTimes.Count > 0 ? finishTimes.Max() : null,
                FailedManagementIds = [.. statusByManagement.Values
                    .Where(status => status.LastSucceeded == false && !status.IsRunning)
                    .Select(status => status.ManagementId)
                    .Order()]
            };
        }

        private static bool IsRunningSince(FlowSyncStatus? status, DateTime notBeforeUtc, DateTime nowUtc)
        {
            if (status == null || !status.IsRunning)
            {
                return false;
            }
            DateTime startedUtc = status.LastStartedAt!.Value.ToUniversalTime();
            return startedUtc >= notBeforeUtc && startedUtc > nowUtc - kMaxRunningTime;
        }

        private static FlowSyncPendingUpdate CreateRunning(FlowSyncStatus status)
        {
            return new FlowSyncPendingUpdate
            {
                ManagementId = status.ManagementId,
                State = FlowSyncUpdateState.Running,
                TimeUtc = status.LastStartedAt!.Value.ToUniversalTime()
            };
        }
    }
}
