using FWO.Basics;
using FWO.Data;
using FWO.Data.Workflow;
using FWO.Logging;

namespace FWO.Services.Workflow
{
    public partial class WfHandler
    {
        public bool DisplayTicketMode = false;
        public bool EditTicketMode = false;
        public bool AddTicketMode = false;
        public bool DisplayPromoteTicketMode = false;
        public bool DisplaySaveTicketMode = false;
        public bool DisplayTicketCommentMode = false;

        // Tickets

        public async Task<WfTicket?> ResolveTicket(long ticketId)
        {
            WfTicket? ticket = null;
            if (dbAcc != null)
            {
                ticket = await dbAcc.FetchTicket(ticketId, GetOwnerIdsForFiltering(), GetTicketFilter());
                if (ticket != null)
                {
                    SetTicketEnv(ticket);
                    return ticket;
                }
            }
            return null;
        }

        public async Task<string> HandleInjectedTicketId(WorkflowPhases phase, long ticketId)
        {
            WfTicket? ticket = await ResolveTicket(ticketId);
            if (ticket != null)
            {
                if (ticket.StateId < MasterStateMatrix.LowestEndState)
                {
                    await SelectTicket(ticket, ObjAction.edit, true);
                }
                else if (MasterStateMatrix.IsLastActivePhase)
                {
                    await SelectTicket(ticket, ObjAction.display, true);
                }
                else
                {
                    (WorkflowPhases newPhase, bool foundNewPhase) = await FindNewPhase(phase, ticket.StateId);
                    if (foundNewPhase)
                    {
                        return newPhase.ToString();
                    }
                }
            }
            return "";
        }

        public async Task<List<WfTicket>> GetOpenTickets(string taskType, int cutOffPeriod = 0, SchedulerInterval interval = SchedulerInterval.Days)
        {
            if (dbAcc != null)
            {
                DateTime localMidnight = userConfig.Today().ToDateTime(TimeOnly.MinValue);
                DateTime createdFrom = interval switch
                {
                    SchedulerInterval.Days => localMidnight.AddDays(-cutOffPeriod),
                    SchedulerInterval.Weeks => localMidnight.AddDays(-cutOffPeriod * GlobalConst.kDaysPerWeek),
                    SchedulerInterval.Months => localMidnight.AddMonths(-cutOffPeriod),
                    _ => throw new NotSupportedException("Time interval is not supported."),
                };
                return await dbAcc.GetTicketsByParameters(taskType, StateMatrix(taskType).LowestInputState, StateMatrix(taskType).LowestEndState,
                    FwoTime.ToInstant(createdFrom, userConfig.InstallationZone()).UtcDateTime, null, null);
            }
            return [];
        }

        public async Task SelectTicket(WfTicket ticket, ObjAction action, bool reload = false)
        {
            if (ReloadTasks && reload && dbAcc != null)
            {
                WfTicket? refreshedTicket = await ReloadTicket(ticket);
                if (refreshedTicket == null)
                {
                    return;
                }
                ticket = refreshedTicket;
            }
            SetTicketEnv(ticket);
            SetTicketOpt(action);
        }

        private async Task<WfTicket?> ReloadTicket(WfTicket ticket, Action? onReadFailure = null)
        {
            if (dbAcc == null)
            {
                return null;
            }

            WfTicket? refreshedTicket = await dbAcc.FetchTicket(ticket.Id, GetOwnerIdsForFiltering(), GetTicketFilter(), onReadFailure);
            if (refreshedTicket == null)
            {
                return null;
            }

            int ticketIndex = TicketList.FindIndex(existingTicket => existingTicket.Id == refreshedTicket.Id);
            if (ticketIndex >= 0)
            {
                TicketList[ticketIndex] = refreshedTicket;
            }
            return refreshedTicket;
        }

        /// <summary>The copy of a ticket whose reload failed; its displayed states may be outdated.</summary>
        private WfTicket? outdatedTicket;

        /// <summary>
        /// Whether the active ticket is the copy whose reload failed, as it could not be read or is no longer visible to
        /// the user: its displayed states may be outdated, so no state is changed on it. Bound to that copy, so another
        /// ticket or a reloaded copy becoming the active ticket, in whatever way, is not affected.
        /// </summary>
        public bool ActTicketOutdated => outdatedTicket != null && ReferenceEquals(outdatedTicket, ActTicket);

        /// <summary>Sets the active ticket, e.g. after it was selected or reloaded.</summary>
        /// <param name="ticket">The ticket.</param>
        public void SetTicketEnv(WfTicket ticket)
        {
            ActTicket = ticket;
            ResetImplTaskList();
            ActStateMatrix = MasterStateMatrix;
        }

        /// <summary>
        /// Reloads the active ticket after an action changed its tasks or metadata.
        /// </summary>
        /// <returns><see langword="true"/> when the ticket was refreshed successfully.</returns>
        public async Task<bool> ReloadActTicket()
        {
            return await TryReloadActTicket() == TicketReloadResult.Refreshed;
        }

        /// <summary>
        /// Reloads the active ticket after an action changed its tasks or metadata and tells why it was not refreshed. A
        /// ticket that could not be read or is no longer visible stays the active ticket, marked as outdated. A read error
        /// is reported to the user (by the db access), a ticket no longer visible is not.
        /// </summary>
        public async Task<TicketReloadResult> TryReloadActTicket()
        {
            if (ActTicket.Id <= 0 || dbAcc == null)
            {
                return TicketReloadResult.NotReloadable;
            }
            bool readFailed = false;
            try
            {
                WfTicket? refreshedTicket = await ReloadTicket(ActTicket, () => readFailed = true);
                if (refreshedTicket != null)
                {
                    SetTicketEnv(refreshedTicket);
                    return TicketReloadResult.Refreshed;
                }
            }
            catch (Exception exception)
            {
                readFailed = true;
                DisplayMessageInUi(exception, userConfig.GetText("fetch_requests"), "", true);
            }
            outdatedTicket = ActTicket;
            return readFailed ? TicketReloadResult.ReadFailed : TicketReloadResult.NotVisible;
        }

        public void SetTicketOpt(ObjAction action)
        {
            ResetTicketActions();
            DisplayTicketMode = action == ObjAction.display || action == ObjAction.edit || action == ObjAction.add;
            EditTicketMode = action == ObjAction.edit || action == ObjAction.add;
            AddTicketMode = action == ObjAction.add;
        }

        public void SetTicketPopUpOpt(ObjAction action)
        {
            DisplayPromoteTicketMode = action == ObjAction.displayPromote;
            DisplaySaveTicketMode = action == ObjAction.displaySaveTicket;
        }

        public void ResetTicketActions()
        {
            DisplayTicketMode = false;
            EditTicketMode = false;
            AddTicketMode = false;
            DisplayPromoteTicketMode = false;
            DisplaySaveTicketMode = false;
        }

        /// <summary>
        /// True if the last <see cref="SaveTicket"/> saved a new ticket that could not be read back: the returned id
        /// is valid, but <see cref="ActTicket"/> is the in-memory copy without the ids of its request tasks.
        /// </summary>
        public bool LastSaveReloadFailed { get; private set; }

        public async Task<long> SaveTicket(WfStatefulObject ticket)
        {
            LastSaveReloadFailed = false;
            try
            {
                return dbAcc == null || !CheckActTicketChangeable() ? 0 : await SaveTicketToDb(ticket);
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, userConfig.GetText("save_request"), "", true);
            }
            return 0;
        }

        private async Task<long> SaveTicketToDb(WfStatefulObject ticket)
        {
            // in the request phase all request tasks follow the saved ticket, see UpdateRequestTasksAndTicket
            if (Phase == WorkflowPhases.request && await RefusesTicketWithTasksBeyondCaller(ticket))
            {
                return 0;
            }
            string? promotionComment = TakeOptComment(ticket);
            using IDisposable stateChangeCommentScope = BeginStateChangeComment(promotionComment);
            int previousTicketStateId = ActTicket.StateId;
            int targetTicketStateId = ticket.StateId;
            ActTicket.StateId = targetTicketStateId;
            PrepareTicketData();
            bool requestTasksSynchronized = ShouldSynchronizeRequestTasks(previousTicketStateId);

            if (requestTasksSynchronized)
            {
                await SynchronizeRequestTasks(targetTicketStateId, promotionComment);
            }

            await PersistTicket();

            if (LastSaveReloadFailed)
            {
                // The ticket was saved, but its request tasks are unknown here and must not be processed again.
                ResetTicketActions();
                return ActTicket.Id;
            }

            if (!requestTasksSynchronized)
            {
                // The ticket and request task actions may have run in the middleware and moved the ticket, its request
                // tasks and approvals, or added approvals.
                await TakeOverStoredStatesOfActTicket();
                await UpdateRequestTasksAndTicket(promotionComment);
            }

            ResetTicketActions();
            return ActTicket.Id;
        }

        private bool ShouldSynchronizeRequestTasks(int previousTicketStateId)
        {
            return !AddTicketMode && Phase != WorkflowPhases.request && previousTicketStateId != ActTicket.StateId;
        }

        private async Task SynchronizeRequestTasks(int targetTicketStateId, string? approvalComment)
        {
            await UpdateRequestTasksFromTicket(targetTicketStateId: targetTicketStateId, approvalComment: approvalComment);
            ActTicket.StateId = targetTicketStateId;
        }

        private async Task PersistTicket()
        {
            if (AddTicketMode)
            {
                await AddNewTicket();
                return;
            }

            ActTicket = await dbAcc!.UpdateTicketInDb(ActTicket);
            // the ticket of a direct link may be saved before the ticket list is loaded; LoadTicketList keeps it then
            int ticketIndex = TicketList.FindIndex(x => x.Id == ActTicket.Id);
            if (ticketIndex >= 0)
            {
                TicketList[ticketIndex] = ActTicket;
            }
        }

        private async Task AddNewTicket()
        {
            ActTicket.CreationDate = DateTime.UtcNow;
            UiUser requester = ActTicket.Requester ?? userConfig.User;
            if (requester.DbId <= 0 && userConfig.User.DbId > 0)
            {
                requester = userConfig.User;
            }

            ActTicket.Requester = requester;
            WfTicketCreationResult creation = await dbAcc!.AddTicketToDb(ActTicket);
            ActTicket = creation.Ticket;
            if (creation.ReloadFailed)
            {
                LastSaveReloadFailed = true;
                return;
            }
            TicketList.Add(ActTicket);
        }

        /// <summary>
        /// Takes over the stored workflow state of the active ticket: the state of the ticket and of its request tasks, and the
        /// approvals and implementation tasks of these request tasks, including those added in the meantime.
        /// </summary>
        /// <remarks>
        /// State actions executed in the middleware work on their own copy of the ticket. Without this the following
        /// synchronization of the request tasks would start from outdated states, move objects back that the actions have moved
        /// on, and miss approvals the actions have added. Request tasks that are not stored are left as they are.
        /// </remarks>
        private async Task TakeOverStoredStatesOfActTicket()
        {
            if (dbAcc == null || ActTicket.Id <= 0)
            {
                return;
            }
            WfTicket? storedTicket = await dbAcc.LoadPreviousTicket(ActTicket.Id);
            if (storedTicket == null)
            {
                Log.WriteWarning("Workflow State", $"Ticket {ActTicket.Id} could not be read again; its request tasks follow the states known before the state actions.");
                return;
            }

            TakeOverStoredState(ActTicket, storedTicket);
            ActTicket.CompletionDate = storedTicket.CompletionDate;
            foreach (WfReqTask reqTask in ActTicket.Tasks)
            {
                WfReqTask? storedTask = storedTicket.Tasks.FirstOrDefault(task => task.Id == reqTask.Id);
                if (storedTask != null)
                {
                    TakeOverStoredState(reqTask, storedTask);
                    reqTask.Start = storedTask.Start;
                    reqTask.Stop = storedTask.Stop;
                    reqTask.Approvals = [.. storedTask.Approvals];
                    reqTask.ImplementationTasks = [.. storedTask.ImplementationTasks];
                }
            }
            ResetImplTaskList();
        }

        private static void TakeOverStoredState(WfStatefulObject statefulObject, WfStatefulObject storedObject)
        {
            statefulObject.StateId = storedObject.StateId;
            statefulObject.ResetStateChanged();
            statefulObject.CurrentHandler = storedObject.CurrentHandler;
            statefulObject.RecentHandler = storedObject.RecentHandler;
            statefulObject.AssignedGroup = storedObject.AssignedGroup;
        }

        private async Task UpdateRequestTasksAndTicket(string? approvalComment)
        {
            bool requestTaskActionsChangedState = await UpdateRequestTasksFromTicket(approvalComment: approvalComment);
            if (requestTaskActionsChangedState && Phase != WorkflowPhases.request)
            {
                await UpdateActTicketStateFromReqTasks();
            }
        }

        private bool CanViewTicket(WfTicket ticket, HashSet<int> exclusiveVisibilityGroupIds)
        {
            return CanViewStatefulObject(ticket, MasterStateMatrix, "ticket", ticket.Id.ToString(), exclusiveVisibilityGroupIds);
        }

        private bool CanViewReqTask(WfReqTask reqTask, HashSet<int> exclusiveVisibilityGroupIds)
        {
            StateMatrix stateMatrix = StateMatrix(reqTask.TaskType);
            return CanViewStatefulObject(reqTask, stateMatrix, "request-task", $"{reqTask.TaskType}/{reqTask.Id}", exclusiveVisibilityGroupIds);
        }

        private bool CanViewImplTask(WfImplTask implTask, HashSet<int> exclusiveVisibilityGroupIds)
        {
            StateMatrix stateMatrix = StateMatrix(implTask.TaskType);
            return CanViewStatefulObject(implTask, stateMatrix, "impl-task", $"{implTask.TaskType}/{implTask.Id}", exclusiveVisibilityGroupIds);
        }

        private bool CanViewApproval(WfApproval approval, StateMatrix reqTaskMatrix, HashSet<int> exclusiveVisibilityGroupIds)
        {
            if (!userConfig.ReqVisibilityBased)
            {
                return true;
            }

            bool visible = WorkflowVisibilityHelper.CanAccessStatefulObject(approval, reqTaskMatrix, userConfig.User.WorkflowVisibilityGroupIds,
                exclusiveVisibilityGroupIds) || IsExplicitlyAssigned(approval);
            LogVisibilityDecision("approval", approval.StateId, approval.Id.ToString(), reqTaskMatrix, visible, exclusiveVisibilityGroupIds);
            return visible;
        }

        private bool CanViewStatefulObject(WfStatefulObject statefulObject, StateMatrix stateMatrix, string objectType, string objectId,
            HashSet<int> exclusiveVisibilityGroupIds)
        {
            if (!userConfig.ReqVisibilityBased)
            {
                return true;
            }

            bool visible = WorkflowVisibilityHelper.CanAccessStatefulObject(statefulObject, stateMatrix, userConfig.User.WorkflowVisibilityGroupIds,
                exclusiveVisibilityGroupIds) || IsExplicitlyAssigned(statefulObject);
            LogVisibilityDecision(objectType, statefulObject.StateId, objectId, stateMatrix, visible, exclusiveVisibilityGroupIds);
            return visible;
        }

        private bool IsExplicitlyAssigned(WfStatefulObject statefulObject)
        {
            return IsAssignedToCurrentUser(statefulObject.CurrentHandler) || IsAssignedToCurrentUserGroup(statefulObject.AssignedGroup)
                || (statefulObject is WfApproval approval && IsExplicitApprovalAssignment(approval));
        }

        private bool IsExplicitApprovalAssignment(WfApproval approval)
        {
            return IsAssignedToCurrentUserDn(approval.ApproverDn) || IsAssignedToCurrentUserGroup(approval.ApproverGroup);
        }

        private bool IsAssignedToCurrentUser(UiUser? handler)
        {
            return handler != null && (handler.DbId == userConfig.User.DbId || DistName.DnEquals(handler.Dn, userConfig.User.Dn));
        }

        private bool IsAssignedToCurrentUserDn(string? dn)
        {
            return DistName.DnEquals(dn, userConfig.User.Dn);
        }

        private bool IsAssignedToCurrentUserGroup(string? groupDn)
        {
            return !string.IsNullOrWhiteSpace(groupDn)
                && (DistName.DnEquals(groupDn, userConfig.User.Dn)
                    || userConfig.User.Groups.Any(group => DistName.DnEquals(group, groupDn)));
        }

        /// <summary>
        /// Narrows an already loaded ticket to what the user of this handler may see under the workflow visibility groups,
        /// with the same rule as the ticket list of the UI: request tasks, approvals and implementation tasks in states
        /// the user's groups do not cover are removed. Does nothing unless the workflow is visibility based.
        /// Needs the state matrices, see <see cref="InitStateMatrices"/>.
        /// </summary>
        /// <param name="ticket">Fully loaded ticket; its task lists are narrowed in place.</param>
        /// <returns>False if the user may not see the ticket at all.</returns>
        public bool RestrictToVisibleParts(WfTicket ticket)
        {
            return ApplyVisibilityRestrictions(ticket);
        }

        private bool ApplyVisibilityRestrictions(WfTicket ticket)
        {
            if (!userConfig.ReqVisibilityBased)
            {
                return true;
            }

            HashSet<int> exclusiveVisibilityGroupIds = GetWorkflowExclusiveVisibilityGroupIds();
            bool ticketVisible = CanViewTicket(ticket, exclusiveVisibilityGroupIds);
            bool hadRequestTasks = ticket.Tasks.Count > 0;
            List<WfReqTask> visibleReqTasks = [];

            foreach (WfReqTask reqTask in ticket.Tasks)
            {
                StateMatrix reqTaskMatrix = StateMatrix(reqTask.TaskType);
                reqTask.ImplementationTasks = [.. reqTask.ImplementationTasks.Where(implTask => CanViewImplTask(implTask, exclusiveVisibilityGroupIds))];
                reqTask.Approvals = [.. reqTask.Approvals.Where(approval => CanViewApproval(approval, reqTaskMatrix, exclusiveVisibilityGroupIds))];

                bool taskVisible = CanViewReqTask(reqTask, exclusiveVisibilityGroupIds) || reqTask.ImplementationTasks.Count > 0 || reqTask.Approvals.Count > 0;
                if (!taskVisible)
                {
                    continue;
                }

                visibleReqTasks.Add(reqTask);
            }

            ticket.Tasks = visibleReqTasks;
            if (hadRequestTasks && ticket.Tasks.Count == 0)
            {
                Log.WriteDebug("Workflow visibility",
                    $"Denied ticket {ticket.Id} in state {ticket.StateId} because no visible request tasks remain. " +
                    $"user groups: [{string.Join(", ", userConfig.User.WorkflowVisibilityGroupIds)}], exclusive groups: [{string.Join(", ", exclusiveVisibilityGroupIds)}]");
                return false;
            }

            return ticketVisible || ticket.Tasks.Count > 0;
        }

        /// <summary>
        /// Decides whether one of the request tasks of a ticket, or one of their implementation tasks or approvals,
        /// stands in a state the given visibility groups grant access to. This is the rule the ticket list applies to a
        /// ticket with request tasks, evaluated without narrowing the ticket.
        /// </summary>
        /// <param name="ticket">Fully loaded ticket.</param>
        /// <param name="userVisibilityGroupIds">Workflow visibility groups of the user to check.</param>
        /// <returns>True when at least one request task of the ticket is visible to the user.</returns>
        public bool IsAnyTaskOfTicketVisible(WfTicket ticket, IReadOnlyCollection<int> userVisibilityGroupIds)
        {
            HashSet<int> exclusiveVisibilityGroupIds = GetWorkflowExclusiveVisibilityGroupIds();
            return ticket.Tasks.Any(reqTask => IsTaskVisible(reqTask, userVisibilityGroupIds, exclusiveVisibilityGroupIds));
        }

        private bool IsTaskVisible(WfReqTask reqTask, IReadOnlyCollection<int> userVisibilityGroupIds, HashSet<int> exclusiveVisibilityGroupIds)
        {
            if (!stateMatrixDict.Matrices.TryGetValue(reqTask.TaskType, out StateMatrix? reqTaskMatrix))
            {
                return false;
            }

            bool reqTaskVisible = reqTaskMatrix.CanAccessState(reqTask.StateId, userVisibilityGroupIds, exclusiveVisibilityGroupIds);
            bool implTaskVisible = reqTask.ImplementationTasks.Any(implTask =>
                stateMatrixDict.Matrices.TryGetValue(implTask.TaskType, out StateMatrix? implTaskMatrix)
                && implTaskMatrix.CanAccessState(implTask.StateId, userVisibilityGroupIds, exclusiveVisibilityGroupIds));
            bool approvalVisible = reqTask.Approvals.Any(approval =>
                reqTaskMatrix.CanAccessState(approval.StateId, userVisibilityGroupIds, exclusiveVisibilityGroupIds));
            return reqTaskVisible || implTaskVisible || approvalVisible;
        }

        /// <summary>
        /// Gets the apps tickets are filtered by in owner based mode: the apps the handler was initialized with, so that
        /// deep links and reloads apply the same scope as the ticket list. Only callers that do not scope the handler to
        /// the apps of the user (modelling, monitoring, middleware) resolve tickets against all apps.
        /// </summary>
        private List<int>? GetOwnerIdsForFiltering()
        {
            if (!userConfig.ReqOwnerBased)
            {
                return null;
            }
            return scopedOwnerIds ?? AllOwners.ConvertAll(owner => owner.Id);
        }

        private Func<WfTicket, bool>? GetVisibilityTicketFilter()
        {
            return userConfig.ReqVisibilityBased && !SystemContext ? ApplyVisibilityRestrictions : null;
        }

        private void LogVisibilityDecision(string objectType, int stateId, string objectId, StateMatrix stateMatrix, bool visible,
            HashSet<int> exclusiveVisibilityGroupIds)
        {
            if (visible)
            {
                return;
            }

            List<int> requiredGroupIds = stateMatrix.GetVisibilityGroupIds(stateId);
            Log.WriteDebug("Workflow visibility",
                $"Denied {objectType} {objectId} in state {stateId}. Required groups: [{string.Join(", ", requiredGroupIds)}], " +
                $"user groups: [{string.Join(", ", userConfig.User.WorkflowVisibilityGroupIds)}], exclusive groups: [{string.Join(", ", exclusiveVisibilityGroupIds)}]");
        }

        public async Task ConfAddCommentToTicket(string commentText)
        {
            WfComment comment = new()
            {
                Scope = WfObjectScopes.Ticket.ToString(),
                CreationDate = DateTime.UtcNow,
                Creator = userConfig.User,
                CommentText = commentText
            };
            if (dbAcc != null)
            {
                long commentId = await dbAcc.AddCommentToDb(comment);
                if (commentId != 0)
                {
                    await dbAcc.AssignCommentToTicketInDb(ActTicket.Id, commentId);
                }
            }
            ActTicket.Comments.Add(new WfCommentDataHelper(comment) { });
        }

        private async Task<(WorkflowPhases, bool)> FindNewPhase(WorkflowPhases phase, int stateId)
        {
            bool foundNewPhase = false;
            if (apiConnection != null)
            {
                GlobalStateMatrix glbStateMatrix = GlobalStateMatrix.Create();
                await glbStateMatrix.Init(apiConnection, WfTaskType.master);
                bool cont = true;
                while (cont)
                {
                    bool newPhase = MasterStateMatrix.getNextActivePhase(ref phase);
                    if (newPhase)
                    {
                        foundNewPhase = true;
                    }
                    cont = stateId >= glbStateMatrix.GlobalMatrix[phase].LowestEndState && newPhase;
                }
            }
            return (phase, foundNewPhase);
        }

        private void PrepareTicketData()
        {
            if (ActTicket.Sanitize())
            {
                DisplayMessageInUi(null, userConfig.GetText("save_request"), userConfig.GetText("U0001"), true);
            }
            // For an existing ticket, request-task promotion is handled by
            // UpdateRequestTasksFromTicket(), which must compare and persist
            // the actual task state. Do not overwrite that baseline here.
            if (AddTicketMode)
            {
                foreach (WfReqTask reqTask in ActTicket.Tasks)
                {
                    if (reqTask.StateId < ActTicket.StateId)
                    {
                        reqTask.StateId = ActTicket.StateId;
                    }
                }
            }

            if (ActTicket.Deadline == null)
            {
                int? tickDeadline = PrioList.FirstOrDefault(x => x.NumPrio == ActTicket.Priority)?.TicketDeadline;
                ActTicket.DeadlineDate = tickDeadline != null && tickDeadline > 0 ? userConfig.Today().AddDays((int)tickDeadline) : null;
            }
        }
    }
}
