using FWO.Data.Workflow;
using FWO.Logging;

namespace FWO.Services.Workflow
{
    /// <summary>
    /// Defines how an explicit workflow monitoring state change is applied.
    /// </summary>
    public enum MonitoringStateChangeMode
    {
        /// <summary>
        /// Updates only the selected object state and suppresses state actions.
        /// </summary>
        LocalOnly,

        /// <summary>
        /// Updates the selected object and recalculates parent object states without state actions.
        /// </summary>
        CascadeParents,

        /// <summary>
        /// Updates the selected object, recalculates parent states, and triggers state actions.
        /// </summary>
        TriggerActions
    }

    /// <summary>
    /// Explicit state changes of tickets, request tasks, implementation tasks and approvals by admins in the workflow
    /// monitoring, logged with the acting admin.
    /// </summary>
    public partial class WfHandler
    {
        /// <summary>
        /// Applies an explicit ticket state change from workflow monitoring.
        /// </summary>
        public async Task ChangeTicketStateForMonitoring(WfTicket ticket, int targetStateId, MonitoringStateChangeMode mode)
        {
            SetMonitoringTicketEnv(ticket);
            int oldStateId = ActTicket.StateId;
            ActTicket.StateId = targetStateId;
            await UpdateActTicketState(mode == MonitoringStateChangeMode.TriggerActions, false);
            LogMonitoringStateChange(WfObjectScopes.Ticket, ActTicket.Id, ActTicket.Id, oldStateId, targetStateId, mode);
        }

        /// <summary>
        /// Applies an explicit request task state change from workflow monitoring.
        /// </summary>
        public async Task ChangeReqTaskStateForMonitoring(WfTicket ticket, WfReqTask reqTask, int targetStateId, MonitoringStateChangeMode mode)
        {
            SetMonitoringTicketEnv(ticket);
            SetReqTaskEnv(reqTask);
            int oldStateId = ActReqTask.StateId;
            ActReqTask.StateId = targetStateId;
            await UpdateActReqTaskState(mode == MonitoringStateChangeMode.TriggerActions);

            if (mode != MonitoringStateChangeMode.LocalOnly)
            {
                await UpdateActTicketStateFromReqTasks(mode == MonitoringStateChangeMode.TriggerActions, false);
            }
            LogMonitoringStateChange(WfObjectScopes.RequestTask, ActReqTask.Id, ActTicket.Id, oldStateId, targetStateId, mode);
        }

        /// <summary>
        /// Applies an explicit implementation task state change from workflow monitoring.
        /// </summary>
        public async Task ChangeImplTaskStateForMonitoring(WfTicket ticket, WfReqTask reqTask, WfImplTask implTask, int targetStateId, MonitoringStateChangeMode mode)
        {
            SetMonitoringTicketEnv(ticket);
            SetReqTaskEnv(reqTask);
            SetImplTaskEnv(implTask);
            int oldStateId = ActImplTask.StateId;
            ActImplTask.StateId = targetStateId;
            await UpdateActImplTaskState(mode == MonitoringStateChangeMode.TriggerActions);
            ResetImplTaskList();

            if (mode != MonitoringStateChangeMode.LocalOnly)
            {
                await UpdateReqTaskStatesFromActImplTask(mode == MonitoringStateChangeMode.TriggerActions);
                await UpdateActTicketStateFromReqTasks(mode == MonitoringStateChangeMode.TriggerActions, false);
            }
            LogMonitoringStateChange(WfObjectScopes.ImplementationTask, ActImplTask.Id, ActTicket.Id, oldStateId, targetStateId, mode);
        }

        /// <summary>
        /// Applies an explicit approval state change from workflow monitoring.
        /// </summary>
        public async Task ChangeApprovalStateForMonitoring(WfTicket ticket, WfReqTask reqTask, WfApproval approval, int targetStateId, MonitoringStateChangeMode mode)
        {
            SetMonitoringTicketEnv(ticket);
            SetReqTaskEnv(reqTask);
            await SetApprovalEnv(approval, false);
            StateMatrix approvalTaskMatrix = stateMatrixDict.Matrices[ActReqTask.TaskType];
            int oldStateId = ActApproval.StateId;
            ActApproval.StateId = approvalTaskMatrix.ApprovalLowestEndState > 0
                ? approvalTaskMatrix.GetApprovalStateForRequestTask(targetStateId)
                : targetStateId;
            if (approvalTaskMatrix.ApprovalLowestEndState > 0
                && approvalTaskMatrix.IsApprovalDecision(ActApproval.StateId))
            {
                ActApproval.ApprovalDate = DateTime.UtcNow;
                ActApproval.ApproverDn = CurrentUserDn();
            }
            await UpdateActApproval(mode == MonitoringStateChangeMode.TriggerActions);

            if (mode != MonitoringStateChangeMode.LocalOnly)
            {
                await UpdateActReqTaskStateFromApprovals(mode == MonitoringStateChangeMode.TriggerActions);
                SyncActTicketFromReqTask(ActReqTask);
                await UpdateActTicketStateFromReqTasks(mode == MonitoringStateChangeMode.TriggerActions, false);
            }
            LogMonitoringStateChange(WfObjectScopes.Approval, ActApproval.Id, ActTicket.Id, oldStateId, ActApproval.StateId, mode);
        }

        /// <summary>
        /// Sets the ticket of a monitoring state change. The monitoring page reads its tickets without resetting their
        /// change tracking, which then reports a change from state 0. The state shown to the admin is the one the ticket
        /// write is guarded against and the state actions start from.
        /// </summary>
        private void SetMonitoringTicketEnv(WfTicket ticket)
        {
            SetTicketEnv(ticket);
            ActTicket.ResetStateChanged();
        }

        private void LogMonitoringStateChange(WfObjectScopes scope, long objectId, long ticketId, int oldStateId, int newStateId, MonitoringStateChangeMode mode)
        {
            Log.WriteWarning("Workflow Monitoring",
                $"Admin monitoring state change by {MonitoringActor()}: {scope} {objectId} on ticket {ticketId} changed from state {oldStateId} to {newStateId} with mode {mode}.");
        }

        private void LogMonitoringImplementationTasksCreated(long ticketId, long reqTaskId, int createdCount)
        {
            Log.WriteWarning("Workflow Monitoring",
                $"Admin monitoring implementation task creation by {MonitoringActor()}: created {createdCount} implementation task(s) for request task {reqTaskId} on ticket {ticketId}.");
        }

        private string MonitoringActor()
        {
            foreach (string? actor in new[] { AuthUser?.FindFirst("x-hasura-uuid")?.Value, AuthUser?.Identity?.Name, userConfig.User.Name, userConfig.User.Dn })
            {
                if (!string.IsNullOrWhiteSpace(actor))
                {
                    return actor;
                }
            }
            return userConfig.User.DbId > 0 ? userConfig.User.DbId.ToString() : "unknown";
        }
    }
}
