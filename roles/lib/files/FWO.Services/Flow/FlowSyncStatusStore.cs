using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Logging;

namespace FWO.Services.Flow
{
    /// <summary>
    /// Records when the flow data of a management was last synchronized (flow.sync_status), so that Settings > Flow can
    /// show whether a requested update is still running and when it finished.
    /// </summary>
    internal sealed class FlowSyncStatusStore(ApiConnection apiConnection)
    {
        private const string kLogTitle = "Flow sync";

        /// <summary>
        /// Records the start of the sync of a management. A failure is logged and does not interrupt the flow sync.
        /// </summary>
        public Task MarkStartedAsync(int mgmId, DateTime startedAtUtc)
        {
            return TrySendAsync(FlowQueries.setFlowSyncStarted, new { mgmId, startedAt = startedAtUtc },
                $"Could not record the start of the flow sync of management {mgmId}");
        }

        /// <summary>
        /// Records the end of the sync of a management. A failure is logged and does not interrupt the flow sync.
        /// </summary>
        public Task MarkFinishedAsync(int mgmId, DateTime finishedAtUtc, bool succeeded)
        {
            return TrySendAsync(FlowQueries.setFlowSyncFinished, new { mgmId, finishedAt = finishedAtUtc, succeeded },
                $"Could not record the end of the flow sync of management {mgmId}");
        }

        private async Task TrySendAsync(string mutation, object variables, string failureText)
        {
            try
            {
                await apiConnection.SendQueryAsync<object>(mutation, variables);
            }
            catch (Exception exception)
            {
                Log.WriteWarning(kLogTitle, $"{failureText}: {exception.Message}");
            }
        }
    }
}
