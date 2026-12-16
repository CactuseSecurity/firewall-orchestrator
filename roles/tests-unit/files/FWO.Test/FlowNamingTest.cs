using System.Text.Json;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Data.Flow;
using FWO.Services.Flow;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class FlowNamingTest
    {
        private sealed class FlowNamingTestApiConn : SimulatedApiConnection
        {
            public Dictionary<string, List<FlowNamingCandidate>> CandidatesByQuery { get; } = [];
            public Dictionary<string, string> FilterByQuery { get; } = [];
            public List<(string Mutation, long Id, string Name)> Updates { get; } = [];
            public List<QueryChunkingOptions?> ChunkingOptions { get; } = [];

            public override Task<T> SendQueryAsync<T>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                if (query.StartsWith("query", StringComparison.Ordinal))
                {
                    object filter = variables?.GetType().GetProperty("where")?.GetValue(variables) ?? throw new AssertionException("Missing where.");
                    FilterByQuery[query] = JsonSerializer.Serialize(filter);
                    return Task.FromResult((T)(object)CandidatesByQuery.GetValueOrDefault(query, []));
                }

                ChunkingOptions.Add(chunkingOptions);
                List<object> updates = (List<object>)(variables?.GetType().GetProperty("updates")?.GetValue(variables) ?? throw new AssertionException("Missing updates."));
                foreach (object update in updates)
                {
                    string json = JsonSerializer.Serialize(update);
                    using JsonDocument document = JsonDocument.Parse(json);
                    JsonElement where = document.RootElement.GetProperty("where");
                    long id = where.EnumerateObject().Single().Value.GetProperty("_eq").GetInt64();
                    string name = document.RootElement.GetProperty("_set").GetProperty("name").GetString() ?? "";
                    Updates.Add((query, id, name));
                }
                List<MutationResult> results = [.. updates.Select(_ => new MutationResult { AffectedRows = 1 })];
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

        [Test]
        public async Task ApplyNames_WithoutRankingTakesTheLowestManagementId()
        {
            FlowNamingTestApiConn apiConn = CreateApiConn(Candidate(1, null, (7, "from-7", true), (3, "from-3", true)));

            FlowNamingResult result = await new FlowNaming(apiConn).ApplyNamesAsync([]);

            Assert.That(apiConn.Updates, Is.EqualTo(new List<(string, long, string)> { (FlowMutations.updateFlowNwObjects, 1, "from-3") }));
            Assert.That(result.UpdatedCount, Is.EqualTo(1));
        }

        [Test]
        public async Task ApplyNames_TakesTheHighestRankedMappedManagement()
        {
            FlowNamingTestApiConn apiConn = CreateApiConn(
                Candidate(1, null, (3, "from-3", true), (7, "from-7", true)),
                Candidate(2, null, (3, "only-3", true)));

            await new FlowNaming(apiConn).ApplyNamesAsync([9, 7, 3]);

            Assert.That(apiConn.Updates.Select(update => (update.Id, update.Name)), Is.EqualTo(new List<(long, string)> { (1, "from-7"), (2, "only-3") }));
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
        public async Task ApplyNames_OverwriteLoadsNamedObjectsAndSendsOnlyChanges()
        {
            FlowNamingTestApiConn apiConn = CreateApiConn(
                Candidate(1, "from-3", (3, "from-3", true)),
                Candidate(2, "old", (3, "new", true)),
                Candidate(3, "custom", []));

            FlowNamingResult result = await new FlowNaming(apiConn).ApplyNamesAsync([], overwrite: true);

            Assert.That(apiConn.FilterByQuery[FlowQueries.getFlowNwObjectNamingCandidates], Does.Not.Contain("_or"));
            Assert.That(apiConn.Updates.Select(update => (update.Id, update.Name)), Is.EqualTo(new List<(long, string)> { (2, "new") }));
            Assert.That(result.UpdatedCount, Is.EqualTo(1));
            Assert.That(result.UnnameableCount, Is.Zero);
        }

        [Test]
        public async Task ApplyNames_SendsTheUpdatesInChunks()
        {
            FlowNamingTestApiConn apiConn = CreateApiConn(Candidate(1, null, (3, "from-3", true)));

            await new FlowNaming(apiConn).ApplyNamesAsync([]);

            QueryChunkingOptions? options = apiConn.ChunkingOptions.Single();
            Assert.That(options, Is.Not.Null);
            Assert.Multiple(() =>
            {
                Assert.That(options!.Enabled, Is.True);
                Assert.That(options.ChunkVariableName, Is.EqualTo("updates"));
                Assert.That(options.ChunkSize, Is.EqualTo(500));
                Assert.That(options.MergeMode, Is.EqualTo(ChunkMergeMode.TopLevelArrayConcat));
            });
        }

        [Test]
        public async Task ApplyMissingName_NamesOnlyTheGivenObject()
        {
            FlowNamingTestApiConn apiConn = new();
            apiConn.CandidatesByQuery[FlowQueries.getFlowSvcGroupNamingCandidates] = [Candidate(42, null, (3, "group-3", true))];

            string? name = await new FlowNaming(apiConn).ApplyMissingNameAsync(FlowNamingKind.ServiceGroup, 42, []);

            Assert.That(name, Is.EqualTo("group-3"));
            Assert.That(apiConn.FilterByQuery[FlowQueries.getFlowSvcGroupNamingCandidates], Does.Contain("\"svcgrp_id\":{\"_eq\":42}"));
            Assert.That(apiConn.Updates, Is.EqualTo(new List<(string, long, string)> { (FlowMutations.updateFlowSvcGroups, 42, "group-3") }));
        }

        [Test]
        public async Task ApplyMissingName_ReturnsNullWhileTheDuplicateIsUnresolved()
        {
            FlowNamingTestApiConn apiConn = new();
            apiConn.CandidatesByQuery[FlowQueries.getFlowTimeObjectNamingCandidates] = [Candidate(5, null, (3, "a", false), (3, "b", false))];

            string? name = await new FlowNaming(apiConn).ApplyMissingNameAsync(FlowNamingKind.TimeObject, 5, []);

            Assert.That(name, Is.Null);
            Assert.That(apiConn.Updates, Is.Empty);
        }
    }
}
