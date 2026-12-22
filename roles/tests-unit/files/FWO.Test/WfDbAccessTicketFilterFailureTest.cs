using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Data;
using FWO.Data.Workflow;
using FWO.Services;
using FWO.Services.Workflow;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// A ticket filter that fails, e.g. on a malformed task, shows no tickets: the tickets before the filter may hold
    /// tasks the user may not see.
    /// </summary>
    [TestFixture]
    internal class WfDbAccessTicketFilterFailureTest
    {
        private static readonly Func<WfTicket, bool> FailingFilter = _ => throw new InvalidOperationException("The filter failed.");

        private static WfDbAccess CreateDbAccess(ApiConnection api, List<string> messages)
        {
            ActionHandler actionHandler = new(api, new WfHandler());
            return new WfDbAccess((_, _, message, _) => messages.Add(message), new SimulatedUserConfig(), api, actionHandler,
                false, WorkflowPhases.implementation, false);
        }

        [Test]
        public async Task FetchTickets_FailingTicketFilter_ShowsNoTickets()
        {
            List<string> messages = [];
            WfDbAccess dbAccess = CreateDbAccess(new TicketListApiConn(), messages);

            List<WfTicket> tickets = await dbAccess.FetchTickets(new StateMatrix { LowestInputState = 1, LowestEndState = 10 }, ticketFilter: FailingFilter);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(tickets, Is.Empty);
                Assert.That(messages, Has.Count.EqualTo(1));
            }
        }

        [Test]
        public async Task GetTicketsByParameters_FailingTicketFilter_ShowsNoTickets()
        {
            List<string> messages = [];
            WfDbAccess dbAccess = CreateDbAccess(new TicketListApiConn(), messages);

            List<WfTicket> tickets = await dbAccess.GetTicketsByParameters("generic", 0, 999, null, null, FailingFilter);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(tickets, Is.Empty);
                Assert.That(messages, Has.Count.EqualTo(1));
            }
        }

        /// <summary>Answers every ticket list query with one ticket.</summary>
        private sealed class TicketListApiConn : SimulatedApiConnection
        {
            public override Task<T> SendQueryAsync<T>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                if ((query == RequestQueries.getTickets || query == RequestQueries.getTicketsByParameters) && typeof(T) == typeof(List<WfTicket>))
                {
                    return Task.FromResult((T)(object)new List<WfTicket> { new() { Id = 1, StateId = 1 } });
                }
                throw new AssertionException($"Unexpected query: {query}");
            }
        }
    }
}
