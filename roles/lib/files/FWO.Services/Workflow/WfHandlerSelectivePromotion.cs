using FWO.Data.Workflow;
using FWO.Logging;
using System.Collections.Frozen;

namespace FWO.Services.Workflow
{
    /// <summary>
    /// Promotion of a part of the tasks of a ticket or request task: only the tasks the acting user can see, and with the
    /// task selection <see cref="AutoPromoteTaskSelection.Manual"/> only the tasks a person implements. The objects above the
    /// promoted tasks follow their tasks, so a ticket with tasks left behind does not reach the requested state yet.
    /// </summary>
    public partial class WfHandler
    {
        private const string kSelectivePromotionLogTitle = "Selective promotion";

        /// <summary>Text key of the message that no task could be promoted.</summary>
        public const string kNoTasksToPromoteTextKey = "no_tasks_to_promote";

        private static readonly FrozenSet<long> kNoReleasedImplTaskIds = FrozenSet<long>.Empty;

        /// <summary>
        /// Whether the handler acts for a calling user although it runs in the system context, as the middleware does for a
        /// workflow action a user triggered. Promotions of several tasks then only move the tasks this user can see.
        /// </summary>
        public bool ActsForCaller { get; set; }

        /// <summary>
        /// Resolves the groups of the calling user where the handler does not know them, e.g. in the middleware, whose token
        /// does not carry them. Only called if a task in question is assigned to a group.
        /// </summary>
        public Func<Task<List<string>>>? CallerGroupResolver { get; set; }

        private bool callerGroupsResolved;

        /// <summary>Number of state event actions running, see <see cref="BeginStateEventActions"/>.</summary>
        private int stateEventActionDepth;

        /// <summary>
        /// Whether promotions of several tasks only move the tasks the acting user can see: in visibility based workflows,
        /// for a user working in the UI and for a user whose action the middleware executes. Jobs without a calling user
        /// move all tasks. Only what the user does directly is narrowed, a promotion or a button: the actions of the state
        /// events following it, e.g. a chain of auto-forwards, move all tasks, as the user cannot see the tasks in states
        /// of other groups and the chain would otherwise stop there; in the UI, which loads only what its user may see, the
        /// request tasks of a bundle it leaves out follow in their state, see <see cref="HiddenFollowersOf"/>. Nor does the
        /// user change anything else the user cannot
        /// see: a bundle of request tasks is moved as a whole, and moving a request task decides its pending approvals, see
        /// <see cref="ChangesBeyondCaller"/>. Only the request tasks of a bundle without implementation tasks of their own
        /// follow it also where the user cannot see them, in their state only, see <see cref="HiddenFollowersOf"/>.
        /// </summary>
        private bool PromotesOnlyVisibleTasks => userConfig.ReqVisibilityBased && ActsDirectlyForPerson;

        /// <summary>
        /// Whether the promotion is done directly by a person, in the UI or by a button the middleware executes for the
        /// user, and not by a job or the actions of a state event.
        /// </summary>
        private bool ActsDirectlyForPerson => (!SystemContext || ActsForCaller) && stateEventActionDepth == 0;

        /// <summary>
        /// Whether a promotion by a person leaves an implementation task to the provisioning, as it is writing the task
        /// (see <see cref="IsBeingImplementedAutomatically"/>). Only from the implementation phase on: a planner works on
        /// the tasks of a request task sent back to the planning, even if they still carry a mark.
        /// </summary>
        private bool IsLeftToTheProvisioning(WfImplTask implTask) => Phase >= WorkflowPhases.implementation && ActsDirectlyForPerson
            && IsBeingImplementedAutomatically(implTask);

        /// <summary>
        /// Marks the actions of a state event (e.g. on set, on leave) as running until the returned scope is disposed:
        /// they follow from a state change, not from the user directly, see <see cref="PromotesOnlyVisibleTasks"/>.
        /// </summary>
        /// <returns>The scope; disposing it ends the actions of the event.</returns>
        public IDisposable BeginStateEventActions()
        {
            ++stateEventActionDepth;
            return new StateEventActionScope(this);
        }

        private sealed class StateEventActionScope(WfHandler wfHandler) : IDisposable
        {
            private bool disposed;

            public void Dispose()
            {
                if (!disposed)
                {
                    disposed = true;
                    --wfHandler.stateEventActionDepth;
                }
            }
        }

        /// <summary>
        /// Promotion of the tasks of the active ticket.
        /// </summary>
        /// <param name="TargetStateId">Requested ticket state.</param>
        /// <param name="ReadStateId">State the ticket was read in.</param>
        /// <param name="Comment">Comment of the promotion, also written to approvals decided by it.</param>
        /// <param name="StoredTicket">Ticket as stored before the promotion, with all its request tasks; null if not read.</param>
        private sealed record TicketPromotionRequest(int TargetStateId, int ReadStateId, string? Comment, WfTicket? StoredTicket);

        /// <summary>
        /// Tasks the provisioning implements without a person: implementation tasks written to a firewall and request tasks
        /// handed to an external ticket system as a whole.
        /// </summary>
        /// <param name="ImplTaskIds">Implementation tasks written to a firewall.</param>
        /// <param name="ReqTaskIds">Request tasks handed to an external ticket system.</param>
        private sealed record AutomaticProvisioning(FrozenSet<long> ImplTaskIds, FrozenSet<long> ReqTaskIds)
        {
            /// <param name="workList">Work list of the tasks.</param>
            /// <param name="markedImplTaskIds">Implementation tasks the provisioning is writing, by their mark.</param>
            public static AutomaticProvisioning Of(ProvisioningWorkList workList, IEnumerable<long> markedImplTaskIds)
            {
                FrozenSet<long> implTaskIds = workList.Items
                    .Where(item => item.Way == ProvisioningWay.FirewallWrite && item.ImplTask != null)
                    .Select(item => item.ImplTask!.Id)
                    .Concat(markedImplTaskIds)
                    .ToFrozenSet();
                FrozenSet<long> reqTaskIds = workList.Items
                    .Where(item => item.Way == ProvisioningWay.ExternalTicketSystem)
                    .Select(item => item.ReqTask.Id)
                    .ToFrozenSet();
                return new(implTaskIds, reqTaskIds);
            }
        }

        /// <summary>
        /// Auto-forward with the task selection <see cref="AutoPromoteTaskSelection.Manual"/>: promotes the tasks of a ticket
        /// or request task a person implements into the target state; the request tasks and the ticket follow their tasks.
        /// The object has to have passed the approval, e.g. be in the state "approved": whether a task is implemented by a
        /// person is decided by its state, not by the phase of the handler, as the actions of a state may run in a handler
        /// of another phase, e.g. of the approval or of the provisioning.
        /// </summary>
        /// <param name="statefulObject">Ticket or request task.</param>
        /// <param name="scope">Scope of the object.</param>
        /// <param name="toStateId">Target state of the tasks; the selection needs a fixed one.</param>
        /// <returns>True if a task was promoted.</returns>
        private async Task<bool> AutoPromoteManualTasks(WfStatefulObject statefulObject, WfObjectScopes scope, int? toStateId)
        {
            bool supportedScope = scope == WfObjectScopes.Ticket || scope == WfObjectScopes.RequestTask;
            if (toStateId == null || !supportedScope || statefulObject.StateId < ApprovalEndStateOf(statefulObject))
            {
                Log.WriteWarning(kSelectivePromotionLogTitle, "The task selection \"manual\" needs a fixed target state, the scope ticket or " +
                    $"request task and an object past the approval; {scope} {GetStatefulObjectId(statefulObject)} in state {statefulObject.StateId} is not promoted.");
                return false;
            }

            if (scope == WfObjectScopes.Ticket)
            {
                SetTicketEnv((WfTicket)statefulObject);
                statefulObject.StateId = toStateId.Value;
                return await PromoteTasksAndTicket(statefulObject, AutoPromoteTaskSelection.Manual);
            }
            return await PromoteManualTasksOfRequestTask((WfReqTask)statefulObject, toStateId.Value);
        }

        /// <summary>
        /// The end state of the approval an object of the auto-forward has to have reached: of the matrix of its task type
        /// for a request task, otherwise of the ticket matrix. A request task of an unknown task type is held to the ticket
        /// matrix.
        /// </summary>
        private int ApprovalEndStateOf(WfStatefulObject statefulObject)
        {
            return statefulObject is WfReqTask reqTask && stateMatrixDict.Matrices.TryGetValue(reqTask.TaskType, out StateMatrix? reqTaskMatrix)
                ? reqTaskMatrix.ApprovalLowestEndState
                : MasterStateMatrix.ApprovalLowestEndState;
        }

        /// <summary>
        /// Promotes the tasks of a request task a person implements, and those of the request tasks bundled with it, so
        /// that the bundle stays together; the request tasks and the ticket follow. A failure, e.g. as the device specific
        /// settings cannot be read, is reported like in the ticket scope and promotes nothing, so that the other actions of
        /// the state still run.
        /// </summary>
        private async Task<bool> PromoteManualTasksOfRequestTask(WfReqTask reqTask, int targetStateId)
        {
            SetReqTaskEnv(reqTask);
            WfReqTask ticketTask = ActTicket.Tasks.FirstOrDefault(task => task.Id == reqTask.Id) ?? reqTask;
            ManualPromotion promotion;
            try
            {
                promotion = await PromoteManuallyImplementedTasks(GetBundledRequestTasks(ticketTask), targetStateId, false);
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, userConfig.GetText("promote_task"), "", true);
                return false;
            }
            if (promotion.PromotedCount == 0)
            {
                ReportNothingToPromote(WfObjectScopes.RequestTask, reqTask.Id, promotion.NothingPromotedTextKey);
                return false;
            }
            await UpdateActTicketStateFromReqTasks();
            return true;
        }

        /// <summary>
        /// Promotes the tasks of the active ticket a person implements; the request tasks and the ticket follow.
        /// </summary>
        private async Task<bool> PromoteManualTasksOfActTicket(TicketPromotionRequest request)
        {
            // the ticket follows its tasks, so the requested state it may already hold is dropped
            RestoreActTicketReadState(request.ReadStateId);
            ManualPromotion promotion = await PromoteManuallyImplementedTasks([.. ActTicket.Tasks], request.TargetStateId, true, request.Comment);
            if (promotion.PromotedCount == 0)
            {
                ReportNothingToPromote(WfObjectScopes.Ticket, ActTicket.Id, promotion.NothingPromotedTextKey);
                return false;
            }
            await UpdateActTicketStateFromReqTasks();
            return true;
        }

        /// <summary>
        /// Promotes the request tasks of the active ticket the acting user can see, with their approvals, and then the ticket:
        /// into the requested state if no request task is left behind, otherwise into the state derived from its request tasks.
        /// A request task with open implementation tasks the user may not promote, as the user does not see them or the
        /// provisioning is writing them, is not set to the target state: in the planning phase only the other implementation
        /// tasks are promoted and it follows all of them, see <see cref="PromoteLoadedImplTasks"/>; it counts as left behind.
        /// So does a request task of its bundle without implementation tasks of its own, see <see cref="FollowsItsBundle"/>.
        /// A request task that would change a request task of its bundle or an approval the user cannot see is not moved at
        /// all, see <see cref="ChangesBeyondCaller"/>; the request tasks of its bundle the user cannot see without
        /// implementation tasks of their own follow it, see <see cref="HiddenFollowersOf"/>.
        /// </summary>
        private async Task<bool> PromoteVisibleTasksAndActTicket(TicketPromotionRequest request)
        {
            List<WfReqTask> visibleTasks = await GetVisibleRequestTasks(ActTicket.Tasks);
            HashSet<int> exclusiveVisibilityGroupIds = await PrepareVisibilityCheck(visibleTasks);
            // what would change a request task or an approval the user cannot see is held back, also through its implementation tasks
            HashSet<long> promotableInPartTaskIds = GetTaskIdsPromotedInPart(request.StoredTicket, visibleTasks, request.TargetStateId, exclusiveVisibilityGroupIds);
            List<WfReqTask> movableTasks = [.. visibleTasks.Where(reqTask => !TicketPromotionChangesBeyondCaller(reqTask,
                promotableInPartTaskIds.Contains(reqTask.Id), request, exclusiveVisibilityGroupIds))];
            if (movableTasks.Count == 0 && ActTicket.Tasks.Count > 0)
            {
                ReportNothingPromotedInActTicket(request, visibleTasks.Count > 0 ? kPromotionBeyondCallerTextKey : kNoTasksToPromoteTextKey);
                return false;
            }
            HashSet<long> partlyPromotableTaskIds = GetTaskIdsPromotedInPart(request.StoredTicket, movableTasks, request.TargetStateId, exclusiveVisibilityGroupIds);
            List<WfReqTask> tasksToPromote = [.. movableTasks.Where(reqTask => !partlyPromotableTaskIds.Contains(reqTask.Id))];
            List<WfReqTask> partlyPromotableTasks = [.. movableTasks.Where(reqTask => partlyPromotableTaskIds.Contains(reqTask.Id))];

            // the request tasks promoted with the ticket in the planning phase are planned by the user
            HashSet<long> promotedTaskIds = [.. tasksToPromote.Where(reqTask => reqTask.StateId < ReqTaskTargetOf(reqTask, request.TargetStateId))
                .Select(reqTask => reqTask.Id)];
            await UpdateRequestTasksFromTicket(targetTicketStateId: request.TargetStateId, approvalComment: request.Comment,
                storedTicket: request.StoredTicket, requestTasksToUpdate: tasksToPromote);
            List<WfReqTask> followingTasks = await FollowHiddenBundleTasksOfTicket(tasksToPromote, request.TargetStateId, request.StoredTicket);
            await UpgradeImplTaskStatesToReqTasksInPlanning(tasksToPromote);
            HashSet<long> partlyPromotedTaskIds = await PromoteLoadedImplTasks(partlyPromotableTasks, request.TargetStateId, exclusiveVisibilityGroupIds);
            if (tasksToPromote.Count == 0 && partlyPromotableTasks.Count > 0 && partlyPromotedTaskIds.Count == 0)
            {
                ReportNothingPromotedInActTicket(request);
                return false;
            }
            // a request task whose implementation tasks the user promoted is planned by the user as well
            promotedTaskIds.UnionWith(partlyPromotedTaskIds);
            bool promoted = await PersistActTicketAfterTaskPromotion(request, [.. tasksToPromote, .. followingTasks]);
            // the request tasks are already stored in their new state, even if the ticket state was not
            await RecordPlanner(ActTicket.Tasks.Where(reqTask => promotedTaskIds.Contains(reqTask.Id)));
            return promoted;
        }

        /// <summary>
        /// Whether promoting the request task with the active ticket would change something the person cannot see, see
        /// <see cref="ChangesBeyondCaller"/>, in the state it ends up in: a request task promoted as a whole takes the state
        /// the target state of the ticket maps to for it; one promoted in part (see <see cref="GetTaskIdsPromotedInPart"/>)
        /// follows the implementation tasks promoted in the planning (see <see cref="PromoteLoadedImplTasks"/> and
        /// <see cref="ImplTasksPromotionChangesBeyondCaller"/>), and outside the planning nothing of it changes.
        /// </summary>
        /// <param name="reqTask">Loaded request task the acting user can see.</param>
        /// <param name="promotedInPart">Whether the request task is promoted in part.</param>
        /// <param name="request">The promotion.</param>
        /// <param name="exclusiveVisibilityGroupIds">Exclusive visibility groups of the workflow.</param>
        private bool TicketPromotionChangesBeyondCaller(WfReqTask reqTask, bool promotedInPart, TicketPromotionRequest request,
            HashSet<int> exclusiveVisibilityGroupIds)
        {
            if (!promotedInPart)
            {
                return ChangesBeyondCaller(reqTask, request.StoredTicket, task => ReqTaskTargetOf(task, request.TargetStateId), exclusiveVisibilityGroupIds);
            }
            if (Phase != WorkflowPhases.planning)
            {
                return false;
            }
            int implTaskTargetStateId = ReqTaskTargetOf(reqTask, request.TargetStateId);
            return ImplTasksPromotionChangesBeyondCaller(reqTask, ManualImplTaskIdsToPromote(reqTask, FrozenSet<long>.Empty, implTaskTargetStateId,
                exclusiveVisibilityGroupIds), implTaskTargetStateId, request.StoredTicket, exclusiveVisibilityGroupIds);
        }

        /// <summary>
        /// Tells the acting user that no task of the active ticket was promoted, and sets the ticket back to the state it
        /// was read in, as it holds the requested state already.
        /// </summary>
        /// <param name="request">The promotion.</param>
        /// <param name="textKey">Text key of the message, see <see cref="ReportNothingToPromote"/>.</param>
        private void ReportNothingPromotedInActTicket(TicketPromotionRequest request, string textKey = kNoTasksToPromoteTextKey)
        {
            RestoreActTicketReadState(request.ReadStateId);
            ReportNothingToPromote(WfObjectScopes.Ticket, ActTicket.Id, textKey);
        }

        /// <summary>
        /// Persists the ticket after its request tasks were promoted: in the requested state if all its request tasks were
        /// promoted, otherwise in the state derived from its request tasks.
        /// </summary>
        private async Task<bool> PersistActTicketAfterTaskPromotion(TicketPromotionRequest request, List<WfReqTask> promotedTasks)
        {
            List<long> leftBehindTaskIds = GetTaskIdsLeftBehind(request.StoredTicket, promotedTasks, request.TargetStateId);
            if (leftBehindTaskIds.Count == 0)
            {
                ActTicket.StateId = request.TargetStateId;
                return await UpdateActTicketState();
            }

            Log.WriteDebug(kSelectivePromotionLogTitle, $"Ticket {ActTicket.Id}: request tasks {string.Join(", ", leftBehindTaskIds)} " +
                "were not promoted, so the ticket follows its request tasks.");
            RestoreActTicketReadState(request.ReadStateId);
            await UpdateActTicketStateFromReqTasks();
            return true;
        }

        /// <summary>
        /// Gets the request tasks of the ticket that were not promoted and still lag behind the state the target state of
        /// the ticket maps to for them (see <see cref="ReqTaskTargetOf"/>): a task already there or finished in the phase,
        /// e.g. rejected, does not keep the ticket from its target state. The stored ticket is compared, as the active
        /// ticket of a user holds only the request tasks the user can see.
        /// </summary>
        private List<long> GetTaskIdsLeftBehind(WfTicket? storedTicket, List<WfReqTask> promotedTasks, int targetStateId)
        {
            HashSet<long> promotedTaskIds = [.. promotedTasks.Select(task => task.Id)];
            List<WfReqTask> allTasks = storedTicket != null && storedTicket.Tasks.Count > 0 ? storedTicket.Tasks : ActTicket.Tasks;
            return [.. allTasks.Where(task => !promotedTaskIds.Contains(task.Id) && LagsBehind(task, ReqTaskTargetOf(task, targetStateId)))
                .Select(task => task.Id)];
        }

        /// <summary>Whether a request task is below the target state and has not reached the end state of the phase.</summary>
        private bool LagsBehind(WfReqTask reqTask, int targetStateId)
        {
            return reqTask.StateId < targetStateId
                && !(stateMatrixDict.Matrices.TryGetValue(reqTask.TaskType, out StateMatrix? reqTaskMatrix) && reqTask.StateId >= reqTaskMatrix.LowestEndState);
        }

        /// <summary>
        /// Gets the request tasks with an implementation task below the target state that the promotion may not move: one
        /// the loaded ticket leaves out (see <see cref="AllImplTasksOf"/>), one the acting user does not see, or one the
        /// provisioning is writing. Set to the target state as a whole, they would pass it. Whether the provisioning is
        /// writing a task is decided by its stored version, as the page may have loaded it before it was marked or before
        /// the provisioning started, like in the promotion of a request task. A request task without implementation tasks
        /// that follows its bundle (see <see cref="FollowsItsBundle"/>) is held back as well. Each request task is judged by
        /// the state the target state of the ticket maps to for it (see <see cref="ReqTaskTargetOf"/>), as it is set to that
        /// state, not to the target state of the ticket.
        /// </summary>
        /// <param name="storedTicket">Stored ticket with all tasks; null if not read, then the loaded tasks are complete.</param>
        /// <param name="reqTasks">Loaded request tasks.</param>
        /// <param name="targetStateId">Target state of the ticket.</param>
        /// <param name="exclusiveVisibilityGroupIds">Exclusive visibility groups of the workflow, see <see cref="PrepareVisibilityCheck"/>.</param>
        private HashSet<long> GetTaskIdsPromotedInPart(WfTicket? storedTicket, List<WfReqTask> reqTasks, int targetStateId,
            HashSet<int> exclusiveVisibilityGroupIds)
        {
            HashSet<long> taskIds = [];
            foreach (WfReqTask reqTask in reqTasks)
            {
                int reqTaskTargetStateId = ReqTaskTargetOf(reqTask, targetStateId);
                HashSet<long> loadedIds = [.. reqTask.ImplementationTasks.Select(implTask => implTask.Id)];
                bool notMovable = AllImplTasksOf(reqTask, storedTicket).Any(implTask => implTask.StateId < reqTaskTargetStateId
                    && (!loadedIds.Contains(implTask.Id) || !IsImplTaskVisibleForPromotion(implTask, exclusiveVisibilityGroupIds)));
                if (notMovable || StoredImplTasksOf(reqTask, storedTicket)
                    .Any(implTask => implTask.StateId < reqTaskTargetStateId && IsLeftToTheProvisioning(implTask)))
                {
                    taskIds.Add(reqTask.Id);
                }
            }
            // a request task without implementation tasks is held back with the request task of its bundle holding them
            HashSet<long> movedTaskIds = [.. reqTasks.Where(reqTask => !taskIds.Contains(reqTask.Id)).Select(reqTask => reqTask.Id)];
            taskIds.UnionWith(reqTasks.Where(reqTask => !taskIds.Contains(reqTask.Id)
                && FollowsItsBundle(reqTask, storedTicket, bundledTask => ReqTaskTargetOf(bundledTask, targetStateId), movedTaskIds))
                .Select(reqTask => reqTask.Id));
            return taskIds;
        }

        /// <summary>
        /// Whether a request task without implementation tasks of its own follows its bundle instead of being promoted as a
        /// whole: with bundling, the first request task of a bundle holds the implementation tasks of all of them (see
        /// <see cref="CreateMergedBundleRequestTask"/>), and the others follow it (see <see cref="UpdateReqTaskStatesFromActImplTask"/>).
        /// It follows as long as another request task of its bundle has an implementation task below the target state that
        /// the promotion does not move with it, e.g. one the provisioning is writing: promoted on its own, it would pass the
        /// task that implements it. The stored ticket decides the bundle, as the loaded one may leave out tasks the user
        /// cannot see.
        /// </summary>
        /// <param name="reqTask">Loaded request task.</param>
        /// <param name="storedTicket">Stored ticket with all tasks; null if not read, then the loaded tasks are complete.</param>
        /// <param name="targetStateOf">Target state of a request task of the bundle, its implementation tasks are compared with.</param>
        /// <param name="movedTaskIds">Request tasks the promotion moves as a whole, together with the request task.</param>
        private bool FollowsItsBundle(WfReqTask reqTask, WfTicket? storedTicket, Func<WfReqTask, int> targetStateOf, IReadOnlySet<long> movedTaskIds)
        {
            if (AllImplTasksOf(reqTask, storedTicket).Count > 0)
            {
                return false;
            }
            List<WfReqTask> ticketTasks = storedTicket != null && storedTicket.Tasks.Count > 0 ? storedTicket.Tasks : ActTicket.Tasks;
            return GetBundledRequestTasks(ticketTasks, reqTask, userConfig.ReqConsiderBundling)
                .Where(bundledTask => bundledTask.Id != reqTask.Id && !movedTaskIds.Contains(bundledTask.Id))
                .Select(bundledTask => ActTicket.Tasks.FirstOrDefault(task => task.Id == bundledTask.Id) ?? bundledTask)
                .Any(bundledTask => AllImplTasksOf(bundledTask, storedTicket).Any(implTask => implTask.StateId < targetStateOf(bundledTask)));
        }

        /// <summary>The stored version of a loaded request task; null if the ticket was not read or the task is not stored.</summary>
        private static WfReqTask? StoredVersion(WfTicket? storedTicket, WfReqTask reqTask)
        {
            return storedTicket?.Tasks.FirstOrDefault(task => task.Id == reqTask.Id);
        }

        /// <summary>
        /// Promotes the loaded implementation tasks of the given request tasks the acting user can see, like the promotion
        /// of a whole request task does: only in the planning phase, into the state the request task derives from the
        /// target state of the ticket. Each request task follows all its implementation tasks, the loaded and the stored
        /// ones. In the other phases the promotion of the ticket leaves implementation tasks alone, so these request tasks
        /// keep following their implementation tasks unchanged. The provisioning writes tasks only from the implementation
        /// phase on, so none of the tasks promoted here is left to it.
        /// </summary>
        /// <returns>The ids of the request tasks with a promoted implementation task.</returns>
        private async Task<HashSet<long>> PromoteLoadedImplTasks(List<WfReqTask> reqTasks, int targetStateId, HashSet<int> exclusiveVisibilityGroupIds)
        {
            HashSet<long> promotedTaskIds = [];
            if (Phase != WorkflowPhases.planning)
            {
                if (reqTasks.Count > 0)
                {
                    Log.WriteDebug(kSelectivePromotionLogTitle, $"Request tasks {string.Join(", ", reqTasks.Select(reqTask => reqTask.Id))} have implementation " +
                        "tasks the promotion may not move; outside the planning they follow their implementation tasks unchanged.");
                }
                return promotedTaskIds;
            }
            foreach (WfReqTask reqTask in reqTasks.OrderBy(task => task.TaskNumber))
            {
                if (!stateMatrixDict.Matrices.TryGetValue(reqTask.TaskType, out StateMatrix? reqTaskMatrix))
                {
                    Log.WriteWarning(kSelectivePromotionLogTitle, $"Request task {reqTask.Id} has the unknown task type {reqTask.TaskType}; it is not promoted.");
                    continue;
                }
                int implTaskTargetStateId = ReqTaskStateFromTicketState(reqTaskMatrix, targetStateId);
                Log.WriteDebug(kSelectivePromotionLogTitle, $"Request task {reqTask.Id} has implementation tasks the promotion may not move; only the " +
                    $"others are promoted to state {implTaskTargetStateId}, and the request task follows all of them.");
                if (await PromoteManualImplTasks(reqTask, FrozenSet<long>.Empty, implTaskTargetStateId, exclusiveVisibilityGroupIds) > 0)
                {
                    promotedTaskIds.Add(reqTask.Id);
                }
            }
            return promotedTaskIds;
        }

        /// <summary>
        /// Sets the active ticket back to the state it was read in, without a state change, so that it follows its request
        /// tasks from there instead of holding a requested state its tasks have not reached.
        /// </summary>
        private void RestoreActTicketReadState(int readStateId)
        {
            ActTicket.StateId = readStateId;
            ActTicket.ResetStateChanged();
        }

        /// <summary>
        /// Promotes the tasks of the given request tasks a person implements (see <see cref="AutoPromoteTaskSelection.Manual"/>)
        /// that the acting user can see: their implementation tasks not provisioned automatically, and request tasks without
        /// implementation tasks, also stored ones the loaded ticket leaves out. Request tasks handed to an external ticket system are left to it. The request task of a
        /// promoted implementation task follows its implementation tasks; the ticket is not updated, the caller lets it
        /// follow once after all tasks. A request task without implementation tasks whose bundle has open ones follows
        /// them (see <see cref="FollowsItsBundle"/>) instead of being promoted as a whole. A request task that would change a
        /// request task of its bundle or an approval the user cannot see is not promoted, see <see cref="ChangesBeyondCaller"/>.
        /// </summary>
        /// <param name="scopeTasks">Request tasks in the scope of the promotion.</param>
        /// <param name="targetStateId">Target state of the tasks, or of the ticket.</param>
        /// <param name="targetIsTicketState">True if the target is a state of the ticket: each request task and its
        /// implementation tasks are promoted into the state the request task follows it into, like in the promotion of the
        /// whole ticket, see <see cref="ReqTaskStateFromTicketState"/>.</param>
        /// <param name="approvalComment">Comment written to approvals decided by the promotion.</param>
        /// <returns>The number of promoted tasks, and whether a request task was held back as it would change what the user
        /// cannot see.</returns>
        /// <exception cref="InvalidOperationException">The device specific settings could not be resolved; nothing is promoted.</exception>
        private async Task<ManualPromotion> PromoteManuallyImplementedTasks(List<WfReqTask> scopeTasks, int targetStateId, bool targetIsTicketState,
            string? approvalComment = null)
        {
            ResetImplTaskList();
            // the loaded tasks may leave out what the user does not see; the work list and the decision whether a request
            // task has implementation tasks need all of them
            WfTicket? storedTicket = dbAcc != null ? await dbAcc.LoadPreviousTicket(ActTicket.Id) : null;
            List<WfReqTask> storedScopeTasks = [.. scopeTasks.Select(reqTask => StoredVersion(storedTicket, reqTask) ?? reqTask)];
            ProvisioningWorkList workList = await BuildWorkList(ActTicket, storedScopeTasks, kNoReleasedImplTaskIds);
            // the work list knows no release by a button; the tasks the provisioning writes under one carry their mark
            AutomaticProvisioning automatic = AutomaticProvisioning.Of(workList, storedScopeTasks
                .SelectMany(reqTask => reqTask.ImplementationTasks).Where(IsBeingImplementedAutomatically).Select(implTask => implTask.Id));
            HashSet<int> exclusiveVisibilityGroupIds = await PrepareVisibilityCheck(scopeTasks);
            Func<WfReqTask, int> targetStateOf = reqTask => targetIsTicketState ? ReqTaskTargetOf(reqTask, targetStateId) : targetStateId;
            int promotedCount = 0;
            bool heldBackBeyondCaller = false;
            List<WfReqTask> plannedTasks = [];
            foreach (WfReqTask reqTask in scopeTasks.OrderBy(task => task.TaskNumber))
            {
                if (automatic.ReqTaskIds.Contains(reqTask.Id))
                {
                    Log.WriteDebug(kSelectivePromotionLogTitle, $"Request task {reqTask.Id} is handed to an external ticket system; it is not promoted.");
                    continue;
                }
                if (ManualPromotionChangesBeyondCaller(reqTask, storedTicket, automatic.ImplTaskIds, targetStateOf, exclusiveVisibilityGroupIds))
                {
                    heldBackBeyondCaller = true;
                    Log.WriteDebug(kSelectivePromotionLogTitle, $"Request task {reqTask.Id} would change a request task of its bundle or an approval the acting user cannot see; it is not promoted.");
                    continue;
                }
                int reqTaskPromotedCount = await PromoteManualTasksOf(reqTask, storedTicket, automatic.ImplTaskIds, targetStateOf,
                    exclusiveVisibilityGroupIds, approvalComment);
                if (reqTaskPromotedCount > 0)
                {
                    plannedTasks.Add(reqTask);
                }
                promotedCount += reqTaskPromotedCount;
            }
            // the request tasks promoted, or whose implementation tasks were promoted, are planned by the user, like with "all"
            await RecordPlanner(plannedTasks);
            return new(promotedCount, heldBackBeyondCaller);
        }

        /// <summary>
        /// Promotes the tasks of a request task a person implements, see <see cref="PromoteManuallyImplementedTasks"/>: its
        /// implementation tasks not provisioned automatically, or the request task itself if it has none, unless it follows
        /// the implementation tasks of its bundle.
        /// </summary>
        /// <param name="reqTask">Loaded request task in the scope of the promotion.</param>
        /// <param name="storedTicket">Stored ticket; null if not read.</param>
        /// <param name="automaticImplTaskIds">Implementation tasks provisioned automatically, which are not promoted.</param>
        /// <param name="targetStateOf">State a request task is promoted into.</param>
        /// <param name="exclusiveVisibilityGroupIds">Exclusive visibility groups of the workflow.</param>
        /// <param name="approvalComment">Comment written to approvals decided by the promotion.</param>
        /// <returns>The number of promoted tasks.</returns>
        private async Task<int> PromoteManualTasksOf(WfReqTask reqTask, WfTicket? storedTicket, FrozenSet<long> automaticImplTaskIds,
            Func<WfReqTask, int> targetStateOf, HashSet<int> exclusiveVisibilityGroupIds, string? approvalComment)
        {
            int targetStateId = targetStateOf(reqTask);
            if (HasImplTasks(reqTask, storedTicket))
            {
                return await PromoteManualImplTasks(reqTask, automaticImplTaskIds, targetStateId, exclusiveVisibilityGroupIds);
            }
            if (FollowsItsBundle(reqTask, storedTicket, targetStateOf, FrozenSet<long>.Empty))
            {
                Log.WriteDebug(kSelectivePromotionLogTitle, $"Request task {reqTask.Id} has no implementation tasks of its own; it follows those of its bundle.");
                return 0;
            }
            return await PromoteManualReqTask(reqTask, targetStateId, exclusiveVisibilityGroupIds, approvalComment);
        }

        /// <summary>Whether the request task has implementation tasks, loaded or stored ones the loaded ticket leaves out.</summary>
        private static bool HasImplTasks(WfReqTask reqTask, WfTicket? storedTicket)
        {
            return reqTask.ImplementationTasks.Count > 0 || StoredVersion(storedTicket, reqTask)?.ImplementationTasks.Count > 0;
        }

        /// <summary>
        /// Whether promoting the tasks of the request task a person implements (see <see cref="PromoteManualTasksOf"/>) would
        /// change something the person cannot see, see <see cref="ChangesBeyondCaller"/>. Where its implementation tasks are
        /// promoted, the request task and its bundle follow them into the state it derives from them, not into the target
        /// state, see <see cref="ImplTasksPromotionChangesBeyondCaller"/>; where none is promoted, nothing changes.
        /// </summary>
        /// <param name="reqTask">Loaded request task in the scope of the promotion.</param>
        /// <param name="storedTicket">Stored ticket; null if not read.</param>
        /// <param name="automaticImplTaskIds">Implementation tasks provisioned automatically, which are not promoted.</param>
        /// <param name="targetStateOf">State a request task is promoted into.</param>
        /// <param name="exclusiveVisibilityGroupIds">Exclusive visibility groups of the workflow.</param>
        private bool ManualPromotionChangesBeyondCaller(WfReqTask reqTask, WfTicket? storedTicket, FrozenSet<long> automaticImplTaskIds,
            Func<WfReqTask, int> targetStateOf, HashSet<int> exclusiveVisibilityGroupIds)
        {
            if (!HasImplTasks(reqTask, storedTicket))
            {
                return ChangesBeyondCaller(reqTask, storedTicket, targetStateOf, exclusiveVisibilityGroupIds);
            }
            int targetStateId = targetStateOf(reqTask);
            return ImplTasksPromotionChangesBeyondCaller(reqTask, ManualImplTaskIdsToPromote(reqTask, automaticImplTaskIds, targetStateId,
                exclusiveVisibilityGroupIds), targetStateId, storedTicket, exclusiveVisibilityGroupIds);
        }

        /// <summary>
        /// The implementation tasks of the request task a promotion of the tasks a person implements promotes, see
        /// <see cref="PromoteManualImplTasks"/>: those not provisioned automatically, below the target state, that the acting
        /// user can see.
        /// </summary>
        private List<long> ManualImplTaskIdsToPromote(WfReqTask reqTask, FrozenSet<long> automaticImplTaskIds, int targetStateId,
            HashSet<int> exclusiveVisibilityGroupIds)
        {
            return [.. reqTask.ImplementationTasks.Where(implTask => !automaticImplTaskIds.Contains(implTask.Id)
                && implTask.StateId < targetStateId && IsImplTaskVisibleForPromotion(implTask, exclusiveVisibilityGroupIds))
                .Select(implTask => implTask.Id)];
        }

        /// <summary>Result of <see cref="PromoteManuallyImplementedTasks"/>.</summary>
        /// <param name="PromotedCount">Number of promoted tasks.</param>
        /// <param name="HeldBackBeyondCaller">Whether a request task was held back as it would change what the user cannot see.</param>
        private readonly record struct ManualPromotion(int PromotedCount, bool HeldBackBeyondCaller)
        {
            /// <summary>Text key of the message that nothing was promoted, see <see cref="ReportNothingToPromote"/>.</summary>
            public string NothingPromotedTextKey => HeldBackBeyondCaller ? kPromotionBeyondCallerTextKey : kNoTasksToPromoteTextKey;
        }

        /// <summary>
        /// Promotes the implementation tasks of a request task that are not written to a firewall and that the acting user
        /// can see; the request task and its pending approvals follow each of them, the ticket is left to the caller.
        /// </summary>
        /// <returns>The number of promoted implementation tasks.</returns>
        private async Task<int> PromoteManualImplTasks(WfReqTask reqTask, FrozenSet<long> automaticImplTaskIds, int targetStateId,
            HashSet<int> exclusiveVisibilityGroupIds)
        {
            // taken before the loop, as each promotion replaces the task in the list of its request task
            HashSet<long> implTaskIds = [.. ManualImplTaskIdsToPromote(reqTask, automaticImplTaskIds, targetStateId, exclusiveVisibilityGroupIds)];
            List<WfImplTask> implTasks = [.. reqTask.ImplementationTasks.Where(implTask => implTaskIds.Contains(implTask.Id))];
            int promotedCount = 0;
            foreach (WfImplTask implTask in implTasks)
            {
                if (!TrySetImplTaskEnv(implTask))
                {
                    Log.WriteWarning(kSelectivePromotionLogTitle, $"Implementation task {implTask.Id} has the unknown task type {implTask.TaskType}; it is not promoted.");
                    continue;
                }
                Log.WriteDebug(kSelectivePromotionLogTitle, $"Promoting implementation task {implTask.Id} of request task {reqTask.Id} " +
                    $"from state {implTask.StateId} to {targetStateId}.");
                ActImplTask.StateId = targetStateId;
                // the ticket follows once after all tasks, see the callers of PromoteManuallyImplementedTasks
                await PersistActImplTaskStateAndCascade(updateTicket: false);
                ++promotedCount;
            }
            return promotedCount;
        }

        /// <summary>
        /// Promotes a request task without implementation tasks, which a person implements as a whole, together with its
        /// pending approvals, if the acting user can see it.
        /// </summary>
        /// <returns>1 if the request task was promoted, otherwise 0.</returns>
        private async Task<int> PromoteManualReqTask(WfReqTask reqTask, int targetStateId, HashSet<int> exclusiveVisibilityGroupIds,
            string? approvalComment)
        {
            if (reqTask.StateId >= targetStateId || !IsReqTaskVisibleForPromotion(reqTask, exclusiveVisibilityGroupIds)
                || !stateMatrixDict.Matrices.TryGetValue(reqTask.TaskType, out StateMatrix? reqTaskMatrix))
            {
                return 0;
            }
            Log.WriteDebug(kSelectivePromotionLogTitle, $"Promoting request task {reqTask.Id} without implementation tasks from state {reqTask.StateId} to {targetStateId}.");
            await UpdateReqTaskAndApprovalStatesFromTicket(reqTask, reqTaskMatrix, targetStateId, approvalComment: approvalComment);
            return 1;
        }

        /// <summary>
        /// Gets the request tasks the acting user can see, see <see cref="PromotesOnlyVisibleTasks"/>.
        /// </summary>
        private async Task<List<WfReqTask>> GetVisibleRequestTasks(List<WfReqTask> reqTasks)
        {
            HashSet<int> exclusiveVisibilityGroupIds = await PrepareVisibilityCheck(reqTasks);
            List<WfReqTask> visibleTasks = [.. reqTasks.Where(reqTask => IsReqTaskVisibleForPromotion(reqTask, exclusiveVisibilityGroupIds))];
            if (visibleTasks.Count < reqTasks.Count)
            {
                Log.WriteDebug(kSelectivePromotionLogTitle, $"Ticket {ActTicket.Id}: {reqTasks.Count - visibleTasks.Count} of {reqTasks.Count} " +
                    "request tasks are not visible to the acting user and are not promoted.");
            }
            return visibleTasks;
        }

        /// <summary>
        /// Prepares the visibility check of the given request tasks: resolves the groups of the calling user if needed.
        /// </summary>
        /// <returns>The exclusive visibility groups of the workflow; empty if all tasks are promoted.</returns>
        private async Task<HashSet<int>> PrepareVisibilityCheck(List<WfReqTask> reqTasks)
        {
            if (!PromotesOnlyVisibleTasks)
            {
                return [];
            }
            await ResolveCallerGroupsIfNeeded(reqTasks);
            return GetWorkflowExclusiveVisibilityGroupIds();
        }

        /// <summary>
        /// Resolves the groups of the calling user once, if a task is assigned to a group: a task assigned to a group of the
        /// user is visible to the user like in the ticket list.
        /// </summary>
        private async Task ResolveCallerGroupsIfNeeded(List<WfReqTask> reqTasks)
        {
            if (callerGroupsResolved || CallerGroupResolver == null || !reqTasks.Any(HasGroupAssignment))
            {
                return;
            }
            callerGroupsResolved = true;
            try
            {
                userConfig.User.Groups = await CallerGroupResolver();
            }
            catch (Exception exception)
            {
                Log.WriteWarning(kSelectivePromotionLogTitle, "The groups of the calling user could not be resolved; tasks assigned to a " +
                    $"group are only promoted if their state is visible to the user: {exception.Message}");
            }
        }

        private static bool HasGroupAssignment(WfReqTask reqTask)
        {
            return !string.IsNullOrWhiteSpace(reqTask.AssignedGroup)
                || reqTask.ImplementationTasks.Any(implTask => !string.IsNullOrWhiteSpace(implTask.AssignedGroup))
                || reqTask.Approvals.Any(approval => !string.IsNullOrWhiteSpace(approval.AssignedGroup) || !string.IsNullOrWhiteSpace(approval.ApproverGroup));
        }

        /// <summary>
        /// Whether the acting user can see the request task, with the rule of the ticket list: the request task, one of its
        /// implementation tasks or one of its approvals is visible or assigned to the user.
        /// </summary>
        private bool IsReqTaskVisibleForPromotion(WfReqTask reqTask, HashSet<int> exclusiveVisibilityGroupIds)
        {
            if (!PromotesOnlyVisibleTasks)
            {
                return true;
            }
            StateMatrix reqTaskMatrix = StateMatrix(reqTask.TaskType);
            return CanViewReqTask(reqTask, exclusiveVisibilityGroupIds)
                || reqTask.ImplementationTasks.Any(implTask => CanViewImplTask(implTask, exclusiveVisibilityGroupIds))
                || reqTask.Approvals.Any(approval => CanViewApproval(approval, reqTaskMatrix, exclusiveVisibilityGroupIds));
        }

        private bool IsImplTaskVisibleForPromotion(WfImplTask implTask, HashSet<int> exclusiveVisibilityGroupIds)
        {
            return !PromotesOnlyVisibleTasks || CanViewImplTask(implTask, exclusiveVisibilityGroupIds);
        }

        /// <summary>
        /// Tells the acting user that nothing was promoted, if the user promoted directly or by a button; promotions without
        /// a calling user and the actions of a state event, e.g. an auto-forward after an approval, only log it, as the
        /// state change the user made did happen.
        /// </summary>
        /// <param name="scope">Scope of the object to promote.</param>
        /// <param name="objectId">Id of the object to promote.</param>
        /// <param name="textKey">Text key of the message: by default that no task visible to the user could be promoted;
        /// <see cref="kPromotionBeyondCallerTextKey"/> if the promotion would change something the user cannot see.</param>
        private void ReportNothingToPromote(WfObjectScopes scope, long objectId, string textKey = kNoTasksToPromoteTextKey)
        {
            Log.WriteInfo(kSelectivePromotionLogTitle, $"No task of {scope} {objectId} could be promoted.");
            if (ActsDirectlyForPerson)
            {
                DisplayMessage(null, userConfig.GetText("promote_ticket"), userConfig.GetText(textKey), false);
            }
        }
    }
}
