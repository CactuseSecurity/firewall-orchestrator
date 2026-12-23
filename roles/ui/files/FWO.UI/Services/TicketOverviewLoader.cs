using FWO.Data.Workflow;
using FWO.Services.Workflow;
using System.Text.Json;

namespace FWO.Ui.Services
{
    /// <summary>
    /// Loads the pages of the ticket overview for a FancyTable in server mode.
    /// If no filter removes tickets of the user (<see cref="WfHandler.TicketPagesAreUnfiltered"/>), a page starts at a
    /// multiple of the page size and the tickets are counted. Otherwise the pages are filled after filtering, so where a page
    /// starts is only known after the page before it was loaded: the loader remembers these positions, and a page further
    /// ahead is reached by loading the pages in between.
    /// </summary>
    /// <param name="loadPage">
    /// Loads one page of tickets, see <see cref="WfHandler.LoadTicketPage"/>; the token stops loading when a newer request
    /// replaced this one.
    /// </param>
    /// <param name="countTickets">Counts the tickets of a where expression, see <see cref="WfHandler.CountTickets"/>.</param>
    public sealed class TicketOverviewLoader(Func<WfTicketPageQuery, CancellationToken, Task<WfTicketPage>> loadPage,
        Func<Dictionary<string, object>, Task<int?>> countTickets)
    {
        private const int kFirstPage = 1;

        private readonly Dictionary<int, int> pageStarts = new() { [kFirstPage] = 0 };
        private readonly WorkflowTicketCountCache countCache = new();
        private string? querySignature;

        /// <summary>
        /// Forgets the page positions and the count, e.g. after tickets changed or closed tickets were shown or hidden.
        /// </summary>
        public void Clear()
        {
            querySignature = null;
            ResetPageStarts();
            countCache.Clear();
        }

        /// <summary>
        /// Loads the requested page of the overview.
        /// </summary>
        /// <param name="request">State of the table: search, column filters, sort, page and page size.</param>
        /// <param name="settings">Whether closed tickets are shown, and the names to resolve filters.</param>
        /// <param name="unfiltered">True if no filter removes tickets of the user.</param>
        /// <param name="cancellationToken">Cancelled when a newer request replaces this one.</param>
        /// <returns>The tickets of the page, whether more follow and, for unfiltered pages, the number of all matching tickets.</returns>
        public async Task<FancyItemsResult<WfTicket>> Load(FancyItemsRequest request, TicketOverviewSettings settings, bool unfiltered,
            CancellationToken cancellationToken)
        {
            TicketOverviewQuery query = TicketOverviewQueryBuilder.Build(request, settings);
            int pageSize = TicketOverviewQueryBuilder.PageSize(request);
            int page = Math.Max(request.Page, kFirstPage);
            RememberQuery(query, pageSize);

            WfTicketPage loadedPage;
            int? ticketCount = null;
            if (unfiltered)
            {
                ticketCount = await CountTickets(query.Where);
                loadedPage = await loadPage(new WfTicketPageQuery(query.Where, query.OrderBy, (page - 1) * pageSize, pageSize, query.WhereOnVisibleTasks),
                    cancellationToken);
            }
            else
            {
                loadedPage = await LoadFilteredPage(query, page, pageSize, cancellationToken);
            }
            return new FancyItemsResult<WfTicket>(loadedPage.Tickets, loadedPage.HasMore) { TotalCount = ticketCount };
        }

        /// <summary>
        /// Loads a page from the nearest page whose start is known, remembering where each following page starts.
        /// </summary>
        /// <returns>The page; an empty page if the tickets end before it.</returns>
        private async Task<WfTicketPage> LoadFilteredPage(TicketOverviewQuery query, int page, int pageSize, CancellationToken cancellationToken)
        {
            string? signature = querySignature;
            int currentPage = pageStarts.Keys.Where(knownPage => knownPage <= page).Max();
            WfTicketPage loadedPage = WfTicketPage.Empty(pageStarts[currentPage]);
            while (currentPage <= page)
            {
                loadedPage = await loadPage(new WfTicketPageQuery(query.Where, query.OrderBy, pageStarts[currentPage], pageSize, query.WhereOnVisibleTasks),
                    cancellationToken);
                if (signature != querySignature || cancellationToken.IsCancellationRequested)
                {
                    // a newer request replaced this one; its page positions must not be mixed with the current ones
                    return loadedPage;
                }
                if (loadedPage.HasMore)
                {
                    pageStarts[currentPage + 1] = loadedPage.NextOffset;
                }
                if (currentPage == page || !loadedPage.HasMore)
                {
                    break;
                }
                currentPage++;
            }
            return currentPage == page ? loadedPage : WfTicketPage.Empty(loadedPage.NextOffset);
        }

        /// <summary>
        /// Counts the tickets once per where expression, as counting is slower than loading a page.
        /// </summary>
        private async Task<int?> CountTickets(Dictionary<string, object> where)
        {
            if (countCache.TryGet(where, out int cachedCount))
            {
                return cachedCount;
            }
            int? ticketCount = await countTickets(where);
            if (ticketCount != null)
            {
                countCache.Store(where, ticketCount.Value);
            }
            return ticketCount;
        }

        /// <summary>
        /// Starts again with the first page if the tickets are selected or sorted otherwise, or the page size changed.
        /// </summary>
        private void RememberQuery(TicketOverviewQuery query, int pageSize)
        {
            string signature = JsonSerializer.Serialize(new { query.Where, query.OrderBy, pageSize });
            if (signature != querySignature)
            {
                querySignature = signature;
                ResetPageStarts();
            }
        }

        private void ResetPageStarts()
        {
            pageStarts.Clear();
            pageStarts[kFirstPage] = 0;
        }
    }
}
