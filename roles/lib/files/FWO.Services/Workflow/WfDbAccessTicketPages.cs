using FWO.Api.Client.Queries;
using FWO.Data;
using FWO.Data.Workflow;

namespace FWO.Services.Workflow
{
    public partial class WfDbAccess
    {
        /// <summary>
        /// Smallest number of tickets loaded at once while some of them may be filtered out. After each batch that adds no
        /// ticket to the page, the batch size doubles up to <see cref="kMaxTicketBatchSize"/>, so that a user who may see
        /// only few tickets reaches them with few queries.
        /// </summary>
        private const int kMinTicketBatchSize = 50;
        /// <summary>Largest number of tickets loaded at once.</summary>
        private const int kMaxTicketBatchSize = 500;
        /// <summary>
        /// Number of batches after which a page that already holds a ticket is returned, even if it is not full, so that a
        /// user who may see only few tickets does not wait for all tickets to be checked.
        /// </summary>
        private const int kMaxTicketBatchesPerPage = 10;

        private const string kIdField = "id";
        private const string kInOperator = "_in";
        private const string kAndOperator = "_and";

        /// <summary>
        /// Fetches one page of tickets with the overview of their request tasks, newest first unless the query orders
        /// otherwise. The owner based filter and the ticket filter run on the loaded tickets, so the page is filled with
        /// further tickets until it is full: a page holds only tickets the user may see, and it ends after
        /// <see cref="kMaxTicketBatchesPerPage"/> batches if it holds at least one.
        /// </summary>
        /// <param name="pageQuery">Where and order of the tickets, the start position and the page size.</param>
        /// <param name="ownerIds">The owners of the user, used if the workflow is owner based.</param>
        /// <param name="ticketFilter">Returns whether the ticket may be shown.</param>
        /// <param name="ownerTicketIds">
        /// The tickets registered for <paramref name="ownerIds"/>, if the caller has just loaded them; null to load them here.
        /// </param>
        /// <param name="cancellationToken">
        /// Stops loading further batches, e.g. when a newer request replaced this one; the page then ends where loading stopped.
        /// </param>
        /// <returns>The page; an empty page without further tickets if loading failed.</returns>
        public async Task<WfTicketPage> FetchTicketPage(WfTicketPageQuery pageQuery, List<int>? ownerIds = null,
            Func<WfTicket, bool>? ticketFilter = null, List<long>? ownerTicketIds = null, CancellationToken cancellationToken = default)
        {
            int startOffset = Math.Max(pageQuery.StartOffset, 0);
            try
            {
                bool filtersByOwner = UserConfig.ReqOwnerBased && !AsAdmin;
                if (filtersByOwner && (ownerIds == null || ownerIds.Count == 0))
                {
                    // the owner based filter removes all tickets of users without owners
                    return WfTicketPage.Empty(startOffset);
                }
                if (filtersByOwner)
                {
                    ownerTicketIds ??= (await ApiConnection.SendQueryAsync<List<TicketId>>(RequestQueries.getOwnerTicketIds, new { ownerIds }))
                        .ConvertAll(ticket => ticket.Id);
                }

                TicketPageCollector collector = new(Math.Max(pageQuery.PageSize, 1));
                TicketBatchFilter batchFilter = new(filtersByOwner, ownerIds, ticketFilter, ownerTicketIds);
                WfTicketPage page = await CollectTicketPage(pageQuery, startOffset, collector, batchFilter, cancellationToken);
                FinalizeTickets(page.Tickets, false);
                return page;
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, UserConfig.GetText("fetch_requests"), "", true);
                return WfTicketPage.Empty(startOffset);
            }
        }

        /// <summary>
        /// Counts the tickets matching a where expression. Only meaningful if no ticket filter removes tickets of the
        /// user; needs a role allowed to aggregate tickets (admin or auditor).
        /// </summary>
        /// <param name="where">Hasura where expression on request_ticket.</param>
        /// <returns>The number of matching tickets.</returns>
        public async Task<int> CountTickets(Dictionary<string, object> where)
        {
            AggregateCount count = await ApiConnection.SendQueryAsync<AggregateCount>(RequestQueries.getTicketCount, new { where });
            return count.Aggregate.Count;
        }

        /// <summary>
        /// Loads batches of tickets from the start position on until the page is full, the tickets end, the batch limit is
        /// reached with at least one ticket on the page or loading is cancelled.
        /// </summary>
        private async Task<WfTicketPage> CollectTicketPage(WfTicketPageQuery pageQuery, int startOffset, TicketPageCollector collector,
            TicketBatchFilter batchFilter, CancellationToken cancellationToken)
        {
            int batchSize = batchFilter.MayRemoveTickets
                ? Math.Clamp(collector.PageSize * 2, kMinTicketBatchSize, kMaxTicketBatchSize)
                : collector.PageSize + 1;
            string ticketQuery = HasTicketHandlerDisplayEnabled() ? RequestQueries.getTicketsWithHandlersPaged : RequestQueries.getTicketsPaged;
            int offset = startOffset;
            int batchCount = 0;
            while (batchCount < kMaxTicketBatchesPerPage || collector.Count == 0)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return collector.InterruptedPage(offset);
                }
                List<WfTicket> batch = await ApiConnection.SendQueryAsync<List<WfTicket>>(ticketQuery,
                    new { where = pageQuery.Where, orderBy = pageQuery.OrderBy, limit = batchSize, offset });
                List<WfTicket> visibleTickets = await FilterTicketBatch(batch, batchFilter);
                visibleTickets = await KeepTicketsMatchingOnVisibleTasks(visibleTickets, pageQuery.WhereOnVisibleTasks);
                int ticketsBefore = collector.Count;
                if (collector.Add(batch, visibleTickets, offset))
                {
                    return collector.FullPage();
                }
                offset += batch.Count;
                if (batch.Count < batchSize)
                {
                    return collector.LastPage(offset);
                }
                if (batchFilter.MayRemoveTickets && collector.Count == ticketsBefore)
                {
                    batchSize = Math.Min(batchSize * 2, kMaxTicketBatchSize);
                }
                batchCount++;
            }
            return collector.InterruptedPage(offset);
        }

        /// <summary>
        /// Applies the owner based filter and the ticket filter to a batch of tickets.
        /// </summary>
        private async Task<List<WfTicket>> FilterTicketBatch(List<WfTicket> batch, TicketBatchFilter batchFilter)
        {
            List<WfTicket> tickets = batchFilter.FiltersByOwner
                ? await FilterWrongOwnersOut(batch, batchFilter.OwnerIds, batchFilter.OwnerTicketIds)
                : batch;
            return ApplyTicketFilter(tickets, batchFilter.TicketFilter);
        }

        /// <summary>
        /// Keeps the tickets that match the exact where expression of the page when only the request tasks they still hold
        /// are compared, i.e. those the visibility filter left: a ticket must not be shown, nor hidden, only because of a
        /// request task the user may not see (e.g. its requestor).
        /// </summary>
        /// <param name="visibleTickets">Tickets the user may see, narrowed to the request tasks the user may see.</param>
        /// <param name="whereOnVisibleTasks">Builds the exact where expression, see <see cref="WfTicketPageQuery.WhereOnVisibleTasks"/>.</param>
        private async Task<List<WfTicket>> KeepTicketsMatchingOnVisibleTasks(List<WfTicket> visibleTickets,
            Func<IReadOnlyCollection<long>, Dictionary<string, object>>? whereOnVisibleTasks)
        {
            if (whereOnVisibleTasks == null || visibleTickets.Count == 0)
            {
                return visibleTickets;
            }
            List<long> ticketIds = visibleTickets.ConvertAll(ticket => ticket.Id);
            List<long> visibleTaskIds = [.. visibleTickets.SelectMany(ticket => ticket.Tasks).Select(task => task.Id)];
            Dictionary<string, object> ticketsOfBatch = new() { [kIdField] = new Dictionary<string, object> { [kInOperator] = ticketIds } };
            List<object> conditions = [ticketsOfBatch, whereOnVisibleTasks(visibleTaskIds)];
            Dictionary<string, object> where = new() { [kAndOperator] = conditions };
            List<WfTicket> matchingTickets = await ApiConnection.SendQueryAsync<List<WfTicket>>(RequestQueries.getTicketIds, new { where });
            HashSet<long> matchingTicketIds = [.. matchingTickets.Select(ticket => ticket.Id)];
            return visibleTickets.FindAll(ticket => matchingTicketIds.Contains(ticket.Id));
        }

        /// <summary>
        /// The filters a batch of tickets passes before its tickets are put on a page.
        /// </summary>
        private sealed record TicketBatchFilter(bool FiltersByOwner, List<int>? OwnerIds, Func<WfTicket, bool>? TicketFilter, List<long>? OwnerTicketIds)
        {
            /// <summary>Whether tickets of a batch may be removed, so that more tickets than a page are loaded at once.</summary>
            public bool MayRemoveTickets => FiltersByOwner || TicketFilter != null;
        }

        /// <summary>
        /// Collects the visible tickets of the loaded batches until one ticket more than a page was found; the position of
        /// that ticket is where the next page starts.
        /// </summary>
        private sealed class TicketPageCollector(int pageSize)
        {
            private readonly List<WfTicket> tickets = [];
            private int nextOffset;

            /// <summary>Maximum number of tickets on the page.</summary>
            public int PageSize { get; } = pageSize;

            /// <summary>Number of tickets collected so far.</summary>
            public int Count => tickets.Count;

            /// <summary>
            /// Adds the visible tickets of a batch in the order of the batch.
            /// </summary>
            /// <param name="batch">The loaded tickets.</param>
            /// <param name="visibleTickets">The tickets of the batch the user may see.</param>
            /// <param name="batchOffset">Position of the first ticket of the batch.</param>
            /// <returns>True if a visible ticket after a full page was found.</returns>
            public bool Add(List<WfTicket> batch, List<WfTicket> visibleTickets, int batchOffset)
            {
                HashSet<WfTicket> visible = new(visibleTickets, ReferenceEqualityComparer.Instance);
                for (int index = 0; index < batch.Count; index++)
                {
                    if (!visible.Contains(batch[index]))
                    {
                        continue;
                    }
                    if (tickets.Count == PageSize)
                    {
                        nextOffset = batchOffset + index;
                        return true;
                    }
                    tickets.Add(batch[index]);
                }
                return false;
            }

            /// <summary>A full page followed by a further visible ticket.</summary>
            public WfTicketPage FullPage() => new(tickets, true, nextOffset);

            /// <summary>The last page: no tickets follow.</summary>
            /// <param name="endOffset">Position after the last ticket.</param>
            public WfTicketPage LastPage(int endOffset) => new(tickets, false, endOffset);

            /// <summary>A page ended by the batch limit: further tickets may follow.</summary>
            /// <param name="checkedOffset">Position after the last checked ticket.</param>
            public WfTicketPage InterruptedPage(int checkedOffset) => new(tickets, true, checkedOffset);
        }
    }
}
