using FWO.Data.Workflow;

namespace FWO.Services.Workflow
{
    /// <summary>
    /// Four eyes principle of the review phase: if activated, the user who planned a ticket may not review it. The planner of
    /// a request task is recorded in its additional info (<see cref="AdditionalInfoKeys.Planner"/>) whenever a user works on
    /// it in the planning phase: starts or continues it, adds, changes, deletes or promotes its implementation tasks or promotes
    /// it or its ticket, in any task selection, in the UI or by a workflow action executed for the user in the middleware. So
    /// the last planning handler counts, independent of the view used for planning. The current handler of the
    /// request task is no indicator, as the planning views work on the implementation tasks without taking the request task over.
    /// </summary>
    public partial class WfHandler
    {
        /// <summary>
        /// Returns whether the four eyes principle keeps the user from reviewing a ticket: the setting is active, this is the
        /// review phase, the planning phase is active and the user is the recorded planner of one of the request tasks. The
        /// engine acting on its own behalf is never kept from it; acting for a caller (see <see cref="ActsForCaller"/>), the
        /// caller is, as in the UI.
        /// </summary>
        /// <param name="ticket">The ticket.</param>
        public bool IsBlockedByFourEyes(WfTicket ticket)
        {
            return (!SystemContext || ActsForCaller) && IsUserBlockedByFourEyes(ticket);
        }

        /// <summary>
        /// Returns whether the four eyes principle keeps the user of the handler from reviewing a ticket, also if the handler
        /// runs in the system context: the workflow API runs its handler there, but acts on behalf of its caller, whose
        /// identity it sets as user. A user without dn, e.g. the middleware itself, is never the recorded planner.
        /// </summary>
        /// <param name="ticket">The ticket.</param>
        public bool IsUserBlockedByFourEyes(WfTicket ticket)
        {
            return userConfig.ReqReviewFourEyes
                && Phase == WorkflowPhases.review
                && MasterStateMatrix.PhaseActive.TryGetValue(WorkflowPhases.planning, out bool planningActive) && planningActive
                && ticket.Tasks.Any(IsPlannedByCurrentUser);
        }

        /// <summary>Returns whether the four eyes principle keeps the user from reviewing the ticket of an implementation task.</summary>
        /// <param name="implTask">The implementation task.</param>
        public bool IsBlockedByFourEyes(WfImplTask implTask)
        {
            WfTicket? ticket = TicketOfImplTask(implTask);
            return ticket != null && IsBlockedByFourEyes(ticket);
        }

        /// <summary>
        /// Returns the ticket of an implementation task: the current ticket if it is the one of the task, else the ticket from
        /// the ticket list. Without ticket id, e.g. for a task taken from a reloaded ticket, the ticket holding its request task
        /// is searched; if none is found, the task is regarded as one of the current ticket, so that the check is not skipped.
        /// </summary>
        /// <param name="implTask">The implementation task.</param>
        private WfTicket? TicketOfImplTask(WfImplTask implTask)
        {
            if (implTask.TicketId == 0)
            {
                if (implTask.ReqTaskId == 0 || ActTicket.Tasks.Any(reqTask => reqTask.Id == implTask.ReqTaskId))
                {
                    return ActTicket;
                }
                return TicketList.FirstOrDefault(candidate => candidate.Tasks.Any(reqTask => reqTask.Id == implTask.ReqTaskId)) ?? ActTicket;
            }
            return ActTicket.Id == implTask.TicketId
                ? ActTicket
                : TicketList.FirstOrDefault(candidate => candidate.Id == implTask.TicketId);
        }

        /// <summary>Returns whether the user is the recorded planner of a request task.</summary>
        /// <param name="reqTask">The request task.</param>
        private bool IsPlannedByCurrentUser(WfReqTask reqTask)
        {
            return IsAssignedToCurrentUserDn(reqTask.GetAddInfoValue(AdditionalInfoKeys.Planner));
        }

        /// <summary>Records the user as planner of a request task, see <see cref="RecordPlanner(IEnumerable{WfReqTask})"/>.</summary>
        /// <param name="reqTask">The request task worked on; the instance in the current ticket is updated as well.</param>
        private Task RecordPlanner(WfReqTask reqTask) => RecordPlanner([reqTask]);

        /// <summary>
        /// Records the user as planner of request tasks when working on them in the planning phase. The record is written only
        /// for the tasks whose planner changes, and always, independent of the setting, so that activating the setting covers
        /// the tickets already planned. The engine acting on its own behalf plans nothing; acting for a caller, as the
        /// middleware does for a workflow action a user triggered (see <see cref="ActsForCaller"/>), it records the caller,
        /// like the UI does for the same action. The stored ticket is read once per ticket for all its tasks, not once per
        /// task, as a promotion may record the planner of many tasks.
        /// </summary>
        /// <param name="reqTasks">The request tasks worked on; their instances in the current ticket are updated as well.</param>
        private async Task RecordPlanner(IEnumerable<WfReqTask> reqTasks)
        {
            string plannerDn = userConfig.User.Dn;
            if (Phase != WorkflowPhases.planning || (SystemContext && !ActsForCaller) || ReadOnlyMode || string.IsNullOrWhiteSpace(plannerDn))
            {
                return;
            }
            List<WfReqTask> newlyPlannedTasks = [.. reqTasks.Where(reqTask => !IsPlannedByCurrentUser(reqTask))];
            if (newlyPlannedTasks.Count == 0)
            {
                return;
            }
            await SetAddInfoInReqTasks(newlyPlannedTasks, AdditionalInfoKeys.Planner, plannerDn);
            foreach (WfReqTask reqTask in newlyPlannedTasks)
            {
                WfReqTask? ticketInstance = ActTicket.Tasks.FirstOrDefault(task => task.Id == reqTask.Id);
                if (ticketInstance != null && !ReferenceEquals(ticketInstance, reqTask))
                {
                    ticketInstance.SetAddInfo(AdditionalInfoKeys.Planner, plannerDn);
                }
            }
        }

        /// <summary>Tells the user that the four eyes principle keeps them from reviewing the ticket.</summary>
        private void DisplayFourEyesRefusal()
        {
            DisplayMessageInUi(null, userConfig.GetText("review_four_eyes"), userConfig.GetText("E5115"), true);
        }
    }
}
