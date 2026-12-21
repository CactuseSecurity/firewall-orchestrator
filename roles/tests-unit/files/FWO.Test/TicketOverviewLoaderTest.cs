using FWO.Data.Workflow;
using FWO.Services.Workflow;
using FWO.Ui.Services;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class TicketOverviewLoaderTest
    {
        private const int kPageSize = 2;
        private static readonly TicketOverviewSettings kSettings = new(false, 600, new Dictionary<int, string>(), new Dictionary<int, string>(),
            TimeZoneInfo.Utc);
        private static readonly List<FancyColumnFilter> kNoFilters = [];

        /// <summary>
        /// Simulates the ticket pages of a user who sees every third ticket: the visible tickets are 0, 3, 6, ...
        /// (counted by position), so a page of two tickets checks five positions.
        /// </summary>
        private sealed class FilteredPages
        {
            private const int kStep = 3;

            public List<WfTicketPageQuery> Queries { get; } = [];
            public List<CancellationToken> Tokens { get; } = [];
            public int TicketCount { get; set; } = 20;

            public Task<WfTicketPage> Load(WfTicketPageQuery query, CancellationToken cancellationToken)
            {
                Queries.Add(query);
                Tokens.Add(cancellationToken);
                int firstVisible = (query.StartOffset + kStep - 1) / kStep * kStep;
                List<int> visible = [.. Enumerable.Range(0, query.PageSize + 1).Select(index => firstVisible + index * kStep).Where(position => position < TicketCount)];
                List<WfTicket> tickets = [.. visible.Take(query.PageSize).Select(position => new WfTicket { Id = position })];
                bool hasMore = visible.Count > query.PageSize;
                return Task.FromResult(new WfTicketPage(tickets, hasMore, hasMore ? visible[query.PageSize] : TicketCount));
            }
        }

        private static FancyItemsRequest Request(int page, string search = "", int pageSize = kPageSize)
        {
            return new FancyItemsRequest(search, null, false, kNoFilters, page, pageSize);
        }

        private static Task<int?> NoCount(Dictionary<string, object> where) => Task.FromResult<int?>(null);

        [Test]
        public async Task Load_Unfiltered_StartsPagesAtMultiplesOfThePageSizeAndCountsOnce()
        {
            List<WfTicketPageQuery> queries = [];
            int counts = 0;
            TicketOverviewLoader loader = new((query, _) =>
            {
                queries.Add(query);
                return Task.FromResult(new WfTicketPage([new WfTicket { Id = query.StartOffset }], true, query.StartOffset + query.PageSize));
            }, where =>
            {
                counts++;
                return Task.FromResult<int?>(42);
            });

            FancyItemsResult<WfTicket> firstPage = await loader.Load(Request(1), kSettings, true, CancellationToken.None);
            FancyItemsResult<WfTicket> fifthPage = await loader.Load(Request(5), kSettings, true, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(queries.Select(query => query.StartOffset), Is.EqualTo((List<int>)[0, 8]));
                Assert.That(firstPage.TotalCount, Is.EqualTo(42));
                Assert.That(fifthPage.TotalCount, Is.EqualTo(42));
                Assert.That(fifthPage.HasMore, Is.True);
                Assert.That(counts, Is.EqualTo(1));
                Assert.That(queries[0].Where, Is.Not.Empty);
            });
        }

        [Test]
        public async Task Load_UnfilteredWithoutCount_CountsAgainNextTime()
        {
            int counts = 0;
            TicketOverviewLoader loader = new((query, _) => Task.FromResult(WfTicketPage.Empty(query.StartOffset)), where =>
            {
                counts++;
                return Task.FromResult<int?>(null);
            });

            FancyItemsResult<WfTicket> page = await loader.Load(Request(1), kSettings, true, CancellationToken.None);
            await loader.Load(Request(1), kSettings, true, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(page.TotalCount, Is.Null);
                Assert.That(counts, Is.EqualTo(2));
            });
        }

        [Test]
        public async Task Load_Filtered_ContinuesWhereThePreviousPageEnded()
        {
            FilteredPages pages = new();
            TicketOverviewLoader loader = new(pages.Load, NoCount);

            FancyItemsResult<WfTicket> firstPage = await loader.Load(Request(1), kSettings, false, CancellationToken.None);
            FancyItemsResult<WfTicket> secondPage = await loader.Load(Request(2), kSettings, false, CancellationToken.None);
            FancyItemsResult<WfTicket> firstPageAgain = await loader.Load(Request(1), kSettings, false, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(firstPage.Items.Select(ticket => ticket.Id), Is.EqualTo(new long[] { 0, 3 }));
                Assert.That(firstPage.TotalCount, Is.Null);
                Assert.That(secondPage.Items.Select(ticket => ticket.Id), Is.EqualTo(new long[] { 6, 9 }));
                Assert.That(firstPageAgain.Items.Select(ticket => ticket.Id), Is.EqualTo(new long[] { 0, 3 }));
                Assert.That(pages.Queries.Select(query => query.StartOffset), Is.EqualTo((List<int>)[0, 6, 0]));
            });
        }

        [Test]
        public async Task Load_FilteredPageAhead_LoadsThePagesInBetween()
        {
            FilteredPages pages = new();
            TicketOverviewLoader loader = new(pages.Load, NoCount);

            FancyItemsResult<WfTicket> thirdPage = await loader.Load(Request(3), kSettings, false, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(thirdPage.Items.Select(ticket => ticket.Id), Is.EqualTo(new long[] { 12, 15 }));
                Assert.That(thirdPage.HasMore, Is.True);
                Assert.That(pages.Queries.Select(query => query.StartOffset), Is.EqualTo((List<int>)[0, 6, 12]));
            });
        }

        [Test]
        public async Task Load_FilteredPageAfterTheEnd_ReturnsAnEmptyPage()
        {
            FilteredPages pages = new() { TicketCount = 5 };
            TicketOverviewLoader loader = new(pages.Load, NoCount);

            FancyItemsResult<WfTicket> page = await loader.Load(Request(3), kSettings, false, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(page.Items, Is.Empty);
                Assert.That(page.HasMore, Is.False);
                Assert.That(pages.Queries, Has.Count.EqualTo(1));
            });
        }

        [Test]
        public async Task Load_OtherSearchOrPageSize_StartsAgainAtTheFirstTicket()
        {
            FilteredPages pages = new();
            TicketOverviewLoader loader = new(pages.Load, NoCount);

            await loader.Load(Request(1), kSettings, false, CancellationToken.None);
            await loader.Load(Request(2, search: "fw"), kSettings, false, CancellationToken.None);
            await loader.Load(Request(2, search: "fw", pageSize: 3), kSettings, false, CancellationToken.None);

            Assert.That(pages.Queries.Select(query => query.StartOffset), Is.EqualTo((List<int>)[0, 0, 6, 0, 9]));
        }

        [Test]
        public async Task Clear_ForgetsThePagePositionsAndTheCount()
        {
            FilteredPages pages = new();
            int counts = 0;
            TicketOverviewLoader loader = new(pages.Load, where =>
            {
                counts++;
                return Task.FromResult<int?>(7);
            });

            await loader.Load(Request(1), kSettings, false, CancellationToken.None);
            await loader.Load(Request(1), kSettings, true, CancellationToken.None);
            loader.Clear();
            await loader.Load(Request(2), kSettings, false, CancellationToken.None);
            await loader.Load(Request(1), kSettings, true, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(pages.Queries.Select(query => query.StartOffset), Is.EqualTo((List<int>)[0, 0, 0, 6, 0]));
                Assert.That(counts, Is.EqualTo(2));
            });
        }

        [Test]
        public async Task Load_CancelledRequest_DoesNotRememberPagePositions()
        {
            FilteredPages pages = new();
            using CancellationTokenSource cancellation = new();
            TicketOverviewLoader loader = new((query, cancellationToken) =>
            {
                cancellation.Cancel();
                return pages.Load(query, cancellationToken);
            }, NoCount);

            await loader.Load(Request(2), kSettings, false, cancellation.Token);
            pages.Queries.Clear();
            await loader.Load(Request(2), kSettings, false, CancellationToken.None);

            // the position of page 2 was not stored by the cancelled request, so page 1 is loaded again first
            Assert.That(pages.Queries.Select(query => query.StartOffset), Is.EqualTo((List<int>)[0, 6]));
        }

        [TestCase(true)]
        [TestCase(false)]
        public async Task Load_PassesTheCancellationTokenToThePageLoader(bool unfiltered)
        {
            FilteredPages pages = new();
            using CancellationTokenSource cancellation = new();
            TicketOverviewLoader loader = new(pages.Load, NoCount);

            await loader.Load(Request(1), kSettings, unfiltered, cancellation.Token);

            Assert.That(pages.Tokens, Is.EqualTo((List<CancellationToken>)[cancellation.Token]));
        }
    }
}
