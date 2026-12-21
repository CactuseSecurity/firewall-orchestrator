using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Data;
using FWO.Middleware.Server;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class OwnerChangeImportTrackerTest
    {
        [Test]
        public async Task AddOwnerChange_ReusesControlAndCompleteClosesAndResetsIt()
        {
            ImportControlApiConnection apiConnection = new();
            OwnerChangeImportTracker tracker = new(apiConnection);

            await tracker.AddOwnerChange(11, 12, ChangelogActionType.CHANGE, "source-a");
            await tracker.AddOwnerChange(12, 13, ChangelogActionType.CHANGE, "source-a");
            await tracker.CompleteImport(false);
            long nextControlId = await tracker.EnsureAnCreateImportControl();

            Assert.That(apiConnection.Queries.Count(query => query == ImportQueries.addImportForOwner), Is.EqualTo(2));
            Assert.That(apiConnection.Queries.Count(query => query == OwnerQueries.updateChangelogOwner), Is.EqualTo(2));
            Assert.That(apiConnection.Queries.Count(query => query == ImportQueries.updateImportControlForRuleOwnerFull), Is.EqualTo(1));
            Assert.That(nextControlId, Is.EqualTo(102));
            Assert.That(ReadVariable<bool>(apiConnection.LastCompletedVariables, "successful"), Is.False);
            Assert.That(ReadVariable<bool>(apiConnection.LastCompletedVariables, "rule_owner_mapping_done"), Is.False);
        }

        [Test]
        public async Task CompleteImport_WithoutControlDoesNotQuery()
        {
            ImportControlApiConnection apiConnection = new();
            OwnerChangeImportTracker tracker = new(apiConnection);

            await tracker.CompleteImport(true);

            Assert.That(apiConnection.Queries, Is.Empty);
        }

        [Test]
        public async Task EnsureAnCreateImportControl_RejectsEmptyInsertResult()
        {
            ImportControlApiConnection apiConnection = new() { ReturnEmptyInsert = true };
            OwnerChangeImportTracker tracker = new(apiConnection);

            await Assert.ThrowsAsync<InvalidOperationException>(async () => await tracker.EnsureAnCreateImportControl());
            Assert.That(apiConnection.Queries, Is.EqualTo((string[])[ImportQueries.addImportForOwner]));
        }

        private static T ReadVariable<T>(object? variables, string name) =>
            (T)(variables?.GetType().GetProperty(name)?.GetValue(variables)
                ?? throw new InvalidOperationException($"Missing {name} variable."));

        private sealed class ImportControlApiConnection : JobTestApiConnectionBase
        {
            public bool ReturnEmptyInsert { get; set; }
            public object? LastCompletedVariables { get; private set; }
            private int createdControls;

            protected override Task<QueryResponseType> HandleQueryAsync<QueryResponseType>(string query, object? variables,
                string? operationName, QueryChunkingOptions? chunkingOptions)
            {
                if (query == ImportQueries.addImportForOwner)
                {
                    int controlId = 100 + ++createdControls;
                    InsertImportControl result = new()
                    {
                        Returning = ReturnEmptyInsert ? [] : [new ImportControl { ControlId = controlId }]
                    };
                    return Task.FromResult((QueryResponseType)(object)result);
                }
                if (query == ImportQueries.updateImportControlForRuleOwnerFull)
                {
                    LastCompletedVariables = variables;
                    return Task.FromResult((QueryResponseType)(object)new ImportControl());
                }
                if (query == OwnerQueries.updateChangelogOwner)
                {
                    return Task.FromResult((QueryResponseType)(object)new object());
                }
                throw new InvalidOperationException($"Unexpected query: {query}");
            }
        }
    }
}
