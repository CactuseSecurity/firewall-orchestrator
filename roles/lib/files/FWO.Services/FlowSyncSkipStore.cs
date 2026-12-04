using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Data;
using FWO.Data.Flow;
using FWO.Logging;

namespace FWO.Services
{
    /// <summary>
    /// Stores the objects that keep rules of a management out of the flow data (flow.sync_skip_cause with the blocked
    /// rules in flow.sync_skip_cause_rule), so that Settings > Flow can list them. Each sync replaces the rows of the
    /// synced management in one mutation, i.e. in one transaction.
    /// </summary>
    internal sealed class FlowSyncSkipStore(ApiConnection apiConnection)
    {
        private const string kLogTitle = "Flow sync";

        /// <summary>
        /// Replaces the stored skip causes of the management with those of the report.
        /// A failure is logged and does not interrupt the flow sync.
        /// </summary>
        /// <param name="mgmId">Management of the blocked rules.</param>
        /// <param name="report">Skip report of the rules of this management.</param>
        /// <returns>True if the management had stored skip causes before, false if not, null if the write failed.</returns>
        public async Task<bool?> ReplaceAsync(int mgmId, FlowSyncSkipReport report)
        {
            try
            {
                List<FlowSyncSkipCauseInsert> causes = report.BuildSkipCauseInserts(mgmId);
                MutationResult deleted = await apiConnection.SendQueryAsync<MutationResult>(FlowQueries.replaceFlowSyncSkipCauses, new { mgmId, causes });
                return deleted.AffectedRows > 0;
            }
            catch (Exception exception)
            {
                Log.WriteError(kLogTitle, $"Could not store the objects that keep rules of management {mgmId} out of the flow data.", exception);
                return null;
            }
        }
    }
}
