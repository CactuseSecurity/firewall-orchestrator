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
        public Dictionary<string, List<FlowNamingCandidate>> CandidatesByQuery { get; } = [];
        public List<(string Mutation, long Id, string Name)> Updates { get; } = [];
        public List<Management> Managements { get; } = [];

        /// <summary>Flow objects renamed by someone else in the meantime: their update affects no row.</summary>
        public HashSet<long> ChangedMeanwhile { get; } = [];

        /// <summary>Queries and mutations that fail as long as they are listed.</summary>
        public HashSet<string> FailingQueries { get; } = [];

        public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
        {
            if (FailingQueries.Contains(query))
            {
                throw new InvalidOperationException("Simulated failure.");
            }
            if (AnswerNaming(query, variables, CandidatesByQuery, Updates, ChangedMeanwhile) is object namingResult)
            {
                return Task.FromResult((QueryResponseType)namingResult);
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

        private static readonly HashSet<string> kNamingCandidateQueries =
        [
            FlowQueries.getFlowNwObjectNamingCandidates,
            FlowQueries.getFlowNwGroupNamingCandidates,
            FlowQueries.getFlowSvcObjectNamingCandidates,
            FlowQueries.getFlowSvcGroupNamingCandidates,
            FlowQueries.getFlowTimeObjectNamingCandidates
        ];

        private static readonly HashSet<string> kNameUpdateMutations =
        [
            FlowMutations.updateFlowNwObjects,
            FlowMutations.updateFlowNwGroups,
            FlowMutations.updateFlowSvcObjects,
            FlowMutations.updateFlowSvcGroups,
            FlowMutations.updateFlowTimeObjects
        ];

        /// <summary>
        /// Answers a naming query or a name update of <c>FlowNaming</c> for any simulated API connection: naming queries
        /// from the candidates per query (none if the query has no entry), name updates by recording them.
        /// </summary>
        /// <returns>The response, or null if the query is neither a naming query nor a name update.</returns>
        internal static object? AnswerNaming(string query, object? variables, IReadOnlyDictionary<string, List<FlowNamingCandidate>> candidatesByQuery,
            List<(string Mutation, long Id, string Name)> renames, IReadOnlySet<long>? changedMeanwhile = null)
        {
            if (kNamingCandidateQueries.Contains(query))
            {
                return candidatesByQuery.GetValueOrDefault(query, []);
            }
            return kNameUpdateMutations.Contains(query) ? RecordRenames(query, variables, renames, changedMeanwhile) : null;
        }

        private static List<MutationResult> RecordRenames(string mutation, object? variables, List<(string Mutation, long Id, string Name)> renames,
            IReadOnlySet<long>? changedMeanwhile)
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
                if (changedMeanwhile?.Contains(id) == true)
                {
                    results.Add(new MutationResult { AffectedRows = 0 });
                    continue;
                }
                renames.Add((mutation, id, name));
                results.Add(new MutationResult { AffectedRows = 1 });
            }
            return results;
        }
    }
}
