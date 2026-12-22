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

        private static readonly Dictionary<int, string> kStateNames = new() { [kVisibleState] = "Visible", [kHiddenState] = "Hidden" };
        private static readonly Dictionary<int, string> kPriorityNames = [];
        private static readonly string kTaskType = WfTaskType.access.ToString();

        /// <summary>
        /// Ticket 3 holds a visible request task by <see cref="kVisibleRequestor"/> and a hidden one by the given requestor,
        /// ticket 2 a visible request task without requestor, ticket 1 only a hidden request task by <see cref="kVisibleRequestor"/>.
        /// Each call creates new tickets, as the visibility filter narrows the loaded tickets in place.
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

        private static FancyItemsRequest Search(string searchText)
        {
            return new FancyItemsRequest(searchText, null, false, [], 1, 10);
        }

        private static FancyItemsRequest RequesterFilter(FancyColumnFilterOperator filterOperator, string value)
        {
            return new FancyItemsRequest("", null, false, [new FancyColumnFilter(TicketOverviewQueryBuilder.kRequester, filterOperator, value, null)], 1, 10);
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

        [Test]
        public async Task Load_WithoutRequesterFilter_ChecksNoRequestTasks()
        {
            HasuraTicketApiConnection apiConnection = new(() => StoredTickets(kHiddenRequestor));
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
            HasuraTicketApiConnection apiConnection = new(() => StoredTickets(kHiddenRequestor));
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
            HasuraTicketApiConnection apiConnection = new(() => StoredTickets(hiddenRequestor));
            return await LoadTicketIds(CreateHandler(apiConnection), request);
        }

        private static async Task<List<long>> LoadTicketIds(WfHandler handler, FancyItemsRequest request)
        {
            TicketOverviewLoader loader = new((pageQuery, cancellationToken) => handler.LoadTicketPage(pageQuery, cancellationToken), handler.CountTickets);
            TicketOverviewSettings settings = new(false, kClosedFromState, kStateNames, kPriorityNames, TimeZoneInfo.Utc,
                handler.TicketPagesNarrowRequestTasks);
            FancyItemsResult<WfTicket> result = await loader.Load(request, settings, handler.TicketPagesAreUnfiltered, CancellationToken.None);
            return [.. result.Items.Select(ticket => ticket.Id)];
        }

        /// <summary>
        /// A requester whose visibility group grants the visible state of request tasks, but not the hidden one.
        /// </summary>
        private static WfHandler CreateHandler(HasuraTicketApiConnection apiConnection, bool visibilityBased = true)
        {
            SimulatedUserConfig userConfig = new() { ReqVisibilityBased = visibilityBased };
            userConfig.User.Roles = [Roles.Requester];
            userConfig.User.WorkflowVisibilityGroupIds = [kUserGroup];
            ClaimsPrincipal user = new(new ClaimsIdentity(userConfig.User.Roles.Select(role => new Claim(ClaimTypes.Role, role)), "Test"));
            static void display(Exception? exception, string title, string message, bool isError) => Assert.Fail($"{title}: {exception?.Message}");
            WfHandler handler = new(display, userConfig, user, apiConnection, new MiddlewareClient("http://localhost/"), WorkflowPhases.request)
            {
                RestrictToResponsibleRequests = false,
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
        /// their request tasks, newest first.
        /// </summary>
        private sealed class HasuraTicketApiConnection(Func<List<WfTicket>> storedTickets) : SimulatedApiConnection
        {
            public int TicketIdQueries { get; private set; }

            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null,
                QueryChunkingOptions? chunkingOptions = null)
            {
                Dictionary<string, object> where = (Dictionary<string, object>)Variable(variables, "where");
                List<WfTicket> matchingTickets = [.. storedTickets()
                    .Where(ticket => HasuraTicketConditionEvaluator.Evaluate(where, ticket) == true)
                    .OrderByDescending(ticket => ticket.Id)];
                if (query == RequestQueries.getTicketsPaged || query == RequestQueries.getTicketsWithHandlersPaged)
                {
                    int limit = (int)Variable(variables, "limit");
                    int offset = (int)Variable(variables, "offset");
                    return Task.FromResult((QueryResponseType)(object)matchingTickets.Skip(offset).Take(limit).ToList());
                }
                if (query == RequestQueries.getTicketIds)
                {
                    TicketIdQueries++;
                    List<WfTicket> ticketIds = matchingTickets.ConvertAll(ticket => new WfTicket { Id = ticket.Id });
                    return Task.FromResult((QueryResponseType)(object)ticketIds);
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
