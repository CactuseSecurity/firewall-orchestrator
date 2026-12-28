using FWO.Data.Workflow;

namespace FWO.Services.Workflow
{
    /// <summary>
    /// Selects one page of a ticket list: the Hasura where and order_by expressions of the tickets, the position in the
    /// ordered tickets the page starts at, and the number of tickets on a page.
    /// </summary>
    /// <param name="Where">Hasura where expression on request_ticket.</param>
    /// <param name="OrderBy">Hasura order_by expressions on request_ticket.</param>
    /// <param name="StartOffset">Position of the first ticket to check, counted in all tickets matching the where expression.</param>
    /// <param name="PageSize">Maximum number of tickets on the page.</param>
    /// <param name="WhereOnVisibleTasks">
    /// Null if <paramref name="Where"/> selects the tickets exactly. Otherwise <paramref name="Where"/> only preselects the
    /// tickets: it matches at least all tickets that may be shown, without looking at request tasks the user may not see,
    /// as it also decides which tickets each batch and each page start covers. This builds the exact where expression from
    /// the ids of the request tasks the user may see: only these tasks are compared. A ticket is shown only if it also
    /// matches the exact expression.
    /// </param>
    public sealed record WfTicketPageQuery(Dictionary<string, object> Where, List<Dictionary<string, object>> OrderBy, int StartOffset, int PageSize,
        Func<IReadOnlyCollection<long>, Dictionary<string, object>>? WhereOnVisibleTasks = null);

    /// <summary>
    /// One page of a ticket list, holding only tickets the user may see.
    /// </summary>
    /// <param name="Tickets">The tickets of the page, in the order of the query.</param>
    /// <param name="HasMore">True if a ticket visible to the user follows this page, or if loading was cancelled before this was known.</param>
    /// <param name="NextOffset">Position the next page starts at, counted in all tickets matching the where expression.</param>
    public sealed record WfTicketPage(List<WfTicket> Tickets, bool HasMore, int NextOffset)
    {
        /// <summary>
        /// Creates an empty page without further tickets.
        /// </summary>
        /// <param name="offset">Position the page was requested for.</param>
        public static WfTicketPage Empty(int offset) => new([], false, offset);
    }
}
