using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Workflow;
using FWO.Logging;

namespace FWO.Services.Workflow
{
    /// <summary>
    /// Completes the planning of request tasks in the action "Create implementation tasks" when nobody has to plan them:
    /// the action has created their implementation tasks, which is the planning, on targets whose device specific setting
    /// autoCompletePlanning is set (e.g. Guardicore). Such a request task is promoted to the end state of its active
    /// planning phase, so that its implementation tasks are written without a planner. Request tasks with another target
    /// stay in the planning for a person.
    /// </summary>
    public partial class WfHandler
    {
        /// <summary>
        /// Promotes the request tasks in scope whose planning completes automatically to the end state of their planning
        /// phase, see <see cref="SelectRequestTasksCompletingPlanning"/>. Each promotion is commented on the request task
        /// and derives the ticket state anew.
        /// </summary>
        /// <param name="ticket">Ticket whose request tasks are checked.</param>
        /// <param name="scopeTask">Request task in the request task scope: only this task, a bundled task together with
        /// its bundle once every member has reached the state of this task. Null in the ticket scope.</param>
        /// <returns>The number of promoted request tasks.</returns>
        public async Task<int> CompletePlanningOfAutomaticRequestTasks(WfTicket ticket, WfReqTask? scopeTask)
        {
            List<WfReqTask> reqTasks = await SelectRequestTasksCompletingPlanning(ticket, scopeTask);
            foreach (WfReqTask reqTask in reqTasks)
            {
                await PromoteRequestTaskCompletingPlanning(reqTask, (int)stateMatrixDict.Matrices[reqTask.TaskType].PlanningLowestEndState!);
            }
            if (reqTasks.Count > 0)
            {
                Log.WriteInfo(kCreateImplTasksLogTitle, $"Completed the planning of {reqTasks.Count} request tasks of ticket {ticket.Id} automatically.");
            }
            return reqTasks.Count;
        }

        /// <summary>
        /// The request tasks in scope whose planning completes automatically: they have passed the approval and are still
        /// in an active planning phase, they have implementation tasks, and the target of every implementation task (the
        /// gateway of a rule task, the management of an object task) has the setting autoCompletePlanning.
        /// </summary>
        /// <param name="ticket">Ticket whose request tasks are checked.</param>
        /// <param name="scopeTask">Request task in the request task scope; null in the ticket scope.</param>
        internal async Task<List<WfReqTask>> SelectRequestTasksCompletingPlanning(WfTicket ticket, WfReqTask? scopeTask)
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
                if (IsInActivePlanning(reqTask) && reqTask.ImplementationTasks.Count > 0 && await AllTargetsCompletePlanning(reqTask))
                {
                    selected.Add(reqTask);
                }
            }
            return selected;
        }

        /// <summary>Whether a request task has passed the approval and is below the end state of an active planning phase.</summary>
        private bool IsInActivePlanning(WfReqTask reqTask)
        {
            return stateMatrixDict.Matrices.TryGetValue(reqTask.TaskType, out StateMatrix? matrix)
                && matrix.PlanningLowestEndState is int planningEndState
                && reqTask.StateId >= matrix.ApprovalLowestEndState
                && reqTask.StateId < planningEndState;
        }

        /// <summary>
        /// Whether the target of every implementation task of a request task has the setting autoCompletePlanning. An
        /// implementation task without target (no gateway for a rule task, no management for an object task) is left to a
        /// person, as are task types without targets.
        /// </summary>
        private async Task<bool> AllTargetsCompletePlanning(WfReqTask reqTask)
        {
            bool isRuleTask = IsRuleTaskType(reqTask.TaskType);
            if (!isRuleTask && !WfObjectTaskHelper.IsManagementObjectTask(reqTask.TaskType))
            {
                return false;
            }
            List<int?> targetIds = [.. reqTask.ImplementationTasks.Select(implTask => isRuleTask ? implTask.DeviceId : implTask.ManagementId)];
            if (targetIds.Any(targetId => targetId is not > 0))
            {
                return false;
            }
            List<int> ids = [.. targetIds.OfType<int>().Distinct()];
            if (isRuleTask)
            {
                await EnsureDevicesLoaded();
                List<int> gatewayManagementIds = [.. ids.Select(GetManagementIdOfDevice).OfType<int>().Distinct()];
                await EnsureAutoPlanSettings(ids, gatewayManagementIds);
            }
            else
            {
                await EnsureAutoPlanSettings(kNoIds, ids);
            }
            DeviceSpecificScopeType scopeType = isRuleTask ? DeviceSpecificScopeType.Gateway : DeviceSpecificScopeType.Management;
            return ids.All(id => GetResolvedSettings(scopeType, id).AutoCompletePlanning);
        }

        /// <summary>Promotes a request task to the end state of its planning and comments why.</summary>
        private async Task PromoteRequestTaskCompletingPlanning(WfReqTask reqTask, int planningEndStateId)
        {
            if (ReqTaskPromotionOverride != null)
            {
                await ReqTaskPromotionOverride(reqTask, planningEndStateId);
                return;
            }
            SetReqTaskEnv(reqTask);
            await ConfAddCommentToReqTask(userConfig.GetText("U8006"));
            reqTask.StateId = planningEndStateId;
            await PromoteReqTask(reqTask);
        }
    }
}
