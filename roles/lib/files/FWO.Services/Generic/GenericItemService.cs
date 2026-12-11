using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics.Exceptions;
using FWO.Data.Generic;

namespace FWO.Services.Generic
{
    /// <summary>
    /// Reads generic (non-firewall) config items, their device type key configuration and recertifications.
    /// All lists are read in pages and capped, so a huge rule base cannot exhaust memory.
    /// </summary>
    public class GenericItemService(ApiConnection apiConnection)
    {
        /// <summary>
        /// Elements per API call when no other page size is given.
        /// </summary>
        public const int kDefaultPageSize = 1000;

        /// <summary>
        /// Maximum number of elements read for one list.
        /// </summary>
        public const int kMaxElements = 200000;

        /// <summary>
        /// Upper bound of a requested page size.
        /// </summary>
        public const int kMaxPageSize = 10000;

        private readonly ApiConnection apiConnection = apiConnection;

        /// <summary>
        /// Key configurations of all generic device types.
        /// </summary>
        public async Task<List<GenericKeyConfig>> GetKeyConfigs()
        {
            return await apiConnection.SendQueryAsync<List<GenericKeyConfig>>(GenericQueries.getGenericKeyConfigs);
        }

        /// <summary>
        /// Managements of generic device types the user may see.
        /// </summary>
        public async Task<List<GenericItemManagement>> GetGenericManagements(List<GenericKeyConfig> keyConfigs)
        {
            if (keyConfigs.Count == 0)
            {
                return [];
            }
            List<int> devTypIds = [.. keyConfigs.Select(keyConfig => keyConfig.DevTypId)];
            return await apiConnection.SendQueryAsync<List<GenericItemManagement>>(GenericQueries.getGenericManagements, new { devTypIds });
        }

        /// <summary>
        /// Active config items of the given managements, optionally restricted to some owners.
        /// </summary>
        public async Task<List<GenericConfigItem>> GetItems(List<int> mgmIds, List<int>? ownerIds = null, int pageSize = kDefaultPageSize)
        {
            if (mgmIds.Count == 0 || ownerIds is { Count: 0 })
            {
                return [];
            }
            return ownerIds == null
                ? await FetchAll<GenericConfigItem>(GenericQueries.getGenericConfigItems, pageSize,
                    (limit, offset) => new { mgmIds, limit, offset })
                : await FetchAll<GenericConfigItem>(GenericQueries.getGenericConfigItemsOfOwners, pageSize,
                    (limit, offset) => new { mgmIds, ownerIds, limit, offset });
        }

        /// <summary>
        /// Latest recertification decision of each item of the given managements (one row per item, not the whole
        /// append-only history).
        /// </summary>
        public async Task<List<GenericRecertification>> GetLatestRecertifications(List<int> mgmIds, int pageSize = kDefaultPageSize)
        {
            if (mgmIds.Count == 0)
            {
                return [];
            }
            return await FetchAll<GenericRecertification>(GenericQueries.getLatestGenericRecertifications, pageSize,
                (limit, offset) => new { mgmIds, limit, offset });
        }

        /// <summary>
        /// Owners and generic device types the given owner responsibles (the user's JWT claim) may recertify.
        /// </summary>
        public async Task<List<GenericRecertResponsible>> GetRecertScope(List<int> responsibleIds)
        {
            if (responsibleIds.Count == 0)
            {
                return [];
            }
            return await apiConnection.SendQueryAsync<List<GenericRecertResponsible>>(GenericQueries.getGenericRecertScope, new { responsibleIds });
        }

        /// <summary>
        /// Active config items with their latest recertification decision and due date.
        /// </summary>
        /// <param name="mgmIds">Managements whose items are read.</param>
        /// <param name="ownerIds">Owners whose items are read; null for all owners.</param>
        /// <param name="initialRecertPeriodDays">Days after first seen an item without decision is due.</param>
        /// <param name="recertPeriodDays">Days after a recertification an item is due again, if its owner has no own interval.</param>
        /// <param name="pageSize">Elements per API call.</param>
        public async Task<List<GenericConfigItem>> GetItemsWithRecertState(List<int> mgmIds, List<int>? ownerIds,
            int initialRecertPeriodDays, int recertPeriodDays, int pageSize = kDefaultPageSize)
        {
            List<GenericConfigItem> items = await GetItems(mgmIds, ownerIds, pageSize);
            if (items.Count > 0)
            {
                List<int> itemMgmIds = [.. items.Select(item => item.MgmId).Distinct()];
                List<GenericRecertification> latestDecisions = await GetLatestRecertifications(itemMgmIds, pageSize);
                GenericRecertCalculator.ApplyRecertifications(items, latestDecisions, initialRecertPeriodDays, recertPeriodDays);
            }
            return items;
        }

        private async Task<List<T>> FetchAll<T>(string query, int pageSize, Func<int, int, object> buildVariables)
        {
            int limit = Math.Clamp(pageSize, 1, kMaxPageSize);
            List<T> result = [];
            int offset = 0;
            while (true)
            {
                List<T> page = await apiConnection.SendQueryAsync<List<T>>(query, buildVariables(limit, offset));
                result.AddRange(page);
                if (page.Count < limit)
                {
                    return result;
                }
                if (result.Count >= kMaxElements)
                {
                    throw new CollectionLimitExceededException(kMaxElements);
                }
                offset += limit;
            }
        }
    }
}
