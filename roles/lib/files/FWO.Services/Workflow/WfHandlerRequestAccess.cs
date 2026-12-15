using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Data;
using FWO.Data.Workflow;

namespace FWO.Services.Workflow
{
    public partial class WfHandler
    {
        private const int kNoRequesterId = -1;

        /// <summary>
        /// Set by the request pages. Users who are not admins then only load and change tickets they requested themselves
        /// or that belong to an app they are responsible for, either as requested or as requesting app. Auditors still see
        /// all tickets, but can change only those. Callers that have to resolve tickets of other requesters, e.g. the
        /// interface request handling in modelling, leave it off.
        /// </summary>
        public bool RestrictToResponsibleRequests { get; init; }

        private List<int>? scopedOwnerIds;
        private List<int> responsibleOwnerIds = [];
        private List<long> responsibleOwnerTicketIds = [];
        /// <summary>The owners each ticket is registered for (owner_ticket), loaded for the owners of the handler.</summary>
        private Dictionary<long, HashSet<int>> ownerTicketRegistrations = [];
        /// <summary>Whether <see cref="LoadOwnerScope"/> loaded the registrations for the scoped owners.</summary>
        private bool ownerTicketRegistrationsLoaded = false;

        /// <summary>
        /// Checks whether the active ticket may be changed. Without the request restriction this is always the case, as
        /// the other phases decide on their own who may change a ticket, except for the four eyes principle of the review
        /// (see <see cref="IsBlockedByFourEyes(WfTicket)"/>).
        /// </summary>
        public bool CanChangeActTicket()
        {
            return (!RestrictToResponsibleRequests || ActTicket.Editable) && !IsBlockedByFourEyes(ActTicket);
        }

        /// <summary>
        /// Checks whether a configured state action may be offered and performed on the active ticket or its tasks. Read-only
        /// actions are always allowed, all others need a user who is not read-only and may change the ticket, and a ticket
        /// whose reload has not failed: with outdated states, the action would be sent with them and rejected.
        /// </summary>
        /// <param name="action">State action to check.</param>
        public bool CanPerformActionOnActTicket(WfStateAction action)
        {
            return WfStateAction.IsReadonlyType(action.ActionType) || (!ReadOnlyMode && !ActTicketOutdated && CanChangeActTicket());
        }

        /// <summary>
        /// Checks whether the active ticket may be changed and tells the user if not.
        /// </summary>
        private bool CheckActTicketChangeable()
        {
            if (CanChangeActTicket())
            {
                return true;
            }
            if (IsBlockedByFourEyes(ActTicket))
            {
                DisplayFourEyesRefusal();
            }
            else
            {
                DisplayMessageInUi(null, userConfig.GetText("save_request"), userConfig.GetText("E5114"), true);
            }
            return false;
        }

        /// <summary>
        /// Keeps the apps the handler was initialized with and loads the tickets registered for them, if the request
        /// restriction applies or, in the UI, the workflow is owner based: there the registrations also select tickets
        /// by owner (see <see cref="IsRegisteredForOwners"/>).
        /// </summary>
        /// <param name="activeApiConnection">Connection running with the role of the user.</param>
        /// <param name="ownerIds">Ids of the apps of the user, null if the caller does not scope the handler to them.</param>
        internal async Task LoadOwnerScope(ApiConnection activeApiConnection, List<int>? ownerIds)
        {
            scopedOwnerIds = ownerIds;
            responsibleOwnerIds = ownerIds ?? [];
            responsibleOwnerTicketIds = [];
            ownerTicketRegistrations = [];
            ownerTicketRegistrationsLoaded = false;
            bool selectsByOwner = userConfig.ReqOwnerBased && !usedInMwServer;
            if ((RestrictToResponsibleRequests || selectsByOwner) && responsibleOwnerIds.Count > 0)
            {
                List<TicketId> ownerTickets = await activeApiConnection.SendQueryAsync<List<TicketId>>(RequestQueries.getOwnerTicketIds,
                    new { ownerIds = responsibleOwnerIds });
                responsibleOwnerTicketIds = [.. ownerTickets.Select(ticket => ticket.Id).Distinct()];
                ownerTicketRegistrations = ownerTickets
                    .GroupBy(ticket => ticket.Id)
                    .ToDictionary(group => group.Key, group => group.Select(ticket => ticket.OwnerId).ToHashSet());
                ownerTicketRegistrationsLoaded = true;
            }
        }

        /// <summary>Returns whether a ticket is registered (owner_ticket) for one of the owners.</summary>
        /// <param name="ticketId">The id of the ticket.</param>
        /// <param name="ownerIds">The owners.</param>
        private bool IsRegisteredForOwners(long ticketId, IReadOnlyCollection<int> ownerIds)
        {
            return ownerTicketRegistrations.TryGetValue(ticketId, out HashSet<int>? registeredOwnerIds)
                && registeredOwnerIds.Overlaps(ownerIds);
        }

        /// <summary>
        /// Loads the ticket list of the phase with the same filters as deep links and reloads, filtered in owner based mode
        /// by the apps of <see cref="LoadOwnerScope"/>. Their ticket registrations are reused instead of being loaded again.
        /// </summary>
        /// <param name="allStates">True to load tickets of all states instead of the phase's state range.</param>
        /// <param name="fullTickets">True to load the full ticket details.</param>
        internal async Task<List<WfTicket>> FetchTicketList(bool allStates, bool fullTickets)
        {
            if (dbAcc == null)
            {
                return [];
            }
            List<long>? ownerTicketIds = ownerTicketRegistrationsLoaded ? responsibleOwnerTicketIds : null;
            return await dbAcc.FetchTickets(MasterStateMatrix, scopedOwnerIds, allStates, fullTickets, GetTicketFilter(), ownerTicketIds);
        }

        /// <summary>
        /// Combines the request restriction with the visibility group filter, and leaves out the tasks the provisioning
        /// is writing (see <see cref="HidesAutomaticImplTasks"/>), so that ticket list, deep link and reload apply the
        /// same rules.
        /// </summary>
        private Func<WfTicket, bool>? GetTicketFilter()
        {
            Func<WfTicket, bool>? accessFilter = GetAccessTicketFilter();
            if (!HidesAutomaticImplTasks)
            {
                return accessFilter;
            }
            return ticket => (accessFilter == null || accessFilter(ticket)) && RemoveAutomaticImplTasks(ticket);
        }

        /// <summary>Combines the request restriction with the visibility group filter.</summary>
        private Func<WfTicket, bool>? GetAccessTicketFilter()
        {
            Func<WfTicket, bool>? visibilityFilter = GetVisibilityTicketFilter();
            if (!RestrictToResponsibleRequests || userConfig.CanUseAnyRole(Roles.Admin))
            {
                return visibilityFilter;
            }
            return ticket => ApplyRequestRestriction(ticket) && (visibilityFilter == null || visibilityFilter(ticket));
        }

        /// <summary>
        /// Keeps the ticket changeable only if the user is responsible for it and decides whether it is shown at all.
        /// A ticket the owner based filter already marked as not changeable stays so.
        /// </summary>
        private bool ApplyRequestRestriction(WfTicket ticket)
        {
            bool responsible = IsResponsibleForRequest(ticket);
            ticket.Editable &= responsible;
            return responsible || userConfig.CanUseAnyRole(Roles.Auditor);
        }

        /// <summary>
        /// Checks whether the ticket was requested by the user or belongs to one of the apps the user is responsible for:
        /// as owner of a request task (the requested app of an interface request), as requesting app of an interface
        /// request, or as app the ticket was registered for. This is the rule of the owner based filter in the request phase.
        /// </summary>
        internal bool IsResponsibleForRequest(WfTicket ticket)
        {
            int requesterId = userConfig.User.DbId > 0 ? userConfig.User.DbId : kNoRequesterId;
            return ticket.IsEditableForOwner(responsibleOwnerTicketIds, responsibleOwnerIds, requesterId, true);
        }
    }
}
