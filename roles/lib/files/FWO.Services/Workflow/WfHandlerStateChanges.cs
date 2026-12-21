using FWO.Basics;
using FWO.Data;
using FWO.Data.Workflow;
using FWO.Logging;

namespace FWO.Services.Workflow
{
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
        /// Only the request tasks the acting user can see are promoted (see <see cref="PromotesOnlyVisibleTasks"/>), with the
        /// task selection <see cref="AutoPromoteTaskSelection.Manual"/> only the tasks a person implements. If tasks are left
        /// behind, the ticket follows its request tasks instead of taking the requested state.
        /// </remarks>
        /// <param name="ticket">The ticket, holding the requested state.</param>
        /// <param name="taskSelection">Tasks to promote.</param>
        /// <returns>False when nothing was promoted, or when the ticket state was not persisted, in particular when the ticket
        /// was changed in the meantime.</returns>
        public async Task<bool> PromoteTasksAndTicket(WfStatefulObject ticket, AutoPromoteTaskSelection taskSelection = AutoPromoteTaskSelection.All)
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
                int readTicketStateId = ActTicket.StateChanged() ? ActTicket.ChangedFrom() : ActTicket.StateId;
                (bool ticketUnchanged, WfTicket? storedTicket) = await CheckActTicketStateUnchanged(targetTicketStateId);
                if (!ticketUnchanged)
                {
                    return false;
                }

                BeginWorkflowEmailBundle();
                emailBundleStarted = true;

                TicketPromotionRequest request = new(targetTicketStateId, readTicketStateId, promotionComment, storedTicket);
                bool promoted = taskSelection == AutoPromoteTaskSelection.Manual
                    ? await PromoteManualTasksOfActTicket(request)
                    : await PromoteVisibleTasksAndActTicket(request);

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
                if (await RefusesReqTaskPromotionAsImplementedAutomatically(
                    [.. requestTasks.Where(requestTask => requestTask.Id == ActReqTask.Id || requestTask.StateId < reqTask.StateId)], reqTask.StateId)
                    || await RefusesPromotionBeyondCaller(ActReqTask, reqTask.StateId))
                {
                    DisplayPromoteReqTaskMode = false;
                    return;
                }
                HiddenFollowers hiddenFollowers = await LoadHiddenFollowers(ActReqTask);
                foreach (WfReqTask requestTask in requestTasks)
                {
                    if ((requestTask.Id != ActReqTask.Id && requestTask.StateId >= reqTask.StateId) || hiddenFollowers.Contains(requestTask.Id))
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
                await FollowHiddenBundleTasks(hiddenFollowers, ActReqTask, reqTask.StateId);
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
                // a task moved straight into a finished state keeps an empty start, as the begin of its work is unknown
                if (reqTask.StateId < reqTaskMatrix.ImplementationLowestEndState)
                {
                    reqTask.Start = DateTime.UtcNow;
                }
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
                await PersistReqTaskState(reqTask, reqTaskMatrix);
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
        /// request task. Tasks that already reached a later state are deliberately left untouched, as are
        /// the given hidden followers, which the caller lets follow, see <see cref="FollowHiddenBundleTasks"/>.
        /// </summary>
        private async Task PromoteLaggingBundledRequestTasks(int targetStateId, UiUser? currentHandler, HiddenFollowers? hiddenFollowers = null)
        {
            foreach (WfReqTask bundledTask in GetBundledRequestTasks(ActReqTask)
                .Where(task => task.Id != ActReqTask.Id && task.StateId < targetStateId && hiddenFollowers?.Contains(task.Id) != true))
            {
                bundledTask.StateId = targetStateId;
                bundledTask.CurrentHandler = currentHandler;
                if (bundledTask.Start == null && ActReqTask.Start != null)
                {
                    bundledTask.Start = ActReqTask.Start;
                }
                StateMatrix reqTaskMatrix = stateMatrixDict.Matrices[bundledTask.TaskType];
                await PersistReqTaskState(bundledTask, reqTaskMatrix);
                SyncActTicketFromReqTask(bundledTask);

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
                if (await RefusesAsImplementedAutomatically(ActImplTask) || await RefusesImplTaskPromotionBeyondCaller(ActImplTask, implTask.StateId))
                {
                    DisplayPromoteImplTaskMode = false;
                    return;
                }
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
        /// <param name="statefulObject">Object to promote.</param>
        /// <param name="scope">Scope of the object.</param>
        /// <param name="toStateId">Target state; null for the first allowed transition.</param>
        /// <param name="taskSelection">Tasks of a ticket or request task to promote, see <see cref="AutoPromoteTaskSelection"/>.</param>
        public async Task<bool> AutoPromote(WfStatefulObject statefulObject, WfObjectScopes scope, int? toStateId,
            AutoPromoteTaskSelection taskSelection = AutoPromoteTaskSelection.All)
        {
            if (taskSelection == AutoPromoteTaskSelection.Manual)
            {
                return await AutoPromoteManualTasks(statefulObject, scope, toStateId);
            }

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
                    return await PromoteRequestTask(statefulObject);
                case WfObjectScopes.ImplementationTask:
                    return await PromoteImplementationTask(statefulObject);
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

        /// <summary>
        /// Promotes the request task into the state set on it, with the request tasks of its bundle still below that state;
        /// their pending approvals and the ticket follow. Like <see cref="PromoteReqTask"/>, a person's auto-forward does not
        /// move them past an implementation task the provisioning is writing (see
        /// <see cref="RefusesReqTaskPromotionAsImplementedAutomatically"/>), nor change a request task of its bundle or an
        /// approval the person cannot see (see <see cref="RefusesPromotionBeyondCaller"/>); the auto-forward of a state event
        /// is not refused.
        /// </summary>
        /// <param name="statefulObject">The request task, holding the target state.</param>
        /// <returns>False if the promotion was refused: nothing was written and the request task holds the state it was read in.</returns>
        private async Task<bool> PromoteRequestTask(WfStatefulObject statefulObject)
        {
            int readStateId = statefulObject.StateChanged() ? statefulObject.ChangedFrom() : statefulObject.StateId;
            SetReqTaskEnv((WfReqTask)statefulObject);
            if (await RefusesReqTaskPromotionAsImplementedAutomatically(
                [.. GetBundledRequestTasks(ActReqTask).Where(reqTask => reqTask.Id == ActReqTask.Id || reqTask.StateId < statefulObject.StateId)],
                statefulObject.StateId) || await RefusesPromotionBeyondCaller(ActReqTask, statefulObject.StateId))
            {
                statefulObject.StateId = readStateId;
                statefulObject.ResetStateChanged();
                ActReqTask.StateId = readStateId;
                ActReqTask.ResetStateChanged();
                return false;
            }
            HiddenFollowers hiddenFollowers = await LoadHiddenFollowers(ActReqTask);
            ActReqTask.StateId = statefulObject.StateId;
            ActReqTask.CurrentHandler = statefulObject.CurrentHandler;
            await UpdateActReqTaskState();
            // A request-task auto-promote can bypass the approval phase. Synchronize pending approvals
            // to their own approval outcome before deriving the parent ticket.
            StateMatrix reqTaskMatrix = stateMatrixDict.Matrices[ActReqTask.TaskType];
            await UpdateReqTaskAndApprovalStatesFromTicket(ActReqTask, reqTaskMatrix, ActReqTask.StateId);
            await PromoteLaggingBundledRequestTasks(ActReqTask.StateId, statefulObject.CurrentHandler, hiddenFollowers);
            await FollowHiddenBundleTasks(hiddenFollowers, ActReqTask, ActReqTask.StateId);
            await UpgradeImplTaskStatesToReqTasksInPlanning(GetBundledRequestTasks(ActReqTask));
            await UpdateActTicketStateFromReqTasks();
            return true;
        }

        /// <summary>
        /// Promotes the implementation task into the state set on it; its request task with its bundle, their pending
        /// approvals and the ticket follow. A person's auto-forward does not change a request task of the bundle or an
        /// approval the person cannot see (see <see cref="RefusesImplTaskPromotionBeyondCaller"/>); the auto-forward of a
        /// state event is not refused.
        /// </summary>
        /// <param name="statefulObject">The implementation task, holding the target state.</param>
        /// <returns>False if the promotion was refused: nothing was written and the implementation task holds the state it was read in.</returns>
        private async Task<bool> PromoteImplementationTask(WfStatefulObject statefulObject)
        {
            int readStateId = statefulObject.StateChanged() ? statefulObject.ChangedFrom() : statefulObject.StateId;
            SetImplTaskEnv((WfImplTask)statefulObject);
            bool resolvedReqTask = ActReqTask.Id == ActImplTask.ReqTaskId;
            if (resolvedReqTask && await RefusesImplTaskPromotionBeyondCaller(ActImplTask, statefulObject.StateId))
            {
                statefulObject.StateId = readStateId;
                statefulObject.ResetStateChanged();
                ActImplTask.StateId = readStateId;
                ActImplTask.ResetStateChanged();
                return false;
            }
            ActImplTask.StateId = statefulObject.StateId;
            ActImplTask.CurrentHandler = statefulObject.CurrentHandler;
            if (!resolvedReqTask)
            {
                // Without its request task the state cannot be cascaded, and deriving the ticket from an unrelated request task would be wrong.
                Log.WriteWarning(kAutoPromoteLogTitle, $"Request task {ActImplTask.ReqTaskId} of implementation task {ActImplTask.Id} could not be resolved; " +
                    "the request task and ticket states are not updated.");
                await UpdateActImplTaskState();
                return true;
            }
            await PersistActImplTaskStateAndCascade();
            return true;
        }

        /// <summary>
        /// Persists the state of the active implementation task and lets its request task (with bundled request tasks),
        /// their pending approvals and the ticket follow.
        /// </summary>
        /// <param name="placeholderData">Placeholder values of the notifications of the state changes.</param>
        /// <param name="updateTicket">False if the caller promotes several implementation tasks and lets the ticket follow
        /// once after the last of them.</param>
        private async Task PersistActImplTaskStateAndCascade(NotificationPlaceholderData? placeholderData = null, bool updateTicket = true)
        {
            if (Phase == WorkflowPhases.implementation)
            {
                RecordWorkStart(ActImplTask, ActStateMatrix);
            }
            // the stop is recorded when the task is stored in a finished state
            await UpdateActImplTaskState(placeholderData: placeholderData);
            ResetImplTaskList();
            await UpdateReqTaskStatesFromActImplTask(placeholderData: placeholderData);
            // Implementation tasks may exist before the approval phase is completed, so their promotion can bypass it.
            await SyncPendingApprovalsToReqTaskStates(GetBundledRequestTasks(ActReqTask));
            if (updateTicket)
            {
                await UpdateActTicketStateFromReqTasks(placeholderData: placeholderData);
            }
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
                ActTicket.CompletionDate = DateTime.UtcNow;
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
            await PersistReqTaskState(ActReqTask, ActStateMatrix, triggerActions);
            SyncActTicketFromReqTask(ActReqTask);
        }

        private async Task<bool> UpdateRequestTasksFromTicket(bool triggerActions = true,
            int? targetTicketStateId = null, string? approvalComment = null, WfTicket? storedTicket = null,
            IReadOnlyList<WfReqTask>? requestTasksToUpdate = null)
        {
            bool requestTaskActionsChangedState = false;
            List<WfReqTask> requestTasks = [.. requestTasksToUpdate ?? ActTicket.Tasks];
            int synchronizationTicketStateId = targetTicketStateId ?? ActTicket.StateId;
            // Read the stored ticket once for the whole loop, unless the caller has just read it: every task and approval
            // below needs the same pre-change snapshot for the change history, and none of them is affected by another's write.
            storedTicket ??= dbAcc != null && requestTasks.Count > 0 ? await dbAcc.LoadPreviousTicket(ActTicket.Id) : null;
            foreach (WfReqTask reqtask in requestTasks)
            {
                StateMatrix reqTaskMatrix = stateMatrixDict.Matrices[reqtask.TaskType];
                int newReqTaskState = ReqTaskStateFromTicketState(reqTaskMatrix, synchronizationTicketStateId);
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

        /// <summary>
        /// The state a request task follows a state of its ticket into: the state its matrix derives from the ticket state;
        /// in the approval phase a ticket state at or above the end state of the phase is taken over as it is.
        /// </summary>
        /// <param name="reqTaskMatrix">State matrix of the request task type.</param>
        /// <param name="ticketStateId">State of the ticket.</param>
        private int ReqTaskStateFromTicketState(StateMatrix reqTaskMatrix, int ticketStateId)
        {
            if (Phase == WorkflowPhases.approval && ticketStateId >= reqTaskMatrix.LowestEndState)
            {
                return ticketStateId;
            }
            return reqTaskMatrix.getDerivedStateFromSubStates([ticketStateId]);
        }

        /// <summary>
        /// The state a request task is promoted into by the promotion of its ticket into the given state, see
        /// <see cref="ReqTaskStateFromTicketState"/>; the ticket state itself for a request task of an unknown task type.
        /// </summary>
        /// <param name="reqTask">The request task.</param>
        /// <param name="ticketTargetStateId">Target state of the ticket.</param>
        private int ReqTaskTargetOf(WfReqTask reqTask, int ticketTargetStateId)
        {
            return stateMatrixDict.Matrices.TryGetValue(reqTask.TaskType, out StateMatrix? reqTaskMatrix)
                ? ReqTaskStateFromTicketState(reqTaskMatrix, ticketTargetStateId)
                : ticketTargetStateId;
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
            return GetApprovalsToUpdate(reqTask.Approvals, reqTaskMatrix, newReqTaskState);
        }

        /// <summary>
        /// The pending approvals a request task decides implicitly when it moves into the given state: those below it and
        /// below the end state of the approval, if the approval phase is active.
        /// </summary>
        private static List<WfApproval> GetApprovalsToUpdate(IEnumerable<WfApproval> approvals, StateMatrix reqTaskMatrix, int newReqTaskState)
        {
            bool approvalPhaseActive = reqTaskMatrix.PhaseActive.TryGetValue(WorkflowPhases.approval, out bool active)
                && active;
            if (!approvalPhaseActive)
            {
                return [];
            }
            return approvals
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
                    approval.ApprovalDate = DateTime.UtcNow;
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
                await PersistReqTaskState(reqTask, reqTaskMatrix, triggerActions, storedTicket);
            }
            foreach (WfApproval approval in approvals)
            {
                AuditUnexpectedStateTransition(approval, WfObjectScopes.Approval, reqTaskMatrix);
                await dbAcc.UpdateApprovalInDb(approval, ActTicket.Id, ActTicket.Requester, triggerActions, storedTicket);
            }
        }

        /// <summary>
        /// Derives the state of the request task from its implementation tasks and persists it. A request task does not
        /// finish while the provisioning is still writing one of its implementation tasks, see
        /// <see cref="FinishesBeforeItsWrittenTask"/>.
        /// </summary>
        private async Task UpdateReqTaskStateFromImplTasks(WfReqTask reqTask, bool triggerActions = true, WfTicket? storedTicket = null,
            NotificationPlaceholderData? placeholderData = null)
        {
            if (reqTask.ImplementationTasks.Count > 0)
            {
                int derivedStateId = ActStateMatrix.getDerivedStateFromSubStates(ImplTaskStatesOf(reqTask, storedTicket));
                if (FinishesBeforeItsWrittenTask(reqTask, derivedStateId, storedTicket))
                {
                    Log.WriteDebug("UpdateReqTaskStateFromImplTasks", $"Request task {reqTask.Id} keeps state {reqTask.StateId} instead of the " +
                        $"finished state {derivedStateId}: the provisioning is still writing one of its implementation tasks.");
                }
                else
                {
                    reqTask.StateId = derivedStateId;
                }
            }
            StateMatrix? reqTaskMatrix = dbAcc != null ? stateMatrixDict.Matrices[reqTask.TaskType] : null;
            await PersistReqTaskState(reqTask, reqTaskMatrix, triggerActions, storedTicket, placeholderData);
            SyncActTicketFromReqTask(reqTask);
        }

        /// <summary>
        /// Whether the state derived from the implementation tasks would finish the request task while the provisioning is
        /// still writing one of them below that state: a matrix may derive a finished state from implementation tasks in work
        /// (see <see cref="StateMatrix.DerivedStates"/>), e.g. when a person has finished the other tasks. The stored tasks
        /// decide, as the provisioning may have marked a task since it was loaded.
        /// </summary>
        /// <param name="reqTask">Request task with its loaded implementation tasks.</param>
        /// <param name="derivedStateId">State derived from its implementation tasks.</param>
        /// <param name="storedTicket">Stored ticket; null to use the loaded implementation tasks only.</param>
        private bool FinishesBeforeItsWrittenTask(WfReqTask reqTask, int derivedStateId, WfTicket? storedTicket)
        {
            StateMatrix reqTaskMatrix = stateMatrixDict.Matrices.TryGetValue(reqTask.TaskType, out StateMatrix? configuredMatrix)
                ? configuredMatrix
                : ActStateMatrix;
            return derivedStateId >= reqTaskMatrix.ImplementationLowestEndState && derivedStateId > reqTask.StateId
                && StoredImplTasksOf(reqTask, storedTicket).Any(implTask => implTask.StateId < derivedStateId && IsBeingImplementedAutomatically(implTask));
        }

        /// <summary>
        /// The states a request task is derived from: those of its loaded implementation tasks, and of its stored ones
        /// the loaded ticket leaves out, e.g. hidden from the user by visibility. Without them the last visible task
        /// finished would finish the request task while the others are still open.
        /// </summary>
        /// <param name="reqTask">Request task with its loaded implementation tasks.</param>
        /// <param name="storedTicket">Stored ticket; null to use the loaded implementation tasks only.</param>
        private static List<int> ImplTaskStatesOf(WfReqTask reqTask, WfTicket? storedTicket)
        {
            return [.. AllImplTasksOf(reqTask, storedTicket).Select(implTask => implTask.StateId)];
        }

        /// <summary>
        /// The loaded implementation tasks of a request task and its stored ones the loaded ticket leaves out, e.g. hidden
        /// from the user by visibility.
        /// </summary>
        /// <param name="reqTask">Request task with its loaded implementation tasks.</param>
        /// <param name="storedTicket">Stored ticket; null to take the loaded implementation tasks only.</param>
        private static List<WfImplTask> AllImplTasksOf(WfReqTask reqTask, WfTicket? storedTicket)
        {
            HashSet<long> loadedIds = [.. reqTask.ImplementationTasks.Select(implTask => implTask.Id)];
            IEnumerable<WfImplTask> storedImplTasks = storedTicket?.Tasks.FirstOrDefault(task => task.Id == reqTask.Id)?.ImplementationTasks ?? [];
            return [.. reqTask.ImplementationTasks, .. storedImplTasks.Where(implTask => implTask.Id > 0 && !loadedIds.Contains(implTask.Id))];
        }

        private async Task UpdateReqTaskStatesFromActImplTask(bool triggerActions = true,
            NotificationPlaceholderData? placeholderData = null)
        {
            SyncReqTaskStartTime(ActReqTask);
            WfTicket? storedTicket = dbAcc != null ? await dbAcc.LoadPreviousTicket(ActReqTask.TicketId) : null;
            List<WfReqTask> hiddenFollowers = await HiddenFollowersOf(ActReqTask, storedTicket);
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
                StateMatrix? bundledTaskMatrix = dbAcc != null ? stateMatrixDict.Matrices[bundledTask.TaskType] : null;
                await PersistReqTaskState(bundledTask, bundledTaskMatrix, triggerActions, storedTicket, placeholderData);
                SyncActTicketFromReqTask(bundledTask);
            }
            // the loaded ones followed above; those the loaded ticket leaves out follow from the stored ticket
            await FollowHiddenBundleTasks(hiddenFollowers, ActReqTask, _ => ActReqTask.StateId, storedTicket, triggerActions, placeholderData);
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
            await PersistImplTaskState(ActImplTask, ActStateMatrix, triggerActions, placeholderData: placeholderData);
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
    }
}
