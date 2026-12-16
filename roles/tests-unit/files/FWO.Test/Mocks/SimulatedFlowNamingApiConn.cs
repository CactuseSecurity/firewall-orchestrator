using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Data;
using FWO.Data.Flow;

namespace FWO.Test.Mocks
{
    /// <summary>
    /// Answers the naming queries and name updates of <c>FlowNaming</c> from a list of naming candidates per query, and
    /// the few other queries of Settings > Flow > General. Records the names written.
    /// </summary>
    internal sealed class SimulatedFlowNamingApiConn : SimulatedApiConnection
    {
        private static readonly HashSet<string> kUpdateMutations =
        [
            FlowMutations.updateFlowNwObjects,
            FlowMutations.updateFlowNwGroups,
            FlowMutations.updateFlowSvcObjects,
            FlowMutations.updateFlowSvcGroups,
            FlowMutations.updateFlowTimeObjects
        ];

        public Dictionary<string, List<FlowNamingCandidate>> CandidatesByQuery { get; } = [];
        public List<(string Mutation, long Id, string Name)> Updates { get; } = [];
        public List<Management> Managements { get; } = [];

        /// <summary>Flow objects renamed by someone else in the meantime: their update affects no row.</summary>
        public HashSet<long> ChangedMeanwhile { get; } = [];

        public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
        {
            if (CandidatesByQuery.TryGetValue(query, out List<FlowNamingCandidate>? candidates))
            {
                return Task.FromResult((QueryResponseType)(object)candidates);
            }
            if (query.StartsWith("query getFlow", StringComparison.Ordinal) && query.Contains("NamingCandidates", StringComparison.Ordinal))
            {
                return Task.FromResult((QueryResponseType)(object)new List<FlowNamingCandidate>());
            }
            if (kUpdateMutations.Contains(query))
            {
                return Task.FromResult((QueryResponseType)(object)RecordUpdates(query, variables));
            }
            if (query == FlowQueries.getFlowSelectableManagements)
            {
                return Task.FromResult((QueryResponseType)(object)Managements);
            }
            if (query == ConfigQueries.upsertConfigItems)
            {
                return Task.FromResult((QueryResponseType)new object());
            }
            throw new InvalidOperationException($"Unexpected query: {query}");
        }

        private List<MutationResult> RecordUpdates(string mutation, object? variables)
        {
            List<object> updates = (List<object>)(variables?.GetType().GetProperty("updates")?.GetValue(variables)
                ?? throw new InvalidOperationException("Missing updates."));
            List<MutationResult> results = [];
            foreach (object update in updates)
            {
                Dictionary<string, object> where = (Dictionary<string, object>)(update.GetType().GetProperty("where")?.GetValue(update)
                    ?? throw new InvalidOperationException("Missing where."));
                object idCondition = where.First(entry => entry.Key.EndsWith("_id", StringComparison.Ordinal)).Value;
                long id = (long)(idCondition.GetType().GetProperty("_eq")?.GetValue(idCondition) ?? throw new InvalidOperationException("Missing id."));
                object set = update.GetType().GetProperty("_set")?.GetValue(update) ?? throw new InvalidOperationException("Missing _set.");
                string name = (string)(set.GetType().GetProperty("name")?.GetValue(set) ?? throw new InvalidOperationException("Missing name."));
                if (ChangedMeanwhile.Contains(id))
                {
                    results.Add(new MutationResult { AffectedRows = 0 });
                    continue;
                }
                Updates.Add((mutation, id, name));
                results.Add(new MutationResult { AffectedRows = 1 });
            }
            return results;
        }
    }
}
