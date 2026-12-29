using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Data;
using FWO.Data.Workflow;
using FWO.Data.Modelling;
using FWO.Logging;
using FWO.Services.RulePositioning;

namespace FWO.Services.Workflow
{
    public partial class WfDbAccess
    {
        /// <summary>
        /// Creates an implementation task together with its implementation elements in one mutation, so that the database
        /// stores either all of them or nothing.
        /// </summary>
        /// <param name="impltask">Implementation task to create.</param>
        /// <param name="creatingReqTask">Request task whose creation path produced the implementation task.</param>
        /// <param name="previousTicket">Already loaded stored ticket, so callers creating one task per
        /// device do not read the full ticket graph once per device.</param>
        /// <returns>Id of the created implementation task, or 0 when the insert of the task or of an element failed.</returns>
        public async Task<long> AddImplTaskToDb(WfImplTask impltask, WfReqTask creatingReqTask, WfTicket? previousTicket = null)
        {
            long returnId = 0;
            WfTicket? storedTicket = previousTicket ?? await LoadPreviousTicket(impltask.TicketId);
            try
            {
                var variables = BuildImplTaskInsertVariables(impltask);
                ReturnId[]? returnIds = (await ApiConnection.SendQueryAsync<ReturnIdWrapper>(RequestQueries.newImplementationTask, variables)).ReturnIds;
                if (returnIds == null)
                {
                    DisplayMessageInUi(null, UserConfig.GetText("add_task"), UserConfig.GetText("E8003"), true);
                }
                else
                {
                    int newStateId = impltask.StateId;
                    returnId = returnIds[0].NewIdLong;
                    impltask.Id = returnId;
                    SetCreatedElementIds(impltask, returnIds[0].NestedIds);
                    foreach (var comment in impltask.Comments)
                    {
                        comment.Comment.Id = await AddCommentToDb(comment.Comment);
                        if (comment.Comment.Id != 0)
                        {
                            await AssignCommentToImplTaskInDb(returnId, comment.Comment.Id);
                        }
                    }
                    await LogWorkflowChange(new(impltask.TicketId, ModellingTypes.ChangeType.Insert, ChangeHistoryObjectType.ImplementationTask, impltask.Id),
                        "Added workflow implementation task", null, ImplementationTaskHistorySnapshot(impltask), storedTicket?.Requester, true);
                    impltask.MarkCreatedStateChanged(newStateId);
                    await ActionHandler.DoStateChangeActions(
                        impltask,
                        WfObjectScopes.ImplementationTask,
                        creatingRequestTask: creatingReqTask);
                }
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, UserConfig.GetText("add_task"), "", true);
            }
            return returnId;
        }

        /// <summary>
        /// Updates an implementation task and reconciles its nested implementation elements.
        /// </summary>
        public async Task UpdateImplTaskInDb(WfImplTask impltask, WfReqTask reqtask)
        {
            WfTicket? previousTicket = await LoadPreviousTicket(reqtask.TicketId);
            WfImplTask? previousTask = previousTicket?.Tasks
                .SelectMany(task => task.ImplementationTasks)
                .FirstOrDefault(task => task.Id == impltask.Id);
            try
            {
                var variables = BuildImplTaskUpdateVariables(impltask);
                variables["id"] = impltask.Id;
                long udId = (await ApiConnection.SendQueryAsync<ReturnId>(RequestQueries.updateImplementationTask, variables)).UpdatedIdLong;
                if (udId != impltask.Id)
                {
                    DisplayMessageInUi(null, UserConfig.GetText("save_task"), UserConfig.GetText("E8004"), true);
                }
                else
                {
                    await UpdateImplElementsInDb(impltask);
                    await UpdateOwnersInDb(reqtask);
                    if (previousTicket != null && previousTask != null)
                    {
                        await LogWorkflowChange(new(reqtask.TicketId, ModellingTypes.ChangeType.Update, ChangeHistoryObjectType.ImplementationTask, impltask.Id),
                            "Updated workflow implementation task", ImplementationTaskHistorySnapshot(previousTask), ImplementationTaskHistorySnapshot(impltask), previousTicket.Requester, true);
                    }
                    // before the state change actions, so that they find the position of the new gateway
                    if (NeedsRulePositionRecalculation(previousTask, impltask, reqtask))
                    {
                        await RecalculateRulePosition(impltask, reqtask.TicketId);
                    }
                    await ActionHandler.DoStateChangeActions(impltask, WfObjectScopes.ImplementationTask);
                }
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, UserConfig.GetText("save_task"), "", true);
            }
        }

        /// <summary>
        /// Checks whether a change of an implementation task makes its rule position wrong, as the position belongs to its
        /// gateway: its gateway or management was changed, or is unknown because the stored task could not be loaded. Only
        /// a task that gets a position, i.e. a new access rule, or that still holds one is positioned anew.
        /// </summary>
        /// <param name="previousTask">Stored task before the change, null if it could not be loaded.</param>
        /// <param name="changedTask">Changed task.</param>
        /// <param name="reqTask">Request task of the changed task.</param>
        internal static bool NeedsRulePositionRecalculation(WfImplTask? previousTask, WfImplTask changedTask, WfReqTask reqTask)
        {
            bool targetChanged = previousTask == null
                || previousTask.DeviceId != changedTask.DeviceId
                || previousTask.ManagementId != changedTask.ManagementId;
            bool hasOrGetsPosition = RulePositioningContextValidator.IsNewAccessRule(changedTask, reqTask)
                || previousTask?.HasRulePositioning() == true;
            return targetChanged && hasOrGetsPosition;
        }

        /// <summary>
        /// Calculates the rule position of a saved implementation task anew. A failure is displayed, but does not stop
        /// the rest of the save, as the task itself is stored. The new position is then read back into the task, so that
        /// the page or popup showing it displays the position of the new gateway, or the state of its calculation.
        /// </summary>
        /// <param name="impltask">Saved implementation task.</param>
        /// <param name="ticketId">Ticket of the implementation task.</param>
        private async Task RecalculateRulePosition(WfImplTask impltask, long ticketId)
        {
            // the database discarded the stored position with the change of the gateway, see RulePositioningActivation.Recalculate
            impltask.ClearRulePositioning();
            try
            {
                await ActionHandler.RecalculateRulePositionAfterTargetChange(impltask, ticketId);
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, UserConfig.GetText("save_task"), "", true);
            }
            // also after a failed request: the database marked the task for a new calculation, which the retry job does
            await LoadStoredRulePositioning(impltask);
        }

        /// <summary>
        /// Takes the stored rule position of an implementation task with the state of its calculation over into the task.
        /// A failed read is only logged: the position is stored all the same and shown when the ticket is loaded again.
        /// </summary>
        /// <param name="impltask">Implementation task to update.</param>
        private async Task LoadStoredRulePositioning(WfImplTask impltask)
        {
            try
            {
                List<WfImplTask> storedTasks = await ApiConnection.SendQueryAsync<List<WfImplTask>>(
                    RequestQueries.getImplTaskRulePositioning, new { id = impltask.Id });
                WfImplTask? storedTask = storedTasks?.FirstOrDefault();
                if (storedTask != null)
                {
                    impltask.TakeOverRulePositioning(storedTask);
                }
            }
            catch (Exception exception)
            {
                Log.WriteWarning("Rule positioning", $"The new rule position of implementation task {impltask.Id} could not be read: {exception.Message}");
            }
        }

        /// <summary>
        /// Updates the additional info field of an implementation task.
        /// </summary>
        /// <param name="impltask">Implementation task whose additional info is written.</param>
        /// <param name="previousTicket">Already loaded stored ticket; loaded if not given.</param>
        /// <returns>Whether the additional info was stored.</returns>
        /// <remarks>
        /// Additional info holds bookkeeping keys written by workflow automation (e.g. the uids of the rules the firewall
        /// write answered), not text a user typed, so these writes are recorded as non-content changes and never counted
        /// as audit-proof critical. Content edits of an implementation task go through UpdateImplTaskInDb.
        /// </remarks>
        public async Task<bool> UpdateImplTaskAdditionalInfo(WfImplTask impltask, WfTicket? previousTicket = null)
        {
            WfTicket? storedTicket = previousTicket ?? await LoadPreviousTicket(impltask.TicketId);
            WfImplTask? previousTask = storedTicket?.Tasks
                .SelectMany(task => task.ImplementationTasks)
                .FirstOrDefault(task => task.Id == impltask.Id);
            try
            {
                var variables = new
                {
                    id = impltask.Id,
                    additionalInfo = impltask.AdditionalInfo
                };
                long udId = (await ApiConnection.SendQueryAsync<ReturnId>(RequestQueries.updateImplementationTaskAdditionalInfo, variables)).UpdatedIdLong;
                if (udId != impltask.Id)
                {
                    DisplayMessageInUi(null, UserConfig.GetText("save_task"), UserConfig.GetText("E8004"), true);
                    return false;
                }
                if (storedTicket != null && previousTask != null)
                {
                    await LogWorkflowChange(new(impltask.TicketId, ModellingTypes.ChangeType.Update, ChangeHistoryObjectType.ImplementationTask, impltask.Id),
                        "Updated workflow implementation task additional info", ImplementationTaskHistorySnapshot(previousTask),
                        ImplementationTaskHistorySnapshot(impltask), storedTicket.Requester, false);
                }
                else
                {
                    Log.WriteWarning("Workflow Change History",
                        $"Additional info of implementation task {impltask.Id} stored without history entry: its previous state could not be loaded.");
                }
                return true;
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, UserConfig.GetText("save_task"), "", true);
                return false;
            }
        }

        /// <summary>
        /// Deletes an implementation task from the database.
        /// </summary>
        /// <param name="impltask">Implementation task to delete.</param>
        /// <param name="previousTicket">Already loaded stored ticket, so callers cleaning up all tasks of
        /// a request task do not read the full ticket graph once per task.</param>
        public async Task DeleteImplTaskFromDb(WfImplTask impltask, WfTicket? previousTicket = null)
        {
            WfTicket? storedTicket = previousTicket ?? await LoadPreviousTicket(impltask.TicketId);
            try
            {
                long delId = (await ApiConnection.SendQueryAsync<ReturnId>(RequestQueries.deleteImplementationTask, new { id = impltask.Id })).DeletedIdLong;
                if (delId != impltask.Id)
                {
                    DisplayMessageInUi(null, UserConfig.GetText("delete_task"), UserConfig.GetText("E8005"), true);
                }
                else
                {
                    await LogWorkflowChange(new(impltask.TicketId, ModellingTypes.ChangeType.Delete, ChangeHistoryObjectType.ImplementationTask, impltask.Id),
                        "Deleted workflow implementation task", ImplementationTaskHistorySnapshot(impltask), null, storedTicket?.Requester, true);
                }
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, UserConfig.GetText("delete_task"), "", true);
            }
        }

        private static Dictionary<string, object?> BuildImplTaskInsertVariables(WfImplTask impltask)
        {
            Dictionary<string, object?> variables = BuildImplTaskUpdateVariables(impltask);
            variables["taskType"] = impltask.TaskType;
            variables["elements"] = impltask.ImplElements.Select(BuildNestedImplElement).ToList();
            return variables;
        }

        /// <summary>
        /// Builds the row of an implementation element inserted together with its task; the database sets the task id.
        /// </summary>
        /// <param name="element">Implementation element to insert.</param>
        private static Dictionary<string, object?> BuildNestedImplElement(WfImplElement element)
        {
            Dictionary<string, object?> variables = BuildImplElementVariables(element);
            return new Dictionary<string, object?>
            {
                ["implementation_action"] = variables["implementationAction"],
                ["ip"] = variables["ip"],
                ["ip_end"] = variables["ipEnd"],
                ["port"] = variables["port"],
                ["port_end"] = variables["portEnd"],
                ["ip_proto_id"] = variables["proto"],
                ["network_object_id"] = variables["networkObjId"],
                ["service_id"] = variables["serviceId"],
                ["field"] = variables["field"],
                ["user_id"] = variables["userId"],
                ["original_nat_id"] = variables["originalNatId"],
                ["rule_uid"] = variables["ruleUid"],
                ["group_name"] = variables["groupName"],
                ["name"] = variables["name"],
                ["start_time"] = variables["startTime"],
                ["end_time"] = variables["endTime"],
                ["time_obj_id"] = variables["timeObjId"],
                ["object_task_id"] = variables["objectTaskId"]
            };
        }

        /// <summary>
        /// Takes the ids of the elements stored together with a new implementation task over.
        /// </summary>
        /// <param name="impltask">Created implementation task with its id.</param>
        /// <param name="elementIds">Ids of the stored elements in insert order.</param>
        private static void SetCreatedElementIds(WfImplTask impltask, List<ReturnId>? elementIds)
        {
            int returnedCount = elementIds?.Count ?? 0;
            if (returnedCount != impltask.ImplElements.Count)
            {
                Log.WriteWarning("Add implementation task",
                    $"Implementation task {impltask.Id} was stored with {impltask.ImplElements.Count} elements, but {returnedCount} element ids were returned.");
            }
            for (int index = 0; index < impltask.ImplElements.Count; index++)
            {
                WfImplElement element = impltask.ImplElements[index];
                element.ImplTaskId = impltask.Id;
                element.Id = index < returnedCount ? elementIds![index].NewIdLong : 0;
            }
        }

        private static Dictionary<string, object?> BuildImplTaskUpdateVariables(WfImplTask impltask)
        {
            return new Dictionary<string, object?>
            {
                ["title"] = impltask.Title,
                ["reqTaskId"] = impltask.ReqTaskId,
                ["implIaskNumber"] = impltask.TaskNumber,
                ["state"] = impltask.StateId,
                ["device"] = impltask.DeviceId,
                ["mgmId"] = impltask.ManagementId,
                ["implAction"] = impltask.ImplAction,
                ["ruleAction"] = impltask.RuleAction,
                ["tracking"] = impltask.Tracking,
                ["handler"] = impltask.CurrentHandler?.DbId,
                ["validFrom"] = impltask.TargetBeginDate,
                ["validTo"] = impltask.TargetEndDate,
                ["freeText"] = impltask.FreeText
            };
        }

        private async Task UpdateImplElementsInDb(WfImplTask impltask)
        {
            try
            {
                foreach (var elem in impltask.RemovedElements)
                {
                    await DeleteImplElementFromDb(elem.Id);
                }
                impltask.RemovedElements = [];

                foreach (var element in impltask.ImplElements)
                {
                    if (element.Id == 0)
                    {
                        element.Id = await AddImplElementToDb(element);
                    }
                    else
                    {
                        await UpdateImplElementInDb(element);
                    }
                }
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, UserConfig.GetText("save_element"), "", true);
            }
        }

        private async Task<long> AddImplElementToDb(WfImplElement element)
        {
            long returnId = 0;
            try
            {
                var variables = BuildImplElementVariables(element);
                ReturnId[]? returnIds = (await ApiConnection.SendQueryAsync<ReturnIdWrapper>(RequestQueries.newImplementationElement, variables)).ReturnIds;
                if (returnIds == null)
                {
                    DisplayMessageInUi(null, UserConfig.GetText("add_element"), UserConfig.GetText("E8006"), true);
                }
                else
                {
                    returnId = returnIds[0].NewIdLong;
                }
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, UserConfig.GetText("add_element"), "", true);
            }
            return returnId;
        }

        private async Task UpdateImplElementInDb(WfImplElement element)
        {
            try
            {
                var variables = BuildImplElementVariables(element);
                variables["id"] = element.Id;
                long udId = (await ApiConnection.SendQueryAsync<ReturnId>(RequestQueries.updateImplementationElement, variables)).UpdatedIdLong;
                if (udId != element.Id)
                {
                    DisplayMessageInUi(null, UserConfig.GetText("save_element"), UserConfig.GetText("E8007"), true);
                }
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, UserConfig.GetText("save_element"), "", true);
            }
        }

        private async Task DeleteImplElementFromDb(long elementId)
        {
            try
            {
                long delId = (await ApiConnection.SendQueryAsync<ReturnId>(RequestQueries.deleteImplementationElement, new { id = elementId })).DeletedIdLong;
                if (delId != elementId)
                {
                    DisplayMessageInUi(null, UserConfig.GetText("delete_element"), UserConfig.GetText("E8008"), true);
                }
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, UserConfig.GetText("delete_element"), "", true);
            }
        }

        private static Dictionary<string, object?> BuildImplElementVariables(WfImplElement element)
        {
            var variables = BuildElementBaseVariables(element, element.Cidr, element.CidrEnd);
            variables["implementationAction"] = element.ImplAction;
            variables["implTaskId"] = element.ImplTaskId;
            return variables;
        }
    }
}
