using FWO.Data;
using FWO.Data.Flow;

namespace FWO.Services.Flow
{
    /// <summary>
    /// What a flow sync run works on.
    /// </summary>
    public enum FlowSyncRunMode
    {
        /// <summary>Managements with pending imports and due re-sync requests (scheduled and manual runs).</summary>
        ImportsAndRequests,
        /// <summary>Only managements with due re-sync requests, and their pending imports (the frequent request check).</summary>
        RequestsOnly
    }

    /// <summary>
    /// Decides which managements a flow sync run synchronizes, in which order, and which pending imports and
    /// re-sync requests it completes.
    /// </summary>
    internal sealed class FlowSyncRunPlan
    {
        /// <summary>Newest pending import per management, marked as done once the management is synchronized.</summary>
        public List<(int MgmId, long MaxImportId)> PendingImportsByManagement { get; private init; } = [];

        /// <summary>Managements with a due re-sync request.</summary>
        public List<int> RequestedManagementIds { get; private init; } = [];

        /// <summary>Sub-managements per super-management.</summary>
        public Dictionary<int, List<int>> SuperMgmToSubMgmIds { get; private init; } = [];

        /// <summary>Managements to synchronize, in the order of synchronization.</summary>
        public List<int> ManagementIdsToSync { get; private init; } = [];

        /// <summary>True if the run has nothing to do.</summary>
        public bool IsEmpty => ManagementIdsToSync.Count == 0;

        /// <summary>
        /// Builds the plan of a run.
        /// </summary>
        /// <param name="mode">What the run works on.</param>
        /// <param name="pendingImports">Imports whose flow sync is pending.</param>
        /// <param name="requestedManagementIds">Managements with a due re-sync request.</param>
        /// <param name="superMgmMappings">Sub-managements per super-management.</param>
        public static FlowSyncRunPlan Build(FlowSyncRunMode mode, IEnumerable<ImportControl> pendingImports, IEnumerable<int> requestedManagementIds,
            IEnumerable<SuperMgmToMgmsMapping> superMgmMappings)
        {
            List<int> requestedIds = [.. requestedManagementIds.Distinct()];
            List<(int MgmId, long MaxImportId)> pendingImportsByManagement = [.. pendingImports
                .Where(import => import.MgmId.HasValue)
                .Where(import => mode == FlowSyncRunMode.ImportsAndRequests || requestedIds.Contains(import.MgmId!.Value))
                .GroupBy(import => import.MgmId!.Value)
                .Select(group => (group.Key, group.Max(import => import.ControlId)))];

            Dictionary<int, List<int>> superMgmToSubMgmIds = superMgmMappings.ToDictionary(mgm => mgm.SuperMgmId, mgm => mgm.SubMgmIds.Select(sub => sub.MgmId).ToList());
            List<int> directManagementIds = [.. pendingImportsByManagement.Select(import => import.MgmId).Concat(requestedIds).Distinct()];
            List<int> managementIdsToSync = [.. directManagementIds
                .Concat(directManagementIds.SelectMany(mgmId => superMgmToSubMgmIds.GetValueOrDefault(mgmId, [])))
                .Distinct()];

            managementIdsToSync = OrderManagements(managementIdsToSync, superMgmToSubMgmIds);

            return new FlowSyncRunPlan
            {
                PendingImportsByManagement = pendingImportsByManagement,
                RequestedManagementIds = requestedIds,
                SuperMgmToSubMgmIds = superMgmToSubMgmIds,
                ManagementIdsToSync = managementIdsToSync
            };
        }

        /// <summary>
        /// Synchronizes sub-managements after all other managements, so that the flow objects of the global objects of
        /// their super-management exist. The naming ranking does not influence the order: flow objects are named after
        /// all managements of the run are synchronized (<see cref="FlowNaming"/>).
        /// </summary>
        private static List<int> OrderManagements(List<int> managementIds, Dictionary<int, List<int>> superMgmToSubMgmIds)
        {
            HashSet<int> allSubManagementIds = [.. superMgmToSubMgmIds.Values.SelectMany(subMgmIds => subMgmIds)];
            return [.. managementIds.OrderBy(allSubManagementIds.Contains)];
        }
    }
}
