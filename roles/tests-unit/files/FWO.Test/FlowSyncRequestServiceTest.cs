using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Data.Flow;
using FWO.Services;
using FWO.Services.Flow;
using NUnit.Framework;
using System.Reflection;

namespace FWO.Test
{
    [TestFixture]
    internal class FlowSyncRequestServiceTest
    {
        private sealed class RequestApiConn : SimulatedApiConnection
        {
            public List<(string Query, object? Variables)> Calls { get; } = [];

            public override Task<T> SendQueryAsync<T>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                Calls.Add((query, variables));
                if (query == FlowQueries.getFlowSyncRequests)
                {
                    return Task.FromResult((T)(object)new List<FlowSyncRequest> { new() { ManagementId = 4 } });
                }
                return Task.FromResult((T)(object)new MutationResult { AffectedRows = 1 });
            }
        }

        [Test]
        public async Task RequestAsync_RecordsOneRequestPerManagementWithoutWaitingFlag()
        {
            RequestApiConn apiConn = new();

            await FlowSyncRequestService.RequestAsync(apiConn, [3, 5, 3]);

            (string query, object? variables) = apiConn.Calls.Single();
            Assert.That(query, Is.EqualTo(FlowMutations.requestFlowSync));
            List<object> requests = (List<object>)GetProperty(variables, "requests")!;
            Assert.That(requests.Select(request => GetProperty(request, "mgm_id")), Is.EqualTo(new List<object?> { 3, 5 }));
            Assert.That(requests.All(request => (bool)GetProperty(request, "run_now")! == false), Is.True);
        }

        [Test]
        public async Task RequestAsync_WithRunNowUsesTheMutationThatSetsTheFlag()
        {
            RequestApiConn apiConn = new();

            await FlowSyncRequestService.RequestAsync(apiConn, [3], true);

            Assert.That(apiConn.Calls.Single().Query, Is.EqualTo(FlowMutations.requestFlowSyncNow));
            List<object> requests = (List<object>)GetProperty(apiConn.Calls.Single().Variables, "requests")!;
            Assert.That(GetProperty(requests.Single(), "run_now"), Is.EqualTo(true));
        }

        [Test]
        public async Task RequestAsync_AndCompleteAsync_SendNothingWithoutManagements()
        {
            RequestApiConn apiConn = new();

            await FlowSyncRequestService.RequestAsync(apiConn, []);
            await FlowSyncRequestService.CompleteAsync(apiConn, [], DateTime.UtcNow);

            Assert.That(apiConn.Calls, Is.Empty);
        }

        [Test]
        public async Task CompleteAsync_RemovesRequestsNotRenewedSinceTheStartOfTheSync()
        {
            RequestApiConn apiConn = new();
            DateTime runStart = new(2026, 12, 3, 10, 0, 0, DateTimeKind.Utc);

            await FlowSyncRequestService.CompleteAsync(apiConn, [4, 4, 6], runStart);

            (string query, object? variables) = apiConn.Calls.Single();
            Assert.That(query, Is.EqualTo(FlowQueries.deleteFlowSyncRequests));
            Assert.That(GetProperty(variables, "mgmIds"), Is.EqualTo(new List<int> { 4, 6 }));
            Assert.That(GetProperty(variables, "handledUntil"), Is.EqualTo(runStart));
        }

        [Test]
        public async Task GetRequestsAsync_ReturnsTheStoredRequests()
        {
            List<FlowSyncRequest> requests = await FlowSyncRequestService.GetRequestsAsync(new RequestApiConn());

            Assert.That(requests.Single().ManagementId, Is.EqualTo(4));
        }

        private static object? GetProperty(object? source, string name)
        {
            PropertyInfo? property = source?.GetType().GetProperty(name);
            return property?.GetValue(source);
        }
    }
}
