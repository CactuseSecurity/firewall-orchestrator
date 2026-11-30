using FWO.Data.Workflow;
using FWO.Logging;

namespace FWO.Services.Workflow
{
    /// <summary>
    /// Promotes the request tasks handed to an external ticket system past the planning in the action "Create
    /// implementation tasks": they get no implementation tasks, as the external ticket system plans them itself, so nobody
    /// would plan them in FWO and they would hold the ticket in the planning.
    /// </summary>
    public partial class WfHandler
    {
        private const string kCreateImplTasksLogTitle = "Create Implementation Tasks";

        /// <summary>Replaces the promotion of a request task, for unit tests only.</summary>
        internal Func<WfReqTask, int, Task>? ReqTaskPromotionOverride { get; set; }

        /// <summary>
        /// Promotes the request tasks in scope that are handed to an external ticket system to the target state, see
        /// <see cref="SelectRequestTasksOfExternalTicketSystem"/>. Each promotion is commented on the request task and
        /// derives the ticket state anew.
        /// </summary>
        /// <param name="ticket">Ticket whose request tasks are promoted.</param>
        /// <param name="scopeTask">Request task in the request task scope: only this task, a bundled task together with
        /// its bundle once every member has reached the state of this task. Null in the ticket scope.</param>
        /// <param name="configuredTargetStateId">State to promote to, see <see cref="CreateImplTasksActionParams"/>; null
        /// for the lowest input state of the implementation of each request task.</param>
        /// <returns>The number of promoted request tasks.</returns>
        public async Task<int> PromoteRequestTasksOfExternalTicketSystem(WfTicket ticket, WfReqTask? scopeTask, int? configuredTargetStateId)
        {
            List<WfReqTask> reqTasks = await SelectRequestTasksOfExternalTicketSystem(ticket, scopeTask, configuredTargetStateId);
            foreach (WfReqTask reqTask in reqTasks)
            {
                await PromoteRequestTaskOfExternalTicketSystem(reqTask, TargetStateOf(reqTask, configuredTargetStateId));
            }
            if (reqTasks.Count > 0)
            {
                Log.WriteInfo(kCreateImplTasksLogTitle, $"Promoted {reqTasks.Count} request tasks of ticket {ticket.Id} handed to an " +
                    "external ticket system to their target state.");
            }
            return reqTasks.Count;
        }

        /// <summary>
        /// The request tasks in scope to promote to the target state: tasks whose management hands them to a selected
        /// external ticket system, that have passed the approval, are not yet finished in the implementation, e.g. not
        /// rejected, and are below a target state not below the state ready for the implementation.
        /// </summary>
        /// <param name="ticket">Ticket whose request tasks are checked.</param>
        /// <param name="scopeTask">Request task in the request task scope; null in the ticket scope.</param>
        /// <param name="configuredTargetStateId">State to promote to; null for the lowest input state of the implementation.</param>
        internal async Task<List<WfReqTask>> SelectRequestTasksOfExternalTicketSystem(WfTicket ticket, WfReqTask? scopeTask, int? configuredTargetStateId)
        {
            SetTicketEnv(ticket);
            List<WfReqTask> candidates = [.. ActTicket.Tasks];
            if (scopeTask != null)
            {
                candidates = TasksOfRequestTaskScope(candidates, scopeTask);
            }
            List<WfReqTask> selected = [];
            foreach (WfReqTask reqTask in candidates.OrderBy(task => task.TaskNumber))
            {
                if (IsApprovedAndNotImplemented(reqTask)
                    && await IsHandedToSelectedExternalTicketSystem(reqTask)
                    && IsBelowValidTargetState(reqTask, configuredTargetStateId))
                {
                    selected.Add(reqTask);
                }
            }
            return selected;
        }

        /// <summary>Whether a request task has passed the approval and is not finished in the implementation, e.g. rejected.</summary>
        private bool IsApprovedAndNotImplemented(WfReqTask reqTask)
        {
            return stateMatrixDict.Matrices.TryGetValue(reqTask.TaskType, out StateMatrix? matrix)
                && reqTask.StateId >= matrix.ApprovalLowestEndState
                && reqTask.StateId < matrix.ImplementationLowestEndState;
        }

        /// <summary>
        /// Whether a request task is below its target state and the target lets the ticket leave the phases before the
        /// implementation. A target below the state ready for the implementation, e.g. inside an active planning, would
        /// leave the task there: it is not promoted then, and a warning is logged while the task has not reached the
        /// ready state otherwise.
        /// </summary>
        private bool IsBelowValidTargetState(WfReqTask reqTask, int? configuredTargetStateId)
        {
            int readyStateId = stateMatrixDict.Matrices[reqTask.TaskType].ImplementationReadyState;
            int targetStateId = TargetStateOf(reqTask, configuredTargetStateId);
            if (targetStateId < readyStateId)
            {
                if (reqTask.StateId < readyStateId)
                {
                    Log.WriteWarning(kCreateImplTasksLogTitle, $"Request task {reqTask.Id} is not promoted: the target state {targetStateId} is " +
                        $"below the state {readyStateId} ready for the implementation. Set a target state of at least {readyStateId} " +
                        "in the action \"Create implementation tasks\".");
                }
                return false;
            }
            return reqTask.StateId < targetStateId;
        }

        /// <summary>
        /// The state a selected request task is promoted to: the configured one, else the lowest input state of the
        /// implementation in its state matrix.
        /// </summary>
        private int TargetStateOf(WfReqTask reqTask, int? configuredTargetStateId)
        {
            return configuredTargetStateId ?? stateMatrixDict.Matrices[reqTask.TaskType].MinImplTasksNeeded;
        }

        /// <summary>Promotes a request task to the target state and comments why.</summary>
        private async Task PromoteRequestTaskOfExternalTicketSystem(WfReqTask reqTask, int targetStateId)
        {
            if (ReqTaskPromotionOverride != null)
            {
                await ReqTaskPromotionOverride(reqTask, targetStateId);
                return;
            }
            SetReqTaskEnv(reqTask);
            await ConfAddCommentToReqTask(userConfig.GetText("U8005"));
            reqTask.StateId = targetStateId;
            await PromoteReqTask(reqTask);
        }
    }
}
