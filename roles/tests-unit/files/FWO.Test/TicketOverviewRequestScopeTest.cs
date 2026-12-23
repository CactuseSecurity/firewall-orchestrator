using FWO.Data;
using FWO.Data.Workflow;
using FWO.Services.Workflow;
using FWO.Ui.Services;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// The pages of the ticket overview must not tell a requester anything about the tickets of others: with the request
    /// restriction (<see cref="WfHandler.RestrictToResponsibleRequests"/>), neither the tickets of a page nor whether a next
    /// page is offered may depend on whether tickets out of the scope of the requester match the search or a filter.
    /// </summary>
    [TestFixture]
    internal class TicketOverviewRequestScopeTest
    {
        private const int kUserId = 5;
        private const int kOtherUserId = 6;
        private const int kOpenState = 100;
        /// <summary>
        /// Tickets of others between two tickets of the requester: more than the 3750 tickets of ten batches of growing size,
        /// after which a partly filled page was once ended.
        /// </summary>
        private const int kForeignTicketsPerGap = 4000;
        private const long kNewestId = 2 * kForeignTicketsPerGap + 3;
        private const long kMiddleId = kForeignTicketsPerGap + 2;
        private const long kOldestId = 1;
        private const int kMaxPages = 5;
        private const string kSearchText = "vpn";
        private const string kMatchingTitle = "VPN access";
        private const string kOtherTitle = "Mail relay";

        private static readonly List<long> kOwnTicketIds = [kNewestId, kMiddleId, kOldestId];

        /// <summary>
        /// The requester's three matching tickets with many tickets of another user before the middle and the oldest one.
        /// </summary>
        /// <param name="foreignTitle">Returns the title of a ticket of the other user by its id.</param>
        private static List<WfTicket> StoredTickets(Func<long, string> foreignTitle)
        {
            List<WfTicket> tickets = [];
            for (long id = kNewestId; id >= kOldestId; id--)
            {
                bool own = kOwnTicketIds.Contains(id);
                tickets.Add(new WfTicket
                {
                    Id = id,
                    Title = own ? kMatchingTitle : foreignTitle(id),
                    StateId = kOpenState,
                    Requester = new UiUser { DbId = own ? kUserId : kOtherUserId, Name = own ? "alice" : "bob" }
                });
            }
            return tickets;
        }

        private static FancyItemsRequest Request(bool useColumnFilter, int page, int pageSize)
        {
            List<FancyColumnFilter> filters = useColumnFilter
                ? [new FancyColumnFilter(TicketOverviewQueryBuilder.kTitle, FancyColumnFilterOperator.Contains, kSearchText, null)]
                : [];
            return new FancyItemsRequest(useColumnFilter ? "" : kSearchText, null, false, filters, page, pageSize);
        }

        /// <summary>Loads the pages one after the other like the table, up to the first page without a next one.</summary>
        private static async Task<List<string>> LoadPages(Func<long, string> foreignTitle, bool useColumnFilter, int pageSize)
        {
            WfHandler handler = TicketOverviewRequesterVisibilityTest.CreateHandler(
                new TicketOverviewRequesterVisibilityTest.HasuraTicketApiConnection(StoredTickets(foreignTitle)),
                visibilityBased: false, restrictedToUserId: kUserId);
            TicketOverviewLoader loader = TicketOverviewRequesterVisibilityTest.CreateLoader(handler);
            List<string> pages = [];
            bool hasMore = true;
            while (hasMore && pages.Count < kMaxPages)
            {
                FancyItemsResult<WfTicket> result = await loader.Load(Request(useColumnFilter, pages.Count + 1, pageSize),
                    TicketOverviewRequesterVisibilityTest.Settings(handler), handler.TicketPagesAreUnfiltered, CancellationToken.None);
                hasMore = result.HasMore;
                pages.Add(DescribePage(result.Items.Select(ticket => ticket.Id), hasMore));
            }
            return pages;
        }

        private static string DescribePage(IEnumerable<long> ticketIds, bool hasMore)
        {
            return $"{string.Join(",", ticketIds)} next:{hasMore}";
        }

        /// <summary>The pages holding only the requester's tickets, a next page being offered only if it holds a ticket.</summary>
        private static List<string> ExpectedPages(int pageSize)
        {
            List<long[]> chunks = [.. kOwnTicketIds.Chunk(pageSize)];
            return [.. chunks.Select((chunk, index) => DescribePage(chunk, index < chunks.Count - 1))];
        }

        [Test]
        public async Task Load_TitlesOfForeignTicketsChangeNoPage([Values] bool useColumnFilter, [Values(1, 2, 3, 10)] int pageSize)
        {
            List<string> noForeignMatch = await LoadPages(_ => kOtherTitle, useColumnFilter, pageSize);
            List<string> allForeignMatch = await LoadPages(_ => kMatchingTitle, useColumnFilter, pageSize);
            List<string> newerForeignMatch = await LoadPages(id => id > kMiddleId ? kMatchingTitle : kOtherTitle, useColumnFilter, pageSize);
            List<string> olderForeignMatch = await LoadPages(id => id < kMiddleId ? kMatchingTitle : kOtherTitle, useColumnFilter, pageSize);

            List<string> expectedPages = ExpectedPages(pageSize);
            Assert.Multiple(() =>
            {
                Assert.That(noForeignMatch, Is.EqualTo(expectedPages));
                Assert.That(allForeignMatch, Is.EqualTo(expectedPages));
                Assert.That(newerForeignMatch, Is.EqualTo(expectedPages));
                Assert.That(olderForeignMatch, Is.EqualTo(expectedPages));
            });
        }
    }
}
