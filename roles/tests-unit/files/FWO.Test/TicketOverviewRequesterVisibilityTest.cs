using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Data.Workflow;
using FWO.Middleware.Client;
using FWO.Services.Workflow;
using FWO.Ui.Services;
using NUnit.Framework;
using System.Reflection;
using System.Security.Claims;

namespace FWO.Test
{
    /// <summary>
    /// The requester search and column filter of the ticket overview must only compare the request tasks the user may see
    /// under the workflow visibility groups: a request task the user may not see must neither add a ticket to the results
    /// nor remove one from them. The tickets are loaded through the overview loader, the workflow handler with its real
    /// visibility filter and the db access, from an API that evaluates the where expressions like Hasura.
    /// </summary>
    [TestFixture]
    internal class TicketOverviewRequesterVisibilityTest
    {
        private const int kClosedFromState = 600;
        private const int kVisibleState = 100;
        private const int kHiddenState = 200;
        private const int kUserGroup = 1;
        private const int kOtherGroup = 2;
        private const long kMixedTicketId = 3;
        private const long kPlainTicketId = 2;
        private const long kHiddenTicketId = 1;
        private const string kVisibleRequestor = "Alice Visible";
        private const string kHiddenRequestor = "Harry Hidden";
        private const string kOtherHiddenRequestor = "Olga Other";
        private const string kVisibleHarry = "Harry Visible";
        /// <summary>
        /// Enough tickets that many batches of growing size are checked between two visible matches.
        /// </summary>
        private const int kManyTickets = 4000;
        private const long kNewestOfMany = kManyTickets + 2;
        private const long kOldestOfMany = 1;

        private static readonly Dictionary<int, string> kStateNames = new() { [kVisibleState] = "Visible", [kHiddenState] = "Hidden" };
        private static readonly Dictionary<int, string> kPriorityNames = [];
        private static readonly string kTaskType = WfTaskType.access.ToString();

        /// <summary>
        /// Ticket 3 holds a visible request task by <see cref="kVisibleRequestor"/> and a hidden one by the given requestor,
        /// ticket 2 a visible request task without requestor, ticket 1 only a hidden request task by <see cref="kVisibleRequestor"/>.
        /// </summary>
        private static List<WfTicket> StoredTickets(string hiddenRequestor)
        {
            return
            [
                Ticket(kMixedTicketId, "api-user", RequestTask(31, kVisibleState, kVisibleRequestor), RequestTask(32, kHiddenState, hiddenRequestor)),
                Ticket(kPlainTicketId, "bob", RequestTask(21, kVisibleState, null)),
                Ticket(kHiddenTicketId, "carol", RequestTask(11, kHiddenState, kVisibleRequestor))
            ];
        }

        /// <summary>
        /// The newest ticket and the oldest one (id 1) hold a visible request task by <see cref="kVisibleHarry"/>; each of the
        /// <see cref="kManyTickets"/> tickets in between holds a visible request task without requestor and a hidden one by
        /// the given requestor.
        /// </summary>
        private static List<WfTicket> ManyStoredTickets(string hiddenRequestor)
        {
            List<WfTicket> tickets = [Ticket(kNewestOfMany, "dave", RequestTask(kNewestOfMany * 10, kVisibleState, kVisibleHarry))];
            for (long id = kManyTickets + 1; id > 1; id--)
            {
                tickets.Add(Ticket(id, "erin", RequestTask(id * 10 + 1, kVisibleState, null), RequestTask(id * 10 + 2, kHiddenState, hiddenRequestor)));
            }
            tickets.Add(Ticket(kOldestOfMany, "frank", RequestTask(kOldestOfMany * 10, kVisibleState, kVisibleHarry)));
            return tickets;
        }

        private static WfTicket Ticket(long id, string userName, params WfReqTask[] tasks)
        {
            return new WfTicket { Id = id, Title = $"Ticket {id}", StateId = kVisibleState, Requester = new() { Name = userName }, Tasks = [.. tasks] };
        }

        private static WfReqTask RequestTask(long id, int stateId, string? requestor)
        {
            WfReqTask task = new() { Id = id, TicketId = id / 10, StateId = stateId, TaskType = kTaskType };
            if (requestor != null)
            {
                task.SetAddInfo(AdditionalInfoKeys.RequestorName, requestor);
            }
            return task;
        }

        private static FancyItemsRequest Search(string searchText, int page = 1, int pageSize = 10)
        {
            return new FancyItemsRequest(searchText, null, false, [], page, pageSize);
        }

        private static FancyItemsRequest RequesterFilter(FancyColumnFilterOperator filterOperator, string value, int page = 1, int pageSize = 10)
        {
            return new FancyItemsRequest("", null, false, [new FancyColumnFilter(TicketOverviewQueryBuilder.kRequester, filterOperator, value, null)],
                page, pageSize);
        }

        private static IEnumerable<TestCaseData> Requests()
        {
            yield return new TestCaseData(Search("harry"), Array.Empty<long>()).SetName("Search for the hidden requestor");
            yield return new TestCaseData(Search("olga"), Array.Empty<long>()).SetName("Search for the other hidden requestor");
            yield return new TestCaseData(Search("alice"), new[] { kMixedTicketId }).SetName("Search for the visible requestor");
            yield return new TestCaseData(RequesterFilter(FancyColumnFilterOperator.Contains, "harry"), Array.Empty<long>())
                .SetName("Requester contains the hidden requestor");
            yield return new TestCaseData(RequesterFilter(FancyColumnFilterOperator.Equals, kOtherHiddenRequestor), Array.Empty<long>())
                .SetName("Requester equals the other hidden requestor");
            yield return new TestCaseData(RequesterFilter(FancyColumnFilterOperator.Contains, "alice"), new[] { kMixedTicketId })
                .SetName("Requester contains the visible requestor");
            yield return new TestCaseData(RequesterFilter(FancyColumnFilterOperator.NotContains, "harry"), new[] { kMixedTicketId, kPlainTicketId })
                .SetName("Requester does not contain the hidden requestor");
            yield return new TestCaseData(RequesterFilter(FancyColumnFilterOperator.NotEquals, kOtherHiddenRequestor), new[] { kMixedTicketId, kPlainTicketId })
                .SetName("Requester does not equal the other hidden requestor");
            yield return new TestCaseData(RequesterFilter(FancyColumnFilterOperator.NotContains, "alice"), new[] { kPlainTicketId })
                .SetName("Requester does not contain the visible requestor");
        }

        [TestCaseSource(nameof(Requests))]
        public async Task Load_ComparesOnlyTheRequestTasksTheUserMaySee(FancyItemsRequest request, long[] expectedTicketIds)
        {
            List<long> withHiddenRequestor = await LoadTicketIds(request, kHiddenRequestor);
            List<long> withOtherHiddenRequestor = await LoadTicketIds(request, kOtherHiddenRequestor);

            Assert.Multiple(() =>
            {
                Assert.That(withHiddenRequestor, Is.EqualTo(expectedTicketIds));
                Assert.That(withOtherHiddenRequestor, Is.EqualTo(withHiddenRequestor));
            });
        }

        /// <summary>
        /// The tickets loaded from the database must not depend on a hidden request task either: they decide where the
        /// batches and the following pages start.
        /// </summary>
        [TestCaseSource(nameof(Requests))]
        public async Task Load_HiddenRequestorChangesNoLoadedTicket(FancyItemsRequest request, long[] expectedTicketIds)
        {
            HasuraTicketApiConnection withHiddenRequestor = new(StoredTickets(kHiddenRequestor));
            HasuraTicketApiConnection withOtherHiddenRequestor = new(StoredTickets(kOtherHiddenRequestor));

            List<long> ticketIds = await LoadTicketIds(CreateHandler(withHiddenRequestor), request);
            await LoadTicketIds(CreateHandler(withOtherHiddenRequestor), request);

            Assert.Multiple(() =>
            {
                Assert.That(ticketIds, Is.EqualTo(expectedTicketIds));
                Assert.That(withHiddenRequestor.LoadedBatches, Is.Not.Empty);
                Assert.That(withOtherHiddenRequestor.LoadedBatches, Is.EqualTo(withHiddenRequestor.LoadedBatches));
            });
        }

        private static IEnumerable<TestCaseData> MultiPageRequests()
        {
            yield return new TestCaseData((Func<int, FancyItemsRequest>)(page => Search("harry", page, 1))).SetName("Search over several pages");
            yield return new TestCaseData((Func<int, FancyItemsRequest>)(page => RequesterFilter(FancyColumnFilterOperator.Contains, "harry", page, 1)))
                .SetName("Requester filter over several pages");
        }

        /// <summary>
        /// Over several pages, with many tickets between the matches, the pages must not change when only the requestor of
        /// the hidden request tasks changes from a matching to a non-matching one, while the visible requestor still matches:
        /// neither which visible ticket is on which page nor whether a next page is offered.
        /// </summary>
        [TestCaseSource(nameof(MultiPageRequests))]
        public async Task Load_SeveralPages_HiddenRequestorChangesNoPage(Func<int, FancyItemsRequest> requestOfPage)
        {
            List<(List<long> Tickets, bool HasMore)> withHiddenRequestor = await LoadPages(ManyStoredTickets(kHiddenRequestor), requestOfPage);
            List<(List<long> Tickets, bool HasMore)> withOtherHiddenRequestor = await LoadPages(ManyStoredTickets(kOtherHiddenRequestor), requestOfPage);

            Assert.Multiple(() =>
            {
                Assert.That(withHiddenRequestor[0], Is.EqualTo((new List<long> { kNewestOfMany }, true)));
                Assert.That(withHiddenRequestor[1], Is.EqualTo((new List<long> { kOldestOfMany }, false)));
                Assert.That(withOtherHiddenRequestor[0].Tickets, Is.EqualTo(withHiddenRequestor[0].Tickets));
                Assert.That(withOtherHiddenRequestor[0].HasMore, Is.EqualTo(withHiddenRequestor[0].HasMore));
                Assert.That(withOtherHiddenRequestor[1].Tickets, Is.EqualTo(withHiddenRequestor[1].Tickets));
                Assert.That(withOtherHiddenRequestor[1].HasMore, Is.EqualTo(withHiddenRequestor[1].HasMore));
            });
        }

        /// <summary>Loads the first two pages with one loader, as the table does when the user goes to the next page.</summary>
        private static async Task<List<(List<long> Tickets, bool HasMore)>> LoadPages(List<WfTicket> storedTickets,
            Func<int, FancyItemsRequest> requestOfPage)
        {
            WfHandler handler = CreateHandler(new HasuraTicketApiConnection(storedTickets));
            TicketOverviewLoader loader = CreateLoader(handler);
            List<(List<long> Tickets, bool HasMore)> pages = [];
            for (int page = 1; page <= 2; page++)
            {
                FancyItemsResult<WfTicket> result = await loader.Load(requestOfPage(page), Settings(handler), handler.TicketPagesAreUnfiltered,
                    CancellationToken.None);
                pages.Add(([.. result.Items.Select(ticket => ticket.Id)], result.HasMore));
            }
            return pages;
        }

        [Test]
        public async Task Load_WithoutRequesterFilter_ChecksNoRequestTasks()
        {
            HasuraTicketApiConnection apiConnection = new(StoredTickets(kHiddenRequestor));
            WfHandler handler = CreateHandler(apiConnection);

            List<long> ticketIds = await LoadTicketIds(handler, Search(""));

            Assert.Multiple(() =>
            {
                Assert.That(ticketIds, Is.EqualTo(new[] { kMixedTicketId, kPlainTicketId }));
                Assert.That(apiConnection.TicketIdQueries, Is.Zero);
            });
        }

        [Test]
        public async Task Load_WithoutVisibilityGroups_ComparesAllRequestTasksInOneQuery()
        {
            HasuraTicketApiConnection apiConnection = new(StoredTickets(kHiddenRequestor));
            WfHandler handler = CreateHandler(apiConnection, visibilityBased: false);

            List<long> ticketIds = await LoadTicketIds(handler, Search("harry"));

            Assert.Multiple(() =>
            {
                Assert.That(handler.TicketPagesNarrowRequestTasks, Is.False);
                Assert.That(ticketIds, Is.EqualTo(new[] { kMixedTicketId }));
                Assert.That(apiConnection.TicketIdQueries, Is.Zero);
            });
        }

        private static async Task<List<long>> LoadTicketIds(FancyItemsRequest request, string hiddenRequestor)
        {
            HasuraTicketApiConnection apiConnection = new(StoredTickets(hiddenRequestor));
            return await LoadTicketIds(CreateHandler(apiConnection), request);
        }

        private static async Task<List<long>> LoadTicketIds(WfHandler handler, FancyItemsRequest request)
        {
            FancyItemsResult<WfTicket> result = await CreateLoader(handler).Load(request, Settings(handler), handler.TicketPagesAreUnfiltered,
                CancellationToken.None);
            return [.. result.Items.Select(ticket => ticket.Id)];
        }

        internal static TicketOverviewLoader CreateLoader(WfHandler handler)
        {
            return new TicketOverviewLoader((pageQuery, cancellationToken) => handler.LoadTicketPage(pageQuery, cancellationToken), handler.CountTickets);
        }

        internal static TicketOverviewSettings Settings(WfHandler handler)
        {
            return new TicketOverviewSettings(false, kClosedFromState, kStateNames, kPriorityNames, TimeZoneInfo.Utc, handler.TicketPagesNarrowRequestTasks);
        }

        /// <summary>
        /// A requester whose visibility group grants the visible state of request tasks, but not the hidden one.
        /// </summary>
        /// <param name="apiConnection">The API holding the tickets.</param>
        /// <param name="visibilityBased">Whether the workflow uses visibility groups.</param>
        /// <param name="restrictedToUserId">Id of the user if only the tickets the user is responsible for may be shown, else null.</param>
        internal static WfHandler CreateHandler(HasuraTicketApiConnection apiConnection, bool visibilityBased = true, int? restrictedToUserId = null)
        {
            SimulatedUserConfig userConfig = new() { ReqVisibilityBased = visibilityBased };
            userConfig.User.Roles = [Roles.Requester];
            userConfig.User.DbId = restrictedToUserId ?? userConfig.User.DbId;
            userConfig.User.WorkflowVisibilityGroupIds = [kUserGroup];
            ClaimsPrincipal user = new(new ClaimsIdentity(userConfig.User.Roles.Select(role => new Claim(ClaimTypes.Role, role)), "Test"));
            static void display(Exception? exception, string title, string message, bool isError) => Assert.Fail($"{title}: {exception?.Message}");
            WfHandler handler = new(display, userConfig, user, apiConnection, new MiddlewareClient("http://localhost/"), WorkflowPhases.request)
            {
                RestrictToResponsibleRequests = restrictedToUserId != null,
                MasterStateMatrix = new StateMatrix()
            };
            StateMatrixDict matrices = (StateMatrixDict)typeof(WfHandler).GetField("stateMatrixDict", BindingFlags.NonPublic | BindingFlags.Instance)!
                .GetValue(handler)!;
            matrices.Matrices[kTaskType] = new StateMatrix { StateVisibilityGroupIds = { [kVisibleState] = [kUserGroup], [kHiddenState] = [kOtherGroup] } };
            WfDbAccess dbAccess = new(display, userConfig, apiConnection, new ActionHandler(apiConnection, handler), false, WorkflowPhases.request);
            typeof(WfHandler).GetField("dbAcc", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(handler, dbAccess);
            handler.InitDone = true;
            return handler;
        }

        /// <summary>
        /// Answers the ticket page and ticket id queries by evaluating their where expressions on the stored tickets with all
        /// their request tasks, newest first. The tickets of a page are returned as copies with their own list of request
        /// tasks, as the visibility filter narrows the loaded tickets in place, and the stored tickets must keep all tasks.
        /// </summary>
        internal sealed class HasuraTicketApiConnection(List<WfTicket> storedTickets) : SimulatedApiConnection
        {
            private readonly List<WfTicket> newestFirst = [.. storedTickets.OrderByDescending(ticket => ticket.Id)];

            public int TicketIdQueries { get; private set; }

            /// <summary>The ids of the tickets each page query returned, in the order of the queries.</summary>
            public List<List<long>> LoadedBatches { get; } = [];

            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null,
                QueryChunkingOptions? chunkingOptions = null)
            {
                Func<WfTicket, bool?> matches = HasuraTicketConditionEvaluator.Compile((Dictionary<string, object>)Variable(variables, "where"));
                if (query == RequestQueries.getTicketsPaged || query == RequestQueries.getTicketsWithHandlersPaged)
                {
                    int limit = (int)Variable(variables, "limit");
                    int offset = (int)Variable(variables, "offset");
                    List<WfTicket> batch = [.. newestFirst.Where(ticket => matches(ticket) == true).Skip(offset).Take(limit).Select(Copy)];
                    LoadedBatches.Add(batch.ConvertAll(ticket => ticket.Id));
                    return Task.FromResult((QueryResponseType)(object)batch);
                }
                if (query == RequestQueries.getTicketIds)
                {
                    TicketIdQueries++;
                    List<WfTicket> ticketIds = [.. newestFirst.Where(ticket => matches(ticket) == true).Select(ticket => new WfTicket { Id = ticket.Id })];
                    return Task.FromResult((QueryResponseType)(object)ticketIds);
                }
                throw new NotImplementedException($"Unhandled query {query}");
            }

            private static WfTicket Copy(WfTicket ticket)
            {
                return new WfTicket { Id = ticket.Id, Title = ticket.Title, StateId = ticket.StateId, Requester = ticket.Requester, Tasks = [.. ticket.Tasks] };
            }

            private static object Variable(object? variables, string name)
            {
                return variables!.GetType().GetProperty(name)!.GetValue(variables)!;
            }
        }
    }
}
