using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Data.Flow;

namespace FWO.Services.Flow
{
    /// <summary>
    /// Requests to synchronize the flow data of managements again although no import is pending (flow.sync_request),
    /// e.g. after a manual mapping in Settings > Flow. Saving a mapping only records a request; the middleware starts
    /// the sync once no mapping was saved for a while (<see cref="FlowSyncRequestTiming"/>), so that a series of
    /// mappings leads to one sync.
    /// </summary>
    public static class FlowSyncRequestService
    {
        /// <summary>
        /// Records a request for each management. An existing request keeps its first request time, so it is handled
        /// at the latest <see cref="FlowSyncRequestTiming.kMaxWait"/> after the first request.
        /// </summary>
        /// <param name="apiConnection">GraphQL API connection.</param>
        /// <param name="managementIds">Managements whose flow data is to be synchronized again.</param>
        /// <param name="runNow">True to skip the wait, e.g. when the admin asks to update the flow data now.</param>
        public static async Task RequestAsync(ApiConnection apiConnection, IEnumerable<int> managementIds, bool runNow = false)
        {
            DateTime nowUtc = DateTime.UtcNow;
            List<object> requests = [.. managementIds.Distinct().Select(managementId => new
            {
                mgm_id = managementId,
                first_requested_at = nowUtc,
                last_requested_at = nowUtc,
                run_now = runNow
            })];
            if (requests.Count == 0)
            {
                return;
            }
            string mutation = runNow ? FlowMutations.requestFlowSyncNow : FlowMutations.requestFlowSync;
            await apiConnection.SendQueryAsync<MutationResult>(mutation, new { requests });
        }

        /// <summary>
        /// Returns all open requests.
        /// </summary>
        public static async Task<List<FlowSyncRequest>> GetRequestsAsync(ApiConnection apiConnection)
        {
            return await apiConnection.SendQueryAsync<List<FlowSyncRequest>>(FlowQueries.getFlowSyncRequests) ?? [];
        }

        /// <summary>
        /// Removes the requests of the managements that were not renewed after the given time. A request saved while
        /// the sync was running stays and leads to one more sync.
        /// </summary>
        /// <param name="apiConnection">GraphQL API connection.</param>
        /// <param name="managementIds">Managements whose requests were handled.</param>
        /// <param name="handledUntilUtc">Start of the sync that handled the requests.</param>
        public static async Task CompleteAsync(ApiConnection apiConnection, IEnumerable<int> managementIds, DateTime handledUntilUtc)
        {
            List<int> mgmIds = [.. managementIds.Distinct()];
            if (mgmIds.Count == 0)
            {
                return;
            }
            await apiConnection.SendQueryAsync<MutationResult>(FlowQueries.deleteFlowSyncRequests, new { mgmIds, handledUntil = handledUntilUtc });
        }
    }
}
