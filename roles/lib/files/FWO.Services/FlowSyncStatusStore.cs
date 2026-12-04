using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Logging;

namespace FWO.Services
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
        public async Task MarkStartedAsync(int mgmId, DateTime startedAtUtc)
        {
            try
            {
                await apiConnection.SendQueryAsync<object>(FlowQueries.setFlowSyncStarted, new { mgmId, startedAt = startedAtUtc });
            }
            catch (Exception exception)
            {
                Log.WriteWarning(kLogTitle, $"Could not record the start of the flow sync of management {mgmId}: {exception.Message}");
            }
        }

        /// <summary>
        /// Records the end of the sync of a management. A failure is logged and does not interrupt the flow sync.
        /// </summary>
        public async Task MarkFinishedAsync(int mgmId, DateTime finishedAtUtc, bool succeeded)
        {
            try
            {
                await apiConnection.SendQueryAsync<object>(FlowQueries.setFlowSyncFinished, new { mgmId, finishedAt = finishedAtUtc, succeeded });
            }
            catch (Exception exception)
            {
                Log.WriteWarning(kLogTitle, $"Could not record the end of the flow sync of management {mgmId}: {exception.Message}");
            }
        }
    }
}
