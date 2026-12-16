using FWO.Data;
using FWO.Data.Flow;

namespace FWO.Services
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

        /// <summary>True if flow object names are taken from the configured management ranking.</summary>
        public bool UseManagementNamesForFlow { get; private init; }

        /// <summary>True if the run has nothing to do.</summary>
        public bool IsEmpty => ManagementIdsToSync.Count == 0;

        /// <summary>
        /// Builds the plan of a run.
        /// </summary>
        /// <param name="mode">What the run works on.</param>
        /// <param name="pendingImports">Imports whose flow sync is pending.</param>
        /// <param name="requestedManagementIds">Managements with a due re-sync request.</param>
        /// <param name="superMgmMappings">Sub-managements per super-management.</param>
        /// <param name="managementRankingConfig">Configured management ranking for flow object names.</param>
        public static FlowSyncRunPlan Build(FlowSyncRunMode mode, IEnumerable<ImportControl> pendingImports, IEnumerable<int> requestedManagementIds,
            IEnumerable<SuperMgmToMgmsMapping> superMgmMappings, string managementRankingConfig)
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

            List<int> configuredRanking = FlowNamingHelper.ParseManagementRanking(managementRankingConfig);
            bool useManagementNamesForFlow = configuredRanking.Count > 0;
            managementIdsToSync = OrderManagements(managementIdsToSync, configuredRanking, superMgmToSubMgmIds);

            return new FlowSyncRunPlan
            {
                PendingImportsByManagement = pendingImportsByManagement,
                RequestedManagementIds = requestedIds,
                SuperMgmToSubMgmIds = superMgmToSubMgmIds,
                ManagementIdsToSync = managementIdsToSync,
                UseManagementNamesForFlow = useManagementNamesForFlow
            };
        }

        /// <summary>
        /// Orders the managements by the configured naming ranking, if any, and synchronizes sub-managements last.
        /// </summary>
        private static List<int> OrderManagements(List<int> managementIds, List<int> configuredRanking, Dictionary<int, List<int>> superMgmToSubMgmIds)
        {
            HashSet<int> allSubManagementIds = [.. superMgmToSubMgmIds.Values.SelectMany(subMgmIds => subMgmIds)];
            List<int> ordered = managementIds;
            if (configuredRanking.Count > 0)
            {
                List<int> preferredRanking = FlowNamingHelper.NormalizeManagementRanking(configuredRanking, managementIds);
                Dictionary<int, int> rankingPositions = preferredRanking
                    .Select((managementId, index) => new { managementId, index })
                    .ToDictionary(item => item.managementId, item => item.index);
                ordered = [.. ordered.OrderBy(mgmId => rankingPositions.GetValueOrDefault(mgmId, int.MaxValue))];
            }
            return [.. ordered.OrderBy(allSubManagementIds.Contains)];
        }
    }
}
