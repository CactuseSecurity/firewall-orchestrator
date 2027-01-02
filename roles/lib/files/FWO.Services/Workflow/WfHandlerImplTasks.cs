using FWO.Data;
using FWO.Data.Workflow;
using FWO.Logging;
using FWO.Services.PathAnalysis;

namespace FWO.Services.Workflow
{
    public partial class WfHandler
    {
        public bool DisplayImplTaskMode = false;
        public bool EditImplTaskMode = false;
        public bool AddImplTaskMode = false;
        public bool ImplementImplTaskMode = false;
        public bool ReviewImplTaskMode = false;
        public bool DisplayAssignImplTaskMode = false;
        public bool DisplayApprovalImplMode = false;
        public bool DisplayDeleteImplTaskMode = false;
        public bool DisplayCleanupMode = false;
        public bool DisplayImplTaskCommentMode = false;

        // Implementation Tasks

        public void SelectImplTask(WfImplTask implTask, ObjAction action)
        {
            SetImplTaskEnv(implTask);
            SetImplTaskOpt(action);
        }

        public void SelectImplTaskPopUp(WfImplTask implTask, ObjAction action)
        {
            SetImplTaskEnv(implTask);
            SetImplTaskPopUpOpt(action);
        }

        public void SetImplTaskEnv(WfImplTask implTask)
        {
            ActImplTask = new WfImplTask(implTask);
            WfTicket? tick = ActTicket.Id == ActImplTask.TicketId ? ActTicket : TicketList.FirstOrDefault(x => x.Id == ActImplTask.TicketId);
            if (tick != null)
            {
                ActTicket = tick;
                WfReqTask? reqTask = ActTicket.Tasks.FirstOrDefault(x => x.Id == ActImplTask.ReqTaskId);
                if (reqTask != null)
                {
                    ActReqTask = reqTask;
                }
            }
            ActStateMatrix = stateMatrixDict.Matrices[implTask.TaskType];
        }

        public bool TrySetImplTaskEnv(WfImplTask implTask)
        {
            if (!stateMatrixDict.Matrices.ContainsKey(implTask.TaskType))
            {
                return false;
            }

            SetImplTaskEnv(implTask);
            return true;
        }

        public void SetImplTaskOpt(ObjAction action)
        {
            ResetImplTaskActions();
            DisplayImplTaskMode = action == ObjAction.display || action == ObjAction.edit || action == ObjAction.add || action == ObjAction.implement || action == ObjAction.review;
            EditImplTaskMode = action == ObjAction.edit || action == ObjAction.add;
            AddImplTaskMode = action == ObjAction.add;
            ImplementImplTaskMode = action == ObjAction.implement;
            ReviewImplTaskMode = action == ObjAction.review;
        }

        public void SetImplTaskPopUpOpt(ObjAction action)
        {
            DisplayPromoteImplTaskMode = action == ObjAction.displayPromote;
            DisplayDeleteImplTaskMode = action == ObjAction.displayDelete;
            DisplayCleanupMode = action == ObjAction.displayCleanup;
            DisplayAssignImplTaskMode = action == ObjAction.displayAssign;
            DisplayImplTaskCommentMode = action == ObjAction.displayComment;
            DisplayApprovalImplMode = action == ObjAction.displayApprovals;
        }

        public void ResetImplTaskActions()
        {
            DisplayImplTaskMode = false;
            EditImplTaskMode = false;
            AddImplTaskMode = false;
            ImplementImplTaskMode = false;
            ReviewImplTaskMode = false;

            DisplayPromoteImplTaskMode = false;
            DisplayDeleteImplTaskMode = false;
            DisplayCleanupMode = false;
            DisplayAssignImplTaskMode = false;
            DisplayImplTaskCommentMode = false;
            DisplayApprovalImplMode = false;
        }

        public async Task StartWorkOnImplTask(WfImplTask implTask, ObjAction action)
        {
            if (ReadOnlyMode)
            {
                // read-only users follow the phase without starting work, so no state is written
                SelectImplTask(implTask, action);
                return;
            }
            if (IsBlockedByFourEyes(implTask))
            {
                // the planner of the ticket may only look at the task
                DisplayFourEyesRefusal();
                SelectImplTask(implTask, ObjAction.display);
                return;
            }
            if (await RefusesAsImplementedAutomatically(implTask))
            {
                // marked since the page was loaded: the provisioning writes it, the person may only look at it
                SelectImplTask(implTask, ObjAction.display);
                return;
            }
            SetImplTaskEnv(implTask);
            ActImplTask.CurrentHandler = userConfig.User;
            List<int> actPossibleStates = ActStateMatrix.getAllowedTransitions(ActImplTask.StateId);
            if (actPossibleStates.Count == 1 && actPossibleStates[0] >= ActStateMatrix.LowestStartedState && actPossibleStates[0] < ActStateMatrix.LowestEndState)
            {
                ActImplTask.StateId = actPossibleStates[0];
            }
            await UpdateActImplTaskState();
            // the request task takes the earliest start of its implementation tasks over, if it has none yet
            await UpdateReqTaskStatesFromActImplTask();
            await UpdateActTicketStateFromReqTasks();
            SetImplTaskOpt(action);
        }

        public async Task ContinueImplPhase(WfImplTask implTask)
        {
            if (IsBlockedByFourEyes(implTask))
            {
                // the planner of the ticket may only look at the task, not take it over
                DisplayFourEyesRefusal();
                SelectImplTask(implTask, ObjAction.display);
                return;
            }
            if (!ReadOnlyMode && await RefusesAsImplementedAutomatically(implTask))
            {
                // marked since the page was loaded: the provisioning writes it, the person may only look at it
                SelectImplTask(implTask, ObjAction.display);
                return;
            }
            ViewImplTaskInPhase(implTask);
            if (!ReadOnlyMode && ActImplTask.CurrentHandler != userConfig.User)
            {
                ActImplTask.CurrentHandler = userConfig.User;
                await UpdateActImplTaskState();
            }
        }

        /// <summary>
        /// Opens an implementation task in the view of the current phase without starting work on it or taking it over,
        /// so that read-only users can see the phase dialog. No state is written.
        /// </summary>
        /// <param name="implTask">The implementation task to open.</param>
        public void ViewImplTaskInPhase(WfImplTask implTask)
        {
            SelectImplTask(implTask, contOption);
        }

        /// <summary>
        /// Stores the group the assign dialog set on the active implementation task and runs the assignment actions. A task
        /// the provisioning has marked since the page was loaded is not assigned, see
        /// <see cref="RefusesAsImplementedAutomatically"/>; it takes its stored group back, as the dialog already set the new one.
        /// </summary>
        /// <param name="statefulObject">The object the dialog assigned, handed to the assignment actions.</param>
        public async Task AssignImplTaskGroup(WfStatefulObject statefulObject)
        {
            if (await RefusesAsImplementedAutomatically(ActImplTask))
            {
                await RestoreStoredAssignedGroup(ActImplTask);
                DisplayAssignImplTaskMode = false;
                return;
            }
            ActImplTask.RecentHandler = ActImplTask.CurrentHandler ?? userConfig.User;
            if (ActionHandler != null)
            {
                await UpdateActImplTaskState();
                await ActionHandler.DoOnAssignmentActions(statefulObject, WfObjectScopes.ImplementationTask, ActImplTask.AssignedGroup);
            }
            DisplayAssignImplTaskMode = false;
        }

        /// <summary>
        /// Assigns the active implementation task back to its recent handler and runs the assignment actions. A task the
        /// provisioning has marked since the page was loaded is left as it is, see <see cref="RefusesAsImplementedAutomatically"/>.
        /// </summary>
        public async Task AssignImplTaskBack()
        {
            if (await RefusesAsImplementedAutomatically(ActImplTask))
            {
                DisplayAssignImplTaskMode = false;
                return;
            }
            ActImplTask.AssignedGroup = ActImplTask.RecentHandler?.Dn;
            ActImplTask.RecentHandler = ActImplTask.CurrentHandler ?? userConfig.User;
            await UpdateActImplTaskState();
            if (ActionHandler != null)
            {
                await ActionHandler.DoOnAssignmentActions(ActImplTask, WfObjectScopes.ImplementationTask, ActImplTask.AssignedGroup);
            }
            DisplayAssignImplTaskMode = false;
        }

        /// <summary>
        /// Saves the implementation task a person added to the active request task. A task outside the management of
        /// the request task is not saved, see <see cref="WfRequestManagementScope"/>.
        /// </summary>
        /// <returns>
        /// True if the task was saved; false if it may not be added, e.g. outside the request management, or if the
        /// database did not store it (the error was shown).
        /// </returns>
        /// <exception cref="InvalidOperationException">The target is ignored in workflows.</exception>
        public async Task<bool> AddImplTask()
        {
            if (ReadOnlyMode || !CanActOnReqTaskInCurrentPhase(ActReqTask)
                || !await IsSavedWithinRequestManagement(ActReqTask, ActImplTask))
            {
                return false;
            }
            if (IsNewImplTaskTargetIgnored(ActReqTask, ActImplTask))
            {
                throw new InvalidOperationException(userConfig.GetText("E8020"));
            }
            if (dbAcc != null)
            {
                ActImplTask.Id = await dbAcc.AddImplTaskToDb(ActImplTask, ActReqTask);
                if (ActImplTask.Id <= 0)
                {
                    return false;
                }
            }
            ActReqTask.ImplementationTasks.Add(ActImplTask);
            await RecordWorkOnReqTask(ActReqTask);
            return true;
        }

        /// <summary>
        /// Saves the implementation tasks a person added to the active request task at once, e.g. one per selected
        /// gateway; each gets the next task number. Saving stops at the first task that may not be added or that the
        /// database did not store (see <see cref="AddImplTask"/>).
        /// </summary>
        /// <param name="newTasks">The new implementation tasks.</param>
        /// <returns>The tasks saved, in their order; the others were not saved.</returns>
        /// <exception cref="InvalidOperationException">A target is ignored in workflows; then no task is saved.</exception>
        public async Task<List<WfImplTask>> AddImplTasks(IReadOnlyList<WfImplTask> newTasks)
        {
            if (newTasks.Any(newTask => IsNewImplTaskTargetIgnored(ActReqTask, newTask)))
            {
                throw new InvalidOperationException(userConfig.GetText("E8020"));
            }
            List<WfImplTask> savedTasks = [];
            foreach (WfImplTask newTask in newTasks)
            {
                newTask.TaskNumber = ActReqTask.HighestImplTaskNumber() + 1;
                ActImplTask = newTask;
                if (!await AddImplTask())
                {
                    break;
                }
                savedTasks.Add(newTask);
            }
            return savedTasks;
        }

        /// <summary>
        /// Saves the implementation task a person changed. A task moved outside the management of its request task is
        /// not saved, see <see cref="WfRequestManagementScope"/>.
        /// </summary>
        /// <returns>True if the task was saved; false if it may not be changed, e.g. outside the request management.</returns>
        public async Task<bool> ChangeImplTask()
        {
            if (ReadOnlyMode
                || !CanActOnReqTaskInCurrentPhase(ActReqTask)
                || !CanActOnImplTaskInCurrentPhase(ActImplTask)
                || await RefusesAsImplementedAutomatically(ActImplTask)
                || !await IsSavedWithinRequestManagement(ActReqTask, ActImplTask))
            {
                return false;
            }
            if (dbAcc != null)
            {
                await dbAcc.UpdateImplTaskInDb(ActImplTask, ActReqTask);
            }
            ActReqTask.ImplementationTasks[ActReqTask.ImplementationTasks.FindIndex(x => x.TaskNumber == ActImplTask.TaskNumber)] = ActImplTask;
            await RecordWorkOnReqTask(ActReqTask);
            return true;
        }

        /// <summary>Stores the additional info of an implementation task, e.g. the uids of the rules the firewall write wrote.</summary>
        /// <param name="implTask">Implementation task with the new additional info.</param>
        /// <param name="previousTicket">Stored ticket holding the task before the change, for the history entry; loaded if not given.</param>
        /// <returns>Whether the additional info was stored.</returns>
        public async Task<bool> UpdateImplTaskAdditionalInfo(WfImplTask implTask, WfTicket? previousTicket = null)
        {
            return dbAcc != null && await dbAcc.UpdateImplTaskAdditionalInfo(implTask, previousTicket);
        }

        public async Task ConfAddCommentToImplTask(string commentText)
        {
            WfComment comment = new()
            {
                Scope = WfObjectScopes.ImplementationTask.ToString(),
                CreationDate = DateTime.UtcNow,
                Creator = userConfig.User,
                CommentText = commentText
            };
            if (dbAcc != null)
            {
                long commentId = await dbAcc.AddCommentToDb(comment);
                if (commentId != 0)
                {
                    await dbAcc.AssignCommentToImplTaskInDb(ActImplTask.Id, commentId);
                }
            }
            ActImplTask.Comments.Add(new WfCommentDataHelper(comment) { });
            DisplayImplTaskCommentMode = false;
        }

        public async Task ConfDeleteImplTask()
        {
            if (ReadOnlyMode
                || !CanActOnReqTaskInCurrentPhase(ActReqTask)
                || !CanActOnImplTaskInCurrentPhase(ActImplTask)
                || await RefusesAsImplementedAutomatically(ActImplTask))
            {
                return;
            }
            if (dbAcc != null)
            {
                await dbAcc.DeleteImplTaskFromDb(ActImplTask);
            }
            ActReqTask.ImplementationTasks.RemoveAt(ActReqTask.ImplementationTasks.FindIndex(x => x.Id == ActImplTask.Id));
            await RecordWorkOnReqTask(ActReqTask);
            DisplayDeleteImplTaskMode = false;
        }

        public async Task ConfCleanupImplTasks()
        {
            if (dbAcc != null)
            {
                // The stored ticket is read once and handed to every delete, instead of once per task.
                WfTicket? storedTicket = ActReqTask.ImplementationTasks.Count > 0 ? await dbAcc.LoadPreviousTicket(ActReqTask.TicketId) : null;
                foreach (var impltask in ActReqTask.ImplementationTasks)
                {
                    await dbAcc.DeleteImplTaskFromDb(impltask, storedTicket);
                }
            }
            ActReqTask.ImplementationTasks.Clear();
            await RecordWorkOnReqTask(ActReqTask);
            DisplayCleanupMode = false;
        }

        /// <summary>
        /// Records the work of the user on the implementation tasks of a request task: the user becomes the handler of the
        /// request task and, in the planning phase, its planner.
        /// </summary>
        /// <param name="reqTask">The request task worked on.</param>
        private async Task RecordWorkOnReqTask(WfReqTask reqTask)
        {
            await TakeOverReqTask(reqTask);
            await RecordPlanner(reqTask);
        }

        /// <summary>
        /// Creates an implementation task for every gateway the routing based path analysis finds on the path of an
        /// access task that has none yet. Gateways of other managements than that of the request task and its hierarchy
        /// are left out without alert, see <see cref="WfRequestManagementScope"/>. If the path analysis is incomplete
        /// (see <see cref="RoutingPathAnalysisResult.IsComplete"/>), the user is told and no implementation task is created.
        /// </summary>
        /// <param name="reqTask">The access task.</param>
        public async Task CreateAccessImplTasksFromPathAnalysis(WfReqTask reqTask)
        {
            if (apiConnection != null)
            {
                RoutingPathAnalysisResult pathAnalysis = await GetPathAnalysisResult(reqTask);
                if (!ReportIncompletePathAnalysis(pathAnalysis))
                {
                    return;
                }
                List<int> foundDeviceIds = [.. pathAnalysis.Devices.Select(device => device.Id).Distinct()];
                List<int> managementDeviceIds = await KeepDerivedGatewaysWithinRequestManagement(reqTask, foundDeviceIds, "found by the path analysis");
                List<int?> keptDeviceIds = await DropIgnoredGateways(reqTask, [.. managementDeviceIds.Select(deviceId => (int?)deviceId)]);
                List<int> deviceIds = [.. keptDeviceIds.OfType<int>()];
                WfTicket? storedTicket = await LoadTicketForImplTaskCreation(reqTask, deviceIds.Count);
                foreach (int deviceId in deviceIds)
                {
                    if (reqTask.ImplementationTasks.FirstOrDefault(x => x.DeviceId == deviceId) == null)
                    {
                        await CreateAccessImplTask(reqTask, deviceId, true, storedTicket);
                    }
                }
                await RecordWorkOnReqTask(reqTask);
            }
        }

        /// <summary>
        /// Reads the stored ticket once for a batch of implementation task creations.
        /// </summary>
        /// <param name="reqTask">Request task the implementation tasks belong to.</param>
        /// <param name="taskCount">Number of implementation tasks about to be created.</param>
        /// <returns>The stored ticket, or null when nothing will be created or no database access exists.</returns>
        private async Task<WfTicket?> LoadTicketForImplTaskCreation(WfReqTask reqTask, int taskCount)
        {
            return dbAcc != null && taskCount > 0 ? await dbAcc.LoadPreviousTicket(reqTask.TicketId) : null;
        }

        /// <summary>
        /// Lets the existing implementation tasks follow their request tasks when the ticket leaves the approval phase
        /// without planning phase. Implementation tasks are not created here: only the state action
        /// "Create implementation tasks" creates them.
        /// </summary>
        private async Task SyncImplTaskStatesAfterApproval()
        {
            if (Phase <= WorkflowPhases.approval && !IsPlanningPhaseActive(MasterStateMatrix)
                && ActTicket.StateId >= MasterStateMatrix.LowestEndState)
            {
                foreach (WfReqTask reqTask in ActTicket.Tasks)
                {
                    await UpgradeImplTaskStatesToReqTask(reqTask);
                }
            }
        }

        /// <summary>
        /// In the planning phase, raises the implementation tasks of the given request tasks to their
        /// request task state. Outside planning the implementation tasks are left untouched.
        /// </summary>
        private async Task UpgradeImplTaskStatesToReqTasksInPlanning(List<WfReqTask> reqTasks)
        {
            if (Phase != WorkflowPhases.planning)
            {
                return;
            }
            foreach (WfReqTask reqTask in reqTasks)
            {
                await UpgradeImplTaskStatesToReqTask(reqTask);
            }
        }

        /// <summary>
        /// Raises the implementation tasks of a request task that lag behind to the request task state; implementation
        /// tasks already further along keep their state, and so do those a person cannot see, see
        /// <see cref="ImplTasksWritableForCaller"/>.
        /// </summary>
        private async Task UpgradeImplTaskStatesToReqTask(WfReqTask reqTask)
        {
            if (dbAcc != null)
            {
                // a person writes only those they can see
                List<WfImplTask> tasksToUpgrade = await ImplTasksWritableForCaller(reqTask,
                    [.. reqTask.ImplementationTasks.Where(task => task.StateId < reqTask.StateId)]);
                // only read the stored ticket when there is something to write, and then only once
                WfTicket? storedTicket = tasksToUpgrade.Count > 0 ? await dbAcc.LoadPreviousTicket(reqTask.TicketId) : null;
                foreach (WfImplTask impltask in tasksToUpgrade)
                {
                    impltask.StateId = reqTask.StateId;
                    await PersistImplTaskState(impltask, stateMatrixDict.Matrices[reqTask.TaskType], true, storedTicket);
                }
            }
        }

        /// <summary>
        /// Returns the request tasks that should receive initially generated implementation tasks.
        /// </summary>
        private async Task<List<WfReqTask>> RequestTasksForInitialImplCreation(
            List<WfReqTask> requestTasks, bool includeExistingImplementationTasks = false)
        {
            // every implementation task creation run starts here
            ResetObjectTargetCache();
            ResetAutoPlanCache();
            List<WfReqTask> requestTasksWithDetails = [];
            foreach (WfReqTask reqTask in requestTasks)
            {
                WfReqTask detailedReqTask = await LoadReqTaskDetailsForImplCreation(reqTask);
                if ((includeExistingImplementationTasks || detailedReqTask.ImplementationTasks.Count == 0)
                    && TaskHasRequiredContentForImplCreation(detailedReqTask))
                {
                    requestTasksWithDetails.Add(detailedReqTask);
                }
            }

            if (!userConfig.ReqConsiderBundling)
            {
                return requestTasksWithDetails;
            }

            List<WfReqTask> effectiveRequestTasks = [];
            foreach (var bundleGroup in requestTasksWithDetails.GroupBy(task => task.GetAddInfoValue(AdditionalInfoKeys.FlowBundleId)))
            {
                List<WfReqTask> bundledTasks = [.. bundleGroup];
                if (string.IsNullOrWhiteSpace(bundleGroup.Key))
                {
                    effectiveRequestTasks.AddRange(bundledTasks);
                    continue;
                }
                if (BundleHasImplementationTasks(ActTicket, bundledTasks[0]))
                {
                    continue;
                }
                effectiveRequestTasks.Add(CreateMergedBundleRequestTask(bundledTasks));
            }
            return effectiveRequestTasks;
        }

        private async Task<WfReqTask> LoadReqTaskDetailsForImplCreation(WfReqTask reqTask)
        {
            if (reqTask.Id <= 0 || reqTask.TicketId <= 0 || dbAcc == null)
            {
                return reqTask;
            }

            WfTicket activeTicket = ActTicket;
            WfReqTask detailedReqTask = await LoadReqTaskDetails(reqTask, true);
            // Loading details refreshes the handler environment as a side effect. Keep the
            // ticket state that was already derived from the current request-task states;
            // otherwise the persisted pre-change ticket state can overwrite that derivation.
            ActTicket = activeTicket;
            detailedReqTask.StateId = reqTask.StateId;
            detailedReqTask.Start = reqTask.Start;
            detailedReqTask.Stop = reqTask.Stop;
            detailedReqTask.CurrentHandler = reqTask.CurrentHandler;
            detailedReqTask.RecentHandler = reqTask.RecentHandler;
            detailedReqTask.AssignedGroup = reqTask.AssignedGroup;
            SyncActTicketFromReqTask(detailedReqTask);
            return detailedReqTask;
        }

        private bool TaskHasRequiredContentForImplCreation(WfReqTask reqTask)
        {
            return dbAcc == null || reqTask.TaskType != WfTaskType.access.ToString() || reqTask.Elements.Count > 0;
        }

        /// <summary>
        /// Creates a transient request task representing all request task elements in one bundle.
        /// It keeps the id of the first bundled task, which receives the implementation tasks of the bundle.
        /// </summary>
        /// <param name="bundleTasks">The request tasks of the bundle, at least one.</param>
        public static WfReqTask CreateMergedBundleRequestTask(List<WfReqTask> bundleTasks)
        {
            WfReqTask mergedTask = new(bundleTasks[0])
            {
                Elements = [.. bundleTasks.SelectMany(task => task.Elements)
                    .GroupBy(ElementIdentityKey)
                    .Select(group => group.First())]
            };
            mergedTask.SetDeviceList([.. bundleTasks.SelectMany(task => task.GetDeviceList()).Distinct()]);
            return mergedTask;
        }

        /// <summary>
        /// Resolves the request-task context of the rule positioning of an implementation task from the loaded tickets,
        /// see <see cref="ResolveRulePositioningRequestTask(WfTicket, WfImplTask, bool)"/>.
        /// </summary>
        public WfReqTask? ResolveRulePositioningRequestTask(WfImplTask implementationTask)
        {
            WfTicket? loadedTicket = ActTicket.Tasks.Any(task => task.Id == implementationTask.ReqTaskId)
                ? ActTicket
                : TicketList.FirstOrDefault(ticket => ticket.Tasks.Any(task => task.Id == implementationTask.ReqTaskId));
            if (loadedTicket == null)
            {
                return ActReqTask.Id == implementationTask.ReqTaskId ? ActReqTask : null;
            }
            return ResolveRulePositioningRequestTask(loadedTicket, implementationTask, userConfig.ReqConsiderBundling);
        }

        /// <summary>
        /// Resolves the request-task context of the rule positioning of an implementation task: its request task, or,
        /// if bundles are considered and the request task belongs to one, all request tasks of the bundle merged into
        /// one, as the implementation tasks of a bundle implement all its request tasks. The merged task keeps the id of
        /// the request task of the implementation task, whatever the order of the bundled tasks in the ticket.
        /// </summary>
        /// <param name="ticket">Loaded ticket of the implementation task.</param>
        /// <param name="implementationTask">Implementation task to position.</param>
        /// <param name="considerBundling">Whether bundles are considered, see the workflow setting.</param>
        /// <returns>The request-task context, or null if the request task is not part of the ticket.</returns>
        public static WfReqTask? ResolveRulePositioningRequestTask(WfTicket ticket, WfImplTask implementationTask, bool considerBundling)
        {
            WfReqTask? requestTask = ticket.Tasks.FirstOrDefault(task => task.Id == implementationTask.ReqTaskId);
            if (requestTask == null || !considerBundling
                || string.IsNullOrWhiteSpace(requestTask.GetAddInfoValue(AdditionalInfoKeys.FlowBundleId)))
            {
                return requestTask;
            }
            List<WfReqTask> otherBundledTasks = [.. GetBundledRequestTasks(ticket.Tasks, requestTask, considerBundling)
                .Where(task => task.Id != requestTask.Id)];
            return CreateMergedBundleRequestTask([requestTask, .. otherBundledTasks]);
        }

        /// <summary>
        /// Builds the identity used to collapse duplicate elements across bundled request tasks.
        /// </summary>
        private static object ElementIdentityKey(WfReqElement element)
        {
            return new
            {
                element.Field,
                element.RequestAction,
                element.DeviceId,
                element.IpString,
                element.IpEnd,
                element.Port,
                element.PortEnd,
                element.ProtoId,
                element.NetworkId,
                element.ServiceId,
                element.FlowNetworkObjectId,
                element.FlowNetworkGroupId,
                element.FlowServiceObjectId,
                element.FlowServiceGroupId,
                element.UserId,
                element.OriginalNatId,
                element.RuleUid,
                element.GroupName,
                element.Name
            };
        }

        /// <summary>
        /// Returns whether initial implementation tasks may be created for a request task: it has none yet and is
        /// between approval and completion. Which ones are created decides the auto plan device specific settings.
        /// </summary>
        public bool CanAutoCreateInitialImplTasks(WfReqTask reqTask)
        {
            return reqTask.ImplementationTasks.Count == 0
                && RequestTaskNeedsInitialImplTasks(reqTask);
        }

        /// <summary>
        /// Determines whether the planning phase is enabled for the supplied state matrix.
        /// </summary>
        private static bool IsPlanningPhaseActive(StateMatrix matrix)
        {
            if (!matrix.PhaseActive.TryGetValue(WorkflowPhases.planning, out bool planningActive))
            {
                Log.WriteWarning("Workflow State", "Planning phase key is missing from the state matrix; treating planning as inactive.");
                return false;
            }

            return planningActive;
        }

        public bool CanAutoCreateInitialImplTasks(WfTicket ticket, WfReqTask reqTask)
        {
            return CanAutoCreateInitialImplTasks(reqTask)
                && !BundleHasImplementationTasks(ticket, reqTask);
        }

        public async Task<bool> AutoCreateInitialImplTasksForMonitoring(WfTicket ticket, WfReqTask reqTask)
        {
            SetTicketEnv(ticket);
            WfReqTask taskToUpdate = ActTicket.Tasks.FirstOrDefault(task => task.Id == reqTask.Id) ?? reqTask;
            if (!CanAutoCreateInitialImplTasks(ActTicket, taskToUpdate))
            {
                return false;
            }

            int previousImplTaskCount = taskToUpdate.ImplementationTasks.Count;
            bool implementationTasksCreated = false;
            int createdImplTaskCount = 0;
            foreach (WfReqTask task in await RequestTasksForInitialImplCreation([taskToUpdate]))
            {
                int taskPreviousImplTaskCount = task.ImplementationTasks.Count;
                await AutoCreateImplTasks(task);
                int taskCreatedImplTaskCount = Math.Max(0, task.ImplementationTasks.Count - taskPreviousImplTaskCount);
                createdImplTaskCount += taskCreatedImplTaskCount;
                implementationTasksCreated = implementationTasksCreated || taskCreatedImplTaskCount > 0;
                SyncActTicketFromReqTask(task);
            }
            createdImplTaskCount = Math.Max(createdImplTaskCount, taskToUpdate.ImplementationTasks.Count - previousImplTaskCount);
            if (createdImplTaskCount > 0)
            {
                LogMonitoringImplementationTasksCreated(ActTicket.Id, taskToUpdate.Id, createdImplTaskCount);
            }
            return implementationTasksCreated || taskToUpdate.ImplementationTasks.Count > previousImplTaskCount;
        }

        private bool BundleHasImplementationTasks(WfTicket ticket, WfReqTask reqTask)
        {
            if (!userConfig.ReqConsiderBundling)
            {
                return false;
            }

            string bundleId = reqTask.GetAddInfoValue(AdditionalInfoKeys.FlowBundleId);
            return !string.IsNullOrWhiteSpace(bundleId)
                && ticket.Tasks.Any(task => task.GetAddInfoValue(AdditionalInfoKeys.FlowBundleId) == bundleId && task.ImplementationTasks.Count > 0);
        }

        private bool RequestTaskNeedsInitialImplTasks(WfReqTask reqTask)
        {
            return stateMatrixDict.Matrices.TryGetValue(reqTask.TaskType, out StateMatrix? matrix)
                && reqTask.StateId >= matrix.MinImplTasksNeeded
                && reqTask.StateId < matrix.MinTicketCompleted;
        }

        /// <summary>
        /// Creates the implementation tasks of a request task by task type, following the auto plan and implementation
        /// mode device specific settings. A request task handed to an external ticket system gets none.
        /// </summary>
        /// <param name="reqTask">Request task to create the implementation tasks for.</param>
        private async Task AutoCreateImplTasks(WfReqTask reqTask)
        {
            if (await IsHandedToExternalTicketSystem(reqTask))
            {
                return;
            }
            if (reqTask.TaskType == WfTaskType.access.ToString())
            {
                await EnsureDevicesLoaded();
                await AutoCreateAccessImplTasks(reqTask);
                return;
            }
            if (WfObjectTaskHelper.IsManagementObjectTask(reqTask.TaskType))
            {
                await AutoCreateObjectImplTasks(reqTask);
                return;
            }
            await AutoCreateSingleImplTask(reqTask);
        }

        private async Task CreateImplTasksForDevices(WfReqTask reqTask, List<int> deviceIds)
        {
            WfTicket? storedTicket = await LoadTicketForImplTaskCreation(reqTask, deviceIds.Count);
            foreach (int deviceId in deviceIds)
            {
                await CreateAccessImplTask(reqTask, deviceId, true, storedTicket);
            }
        }

        /// <summary>
        /// Creates the implementation task of a new interface request task unless it already has one: one task without
        /// gateway, which the interface workflow promotes when the interface is created or rejected. It is no firewall
        /// implementation, so it is created at once and independently of the auto plan device specific settings.
        /// </summary>
        /// <param name="reqTask">New interface request task; other task types are ignored.</param>
        public async Task CreateNewInterfaceImplTask(WfReqTask reqTask)
        {
            if (reqTask.TaskType == WfTaskType.new_interface.ToString() && reqTask.ImplementationTasks.Count == 0)
            {
                await CreateGenericImplTask(reqTask);
            }
        }

        private async Task CreateGenericImplTask(WfReqTask reqTask)
        {
            WfImplTask newImplTask = new(reqTask) { TaskNumber = reqTask.HighestImplTaskNumber() + 1, StateId = reqTask.StateId };
            await SetManagementOfGateway(newImplTask);
            if (!await IsCreatedWithinRequestManagement(reqTask, newImplTask))
            {
                return;
            }
            await StoreCreatedImplTask(reqTask, newImplTask);
        }

        /// <summary>
        /// Stores the management of the gateway with an implementation task on a gateway, so that the task is written to
        /// that management; with path analysis it may differ from the management of the request task.
        /// </summary>
        private async Task SetManagementOfGateway(WfImplTask implTask)
        {
            if (implTask.DeviceId is not int gatewayId)
            {
                return;
            }
            await EnsureDevicesLoaded();
            int managementId = Devices.FirstOrDefault(device => device.Id == gatewayId)?.Management?.Id ?? 0;
            if (managementId > 0)
            {
                implTask.ManagementId = managementId;
            }
        }

        private async Task CreateAccessImplTask(WfReqTask reqTask, int? deviceId, bool adaptTitle = true, WfTicket? previousTicket = null)
        {
            if (reqTask.ImplementationTasks.Any(implTask => implTask.DeviceId == deviceId))
            {
                return;
            }
            WfImplTask newImplTask = new(reqTask)
            { TaskNumber = reqTask.HighestImplTaskNumber() + 1, DeviceId = deviceId, StateId = reqTask.StateId };
            if (adaptTitle && deviceId != null)
            {
                Device? device = Devices.FirstOrDefault(x => x.Id == deviceId);
                if (device != null)
                {
                    newImplTask.Title += ": " + device.Name;
                }
            }
            await SetManagementOfGateway(newImplTask);
            if (!await IsCreatedWithinRequestManagement(reqTask, newImplTask))
            {
                return;
            }
            await StoreCreatedImplTask(reqTask, newImplTask, previousTicket);
        }

        /// <summary>
        /// Stores an implementation task created by the workflow and adds it to its request task. A task the database did
        /// not store (the error was shown) is left out, so that a later run creates it.
        /// </summary>
        /// <param name="reqTask">The request task the implementation task belongs to.</param>
        /// <param name="newImplTask">The new implementation task.</param>
        /// <param name="previousTicket">The stored ticket, if already loaded.</param>
        private async Task StoreCreatedImplTask(WfReqTask reqTask, WfImplTask newImplTask, WfTicket? previousTicket = null)
        {
            if (dbAcc != null)
            {
                newImplTask.Id = await dbAcc.AddImplTaskToDb(newImplTask, reqTask, previousTicket);
                if (newImplTask.Id <= 0)
                {
                    return;
                }
            }
            reqTask.ImplementationTasks.Add(newImplTask);
        }

        private void ResetImplTaskList()
        {
            AllTicketImplTasks = [];
            foreach (var reqTask in ActTicket.Tasks)
            {
                foreach (var implTask in reqTask.ImplementationTasks)
                {
                    implTask.TicketId = ActTicket.Id;
                    implTask.ReqTaskId = reqTask.Id;
                    AllTicketImplTasks.Add(implTask);
                }
            }
        }
    }
}
