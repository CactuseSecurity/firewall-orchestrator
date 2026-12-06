using FWO.Basics;
using FWO.Data.Workflow;

namespace FWO.Services.Workflow
{
    /// <summary>
    /// Selection of the tickets and implementation tasks shown on the implementation and review pages by owner, gateway and
    /// assignment to the user. Tickets and tasks are selected with the same rules, so that the tickets and tasks of the single
    /// owners together are those of all owners.
    /// </summary>
    public partial class WfHandler
    {
        /// <summary>Ids of the tickets of the current selection.</summary>
        private HashSet<long> selectedTicketIds = [];

        /// <summary>
        /// Gets the tickets of the current selection, a subset of <see cref="TicketList"/>. Taken from the ticket list on each
        /// call, as reloaded tickets replace their entries there; so the selection shows their current data.
        /// </summary>
        /// <returns>A new list of the selected tickets.</returns>
        public List<WfTicket> GetSelectedTickets()
        {
            return [.. TicketList.Where(ticket => selectedTicketIds.Contains(ticket.Id))];
        }

        /// <summary>
        /// Selects the tickets and implementation tasks of the loaded tickets that match all filters of a selection.
        /// An implementation task is selected if its request task belongs to the owners, it is on the gateway, it is assigned to
        /// the user (if wanted) and it is listed in the phase. A ticket is selected if one of its request tasks of the owners
        /// has an implementation task on the gateway and, if wanted, the ticket, that request task or one of these
        /// implementation tasks is assigned to the user.
        /// </summary>
        /// <param name="selection">The filters.</param>
        public void SelectTasks(WfTaskSelection selection)
        {
            selectedTicketIds = [.. TicketList.Where(ticket => ticket.Tasks.Any(reqTask => TicketMatches(ticket, reqTask, selection))).Select(ticket => ticket.Id)];
            AllVisibleImplTasks = [];
            foreach (WfTicket ticket in TicketList)
            {
                foreach (WfReqTask reqTask in ticket.Tasks.Where(reqTask => BelongsToSelectedOwners(ticket, reqTask, selection)))
                {
                    foreach (WfImplTask implTask in reqTask.ImplementationTasks.Where(implTask => IsOnDevice(reqTask, implTask, selection.DeviceId)
                        && (!selection.AssignedToMe || IsAssignedToMe(implTask)) && IsListedInPhase(ticket, implTask)))
                    {
                        implTask.TicketId = ticket.Id;
                        implTask.ReqTaskId = reqTask.Id;
                        AllVisibleImplTasks.Add(implTask);
                    }
                }
            }
        }

        /// <summary>Returns whether a request task selects its ticket.</summary>
        private bool TicketMatches(WfTicket ticket, WfReqTask reqTask, WfTaskSelection selection)
        {
            if (!BelongsToSelectedOwners(ticket, reqTask, selection))
            {
                return false;
            }
            List<WfImplTask> implTasksOnDevice = [.. reqTask.ImplementationTasks.Where(implTask => IsOnDevice(reqTask, implTask, selection.DeviceId))];
            if (selection.DeviceId != null && implTasksOnDevice.Count == 0)
            {
                return false;
            }
            return !selection.AssignedToMe || IsAssignedToMe(ticket) || IsAssignedToMe(reqTask) || implTasksOnDevice.Any(IsAssignedToMe);
        }

        /// <summary>
        /// Returns whether a request task belongs to the selected owners or, if selected, to no owner at all.
        /// </summary>
        private bool BelongsToSelectedOwners(WfTicket ticket, WfReqTask reqTask, WfTaskSelection selection)
        {
            return BelongsToOwners(ticket, reqTask, selection.OwnerIds)
                || (selection.WithoutOwner && BelongsToNoOwner(ticket, reqTask));
        }

        /// <summary>
        /// Returns whether a request task belongs to no owner: it has no owner, no requesting owner and its ticket is registered
        /// for no owner.
        /// </summary>
        private bool BelongsToNoOwner(WfTicket ticket, WfReqTask reqTask)
        {
            return reqTask.Owners.Count == 0
                && reqTask.GetAddInfoIntValueOrZero(AdditionalInfoKeys.ReqOwner) == 0
                && !ownerTicketRegistrations.ContainsKey(ticket.Id);
        }

        /// <summary>
        /// Returns whether a request task belongs to one of the owners: they are its owners, requested it or its ticket is
        /// registered for one of them (owner_ticket), as for the visibility of the ticket. Without owners given, all request
        /// tasks do. The requester of a ticket is no owner, so tickets the user only requested belong to none.
        /// </summary>
        private bool BelongsToOwners(WfTicket ticket, WfReqTask reqTask, IReadOnlyCollection<int>? ownerIds)
        {
            return ownerIds == null
                || reqTask.Owners.Any(owner => ownerIds.Contains(owner.Owner.Id))
                || ownerIds.Contains(reqTask.GetAddInfoIntValueOrZero(AdditionalInfoKeys.ReqOwner))
                || IsRegisteredForOwners(ticket.Id, ownerIds);
        }

        /// <summary>
        /// Returns whether an implementation task is on the gateway; without a gateway given, all are. The single task created
        /// for all gateways of a request task (see <see cref="ReqDeviceInputOptions.oneTaskForAllDevices"/>) has no gateway and
        /// is on every gateway; other tasks without gateway, e.g. the fallback task if no gateway was found, are on none.
        /// </summary>
        private static bool IsOnDevice(WfReqTask reqTask, WfImplTask implTask, int? deviceId)
        {
            return deviceId == null
                || implTask.DeviceId == deviceId
                || (implTask.DeviceId == null && reqTask.HasAllDevicesSelected());
        }

        /// <summary>
        /// Returns whether a ticket or task is handled by the user or assigned to the user or to one of the groups of the user.
        /// </summary>
        private bool IsAssignedToMe(WfStatefulObject statefulObject)
        {
            return IsAssignedToCurrentUser(statefulObject.CurrentHandler) || IsAssignedToCurrentUserGroup(statefulObject.AssignedGroup);
        }

        /// <summary>
        /// Returns whether an implementation task is listed in the implementation task list of the current phase. The task
        /// must have reached the phase: the tickets are fetched if any of their request tasks is in the phase, so they may hold
        /// implementation tasks still in an earlier phase. Tasks already beyond the phase stay listed, like in the ticket view.
        /// If the phase shows tickets by their ticket state, the ticket must also be in the phase, as for the ticket list.
        /// </summary>
        /// <param name="ticket">The ticket of the implementation task.</param>
        /// <param name="implTask">The implementation task.</param>
        private bool IsListedInPhase(WfTicket ticket, WfImplTask implTask)
        {
            if (MasterStateMatrix.VisibilityMode == PhaseVisibilityMode.TicketState
                && (ticket.StateId < MasterStateMatrix.LowestInputState || ticket.StateId >= MasterStateMatrix.LowestEndState))
            {
                return false;
            }
            return implTask.StateId >= StateMatrix(implTask.TaskType).LowestInputState;
        }
    }
}
