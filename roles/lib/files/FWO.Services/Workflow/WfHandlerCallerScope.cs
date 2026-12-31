using FWO.Data;
using FWO.Data.Workflow;
using FWO.Logging;

namespace FWO.Services.Workflow
{
    /// <summary>
    /// The scope of a promotion by a person in a visibility based workflow, see <see cref="PromotesOnlyVisibleTasks"/>: a
    /// person changes only what the person can see. A request task is moved together with the request tasks of its bundle,
    /// and moving a request task decides its pending approvals. So a person does not move a request task, neither directly
    /// nor through one of its implementation tasks, if that would decide an approval the person cannot see, or move a request
    /// task of its bundle the person cannot see that has implementation tasks of its own. A request task of the bundle
    /// without implementation tasks of its own only follows the bundle (see <see cref="CreateMergedBundleRequestTask"/>), so
    /// it follows in its state also where the person cannot see it, see <see cref="HiddenFollowersOf"/>. Implementation tasks
    /// following their request task are not written either where the person cannot see them: a promotion in the planning or
    /// the decision of an approval that would write one is refused (see <see cref="UpgradesHiddenImplTasks"/>,
    /// <see cref="RefusesApprovalBeyondCaller"/>), and any other such write keeps them as they are (see
    /// <see cref="ImplTasksWritableForCaller"/>). A request task that follows promoted implementation tasks, and its bundle
    /// with it, is checked in every state it takes on the way, not in the target state, see <see cref="ImplTasksPromotionChangesBeyondCaller"/>.
    /// In the request phase, where all request tasks follow the ticket, a promotion of an existing ticket that would change a
    /// request task or an approval the person cannot see is refused, also when it is saved in the request editor, see
    /// <see cref="RefusesTicketWithTasksBeyondCaller"/>. This holds
    /// in the UI and for configured buttons executed for the person in the middleware alike. Jobs and the actions of state
    /// events move all tasks.
    /// </summary>
    public partial class WfHandler
    {
        private const string kCallerScopeLogTitle = "Caller scope";

        /// <summary>Text key of the message that a promotion would change something the acting user cannot see.</summary>
        public const string kPromotionBeyondCallerTextKey = "promotion_beyond_caller";

        /// <summary>
        /// Whether the handler loads tickets narrowed to what its user may see (see <see cref="GetVisibilityTicketFilter"/>), as
        /// in the UI of a visibility based workflow: the loaded ticket may then leave out request tasks of a bundle.
        /// </summary>
        private bool LoadsNarrowedTickets => userConfig.ReqVisibilityBased && !SystemContext;

        /// <summary>
        /// Whether a promotion by a person may not move the request task into its target state, as it would change
        /// something the person cannot see:
        /// <list type="bullet">
        /// <item>a pending approval of the request task or of a request task of its bundle, which the promotion would decide;</item>
        /// <item>a request task of its bundle the person cannot see that has implementation tasks of its own, below its
        /// target state: a bundle is moved as a whole, so it would either be changed or left behind, splitting the bundle.
        /// A request task without implementation tasks of its own follows the bundle in its state instead, see
        /// <see cref="HiddenFollowersOf"/>.</item>
        /// </list>
        /// Request tasks and approvals the loaded ticket leaves out count as not visible; the stored ticket decides.
        /// </summary>
        /// <param name="reqTask">Loaded request task to promote.</param>
        /// <param name="storedTicket">Stored ticket with all tasks; null if not read, then the loaded tasks are complete.</param>
        /// <param name="targetStateOf">State a request task of the bundle is moved into, the request task itself included.</param>
        /// <param name="exclusiveVisibilityGroupIds">Exclusive visibility groups of the workflow, see <see cref="PrepareVisibilityCheck"/>.</param>
        private bool ChangesBeyondCaller(WfReqTask reqTask, WfTicket? storedTicket, Func<WfReqTask, int> targetStateOf,
            HashSet<int> exclusiveVisibilityGroupIds)
        {
            if (!PromotesOnlyVisibleTasks)
            {
                return false;
            }
            if (DecidesHiddenApproval(reqTask, storedTicket, targetStateOf(reqTask), exclusiveVisibilityGroupIds))
            {
                return true;
            }
            List<WfReqTask> ticketTasks = storedTicket != null && storedTicket.Tasks.Count > 0 ? storedTicket.Tasks : ActTicket.Tasks;
            return GetBundledRequestTasks(ticketTasks, reqTask, userConfig.ReqConsiderBundling)
                .Where(bundledTask => bundledTask.Id != reqTask.Id)
                .Any(bundledTask => BundledTaskChangesBeyondCaller(bundledTask, ActTicket.Tasks.FirstOrDefault(task => task.Id == bundledTask.Id),
                    storedTicket, targetStateOf, exclusiveVisibilityGroupIds));
        }

        /// <summary>
        /// Whether moving the bundle changes a request task of it, or one of its approvals, the person cannot see. A request
        /// task the person cannot see without implementation tasks of its own only follows in its state; its pending
        /// approvals would still be decided.
        /// </summary>
        /// <param name="storedTask">The request task of the bundle as stored, or as loaded if the stored ticket was not read.</param>
        /// <param name="loadedTask">The request task as loaded; null if the loaded ticket leaves it out.</param>
        /// <param name="storedTicket">Stored ticket; null if not read.</param>
        /// <param name="targetStateOf">State a request task of the bundle is moved into.</param>
        /// <param name="exclusiveVisibilityGroupIds">Exclusive visibility groups of the workflow.</param>
        private bool BundledTaskChangesBeyondCaller(WfReqTask storedTask, WfReqTask? loadedTask, WfTicket? storedTicket,
            Func<WfReqTask, int> targetStateOf, HashSet<int> exclusiveVisibilityGroupIds)
        {
            WfReqTask bundledTask = loadedTask ?? storedTask;
            int targetStateId = targetStateOf(bundledTask);
            bool decidesApprovals = PendingApprovalsToDecide(bundledTask, storedTicket, targetStateId).Count > 0;
            if (bundledTask.StateId >= targetStateId && !decidesApprovals)
            {
                return false;
            }
            if (loadedTask != null && IsReqTaskVisibleForPromotion(loadedTask, exclusiveVisibilityGroupIds))
            {
                return DecidesHiddenApproval(loadedTask, storedTicket, targetStateId, exclusiveVisibilityGroupIds);
            }
            return decidesApprovals || !OnlyFollowsItsBundle(bundledTask, storedTicket);
        }

        /// <summary>
        /// Whether a request task only follows its bundle: it has no implementation tasks of its own, loaded or stored, as the
        /// first request task of the bundle holds them, see <see cref="CreateMergedBundleRequestTask"/>.
        /// </summary>
        private static bool OnlyFollowsItsBundle(WfReqTask reqTask, WfTicket? storedTicket)
        {
            return AllImplTasksOf(reqTask, storedTicket).Count == 0;
        }

        /// <summary>
        /// Request tasks of a bundle the acting person cannot see that follow the bundle, see <see cref="HiddenFollowersOf"/>.
        /// </summary>
        /// <param name="Tasks">The loaded request tasks, and copies of the stored ones the loaded ticket leaves out.</param>
        /// <param name="StoredTicket">Stored ticket they were taken from; null if not read.</param>
        private sealed record HiddenFollowers(List<WfReqTask> Tasks, WfTicket? StoredTicket)
        {
            public static HiddenFollowers None => new([], null);

            public bool Contains(long reqTaskId) => Tasks.Exists(task => task.Id == reqTaskId);
        }

        /// <summary>
        /// The request tasks of the bundle of the given one that follow it without the user of the handler seeing them; they
        /// follow in their state only (see <see cref="FollowHiddenBundleTasks"/>), so neither the user becomes their handler
        /// nor are their approvals decided:
        /// <list type="bullet">
        /// <item>For a promotion by a person (see <see cref="PromotesOnlyVisibleTasks"/>), those the person cannot see that
        /// have no implementation tasks of their own (see <see cref="OnlyFollowsItsBundle"/>); <see cref="ChangesBeyondCaller"/>
        /// refuses the promotion if it would decide one of their approvals.</item>
        /// <item>For jobs and the actions of state events, which move all tasks, those the loaded ticket leaves out, as the UI
        /// loads only what its user may see (see <see cref="LoadsNarrowedTickets"/>); the loaded ones are moved as before.
        /// Their pending approvals stay pending until someone who sees them, or the middleware, moves the bundle on.</item>
        /// </list>
        /// Taken before the bundle moves.
        /// </summary>
        /// <param name="reqTask">Loaded request task the bundle follows.</param>
        /// <param name="storedTicket">Stored ticket with all tasks; null if not read, then the loaded tasks are complete.</param>
        /// <returns>The loaded request tasks the person cannot see, and copies of the stored ones the loaded ticket leaves
        /// out, so that the stored ticket keeps their state before the change for the change history.</returns>
        private async Task<List<WfReqTask>> HiddenFollowersOf(WfReqTask reqTask, WfTicket? storedTicket)
        {
            if (!MayHaveHiddenFollowers(reqTask))
            {
                return [];
            }
            if (!PromotesOnlyVisibleTasks)
            {
                return storedTicket == null ? [] : [.. GetBundledRequestTasks(storedTicket.Tasks, reqTask, true)
                    .Where(task => task.Id != reqTask.Id && !ActTicket.Tasks.Exists(loadedTask => loadedTask.Id == task.Id))
                    .Select(task => new WfReqTask(task))];
            }
            HashSet<int> exclusiveVisibilityGroupIds = await PrepareVisibilityCheck(GetBundledRequestTasks(reqTask));
            List<WfReqTask> ticketTasks = storedTicket != null && storedTicket.Tasks.Count > 0 ? storedTicket.Tasks : ActTicket.Tasks;
            List<WfReqTask> followers = [];
            foreach (WfReqTask storedTask in GetBundledRequestTasks(ticketTasks, reqTask, true).Where(task => task.Id != reqTask.Id))
            {
                WfReqTask? loadedTask = ActTicket.Tasks.FirstOrDefault(task => task.Id == storedTask.Id);
                bool hidden = loadedTask == null || !IsReqTaskVisibleForPromotion(loadedTask, exclusiveVisibilityGroupIds);
                if (hidden && OnlyFollowsItsBundle(loadedTask ?? storedTask, storedTicket))
                {
                    followers.Add(loadedTask ?? new WfReqTask(storedTask));
                }
            }
            return followers;
        }

        /// <summary>
        /// Whether the request task may have request tasks of its bundle that follow it hidden, see <see cref="HiddenFollowersOf"/>:
        /// it belongs to a bundle, and a person promotes or the loaded ticket may leave out request tasks.
        /// </summary>
        private bool MayHaveHiddenFollowers(WfReqTask reqTask)
        {
            return (PromotesOnlyVisibleTasks || LoadsNarrowedTickets) && userConfig.ReqConsiderBundling
                && !string.IsNullOrWhiteSpace(reqTask.GetAddInfoValue(AdditionalInfoKeys.FlowBundleId));
        }

        /// <summary>Reads the stored ticket and takes the request tasks that follow the given one hidden, see <see cref="HiddenFollowersOf"/>.</summary>
        private async Task<HiddenFollowers> LoadHiddenFollowers(WfReqTask reqTask)
        {
            if (!MayHaveHiddenFollowers(reqTask))
            {
                return HiddenFollowers.None;
            }
            WfTicket? storedTicket = await LoadStoredTicketForCallerScope();
            return new(await HiddenFollowersOf(reqTask, storedTicket), storedTicket);
        }

        /// <summary>Lets the hidden followers of a request task follow it into the given state, see <see cref="FollowHiddenBundleTasks"/>.</summary>
        private async Task FollowHiddenBundleTasks(HiddenFollowers followers, WfReqTask reqTask, int stateId)
        {
            await FollowHiddenBundleTasks(followers.Tasks, reqTask, _ => stateId, followers.StoredTicket);
        }

        /// <summary>
        /// Moves request tasks the acting person cannot see that follow a request task of their bundle (see
        /// <see cref="HiddenFollowersOf"/>) into their target state, if they are below it: only their state, and start and
        /// stop taken over from the request task where they have none. Their handler and their approvals stay as they are.
        /// </summary>
        /// <param name="followers">The following request tasks.</param>
        /// <param name="reqTask">The request task they follow.</param>
        /// <param name="targetStateOf">State a following request task is moved into.</param>
        /// <param name="storedTicket">Stored ticket, for the change history; null to read it.</param>
        /// <param name="triggerActions">Whether the state actions of the following request tasks are executed.</param>
        /// <param name="placeholderData">Placeholder values of the notifications of the state changes.</param>
        private async Task FollowHiddenBundleTasks(IEnumerable<WfReqTask> followers, WfReqTask reqTask, Func<WfReqTask, int> targetStateOf,
            WfTicket? storedTicket, bool triggerActions = true, NotificationPlaceholderData? placeholderData = null)
        {
            foreach (WfReqTask follower in followers)
            {
                int targetStateId = targetStateOf(follower);
                if (follower.StateId >= targetStateId)
                {
                    continue;
                }
                Log.WriteDebug(kCallerScopeLogTitle, $"Request task {follower.Id}, which the acting user cannot see, follows request task {reqTask.Id} " +
                    $"of its bundle from state {follower.StateId} to {targetStateId}.");
                follower.StateId = targetStateId;
                follower.Start ??= reqTask.Start;
                follower.Stop ??= reqTask.Stop;
                StateMatrix? followerMatrix = stateMatrixDict.Matrices.TryGetValue(follower.TaskType, out StateMatrix? configuredMatrix) ? configuredMatrix : null;
                await PersistReqTaskState(follower, followerMatrix, triggerActions, storedTicket, placeholderData);
                SyncActTicketFromReqTask(follower);
            }
        }

        /// <summary>
        /// Lets the request tasks the acting person cannot see follow the request tasks of their bundles the promotion of the
        /// ticket moved, into the state the target state of the ticket maps to for them, see <see cref="HiddenFollowersOf"/>.
        /// </summary>
        /// <param name="movedTasks">Request tasks the promotion moved.</param>
        /// <param name="ticketTargetStateId">Target state of the ticket.</param>
        /// <param name="storedTicket">Stored ticket with all tasks; null if not read.</param>
        /// <returns>The following request tasks.</returns>
        private async Task<List<WfReqTask>> FollowHiddenBundleTasksOfTicket(List<WfReqTask> movedTasks, int ticketTargetStateId, WfTicket? storedTicket)
        {
            List<WfReqTask> followers = [];
            foreach (WfReqTask movedTask in movedTasks)
            {
                List<WfReqTask> newFollowers = [.. (await HiddenFollowersOf(movedTask, storedTicket))
                    .Where(follower => !followers.Exists(task => task.Id == follower.Id))];
                await FollowHiddenBundleTasks(newFollowers, movedTask, follower => ReqTaskTargetOf(follower, ticketTargetStateId), storedTicket);
                followers.AddRange(newFollowers);
            }
            return followers;
        }

        /// <summary>
        /// Whether moving the request task into the target state decides a pending approval the person cannot see: one in a
        /// state of another group, or one the loaded ticket leaves out.
        /// </summary>
        private bool DecidesHiddenApproval(WfReqTask reqTask, WfTicket? storedTicket, int targetStateId, HashSet<int> exclusiveVisibilityGroupIds)
        {
            StateMatrix reqTaskMatrix = ReqTaskMatrixOf(reqTask);
            HashSet<long> loadedIds = [.. reqTask.Approvals.Select(approval => approval.Id)];
            return PendingApprovalsToDecide(reqTask, storedTicket, targetStateId)
                .Any(approval => !loadedIds.Contains(approval.Id) || !CanViewApproval(approval, reqTaskMatrix, exclusiveVisibilityGroupIds));
        }

        /// <summary>
        /// The pending approvals a promotion decides when it moves the request task into the target state, or keeps it in a
        /// higher state of its own, see <see cref="GetApprovalsToUpdate(IEnumerable{WfApproval}, StateMatrix, int)"/>: the
        /// loaded ones and the stored ones the loaded ticket leaves out.
        /// </summary>
        private List<WfApproval> PendingApprovalsToDecide(WfReqTask reqTask, WfTicket? storedTicket, int targetStateId)
        {
            StateMatrix reqTaskMatrix = ReqTaskMatrixOf(reqTask);
            HashSet<long> loadedIds = [.. reqTask.Approvals.Select(approval => approval.Id)];
            IEnumerable<WfApproval> storedApprovals = StoredVersion(storedTicket, reqTask)?.Approvals.Where(approval => !loadedIds.Contains(approval.Id)) ?? [];
            return GetApprovalsToUpdate([.. reqTask.Approvals, .. storedApprovals], reqTaskMatrix, Math.Max(reqTask.StateId, targetStateId));
        }

        /// <summary>
        /// Whether a promotion by a person may not move the request task with its bundle into the target state, as it would
        /// change something the person cannot see, see <see cref="ChangesBeyondCaller"/>. The person is told.
        /// </summary>
        /// <param name="reqTask">Loaded request task to promote.</param>
        /// <param name="targetStateId">Target state of the request task, which its bundle follows.</param>
        /// <returns>True if the promotion is refused.</returns>
        private async Task<bool> RefusesPromotionBeyondCaller(WfReqTask reqTask, int targetStateId)
        {
            if (!PromotesOnlyVisibleTasks)
            {
                return false;
            }
            WfTicket? storedTicket = await LoadStoredTicketForCallerScope();
            HashSet<int> exclusiveVisibilityGroupIds = await PrepareVisibilityCheck(GetBundledRequestTasks(reqTask));
            if (!ChangesBeyondCaller(reqTask, storedTicket, _ => targetStateId, exclusiveVisibilityGroupIds)
                && !UpgradesHiddenImplTasks(reqTask, storedTicket, targetStateId, exclusiveVisibilityGroupIds))
            {
                return false;
            }
            Log.WriteInfo(kCallerScopeLogTitle, $"Request task {reqTask.Id} is not promoted to state {targetStateId}: it would change a request " +
                "task of its bundle, an implementation task or an approval the acting user cannot see.");
            ReportNothingToPromote(WfObjectScopes.RequestTask, reqTask.Id, kPromotionBeyondCallerTextKey);
            return true;
        }

        /// <summary>
        /// Whether a promotion by a person may not move the implementation task into the target state, as its request task
        /// follows it with its bundle (see <see cref="PersistActImplTaskStateAndCascade"/>) and that would change something the
        /// person cannot see, see <see cref="ChangesBeyondCaller"/>. Expects the request task of the implementation task as
        /// active request task. The person is told.
        /// </summary>
        /// <param name="implTask">Implementation task to promote.</param>
        /// <param name="targetStateId">Target state of the implementation task.</param>
        /// <returns>True if the promotion is refused.</returns>
        private async Task<bool> RefusesImplTaskPromotionBeyondCaller(WfImplTask implTask, int targetStateId)
        {
            if (!PromotesOnlyVisibleTasks)
            {
                return false;
            }
            WfTicket? storedTicket = await LoadStoredTicketForCallerScope();
            HashSet<int> exclusiveVisibilityGroupIds = await PrepareVisibilityCheck(GetBundledRequestTasks(ActReqTask));
            if (!ImplTasksPromotionChangesBeyondCaller(ActReqTask, [implTask.Id], targetStateId, storedTicket, exclusiveVisibilityGroupIds))
            {
                return false;
            }
            Log.WriteInfo(kCallerScopeLogTitle, $"Implementation task {implTask.Id} is not promoted to state {targetStateId}: its request task " +
                $"{ActReqTask.Id} would change a request task of its bundle or an approval the acting user cannot see.");
            ReportNothingToPromote(WfObjectScopes.ImplementationTask, implTask.Id, kPromotionBeyondCallerTextKey);
            return true;
        }

        /// <summary>
        /// Whether a promotion of the request task in the planning would write an implementation task the person cannot see:
        /// there the implementation tasks of the request task and of the request tasks of its bundle follow their request
        /// task up to its state (see <see cref="UpgradeImplTaskStatesToReqTask"/>), also of a request task of the bundle
        /// already further along.
        /// </summary>
        /// <param name="reqTask">Loaded request task to promote.</param>
        /// <param name="storedTicket">Stored ticket with all tasks; null if not read, then the loaded tasks are complete.</param>
        /// <param name="targetStateId">Target state of the request task, which its bundle follows.</param>
        /// <param name="exclusiveVisibilityGroupIds">Exclusive visibility groups of the workflow.</param>
        private bool UpgradesHiddenImplTasks(WfReqTask reqTask, WfTicket? storedTicket, int targetStateId, HashSet<int> exclusiveVisibilityGroupIds)
        {
            if (Phase != WorkflowPhases.planning)
            {
                return false;
            }
            List<WfReqTask> ticketTasks = storedTicket != null && storedTicket.Tasks.Count > 0 ? storedTicket.Tasks : ActTicket.Tasks;
            List<WfReqTask> bundledTasks = [reqTask, .. GetBundledRequestTasks(ticketTasks, reqTask, userConfig.ReqConsiderBundling)
                .Where(task => task.Id != reqTask.Id)];
            return bundledTasks.Any(bundledTask => WritesHiddenImplTask(bundledTask, storedTicket, exclusiveVisibilityGroupIds,
                implTask => implTask.StateId < Math.Max(bundledTask.StateId, targetStateId)));
        }

        /// <summary>
        /// Whether a person deciding the active approval of the active request task would write an implementation task the
        /// person cannot see: the request task follows its approvals and all its implementation tasks are set to its state,
        /// see <see cref="UpdateActReqTaskStateFromApprovals"/>. The person is told.
        /// </summary>
        /// <param name="approval">The active approval.</param>
        /// <param name="targetStateId">State the approval is set to.</param>
        /// <returns>True if the decision is refused.</returns>
        private async Task<bool> RefusesApprovalBeyondCaller(WfApproval approval, int targetStateId)
        {
            if (!PromotesOnlyVisibleTasks)
            {
                return false;
            }
            WfTicket? storedTicket = await LoadStoredTicketForCallerScope();
            List<int> approvalStates = [.. ActReqTask.Approvals.Select(candidate => candidate.Id == approval.Id ? targetStateId : candidate.StateId)];
            int derivedStateId = approvalStates.Count > 0 ? ActStateMatrix.getDerivedStateFromSubStates(approvalStates) : ActReqTask.StateId;
            int reqTaskStateId = Math.Max(derivedStateId, ActReqTask.StateId);
            HashSet<int> exclusiveVisibilityGroupIds = await PrepareVisibilityCheck([ActReqTask]);
            if (!WritesHiddenImplTask(ActReqTask, storedTicket, exclusiveVisibilityGroupIds, implTask => implTask.StateId != reqTaskStateId))
            {
                return false;
            }
            Log.WriteInfo(kCallerScopeLogTitle, $"Approval {approval.Id} is not set to state {targetStateId}: request task {ActReqTask.Id} would " +
                "change an implementation task the acting user cannot see.");
            ReportNothingToPromote(WfObjectScopes.Approval, approval.Id, kPromotionBeyondCallerTextKey);
            return true;
        }

        /// <summary>
        /// Whether one of the implementation tasks of the request task that would be written is one the person cannot see:
        /// stored ones the loaded ticket leaves out count as not visible.
        /// </summary>
        /// <param name="reqTask">The request task, as loaded or as stored.</param>
        /// <param name="storedTicket">Stored ticket; null if not read.</param>
        /// <param name="exclusiveVisibilityGroupIds">Exclusive visibility groups of the workflow.</param>
        /// <param name="written">Whether an implementation task would be written.</param>
        private bool WritesHiddenImplTask(WfReqTask reqTask, WfTicket? storedTicket, HashSet<int> exclusiveVisibilityGroupIds, Func<WfImplTask, bool> written)
        {
            WfReqTask? loadedReqTask = ActTicket.Tasks.FirstOrDefault(task => task.Id == reqTask.Id);
            return AllImplTasksOf(loadedReqTask ?? reqTask, storedTicket)
                .Any(implTask => written(implTask) && IsHiddenImplTask(implTask, loadedReqTask, exclusiveVisibilityGroupIds));
        }

        /// <summary>Whether the person cannot see the implementation task: it is not loaded, or not visible.</summary>
        /// <param name="implTask">Implementation task, as loaded or as stored.</param>
        /// <param name="loadedReqTask">Its request task as loaded; null if the loaded ticket leaves it out.</param>
        /// <param name="exclusiveVisibilityGroupIds">Exclusive visibility groups of the workflow.</param>
        private bool IsHiddenImplTask(WfImplTask implTask, WfReqTask? loadedReqTask, HashSet<int> exclusiveVisibilityGroupIds)
        {
            WfImplTask? loadedImplTask = loadedReqTask?.ImplementationTasks.FirstOrDefault(loadedTask => loadedTask.Id == implTask.Id);
            return loadedImplTask == null || !IsImplTaskVisibleForPromotion(loadedImplTask, exclusiveVisibilityGroupIds);
        }

        /// <summary>
        /// The given implementation tasks of a request task a promotion may write in their state as they follow it: for a
        /// promotion by a person (see <see cref="PromotesOnlyVisibleTasks"/>) only those the person can see. The others keep
        /// their state, as in the UI, which does not load them; the predictable cases are refused beforehand, see
        /// <see cref="RefusesPromotionBeyondCaller"/> and <see cref="RefusesApprovalBeyondCaller"/>. Jobs and the actions of
        /// state events write all of them.
        /// </summary>
        /// <param name="reqTask">The request task.</param>
        /// <param name="implTasks">Its implementation tasks to write.</param>
        private async Task<List<WfImplTask>> ImplTasksWritableForCaller(WfReqTask reqTask, List<WfImplTask> implTasks)
        {
            if (!PromotesOnlyVisibleTasks || implTasks.Count == 0)
            {
                return implTasks;
            }
            HashSet<int> exclusiveVisibilityGroupIds = await PrepareVisibilityCheck([reqTask]);
            List<WfImplTask> writableTasks = [.. implTasks.Where(implTask => IsImplTaskVisibleForPromotion(implTask, exclusiveVisibilityGroupIds))];
            if (writableTasks.Count < implTasks.Count)
            {
                Log.WriteWarning(kCallerScopeLogTitle, $"Implementation tasks {string.Join(", ", implTasks.Except(writableTasks).Select(implTask => implTask.Id))} " +
                    $"of request task {reqTask.Id} keep their state: the acting user cannot see them.");
            }
            return writableTasks;
        }

        /// <summary>
        /// Whether promoting the given implementation tasks of the request task into the target state would change something
        /// the person cannot see, see <see cref="ChangesBeyondCaller"/>. The request task does not take the target state but
        /// follows its implementation tasks (see <see cref="ReqTaskStatesAfterImplTasksPromotion"/>), and the request tasks of
        /// its bundle follow it, see <see cref="UpdateReqTaskStatesFromActImplTask"/>. As each implementation task is persisted
        /// with this cascade before the next, every step is checked, in the state the request task reaches in it, which may
        /// be above or below the target state: a request task of the bundle may follow an intermediate state it would not
        /// follow the last one into, e.g. one below the finished states while the provisioning writes one of its tasks.
        /// </summary>
        /// <param name="reqTask">Loaded request task of the implementation tasks.</param>
        /// <param name="implTaskIds">Implementation tasks to promote, in the order they are promoted.</param>
        /// <param name="targetStateId">Target state of the implementation tasks.</param>
        /// <param name="storedTicket">Stored ticket with all tasks; null if not read, then the loaded tasks are complete.</param>
        /// <param name="exclusiveVisibilityGroupIds">Exclusive visibility groups of the workflow.</param>
        private bool ImplTasksPromotionChangesBeyondCaller(WfReqTask reqTask, List<long> implTaskIds, int targetStateId,
            WfTicket? storedTicket, HashSet<int> exclusiveVisibilityGroupIds)
        {
            if (!PromotesOnlyVisibleTasks || implTaskIds.Count == 0)
            {
                return false;
            }
            // Request tasks of the bundle only move up, so one judged in its state before the promotion changes in a step if
            // it is below the state of the step and does not pass a task the provisioning writes, or if it changed before.
            return ReqTaskStatesAfterImplTasksPromotion(reqTask, implTaskIds, targetStateId, storedTicket).Distinct()
                .Any(reqTaskStateId => ChangesBeyondCaller(reqTask, storedTicket, task => task.Id == reqTask.Id
                    || !FinishesBeforeItsWrittenTask(task, reqTaskStateId, storedTicket) ? reqTaskStateId : task.StateId, exclusiveVisibilityGroupIds));
        }

        /// <summary>
        /// The states the request task takes when the given implementation tasks are promoted into the target state one after
        /// the other, one per implementation task: after each it takes the state derived from all its implementation tasks
        /// (see <see cref="UpdateReqTaskStateFromImplTasks"/>), and the request tasks of its bundle and their pending approvals
        /// follow it. It derives with the state matrix of the promoted implementation task, as the promotion does.
        /// </summary>
        /// <param name="reqTask">Loaded request task of the implementation tasks.</param>
        /// <param name="implTaskIds">Implementation tasks to promote, in the order they are promoted.</param>
        /// <param name="targetStateId">Target state of the implementation tasks.</param>
        /// <param name="storedTicket">Stored ticket; null if not read.</param>
        private List<int> ReqTaskStatesAfterImplTasksPromotion(WfReqTask reqTask, List<long> implTaskIds, int targetStateId, WfTicket? storedTicket)
        {
            List<WfImplTask> implTasks = AllImplTasksOf(reqTask, storedTicket);
            Dictionary<long, int> implTaskStates = implTasks.ToDictionary(implTask => implTask.Id, implTask => implTask.StateId);
            int reqTaskStateId = reqTask.StateId;
            List<int> reqTaskStateIds = [];
            foreach (long implTaskId in implTaskIds)
            {
                implTaskStates[implTaskId] = targetStateId;
                // the active implementation task may not be in the list of its request task yet
                StateMatrix implTaskMatrix = stateMatrixDict.Matrices.GetValueOrDefault(implTasks.Find(implTask => implTask.Id == implTaskId)?.TaskType ?? "")
                    ?? ActStateMatrix;
                int derivedStateId = implTaskMatrix.getDerivedStateFromSubStates([.. implTaskStates.Values]);
                if (!FinishesBeforeItsWrittenTask(reqTask, reqTaskStateId, derivedStateId, storedTicket))
                {
                    reqTaskStateId = derivedStateId;
                }
                reqTaskStateIds.Add(reqTaskStateId);
            }
            return reqTaskStateIds;
        }

        /// <summary>
        /// Whether a person may not move the active ticket into the state of the given object, as all its request tasks follow
        /// the ticket and that would change something the person cannot see, see <see cref="RefusesTicketPromotionBeyondCaller"/>.
        /// The one check of all entry points of the request phase that move an existing ticket with all its tasks: saving it
        /// in the request editor (see <see cref="SaveTicket"/>), promoting it (see <see cref="PromoteTicketAndTasks"/>) and
        /// its auto-forward (see <see cref="PromoteTicketAndFollowingTasks"/>). A ticket being created is not refused: its
        /// creator enters all its request tasks. On refusal nothing is written, and the active ticket holds the state it was
        /// read in.
        /// </summary>
        /// <param name="ticket">The ticket, holding the target state; usually the active ticket itself.</param>
        /// <returns>True if the promotion is refused.</returns>
        private async Task<bool> RefusesTicketWithTasksBeyondCaller(WfStatefulObject ticket)
        {
            if (AddTicketMode || ticket.StateChangedByCreation() || !await RefusesTicketPromotionBeyondCaller(ticket.StateId))
            {
                return false;
            }
            RestoreActTicketReadState(ActTicket.StateChanged() ? ActTicket.ChangedFrom() : ActTicket.StateId);
            return true;
        }

        /// <summary>
        /// Whether a person's promotion of the active ticket with all its request tasks may not move it into the target
        /// state: its request tasks follow the ticket (see <see cref="UpdateRequestTasksFromTicket"/>), so none can be left
        /// behind, and the promotion would change a request task the person cannot see, or decide a pending approval the
        /// person cannot see. The person is told.
        /// </summary>
        /// <param name="targetStateId">Target state of the ticket.</param>
        /// <returns>True if the promotion is refused.</returns>
        private async Task<bool> RefusesTicketPromotionBeyondCaller(int targetStateId)
        {
            if (!PromotesOnlyVisibleTasks)
            {
                return false;
            }
            WfTicket? storedTicket = await LoadStoredTicketForCallerScope();
            List<WfReqTask> ticketTasks = storedTicket != null && storedTicket.Tasks.Count > 0 ? storedTicket.Tasks : ActTicket.Tasks;
            HashSet<int> exclusiveVisibilityGroupIds = await PrepareVisibilityCheck(ActTicket.Tasks);
            if (!ticketTasks.Exists(storedTask => FollowingTaskChangesBeyondCaller(storedTask, ActTicket.Tasks.Find(task => task.Id == storedTask.Id),
                storedTicket, targetStateId, exclusiveVisibilityGroupIds)))
            {
                return false;
            }
            Log.WriteInfo(kCallerScopeLogTitle, $"Ticket {ActTicket.Id} is not promoted to state {targetStateId}: its request tasks would change a " +
                "request task or an approval the acting user cannot see.");
            ReportNothingToPromote(WfObjectScopes.Ticket, ActTicket.Id, kPromotionBeyondCallerTextKey);
            return true;
        }

        /// <summary>
        /// Whether a request task following its ticket into the target state changes something the person cannot see: the
        /// request task itself, if the person cannot see it, or a pending approval of it the person cannot see.
        /// </summary>
        /// <param name="storedTask">The request task as stored, or as loaded if the stored ticket was not read.</param>
        /// <param name="loadedTask">The request task as loaded; null if the loaded ticket leaves it out.</param>
        /// <param name="storedTicket">Stored ticket; null if not read.</param>
        /// <param name="ticketTargetStateId">Target state of the ticket.</param>
        /// <param name="exclusiveVisibilityGroupIds">Exclusive visibility groups of the workflow.</param>
        private bool FollowingTaskChangesBeyondCaller(WfReqTask storedTask, WfReqTask? loadedTask, WfTicket? storedTicket, int ticketTargetStateId,
            HashSet<int> exclusiveVisibilityGroupIds)
        {
            WfReqTask reqTask = loadedTask ?? storedTask;
            int targetStateId = ReqTaskTargetOf(reqTask, ticketTargetStateId);
            if (loadedTask != null && IsReqTaskVisibleForPromotion(loadedTask, exclusiveVisibilityGroupIds))
            {
                return DecidesHiddenApproval(loadedTask, storedTicket, targetStateId, exclusiveVisibilityGroupIds);
            }
            return reqTask.StateId < targetStateId || PendingApprovalsToDecide(reqTask, storedTicket, targetStateId).Count > 0;
        }

        /// <summary>
        /// Reads the stored active ticket for the check of the caller's scope; null if there is no database access or it
        /// cannot be read (the read reports its failure itself), then the loaded tasks decide.
        /// </summary>
        private async Task<WfTicket?> LoadStoredTicketForCallerScope()
        {
            return dbAcc != null ? await dbAcc.LoadPreviousTicket(ActTicket.Id) : null;
        }

        /// <summary>The state matrix of the task type of the request task; the active one for an unknown task type.</summary>
        private StateMatrix ReqTaskMatrixOf(WfReqTask reqTask)
        {
            return stateMatrixDict.Matrices.GetValueOrDefault(reqTask.TaskType) ?? ActStateMatrix;
        }
    }
}
