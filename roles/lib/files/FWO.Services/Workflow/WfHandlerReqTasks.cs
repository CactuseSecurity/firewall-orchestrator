using FWO.Data;
using FWO.Services.PathAnalysis;
using FWO.Data.Workflow;
using FWO.Logging;
using System.Text.Json;

namespace FWO.Services.Workflow
{
    public partial class WfHandler
    {
        public bool DisplayReqTaskMode = false;
        public bool EditReqTaskMode = false;
        public bool AddReqTaskMode = false;
        public bool PlanReqTaskMode = false;
        public bool DisplayAssignReqTaskMode = false;
        public bool DisplayApprovalReqMode = false;
        public bool DisplayDeleteReqTaskMode = false;
        public bool DisplayReqTaskCommentMode = false;
        public bool DisplayPathAnalysisMode = false;

        // Request Tasks

        public async Task<bool> ReloadActReqTask()
        {
            try
            {
                if (ActReqTask.Id <= 0 || ActReqTask.TicketId <= 0 || dbAcc == null)
                {
                    return false;
                }

                WfTicket? refreshedTicket = await dbAcc.FetchTicket(ActReqTask.TicketId, GetOwnerIdsForFiltering(), GetTicketFilter());
                if (refreshedTicket != null)
                {
                    int ticketIndex = TicketList.FindIndex(ticket => ticket.Id == refreshedTicket.Id);
                    if (ticketIndex >= 0)
                    {
                        TicketList[ticketIndex] = refreshedTicket;
                    }
                }
                WfReqTask? refreshedTask = refreshedTicket?.Tasks.FirstOrDefault(task => task.Id == ActReqTask.Id);
                if (refreshedTask == null)
                {
                    return false;
                }

                SetTicketEnv(refreshedTicket!);
                SetReqTaskEnv(refreshedTask);
                return true;
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, userConfig.GetText("fetch_requests"), "", true);
                return false;
            }
        }

        public void SelectReqTask(WfReqTask reqTask, ObjAction action)
        {
            if (action == ObjAction.add && reqTask.TicketId <= 0 && ActTicket != null)
            {
                reqTask.TicketId = ActTicket.Id;
            }
            SetReqTaskEnv(reqTask);
            SetReqTaskMode(action);
        }

        public async Task SelectReqTask(WfReqTask reqTask, ObjAction action, bool reload)
        {
            SetReqTaskEnv(await LoadReqTaskDetails(reqTask, reload));
            SetReqTaskMode(action);
        }

        public void SelectReqTaskPopUp(WfReqTask reqTask, ObjAction action)
        {
            SetReqTaskEnv(reqTask);
            SetReqTaskPopUpOpt(action);
        }

        public async Task SelectReqTaskPopUp(WfReqTask reqTask, ObjAction action, bool reload)
        {
            SetReqTaskEnv(await LoadReqTaskDetails(reqTask, reload));
            SetReqTaskPopUpOpt(action);
        }

        private async Task<WfReqTask> LoadReqTaskDetails(WfReqTask reqTask, bool reload)
        {
            if (!reload || reqTask.Id <= 0 || reqTask.TicketId <= 0 || dbAcc == null)
            {
                return reqTask;
            }

            try
            {
                WfTicket? ticket = await dbAcc.FetchTicket(reqTask.TicketId, GetOwnerIdsForFiltering(), GetTicketFilter());
                if (ticket != null)
                {
                    int ticketIndex = TicketList.FindIndex(existingTicket => existingTicket.Id == ticket.Id);
                    if (ticketIndex >= 0)
                    {
                        TicketList[ticketIndex] = ticket;
                    }
                    SetTicketEnv(ticket);
                }
                WfReqTask? fullReqTask = ticket?.Tasks.FirstOrDefault(task => task.Id == reqTask.Id);
                if (ticket == null || fullReqTask == null)
                {
                    return reqTask;
                }
                return fullReqTask;
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, userConfig.GetText("fetch_requests"), "", true);
                return reqTask;
            }
        }

        public bool SetReqTaskEnv(long reqTaskId)
        {
            WfReqTask? reqTask;
            foreach (var ticket in TicketList)
            {
                reqTask = ticket.Tasks.FirstOrDefault(x => x.Id == reqTaskId);
                if (reqTask != null)
                {
                    SetReqTaskEnv(reqTask);
                    return true;
                }
            }
            return false;
        }

        public void SetReqTaskEnv(WfReqTask reqTask)
        {
            ActReqTask = new(reqTask);
            ActTicket = ResolveTicketForReqTask(reqTask) ?? throw new InvalidOperationException($"Could not resolve ticket {ActReqTask.TicketId} for request task {reqTask.Id}.");
            ActStateMatrix = stateMatrixDict.Matrices[reqTask.TaskType];
        }

        /// <summary>
        /// Resolves the ticket that belongs to the supplied request task from the current context or ticket list.
        /// </summary>
        private WfTicket? ResolveTicketForReqTask(WfReqTask reqTask)
        {
            if (reqTask.TicketId > 0)
            {
                if (ActTicket != null && ActTicket.Id == reqTask.TicketId)
                {
                    return ActTicket;
                }

                return TicketList.FirstOrDefault(ticket => ticket.Id == reqTask.TicketId);
            }

            if (ActTicket != null)
            {
                if (AddTicketMode && ActTicket.Id <= 0)
                {
                    return ActTicket;
                }

                if (ActTicket.Tasks.Contains(reqTask))
                {
                    return ActTicket;
                }
            }

            return TicketList.FirstOrDefault(ticket => ticket.Tasks.Any(task => task.Id == reqTask.Id));
        }

        public bool TrySetReqTaskEnv(WfReqTask reqTask)
        {
            if (!stateMatrixDict.Matrices.ContainsKey(reqTask.TaskType))
            {
                return false;
            }

            if (ResolveTicketForReqTask(reqTask) == null)
            {
                return false;
            }

            SetReqTaskEnv(reqTask);
            return true;
        }

        public void SetReqTaskMode(ObjAction action)
        {
            ResetReqTaskActions();
            DisplayReqTaskMode = action == ObjAction.display || action == ObjAction.edit || action == ObjAction.add || action == ObjAction.approve || action == ObjAction.plan;
            EditReqTaskMode = action == ObjAction.edit || action == ObjAction.add;
            AddReqTaskMode = action == ObjAction.add;
            PlanReqTaskMode = action == ObjAction.plan;
            ApproveReqTaskMode = action == ObjAction.approve;
        }

        public void SetReqTaskPopUpOpt(ObjAction action)
        {
            DisplayAssignReqTaskMode = action == ObjAction.displayAssign;
            DisplayApprovalReqMode = action == ObjAction.displayApprovals;
            DisplayApproveMode = action == ObjAction.displayApprove;
            DisplayPromoteReqTaskMode = action == ObjAction.displayPromote;
            DisplayDeleteReqTaskMode = action == ObjAction.displayDelete;
            DisplayReqTaskCommentMode = action == ObjAction.displayComment;
            DisplayPathAnalysisMode = action == ObjAction.displayPathAnalysis;
        }

        public void ResetReqTaskActions()
        {
            DisplayReqTaskMode = false;
            EditReqTaskMode = false;
            AddReqTaskMode = false;
            PlanReqTaskMode = false;
            ApproveReqTaskMode = false;

            DisplayAssignReqTaskMode = false;
            DisplayApprovalReqMode = false;
            DisplayApproveMode = false;
            DisplayPromoteReqTaskMode = false;
            DisplayDeleteReqTaskMode = false;
            DisplayReqTaskCommentMode = false;
            DisplayPathAnalysisMode = false;
        }

        public async Task StartWorkOnReqTask(WfReqTask reqTask, ObjAction action)
        {
            if (ReadOnlyMode)
            {
                // read-only users follow the phase without starting work, so no state is written
                await SelectReqTask(reqTask, action, true);
                return;
            }
            SetReqTaskEnv(await LoadReqTaskDetails(reqTask, true));
            // taken before the start, see HiddenFollowersOf
            HiddenFollowers hiddenFollowers = await LoadHiddenFollowers(ActReqTask);
            ActReqTask.CurrentHandler = userConfig.User;
            List<int> actPossibleStates = ActStateMatrix.getAllowedTransitions(ActReqTask.StateId);
            if (actPossibleStates.Count == 1 && actPossibleStates[0] >= ActStateMatrix.LowestStartedState && actPossibleStates[0] < ActStateMatrix.LowestEndState)
            {
                ActReqTask.StateId = actPossibleStates[0];
                if (Phase == WorkflowPhases.approval)
                {
                    WfApproval? pendingApproval = ActReqTask.Approvals
                        .FirstOrDefault(approval => approval.StateId < ActStateMatrix.LowestEndState);
                    if (pendingApproval != null)
                    {
                        await SetApprovalEnv(pendingApproval, false);
                        List<int> nextApprovalState = ActStateMatrix.getAllowedTransitions(ActApproval.StateId);
                        if (nextApprovalState.Count == 1 && nextApprovalState[0] >= ActStateMatrix.LowestStartedState && nextApprovalState[0] < ActStateMatrix.LowestEndState)
                        {
                            ActApproval.StateId = nextApprovalState[0];
                            await UpdateActApproval();
                        }
                    }
                }
            }
            if (ActReqTask.Start == null && ActReqTask.StateId >= ActStateMatrix.LowestStartedState)
            {
                ActReqTask.Start = DateTime.UtcNow;
            }
            await UpdateActReqTaskState();
            // the visible request tasks of the bundle start with it; those the user cannot see follow in their state only
            await PromoteLaggingBundledRequestTasks(ActReqTask.StateId, ActReqTask.CurrentHandler, hiddenFollowers);
            await FollowHiddenBundleTasks(hiddenFollowers, ActReqTask, ActReqTask.StateId);
            await UpdateActTicketStateFromReqTasks();
            await RecordPlanner(ActReqTask);
            SetReqTaskMode(action);
        }

        public async Task ContinuePhase(WfReqTask reqTask)
        {
            await ViewReqTaskInPhase(reqTask);
            if (!ReadOnlyMode && ActReqTask.CurrentHandler != userConfig.User)
            {
                ActReqTask.CurrentHandler = userConfig.User;
                await UpdateActReqTaskState();
            }
            await RecordPlanner(ActReqTask);
        }

        /// <summary>
        /// Returns whether working on a request task makes the user its handler: not in the request phase, where the requester
        /// prepares the ticket before anyone handles it, not for the engine acting on its own behalf and not for read-only users.
        /// </summary>
        private bool WorkMakesUserHandler => Phase != WorkflowPhases.request && !SystemContext && !ReadOnlyMode;

        /// <summary>
        /// Makes the user the handler of a stored request task they work on without having started or continued it, e.g. in the
        /// card and list views, and saves the handler without triggering state actions, as the state does not change.
        /// </summary>
        /// <param name="reqTask">The request task worked on.</param>
        private async Task TakeOverReqTask(WfReqTask reqTask)
        {
            if (!WorkMakesUserHandler || reqTask.Id <= 0 || IsAssignedToCurrentUser(reqTask.CurrentHandler))
            {
                return;
            }
            reqTask.CurrentHandler = userConfig.User;
            if (dbAcc != null)
            {
                await dbAcc.UpdateReqTaskStateInDb(reqTask, false);
            }
            SyncActTicketFromReqTask(reqTask);
        }

        /// <summary>
        /// Opens a request task in the view of the current phase without starting work on it or taking it over,
        /// so that read-only users can see the phase dialog. No state is written.
        /// </summary>
        /// <param name="reqTask">The request task to open.</param>
        public async Task ViewReqTaskInPhase(WfReqTask reqTask)
        {
            await SelectReqTask(reqTask, contOption, true);
        }

        public async Task AssignReqTaskGroup(WfStatefulObject statefulObject)
        {
            ActReqTask.AssignedGroup = statefulObject.AssignedGroup;
            ActReqTask.RecentHandler = ActReqTask.CurrentHandler ?? userConfig.User;
            if (ActionHandler != null)
            {
                await UpdateActReqTaskState();
                await ActionHandler.DoOnAssignmentActions(statefulObject, WfObjectScopes.RequestTask, ActReqTask.AssignedGroup);
            }
            DisplayAssignReqTaskMode = false;
        }

        public async Task AssignReqTaskBack()
        {
            ActReqTask.AssignedGroup = ActReqTask.RecentHandler?.Dn;
            ActReqTask.RecentHandler = ActReqTask.CurrentHandler ?? userConfig.User;
            await UpdateActReqTaskState();
            if (ActionHandler != null)
            {
                await ActionHandler.DoOnAssignmentActions(ActReqTask, WfObjectScopes.RequestTask, ActReqTask.AssignedGroup);
            }
            DisplayAssignReqTaskMode = false;
        }

        /// <summary>
        /// Adds the active request task to the ticket.
        /// </summary>
        /// <param name="allowLockedApprovalUpdate">Allows the dedicated approval editor to add a task to a locked ticket.</param>
        public async Task AddReqTask(bool allowLockedApprovalUpdate = false)
        {
            if ((ActTicket.Locked && !allowLockedApprovalUpdate) || !CheckActTicketChangeable())
            {
                return;
            }

            if (ActReqTask.Approvals.Count == 0)
            {
                await AddApproval();
            }

            string complianceFingerprint = RequestTaskCompliance.Fingerprint(ActTicket);
            if (ActTicket.Id > 0) // ticket already created -> write directly to db
            {
                ActReqTask.TicketId = ActTicket.Id;
                if (dbAcc != null)
                {
                    long newTaskId = await dbAcc.AddReqTaskToDb(ActReqTask);
                    if (newTaskId <= 0)
                    {
                        return;
                    }

                    // The insert creates the task's elements and approvals in separate API calls.
                    // Reload the ticket so the task table uses the complete persisted task graph.
                    if (!await ReloadActTicket() || !ActTicket.Tasks.Any(task => task.Id == ActReqTask.Id))
                    {
                        ActTicket.Tasks.Add(ActReqTask);
                    }
                    await UpdateStoredComplianceResults(complianceFingerprint);
                    return;
                }
            }
            ActTicket.Tasks.Add(ActReqTask);
            await UpdateStoredComplianceResults(complianceFingerprint);
        }

        /// <summary>
        /// Persists the active request task and replaces it in the active ticket.
        /// </summary>
        /// <param name="allowLockedApprovalUpdate">Allows the explicitly permitted approval-phase field update on a locked task.</param>
        public async Task ChangeReqTask(bool allowLockedApprovalUpdate = false)
        {
            if ((ActReqTask.Locked && !allowLockedApprovalUpdate)
                || !CheckActTicketChangeable())
            {
                return;
            }

            string complianceFingerprint = RequestTaskCompliance.Fingerprint(ActTicket);
            if (ActReqTask.Id > 0 && dbAcc != null)
            {
                await dbAcc.UpdateReqTaskInDb(ActReqTask, allowLockedApprovalUpdate);
            }
            ActTicket.Tasks[ActTicket.Tasks.FindIndex(x => x.TaskNumber == ActReqTask.TaskNumber)] = ActReqTask;
            await TakeOverReqTask(ActReqTask);
            await UpdateStoredComplianceResults(complianceFingerprint);
        }

        public async Task ChangeOwner()
        {
            if (ActReqTask.Locked || !CheckActTicketChangeable())
            {
                return;
            }

            if (ActReqTask.Id > 0 && dbAcc != null)
            {
                await dbAcc.UpdateOwnersInDb(ActReqTask);
            }
            ActTicket.Tasks[ActTicket.Tasks.FindIndex(x => x.TaskNumber == ActReqTask.TaskNumber)] = ActReqTask;
            await TakeOverReqTask(ActReqTask);
        }

        /// <summary>
        /// Deletes the active request task from the ticket.
        /// </summary>
        public Task ConfDeleteReqTask()
        {
            return ConfDeleteReqTask(false);
        }

        /// <summary>
        /// Deletes the active request task from the ticket, optionally bypassing the locked-ticket guard
        /// for the dedicated approval editor.
        /// </summary>
        /// <param name="allowLockedApprovalUpdate">Allows the dedicated approval editor to delete a task from a locked ticket.</param>
        public async Task ConfDeleteReqTask(bool allowLockedApprovalUpdate)
        {
            if ((ActTicket.Locked && !allowLockedApprovalUpdate) || !CheckActTicketChangeable())
            {
                DisplayDeleteReqTaskMode = false;
                return;
            }

            string complianceFingerprint = RequestTaskCompliance.Fingerprint(ActTicket);
            if (ActReqTask.Id > 0 && dbAcc != null)
            {
                await dbAcc.DeleteReqTaskFromDb(ActReqTask);
            }

            ActTicket.Tasks.RemoveAll(x => x.Id == ActReqTask.Id);
            // todo: adapt TaskNumbers of following tasks?
            DisplayDeleteReqTaskMode = false;
            await UpdateStoredComplianceResults(complianceFingerprint);
        }

        /// <summary>
        /// Reloads the active ticket and returns the current version of one of its request tasks if that task can still
        /// be changed in the current phase. Guards the writes of the approval editor against a view that is out of date,
        /// e.g. because another user promoted the task after the view was loaded.
        /// </summary>
        /// <param name="reqTaskId">Id of the request task.</param>
        /// <param name="forDeletion">Also require that the task can be deleted, see <see cref="CanDeleteReqTaskInCurrentPhase"/>.</param>
        /// <returns>The reloaded task, or null if the ticket could not be reloaded or the task can no longer be changed.
        /// A ticket that is not stored (or without database access) cannot be reloaded; its tasks are checked as they are.</returns>
        public async Task<WfReqTask?> ReloadReqTaskChangeableInCurrentPhase(long reqTaskId, bool forDeletion)
        {
            TicketReloadResult reloadResult = await TryReloadActTicket();
            if (reloadResult == TicketReloadResult.ReadFailed)
            {
                return null;
            }
            WfReqTask? currentTask = reloadResult is TicketReloadResult.Refreshed or TicketReloadResult.NotReloadable
                ? ActTicket.Tasks.FirstOrDefault(task => task.Id == reqTaskId)
                : null;
            bool changeable = currentTask != null
                && (forDeletion ? CanDeleteReqTaskInCurrentPhase(currentTask) : CanActOnReqTaskInCurrentPhase(currentTask));
            if (!changeable)
            {
                DisplayMessageInUi(null, userConfig.GetText("save_request"), userConfig.GetText("E8022"), true);
                return null;
            }
            return currentTask;
        }

        /// <summary>
        /// Keeps the stored compliance results of the ticket's access tasks up to date after a change of the ticket's tasks:
        /// if the checked content changed and the ticket already has stored results, all access tasks are checked again,
        /// as a changed object or group task can affect other tasks, and the results that changed are stored.
        /// Tickets without stored results are checked when displayed.
        /// </summary>
        /// <param name="fingerprintBefore">The compliance fingerprint of the ticket before the change.</param>
        /// <remarks>
        /// Some editors change the elements of the ticket's tasks in place before saving, so the fingerprint before the change
        /// can already contain the change; therefore the content is also compared with the content of the last check.
        /// Without a last check there is nothing to compare with, so the tasks are checked again.
        /// If the check fails, the stored results are removed, so the tasks are checked when displayed.
        /// </remarks>
        private async Task UpdateStoredComplianceResults(string fingerprintBefore)
        {
            try
            {
                if (ActionHandler == null
                    || ActTicket.Id <= 0
                    || !ActTicket.Tasks.Any(task => RequestTaskCompliance.StoredResult(task) != null)
                    || (RequestTaskCompliance.Fingerprint(ActTicket) == fingerprintBefore
                        && ActionHandler.MatchesLastComplianceCheck(ActTicket) == true))
                {
                    return;
                }
                await ActionHandler.CheckRequestTaskCompliance(ActTicket, recheckAll: true, storeResults: true);
            }
            catch (Exception exception)
            {
                Log.WriteError("Policy Check", "Stored compliance results could not be updated.", exception);
            }
        }

        public async Task ConfAddCommentToReqTask(string commentText)
        {
            await AddCommentToReqTask(ActReqTask, commentText);
            DisplayReqTaskCommentMode = false;
        }

        /// <summary>
        /// Adds a comment of the current user to a request task and stores it.
        /// </summary>
        /// <param name="reqTask">Request task to comment.</param>
        /// <param name="commentText">Text of the comment.</param>
        private async Task AddCommentToReqTask(WfReqTask reqTask, string commentText)
        {
            WfComment comment = new()
            {
                Scope = WfObjectScopes.RequestTask.ToString(),
                CreationDate = DateTime.UtcNow,
                Creator = userConfig.User,
                CommentText = commentText
            };
            if (dbAcc != null)
            {
                long commentId = await dbAcc.AddCommentToDb(comment);
                if (commentId != 0)
                {
                    await dbAcc.AssignCommentToReqTaskInDb(reqTask.Id, commentId);
                }
            }
            reqTask.Comments.Add(new WfCommentDataHelper(comment) { });
        }

        public string GetRequestingOwner()
        {
            int? ownerId = ActReqTask.GetAddInfoIntValue(AdditionalInfoKeys.ReqOwner);
            if (ownerId != null)
            {
                return AllOwners.FirstOrDefault(x => x.Id == ownerId)?.Display() ?? "";
            }
            return "";
        }

        /// <summary>
        /// Writes a bookkeeping key into the additional info of a request task.
        /// </summary>
        /// <param name="reqTask">Request task to write to.</param>
        /// <param name="key">Additional info key.</param>
        /// <param name="newValue">Value to store under the key.</param>
        /// <param name="previousTicket">Already loaded stored ticket, passed on by callers that write to
        /// several tasks of the same ticket, see SetAddInfoInReqTasks.</param>
        public async Task SetAddInfoInReqTask(WfReqTask reqTask, string key, string newValue, WfTicket? previousTicket = null)
        {
            try
            {
                reqTask.SetAddInfo(key, newValue);
                if (dbAcc != null)
                {
                    await dbAcc.UpdateReqTaskAdditionalInfo(reqTask, previousTicket);
                }
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, userConfig.GetText("update_task"), "", true);
            }
        }

        /// <summary>
        /// Writes a bookkeeping key into the additional info of several request tasks.
        /// </summary>
        /// <param name="reqTasks">Request tasks to write to.</param>
        /// <param name="key">Additional info key.</param>
        /// <param name="newValue">Value to store under the key.</param>
        /// <remarks>
        /// Reads the stored ticket once per ticket instead of once per task, which matters for request
        /// tasks spread over many devices.
        /// </remarks>
        public async Task SetAddInfoInReqTasks(IEnumerable<WfReqTask> reqTasks, string key, string newValue)
        {
            foreach (IGrouping<long, WfReqTask> ticketTasks in reqTasks.GroupBy(reqTask => reqTask.TicketId))
            {
                WfTicket? storedTicket = dbAcc != null ? await dbAcc.LoadPreviousTicket(ticketTasks.Key) : null;
                foreach (WfReqTask reqTask in ticketTasks)
                {
                    await SetAddInfoInReqTask(reqTask, key, newValue, storedTicket);
                }
            }
        }

        public async Task RemoveAddInfoInReqTask(WfReqTask reqTask, string key)
        {
            try
            {
                reqTask.RemoveAddInfo(key);
                if (dbAcc != null)
                {
                    await dbAcc.UpdateReqTaskAdditionalInfo(reqTask);
                }
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, userConfig.GetText("update_task"), "", true);
            }
        }

        /// <summary>
        /// Runs the path analysis action on the active request task: writes the gateways found on the path to its device
        /// list, or displays them. Gateways of other managements than that of the request task and its hierarchy, and
        /// gateways ignored in workflows, are not written, see <see cref="WfRequestManagementScope"/>.
        /// </summary>
        /// <param name="extParams">The action parameters as json; empty for the defaults.</param>
        public async Task HandlePathAnalysisAction(string extParams = "")
        {
            try
            {
                PathAnalysisActionParams pathAnalysisParams = new();
                if (extParams != "")
                {
                    pathAnalysisParams = System.Text.Json.JsonSerializer.Deserialize<PathAnalysisActionParams>(extParams) ?? throw new JsonException("Extparams could not be parsed.");
                }

                switch (pathAnalysisParams.Option)
                {
                    case PathAnalysisOptions.WriteToDeviceList:
                        if (apiConnection != null)
                        {
                            List<Device> foundGateways = await RoutingBasedPathAnalyzer.GetAllDevices(ActReqTask.Elements, apiConnection);
                            List<Device> scopedGateways = await KeepDerivedGatewaysWithinRequestManagement(ActReqTask, foundGateways,
                                "found by the path analysis action");
                            ActReqTask.SetDeviceList(await DropIgnoredGateways(ActReqTask, scopedGateways));
                        }
                        break;
                    case PathAnalysisOptions.DisplayFoundDevices:
                        SetReqTaskPopUpOpt(ObjAction.displayPathAnalysis);
                        break;
                    default:
                        break;
                }
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, userConfig.GetText("path_analysis"), "", true);
            }
        }
    }
}
