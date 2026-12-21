using System.Text.Json;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Data.Flow;
using FWO.Services.Flow;
using FWO.Test.Helpers;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class FlowNamingTest
    {
        private sealed record SentUpdate(string Mutation, long Id, string Name, string NameCondition);

        private sealed class FlowNamingTestApiConn : SimulatedApiConnection
        {
            public Dictionary<string, List<FlowNamingCandidate>> CandidatesByQuery { get; } = [];
            public Dictionary<string, string> FilterByQuery { get; } = [];
            public List<SentUpdate> Updates { get; } = [];
            public List<int> BatchSizes { get; } = [];

            /// <summary>Number of update mutations that succeed before the next one fails; null if none fails.</summary>
            public int? BatchesBeforeFailure { get; init; }

            /// <summary>Flow objects renamed by someone else in the meantime: their update affects no row.</summary>
            public HashSet<long> ChangedMeanwhile { get; } = [];

            public override Task<T> SendQueryAsync<T>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                if (query.StartsWith("query", StringComparison.Ordinal))
                {
                    object filter = variables?.GetType().GetProperty("where")?.GetValue(variables) ?? throw new AssertionException("Missing where.");
                    FilterByQuery[query] = JsonSerializer.Serialize(filter);
                    return Task.FromResult((T)(object)CandidatesByQuery.GetValueOrDefault(query, []));
                }

                if (BatchSizes.Count == BatchesBeforeFailure)
                {
                    throw new InvalidOperationException("Simulated failure.");
                }
                List<object> updates = (List<object>)(variables?.GetType().GetProperty("updates")?.GetValue(variables) ?? throw new AssertionException("Missing updates."));
                BatchSizes.Add(updates.Count);
                List<MutationResult> results = [];
                foreach (object update in updates)
                {
                    using JsonDocument document = JsonDocument.Parse(JsonSerializer.Serialize(update));
                    JsonElement where = document.RootElement.GetProperty("where");
                    JsonProperty idCondition = where.EnumerateObject().Single(property => property.Name.EndsWith("_id", StringComparison.Ordinal));
                    long id = idCondition.Value.GetProperty("_eq").GetInt64();
                    string nameCondition = where.GetProperty("name").GetRawText();
                    string name = document.RootElement.GetProperty("_set").GetProperty("name").GetString() ?? "";
                    Updates.Add(new SentUpdate(query, id, name, nameCondition));
                    results.Add(new MutationResult { AffectedRows = ChangedMeanwhile.Contains(id) ? 0 : 1 });
                }
                return Task.FromResult((T)(object)results);
            }
        }

        private static FlowNamingCandidate Candidate(long id, string? name, params (int ManagementId, string? Name, bool Active)[] mappings)
        {
            return new FlowNamingCandidate
            {
                Id = id,
                Name = name,
                Mappings = [.. mappings.Select(mapping => new FlowNamingMapping { ManagementId = mapping.ManagementId, Name = mapping.Name, FlowActive = mapping.Active })]
            };
        }

        private static FlowNamingTestApiConn CreateApiConn(params FlowNamingCandidate[] networkObjectCandidates)
        {
            FlowNamingTestApiConn apiConn = new();
            apiConn.CandidatesByQuery[FlowQueries.getFlowNwObjectNamingCandidates] = [.. networkObjectCandidates];
            return apiConn;
        }

        private static List<(long Id, string Name)> SentNames(FlowNamingTestApiConn apiConn)
        {
            return [.. apiConn.Updates.Select(update => (update.Id, update.Name))];
        }

        private static List<FlowRenameChange> CreateChanges(FlowNamingKind kind, int count)
        {
            return [.. Enumerable.Range(1, count).Select(id => new FlowRenameChange(kind, id, $"old-{id}", $"new-{id}", FlowRenameReason.FromMappedObject, 3))];
        }

        private static readonly FlowRenameAudit kAudit = new("test", "tester", "uid=tester");

        /// <summary>
        /// Three flow objects: one without a name, one named after a mapped object of the lower-ranked management 7,
        /// one with a name chosen by hand. Management 3 ranks first and gives the names.
        /// </summary>
        private static FlowNamingTestApiConn CreateMixedApiConn()
        {
            return CreateApiConn(
                Candidate(1, null, (3, "from-3", true)),
                Candidate(2, "from-7", (3, "top-3", true), (7, "from-7", true)),
                Candidate(3, "my-name", (3, "other-3", true)));
        }

        [Test]
        public async Task ApplyNames_WithoutRankingTakesTheLowestManagementId()
        {
            FlowNamingTestApiConn apiConn = CreateApiConn(Candidate(1, null, (7, "from-7", true), (3, "from-3", true)));

            FlowNamingResult result = await new FlowNaming(apiConn).ApplyNamesAsync([]);

            Assert.That(apiConn.Updates.Single(), Is.EqualTo(new SentUpdate(FlowMutations.updateFlowNwObjects, 1, "from-3", "{\"_is_null\":true}")));
            Assert.That(result.UpdatedCount, Is.EqualTo(1));
        }

        [Test]
        public async Task ApplyNames_TakesTheHighestRankedMappedManagement()
        {
            FlowNamingTestApiConn apiConn = CreateApiConn(
                Candidate(1, null, (3, "from-3", true), (7, "from-7", true)),
                Candidate(2, null, (3, "only-3", true)));

            await new FlowNaming(apiConn).ApplyNamesAsync([9, 7, 3]);

            Assert.That(SentNames(apiConn), Is.EqualTo(new List<(long, string)> { (1, "from-7"), (2, "only-3") }));
        }

        [Test]
        public async Task ApplyNames_LeavesObjectsWaitingForADuplicateUnnamedWithoutCountingThem()
        {
            FlowNamingTestApiConn apiConn = CreateApiConn(Candidate(1, null, (3, "dup-a", false), (3, "dup-b", false), (7, "lower", true)));

            FlowNamingResult result = await new FlowNaming(apiConn).ApplyNamesAsync([3, 7]);

            Assert.That(apiConn.Updates, Is.Empty);
            Assert.That(result.UnnameableCount, Is.Zero);
        }

        [Test]
        public async Task ApplyNames_FillsBlankNamesAndCountsThem()
        {
            FlowNamingTestApiConn apiConn = CreateApiConn(Candidate(1, "  ", (3, "from-3", true)));

            FlowNamingResult result = await new FlowNaming(apiConn).ApplyNamesAsync([]);

            Assert.That(apiConn.Updates.Single().Name, Is.EqualTo("from-3"));
            Assert.That(apiConn.Updates.Single().NameCondition, Is.EqualTo("{\"_eq\":\"  \"}"));
            Assert.That(result.BlankNameCount, Is.EqualTo(1));
        }

        [Test]
        public async Task ApplyNames_CountsObjectsThatCannotBeNamed()
        {
            FlowNamingTestApiConn apiConn = CreateApiConn(
                Candidate(1, null),
                Candidate(2, null, (3, " ", true)));

            FlowNamingResult result = await new FlowNaming(apiConn).ApplyNamesAsync([]);

            Assert.That(apiConn.Updates, Is.Empty);
            Assert.That(result.UnnameableCount, Is.EqualTo(2));
        }

        [Test]
        public async Task ApplyNames_FillModeLoadsOnlyUnnamedObjectsThatAreNotRemoved()
        {
            FlowNamingTestApiConn apiConn = CreateApiConn();

            await new FlowNaming(apiConn).ApplyNamesAsync([]);

            string filter = apiConn.FilterByQuery[FlowQueries.getFlowNwObjectNamingCandidates];
            Assert.That(filter, Does.Contain("\"removed_date\":{\"_is_null\":true}"));
            Assert.That(filter, Does.Contain("\"_or\":[{\"name\":{\"_is_null\":true}},{\"name\":{\"_regex\":"));
            List<string> expectedQueries =
            [
                FlowQueries.getFlowNwObjectNamingCandidates,
                FlowQueries.getFlowNwGroupNamingCandidates,
                FlowQueries.getFlowSvcObjectNamingCandidates,
                FlowQueries.getFlowSvcGroupNamingCandidates,
                FlowQueries.getFlowTimeObjectNamingCandidates
            ];
            Assert.That(apiConn.FilterByQuery.Keys, Is.EquivalentTo(expectedQueries));
        }

        [Test]
        public async Task ApplyNames_FillModeKeepsExistingNames()
        {
            FlowNamingTestApiConn apiConn = CreateMixedApiConn();

            FlowNamingResult result = await new FlowNaming(apiConn).ApplyNamesAsync([3, 7]);

            Assert.That(SentNames(apiConn), Is.EqualTo(new List<(long, string)> { (1, "from-3") }));
            Assert.That(result.UpdatedCount, Is.EqualTo(1));
        }

        [Test]
        public async Task ApplyNames_SoftRenamesNamesFromMappedObjectsButKeepsNamesChosenByHand()
        {
            FlowNamingTestApiConn apiConn = CreateMixedApiConn();

            FlowNamingResult result = await new FlowNaming(apiConn).ApplyNamesAsync([3, 7], FlowRenameMode.Soft, kAudit);

            Assert.That(apiConn.FilterByQuery[FlowQueries.getFlowNwObjectNamingCandidates], Does.Not.Contain("_or"));
            Assert.That(SentNames(apiConn), Is.EqualTo(new List<(long, string)> { (1, "from-3"), (2, "top-3") }));
            Assert.That(apiConn.Updates[1].NameCondition, Is.EqualTo("{\"_eq\":\"from-7\"}"));
            Assert.That(result.UpdatedCount, Is.EqualTo(2));
        }

        [Test]
        public async Task ApplyNames_HardRenamesAlsoNamesChosenByHandAndSendsOnlyChanges()
        {
            FlowNamingTestApiConn apiConn = CreateApiConn(
                Candidate(1, "from-3", (3, "from-3", true)),
                Candidate(2, "old", (3, "new", true)),
                Candidate(3, "custom", []));

            FlowNamingResult result = await new FlowNaming(apiConn).ApplyNamesAsync([], FlowRenameMode.Hard, kAudit);

            Assert.That(SentNames(apiConn), Is.EqualTo(new List<(long, string)> { (2, "new") }));
            Assert.That(result.UpdatedCount, Is.EqualTo(1));
            Assert.That(result.UnnameableCount, Is.Zero);
        }

        [Test]
        public async Task PlanRenames_ListsTheChangesOfEachModeWithoutWriting()
        {
            FlowNamingTestApiConn apiConn = CreateMixedApiConn();

            FlowRenamePlan plan = await new FlowNaming(apiConn).PlanRenamesAsync([3, 7]);

            Assert.That(apiConn.Updates, Is.Empty);
            Assert.That(plan.Changes, Is.EqualTo(new List<FlowRenameChange>
            {
                new(FlowNamingKind.NetworkObject, 1, null, "from-3", FlowRenameReason.MissingName, 3),
                new(FlowNamingKind.NetworkObject, 2, "from-7", "top-3", FlowRenameReason.FromMappedObject, 3),
                new(FlowNamingKind.NetworkObject, 3, "my-name", "other-3", FlowRenameReason.ChosenByHand, 3)
            }));
            Assert.Multiple(() =>
            {
                Assert.That(plan.ChangesFor(FlowRenameMode.FillMissing).Select(change => change.Id), Is.EqualTo(new List<long> { 1 }));
                Assert.That(plan.ChangesFor(FlowRenameMode.Soft).Select(change => change.Id), Is.EqualTo(new List<long> { 1, 2 }));
                Assert.That(plan.ChangesFor(FlowRenameMode.Hard).Select(change => change.Id), Is.EqualTo(new List<long> { 1, 2, 3 }));
            });
        }

        [Test]
        public void DescribeAudit_FillingMissingNamesIsNotAudited()
        {
            List<FlowRenameChange> written = [new(FlowNamingKind.NetworkObject, 1, null, "from-3", FlowRenameReason.MissingName, 3)];

            Assert.That(FlowNaming.DescribeAudit(written, kAudit), Is.Empty);
            Assert.That(FlowNaming.DescribeAudit([], kAudit), Is.Empty);
        }

        [Test]
        public void DescribeAudit_SingleRenameNamesOldAndNewName()
        {
            List<FlowRenameChange> written =
            [
                new(FlowNamingKind.NetworkObject, 1, null, "from-3", FlowRenameReason.MissingName, 3),
                new(FlowNamingKind.ServiceGroup, 42, "my-name", "web", FlowRenameReason.ChosenByHand, 3)
            ];

            List<string> lines = FlowNaming.DescribeAudit(written, kAudit);

            Assert.That(lines, Is.EqualTo(new List<string> { "Flow service group 42 renamed from \"my-name\" to \"web\" (name chosen by hand, test)" }));
        }

        [Test]
        public void DescribeAudit_BulkRenameWritesASummaryAndEveryReplacedCustomName()
        {
            List<FlowRenameChange> written =
            [
                new(FlowNamingKind.NetworkObject, 1, null, "a", FlowRenameReason.MissingName, 3),
                new(FlowNamingKind.NetworkObject, 2, "old-2", "b", FlowRenameReason.FromMappedObject, 3),
                new(FlowNamingKind.NetworkObject, 3, "old-3", "c", FlowRenameReason.ChosenByHand, 3),
                new(FlowNamingKind.TimeObject, 4, "old-4", "d", FlowRenameReason.FromMappedObject, 3),
                new(FlowNamingKind.TimeObject, 5, "old-5", "e", FlowRenameReason.ChosenByHand, 3)
            ];

            List<string> lines = FlowNaming.DescribeAudit(written, kAudit);

            Assert.That(lines, Is.EqualTo(new List<string>
            {
                "4 flow objects renamed (2 network objects, 2 time objects; 2 of them had a name chosen by hand; 1 missing names filled in, test)",
                "Flow network object 3 renamed from \"old-3\" to \"c\" (name chosen by hand, test)",
                "Flow time object 5 renamed from \"old-5\" to \"e\" (name chosen by hand, test)"
            }));
        }

        [Test]
        public void DescribeAudit_BulkRenameOfNamesFromMappedObjectsWritesOnlyTheSummary()
        {
            List<string> lines = FlowNaming.DescribeAudit(CreateChanges(FlowNamingKind.NetworkObject, 3), kAudit);

            Assert.That(lines, Is.EqualTo(new List<string> { "3 flow objects renamed (3 network objects; 0 of them had a name chosen by hand, test)" }));
        }

        [Test]
        [NonParallelizable] // the log is captured by redirecting the process global console output
        public async Task ApplyChanges_AuditsOnlyTheCustomNamesThatWereWritten()
        {
            FlowNamingTestApiConn apiConn = new();
            apiConn.ChangedMeanwhile.Add(3);
            List<FlowRenameChange> changes =
            [
                .. CreateChanges(FlowNamingKind.NetworkObject, 1),
                new(FlowNamingKind.NetworkObject, 2, "custom-2", "b", FlowRenameReason.ChosenByHand, 3),
                new(FlowNamingKind.NetworkObject, 3, "custom-3", "c", FlowRenameReason.ChosenByHand, 3)
            ];

            string log = await ConsoleOutput.CaptureAsync(_ => new FlowNaming(apiConn).ApplyChangesAsync(changes, kAudit));

            Assert.That(log, Does.Contain("2 flow objects renamed (2 network objects; 1 of them had a name chosen by hand, test) by User: tester"));
            Assert.That(log, Does.Contain("Flow network object 2 renamed from \"custom-2\" to \"b\" (name chosen by hand, test) by User: tester"));
            Assert.That(log, Does.Not.Contain("custom-3"));
        }

        [TestCase("DMZ \U0001F512")] // supplementary character, two UTF-16 surrogates
        [TestCase("DMZ \U0001F511")]
        [TestCase("web\" to \"db")]
        [TestCase("C:\\u0041")]
        [TestCase("zero\u200Bwidth\ttab\u00A0space\r\nline")]
        [TestCase("private\uE000 unassigned\u0378")]
        [TestCase("M\u00FCller & S\u00F6hne <R&D>")]
        [NonParallelizable] // the log is captured by redirecting the process global console output
        public async Task ApplyChanges_AuditedNamesCanBeRestoredFromTheLog(string name)
        {
            List<FlowRenameChange> changes =
            [
                new(FlowNamingKind.NetworkObject, 1, name, "a", FlowRenameReason.ChosenByHand, 3),
                new(FlowNamingKind.NetworkObject, 2, "b", name, FlowRenameReason.ChosenByHand, 3)
            ];

            string log = await ConsoleOutput.CaptureAsync(_ => new FlowNaming(new FlowNamingTestApiConn()).ApplyChangesAsync(changes, kAudit));

            Assert.That(ReadAuditedNames(log, 1), Is.EqualTo(new List<string> { name, "a" }));
            Assert.That(ReadAuditedNames(log, 2), Is.EqualTo(new List<string> { "b", name }));
        }

        /// <summary>
        /// Reads the old and new name of a flow network object back from the captured audit log, where they are written
        /// as JSON strings.
        /// </summary>
        private static List<string>? ReadAuditedNames(string log, long flowObjectId)
        {
            string prefix = $"Flow network object {flowObjectId} renamed from ";
            int start = log.IndexOf(prefix, StringComparison.Ordinal) + prefix.Length;
            int end = log.IndexOf(" (name chosen by hand, test)", start, StringComparison.Ordinal);
            string names = log[start..end].Replace("\" to \"", "\",\"");
            return JsonSerializer.Deserialize<List<string>>($"[{names}]");
        }

        [Test]
        public async Task ApplyChanges_DoesNotCountObjectsRenamedInTheMeantime()
        {
            FlowNamingTestApiConn apiConn = CreateMixedApiConn();
            FlowNaming naming = new(apiConn);
            FlowRenamePlan plan = await naming.PlanRenamesAsync([3, 7]);
            apiConn.ChangedMeanwhile.Add(2);

            int renamedCount = await naming.ApplyChangesAsync(plan.ChangesFor(FlowRenameMode.Hard), kAudit);

            Assert.That(apiConn.Updates, Has.Count.EqualTo(3));
            Assert.That(renamedCount, Is.EqualTo(2));
        }

        [Test]
        public async Task ApplyChanges_SendsTheUpdatesInBatches()
        {
            FlowNamingTestApiConn apiConn = new();
            List<FlowRenameChange> changes = CreateChanges(FlowNamingKind.NetworkObject, 501);

            int renamedCount = await new FlowNaming(apiConn).ApplyChangesAsync(changes, kAudit);

            Assert.That(renamedCount, Is.EqualTo(501));
            Assert.That(apiConn.BatchSizes, Is.EqualTo(new List<int> { 500, 1 }));
            Assert.That(apiConn.Updates.Select(update => update.Id), Is.EqualTo(changes.Select(change => change.Id)));
        }

        /// <summary>
        /// The names of the batches before the failing one are in the database, so they have to be in the audit log. The
        /// second batch belongs to the same kind, the third to another one.
        /// </summary>
        [TestCase(1, "500 flow objects renamed (500 network objects;")]
        [TestCase(2, "501 flow objects renamed (501 network objects;")]
        [NonParallelizable] // the log is captured by redirecting the process global console output
        public async Task ApplyChanges_AuditsTheWrittenNamesWhenALaterBatchFails(int batchesBeforeFailure, string expectedAuditText)
        {
            FlowNamingTestApiConn apiConn = new() { BatchesBeforeFailure = batchesBeforeFailure };
            List<FlowRenameChange> changes = [.. CreateChanges(FlowNamingKind.NetworkObject, 501), .. CreateChanges(FlowNamingKind.ServiceObject, 2)];

            string log = await ConsoleOutput.CaptureAsync(_ =>
            {
                Assert.That(async () => await new FlowNaming(apiConn).ApplyChangesAsync(changes, kAudit),
                    Throws.InvalidOperationException.With.Message.EqualTo("Simulated failure."));
                return Task.CompletedTask;
            });

            Assert.That(log, Does.Contain(expectedAuditText));
            Assert.That(log, Does.Contain("stopped by an error"));
            Assert.That(log, Does.Contain("by User: tester"));
        }

        [Test]
        [NonParallelizable] // the log is captured by redirecting the process global console output
        public async Task ApplyChanges_WritesNoAuditLineWhenTheFirstBatchFails()
        {
            FlowNamingTestApiConn apiConn = new() { BatchesBeforeFailure = 0 };

            string log = await ConsoleOutput.CaptureAsync(_ =>
            {
                Assert.That(async () => await new FlowNaming(apiConn).ApplyChangesAsync(CreateChanges(FlowNamingKind.NetworkObject, 2), kAudit),
                    Throws.InvalidOperationException);
                return Task.CompletedTask;
            });

            Assert.That(log, Does.Not.Contain("Audit - Flow naming"));
        }

        [Test]
        public async Task RenameAfterLeadingChange_FillsAMissingNameOfTheGivenObject()
        {
            FlowNamingTestApiConn apiConn = new();
            apiConn.CandidatesByQuery[FlowQueries.getFlowSvcGroupNamingCandidates] = [Candidate(42, null, (3, "group-3", true))];

            FlowLeadingRenameResult result = await new FlowNaming(apiConn).RenameAfterLeadingChangeAsync(FlowNamingKind.ServiceGroup, 42, 9, [], kAudit);

            Assert.That(result.Outcome, Is.EqualTo(FlowLeadingRenameOutcome.Renamed));
            Assert.That(result.Change?.NewName, Is.EqualTo("group-3"));
            string filter = apiConn.FilterByQuery[FlowQueries.getFlowSvcGroupNamingCandidates];
            Assert.That(filter, Does.Contain("\"svcgrp_id\":{\"_eq\":42}"));
            Assert.That(filter, Does.Not.Contain("_or"));
            Assert.That(apiConn.Updates.Single().Mutation, Is.EqualTo(FlowMutations.updateFlowSvcGroups));
        }

        [Test]
        public async Task RenameAfterLeadingChange_NameTakenFromAMappedObjectFollowsTheTopRankedManagement()
        {
            FlowNamingTestApiConn apiConn = CreateApiConn(Candidate(5, "old-leading", (3, "old-leading", false), (3, "new-leading", true), (7, "lower", true)));

            FlowLeadingRenameResult result = await new FlowNaming(apiConn).RenameAfterLeadingChangeAsync(FlowNamingKind.NetworkObject, 5, 3, [3, 7], kAudit);

            Assert.That(result.Outcome, Is.EqualTo(FlowLeadingRenameOutcome.Renamed));
            Assert.That(SentNames(apiConn), Is.EqualTo(new List<(long, string)> { (5, "new-leading") }));
        }

        [Test]
        public async Task RenameAfterLeadingChange_LowerRankedManagementKeepsTheName()
        {
            FlowNamingTestApiConn apiConn = CreateApiConn(Candidate(5, "lower-old", (3, "top", true), (7, "lower-old", false), (7, "lower-new", true)));

            FlowLeadingRenameResult result = await new FlowNaming(apiConn).RenameAfterLeadingChangeAsync(FlowNamingKind.NetworkObject, 5, 7, [3, 7], kAudit);

            Assert.That(result.Outcome, Is.EqualTo(FlowLeadingRenameOutcome.Unchanged));
            Assert.That(result.Change, Is.Null);
            Assert.That(apiConn.Updates, Is.Empty);
        }

        [Test]
        public async Task RenameAfterLeadingChange_AsksBeforeReplacingANameChosenByHand()
        {
            FlowNamingTestApiConn apiConn = CreateApiConn(Candidate(5, "my-name", (3, "old-leading", false), (3, "new-leading", true)));
            FlowNaming naming = new(apiConn);

            FlowLeadingRenameResult result = await naming.RenameAfterLeadingChangeAsync(FlowNamingKind.NetworkObject, 5, 3, [], kAudit);

            Assert.That(result.Outcome, Is.EqualTo(FlowLeadingRenameOutcome.NeedsConfirmation));
            Assert.That(apiConn.Updates, Is.Empty);
            Assert.That(result.Change, Is.EqualTo(new FlowRenameChange(FlowNamingKind.NetworkObject, 5, "my-name", "new-leading", FlowRenameReason.ChosenByHand, 3)));

            bool renamed = await naming.RenameAsync(result.Change!, kAudit);

            Assert.That(renamed, Is.True);
            Assert.That(apiConn.Updates.Single(), Is.EqualTo(new SentUpdate(FlowMutations.updateFlowNwObjects, 5, "new-leading", "{\"_eq\":\"my-name\"}")));
        }

        [Test]
        public async Task RenameAfterLeadingChange_LeavesObjectsWaitingForADuplicateUnchanged()
        {
            FlowNamingTestApiConn apiConn = new();
            apiConn.CandidatesByQuery[FlowQueries.getFlowTimeObjectNamingCandidates] = [Candidate(5, null, (3, "a", false), (3, "b", false))];

            FlowLeadingRenameResult result = await new FlowNaming(apiConn).RenameAfterLeadingChangeAsync(FlowNamingKind.TimeObject, 5, 3, [], kAudit);

            Assert.That(result.Outcome, Is.EqualTo(FlowLeadingRenameOutcome.Unchanged));
            Assert.That(apiConn.Updates, Is.Empty);
        }

        [Test]
        public async Task RenameAsync_ReturnsFalseIfTheObjectWasRenamedInTheMeantime()
        {
            FlowNamingTestApiConn apiConn = CreateApiConn();
            apiConn.ChangedMeanwhile.Add(5);
            FlowRenameChange change = new(FlowNamingKind.NetworkObject, 5, "my-name", "new", FlowRenameReason.ChosenByHand, 3);

            bool renamed = await new FlowNaming(apiConn).RenameAsync(change, kAudit);

            Assert.That(renamed, Is.False);
        }
    }
}
