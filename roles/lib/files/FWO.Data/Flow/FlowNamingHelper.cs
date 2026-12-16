using System.Text.Json;

namespace FWO.Data.Flow
{
    /// <summary>
    /// Reads, normalizes and writes the management ranking that decides which management names a flow object.
    /// </summary>
    public static class FlowNamingHelper
    {
        /// <summary>
        /// Parses the configured ranking of management ids.
        /// Invalid or empty values are treated as an empty ranking.
        /// </summary>
        public static List<int> ParseManagementRanking(string? serializedRanking)
        {
            if (string.IsNullOrWhiteSpace(serializedRanking))
            {
                return [];
            }

            try
            {
                return JsonSerializer.Deserialize<List<int>>(serializedRanking)?
                    .Where(managementId => managementId > 0)
                    .Distinct()
                    .ToList() ?? [];
            }
            catch (JsonException)
            {
                return [];
            }
        }

        /// <summary>
        /// Builds the effective ranking of the available managements: first the managements of the saved ranking in its
        /// order, then all other available managements by ascending id. Without a saved ranking this is the order by id,
        /// so a newly added management ranks last. Settings > Flow > General and the flow naming both use it.
        /// </summary>
        public static List<int> NormalizeManagementRanking(IEnumerable<int>? preferredManagementRanking, IEnumerable<int> availableManagementIds)
        {
            List<int> availableManagementIdsList = [.. availableManagementIds.Where(managementId => managementId > 0).Distinct().Order()];
            HashSet<int> availableManagementIdSet = [.. availableManagementIdsList];
            List<int> normalizedRanking = [];
            HashSet<int> seenManagementIds = [];

            foreach (int managementId in preferredManagementRanking ?? [])
            {
                if (availableManagementIdSet.Contains(managementId) && seenManagementIds.Add(managementId))
                {
                    normalizedRanking.Add(managementId);
                }
            }

            foreach (int managementId in availableManagementIdsList)
            {
                if (seenManagementIds.Add(managementId))
                {
                    normalizedRanking.Add(managementId);
                }
            }

            return normalizedRanking;
        }

        /// <summary>
        /// Serializes a ranking of management ids.
        /// </summary>
        public static string SerializeManagementRanking(IEnumerable<int>? managementRanking)
        {
            return JsonSerializer.Serialize((managementRanking ?? []).Where(managementId => managementId > 0).Distinct().ToList());
        }
    }
}
