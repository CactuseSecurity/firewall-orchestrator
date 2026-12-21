using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Data;
using FWO.Data.Flow;
using FWO.Services;
using FWO.Services.Flow;
using NUnit.Framework;
using System.Reflection;

namespace FWO.Test
{
    [TestFixture]
    internal class FlowSyncSkipStoreTest
    {
        private const int kMgmId = 7;

        private sealed class StoreApiConn : SimulatedApiConnection
        {
            public int DeletedRows { get; set; }
            public bool Fail { get; set; }
            public int? StoredMgmId { get; private set; }
            public List<FlowSyncSkipCauseInsert> StoredCauses { get; private set; } = [];

            public override Task<T> SendQueryAsync<T>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                if (Fail)
                {
                    throw new InvalidOperationException("API not reachable");
                }
                if (query != FlowQueries.replaceFlowSyncSkipCauses)
                {
                    throw new AssertionException($"Unexpected query: {query}");
                }
                StoredMgmId = (int)GetProperty(variables, "mgmId")!;
                StoredCauses = (List<FlowSyncSkipCauseInsert>)GetProperty(variables, "causes")!;
                return Task.FromResult((T)(object)new MutationResult { AffectedRows = DeletedRows });
            }

            private static object? GetProperty(object? variables, string name)
            {
                PropertyInfo? property = variables?.GetType().GetProperty(name);
                return property?.GetValue(variables);
            }
        }

        [TestCase(0, false)]
        [TestCase(3, true)]
        public async Task ReplaceAsync_StoresCausesAndTellsWhetherThereWereStoredCausesBefore(int deletedRows, bool expectedHadCauses)
        {
            StoreApiConn apiConn = new() { DeletedRows = deletedRows };
            FlowSyncSkipReport report = new();
            report.AddSkippedRule(new Rule { Id = 4, Uid = "r-4" },
                [new FlowSyncSkipCause(FlowSyncSkipReason.NetworkObjectWithoutIp, FlowSyncSkipCauseFinder.kKindNetworkObject, 1, "www", "uid-1")]);

            bool? hadCauses = await new FlowSyncSkipStore(apiConn).ReplaceAsync(kMgmId, report);

            Assert.That(hadCauses, Is.EqualTo(expectedHadCauses));
            Assert.That(apiConn.StoredMgmId, Is.EqualTo(kMgmId));
            Assert.That(apiConn.StoredCauses.Single().NetworkObjectId, Is.EqualTo(1));
        }

        [Test]
        public async Task ReplaceAsync_ReturnsNullWhenTheWriteFails()
        {
            StoreApiConn apiConn = new() { Fail = true };

            bool? hadCauses = await new FlowSyncSkipStore(apiConn).ReplaceAsync(kMgmId, new FlowSyncSkipReport());

            Assert.That(hadCauses, Is.Null);
        }
    }
}
