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

        private static FancyItemsRequest Request(string search = "", string? sortKey = null, bool ascending = true, FancyColumnFilter? filter = null, int pageSize = 10)
        {
            List<FancyColumnFilter> filters = filter == null ? kNoFilters : [filter];
            return new FancyItemsRequest(search, sortKey, ascending, filters, 1, pageSize);
        }

        private static TicketOverviewQuery Build(FancyItemsRequest request, bool includeClosed = false)
        {
            return TicketOverviewQueryBuilder.Build(request, new TicketOverviewSettings(includeClosed, kClosedFromState, kStateNames, kPriorityNames));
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
                Normalize("""{"_or":[{"title":{"_ilike":"%50\\%\\_x%"}},{"uiuser":{"uiuser_username":{"_ilike":"%50\\%\\_x%"}}},{"pre_workflow_ticket_reference":{"_ilike":"%50\\%\\_x%"}}]}""")
            }));
        }

        [Test]
        public void Build_NumericSearchText_AlsoMatchesTheId()
        {
            List<string> conditions = Conditions(Build(Request(search: "42"), includeClosed: true));

            Assert.That(conditions, Is.EqualTo(new[]
            {
                Normalize("""{"_or":[{"title":{"_ilike":"%42%"}},{"uiuser":{"uiuser_username":{"_ilike":"%42%"}}},{"pre_workflow_ticket_reference":{"_ilike":"%42%"}},{"id":{"_eq":42}}]}""")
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
        public void Build_ReferenceAndRequesterFilters_CompareTheReferenceAndTheUserName()
        {
            Assert.Multiple(() =>
            {
                Assert.That(FilterCondition(new FancyColumnFilter(TicketOverviewQueryBuilder.kPreWorkflowReference, FancyColumnFilterOperator.StartsWith, "INC", null)),
                    Is.EqualTo(Normalize("""{"pre_workflow_ticket_reference":{"_ilike":"INC%"}}""")));
                Assert.That(FilterCondition(new FancyColumnFilter(TicketOverviewQueryBuilder.kRequester, FancyColumnFilterOperator.Equals, "Alice", null)),
                    Is.EqualTo(Normalize("""{"uiuser":{"uiuser_username":{"_ilike":"Alice"}}}""")));
            });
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

        [TestCase(TicketOverviewQueryBuilder.kCreated, "date_created")]
        [TestCase(TicketOverviewQueryBuilder.kClosed, "date_completed")]
        [TestCase(TicketOverviewQueryBuilder.kDeadline, "ticket_deadline")]
        public void Build_DateFilters_CompareTheDays(string key, string field)
        {
            Assert.Multiple(() =>
            {
                Assert.That(FilterCondition(new FancyColumnFilter(key, FancyColumnFilterOperator.Equals, "2026-12-21", null)),
                    Is.EqualTo(Normalize("{\"" + field + "\":{\"_gte\":\"2026-12-21\",\"_lt\":\"2026-12-22\"}}")));
                Assert.That(FilterCondition(new FancyColumnFilter(key, FancyColumnFilterOperator.Between, "2026-12-31", "2026-12-01")),
                    Is.EqualTo(Normalize("{\"" + field + "\":{\"_gte\":\"2026-12-01\",\"_lt\":\"2027-01-01\"}}")));
                Assert.That(FilterCondition(new FancyColumnFilter(key, FancyColumnFilterOperator.IsEmpty, "", null)),
                    Is.EqualTo(Normalize("{\"_not\":{\"" + field + "\":{\"_is_null\":false}}}")));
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
        [TestCase(0, TicketOverviewQueryBuilder.kDefaultPageSize)]
        [TestCase(-5, TicketOverviewQueryBuilder.kDefaultPageSize)]
        public void PageSize_NeverAllowsLoadingAllTickets(int requestedPageSize, int expected)
        {
            Assert.That(TicketOverviewQueryBuilder.PageSize(Request(pageSize: requestedPageSize)), Is.EqualTo(expected));
        }
    }
}
