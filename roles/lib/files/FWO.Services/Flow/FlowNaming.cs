using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Data.Flow;
using FWO.Logging;

namespace FWO.Services.Flow
{
    /// <summary>
    /// The kinds of flow objects that get their names from their mapped objects.
    /// </summary>
    public enum FlowNamingKind
    {
        NetworkObject,
        NetworkGroup,
        ServiceObject,
        ServiceGroup,
        TimeObject
    }

    /// <summary>
    /// Outcome of a naming pass over the flow objects.
    /// </summary>
    public sealed class FlowNamingResult
    {
        /// <summary>Number of flow objects whose name was written.</summary>
        public int UpdatedCount { get; internal set; }

        /// <summary>Number of flow objects found with a blank name, which counts as no name.</summary>
        public int BlankNameCount { get; internal set; }

        /// <summary>
        /// Number of flow objects without a name that could not be named, because no mapped object of their highest-ranked
        /// management has a usable name. Flow objects waiting for a duplicate to be resolved are not counted.
        /// </summary>
        public int UnnameableCount { get; internal set; }
    }

    /// <summary>
    /// Names flow objects after the leading mapped object of their highest-ranked management. Without a saved ranking
    /// the managements rank by id (<see cref="FlowNamingHelper.NormalizeManagementRanking"/>). A flow object whose
    /// highest-ranked management has only unresolved duplicates (no leading object) stays unnamed until they are resolved.
    /// </summary>
    public class FlowNaming(ApiConnection apiConnection)
    {
        private const string kLogTitle = "Flow naming";
        private const string kUpdatesVariable = "updates";
        private const int kUpdateChunkSize = 500;
        private const int kMaxLoggedIds = 20;
        private const string kBlankNamePattern = "^\\s*$";

        private sealed record KindDefinition(FlowNamingKind Kind, string Label, string Query, string Mutation, string IdColumn, Func<long, string, object> CreateUpdate);

        private static readonly IReadOnlyList<KindDefinition> kKinds =
        [
            new(FlowNamingKind.NetworkObject, "network objects", FlowQueries.getFlowNwObjectNamingCandidates, FlowMutations.updateFlowNwObjects, "nwobj_id",
                (id, name) => new { where = new { nwobj_id = new { _eq = id } }, _set = new { name } }),
            new(FlowNamingKind.NetworkGroup, "network groups", FlowQueries.getFlowNwGroupNamingCandidates, FlowMutations.updateFlowNwGroups, "nwgrp_id",
                (id, name) => new { where = new { nwgrp_id = new { _eq = id } }, _set = new { name } }),
            new(FlowNamingKind.ServiceObject, "service objects", FlowQueries.getFlowSvcObjectNamingCandidates, FlowMutations.updateFlowSvcObjects, "svcobj_id",
                (id, name) => new { where = new { svcobj_id = new { _eq = id } }, _set = new { name } }),
            new(FlowNamingKind.ServiceGroup, "service groups", FlowQueries.getFlowSvcGroupNamingCandidates, FlowMutations.updateFlowSvcGroups, "svcgrp_id",
                (id, name) => new { where = new { svcgrp_id = new { _eq = id } }, _set = new { name } }),
            new(FlowNamingKind.TimeObject, "time objects", FlowQueries.getFlowTimeObjectNamingCandidates, FlowMutations.updateFlowTimeObjects, "timeobj_id",
                (id, name) => new { where = new { timeobj_id = new { _eq = id } }, _set = new { name } })
        ];

        private enum NameResolution
        {
            Named,
            AwaitingDuplicateResolution,
            NoUsableName
        }

        private readonly record struct ResolvedName(NameResolution Resolution, string? Name);

        private sealed class KindOutcome
        {
            public List<(long Id, string Name)> Updates { get; } = [];
            public List<long> BlankNameIds { get; } = [];
            public List<long> UnnameableIds { get; } = [];
            public int UpdatedCount { get; set; }
        }

        /// <summary>
        /// Names the flow objects of all kinds that are not removed.
        /// </summary>
        /// <param name="managementRanking">Saved management ranking; empty means by id.</param>
        /// <param name="overwrite">False: only flow objects without a name (null or blank). True: all flow objects, also
        /// renaming named ones; only changed names are written.</param>
        public async Task<FlowNamingResult> ApplyNamesAsync(IReadOnlyList<int>? managementRanking, bool overwrite = false)
        {
            FlowNamingResult result = new();
            foreach (KindDefinition kind in kKinds)
            {
                KindOutcome outcome = await ApplyNamesAsync(kind, BuildFilter(!overwrite), managementRanking, overwrite);
                result.UpdatedCount += outcome.UpdatedCount;
                result.BlankNameCount += outcome.BlankNameIds.Count;
                result.UnnameableCount += outcome.UnnameableIds.Count;
            }
            return result;
        }

        /// <summary>
        /// Names a single flow object if it has no name yet, e.g. after a duplicate was resolved.
        /// </summary>
        /// <returns>The new name, or null if the flow object kept its name or could not be named.</returns>
        public async Task<string?> ApplyMissingNameAsync(FlowNamingKind kind, long flowObjectId, IReadOnlyList<int>? managementRanking)
        {
            KindDefinition definition = kKinds.Single(item => item.Kind == kind);
            Dictionary<string, object> filter = BuildFilter(true);
            filter[definition.IdColumn] = new { _eq = flowObjectId };
            KindOutcome outcome = await ApplyNamesAsync(definition, filter, managementRanking, false);
            return outcome.UpdatedCount > 0 ? outcome.Updates.Select(update => update.Name).FirstOrDefault() : null;
        }

        private static Dictionary<string, object> BuildFilter(bool onlyMissingNames)
        {
            Dictionary<string, object> filter = new() { ["removed_date"] = new { _is_null = true } };
            if (onlyMissingNames)
            {
                filter["_or"] = new List<object>
                {
                    new { name = new { _is_null = true } },
                    new { name = new { _regex = kBlankNamePattern } }
                };
            }
            return filter;
        }

        private async Task<KindOutcome> ApplyNamesAsync(KindDefinition kind, Dictionary<string, object> filter, IReadOnlyList<int>? managementRanking, bool overwrite)
        {
            List<FlowNamingCandidate> candidates = await apiConnection.SendQueryAsync<List<FlowNamingCandidate>>(kind.Query, new { where = filter }) ?? [];
            KindOutcome outcome = new();
            foreach (FlowNamingCandidate candidate in candidates)
            {
                bool nameMissing = string.IsNullOrWhiteSpace(candidate.Name);
                if (!overwrite && !nameMissing)
                {
                    continue;
                }
                if (candidate.Name != null && nameMissing)
                {
                    outcome.BlankNameIds.Add(candidate.Id);
                }

                ResolvedName resolved = ResolveName(candidate.Mappings, managementRanking);
                if (resolved.Name != null)
                {
                    if (!string.Equals(candidate.Name, resolved.Name, StringComparison.Ordinal))
                    {
                        outcome.Updates.Add((candidate.Id, resolved.Name));
                    }
                }
                else if (nameMissing && resolved.Resolution == NameResolution.NoUsableName)
                {
                    outcome.UnnameableIds.Add(candidate.Id);
                }
            }

            outcome.UpdatedCount = await SendUpdatesAsync(kind, outcome.Updates);
            LogProblems(kind, outcome);
            return outcome;
        }

        private async Task<int> SendUpdatesAsync(KindDefinition kind, List<(long Id, string Name)> updates)
        {
            if (updates.Count == 0)
            {
                return 0;
            }

            List<object> payload = [.. updates.Select(update => kind.CreateUpdate(update.Id, update.Name))];
            QueryChunkingOptions chunkingOptions = new()
            {
                Enabled = true,
                ChunkVariableName = kUpdatesVariable,
                ChunkSize = kUpdateChunkSize,
                MergeMode = ChunkMergeMode.TopLevelArrayConcat
            };
            List<MutationResult> results = await apiConnection.SendQueryAsync<List<MutationResult>>(
                kind.Mutation, new { updates = payload }, chunkingOptions: chunkingOptions) ?? [];
            return results.Sum(result => result.AffectedRows);
        }

        private static ResolvedName ResolveName(List<FlowNamingMapping> mappings, IReadOnlyList<int>? managementRanking)
        {
            List<int> rankedManagementIds = FlowNamingHelper.NormalizeManagementRanking(
                managementRanking,
                mappings.Select(mapping => mapping.ManagementId));
            if (rankedManagementIds.Count == 0)
            {
                return new ResolvedName(NameResolution.NoUsableName, null);
            }

            int highestRankedManagementId = rankedManagementIds[0];
            List<FlowNamingMapping> leadingMappings = [.. mappings
                .Where(mapping => mapping.ManagementId == highestRankedManagementId && mapping.FlowActive)];
            if (leadingMappings.Count == 0)
            {
                return new ResolvedName(NameResolution.AwaitingDuplicateResolution, null);
            }

            string? name = leadingMappings
                .Select(mapping => mapping.Name)
                .FirstOrDefault(mappedName => !string.IsNullOrWhiteSpace(mappedName));
            return name == null
                ? new ResolvedName(NameResolution.NoUsableName, null)
                : new ResolvedName(NameResolution.Named, name);
        }

        private static void LogProblems(KindDefinition kind, KindOutcome outcome)
        {
            if (outcome.BlankNameIds.Count > 0)
            {
                Log.WriteWarning(kLogTitle, $"{outcome.BlankNameIds.Count} flow {kind.Label} had a blank name and were treated as unnamed " +
                    $"(ids {FormatIds(outcome.BlankNameIds)}).");
            }
            if (outcome.UnnameableIds.Count > 0)
            {
                Log.WriteWarning(kLogTitle, $"{outcome.UnnameableIds.Count} flow {kind.Label} have no name and could not be named: they have no mapped object, " +
                    $"or no leading object of their highest-ranked management has a usable name (ids {FormatIds(outcome.UnnameableIds)}).");
            }
        }

        private static string FormatIds(List<long> ids)
        {
            string shownIds = string.Join(", ", ids.Take(kMaxLoggedIds));
            return ids.Count > kMaxLoggedIds ? $"{shownIds}, ..." : shownIds;
        }
    }
}
