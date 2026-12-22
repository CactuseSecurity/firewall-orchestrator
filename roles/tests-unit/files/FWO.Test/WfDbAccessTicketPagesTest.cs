using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Data;
using FWO.Data.Workflow;
using FWO.Services.Workflow;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class WfDbAccessTicketPagesTest
    {
        private static readonly Dictionary<string, object> kWhere = new() { ["state_id"] = new Dictionary<string, object> { ["_lt"] = 600 } };
        private static readonly List<Dictionary<string, object>> kOrder = [new() { ["id"] = "desc" }];

        [Test]
        public async Task FetchTicketPage_WithoutFilter_LoadsOneTicketMoreThanThePage()
        {
            TicketPageApiConnection apiConnection = new(CreateTickets(10));
            WfDbAccess dbAccess = CreateDbAccess(apiConnection, new SimulatedUserConfig(), asAdmin: true, []);

            WfTicketPage page = await dbAccess.FetchTicketPage(new WfTicketPageQuery(kWhere, kOrder, 3, 4));

            Assert.Multiple(() =>
            {
                Assert.That(page.Tickets.Select(ticket => ticket.Id), Is.EqualTo(new long[] { 7, 6, 5, 4 }));
                Assert.That(page.HasMore, Is.True);
                Assert.That(page.NextOffset, Is.EqualTo(7));
                Assert.That(apiConnection.PageQueries, Has.Count.EqualTo(1));
                Assert.That(apiConnection.PageQueries[0].Query, Is.EqualTo(RequestQueries.getTicketsPaged));
                Assert.That(apiConnection.PageQueries[0].Limit, Is.EqualTo(5));
                Assert.That(apiConnection.PageQueries[0].Offset, Is.EqualTo(3));
                Assert.That(apiConnection.PageQueries[0].Where, Is.SameAs(kWhere));
                Assert.That(apiConnection.PageQueries[0].OrderBy, Is.SameAs(kOrder));
            });
        }

        [Test]
        public async Task FetchTicketPage_AtTheEnd_HasNoMoreTickets()
        {
            TicketPageApiConnection apiConnection = new(CreateTickets(5));
            WfDbAccess dbAccess = CreateDbAccess(apiConnection, new SimulatedUserConfig(), asAdmin: true, []);

            WfTicketPage page = await dbAccess.FetchTicketPage(new WfTicketPageQuery(kWhere, kOrder, 2, 4));

            Assert.Multiple(() =>
            {
                Assert.That(page.Tickets.Select(ticket => ticket.Id), Is.EqualTo(new long[] { 3, 2, 1 }));
                Assert.That(page.HasMore, Is.False);
                Assert.That(page.NextOffset, Is.EqualTo(5));
            });
        }

        [Test]
        public async Task FetchTicketPage_WithTicketFilter_FillsThePageAfterFiltering()
        {
            TicketPageApiConnection apiConnection = new(CreateTickets(200));
            WfDbAccess dbAccess = CreateDbAccess(apiConnection, new SimulatedUserConfig(), asAdmin: true, []);

            // only every tenth ticket is visible: 200, 190, ...
            WfTicketPage page = await dbAccess.FetchTicketPage(new WfTicketPageQuery(kWhere, kOrder, 0, 3), ticketFilter: ticket => ticket.Id % 10 == 0);

            Assert.Multiple(() =>
            {
                Assert.That(page.Tickets.Select(ticket => ticket.Id), Is.EqualTo(new long[] { 200, 190, 180 }));
                Assert.That(page.HasMore, Is.True);
                // the next page starts at ticket 170, the 31st ticket
                Assert.That(page.NextOffset, Is.EqualTo(30));
                Assert.That(apiConnection.PageQueries[0].Limit, Is.EqualTo(50));
            });
        }

        [Test]
        public async Task FetchTicketPage_WithTicketFilter_ContinuesOverSeveralBatches()
        {
            TicketPageApiConnection apiConnection = new(CreateTickets(120));
            WfDbAccess dbAccess = CreateDbAccess(apiConnection, new SimulatedUserConfig(), asAdmin: true, []);

            WfTicketPage page = await dbAccess.FetchTicketPage(new WfTicketPageQuery(kWhere, kOrder, 0, 2), ticketFilter: ticket => ticket.Id is 100 or 30 or 5);

            Assert.Multiple(() =>
            {
                Assert.That(page.Tickets.Select(ticket => ticket.Id), Is.EqualTo(new long[] { 100, 30 }));
                Assert.That(page.HasMore, Is.True);
                Assert.That(page.NextOffset, Is.EqualTo(115));
                Assert.That(apiConnection.PageQueries.Select(query => query.Offset), Is.EqualTo((List<int>)[0, 50, 100]));
            });
        }

        [Test]
        public async Task FetchTicketPage_EndsAfterTheBatchLimitIfThePageHoldsATicket()
        {
            TicketPageApiConnection apiConnection = new(CreateTickets(5000));
            WfDbAccess dbAccess = CreateDbAccess(apiConnection, new SimulatedUserConfig(), asAdmin: true, []);

            WfTicketPage page = await dbAccess.FetchTicketPage(new WfTicketPageQuery(kWhere, kOrder, 0, 5), ticketFilter: ticket => ticket.Id is 5000 or 10);

            Assert.Multiple(() =>
            {
                Assert.That(page.Tickets.Select(ticket => ticket.Id), Is.EqualTo(new long[] { 5000 }));
                Assert.That(page.HasMore, Is.True);
                Assert.That(page.NextOffset, Is.EqualTo(3300));
                // the first batch adds a ticket, so the second keeps its size; each further batch without a ticket doubles it up to 500
                Assert.That(apiConnection.PageQueries.Select(query => query.Limit),
                    Is.EqualTo((List<int>)[50, 50, 100, 200, 400, 500, 500, 500, 500, 500]));
            });
        }

        [Test]
        public async Task FetchTicketPage_Cancelled_EndsWhereLoadingStopped()
        {
            TicketPageApiConnection apiConnection = new(CreateTickets(100));
            WfDbAccess dbAccess = CreateDbAccess(apiConnection, new SimulatedUserConfig(), asAdmin: true, []);
            using CancellationTokenSource cancellation = new();
            int checkedTickets = 0;

            WfTicketPage page = await dbAccess.FetchTicketPage(new WfTicketPageQuery(kWhere, kOrder, 0, 5), ticketFilter: _ =>
            {
                // cancelled while the first batch is checked
                if (++checkedTickets == 1)
                {
                    cancellation.Cancel();
                }
                return false;
            }, cancellationToken: cancellation.Token);

            Assert.Multiple(() =>
            {
                Assert.That(page.Tickets, Is.Empty);
                Assert.That(page.HasMore, Is.True);
                Assert.That(page.NextOffset, Is.EqualTo(50));
                Assert.That(apiConnection.PageQueries, Has.Count.EqualTo(1));
            });
        }

        [Test]
        public async Task FetchTicketPage_AlreadyCancelled_LoadsNothing()
        {
            TicketPageApiConnection apiConnection = new(CreateTickets(10));
            WfDbAccess dbAccess = CreateDbAccess(apiConnection, new SimulatedUserConfig(), asAdmin: true, []);

            WfTicketPage page = await dbAccess.FetchTicketPage(new WfTicketPageQuery(kWhere, kOrder, 3, 5), cancellationToken: new CancellationToken(true));

            Assert.Multiple(() =>
            {
                Assert.That(page.Tickets, Is.Empty);
                Assert.That(page.NextOffset, Is.EqualTo(3));
                Assert.That(apiConnection.PageQueries, Is.Empty);
            });
        }

        [Test]
        public async Task FetchTicketPage_ContinuesAfterTheBatchLimitUntilATicketIsFound()
        {
            TicketPageApiConnection apiConnection = new(CreateTickets(4000));
            WfDbAccess dbAccess = CreateDbAccess(apiConnection, new SimulatedUserConfig(), asAdmin: true, []);

            WfTicketPage page = await dbAccess.FetchTicketPage(new WfTicketPageQuery(kWhere, kOrder, 0, 5), ticketFilter: ticket => ticket.Id == 3);

            Assert.Multiple(() =>
            {
                Assert.That(page.Tickets.Select(ticket => ticket.Id), Is.EqualTo(new long[] { 3 }));
                Assert.That(page.HasMore, Is.False);
                Assert.That(page.NextOffset, Is.EqualTo(4000));
                // 4000 tickets without a visible one take 11 queries thanks to the growing batches, not 80 of 50 tickets
                Assert.That(apiConnection.PageQueries.Select(query => query.Limit),
                    Is.EqualTo((List<int>)[50, 100, 200, 400, 500, 500, 500, 500, 500, 500, 500]));
            });
        }

        [Test]
        public async Task FetchTicketPage_OwnerBased_ShowsOnlyTicketsOfTheOwnersAndLoadsTheirRegistrationsOnce()
        {
            List<WfTicket> tickets = CreateTickets(120);
            TicketPageApiConnection apiConnection = new(tickets) { RegisteredTicketIds = [110, 20, 3] };
            SimulatedUserConfig userConfig = new() { ReqOwnerBased = true };
            WfDbAccess dbAccess = CreateDbAccess(apiConnection, userConfig, asAdmin: false, []);

            WfTicketPage page = await dbAccess.FetchTicketPage(new WfTicketPageQuery(kWhere, kOrder, 0, 2), [7]);

            Assert.Multiple(() =>
            {
                Assert.That(page.Tickets.Select(ticket => ticket.Id), Is.EqualTo(new long[] { 110, 20 }));
                Assert.That(page.HasMore, Is.True);
                Assert.That(page.NextOffset, Is.EqualTo(117));
                Assert.That(apiConnection.OwnerTicketQueries, Is.EqualTo(1));
            });
        }

        [Test]
        public async Task FetchTicketPage_OwnerBasedWithGivenRegistrations_DoesNotLoadThem()
        {
            TicketPageApiConnection apiConnection = new(CreateTickets(10));
            SimulatedUserConfig userConfig = new() { ReqOwnerBased = true };
            WfDbAccess dbAccess = CreateDbAccess(apiConnection, userConfig, asAdmin: false, []);

            WfTicketPage page = await dbAccess.FetchTicketPage(new WfTicketPageQuery(kWhere, kOrder, 0, 5), [7], null, [4]);

            Assert.Multiple(() =>
            {
                Assert.That(page.Tickets.Select(ticket => ticket.Id), Is.EqualTo(new long[] { 4 }));
                Assert.That(page.HasMore, Is.False);
                Assert.That(apiConnection.OwnerTicketQueries, Is.Zero);
            });
        }

        [Test]
        public async Task FetchTicketPage_WithWhereOnVisibleTasks_KeepsTheTicketsMatchingOnTheirRemainingTasks()
        {
            List<WfTicket> tickets = CreateTickets(4);
            tickets.ForEach(ticket => ticket.Tasks = [new WfReqTask { Id = ticket.Id * 10 }, new WfReqTask { Id = ticket.Id * 10 + 1 }]);
            TicketPageApiConnection apiConnection = new(tickets) { MatchingTicketIds = [4, 2] };
            WfDbAccess dbAccess = CreateDbAccess(apiConnection, new SimulatedUserConfig(), asAdmin: true, []);
            List<IReadOnlyCollection<long>> visibleTaskIds = [];
            Dictionary<string, object> exactWhere = new() { ["exact"] = true };
            Dictionary<string, object> whereOnVisibleTasks(IReadOnlyCollection<long> taskIds)
            {
                visibleTaskIds.Add(taskIds);
                return exactWhere;
            }
            // the ticket filter hides ticket 3 and the second task of each other ticket
            bool ticketFilter(WfTicket ticket)
            {
                ticket.Tasks = [ticket.Tasks[0]];
                return ticket.Id != 3;
            }

            WfTicketPage page = await dbAccess.FetchTicketPage(new WfTicketPageQuery(kWhere, kOrder, 0, 5, whereOnVisibleTasks), ticketFilter: ticketFilter);

            Assert.Multiple(() =>
            {
                Assert.That(page.Tickets.Select(ticket => ticket.Id), Is.EqualTo(new long[] { 4, 2 }));
                Assert.That(page.HasMore, Is.False);
                Assert.That(visibleTaskIds, Has.Count.EqualTo(1));
                Assert.That(visibleTaskIds[0], Is.EqualTo(new long[] { 40, 20, 10 }));
                Assert.That(apiConnection.TicketIdWheres, Has.Count.EqualTo(1));
                Assert.That(System.Text.Json.JsonSerializer.Serialize(apiConnection.TicketIdWheres[0]),
                    Is.EqualTo("""{"_and":[{"id":{"_in":[4,2,1]}},{"exact":true}]}"""));
            });
        }

        [Test]
        public async Task FetchTicketPage_WithWhereOnVisibleTasksAndNoVisibleTicket_DoesNotCheckTheTasks()
        {
            TicketPageApiConnection apiConnection = new(CreateTickets(3));
            WfDbAccess dbAccess = CreateDbAccess(apiConnection, new SimulatedUserConfig(), asAdmin: true, []);

            WfTicketPage page = await dbAccess.FetchTicketPage(new WfTicketPageQuery(kWhere, kOrder, 0, 5, _ => []), ticketFilter: _ => false);

            Assert.Multiple(() =>
            {
                Assert.That(page.Tickets, Is.Empty);
                Assert.That(apiConnection.TicketIdWheres, Is.Empty);
            });
        }

        [Test]
        public async Task FetchTicketPage_OwnerBasedWithoutOwners_ReturnsAnEmptyPageWithoutLoading()
        {
            TicketPageApiConnection apiConnection = new(CreateTickets(10));
            SimulatedUserConfig userConfig = new() { ReqOwnerBased = true };
            WfDbAccess dbAccess = CreateDbAccess(apiConnection, userConfig, asAdmin: false, []);

            WfTicketPage page = await dbAccess.FetchTicketPage(new WfTicketPageQuery(kWhere, kOrder, 5, 5), []);

            Assert.Multiple(() =>
            {
                Assert.That(page.Tickets, Is.Empty);
                Assert.That(page.HasMore, Is.False);
                Assert.That(page.NextOffset, Is.EqualTo(5));
                Assert.That(apiConnection.PageQueries, Is.Empty);
            });
        }

        [Test]
        public async Task FetchTicketPage_WithHandlerDisplay_UsesTheQueryWithHandlers()
        {
            TicketPageApiConnection apiConnection = new(CreateTickets(3));
            SimulatedUserConfig userConfig = new()
            {
                ReqTicketFieldVisibility = new TicketFieldVisibilityConfig { HandlerDisplayMode = TicketHandlerDisplayMode.AllActiveTasks }.ToConfigValue()
            };
            WfDbAccess dbAccess = CreateDbAccess(apiConnection, userConfig, asAdmin: true, []);

            await dbAccess.FetchTicketPage(new WfTicketPageQuery(kWhere, kOrder, 0, 5));

            Assert.That(apiConnection.PageQueries[0].Query, Is.EqualTo(RequestQueries.getTicketsWithHandlersPaged));
        }

        [Test]
        public async Task FetchTicketPage_NegativeStartAndPageSize_StartAtTheFirstTicketWithOneTicket()
        {
            TicketPageApiConnection apiConnection = new(CreateTickets(3));
            WfDbAccess dbAccess = CreateDbAccess(apiConnection, new SimulatedUserConfig(), asAdmin: true, []);

            WfTicketPage page = await dbAccess.FetchTicketPage(new WfTicketPageQuery(kWhere, kOrder, -4, 0));

            Assert.Multiple(() =>
            {
                Assert.That(page.Tickets.Select(ticket => ticket.Id), Is.EqualTo(new long[] { 3 }));
                Assert.That(page.HasMore, Is.True);
                Assert.That(page.NextOffset, Is.EqualTo(1));
            });
        }

        [Test]
        public async Task FetchTicketPage_ApiFailure_ReportsAndReturnsAnEmptyPage()
        {
            TicketPageApiConnection apiConnection = new(CreateTickets(3)) { Failing = true };
            List<string> messages = [];
            WfDbAccess dbAccess = CreateDbAccess(apiConnection, new SimulatedUserConfig(), asAdmin: true, messages);

            WfTicketPage page = await dbAccess.FetchTicketPage(new WfTicketPageQuery(kWhere, kOrder, 2, 5));

            Assert.Multiple(() =>
            {
                Assert.That(page.Tickets, Is.Empty);
                Assert.That(page.HasMore, Is.False);
                Assert.That(page.NextOffset, Is.EqualTo(2));
                Assert.That(messages, Has.Count.EqualTo(1));
            });
        }

        [Test]
        public async Task CountTickets_ReturnsTheAggregatedCount()
        {
            TicketPageApiConnection apiConnection = new(CreateTickets(3)) { Count = 4711 };
            WfDbAccess dbAccess = CreateDbAccess(apiConnection, new SimulatedUserConfig(), asAdmin: true, []);

            int count = await dbAccess.CountTickets(kWhere);

            Assert.Multiple(() =>
            {
                Assert.That(count, Is.EqualTo(4711));
                Assert.That(apiConnection.CountWhere, Is.SameAs(kWhere));
            });
        }

        /// <summary>Creates tickets ordered newest first: the highest id comes first.</summary>
        internal static List<WfTicket> CreateTickets(int count)
        {
            return [.. Enumerable.Range(1, count).Reverse().Select(id => new WfTicket { Id = id, Title = $"ticket {id}" })];
        }

        private static WfDbAccess CreateDbAccess(ApiConnection apiConnection, SimulatedUserConfig userConfig, bool asAdmin, List<string> messages)
        {
            WfHandler handler = new();
            ActionHandler actionHandler = new(apiConnection, handler);
            return new WfDbAccess((_, _, message, _) => messages.Add(message), userConfig, apiConnection, actionHandler, asAdmin, WorkflowPhases.request);
        }

        /// <summary>One paged ticket query as sent to the api.</summary>
        internal sealed record PageQuery(string Query, object Where, object OrderBy, int Limit, int Offset);

        /// <summary>
        /// Answers the paged ticket queries with the slice of the tickets at offset and limit, the owner ticket query with
        /// the registered tickets and the count query with the configured count.
        /// </summary>
        internal sealed class TicketPageApiConnection(List<WfTicket> tickets) : SimulatedApiConnection
        {
            public List<PageQuery> PageQueries { get; } = [];
            public List<long> RegisteredTicketIds { get; set; } = [];
            public int OwnerTicketQueries { get; private set; }
            public int Count { get; set; }
            public object? CountWhere { get; private set; }
            public bool Failing { get; set; }
            public List<long> MatchingTicketIds { get; set; } = [];
            public List<object> TicketIdWheres { get; } = [];

            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null,
                QueryChunkingOptions? chunkingOptions = null)
            {
                if (Failing)
                {
                    throw new InvalidOperationException("api not available");
                }
                if (query == RequestQueries.getTicketsPaged || query == RequestQueries.getTicketsWithHandlersPaged)
                {
                    int limit = (int)Variable(variables, "limit");
                    int offset = (int)Variable(variables, "offset");
                    PageQueries.Add(new PageQuery(query, Variable(variables, "where"), Variable(variables, "orderBy"), limit, offset));
                    return Task.FromResult((QueryResponseType)(object)tickets.Skip(offset).Take(limit).ToList());
                }
                if (query == RequestQueries.getOwnerTicketIds)
                {
                    OwnerTicketQueries++;
                    return Task.FromResult((QueryResponseType)(object)RegisteredTicketIds.ConvertAll(id => new TicketId { Id = id }));
                }
                if (query == RequestQueries.getTicketIds)
                {
                    TicketIdWheres.Add(Variable(variables, "where"));
                    return Task.FromResult((QueryResponseType)(object)MatchingTicketIds.ConvertAll(id => new WfTicket { Id = id }));
                }
                if (query == RequestQueries.getTicketCount)
                {
                    CountWhere = Variable(variables, "where");
                    return Task.FromResult((QueryResponseType)(object)new AggregateCount { Aggregate = new Aggregate { Count = Count } });
                }
                throw new NotImplementedException($"Unhandled query {query}");
            }

            private static object Variable(object? variables, string name)
            {
                return variables!.GetType().GetProperty(name)!.GetValue(variables)!;
            }
        }
    }
}
