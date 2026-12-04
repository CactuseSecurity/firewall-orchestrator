using FWO.Basics;
using FWO.Data;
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

    public partial class WfHandler
    {
        private const string kAutoPromoteLogTitle = "AutoPromote";

        public string? WorkflowEmailBundleId { get; private set; }

        private void BeginWorkflowEmailBundle()
        {
            WorkflowEmailBundleId = Guid.NewGuid().ToString("N");
            ActionHandler?.ResetBundledDelegations();
        }

        private void ClearWorkflowEmailBundle()
        {
            WorkflowEmailBundleId = null;
        }

        // promote the different objects

        /// <summary>
        /// Moves the active ticket into the state of the given object and persists it.
        /// </summary>
        /// <returns>False when the state was not persisted, in particular when the ticket was changed in the meantime.</returns>
        public async Task<bool> PromoteTicket(WfStatefulObject ticket)
        {
            try
            {
                ActTicket.StateId = ticket.StateId;
                bool promoted = await UpdateActTicketState();
                ResetTicketActions();
                return promoted;
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, userConfig.GetText("promote_ticket"), "", true);
            }
            return false;
        }

        public async Task<bool> PromoteTicketAndTasks(WfStatefulObject ticket)
        {
            bool emailBundleStarted = false;
            bool emailBundleFlushAttempted = false;
            string? promotionComment = TakeOptComment(ticket);
            using IDisposable stateChangeCommentScope = BeginStateChangeComment(promotionComment);
            try
            {
                if (!CheckActTicketChangeable() || !await PromoteTicket(ticket))
                {
                    return false;
                }

                BeginWorkflowEmailBundle();
                emailBundleStarted = true;

                // The ticket actions may have run in the middleware and moved the ticket, its request tasks and approvals.
                await TakeOverStoredStatesOfActTicket();
                await UpdateRequestTasksFromTicket(approvalComment: promotionComment);
                await UpgradeImplTaskStatesToReqTasksInPlanning(ActTicket.Tasks);
                // In the request phase, task actions execute in middleware and
                // may promote the task and ticket further. The UI still holds
                // the pre-action task state here, so deriving the ticket from
                // it would overwrite the middleware result with stale data.
                if (Phase != WorkflowPhases.request)
                {
                    await UpdateActTicketStateFromReqTasks(syncImplementationTasks: false);
                }

                // Set before the call so a throw inside it still counts as attempted and the finally does
                // not report the same delivery failure a second time.
                emailBundleFlushAttempted = true;
                await FlushWorkflowEmailBundle();
                return true;
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, userConfig.GetText("promote_ticket"), "", true);
            }
            finally
            {
                if (emailBundleStarted)
                {
                    // Captured emails were suppressed at their state action, so an aborted promote must
                    // still flush what was collected - those request tasks did change state.
                    if (!emailBundleFlushAttempted)
                    {
                        await FlushWorkflowEmailBundle();
                    }
                    ClearWorkflowEmailBundle();
                }
            }
            return false;
        }

        /// <summary>
        /// Promotes lower request tasks and approvals before persisting the requested ticket state.
        /// In the planning phase, the implementation tasks are raised to their request task state as well.
        /// </summary>
        /// <remarks>
        /// The request tasks are written before the ticket, so the ticket is first checked to be still in the state this
        /// handler read: a ticket another user or job has moved in the meantime is left alone, tasks included.
        /// </remarks>
        /// <returns>False when the ticket state was not persisted, in particular when the ticket was changed in the meantime.</returns>
        public async Task<bool> PromoteTasksAndTicket(WfStatefulObject ticket)
        {
            if (IsBlockedByFourEyes(ActTicket))
            {
                DisplayFourEyesRefusal();
                return false;
            }
            bool emailBundleStarted = false;
            bool emailBundleFlushAttempted = false;
            string? promotionComment = TakeOptComment(ticket);
            using IDisposable stateChangeCommentScope = BeginStateChangeComment(promotionComment);
            try
            {
                int targetTicketStateId = ticket.StateId;
                (bool ticketUnchanged, WfTicket? storedTicket) = await CheckActTicketStateUnchanged(targetTicketStateId);
                if (!ticketUnchanged)
                {
                    return false;
                }

                // the request tasks promoted with the ticket in the planning phase are planned by the user
                HashSet<long> promotedTaskIds = [.. ActTicket.Tasks.Where(reqTask => reqTask.StateId < targetTicketStateId).Select(reqTask => reqTask.Id)];
                BeginWorkflowEmailBundle();
                emailBundleStarted = true;

                await UpdateRequestTasksFromTicket(targetTicketStateId: targetTicketStateId,
                    approvalComment: promotionComment, storedTicket: storedTicket);
                await UpgradeImplTaskStatesToReqTasksInPlanning(ActTicket.Tasks);
                ActTicket.StateId = targetTicketStateId;
                bool promoted = await UpdateActTicketState();
                // the request tasks are already stored in their new state, even if the ticket state was not
                await RecordPlanner(ActTicket.Tasks.Where(reqTask => promotedTaskIds.Contains(reqTask.Id)));

                emailBundleFlushAttempted = true;
                await FlushWorkflowEmailBundle();
                return promoted;
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, userConfig.GetText("promote_ticket"), "", true);
            }
            finally
            {
                if (emailBundleStarted)
                {
                    if (!emailBundleFlushAttempted)
                    {
                        await FlushWorkflowEmailBundle();
                    }
                    ClearWorkflowEmailBundle();
                }
            }
            return false;
        }

        /// <summary>
        /// Ends the active workflow email bundle and asks the middleware to send it. Delivery problems are
        /// reported to the promoting user and never turn a completed state change into a failed one. The
        /// flush itself decides whether a round trip is needed, so an empty bundle reports nothing.
        /// </summary>
        private async Task FlushWorkflowEmailBundle()
        {
            if (ActionHandler == null)
            {
                // Without an action handler no state action ran, so nothing was captured. Reporting an
                // email problem here would be misleading.
                return;
            }

            try
            {
                await ActionHandler.FlushWorkflowEmailBundleInMiddleware(ActTicket.Id);
            }
            catch (Exception exception)
            {
                Log.WriteError(userConfig.GetText("send_email"),
                    $"Could not send bundled workflow emails for ticket {ActTicket.Id}.", exception);
                DisplayMessageInUi(exception, userConfig.GetText("send_email"), userConfig.GetText("E9105"), true);
            }
        }

        public async Task PromoteReqTask(WfStatefulObject reqTask, bool setStartedHandler = true)
        {
            if (IsBlockedByFourEyes(ActTicket))
            {
                DisplayFourEyesRefusal();
                return;
            }
            try
            {
                List<WfReqTask> requestTasks = GetBundledRequestTasks(ActReqTask);
                foreach (WfReqTask requestTask in requestTasks)
                {
                    if (requestTask.Id != ActReqTask.Id && requestTask.StateId >= reqTask.StateId)
                    {
                        continue;
                    }
                    // ActReqTask is a working copy; use it for the selected task and the
                    // ticket instance for its bundled siblings so every task is persisted
                    // and its request-task actions are executed independently.
                    WfReqTask taskToPromote = requestTask.Id == ActReqTask.Id ? ActReqTask : requestTask;
                    await PromoteSingleReqTask(taskToPromote, reqTask.StateId, setStartedHandler);
                    StateMatrix reqTaskMatrix = stateMatrixDict.Matrices.TryGetValue(taskToPromote.TaskType, out StateMatrix? configuredMatrix)
                        ? configuredMatrix
                        : ActStateMatrix;
                    await UpdateReqTaskAndApprovalStatesFromTicket(taskToPromote, reqTaskMatrix, taskToPromote.StateId);
                }
                await UpdateActTicketStateFromReqTasks();
                DisplayPromoteReqTaskMode = false;
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, userConfig.GetText("promote_task"), "", true);
            }
        }

        private async Task PromoteSingleReqTask(WfReqTask reqTask, int targetStateId, bool setStartedHandler)
        {
            StateMatrix reqTaskMatrix = stateMatrixDict.Matrices.TryGetValue(reqTask.TaskType, out StateMatrix? configuredMatrix)
                ? configuredMatrix
                : ActStateMatrix;
            reqTask.StateId = targetStateId;
            if (setStartedHandler && reqTask.Start == null && reqTask.StateId >= reqTaskMatrix.LowestStartedState)
            {
                reqTask.Start = DateTime.Now;
                reqTask.CurrentHandler = userConfig.User;
            }
            else if (setStartedHandler && WorkMakesUserHandler)
            {
                // the user promoting the task handles it, even if someone else started it
                reqTask.CurrentHandler = userConfig.User;
            }

            if (reqTask.Id == ActReqTask.Id)
            {
                await UpdateActReqTaskState();
            }
            else
            {
                if (dbAcc != null)
                {
                    AuditUnexpectedStateTransition(reqTask, WfObjectScopes.RequestTask, reqTaskMatrix);
                    await dbAcc.UpdateReqTaskStateInDb(reqTask);
                }
                SyncActTicketFromReqTask(reqTask);
            }

            if (Phase == WorkflowPhases.planning)
            {
                await UpgradeImplTaskStatesToReqTask(reqTask);
                await RecordPlanner(reqTask);
            }
        }

        /// <summary>
        /// Keeps a bundled request-task group together when an automatic task action promotes one
        /// request task. Tasks that already reached a later state are deliberately left untouched.
        /// </summary>
        private async Task PromoteLaggingBundledRequestTasks(int targetStateId, UiUser? currentHandler)
        {
            foreach (WfReqTask bundledTask in GetBundledRequestTasks(ActReqTask)
                .Where(task => task.Id != ActReqTask.Id && task.StateId < targetStateId))
            {
                bundledTask.StateId = targetStateId;
                bundledTask.CurrentHandler = currentHandler;
                if (bundledTask.Start == null && ActReqTask.Start != null)
                {
                    bundledTask.Start = ActReqTask.Start;
                }
                if (dbAcc != null)
                {
                    StateMatrix bundledTaskMatrix = stateMatrixDict.Matrices[bundledTask.TaskType];
                    AuditUnexpectedStateTransition(bundledTask, WfObjectScopes.RequestTask, bundledTaskMatrix);
                    await dbAcc.UpdateReqTaskStateInDb(bundledTask);
                }
                SyncActTicketFromReqTask(bundledTask);

                StateMatrix reqTaskMatrix = stateMatrixDict.Matrices[bundledTask.TaskType];
                await UpdateReqTaskAndApprovalStatesFromTicket(bundledTask, reqTaskMatrix, targetStateId);
            }
        }

        public async Task PromoteImplTask(WfStatefulObject implTask, NotificationPlaceholderData? placeholderData = null)
        {
            if (IsBlockedByFourEyes(ActImplTask))
            {
                DisplayFourEyesRefusal();
                return;
            }
            try
            {
                ActImplTask.StateId = implTask.StateId;
                ActImplTask.CurrentHandler = userConfig.User;
                await PersistActImplTaskStateAndCascade(placeholderData);
                DisplayPromoteImplTaskMode = false;
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, userConfig.GetText("save_task"), "", true);
            }
        }

        /// <summary>
        /// Promotes a workflow object automatically, into the given state or else into its first allowed transition.
        /// </summary>
        /// <returns>False when nothing was promoted, or when a ticket promotion was not persisted, in particular because
        /// the ticket was changed in the meantime.</returns>
        public async Task<bool> AutoPromote(WfStatefulObject statefulObject, WfObjectScopes scope, int? toStateId)
        {
            if (!PrepareApprovalForAutoPromotion(statefulObject, scope))
            {
                return false;
            }

            if (!TrySetAutoPromotionState(statefulObject, scope, toStateId))
            {
                return false;
            }

            bool promoted = await ApplyAutoPromotion(statefulObject, scope);
            Log.WriteDebug(kAutoPromoteLogTitle, $"Done for {scope} id {GetStatefulObjectId(statefulObject)} with state {statefulObject.StateId}, promoted: {promoted}.");
            return promoted;
        }

        private bool PrepareApprovalForAutoPromotion(WfStatefulObject statefulObject, WfObjectScopes scope)
        {
            if (scope != WfObjectScopes.Approval)
            {
                return true;
            }

            if (statefulObject is not WfApproval approval || !SetReqTaskEnv(approval.TaskId))
            {
                return false;
            }

            WfApproval? storedApproval = ActReqTask.Approvals.FirstOrDefault(candidate => candidate.Id == approval.Id);
            // An automatic action may arrive after another action has already
            // completed this approval. Never select a different pending approval
            // or overwrite the completed one in that case.
            return storedApproval != null && storedApproval.StateId < ActStateMatrix.LowestEndState;
        }

        private bool TrySetAutoPromotionState(WfStatefulObject statefulObject, WfObjectScopes scope, int? toStateId)
        {
            if (toStateId.HasValue)
            {
                statefulObject.StateId = toStateId.Value;
                Log.WriteDebug(kAutoPromoteLogTitle, $"Using configured target state {statefulObject.StateId} for {scope} id {GetStatefulObjectId(statefulObject)}.");
                return true;
            }

            List<int> possibleStates = ActStateMatrix.getAllowedTransitions(statefulObject.StateId, true);
            if (possibleStates.Count == 0)
            {
                return false;
            }

            statefulObject.StateId = possibleStates[0];
            Log.WriteDebug(kAutoPromoteLogTitle, $"Using fallback target state {statefulObject.StateId} for {scope} id {GetStatefulObjectId(statefulObject)} from allowed transitions [{string.Join(", ", possibleStates)}].");
            return true;
        }

        private async Task<bool> ApplyAutoPromotion(WfStatefulObject statefulObject, WfObjectScopes scope)
        {
            switch (scope)
            {
                case WfObjectScopes.Ticket:
                    SetTicketEnv((WfTicket)statefulObject);
                    return await PromoteTicketOrTasksAndTicket(statefulObject);
                case WfObjectScopes.RequestTask:
                    await PromoteRequestTask(statefulObject);
                    break;
                case WfObjectScopes.ImplementationTask:
                    await PromoteImplementationTask(statefulObject);
                    break;
                case WfObjectScopes.Approval:
                    await PromoteApproval((WfApproval)statefulObject);
                    break;
            }
            return true;
        }

        private async Task<bool> PromoteTicketOrTasksAndTicket(WfStatefulObject statefulObject)
        {
            if (Phase == WorkflowPhases.request)
            {
                return await PromoteTicketAndFollowingTasks(statefulObject);
            }

            return await PromoteTasksAndTicket(statefulObject);
        }

        /// <summary>
        /// Promotes the ticket like a manual promotion in the request phase (see <see cref="PromoteTicketAndTasks"/>): the ticket
        /// is persisted first, then its request tasks and their pending approvals follow the ticket state.
        /// </summary>
        /// <remarks>
        /// While the ticket is being created only the ticket is promoted: the creation actions of its request tasks run after
        /// those of the ticket and require the request tasks in their created state. The creating caller lets the request tasks
        /// follow afterwards (see <see cref="SaveTicket"/>).
        /// </remarks>
        /// <returns>False when the ticket state was not persisted.</returns>
        private async Task<bool> PromoteTicketAndFollowingTasks(WfStatefulObject ticket)
        {
            bool ticketBeingCreated = ticket.StateChangedByCreation();
            if (!await PromoteTicket(ticket))
            {
                return false;
            }
            if (ticketBeingCreated)
            {
                Log.WriteDebug(kAutoPromoteLogTitle, $"Ticket {ActTicket.Id} is being created; its request tasks follow after their creation actions.");
                return true;
            }
            // Further actions may already have moved the ticket on; the request tasks follow its current state.
            await UpdateRequestTasksFromTicket();
            return true;
        }

        private async Task PromoteRequestTask(WfStatefulObject statefulObject)
        {
            SetReqTaskEnv((WfReqTask)statefulObject);
            ActReqTask.StateId = statefulObject.StateId;
            ActReqTask.CurrentHandler = statefulObject.CurrentHandler;
            await UpdateActReqTaskState();
            // A request-task auto-promote can bypass the approval phase. Synchronize pending approvals
            // to their own approval outcome before deriving the parent ticket.
            StateMatrix reqTaskMatrix = stateMatrixDict.Matrices[ActReqTask.TaskType];
            await UpdateReqTaskAndApprovalStatesFromTicket(ActReqTask, reqTaskMatrix, ActReqTask.StateId);
            await PromoteLaggingBundledRequestTasks(ActReqTask.StateId, statefulObject.CurrentHandler);
            await UpgradeImplTaskStatesToReqTasksInPlanning(GetBundledRequestTasks(ActReqTask));
            await UpdateActTicketStateFromReqTasks();
        }

        private async Task PromoteImplementationTask(WfStatefulObject statefulObject)
        {
            SetImplTaskEnv((WfImplTask)statefulObject);
            ActImplTask.StateId = statefulObject.StateId;
            ActImplTask.CurrentHandler = statefulObject.CurrentHandler;
            if (ActReqTask.Id != ActImplTask.ReqTaskId)
            {
                // Without its request task the state cannot be cascaded, and deriving the ticket from an unrelated request task would be wrong.
                Log.WriteWarning(kAutoPromoteLogTitle, $"Request task {ActImplTask.ReqTaskId} of implementation task {ActImplTask.Id} could not be resolved; " +
                    "the request task and ticket states are not updated.");
                await UpdateActImplTaskState();
                return;
            }
            await PersistActImplTaskStateAndCascade();
        }

        /// <summary>
        /// Persists the state of the active implementation task and lets its request task (with bundled request tasks),
        /// their pending approvals and the ticket follow.
        /// </summary>
        private async Task PersistActImplTaskStateAndCascade(NotificationPlaceholderData? placeholderData = null)
        {
            if (Phase == WorkflowPhases.implementation && ActImplTask.Stop == null && ActImplTask.StateId >= ActStateMatrix.LowestEndState)
            {
                ActImplTask.Stop = DateTime.Now;
            }
            await UpdateActImplTaskState(placeholderData: placeholderData);
            ResetImplTaskList();
            await UpdateReqTaskStatesFromActImplTask(placeholderData: placeholderData);
            // Implementation tasks may exist before the approval phase is completed, so their promotion can bypass it.
            await SyncPendingApprovalsToReqTaskStates(GetBundledRequestTasks(ActReqTask));
            await UpdateActTicketStateFromReqTasks(placeholderData: placeholderData);
        }

        private async Task PromoteApproval(WfApproval approval)
        {
            if (!SetReqTaskEnv(approval.TaskId))
            {
                return;
            }

            await SetApprovalEnv(approval, false);
            StateMatrix approvalTaskMatrix = stateMatrixDict.Matrices[ActReqTask.TaskType];
            approval.StateId = approvalTaskMatrix.GetApprovalStateForRequestTask(approval.StateId);
            await ApproveTask(approval);
        }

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
                ActApproval.ApprovalDate = DateTime.Now;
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

        private string CurrentUserDn()
        {
            string? authenticatedUserDn = AuthUser?.FindFirst("x-hasura-uuid")?.Value;
            string userDn = string.IsNullOrWhiteSpace(authenticatedUserDn) ? userConfig.User.Dn : authenticatedUserDn;
            return string.IsNullOrWhiteSpace(userDn) ? GlobalConst.kSystemUser : userDn;
        }

        private static string GetStatefulObjectId(WfStatefulObject statefulObject)
        {
            return statefulObject switch
            {
                WfTicket ticket => ticket.Id.ToString(),
                WfReqTask reqTask => reqTask.Id.ToString(),
                WfImplTask implTask => implTask.Id.ToString(),
                WfApproval approval => approval.Id.ToString(),
                _ => ""
            };
        }

        private static void AuditUnexpectedStateTransition(WfStatefulObject statefulObject, WfObjectScopes scope, StateMatrix stateMatrix)
        {
            if (!statefulObject.StateChanged() || statefulObject.StateChangedByCreation())
            {
                return;
            }

            int oldStateId = statefulObject.ChangedFrom();
            int newStateId = statefulObject.StateId;
            List<int> allowedTransitions = stateMatrix.getAllowedTransitions(oldStateId, allowAutomaticOnlyStates: true);
            if (allowedTransitions.Contains(newStateId))
            {
                return;
            }

            string configuredTransitions = allowedTransitions.Count == 0 ? "none" : string.Join(", ", allowedTransitions);
            Log.WriteWarning("Workflow State",
                $"Persisting workflow state transition {oldStateId}->{newStateId} for {scope} {GetStatefulObjectId(statefulObject)} that is not configured in the state matrix. Configured transitions: {configuredTransitions}.");
        }


        // synchronization between the different objects

        /// <summary>
        /// Persists the state of the active ticket. The write is refused when the ticket was changed in the meantime,
        /// see <see cref="WfDbAccess.UpdateTicketStateInDb"/>; the active ticket then holds the stored state.
        /// </summary>
        /// <returns>True when the ticket is stored in the requested state.</returns>
        private async Task<bool> UpdateActTicketState(bool triggerActions = true, bool syncImplementationTasks = true,
            NotificationPlaceholderData? placeholderData = null)
        {
            if (ActTicket.StateId >= MasterStateMatrix.MinTicketCompleted)
            {
                ActTicket.CompletionDate = DateTime.Now;
            }
            if (syncImplementationTasks)
            {
                await SyncImplTaskStatesAfterApproval();
            }
            bool stateStored = true;
            if (dbAcc != null)
            {
                AuditUnexpectedStateTransition(ActTicket, WfObjectScopes.Ticket, MasterStateMatrix);
                stateStored = await dbAcc.UpdateTicketStateInDb(ActTicket, triggerActions, placeholderData: placeholderData);
            }
            int idx = TicketList.FindIndex(x => x.Id == ActTicket.Id);
            if (idx >= 0)
            {
                TicketList[idx] = ActTicket;
            }
            return stateStored;
        }

        /// <summary>
        /// Checks that the active ticket is still stored in the state this handler read, before the request tasks are
        /// moved ahead of the ticket.
        /// </summary>
        /// <returns>False when the ticket was changed in the meantime, and the stored ticket if it was read.</returns>
        private async Task<(bool Unchanged, WfTicket? StoredTicket)> CheckActTicketStateUnchanged(int targetStateId)
        {
            if (dbAcc == null || ActTicket.Id <= 0)
            {
                return (true, null);
            }
            return await dbAcc.CheckTicketStateUnchanged(ActTicket, targetStateId);
        }

        private void SyncActTicketFromReqTask(WfReqTask reqTask)
        {
            int idx = ActTicket.Tasks.FindIndex(x => x.Id == reqTask.Id);
            if (idx >= 0)
            {
                ActTicket.Tasks[idx] = reqTask;
            }
        }

        private async Task UpdateActTicketStateFromReqTasks(bool triggerActions = true, bool syncImplementationTasks = true,
            NotificationPlaceholderData? placeholderData = null)
        {
            if (ActTicket.Tasks.Count > 0)
            {
                List<int> taskStates = [.. ActTicket.Tasks.Select(task => task.StateId)];
                if (dbAcc != null && ActTicket.Id > 0)
                {
                    WfTicket? persistedTicket = await dbAcc.LoadPreviousTicket(ActTicket.Id);
                    if (persistedTicket?.Tasks.Count > 0)
                    {
                        taskStates = [.. persistedTicket.Tasks.Select(task => task.StateId)];
                        Log.WriteDebug("UpdateActTicketStateFromReqTasks",
                            $"Ticket {ActTicket.Id}: using persisted request-task states {string.Join(", ", taskStates)} for ticket derivation.");
                    }
                }
                int derivedState = MasterStateMatrix.getDerivedStateFromSubStates(taskStates);
                Log.WriteDebug("UpdateActTicketStateFromReqTasks", $"Ticket {ActTicket.Id}: derived state {derivedState} from request task states {string.Join(", ", taskStates)}.");
                bool mixedTaskPhases = taskStates.Any(state => state < MasterStateMatrix.LowestStartedState)
                    && taskStates.Any(state => state >= MasterStateMatrix.LowestStartedState);
                if (!mixedTaskPhases || derivedState >= ActTicket.StateId)
                {
                    ActTicket.StateId = derivedState;
                }
                else
                {
                    Log.WriteDebug("UpdateActTicketStateFromReqTasks", $"Keeping ticket {ActTicket.Id} in state {ActTicket.StateId}; mixed request-task phases would derive a transient lower state {derivedState}.");
                }
            }
            await UpdateActTicketState(triggerActions, syncImplementationTasks, placeholderData);
        }

        public async Task UpdateActReqTaskState(bool triggerActions = true)
        {
            if (dbAcc != null)
            {
                AuditUnexpectedStateTransition(ActReqTask, WfObjectScopes.RequestTask, ActStateMatrix);
                await dbAcc.UpdateReqTaskStateInDb(ActReqTask, triggerActions);
            }
            SyncActTicketFromReqTask(ActReqTask);
        }

        private async Task<bool> UpdateRequestTasksFromTicket(bool triggerActions = true,
            int? targetTicketStateId = null, string? approvalComment = null, WfTicket? storedTicket = null)
        {
            bool requestTaskActionsChangedState = false;
            List<WfReqTask> requestTasks = [.. ActTicket.Tasks];
            int synchronizationTicketStateId = targetTicketStateId ?? ActTicket.StateId;
            // Read the stored ticket once for the whole loop, unless the caller has just read it: every task and approval
            // below needs the same pre-change snapshot for the change history, and none of them is affected by another's write.
            storedTicket ??= dbAcc != null && requestTasks.Count > 0 ? await dbAcc.LoadPreviousTicket(ActTicket.Id) : null;
            foreach (WfReqTask reqtask in requestTasks)
            {
                StateMatrix reqTaskMatrix = stateMatrixDict.Matrices[reqtask.TaskType];
                List<int> synchronizationTicketStates = [synchronizationTicketStateId];
                int newReqTaskState = reqTaskMatrix.getDerivedStateFromSubStates(synchronizationTicketStates);
                if (Phase == WorkflowPhases.approval && synchronizationTicketStateId >= reqTaskMatrix.LowestEndState)
                {
                    newReqTaskState = synchronizationTicketStateId;
                }
                int oldReqTaskState = reqtask.StateId;
                Log.WriteDebug("UpdateRequestTasksFromTicket", $"Ticket {ActTicket.Id} state {synchronizationTicketStateId}: request task {reqtask.Id} ({reqtask.TaskType}) state {reqtask.StateId} -> {newReqTaskState}.");
                await UpdateReqTaskAndApprovalStatesFromTicket(reqtask, reqTaskMatrix, newReqTaskState, triggerActions,
                    storedTicket, approvalComment);
                if (reqtask.StateId != oldReqTaskState)
                {
                    requestTaskActionsChangedState = true;
                    Log.WriteDebug("UpdateRequestTasksFromTicket", $"Request task {reqtask.Id} changed from {oldReqTaskState} to {reqtask.StateId}.");
                }
            }
            return requestTaskActionsChangedState;
        }

        private async Task UpdateReqTaskAndApprovalStatesFromTicket(WfReqTask reqTask, StateMatrix reqTaskMatrix, int newReqTaskState,
            bool triggerActions = true, WfTicket? storedTicket = null, string? approvalComment = null)
        {
            if (reqTask.StateId > newReqTaskState)
            {
                Log.WriteDebug("UpdateRequestTasksFromTicket", $"Keeping request task {reqTask.Id} in state {reqTask.StateId}; ticket-derived state is {newReqTaskState}.");
                return;
            }

            bool requestTaskStateChanged = reqTask.StateId < newReqTaskState;
            if (requestTaskStateChanged)
            {
                reqTask.StateId = newReqTaskState;
                if (WorkMakesUserHandler)
                {
                    // the user promoting the ticket handles its promoted tasks; saved with the state
                    reqTask.CurrentHandler = userConfig.User;
                }
            }
            List<WfApproval> approvalsToUpdate = GetApprovalsToUpdate(reqTask, reqTaskMatrix, newReqTaskState);
            if (!requestTaskStateChanged && approvalsToUpdate.Count == 0)
            {
                return;
            }

            await UpdateApprovalsFromTicket(approvalsToUpdate, reqTask, reqTaskMatrix, approvalComment);
            SyncActTicketFromReqTask(reqTask);
            await PersistReqTaskAndApprovals(reqTask, reqTaskMatrix, approvalsToUpdate, requestTaskStateChanged,
                triggerActions, storedTicket);
        }

        private static List<WfApproval> GetApprovalsToUpdate(WfReqTask reqTask, StateMatrix reqTaskMatrix, int newReqTaskState)
        {
            bool approvalPhaseActive = reqTaskMatrix.PhaseActive.TryGetValue(WorkflowPhases.approval, out bool active)
                && active;
            if (!approvalPhaseActive)
            {
                return [];
            }
            return reqTask.Approvals
                .Where(approval => approval.StateId < reqTaskMatrix.ApprovalLowestEndState
                    && approval.StateId < newReqTaskState).ToList();
        }

        private async Task UpdateApprovalsFromTicket(List<WfApproval> approvals, WfReqTask reqTask,
            StateMatrix reqTaskMatrix, string? approvalComment)
        {
            int approvalState = reqTaskMatrix.GetApprovalStateForRequestTask(reqTask.StateId);
            bool implicitApproval = approvalState == reqTaskMatrix.ApprovalLowestEndState
                && reqTask.StateId > reqTaskMatrix.ApprovalLowestEndState;
            foreach (WfApproval approval in approvals)
            {
                approval.StateId = approvalState;
                if (approval.StateId < reqTaskMatrix.ApprovalLowestEndState)
                {
                    continue;
                }
                if (reqTaskMatrix.IsApprovalDecision(approval.StateId))
                {
                    approval.ApprovalDate = DateTime.Now;
                    // The comment identifies this as an implicit approval. Keep the
                    // actual initiating user as approver so the approval remains
                    // resolvable and visible in the UI.
                    approval.ApproverDn = CurrentUserDn();
                }
                await AddApprovalPromotionComment(approval, approvalComment, implicitApproval);
            }
        }

        private async Task AddApprovalPromotionComment(WfApproval approval, string? approvalComment, bool implicitApproval)
        {
            if (!string.IsNullOrWhiteSpace(approvalComment))
            {
                await AddApprovalComment(approval, approvalComment);
            }
            else if (implicitApproval)
            {
                await AddImplicitApprovalComment(approval);
            }
        }

        private async Task PersistReqTaskAndApprovals(WfReqTask reqTask, StateMatrix reqTaskMatrix,
            List<WfApproval> approvals, bool requestTaskStateChanged, bool triggerActions, WfTicket? storedTicket)
        {
            if (dbAcc == null)
            {
                return;
            }
            if (requestTaskStateChanged)
            {
                AuditUnexpectedStateTransition(reqTask, WfObjectScopes.RequestTask, reqTaskMatrix);
                await dbAcc.UpdateReqTaskStateInDb(reqTask, triggerActions, storedTicket);
            }
            foreach (WfApproval approval in approvals)
            {
                AuditUnexpectedStateTransition(approval, WfObjectScopes.Approval, reqTaskMatrix);
                await dbAcc.UpdateApprovalInDb(approval, ActTicket.Id, ActTicket.Requester, triggerActions, storedTicket);
            }
        }

        private async Task UpdateReqTaskStateFromImplTasks(WfReqTask reqTask, bool triggerActions = true, WfTicket? storedTicket = null,
            NotificationPlaceholderData? placeholderData = null)
        {
            if (reqTask.ImplementationTasks.Count > 0)
            {
                List<int> implTaskStates = [];
                foreach (var implTask in reqTask.ImplementationTasks)
                {
                    implTaskStates.Add(implTask.StateId);
                }
                reqTask.StateId = ActStateMatrix.getDerivedStateFromSubStates(implTaskStates);
            }
            if (dbAcc != null)
            {
                AuditUnexpectedStateTransition(reqTask, WfObjectScopes.RequestTask, stateMatrixDict.Matrices[reqTask.TaskType]);
                await dbAcc.UpdateReqTaskStateInDb(reqTask, triggerActions, storedTicket, placeholderData);
            }
            SyncActTicketFromReqTask(reqTask);
        }

        private async Task UpdateReqTaskStatesFromActImplTask(bool triggerActions = true,
            NotificationPlaceholderData? placeholderData = null)
        {
            SyncReqTaskStopTime(ActReqTask);
            WfTicket? storedTicket = dbAcc != null ? await dbAcc.LoadPreviousTicket(ActReqTask.TicketId) : null;
            await UpdateReqTaskStateFromImplTasks(ActReqTask, triggerActions, storedTicket, placeholderData);

            List<WfReqTask> bundledTasks = [.. GetBundledRequestTasks(ActReqTask)
                .Where(task => task.Id != ActReqTask.Id && task.StateId < ActReqTask.StateId)];
            foreach (WfReqTask bundledTask in bundledTasks)
            {
                bundledTask.StateId = ActReqTask.StateId;
                if (bundledTask.Stop == null && ActReqTask.Stop != null)
                {
                    bundledTask.Stop = ActReqTask.Stop;
                }
                if (dbAcc != null)
                {
                    AuditUnexpectedStateTransition(bundledTask, WfObjectScopes.RequestTask, stateMatrixDict.Matrices[bundledTask.TaskType]);
                    await dbAcc.UpdateReqTaskStateInDb(bundledTask, triggerActions, storedTicket, placeholderData);
                }
                SyncActTicketFromReqTask(bundledTask);
            }
        }

        private List<WfReqTask> GetBundledRequestTasks(WfReqTask reqTask, int? stateId = null)
        {
            return GetBundledRequestTasks(ActTicket.Tasks, reqTask, userConfig.ReqConsiderBundling, stateId);
        }

        /// <summary>
        /// Returns the request tasks of the bundle the request task belongs to, including the request task itself.
        /// </summary>
        /// <param name="ticketTasks">The request tasks of the ticket of the request task.</param>
        /// <param name="reqTask">The request task.</param>
        /// <param name="considerBundling">Whether bundles are considered; otherwise the request task is returned alone.</param>
        /// <param name="stateId">If set, only the bundled tasks in this state are returned.</param>
        /// <returns>The bundled request tasks, or only the request task if it belongs to no bundle.</returns>
        internal static List<WfReqTask> GetBundledRequestTasks(IEnumerable<WfReqTask> ticketTasks, WfReqTask reqTask, bool considerBundling,
            int? stateId = null)
        {
            if (!considerBundling)
            {
                return [reqTask];
            }

            string bundleId = reqTask.GetAddInfoValue(AdditionalInfoKeys.FlowBundleId);
            return string.IsNullOrWhiteSpace(bundleId)
                ? [reqTask]
                : [.. ticketTasks.Where(task => task.GetAddInfoValue(AdditionalInfoKeys.FlowBundleId) == bundleId
                    && (!stateId.HasValue || task.StateId == stateId.Value))];
        }

        private async Task UpdateActImplTaskState(bool triggerActions = true, NotificationPlaceholderData? placeholderData = null)
        {
            if (dbAcc != null)
            {
                AuditUnexpectedStateTransition(ActImplTask, WfObjectScopes.ImplementationTask, ActStateMatrix);
                await dbAcc.UpdateImplTaskStateInDb(ActImplTask, triggerActions, placeholderData: placeholderData);
            }
            int index = ActReqTask.ImplementationTasks.FindIndex(x => x.Id == ActImplTask.Id);
            if (index >= 0)
            {
                ActReqTask.ImplementationTasks[index] = ActImplTask;
            }
            else
            {
                // due to actions the impl task may not be assigned
                ActReqTask.ImplementationTasks.Add(ActImplTask);
            }
        }

        private static void SyncReqTaskStopTime(WfReqTask reqTask)
        {
            bool openImplTask = false;
            foreach (var impltask in reqTask.ImplementationTasks)
            {
                if (impltask.Stop == null)
                {
                    openImplTask = true;
                }
            }
            if (!openImplTask && reqTask.Stop == null)
            {
                reqTask.Stop = reqTask.ImplementationTasks.FirstOrDefault(task => task.Stop != null)?.Stop;
            }
        }
    }
}
