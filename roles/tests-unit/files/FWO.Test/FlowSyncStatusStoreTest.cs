using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Services;
using FWO.Services.Flow;
using NUnit.Framework;
using System.Reflection;

namespace FWO.Test
{
    [TestFixture]
    internal class FlowSyncStatusStoreTest
    {
        private static readonly DateTime kNow = new(2026, 12, 3, 10, 0, 0, DateTimeKind.Utc);

        private sealed class StatusApiConn : SimulatedApiConnection
        {
            public bool Fail { get; set; }
            public List<(string Query, int MgmId, DateTime Time, bool? Succeeded)> Calls { get; } = [];

            public override Task<T> SendQueryAsync<T>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                if (Fail)
                {
                    throw new InvalidOperationException("API not reachable");
                }
                int mgmId = (int)GetProperty(variables, "mgmId")!;
                if (query == FlowQueries.setFlowSyncStarted)
                {
                    Calls.Add((query, mgmId, (DateTime)GetProperty(variables, "startedAt")!, null));
                }
                else if (query == FlowQueries.setFlowSyncFinished)
                {
                    Calls.Add((query, mgmId, (DateTime)GetProperty(variables, "finishedAt")!, (bool)GetProperty(variables, "succeeded")!));
                }
                else
                {
                    throw new AssertionException($"Unexpected query: {query}");
                }
                return Task.FromResult((T)new object());
            }

            private static object? GetProperty(object? variables, string name)
            {
                return variables?.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public)?.GetValue(variables);
            }
        }

        [Test]
        public async Task MarkStartedAndFinished_RecordTheSyncOfTheManagement()
        {
            StatusApiConn apiConn = new();
            FlowSyncStatusStore store = new(apiConn);

            await store.MarkStartedAsync(7, kNow);
            await store.MarkFinishedAsync(7, kNow.AddSeconds(30), false);

            Assert.That(apiConn.Calls, Is.EqualTo(new List<(string, int, DateTime, bool?)>
            {
                (FlowQueries.setFlowSyncStarted, 7, kNow, null),
                (FlowQueries.setFlowSyncFinished, 7, kNow.AddSeconds(30), false)
            }));
        }

        [Test]
        public async Task MarkStartedAndFinished_DoNotInterruptTheSyncWhenTheWriteFails()
        {
            FlowSyncStatusStore store = new(new StatusApiConn { Fail = true });

            await Assert.DoesNotThrowAsync(() => store.MarkStartedAsync(7, kNow));
            await Assert.DoesNotThrowAsync(() => store.MarkFinishedAsync(7, kNow, true));
        }
    }
}
