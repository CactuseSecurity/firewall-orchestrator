using FWO.Api.Client;
using FWO.Basics;

namespace FWO.Services.Workflow
{
    public partial class WfHandler
    {
        /// <summary>
        /// Whether the ticket pages hold all tickets matching their query: no owner, request or visibility filter removes
        /// tickets of the user. This is the case for admins and auditors without visibility based workflow. Then the
        /// tickets can be counted, and each page starts at a multiple of the page size.
        /// </summary>
        public bool TicketPagesAreUnfiltered => !usedInMwServer
            && userConfig.CanUseAnyRole(Roles.Admin, Roles.Auditor)
            && GetVisibilityTicketFilter() == null;

        /// <summary>
        /// Whether the ticket pages hold only the request tasks the user may see under the workflow visibility groups, so
        /// that filters comparing request tasks must be applied to these tasks only
        /// (see <see cref="WfTicketPageQuery.WhereOnVisibleTasks"/>).
        /// </summary>
        public bool TicketPagesNarrowRequestTasks => GetVisibilityTicketFilter() != null;

        /// <summary>
        /// Loads one page of tickets with the overview of their request tasks, filtered like the ticket list of
        /// <see cref="LoadTicketList"/> by the owners of the last <see cref="Init"/>, the request restriction and the
        /// visibility groups. The page becomes the <see cref="TicketList"/>, so that opened tickets update it.
        /// </summary>
        /// <param name="pageQuery">Where and order of the tickets, the start position and the page size.</param>
        /// <param name="cancellationToken">Stops loading further batches, e.g. when a newer request replaced this one.</param>
        /// <returns>The page; an empty page without further tickets if the handler is not initialized or loading failed.</returns>
        public async Task<WfTicketPage> LoadTicketPage(WfTicketPageQuery pageQuery, CancellationToken cancellationToken = default)
        {
            if (!InitDone || dbAcc == null || apiConnection == null)
            {
                return WfTicketPage.Empty(pageQuery.StartOffset);
            }
            WfTicketPage page = WfTicketPage.Empty(pageQuery.StartOffset);
            try
            {
                List<long>? ownerTicketIds = ownerTicketRegistrationsLoaded ? responsibleOwnerTicketIds : null;
                await RunWithWorkflowRole(apiConnection, async () =>
                    page = await dbAcc.FetchTicketPage(pageQuery, scopedOwnerIds, GetTicketFilter(), ownerTicketIds, cancellationToken));
                TicketList = [.. page.Tickets];
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, userConfig.GetText("fetch_requests"), "", true);
            }
            return page;
        }

        /// <summary>
        /// Counts the tickets matching a where expression, if the ticket pages are unfiltered
        /// (see <see cref="TicketPagesAreUnfiltered"/>); counting needs the admin or auditor role.
        /// </summary>
        /// <param name="where">Hasura where expression on request_ticket.</param>
        /// <returns>The number of tickets, or null if they can not be counted.</returns>
        public async Task<int?> CountTickets(Dictionary<string, object> where)
        {
            if (!InitDone || !TicketPagesAreUnfiltered || dbAcc == null || apiConnection == null || AuthUser == null)
            {
                return null;
            }
            try
            {
                return await apiConnection.RunWithAdminOrAuditorRole(AuthUser, () => dbAcc.CountTickets(where));
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, userConfig.GetText("fetch_requests"), "", true);
                return null;
            }
        }
    }
}
