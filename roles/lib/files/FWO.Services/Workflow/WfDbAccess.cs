using FWO.Data;
using FWO.Data.Workflow;
using FWO.Data.Modelling;
using FWO.Config.Api;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Logging;

namespace FWO.Services.Workflow
{
    public partial class WfDbAccess(Action<Exception?, string, string, bool> DisplayMessageInUi, UserConfig UserConfig, ApiConnection ApiConnection, ActionHandler ActionHandler, bool AsAdmin, WorkflowPhases WorkflowPhase, bool IsUiContext = true)
    {
        /// <summary>
        /// Database id of the user whose change history entries this instance writes, null for automated changes.
        /// </summary>
        /// <remarks>
        /// Only used outside the UI context. There the api connection runs with the middleware-server role,
        /// which has no changer_id insert preset, so the id has to be supplied by the entry point that knows
        /// the authenticated caller. It is a property rather than a constructor parameter to keep the
        /// constructor at the parameter limit of the coding guidelines.
        /// </remarks>
        public int? ChangerId { get; set; }

        /// <summary>
        /// Fetches the tickets in the state range of the phase, filtered by the owners of the user if the workflow is owner based.
        /// </summary>
        /// <param name="stateMatrix">The master state matrix of the phase.</param>
        /// <param name="ownerIds">The owners of the user, used if the workflow is owner based.</param>
        /// <param name="allStates">True to load tickets of all states.</param>
        /// <param name="fullTickets">True to load the full ticket details.</param>
        /// <param name="ticketFilter">Returns whether the ticket may be shown.</param>
        /// <param name="ownerTicketIds">
        /// The tickets registered for <paramref name="ownerIds"/>, if the caller has just loaded them; null to load them here.
        /// </param>
        public async Task<List<WfTicket>> FetchTickets(StateMatrix stateMatrix, List<int>? ownerIds = null, bool allStates = false, bool fullTickets = false,
            Func<WfTicket, bool>? ticketFilter = null, List<long>? ownerTicketIds = null)
        {
            List<WfTicket> tickets;
            try
            {
                // all states have no upper bound, as the state ids can be chosen freely
                object stateRange = allStates
                    ? new { _gte = 0 }
                    : new { _gte = stateMatrix.LowestInputState, _lt = stateMatrix.LowestEndState };
                string ticketQuery;
                if (fullTickets)
                {
                    if (stateMatrix.VisibilityMode == PhaseVisibilityMode.TicketState)
                    {
                        ticketQuery = RequestQueries.getFullTicketsByTicketState;
                    }
                    else
                    {
                        ticketQuery = RequestQueries.getFullTickets;
                    }
                }
                else if (stateMatrix.VisibilityMode == PhaseVisibilityMode.TicketState)
                {
                    ticketQuery = HasTicketHandlerDisplayEnabled()
                        ? RequestQueries.getTicketsWithHandlersByTicketState
                        : RequestQueries.getTicketsByTicketState;
                }
                else
                {
                    ticketQuery = HasTicketHandlerDisplayEnabled()
                        ? RequestQueries.getTicketsWithHandlers
                        : RequestQueries.getTickets;
                }

                tickets = await ApiConnection.SendQueryAsync<List<WfTicket>>(
                    ticketQuery,
                    new { stateRange });
                if (UserConfig.ReqOwnerBased && !AsAdmin)
                {
                    tickets = await FilterWrongOwnersOut(tickets, ownerIds, ownerTicketIds);
                }
                tickets = ApplyTicketFilter(tickets, ticketFilter);
                FinalizeTickets(tickets, fullTickets);
            }
            catch (Exception exception)
            {
                // nothing is shown rather than the tickets before the owner or ticket filter, which the user may not see
                tickets = [];
                DisplayMessageInUi(exception, UserConfig.GetText("fetch_requests"), "", true);
            }
            return tickets;
        }

        private bool HasTicketHandlerDisplayEnabled()
        {
            return IsUiContext
                && TicketFieldVisibilityConfig.Parse(UserConfig.ReqTicketFieldVisibility).HandlerDisplayMode
                    != TicketHandlerDisplayMode.None;
        }

        /// <summary>
        /// Fetches a ticket for display: null if it can not be read, is not visible to the owners of the user or is
        /// rejected by the ticket filter.
        /// </summary>
        /// <param name="ticketId">The id of the ticket.</param>
        /// <param name="ownerIds">The owners of the user, used if the workflow is owner based.</param>
        /// <param name="ticketFilter">Returns whether the ticket may be shown, e.g. to its responsible users only.</param>
        /// <param name="onReadFailure">Called if the ticket can not be read, to tell this from a ticket that is filtered out.</param>
        public async Task<WfTicket?> FetchTicket(long ticketId, List<int>? ownerIds = null, Func<WfTicket, bool>? ticketFilter = null,
            Action? onReadFailure = null)
        {
            WfTicket? ticket;
            try
            {
                ticket = await GetTicket(ticketId);
                // a failed query is reported by GetTicket, which then returns an empty ticket that must not be shown
                if (ticket?.Id != ticketId)
                {
                    onReadFailure?.Invoke();
                    return null;
                }
                if (UserConfig.ReqOwnerBased && !AsAdmin)
                {
                    ticket = (await FilterWrongOwnersOut([ticket], ownerIds)).FirstOrDefault();
                }
                if (ticket != null && ticketFilter != null && !ticketFilter(ticket))
                {
                    ticket = null;
                }
            }
            catch (Exception exception)
            {
                ticket = null;
                onReadFailure?.Invoke();
                DisplayMessageInUi(exception, UserConfig.GetText("fetch_requests"), "", true);
            }
            return ticket;
        }

        private async Task<List<WfTicket>> FilterWrongOwnersOut(List<WfTicket> ticketsIn, List<int>? ownerIds, List<long>? ownerTicketIds = null)
        {
            if (ownerIds == null || ownerIds.Count == 0)
            {
                return [];
            }
            List<long> registeredTickets = ownerTicketIds
                ?? (await ApiConnection.SendQueryAsync<List<TicketId>>(RequestQueries.getOwnerTicketIds, new { ownerIds })).ConvertAll(t => t.Id);
            bool requestingOwnerMayEdit = WorkflowPhase == WorkflowPhases.request;
            foreach (var ticket in ticketsIn.Where(ti => !ti.IsEditableForOwner(registeredTickets, ownerIds, UserConfig.UserId, requestingOwnerMayEdit)))
            {
                ticket.Editable = false;
            }
            return [.. ticketsIn.Where(ti => ti.IsVisibleForOwner(registeredTickets, ownerIds, UserConfig.UserId))];
        }

        public async Task<WfTicket> GetTicket(long id)
        {
            WfTicket ticket = new();
            try
            {
                var Variables = new { id };
                ticket = await ApiConnection.SendQueryAsync<WfTicket>(RequestQueries.getTicketById, Variables);
                ticket.UpdateCidrsInTaskElements();
                ticket.ResetStateChangeTracking();
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, UserConfig.GetText("fetch_requests"), "", true);
            }
            return ticket;
        }

        /// <summary>
        /// Loads tickets filtered by task type, state range and creation window.
        /// </summary>
        /// <param name="taskType">Workflow task type to query.</param>
        /// <param name="startState">Lower state bound.</param>
        /// <param name="endState">Upper state bound.</param>
        /// <param name="createdFrom">Inclusive lower creation timestamp bound.</param>
        /// <param name="createdUntil">Inclusive upper creation timestamp bound.</param>
        /// <param name="ticketFilter">Optional in-memory filter applied after loading.</param>
        /// <returns>Matching tickets.</returns>
        public async Task<List<WfTicket>> GetTicketsByParameters(string taskType, int startState, int endState, DateTime? createdFrom, DateTime? createdUntil,
            Func<WfTicket, bool>? ticketFilter = null)
        {
            List<WfTicket> tickets;
            try
            {
                var Variables = new
                {
                    createdFrom,
                    createdUntil,
                    taskType,
                    fromState = startState,
                    toState = endState
                };
                tickets = await ApiConnection.SendQueryAsync<List<WfTicket>>(RequestQueries.getTicketsByParameters, Variables);
                tickets = ApplyTicketFilter(tickets, ticketFilter);
            }
            catch (Exception exception)
            {
                // nothing is shown rather than the tickets before the ticket filter, which the user may not see
                tickets = [];
                DisplayMessageInUi(exception, UserConfig.GetText("fetch_requests"), "", true);
            }
            return tickets;
        }

        private static List<WfTicket> ApplyTicketFilter(List<WfTicket> tickets, Func<WfTicket, bool>? ticketFilter)
        {
            if (ticketFilter == null)
            {
                return tickets;
            }

            List<WfTicket> filteredTickets = [];
            foreach (WfTicket ticket in tickets)
            {
                if (ticketFilter(ticket))
                {
                    filteredTickets.Add(ticket);
                }
            }
            return filteredTickets;
        }

        private static void FinalizeTickets(List<WfTicket> tickets, bool fullTickets)
        {
            foreach (WfTicket ticket in tickets)
            {
                if (fullTickets)
                {
                    ticket.UpdateCidrsInTaskElements();
                }
                ticket.ResetStateChangeTracking();
            }
        }
        // Approvals

        public async Task<long> AddApprovalToDb(WfApproval approval, long ticketId, UiUser? requester)
        {
            long returnId = 0;
            try
            {
                var Variables = new
                {
                    taskId = approval.TaskId,
                    state = approval.StateId,
                    approverGroup = approval.ApproverGroup,
                    tenant = approval.TenantId,
                    deadline = approval.DeadlineDate,
                    initialApproval = approval.InitialApproval
                };
                ReturnId[]? returnIds = (await ApiConnection.SendQueryAsync<ReturnIdWrapper>(RequestQueries.newApproval, Variables)).ReturnIds;
                if (returnIds == null)
                {
                    DisplayMessageInUi(null, UserConfig.GetText("add_approval"), UserConfig.GetText("E8009"), true);
                }
                else
                {
                    int newStateId = approval.StateId;
                    returnId = returnIds[0].NewIdLong;
                    approval.Id = returnId;
                    await LogWorkflowChange(new(ticketId, ModellingTypes.ChangeType.Insert, ChangeHistoryObjectType.Approval, approval.Id),
                        "Added workflow approval", null, ApprovalHistorySnapshot(approval), requester, false);
                    approval.MarkCreatedStateChanged(newStateId);
                    await ActionHandler.DoStateChangeActions(approval, WfObjectScopes.Approval);
                }
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, UserConfig.GetText("add_approval"), "", true);
            }
            return returnId;
        }

        public async Task UpdateApprovalInDb(WfApproval approval, long ticketId, UiUser? requester, bool triggerActions = true, WfTicket? previousTicket = null)
        {
            WfTicket? storedTicket = previousTicket ?? await LoadPreviousTicket(ticketId);
            WfApproval? previousApproval = storedTicket?.Tasks
                .SelectMany(task => task.Approvals)
                .FirstOrDefault(item => item.Id == approval.Id);
            try
            {
                var Variables = new
                {
                    id = approval.Id,
                    state = approval.StateId,
                    approvalDate = approval.ApprovalDate,
                    approver = approval.ApproverDn,  // todo: Dn or uiuser??
                    assignedGroup = approval.AssignedGroup
                };
                long udId = (await ApiConnection.SendQueryAsync<ReturnId>(RequestQueries.updateApproval, Variables)).UpdatedIdLong;
                if (udId != approval.Id)
                {
                    DisplayMessageInUi(null, UserConfig.GetText("save_approval"), UserConfig.GetText("E8004"), true);
                }
                else
                {
                    if (previousApproval != null)
                    {
                        await LogWorkflowChange(new(ticketId, ModellingTypes.ChangeType.Update, ChangeHistoryObjectType.Approval, approval.Id),
                            "Updated workflow approval", ApprovalHistorySnapshot(previousApproval), ApprovalHistorySnapshot(approval), requester, false);
                    }
                    if (triggerActions)
                    {
                        await ActionHandler.DoStateChangeActions(approval, WfObjectScopes.Approval);
                    }
                }
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, UserConfig.GetText("save_approval"), "", true);
            }
        }


        private static Dictionary<string, object?> BuildElementBaseVariables(WfElementBase element, Cidr? cidr, Cidr? cidrEnd)
        {
            bool hasServiceReference = HasId(element.ServiceId) || HasId(element.FlowServiceObjectId) || HasId(element.FlowServiceGroupId);
            return new Dictionary<string, object?>
            {
                ["ip"] = cidr != null && cidr.Valid ? cidr.CidrString : null,
                ["ipEnd"] = cidrEnd != null && cidrEnd.Valid ? cidrEnd.CidrString : null,
                ["port"] = hasServiceReference && !HasValidPort(element.Port) ? null : element.Port,
                ["portEnd"] = hasServiceReference && !HasValidPort(element.PortEnd) ? null : element.PortEnd,
                ["proto"] = hasServiceReference && !HasId(element.ProtoId) ? null : element.ProtoId,
                ["networkObjId"] = element.NetworkId,
                ["serviceId"] = element.ServiceId,
                ["field"] = element.Field,
                ["userId"] = element.UserId,
                ["originalNatId"] = element.OriginalNatId,
                ["ruleUid"] = element.RuleUid,
                ["groupName"] = element.GroupName,
                ["name"] = element.Name,
                ["startTime"] = element.StartTime?.ToUniversalTime(),
                ["endTime"] = element.EndTime?.ToUniversalTime(),
                ["timeObjId"] = element.TimeObjId,
                ["objectTaskId"] = element.ObjectTaskId
            };
        }

        private static bool HasId(long? id)
        {
            return id.HasValue && id.Value != 0;
        }

        private static bool HasId(int? id)
        {
            return id.HasValue && id.Value != 0;
        }

        private static bool HasValidPort(int? port)
        {
            return port.HasValue && port.Value > 0;
        }


        // Comments

        public async Task<long> AddCommentToDb(WfComment comment)
        {
            long returnId = 0;
            try
            {
                var Variables = new
                {
                    refId = comment.RefId,
                    scope = comment.Scope,
                    creationDate = comment.CreationDate,
                    creator = comment.Creator.DbId,
                    text = comment.CommentText
                };
                ReturnId[]? returnIds = (await ApiConnection.SendQueryAsync<ReturnIdWrapper>(RequestQueries.newComment, Variables)).ReturnIds;
                if (returnIds == null)
                {
                    DisplayMessageInUi(null, UserConfig.GetText("add_comment"), UserConfig.GetText("E8012"), true);
                }
                else
                {
                    returnId = returnIds[0].NewIdLong;
                }
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, UserConfig.GetText("add_comment"), "", true);
            }
            return returnId;
        }

        public async Task AssignCommentToTicketInDb(long ticketId, long commentId)
        {
            await AssignCommentToDb(RequestQueries.addCommentToTicket, new { ticketId, commentId });
        }

        public async Task AssignCommentToReqTaskInDb(long taskId, long commentId)
        {
            await AssignCommentToDb(RequestQueries.addCommentToReqTask, new { taskId, commentId });
        }

        public async Task AssignCommentToImplTaskInDb(long taskId, long commentId)
        {
            await AssignCommentToDb(RequestQueries.addCommentToImplTask, new { taskId, commentId });
        }

        public async Task AssignCommentToApprovalInDb(long approvalId, long commentId)
        {
            await AssignCommentToDb(RequestQueries.addCommentToApproval, new { approvalId, commentId });
        }

        private async Task AssignCommentToDb(string query, object variables)
        {
            try
            {
                ReturnId[]? returnIds = (await ApiConnection.SendQueryAsync<ReturnIdWrapper>(query, variables)).ReturnIds;
                if (returnIds == null)
                {
                    DisplayMessageInUi(null, UserConfig.GetText("add_comment"), UserConfig.GetText("E8012"), true);
                }
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, UserConfig.GetText("add_comment"), "", true);
            }
        }


        // Owners

        public async Task UpdateOwnersInDb(WfReqTask reqtask)
        {
            try
            {
                foreach (var owner in reqtask.RemovedOwners)
                {
                    await RemoveOwnerInDb(reqtask.Id, owner.Id);
                    FwoOwnerDataHelper? oldOwner = reqtask.Owners.FirstOrDefault(x => x.Owner.Id == owner.Id);
                    if (oldOwner != null)
                    {
                        reqtask.Owners.Remove(oldOwner);
                    }
                }
                reqtask.RemovedOwners = [];

                foreach (var owner in reqtask.NewOwners)
                {
                    await AssignOwnerInDb(reqtask.Id, owner.Id);
                    reqtask.Owners.Add(new() { Owner = owner });
                    await ActionHandler.DoOwnerChangeActions(reqtask, owner, reqtask.TicketId);
                }
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, UserConfig.GetText("save_element"), "", true);
            }
        }

        private async Task AssignOwnerInDb(long reqTaskId, long ownerId)
        {
            try
            {
                var Variables = new { reqTaskId, ownerId };
                ReturnId[]? returnIds = (await ApiConnection.SendQueryAsync<ReturnIdWrapper>(RequestQueries.addOwnerToReqTask, Variables)).ReturnIds;
                if (returnIds == null)
                {
                    DisplayMessageInUi(null, UserConfig.GetText("assign_owner"), UserConfig.GetText("E8015"), true);
                }
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, UserConfig.GetText("assign_owner"), "", true);
            }
        }

        private async Task RemoveOwnerInDb(long reqTaskId, long ownerId)
        {
            try
            {
                var Variables = new { reqTaskId, ownerId };
                if ((await ApiConnection.SendQueryAsync<ReturnId>(RequestQueries.removeOwnerFromReqTask, Variables)).AffectedRows == 0)
                {
                    DisplayMessageInUi(null, UserConfig.GetText("assign_owner"), UserConfig.GetText("E8016"), true);
                }
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, UserConfig.GetText("assign_owner"), "", true);
            }
        }


        // State changes

        private const string kWorkflowStateLogTitle = "Workflow State";

        /// <summary>
        /// Text key of the message shown when a ticket state change is refused, because the ticket was changed in the meantime.
        /// </summary>
        public const string kTicketChangedConcurrentlyTextKey = "E8019";

        /// <summary>
        /// Persists the state of a ticket together with its completion date, deadline and priority, and runs its state
        /// change actions.
        /// </summary>
        /// <remarks>
        /// Users in the UI, the workflow action endpoint and the "While set" job change ticket states without waiting for
        /// each other, so the write is guarded: it only succeeds while the ticket is still stored in the state the caller
        /// read, see <see cref="GetTrackedReadStateId"/>. Otherwise nothing is written and no action runs. A ticket that
        /// has already reached the requested state counts as done, because whoever moved it there has run the actions.
        /// A ticket in any other state is set to its stored state in memory, and the change is reported as refused.
        /// </remarks>
        /// <param name="ticket">Ticket carrying the new state and its change tracking.</param>
        /// <param name="triggerActions">True to run the state change actions after the state was written.</param>
        /// <param name="previousTicket">Stored ticket already read by the caller, for the change history.</param>
        /// <param name="placeholderData">Placeholder data for notifications sent by the actions.</param>
        /// <returns>True when the ticket is stored in the requested state, written by this call or found there already.</returns>
        public async Task<bool> UpdateTicketStateInDb(WfTicket ticket, bool triggerActions = true, WfTicket? previousTicket = null,
            NotificationPlaceholderData? placeholderData = null)
        {
            int? trackedReadStateId = GetTrackedReadStateId(ticket);
            WfTicket? storedTicket = previousTicket ?? await LoadPreviousTicket(ticket.Id);
            int readStateId = trackedReadStateId ?? storedTicket?.StateId ?? ticket.StateId;
            bool stateWritten = false;
            try
            {
                var Variables = new
                {
                    id = ticket.Id,
                    expectedState = readStateId,
                    state = ticket.StateId,
                    closed = ticket.CompletionDate,
                    deadline = ticket.DeadlineDate,
                    priority = ticket.Priority
                };
                Log.WriteDebug(kWorkflowStateLogTitle, $"Persisting ticket {ticket.Id} with state {ticket.StateId}, expecting it in state {readStateId}; " +
                    $"stored state is {storedTicket?.StateId.ToString() ?? "unknown"}.");
                int affectedRows = (await ApiConnection.SendQueryAsync<ReturnId>(RequestQueries.updateTicketStateIfUnchanged, Variables)).AffectedRows;
                Log.WriteDebug(kWorkflowStateLogTitle, $"Ticket {ticket.Id} state mutation changed {affectedRows} row(s).");
                if (affectedRows == 0)
                {
                    return await HandleRefusedTicketStateWrite(ticket, readStateId);
                }

                stateWritten = true;
                if (storedTicket != null)
                {
                    await LogWorkflowChange(new(ticket.Id, ModellingTypes.ChangeType.Update, ChangeHistoryObjectType.Ticket, ticket.Id),
                        "Updated workflow ticket state", TicketStateSnapshot(storedTicket), TicketStateSnapshot(ticket), storedTicket.Requester, false);
                }
                if (triggerActions)
                {
                    await DoTicketStateChangeActions(ticket, placeholderData);
                }
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, UserConfig.GetText("save_request"), "", true);
            }
            return stateWritten;
        }

        /// <summary>
        /// Checks that the ticket is still stored in the state the caller read. Used before objects that follow the
        /// ticket state are changed ahead of the guarded ticket write itself (see <see cref="UpdateTicketStateInDb"/>).
        /// </summary>
        /// <remarks>
        /// The check narrows the time in which request tasks can be moved for a ticket another writer has moved, but
        /// does not close it; the guarded ticket write does. A changed ticket is handled like a refused write: it is set
        /// to its stored state in memory and the change is reported as refused.
        /// </remarks>
        /// <param name="ticket">Ticket with the change tracking of the caller.</param>
        /// <param name="requestedStateId">State the caller is about to move the ticket to, for the log.</param>
        /// <returns>False when the ticket was changed in the meantime, and the stored ticket, or null if it could not be read.</returns>
        public async Task<(bool Unchanged, WfTicket? StoredTicket)> CheckTicketStateUnchanged(WfTicket ticket, int requestedStateId)
        {
            int? trackedReadStateId = GetTrackedReadStateId(ticket);
            WfTicket? storedTicket = await LoadPreviousTicket(ticket.Id);
            if (storedTicket == null || trackedReadStateId == null || storedTicket.StateId == trackedReadStateId)
            {
                return (true, storedTicket);
            }
            ReportConcurrentTicketChange(ticket, trackedReadStateId.Value, requestedStateId, storedTicket);
            return (false, storedTicket);
        }

        /// <summary>
        /// Returns the state the caller read the ticket in, which a guarded write expects to be still stored: the state
        /// the ticket was changed from, or its current state when it was not changed.
        /// </summary>
        /// <returns>The state, or null for a created ticket whose creation actions have not run yet: its tracking holds
        /// state 0 as origin, which was never stored.</returns>
        private static int? GetTrackedReadStateId(WfTicket ticket)
        {
            if (ticket.StateChangedByCreation())
            {
                return null;
            }
            return ticket.StateChanged() ? ticket.ChangedFrom() : ticket.StateId;
        }

        /// <summary>
        /// Runs the state change actions of a ticket whose state was written. The change tracking is reset even when the
        /// actions fail, because the written state is the stored one now, and the next guarded write expects it.
        /// </summary>
        private async Task DoTicketStateChangeActions(WfTicket ticket, NotificationPlaceholderData? placeholderData)
        {
            try
            {
                await ActionHandler.DoStateChangeActions(ticket, WfObjectScopes.Ticket, null, ticket.Id, GetRequesterDn(ticket), placeholderData);
            }
            finally
            {
                ticket.ResetStateChanged();
            }
        }

        /// <summary>
        /// Handles a guarded ticket state write that changed nothing, because the ticket was not stored in the read state.
        /// </summary>
        /// <returns>True when the ticket is already stored in the requested state.</returns>
        private async Task<bool> HandleRefusedTicketStateWrite(WfTicket ticket, int readStateId)
        {
            int requestedStateId = ticket.StateId;
            WfTicket? storedTicket = await LoadPreviousTicket(ticket.Id);
            if (storedTicket == null)
            {
                Log.WriteWarning(kWorkflowStateLogTitle, $"Ticket {ticket.Id} was not moved from state {readStateId} to {requestedStateId}, " +
                    "and it could not be read again.");
                SetTicketState(ticket, readStateId, ticket.CompletionDate);
                DisplayMessageInUi(null, UserConfig.GetText("save_request"), UserConfig.GetText("E8002"), true);
                return false;
            }
            if (storedTicket.StateId == requestedStateId)
            {
                Log.WriteInfo(kWorkflowStateLogTitle, $"Ticket {ticket.Id} has already been moved from state {readStateId} to {requestedStateId} " +
                    "by another workflow operation, so its state change actions are not executed again.");
                SetTicketState(ticket, storedTicket.StateId, storedTicket.CompletionDate);
                return true;
            }
            ReportConcurrentTicketChange(ticket, readStateId, requestedStateId, storedTicket);
            return false;
        }

        /// <summary>
        /// Reports a ticket state change that is not made, because the ticket was moved to another state in the
        /// meantime, and sets the ticket to its stored state in memory.
        /// </summary>
        private void ReportConcurrentTicketChange(WfTicket ticket, int readStateId, int requestedStateId, WfTicket storedTicket)
        {
            Log.WriteWarning(kWorkflowStateLogTitle, $"Ticket {ticket.Id} was not moved from state {readStateId} to {requestedStateId}, " +
                $"because it was changed to state {storedTicket.StateId} in the meantime. Its state change actions are not executed.");
            SetTicketState(ticket, storedTicket.StateId, storedTicket.CompletionDate);
            DisplayMessageInUi(null, UserConfig.GetText("save_request"), UserConfig.GetText(kTicketChangedConcurrentlyTextKey), true);
        }

        /// <summary>
        /// Sets the state and completion date of a ticket in memory as stored, without a pending state change.
        /// </summary>
        private static void SetTicketState(WfTicket ticket, int stateId, DateTime? completionDate)
        {
            ticket.StateId = stateId;
            ticket.CompletionDate = completionDate;
            ticket.ResetStateChanged();
        }

        public async Task UpdateReqTaskStateInDb(WfReqTask reqtask, bool triggerActions = true, WfTicket? previousTicket = null,
            NotificationPlaceholderData? placeholderData = null)
        {
            WfTicket? storedTicket = previousTicket ?? await LoadPreviousTicket(reqtask.TicketId);
            WfReqTask? previousTask = storedTicket?.Tasks.FirstOrDefault(task => task.Id == reqtask.Id);
            try
            {
                var Variables = new
                {
                    id = reqtask.Id,
                    state = reqtask.StateId,
                    start = reqtask.Start,
                    stop = reqtask.Stop,
                    handler = reqtask.CurrentHandler?.DbId,
                    recentHandler = reqtask.RecentHandler?.DbId,
                    assignedGroup = reqtask.AssignedGroup
                };
                long udId = (await ApiConnection.SendQueryAsync<ReturnId>(RequestQueries.updateRequestTaskState, Variables)).UpdatedIdLong;
                if (udId != reqtask.Id)
                {
                    DisplayMessageInUi(null, UserConfig.GetText("save_task"), UserConfig.GetText("E8004"), true);
                }
                else
                {
                    if (storedTicket != null && previousTask != null)
                    {
                        await LogWorkflowChange(new(reqtask.TicketId, ModellingTypes.ChangeType.Update, ChangeHistoryObjectType.RequestTask, reqtask.Id),
                            "Updated workflow request task state", TaskStateSnapshot(previousTask), TaskStateSnapshot(reqtask), storedTicket.Requester, false);
                    }
                    if (triggerActions)
                    {
                        await ActionHandler.DoStateChangeActions(reqtask, WfObjectScopes.RequestTask, reqtask.Owners.Count > 0 ? reqtask.Owners.First().Owner : null, reqtask.TicketId,
                            placeholderData: placeholderData);
                    }
                }
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, UserConfig.GetText("save_task"), "", true);
            }
        }

        private static string? GetRequesterDn(WfTicket ticket)
        {
            return !string.IsNullOrWhiteSpace(ticket.Requester?.Dn) ? ticket.Requester.Dn : ticket.RequesterDn;
        }

        public async Task UpdateImplTaskStateInDb(WfImplTask impltask, bool triggerActions = true, WfTicket? previousTicket = null,
            NotificationPlaceholderData? placeholderData = null)
        {
            WfTicket? storedTicket = previousTicket ?? await LoadPreviousTicket(impltask.TicketId);
            WfImplTask? previousTask = storedTicket?.Tasks
                .SelectMany(task => task.ImplementationTasks)
                .FirstOrDefault(task => task.Id == impltask.Id);
            try
            {
                var Variables = new
                {
                    id = impltask.Id,
                    state = impltask.StateId,
                    start = impltask.Start,
                    stop = impltask.Stop,
                    handler = impltask.CurrentHandler?.DbId,
                    recentHandler = impltask.RecentHandler?.DbId,
                    assignedGroup = impltask.AssignedGroup,
                };
                long udId = (await ApiConnection.SendQueryAsync<ReturnId>(RequestQueries.updateImplementationTaskState, Variables)).UpdatedIdLong;
                if (udId != impltask.Id)
                {
                    DisplayMessageInUi(null, UserConfig.GetText("save_task"), UserConfig.GetText("E8004"), true);
                }
                else
                {
                    if (storedTicket != null && previousTask != null)
                    {
                        await LogWorkflowChange(new(impltask.TicketId, ModellingTypes.ChangeType.Update, ChangeHistoryObjectType.ImplementationTask, impltask.Id),
                            "Updated workflow implementation task state", TaskStateSnapshot(previousTask), TaskStateSnapshot(impltask), storedTicket.Requester, false);
                    }
                    if (triggerActions)
                    {
                        await ActionHandler.DoStateChangeActions(impltask, WfObjectScopes.ImplementationTask, placeholderData: placeholderData);
                    }
                }
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, UserConfig.GetText("save_task"), "", true);
            }
        }

        public async Task<bool> FindRuleUid(int? deviceId, string? ruleUid)
        {
            bool ruleFound = false;
            try
            {
                var Variables = new { deviceId, ruleUid };
                ruleFound = (await ApiConnection.SendQueryAsync<List<Rule>>(RuleQueries.getRuleByUid, Variables)).Count > 0;
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, UserConfig.GetText("fetch_data"), "", true);
            }
            return ruleFound;
        }
    }
}
