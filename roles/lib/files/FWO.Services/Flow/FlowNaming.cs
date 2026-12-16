using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Data.Flow;
using FWO.Logging;

namespace FWO.Services.Flow
{
    /// <summary>
    /// Names flow objects after the leading mapped object of their highest-ranked management. Without a saved ranking
    /// the managements rank by id (<see cref="FlowNamingHelper.NormalizeManagementRanking"/>). A flow object whose
    /// highest-ranked management has only unresolved duplicates (no leading object) stays unnamed until they are resolved.
    /// A name counts as taken from a management if it equals the name of one of the mapped objects; any other name was
    /// chosen by hand and is only replaced by a hard rename (<see cref="FlowRenameMode"/>).
    /// </summary>
    public class FlowNaming(ApiConnection apiConnection)
    {
        private const string kLogTitle = "Flow naming";
        private const string kUpdatesVariable = "updates";
        private const int kUpdateChunkSize = 500;
        private const int kMaxLoggedIds = 20;
        private const string kBlankNamePattern = "^\\s*$";
        private const string kNameColumn = "name";
        private const string kSyncTrigger = "flow sync";

        private sealed record KindDefinition(FlowNamingKind Kind, string Label, string Query, string Mutation, string IdColumn);

        private static readonly IReadOnlyList<KindDefinition> kKinds =
        [
            new(FlowNamingKind.NetworkObject, "network object", FlowQueries.getFlowNwObjectNamingCandidates, FlowMutations.updateFlowNwObjects, "nwobj_id"),
            new(FlowNamingKind.NetworkGroup, "network group", FlowQueries.getFlowNwGroupNamingCandidates, FlowMutations.updateFlowNwGroups, "nwgrp_id"),
            new(FlowNamingKind.ServiceObject, "service object", FlowQueries.getFlowSvcObjectNamingCandidates, FlowMutations.updateFlowSvcObjects, "svcobj_id"),
            new(FlowNamingKind.ServiceGroup, "service group", FlowQueries.getFlowSvcGroupNamingCandidates, FlowMutations.updateFlowSvcGroups, "svcgrp_id"),
            new(FlowNamingKind.TimeObject, "time object", FlowQueries.getFlowTimeObjectNamingCandidates, FlowMutations.updateFlowTimeObjects, "timeobj_id")
        ];

        private enum NameResolution
        {
            Named,
            AwaitingDuplicateResolution,
            NoUsableName
        }

        private readonly record struct ResolvedName(NameResolution Resolution, string? Name, int SourceManagementId);

        /// <summary>
        /// Names the flow objects of all kinds that are not removed, as the mode says, and logs warnings for blank names
        /// and flow objects that cannot be named.
        /// </summary>
        /// <param name="managementRanking">Saved management ranking; empty means by id.</param>
        /// <param name="mode">Which flow objects are renamed; the flow sync only fills missing names.</param>
        /// <param name="audit">Who renames and why; null for the flow sync.</param>
        public async Task<FlowNamingResult> ApplyNamesAsync(IReadOnlyList<int>? managementRanking, FlowRenameMode mode = FlowRenameMode.FillMissing,
            FlowRenameAudit? audit = null)
        {
            FlowRenamePlan plan = await PlanRenamesAsync(managementRanking, mode != FlowRenameMode.FillMissing);
            FlowNamingResult result = new()
            {
                UpdatedCount = await ApplyChangesAsync(plan.ChangesFor(mode), audit ?? new FlowRenameAudit(kSyncTrigger)),
                BlankNameCount = plan.BlankNames.Count,
                UnnameableCount = plan.Unnameable.Count
            };
            LogProblems(plan);
            return result;
        }

        /// <summary>
        /// Computes the name changes of all flow objects that are not removed, without writing them.
        /// </summary>
        /// <param name="managementRanking">Management ranking to apply; empty means by id.</param>
        /// <param name="includeNamed">False: only flow objects without a name are loaded (enough for
        /// <see cref="FlowRenameMode.FillMissing"/>). True: all flow objects, for a soft or hard rename.</param>
        public async Task<FlowRenamePlan> PlanRenamesAsync(IReadOnlyList<int>? managementRanking, bool includeNamed = true)
        {
            FlowRenamePlan plan = new();
            foreach (KindDefinition kind in kKinds)
            {
                await AddToPlanAsync(plan, kind, BuildFilter(!includeNamed), managementRanking);
            }
            return plan;
        }

        /// <summary>
        /// Writes the name changes in batches. A change is only written if the flow object still has the old name, so a
        /// name changed by someone else since the plan was computed stays. Every rename of a named flow object gets an
        /// audit log line.
        /// </summary>
        /// <returns>Number of flow objects whose name was written.</returns>
        public async Task<int> ApplyChangesAsync(IReadOnlyList<FlowRenameChange> changes, FlowRenameAudit audit)
        {
            int updatedCount = 0;
            foreach (KindDefinition kind in kKinds)
            {
                List<FlowRenameChange> changesOfKind = [.. changes.Where(change => change.Kind == kind.Kind)];
                updatedCount += await SendUpdatesAsync(kind, changesOfKind, audit);
            }
            return updatedCount;
        }

        /// <summary>
        /// Updates the name of a flow object after the leading object of a management changed ("Make leading", duplicate
        /// resolver). A missing name is filled in. Otherwise the name only follows if the management is the
        /// highest-ranked one among the mappings of the flow object: a name taken from a mapped object is replaced
        /// right away, a name chosen by hand is returned for confirmation (<see cref="RenameAsync"/>).
        /// </summary>
        /// <param name="kind">Kind of the flow object.</param>
        /// <param name="flowObjectId">Id of the flow object.</param>
        /// <param name="managementId">Management whose leading object changed.</param>
        /// <param name="managementRanking">Saved management ranking; empty means by id.</param>
        /// <param name="audit">Who changed the leading object.</param>
        public async Task<FlowLeadingRenameResult> RenameAfterLeadingChangeAsync(FlowNamingKind kind, long flowObjectId, int managementId,
            IReadOnlyList<int>? managementRanking, FlowRenameAudit audit)
        {
            KindDefinition definition = GetDefinition(kind);
            Dictionary<string, object> filter = BuildFilter(false);
            filter[definition.IdColumn] = new { _eq = flowObjectId };
            FlowRenamePlan plan = new();
            await AddToPlanAsync(plan, definition, filter, managementRanking);

            FlowRenameChange? change = plan.Changes.FirstOrDefault();
            bool followsManagement = change != null
                && (change.Reason == FlowRenameReason.MissingName || change.SourceManagementId == managementId);
            if (change == null || !followsManagement)
            {
                return new FlowLeadingRenameResult(FlowLeadingRenameOutcome.Unchanged, null);
            }
            if (change.Reason == FlowRenameReason.ChosenByHand)
            {
                return new FlowLeadingRenameResult(FlowLeadingRenameOutcome.NeedsConfirmation, change);
            }

            bool renamed = await RenameAsync(change, audit);
            return renamed
                ? new FlowLeadingRenameResult(FlowLeadingRenameOutcome.Renamed, change)
                : new FlowLeadingRenameResult(FlowLeadingRenameOutcome.Unchanged, null);
        }

        /// <summary>
        /// Writes a single name change, e.g. after the user confirmed it.
        /// </summary>
        /// <returns>True if the name was written; false if the flow object no longer has the old name.</returns>
        public async Task<bool> RenameAsync(FlowRenameChange change, FlowRenameAudit audit)
        {
            return await ApplyChangesAsync([change], audit) > 0;
        }

        private static KindDefinition GetDefinition(FlowNamingKind kind)
        {
            return kKinds.Single(item => item.Kind == kind);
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

        private async Task AddToPlanAsync(FlowRenamePlan plan, KindDefinition kind, Dictionary<string, object> filter, IReadOnlyList<int>? managementRanking)
        {
            List<FlowNamingCandidate> candidates = await apiConnection.SendQueryAsync<List<FlowNamingCandidate>>(kind.Query, new { where = filter }) ?? [];
            foreach (FlowNamingCandidate candidate in candidates)
            {
                AddCandidateToPlan(plan, kind.Kind, candidate, managementRanking);
            }
        }

        private static void AddCandidateToPlan(FlowRenamePlan plan, FlowNamingKind kind, FlowNamingCandidate candidate, IReadOnlyList<int>? managementRanking)
        {
            bool nameMissing = string.IsNullOrWhiteSpace(candidate.Name);
            if (candidate.Name != null && nameMissing)
            {
                plan.BlankNames.Add((kind, candidate.Id));
            }

            ResolvedName resolved = ResolveName(candidate.Mappings, managementRanking);
            if (resolved.Name == null)
            {
                if (nameMissing && resolved.Resolution == NameResolution.NoUsableName)
                {
                    plan.Unnameable.Add((kind, candidate.Id));
                }
                return;
            }
            if (string.Equals(candidate.Name, resolved.Name, StringComparison.Ordinal))
            {
                return;
            }

            FlowRenameReason reason = GetReason(candidate, nameMissing);
            plan.Changes.Add(new FlowRenameChange(kind, candidate.Id, candidate.Name, resolved.Name, reason, resolved.SourceManagementId));
        }

        private static FlowRenameReason GetReason(FlowNamingCandidate candidate, bool nameMissing)
        {
            if (nameMissing)
            {
                return FlowRenameReason.MissingName;
            }
            bool fromMappedObject = candidate.Mappings.Exists(mapping => string.Equals(mapping.Name, candidate.Name, StringComparison.Ordinal));
            return fromMappedObject ? FlowRenameReason.FromMappedObject : FlowRenameReason.ChosenByHand;
        }

        private async Task<int> SendUpdatesAsync(KindDefinition kind, List<FlowRenameChange> changes, FlowRenameAudit audit)
        {
            if (changes.Count == 0)
            {
                return 0;
            }

            List<object> payload = [.. changes.Select(change => CreateUpdate(kind, change))];
            QueryChunkingOptions chunkingOptions = new()
            {
                Enabled = true,
                ChunkVariableName = kUpdatesVariable,
                ChunkSize = kUpdateChunkSize,
                MergeMode = ChunkMergeMode.TopLevelArrayConcat
            };
            List<MutationResult> results = await apiConnection.SendQueryAsync<List<MutationResult>>(
                kind.Mutation, new { updates = payload }, chunkingOptions: chunkingOptions) ?? [];

            // update_*_many answers one result per update, in the order of the updates
            int updatedCount = 0;
            for (int index = 0; index < changes.Count && index < results.Count; index++)
            {
                if (results[index].AffectedRows > 0)
                {
                    updatedCount += results[index].AffectedRows;
                    WriteAuditLine(kind, changes[index], audit);
                }
            }
            return updatedCount;
        }

        /// <summary>
        /// Builds one update of update_*_many. The where condition includes the old name, so a flow object renamed in
        /// the meantime keeps its name.
        /// </summary>
        private static object CreateUpdate(KindDefinition kind, FlowRenameChange change)
        {
            object nameCondition = change.OldName == null ? new { _is_null = true } : new { _eq = change.OldName };
            Dictionary<string, object> where = new()
            {
                [kind.IdColumn] = new { _eq = change.Id },
                [kNameColumn] = nameCondition
            };
            return new { where, _set = new { name = change.NewName } };
        }

        private static void WriteAuditLine(KindDefinition kind, FlowRenameChange change, FlowRenameAudit audit)
        {
            if (change.Reason == FlowRenameReason.MissingName)
            {
                return;
            }
            Log.WriteAudit(kLogTitle,
                $"Flow {kind.Label} {change.Id} renamed from \"{change.OldName}\" to \"{change.NewName}\" " +
                $"(name {DescribeReason(change.Reason)}, {audit.Trigger})",
                audit.UserName, audit.UserDn, WithSeparatorLine: false);
        }

        private static string DescribeReason(FlowRenameReason reason)
        {
            return reason == FlowRenameReason.FromMappedObject ? "taken from a mapped object" : "chosen by hand";
        }

        private static ResolvedName ResolveName(List<FlowNamingMapping> mappings, IReadOnlyList<int>? managementRanking)
        {
            List<int> rankedManagementIds = FlowNamingHelper.NormalizeManagementRanking(
                managementRanking,
                mappings.Select(mapping => mapping.ManagementId));
            if (rankedManagementIds.Count == 0)
            {
                return new ResolvedName(NameResolution.NoUsableName, null, 0);
            }

            int highestRankedManagementId = rankedManagementIds[0];
            List<FlowNamingMapping> leadingMappings = [.. mappings
                .Where(mapping => mapping.ManagementId == highestRankedManagementId && mapping.FlowActive)];
            if (leadingMappings.Count == 0)
            {
                return new ResolvedName(NameResolution.AwaitingDuplicateResolution, null, highestRankedManagementId);
            }

            string? name = leadingMappings
                .Select(mapping => mapping.Name)
                .FirstOrDefault(mappedName => !string.IsNullOrWhiteSpace(mappedName));
            return name == null
                ? new ResolvedName(NameResolution.NoUsableName, null, highestRankedManagementId)
                : new ResolvedName(NameResolution.Named, name, highestRankedManagementId);
        }

        private static void LogProblems(FlowRenamePlan plan)
        {
            foreach (KindDefinition kind in kKinds)
            {
                List<long> blankNameIds = [.. plan.BlankNames.Where(item => item.Kind == kind.Kind).Select(item => item.Id)];
                List<long> unnameableIds = [.. plan.Unnameable.Where(item => item.Kind == kind.Kind).Select(item => item.Id)];
                if (blankNameIds.Count > 0)
                {
                    Log.WriteWarning(kLogTitle, $"{blankNameIds.Count} flow {kind.Label}s had a blank name and were treated as unnamed " +
                        $"(ids {FormatIds(blankNameIds)}).");
                }
                if (unnameableIds.Count > 0)
                {
                    Log.WriteWarning(kLogTitle, $"{unnameableIds.Count} flow {kind.Label}s have no name and could not be named: they have no mapped object, " +
                        $"or no leading object of their highest-ranked management has a usable name (ids {FormatIds(unnameableIds)}).");
                }
            }
        }

        private static string FormatIds(List<long> ids)
        {
            string shownIds = string.Join(", ", ids.Take(kMaxLoggedIds));
            return ids.Count > kMaxLoggedIds ? $"{shownIds}, ..." : shownIds;
        }
    }
}
