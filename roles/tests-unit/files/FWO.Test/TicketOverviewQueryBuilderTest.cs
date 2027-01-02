using FWO.Data.Workflow;
using FWO.Ui.Services;
using NUnit.Framework;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FWO.Test
{
    [TestFixture]
    [Parallelizable]
    internal class TicketOverviewQueryBuilderTest
    {
        private const int kClosedFromState = 600;
        private const string kOpenCondition = """{"state_id":{"_lt":600}}""";
        private const string kDefaultOrder = """[{"id":"desc"}]""";

        private static readonly Dictionary<int, string> kStateNames = new() { [100] = "Draft", [500] = "In Progress", [600] = "Done", [610] = "Rejected" };
        private static readonly Dictionary<int, string> kPriorityNames = new() { [1] = "Highest", [2] = "High", [3] = "Normal" };
        private static readonly List<FancyColumnFilter> kNoFilters = [];
        private static readonly TimeZoneInfo kBerlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

        private static FancyItemsRequest Request(string search = "", string? sortKey = null, bool ascending = true, FancyColumnFilter? filter = null, int pageSize = 10)
        {
            List<FancyColumnFilter> filters = filter == null ? kNoFilters : [filter];
            return new FancyItemsRequest(search, sortKey, ascending, filters, 1, pageSize);
        }

        private static TicketOverviewQuery Build(FancyItemsRequest request, bool includeClosed = false, bool narrowsRequestTasks = false)
        {
            return TicketOverviewQueryBuilder.Build(request,
                new TicketOverviewSettings(includeClosed, kClosedFromState, kStateNames, kPriorityNames, kBerlin, narrowsRequestTasks));
        }

        /// <summary>
        /// The requester condition (see <see cref="TicketRequesterFilter"/>) as JSON: the user name compared by the like
        /// pattern, a requester of the additional info matching the regular expression of the operator and value, or the
        /// requestor name or id of a request task where the ticket leaves it blank.
        /// </summary>
        /// <param name="userNamePattern">The like pattern of the user name.</param>
        /// <param name="positiveOperator">The operator.</param>
        /// <param name="value">The text to compare with.</param>
        /// <param name="taskIds">The request tasks compared, as JSON array; null for all request tasks.</param>
        /// <summary>Task ids argument of <see cref="RequesterJson"/> for a condition that assumes any task may match.</summary>
        private const string kAnyTaskMayMatch = "any";

        private static string RequesterJson(string userNamePattern, FancyColumnFilterOperator positiveOperator, string value, string? taskIds = null)
        {
            string additionalInfoPattern = TicketRequesterFilter.AdditionalInfoPattern(positiveOperator, value);
            return """{"_or":[{"uiuser":{"uiuser_username":{"_ilike":""" + ToJson(userNamePattern)
                + """}}},{"additional_info":{"_is_null":false,"_iregex":""" + ToJson(additionalInfoPattern) + "}},"
                + TaskRequestorJson(AdditionalInfoKeys.RequestorName, positiveOperator, value, taskIds) + ","
                + TaskRequestorJson(AdditionalInfoKeys.RequestorId, positiveOperator, value, taskIds) + "]}";
        }

        /// <summary>
        /// The expected condition on the requestor of the tasks for one key: compared on all tasks if <paramref name="taskIds"/>
        /// is null, on the listed ones otherwise, and on none but assumed to match for <see cref="kAnyTaskMayMatch"/>.
        /// </summary>
        private static string TaskRequestorJson(string key, FancyColumnFilterOperator positiveOperator, string value, string? taskIds)
        {
            string ticketLeavesBlank = """{"_or":[{"additional_info":{"_is_null":true}},{"_not":{"additional_info":{"_iregex":"""
                + ToJson(TicketRequesterFilter.NonBlankValuePattern(key)) + "}}}]}";
            if (taskIds == kAnyTaskMayMatch)
            {
                return ticketLeavesBlank;
            }
            string requestorMatches = """{"additional_info":{"_iregex":"""
                + ToJson(TicketRequesterFilter.TaskAdditionalInfoPattern(key, positiveOperator, value)) + "}}";
            string taskCondition = taskIds == null ? requestorMatches : """{"_and":[{"id":{"_in":""" + taskIds + "}}," + requestorMatches + "]}";
            return """{"_and":[""" + ticketLeavesBlank + """,{"reqtasks":""" + taskCondition + "}]}";
        }

        private static string ToJson(object value)
        {
            return JsonSerializer.Serialize(value);
        }

        private static string Normalize(string json)
        {
            return JsonNode.Parse(json)!.ToJsonString();
        }

        /// <summary>Returns the conditions of the where expression.</summary>
        private static List<string> Conditions(TicketOverviewQuery query)
        {
            return [.. JsonNode.Parse(ToJson(query.Where))!["_and"]!.AsArray().Select(condition => condition!.ToJsonString())];
        }

        /// <summary>Returns the condition a filter added after the condition hiding the closed tickets.</summary>
        private static string FilterCondition(FancyColumnFilter filter)
        {
            List<string> conditions = Conditions(Build(Request(filter: filter)));
            Assert.That(conditions, Has.Count.EqualTo(2));
            Assert.That(conditions[0], Is.EqualTo(Normalize(kOpenCondition)));
            return conditions[1];
        }

        [Test]
        public void Build_HidesClosedTicketsAndOrdersNewestFirstByDefault()
        {
            TicketOverviewQuery query = Build(Request());

            Assert.Multiple(() =>
            {
                Assert.That(Conditions(query), Is.EqualTo(new[] { Normalize(kOpenCondition) }));
                Assert.That(ToJson(query.OrderBy), Is.EqualTo(Normalize(kDefaultOrder)));
            });
        }

        [Test]
        public void Build_WithClosedTickets_HasNoStateCondition()
        {
            Assert.That(Conditions(Build(Request(), includeClosed: true)), Is.Empty);
        }

        [Test]
        public void Build_SearchText_MatchesTitleRequesterAndReference()
        {
            List<string> conditions = Conditions(Build(Request(search: " 50%_x "), includeClosed: true));

            Assert.That(conditions, Is.EqualTo(new[]
            {
                Normalize("""{"_or":[{"title":{"_ilike":"%50\\%\\_x%"}},""" + RequesterJson(@"%50\%\_x%", FancyColumnFilterOperator.Contains, "50%_x")
                    + """,{"pre_workflow_ticket_reference":{"_ilike":"%50\\%\\_x%"}}]}""")
            }));
        }

        [TestCase("FWOT42")]
        [TestCase(" fwot42 ")]
        [TestCase("42")]
        public void Build_TicketIdWithOrWithoutPrefix_MatchesTheId(string ticketId)
        {
            TicketOverviewSettings settings = new(true, kClosedFromState, kStateNames, kPriorityNames, kBerlin, TicketIdPrefix: "FWOT");

            string search = Conditions(TicketOverviewQueryBuilder.Build(Request(search: ticketId), settings)).Single();
            string filter = Conditions(TicketOverviewQueryBuilder.Build(
                Request(filter: new FancyColumnFilter(TicketOverviewQueryBuilder.kId, FancyColumnFilterOperator.Equals, ticketId)), settings)).Single();

            Assert.Multiple(() =>
            {
                Assert.That(search, Does.Contain("""{"id":{"_eq":42}}"""));
                Assert.That(filter, Is.EqualTo("""{"id":{"_eq":42}}"""));
            });
        }

        [Test]
        public void Build_NumericSearchText_AlsoMatchesTheId()
        {
            List<string> conditions = Conditions(Build(Request(search: "42"), includeClosed: true));

            Assert.That(conditions, Is.EqualTo(new[]
            {
                Normalize("""{"_or":[{"title":{"_ilike":"%42%"}},""" + RequesterJson("%42%", FancyColumnFilterOperator.Contains, "42")
                    + """,{"pre_workflow_ticket_reference":{"_ilike":"%42%"}},{"id":{"_eq":42}}]}""")
            }));
        }

        [Test]
        public void Build_BlankSearchText_AddsNoCondition()
        {
            Assert.That(Conditions(Build(Request(search: "   "))), Has.Count.EqualTo(1));
        }

        [TestCase(FancyColumnFilterOperator.Equals, "7", """{"id":{"_eq":7}}""")]
        [TestCase(FancyColumnFilterOperator.NotEquals, "7", """{"_not":{"id":{"_eq":7}}}""")]
        [TestCase(FancyColumnFilterOperator.Equals, "abc", """{"id":{"_is_null":true}}""")]
        public void Build_IdFilter_ComparesTheIdExactly(FancyColumnFilterOperator filterOperator, string value, string expected)
        {
            Assert.That(FilterCondition(new FancyColumnFilter(TicketOverviewQueryBuilder.kId, filterOperator, value, null)), Is.EqualTo(Normalize(expected)));
        }

        [Test]
        public void Build_IdFilterWithAnOperatorItDoesNotOffer_IsIgnored()
        {
            List<string> conditions = Conditions(Build(Request(filter: new FancyColumnFilter(TicketOverviewQueryBuilder.kId, FancyColumnFilterOperator.Contains, "7", null))));

            Assert.That(conditions, Is.EqualTo(new[] { Normalize(kOpenCondition) }));
        }

        [TestCase(FancyColumnFilterOperator.Equals, """{"title":{"_ilike":"fw"}}""")]
        [TestCase(FancyColumnFilterOperator.Contains, """{"title":{"_ilike":"%fw%"}}""")]
        [TestCase(FancyColumnFilterOperator.NotContains, """{"_not":{"title":{"_ilike":"%fw%"}}}""")]
        [TestCase(FancyColumnFilterOperator.StartsWith, """{"title":{"_ilike":"fw%"}}""")]
        [TestCase(FancyColumnFilterOperator.EndsWith, """{"title":{"_ilike":"%fw"}}""")]
        [TestCase(FancyColumnFilterOperator.IsNotEmpty, """{"title":{"_is_null":false,"_neq":""}}""")]
        [TestCase(FancyColumnFilterOperator.IsEmpty, """{"_not":{"title":{"_is_null":false,"_neq":""}}}""")]
        public void Build_TitleFilter_ComparesTheTitle(FancyColumnFilterOperator filterOperator, string expected)
        {
            Assert.That(FilterCondition(new FancyColumnFilter(TicketOverviewQueryBuilder.kTitle, filterOperator, " fw ", null)), Is.EqualTo(Normalize(expected)));
        }

        [Test]
        public void Build_ReferenceAndRequesterFilters_CompareTheReferenceAndTheRequester()
        {
            Assert.Multiple(() =>
            {
                Assert.That(FilterCondition(new FancyColumnFilter(TicketOverviewQueryBuilder.kPreWorkflowReference, FancyColumnFilterOperator.StartsWith, "INC", null)),
                    Is.EqualTo(Normalize("""{"pre_workflow_ticket_reference":{"_ilike":"INC%"}}""")));
                Assert.That(FilterCondition(new FancyColumnFilter(TicketOverviewQueryBuilder.kRequester, FancyColumnFilterOperator.Equals, "Alice", null)),
                    Is.EqualTo(Normalize(RequesterJson("Alice", FancyColumnFilterOperator.Equals, "Alice"))));
                Assert.That(FilterCondition(new FancyColumnFilter(TicketOverviewQueryBuilder.kRequester, FancyColumnFilterOperator.NotContains, "Alice", null)),
                    Is.EqualTo(Normalize("{\"_not\":" + RequesterJson("%Alice%", FancyColumnFilterOperator.Contains, "Alice") + "}")));
            });
        }

        /// <summary>
        /// Reference, priority, deadline and completion time may be null; a negated filter must not drop these tickets, as
        /// "_not" of a comparison with null is not true in SQL. "Is empty" already matches them.
        /// </summary>
        [Test]
        public void Build_NegatedFiltersOnNullableFields_AlsoMatchTicketsWithoutValue()
        {
            Assert.Multiple(() =>
            {
                Assert.That(FilterCondition(new FancyColumnFilter(TicketOverviewQueryBuilder.kPreWorkflowReference, FancyColumnFilterOperator.NotContains, "INC", null)),
                    Is.EqualTo(Normalize("""{"_or":[{"pre_workflow_ticket_reference":{"_is_null":true}},{"_not":{"pre_workflow_ticket_reference":{"_ilike":"%INC%"}}}]}""")));
                Assert.That(FilterCondition(new FancyColumnFilter(TicketOverviewQueryBuilder.kPreWorkflowReference, FancyColumnFilterOperator.NotEquals, "INC1", null)),
                    Is.EqualTo(Normalize("""{"_or":[{"pre_workflow_ticket_reference":{"_is_null":true}},{"_not":{"pre_workflow_ticket_reference":{"_ilike":"INC1"}}}]}""")));
                Assert.That(FilterCondition(new FancyColumnFilter(TicketOverviewQueryBuilder.kPreWorkflowReference, FancyColumnFilterOperator.IsEmpty, "", null)),
                    Is.EqualTo(Normalize("""{"_not":{"pre_workflow_ticket_reference":{"_is_null":false,"_neq":""}}}""")));
                Assert.That(FilterCondition(new FancyColumnFilter(TicketOverviewQueryBuilder.kPriority, FancyColumnFilterOperator.NotEquals, "high", null)),
                    Is.EqualTo(Normalize("""{"_or":[{"ticket_priority":{"_is_null":true}},{"_not":{"ticket_priority":{"_in":[2]}}}]}""")));
                Assert.That(FilterCondition(new FancyColumnFilter(TicketOverviewQueryBuilder.kDeadline, FancyColumnFilterOperator.NotEquals, "2026-12-21", null)),
                    Is.EqualTo(Normalize("""{"_or":[{"ticket_deadline":{"_is_null":true}},{"_not":{"ticket_deadline":{"_gte":"2026-12-21","_lt":"2026-12-22"}}}]}""")));
                Assert.That(FilterCondition(new FancyColumnFilter(TicketOverviewQueryBuilder.kClosed, FancyColumnFilterOperator.NotEquals, "2026-12-21", null)),
                    Is.EqualTo(Normalize("""{"_or":[{"date_completed":{"_is_null":true}},{"_not":{"date_completed":{"_gte":"2026-12-20T23:00:00.0000000Z","_lt":"2026-12-21T23:00:00.0000000Z"}}}]}""")));
                // title and creation time are never null, so their negation stays a plain "_not"
                Assert.That(FilterCondition(new FancyColumnFilter(TicketOverviewQueryBuilder.kTitle, FancyColumnFilterOperator.NotContains, "fw", null)),
                    Is.EqualTo(Normalize("""{"_not":{"title":{"_ilike":"%fw%"}}}""")));
            });
        }

        /// <summary>
        /// A ticket without priority, or with one that is not configured, is displayed without priority: "is empty" matches
        /// both. Without "_is_null" the negated comparison with null would drop the tickets without priority.
        /// </summary>
        [TestCase(FancyColumnFilterOperator.IsEmpty, """{"_not":{"ticket_priority":{"_is_null":false,"_in":[1,2,3]}}}""")]
        [TestCase(FancyColumnFilterOperator.IsNotEmpty, """{"ticket_priority":{"_is_null":false,"_in":[1,2,3]}}""")]
        public void Build_EmptyPriority_MatchesTicketsWithoutOrWithAnUnknownPriority(FancyColumnFilterOperator filterOperator, string expected)
        {
            Assert.That(FilterCondition(new FancyColumnFilter(TicketOverviewQueryBuilder.kPriority, filterOperator, "", null)), Is.EqualTo(Normalize(expected)));
        }

        [Test]
        public void Build_StateAndPriorityFilters_ResolveTheNamesToTheirNumbers()
        {
            Assert.Multiple(() =>
            {
                Assert.That(FilterCondition(new FancyColumnFilter(TicketOverviewQueryBuilder.kState, FancyColumnFilterOperator.Contains, "pro", null)),
                    Is.EqualTo(Normalize("""{"state_id":{"_in":[500]}}""")));
                Assert.That(FilterCondition(new FancyColumnFilter(TicketOverviewQueryBuilder.kState, FancyColumnFilterOperator.NotEquals, "done", null)),
                    Is.EqualTo(Normalize("""{"_not":{"state_id":{"_in":[600]}}}""")));
                Assert.That(FilterCondition(new FancyColumnFilter(TicketOverviewQueryBuilder.kPriority, FancyColumnFilterOperator.EndsWith, "high", null)),
                    Is.EqualTo(Normalize("""{"ticket_priority":{"_in":[2]}}""")));
                Assert.That(FilterCondition(new FancyColumnFilter(TicketOverviewQueryBuilder.kPriority, FancyColumnFilterOperator.StartsWith, "x", null)),
                    Is.EqualTo(Normalize("""{"ticket_priority":{"_in":[]}}""")));
            });
        }

        /// <summary>
        /// Creation and completion time are instants: a day reaches from midnight to midnight in the display zone
        /// (Europe/Berlin, UTC+1 in winter), sent as UTC instants.
        /// </summary>
        [TestCase(TicketOverviewQueryBuilder.kCreated, "date_created")]
        [TestCase(TicketOverviewQueryBuilder.kClosed, "date_completed")]
        public void Build_InstantFilters_CompareTheDaysOfTheDisplayZone(string key, string field)
        {
            Assert.Multiple(() =>
            {
                Assert.That(FilterCondition(new FancyColumnFilter(key, FancyColumnFilterOperator.Equals, "2026-12-21", null)),
                    Is.EqualTo(Normalize("{\"" + field + "\":{\"_gte\":\"2026-12-20T23:00:00.0000000Z\",\"_lt\":\"2026-12-21T23:00:00.0000000Z\"}}")));
                Assert.That(FilterCondition(new FancyColumnFilter(key, FancyColumnFilterOperator.Between, "2026-12-31", "2026-12-01")),
                    Is.EqualTo(Normalize("{\"" + field + "\":{\"_gte\":\"2026-11-30T23:00:00.0000000Z\",\"_lt\":\"2026-12-31T23:00:00.0000000Z\"}}")));
                Assert.That(FilterCondition(new FancyColumnFilter(key, FancyColumnFilterOperator.IsEmpty, "", null)),
                    Is.EqualTo(Normalize("{\"_not\":{\"" + field + "\":{\"_is_null\":false}}}")));
            });
        }

        /// <summary>The deadline is a calendar date without zone, so its days are compared as dates.</summary>
        [Test]
        public void Build_DeadlineFilter_ComparesCalendarDays()
        {
            Assert.Multiple(() =>
            {
                Assert.That(FilterCondition(new FancyColumnFilter(TicketOverviewQueryBuilder.kDeadline, FancyColumnFilterOperator.Equals, "2026-12-21", null)),
                    Is.EqualTo(Normalize("""{"ticket_deadline":{"_gte":"2026-12-21","_lt":"2026-12-22"}}""")));
                Assert.That(FilterCondition(new FancyColumnFilter(TicketOverviewQueryBuilder.kDeadline, FancyColumnFilterOperator.Between, "2026-12-31", "2026-12-01")),
                    Is.EqualTo(Normalize("""{"ticket_deadline":{"_gte":"2026-12-01","_lt":"2027-01-01"}}""")));
                Assert.That(FilterCondition(new FancyColumnFilter(TicketOverviewQueryBuilder.kDeadline, FancyColumnFilterOperator.IsEmpty, "", null)),
                    Is.EqualTo(Normalize("""{"_not":{"ticket_deadline":{"_is_null":false}}}""")));
            });
        }

        [TestCase(TicketOverviewQueryBuilder.kCreated, FancyColumnFilterOperator.Equals, "21.12.2026")]
        [TestCase(TicketOverviewQueryBuilder.kClosed, FancyColumnFilterOperator.Contains, "2026-12-21")]
        [TestCase("tasks", FancyColumnFilterOperator.Equals, "3")]
        public void Build_UnsupportedFilters_AreIgnored(string key, FancyColumnFilterOperator filterOperator, string value)
        {
            List<string> conditions = Conditions(Build(Request(filter: new FancyColumnFilter(key, filterOperator, value, null))));

            Assert.That(conditions, Is.EqualTo(new[] { Normalize(kOpenCondition) }));
        }

        [TestCase(TicketOverviewQueryBuilder.kTitle, true, """[{"title":"asc"},{"id":"desc"}]""")]
        [TestCase(TicketOverviewQueryBuilder.kState, false, """[{"state_id":"desc"},{"id":"desc"}]""")]
        [TestCase(TicketOverviewQueryBuilder.kCreated, true, """[{"date_created":"asc"},{"id":"desc"}]""")]
        [TestCase(TicketOverviewQueryBuilder.kPriority, true, """[{"ticket_priority":"asc"},{"id":"desc"}]""")]
        [TestCase(TicketOverviewQueryBuilder.kDeadline, true, """[{"ticket_deadline":"asc"},{"id":"desc"}]""")]
        [TestCase(TicketOverviewQueryBuilder.kPreWorkflowReference, false, """[{"pre_workflow_ticket_reference":"desc"},{"id":"desc"}]""")]
        [TestCase(TicketOverviewQueryBuilder.kClosed, false, """[{"date_completed":"desc"},{"id":"desc"}]""")]
        [TestCase(TicketOverviewQueryBuilder.kId, true, """[{"id":"asc"}]""")]
        [TestCase(TicketOverviewQueryBuilder.kRequester, true, kDefaultOrder)]
        public void Build_SortsByTheTicketFieldOfTheColumnThenNewestFirst(string sortKey, bool ascending, string expected)
        {
            Assert.That(ToJson(Build(Request(sortKey: sortKey, ascending: ascending)).OrderBy), Is.EqualTo(Normalize(expected)));
        }

        [TestCase(10, 10)]
        [TestCase(TicketOverviewQueryBuilder.kMaxPageSize, TicketOverviewQueryBuilder.kMaxPageSize)]
        [TestCase(TicketOverviewQueryBuilder.kMaxPageSize + 1, TicketOverviewQueryBuilder.kMaxPageSize)]
        [TestCase(int.MaxValue, TicketOverviewQueryBuilder.kMaxPageSize)]
        [TestCase(0, TicketOverviewQueryBuilder.kDefaultPageSize)]
        [TestCase(-5, TicketOverviewQueryBuilder.kDefaultPageSize)]
        public void PageSize_NeverAllowsLoadingAllTickets(int requestedPageSize, int expected)
        {
            Assert.That(TicketOverviewQueryBuilder.PageSize(Request(pageSize: requestedPageSize)), Is.EqualTo(expected));
        }

        [Test]
        public void Build_WithoutNarrowedRequestTasks_SelectsTheTicketsExactly()
        {
            TicketOverviewQuery query = Build(Request(search: "alice"));

            Assert.That(query.WhereOnVisibleTasks, Is.Null);
        }

        [Test]
        public void Build_NarrowedRequestTasksWithoutRequesterCondition_SelectsTheTicketsExactly()
        {
            FancyColumnFilter titleFilter = new(TicketOverviewQueryBuilder.kTitle, FancyColumnFilterOperator.NotContains, "fw", null);
            TicketOverviewQuery query = Build(Request(search: "  ", filter: titleFilter), narrowsRequestTasks: true);

            Assert.Multiple(() =>
            {
                Assert.That(query.WhereOnVisibleTasks, Is.Null);
                Assert.That(ToJson(query.Where), Is.EqualTo(ToJson(Build(Request(search: "  ", filter: titleFilter)).Where)));
            });
        }

        [Test]
        public void Build_NarrowedRequestTasks_SearchPreselectsWithoutComparingTasksAndSelectsByTheVisibleTasks()
        {
            TicketOverviewQuery query = Build(Request(search: "alice"), narrowsRequestTasks: true);
            string expectedTitle = """{"title":{"_ilike":"%alice%"}},""";
            string expectedReference = """,{"pre_workflow_ticket_reference":{"_ilike":"%alice%"}}]}""";

            Assert.Multiple(() =>
            {
                Assert.That(Conditions(query)[1], Is.EqualTo(Normalize("""{"_or":[""" + expectedTitle
                    + RequesterJson("%alice%", FancyColumnFilterOperator.Contains, "alice", kAnyTaskMayMatch) + expectedReference)));
                Assert.That(Conditions(query)[1], Does.Not.Contain("reqtasks"));
                Assert.That(query.WhereOnVisibleTasks, Is.Not.Null);
                Assert.That(JsonNode.Parse(ToJson(query.WhereOnVisibleTasks!([31, 41])))!["_and"]![1]!.ToJsonString(), Is.EqualTo(Normalize("""{"_or":[""" + expectedTitle
                    + RequesterJson("%alice%", FancyColumnFilterOperator.Contains, "alice", "[31,41]") + expectedReference)));
            });
        }

        [Test]
        public void Build_NarrowedRequestTasks_NegatedRequesterFilterPreselectsWithoutTasksAndSelectsByTheVisibleTasks()
        {
            FancyColumnFilter filter = new(TicketOverviewQueryBuilder.kRequester, FancyColumnFilterOperator.NotContains, "alice", null);
            TicketOverviewQuery query = Build(Request(filter: filter), narrowsRequestTasks: true);

            Assert.Multiple(() =>
            {
                Assert.That(Conditions(query)[1],
                    Is.EqualTo(Normalize("{\"_not\":" + RequesterJson("%alice%", FancyColumnFilterOperator.Contains, "alice", "[]") + "}")));
                Assert.That(JsonNode.Parse(ToJson(query.WhereOnVisibleTasks!([7])))!["_and"]![1]!.ToJsonString(),
                    Is.EqualTo(Normalize("{\"_not\":" + RequesterJson("%alice%", FancyColumnFilterOperator.Contains, "alice", "[7]") + "}")));
            });
        }

        [Test]
        public void Build_NarrowedRequestTasks_PositiveRequesterFilterPreselectsWithoutComparingTasks()
        {
            FancyColumnFilter filter = new(TicketOverviewQueryBuilder.kRequester, FancyColumnFilterOperator.Equals, "alice", null);
            TicketOverviewQuery query = Build(Request(filter: filter), narrowsRequestTasks: true);

            Assert.Multiple(() =>
            {
                Assert.That(Conditions(query)[1], Is.EqualTo(Normalize(RequesterJson("alice", FancyColumnFilterOperator.Equals, "alice", kAnyTaskMayMatch))));
                Assert.That(Conditions(query)[1], Does.Not.Contain("reqtasks"));
                Assert.That(JsonNode.Parse(ToJson(query.WhereOnVisibleTasks!([])))!["_and"]![1]!.ToJsonString(),
                    Is.EqualTo(Normalize(RequesterJson("alice", FancyColumnFilterOperator.Equals, "alice", "[]"))));
            });
        }
    }
}
