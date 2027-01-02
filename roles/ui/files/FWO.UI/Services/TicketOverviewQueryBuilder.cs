using FWO.Basics;
using static FWO.Ui.Services.HasuraFilterExpressions;

namespace FWO.Ui.Services
{
    /// <summary>
    /// Where and order_by expressions of a ticket overview page.
    /// </summary>
    /// <param name="Where">Hasura where expression on request_ticket.</param>
    /// <param name="OrderBy">Hasura order_by expressions on request_ticket.</param>
    /// <param name="WhereOnVisibleTasks">
    /// Null if <paramref name="Where"/> selects the tickets exactly. Otherwise <paramref name="Where"/> only preselects the
    /// tickets, and this builds the exact where expression from the ids of the request tasks the user may see, see
    /// <see cref="FWO.Services.Workflow.WfTicketPageQuery.WhereOnVisibleTasks"/>.
    /// </param>
    public sealed record TicketOverviewQuery(Dictionary<string, object> Where, List<Dictionary<string, object>> OrderBy,
        Func<IReadOnlyCollection<long>, Dictionary<string, object>>? WhereOnVisibleTasks = null);

    /// <summary>
    /// Settings of the ticket overview that are not part of the table state.
    /// </summary>
    /// <param name="IncludeClosed">True to show also the tickets in an end state.</param>
    /// <param name="ClosedFromState">Lowest state of a closed ticket: the end state of the last active workflow phase.</param>
    /// <param name="StateNames">Names of all states, used to resolve the state column filter.</param>
    /// <param name="PriorityNames">Names of the priorities by their number, used to resolve the priority column filter.</param>
    /// <param name="DisplayZone">Zone the creation and completion times are shown in, so that their day filters match the shown days.</param>
    /// <param name="NarrowsRequestTasks">
    /// True if the user may see only some request tasks of a ticket (workflow visibility groups): the requester filter
    /// then compares only the requestor of these tasks.
    /// </param>
    /// <param name="TicketIdPrefix">The configured ticket prefix: ids are accepted with and without it.</param>
    public sealed record TicketOverviewSettings(bool IncludeClosed, int ClosedFromState, IReadOnlyDictionary<int, string> StateNames,
        IReadOnlyDictionary<int, string> PriorityNames, TimeZoneInfo DisplayZone, bool NarrowsRequestTasks = false,
        string? TicketIdPrefix = null);

    /// <summary>
    /// Translates the state of the ticket overview list (search, column filters, sort) into the where and order_by expressions
    /// of the paged ticket query. All filters compare fields of the ticket itself, except the requester filter (see
    /// <see cref="TicketRequesterFilter"/>), which also looks up the user name of the requester and the requestor of the
    /// request tasks by their ticket, so they stay fast on many tickets. Tickets in an end state are left out unless
    /// closed tickets are shown.
    /// If the user may see only some request tasks of a ticket, the requester filter must compare only these tasks, which
    /// are known only after the tickets were loaded: the where expression then preselects the tickets without comparing the
    /// requestor of any request task, so that a hidden task neither adds nor removes a ticket nor shifts the pages, and
    /// <see cref="TicketOverviewQuery.WhereOnVisibleTasks"/> selects them exactly.
    /// </summary>
    public static class TicketOverviewQueryBuilder
    {
        /// <summary>Column key of the ticket id.</summary>
        public const string kId = "id";
        /// <summary>Column key of the ticket title.</summary>
        public const string kTitle = "title";
        /// <summary>Column key of the ticket state.</summary>
        public const string kState = "state";
        /// <summary>Column key of the requester.</summary>
        public const string kRequester = "requester";
        /// <summary>Column key of the creation date.</summary>
        public const string kCreated = "created";
        /// <summary>Column key of the priority.</summary>
        public const string kPriority = "priority";
        /// <summary>Column key of the deadline.</summary>
        public const string kDeadline = "deadline";
        /// <summary>Column key of the reference to a ticket from before the workflow.</summary>
        public const string kPreWorkflowReference = "pre_workflow_ticket_reference";
        /// <summary>Column key of the completion date.</summary>
        public const string kClosed = "closed";

        /// <summary>Page size of the overview, also used when a request has no positive page size.</summary>
        public const int kDefaultPageSize = 25;
        /// <summary>Largest page size of the overview, also used when a request asks for a larger one.</summary>
        public const int kMaxPageSize = 100;

        private const string kIdField = "id";
        private const string kStateIdField = "state_id";
        private const string kCreatedField = "date_created";
        private const string kClosedField = "date_completed";
        private const string kPriorityField = "ticket_priority";
        private const string kDeadlineField = "ticket_deadline";

        private static readonly Dictionary<string, object> kNoMatchCondition = new() { [kIdField] = new Dictionary<string, object> { ["_is_null"] = true } };
        private static readonly Dictionary<string, object> kDefaultOrder = new() { [kIdField] = kDescending };

        /// <summary>
        /// Ticket fields that may be null, by column key: "does not equal" and "does not contain" also match tickets without
        /// value, e.g. "closed does not equal a day" the open tickets.
        /// </summary>
        private static readonly Dictionary<string, string> kNullableFields = new()
        {
            [kPreWorkflowReference] = kPreWorkflowReference,
            [kPriority] = kPriorityField,
            [kDeadline] = kDeadlineField,
            [kClosed] = kClosedField
        };

        /// <summary>
        /// Ticket fields the overview can be sorted by, by column key. The requester is not offered: sorting through a
        /// relationship makes Hasura build all tickets before applying the limit.
        /// </summary>
        private static readonly Dictionary<string, string> kSortFields = new()
        {
            [kId] = kIdField,
            [kTitle] = kTitle,
            [kState] = kStateIdField,
            [kCreated] = kCreatedField,
            [kPriority] = kPriorityField,
            [kDeadline] = kDeadlineField,
            [kPreWorkflowReference] = kPreWorkflowReference,
            [kClosed] = kClosedField
        };

        /// <summary>
        /// Returns the page size of a request: the default if it has no positive page size and at most
        /// <see cref="kMaxPageSize"/>, as the overview must never load all tickets at once, whatever page size it is sent.
        /// </summary>
        public static int PageSize(FancyItemsRequest request)
        {
            return request.PageSize > 0 ? Math.Min(request.PageSize, kMaxPageSize) : kDefaultPageSize;
        }

        /// <summary>
        /// Builds the where and order_by expressions of the overview.
        /// </summary>
        /// <param name="request">State of the table: search text, column filters and sort. The page is ignored.</param>
        /// <param name="settings">Whether closed tickets are shown, and the names to resolve filters on states and priorities.</param>
        public static TicketOverviewQuery Build(FancyItemsRequest request, TicketOverviewSettings settings)
        {
            List<Dictionary<string, object>> orderBy = OrderBy(request);
            if (!settings.NarrowsRequestTasks || !ComparesRequestTasks(request))
            {
                return new TicketOverviewQuery(Where(request, settings, RequestTaskScope.AllTasks), orderBy);
            }
            return new TicketOverviewQuery(Where(request, settings, RequestTaskScope.Preselection), orderBy,
                taskIds => Where(request, settings, new RequestTaskScope(taskIds)));
        }

        /// <summary>
        /// The request tasks the requester filter compares.
        /// </summary>
        /// <param name="TaskIds">The ids of the compared request tasks; null for all request tasks of a ticket.</param>
        /// <param name="Preselects">
        /// True to preselect the tickets before it is known which tasks the user may see: no comparison looks at the
        /// requestor of any request task, so that neither a hidden task nor its position decides which tickets are loaded.
        /// Positive comparisons let every request task match and negated ones none, so that no ticket the user may see is
        /// left out.
        /// </param>
        private sealed record RequestTaskScope(IReadOnlyCollection<long>? TaskIds, bool Preselects = false)
        {
            /// <summary>All request tasks of a ticket.</summary>
            public static readonly RequestTaskScope AllTasks = new(TaskIds: null);
            /// <summary>Preselection of the tickets, see <see cref="Preselects"/>.</summary>
            public static readonly RequestTaskScope Preselection = new(TaskIds: null, Preselects: true);

            /// <summary>The request tasks a comparison with the operator compares.</summary>
            public RequesterTaskSelection ComparedTasks(FancyColumnFilterOperator filterOperator)
            {
                if (Preselects)
                {
                    bool negated = PositiveOperator(filterOperator) != filterOperator;
                    return negated ? RequesterTaskSelection.None : RequesterTaskSelection.AnyMayMatch;
                }
                return TaskIds == null ? RequesterTaskSelection.All : new RequesterTaskSelection(TaskIds);
            }
        }

        /// <summary>
        /// Whether the search or a column filter compares the requestor of request tasks.
        /// </summary>
        private static bool ComparesRequestTasks(FancyItemsRequest request)
        {
            return !string.IsNullOrWhiteSpace(request.SearchText) || request.ColumnFilters.Any(filter => filter.Key == kRequester);
        }

        /// <summary>
        /// Builds the where expression of the overview.
        /// </summary>
        /// <param name="request">State of the table: search text and column filters.</param>
        /// <param name="settings">Whether closed tickets are shown, and the names to resolve filters on states and priorities.</param>
        /// <param name="taskScope">The request tasks the requester filter compares.</param>
        private static Dictionary<string, object> Where(FancyItemsRequest request, TicketOverviewSettings settings, RequestTaskScope taskScope)
        {
            List<object> conditions = [];
            if (!settings.IncludeClosed)
            {
                conditions.Add(Field(kStateIdField, Comparison(kLt, settings.ClosedFromState)));
            }
            Dictionary<string, object>? searchCondition = SearchCondition(request.SearchText, settings.TicketIdPrefix, taskScope);
            if (searchCondition != null)
            {
                conditions.Add(searchCondition);
            }
            foreach (FancyColumnFilter filter in request.ColumnFilters)
            {
                Dictionary<string, object>? filterCondition = FilterCondition(filter, settings, taskScope);
                if (filterCondition != null)
                {
                    conditions.Add(filterCondition);
                }
            }
            return new Dictionary<string, object> { [kAnd] = conditions };
        }

        /// <summary>
        /// The search matches the title, the requester (see <see cref="TicketRequesterFilter"/>) and the reference to a ticket
        /// from before the workflow by "contains", and the id if the search text is a ticket id with or without the ticket prefix.
        /// </summary>
        private static Dictionary<string, object>? SearchCondition(string? searchText, string? ticketIdPrefix, RequestTaskScope taskScope)
        {
            string value = searchText?.Trim() ?? "";
            if (value.Length == 0)
            {
                return null;
            }
            Dictionary<string, object> contains = TextComparison(FancyColumnFilterOperator.Contains, value);
            List<object> alternatives =
            [
                Field(kTitle, contains),
                TicketRequesterFilter.Condition(FancyColumnFilterOperator.Contains, value, taskScope.ComparedTasks(FancyColumnFilterOperator.Contains)),
                Field(kPreWorkflowReference, contains)
            ];
            if (TicketIdFormat.TryParse(value, ticketIdPrefix, out long id))
            {
                alternatives.Add(Field(kIdField, Comparison(kEq, id)));
            }
            return new Dictionary<string, object> { [kOr] = alternatives };
        }

        /// <summary>
        /// Sorts by a ticket field, then newest first; without a sortable column newest first.
        /// </summary>
        private static List<Dictionary<string, object>> OrderBy(FancyItemsRequest request)
        {
            if (request.SortColumnKey == null || !kSortFields.TryGetValue(request.SortColumnKey, out string? field))
            {
                return [kDefaultOrder];
            }
            Dictionary<string, object> order = new() { [field] = request.SortAscending ? kAscending : kDescending };
            return field == kIdField ? [order] : [order, kDefaultOrder];
        }

        private static Dictionary<string, object>? FilterCondition(FancyColumnFilter filter, TicketOverviewSettings settings, RequestTaskScope taskScope)
        {
            FancyColumnFilterOperator positiveOperator = PositiveOperator(filter.Operator);
            string value = filter.Value?.Trim() ?? "";
            Dictionary<string, object>? positiveCondition = filter.Key switch
            {
                kId => IdCondition(positiveOperator, value, settings.TicketIdPrefix),
                kTitle or kPreWorkflowReference => Field(filter.Key, TextComparison(positiveOperator, value)),
                kRequester => TicketRequesterFilter.Condition(positiveOperator, value, taskScope.ComparedTasks(filter.Operator)),
                kState => Field(kStateIdField, Comparison(kIn, MatchingKeys(positiveOperator, value, settings.StateNames))),
                kPriority => Field(kPriorityField, PriorityComparison(positiveOperator, value, settings.PriorityNames)),
                kCreated => DateCondition(kCreatedField, positiveOperator, value, filter.ValueTo, settings.DisplayZone),
                kDeadline => DateCondition(kDeadlineField, positiveOperator, value, filter.ValueTo, null),
                kClosed => DateCondition(kClosedField, positiveOperator, value, filter.ValueTo, settings.DisplayZone),
                _ => null
            };
            return kNullableFields.TryGetValue(filter.Key, out string? nullableField)
                ? ApplyNegationKeepingNulls(filter.Operator, positiveCondition, nullableField)
                : ApplyNegation(filter.Operator, positiveCondition);
        }

        /// <summary>
        /// Compares the priority by its name. "Is not empty" also requires a priority: a comparison with null is null in SQL,
        /// and so is its negation, so "is empty" would not match the tickets without priority otherwise. It matches those
        /// whose priority has no name as well, as they are displayed without one.
        /// </summary>
        private static Dictionary<string, object> PriorityComparison(FancyColumnFilterOperator positiveOperator, string value, IReadOnlyDictionary<int, string> names)
        {
            Dictionary<string, object> comparison = positiveOperator == FancyColumnFilterOperator.IsNotEmpty ? NotNull() : [];
            comparison[kIn] = MatchingKeys(positiveOperator, value, names);
            return comparison;
        }

        /// <summary>
        /// The id column offers "equals" and "does not equal" only; other operators are ignored like by the table itself,
        /// the id is accepted with and without the ticket prefix, other input matches no ticket.
        /// </summary>
        private static Dictionary<string, object>? IdCondition(FancyColumnFilterOperator positiveOperator, string value, string? ticketIdPrefix)
        {
            if (positiveOperator != FancyColumnFilterOperator.Equals)
            {
                return null;
            }
            return TicketIdFormat.TryParse(value, ticketIdPrefix, out long id)
                ? Field(kIdField, Comparison(kEq, id))
                : kNoMatchCondition;
        }

        /// <summary>
        /// Compares the day of a date; "is empty" and "is not empty" check whether the ticket has the date.
        /// </summary>
        /// <param name="field">The date field.</param>
        /// <param name="positiveOperator">The operator; negated operators are applied by the caller.</param>
        /// <param name="value">The day.</param>
        /// <param name="valueTo">The last day of a "between" filter.</param>
        /// <param name="instantZone">
        /// For an instant (timestamptz) the zone its days are shown in; null for a calendar date (date), which has no zone.
        /// </param>
        private static Dictionary<string, object>? DateCondition(string field, FancyColumnFilterOperator positiveOperator, string value, string? valueTo,
            TimeZoneInfo? instantZone)
        {
            if (positiveOperator == FancyColumnFilterOperator.IsNotEmpty)
            {
                return Field(field, NotNull());
            }
            Dictionary<string, object>? comparison = instantZone == null
                ? DayComparison(positiveOperator, value, valueTo)
                : InstantDayComparison(positiveOperator, value, valueTo, instantZone);
            return comparison == null ? null : Field(field, comparison);
        }
    }
}
