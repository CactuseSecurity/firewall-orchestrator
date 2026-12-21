using FWO.Api.Client.Queries;
using FWO.Data;
using FWO.Data.Workflow;
using FWO.Logging;

namespace FWO.Services.Workflow
{
    /// <summary>
    /// Marks the implementation tasks the provisioning writes to the firewall itself, and shows those still open
    /// read-only, labelled as implemented automatically, so that nobody acts on a task that is being written (#6040). A
    /// mark counts only while a request of the ticket carries the provisioning on (<see cref="WfImplTask.ProvisioningRunning"/>):
    /// a provisioning that stops, however it stops, leaves its tasks to a person without removing the marks.
    /// </summary>
    public partial class WfHandler
    {
        private const string kAutomaticImplementationLogTitle = "Automatic Implementation";

        /// <summary>
        /// Stores with each open implementation task of the request tasks in the work list whether the provisioning writes
        /// it to the firewall itself, see <see cref="AdditionalInfoKeys.ImplementedAutomatically"/>: only a firewall write
        /// of the work list is marked, a task left to a person or to an external ticket system loses the mark an earlier
        /// run left. A task whose request task is still being planned is not marked yet, as the planner works on it; it is
        /// marked when the provisioning reaches it after the planning. Only changed marks are written; the tasks of request
        /// tasks outside the work list keep their marks, which is why the provisioning marks with the work list of the whole
        /// ticket. A failure is only logged, as the provisioning goes on without the marks.
        /// </summary>
        /// <param name="ticket">Ticket the work list was built for, holding the stored marks.</param>
        /// <param name="workList">Work list just built from the current settings.</param>
        /// <returns>The number of marks written.</returns>
        public async Task<int> MarkAutomaticImplTasks(WfTicket ticket, ProvisioningWorkList workList)
        {
            HashSet<long> automaticImplTaskIds = [.. workList.Items
                .Where(item => item.Way == ProvisioningWay.FirewallWrite && item.ImplTask != null && !item.IsFinished && !item.WaitsForPlanning)
                .Select(item => item.ImplTask!.Id)];
            List<(WfImplTask ImplTask, bool Automatic)> changes = [.. workList.Items
                .Select(item => item.ReqTask)
                .DistinctBy(reqTask => reqTask.Id)
                .SelectMany(reqTask => reqTask.ImplementationTasks)
                .Where(implTask => !IsImplTaskFinished(implTask))
                .Select(implTask => (ImplTask: implTask, Automatic: automaticImplTaskIds.Contains(implTask.Id)))
                .Where(change => change.ImplTask.IsImplementedAutomatically() != change.Automatic)];
            return await WriteMarks(ticket.Id, changes);
        }

        /// <summary>
        /// Marks an implementation task its own action writes to the firewall, so that it is shown read-only while its
        /// request runs, see <see cref="WfImplTask.ProvisioningRunning"/>. A failure is only logged, as the task is written
        /// without the mark as well.
        /// </summary>
        /// <param name="ticket">Ticket of the task, just read.</param>
        /// <param name="implTask">The implementation task to write.</param>
        /// <returns>True if the mark was written.</returns>
        public async Task<bool> MarkImplTaskWrittenByItsAction(WfTicket ticket, WfImplTask implTask)
        {
            return !implTask.IsImplementedAutomatically() && await WriteMarks(ticket.Id, [(implTask, true)]) > 0;
        }

        /// <summary>
        /// Removes the mark of the open implementation tasks of a ticket the provisioning no longer writes itself while it
        /// goes on, e.g. as it discarded their request, so that they are not shown read-only while the provisioning writes
        /// the other tasks. A provisioning that stops needs no such cleanup, as its marks no longer count then. A failure is
        /// only logged, it never throws.
        /// </summary>
        /// <param name="ticket">Ticket with its stored marks.</param>
        /// <param name="implTaskId">The only implementation task handed back; null for all open tasks of the ticket.</param>
        /// <returns>The number of marks removed.</returns>
        public async Task<int> ClearAutomaticImplementationMarks(WfTicket ticket, long? implTaskId = null)
        {
            List<(WfImplTask ImplTask, bool Automatic)> changes;
            try
            {
                changes = [.. ticket.Tasks
                    .SelectMany(reqTask => reqTask.ImplementationTasks)
                    .Where(implTask => (implTaskId == null || implTask.Id == implTaskId) && implTask.IsImplementedAutomatically() && !IsImplTaskFinished(implTask))
                    .Select(implTask => (ImplTask: implTask, Automatic: false))];
            }
            catch (Exception exception)
            {
                Log.WriteError(kAutomaticImplementationLogTitle, $"The tasks of ticket {ticket.Id} no longer written automatically could not be determined.", exception);
                return 0;
            }
            int cleared = await WriteMarks(ticket.Id, changes);
            if (cleared > 0)
            {
                Log.WriteInfo(kAutomaticImplementationLogTitle, $"Ticket {ticket.Id}: {cleared} implementation tasks are no longer written automatically.");
            }
            return cleared;
        }

        /// <summary>
        /// Removes the mark of an implementation task whose new state was just stored, see <see cref="PersistImplTaskState"/>.
        /// In the middleware, a task the provisioning wrote, or that reached the end state of the implementation phase
        /// otherwise, loses its mark: set back to an open state later, e.g. a rejected task to be corrected, it is
        /// implemented by a person even while the provisioning writes other tasks of the ticket. The mark is looked up in
        /// the stored task as well, as the given one may have been loaded before the provisioning marked it. Only the
        /// middleware may write the additional info: a task a person finishes in the UI loses its mark when the middleware
        /// runs the actions of its new state, see <see cref="HandBackFinishedImplTask"/>; a mark left otherwise counts only
        /// while the provisioning runs, which marks its open tasks anew in each step.
        /// </summary>
        /// <param name="implTask">The implementation task with its new state.</param>
        /// <param name="storedTicket">The ticket as stored before the state change; null if it was not read.</param>
        private async Task RemoveMarkOfFinishedImplTask(WfImplTask implTask, WfTicket? storedTicket)
        {
            if (!usedInMwServer)
            {
                return;
            }
            bool marked = implTask.IsImplementedAutomatically() || StoredImplTask(storedTicket, implTask.Id)?.IsImplementedAutomatically() == true;
            if (!marked || !IsImplTaskFinished(implTask))
            {
                return;
            }
            await WriteMarks(implTask.TicketId, [(implTask, false)]);
        }

        /// <summary>
        /// Removes the mark of an implementation task that reached the end state of the implementation phase, e.g. set by
        /// a person in the UI, which may not write the mark itself. Called by the middleware when it runs the actions of
        /// the new state of the task, with the task as stored.
        /// </summary>
        /// <param name="implTask">Implementation task as stored.</param>
        /// <param name="ticketId">Ticket of the task.</param>
        /// <returns>True if the mark was removed.</returns>
        public async Task<bool> HandBackFinishedImplTask(WfImplTask implTask, long ticketId)
        {
            if (!implTask.IsImplementedAutomatically() || !IsImplTaskFinished(implTask))
            {
                return false;
            }
            return await WriteMarks(ticketId, [(implTask, false)]) > 0;
        }

        /// <summary>The stored version of an implementation task; null if the ticket was not read or the task is not stored.</summary>
        private static WfImplTask? StoredImplTask(WfTicket? storedTicket, long implTaskId)
        {
            return storedTicket?.Tasks.SelectMany(reqTask => reqTask.ImplementationTasks).FirstOrDefault(implTask => implTask.Id == implTaskId);
        }

        /// <summary>Whether an implementation task reached the end state of the implementation phase of its task type.</summary>
        private bool IsImplTaskFinished(WfImplTask implTask)
        {
            return stateMatrixDict.Matrices.TryGetValue(implTask.TaskType, out StateMatrix? implTaskMatrix)
                && implTask.StateId >= implTaskMatrix.ImplementationLowestEndState;
        }

        /// <summary>
        /// Writes the changed marks into the stored additional info, so that the values written since the task was loaded,
        /// e.g. the uids of the rules a firewall write answered, are kept; a mark already stored is not written again. A
        /// task whose stored version cannot be read is not written, as its loaded additional info may be outdated. The
        /// loaded task takes over the mark only; it keeps its loaded mark if its write fails. A failure is only logged; a
        /// task that fails, e.g. as its additional info is no JSON object of strings, does not stop the others.
        /// </summary>
        /// <returns>The number of marks written.</returns>
        private async Task<int> WriteMarks(long ticketId, List<(WfImplTask ImplTask, bool Automatic)> changes)
        {
            if (changes.Count == 0 || dbAcc == null)
            {
                return 0;
            }
            // loaded after a state change, so that the history entry shows the stored state; null if it cannot be read, then
            // no mark is written, see WriteMark
            WfTicket? storedTicket = await dbAcc.LoadPreviousTicket(ticketId);
            int written = 0;
            foreach ((WfImplTask implTask, bool automatic) in changes)
            {
                try
                {
                    if (await WriteMark(dbAcc, storedTicket, ticketId, implTask, automatic))
                    {
                        written++;
                    }
                }
                catch (Exception exception)
                {
                    Log.WriteError(kAutomaticImplementationLogTitle, $"The automatic implementation of implementation task {implTask.Id} " +
                        $"of ticket {ticketId} could not be marked.", exception);
                }
            }
            return written;
        }

        /// <summary>Writes the mark of one task, see <see cref="WriteMarks"/>.</summary>
        /// <returns>True if the mark was written.</returns>
        private static async Task<bool> WriteMark(WfDbAccess dbAccess, WfTicket? storedTicket, long ticketId, WfImplTask implTask, bool automatic)
        {
            WfImplTask? storedTask = StoredImplTask(storedTicket, implTask.Id);
            if (storedTask == null)
            {
                Log.WriteWarning(kAutomaticImplementationLogTitle, $"The stored implementation task {implTask.Id} of ticket {ticketId} " +
                    "could not be read; its mark is not written.");
                return false;
            }
            if (storedTask.IsImplementedAutomatically() == automatic)
            {
                implTask.SetImplementedAutomatically(automatic);
                return false;
            }
            // a copy, so that the loaded task keeps its previous mark if the write fails
            WfImplTask markedImplTask = new(storedTask) { TicketId = ticketId };
            markedImplTask.SetImplementedAutomatically(automatic);
            if (!await dbAccess.UpdateImplTaskAdditionalInfo(markedImplTask, storedTicket))
            {
                return false;
            }
            implTask.SetImplementedAutomatically(automatic);
            return true;
        }

        /// <summary>
        /// Whether an implementation task is shown read-only and labelled as implemented automatically: in the
        /// implementation phase of the UI, as long as the provisioning is writing it, see
        /// <see cref="IsBeingImplementedAutomatically"/>. This holds for everybody: admins intervene in the monitoring of
        /// the external requests instead, e.g. by discarding a request, which stops the provisioning.
        /// </summary>
        /// <param name="implTask">The implementation task.</param>
        public bool IsReadOnlyAsImplementedAutomatically(WfImplTask implTask)
        {
            return !usedInMwServer && !SystemContext && Phase == WorkflowPhases.implementation && IsBeingImplementedAutomatically(implTask);
        }

        /// <summary>
        /// Whether a person in the implementation phase of the UI may not change an implementation task, as the stored task
        /// shows that the provisioning is writing it: the page may have loaded it before it was marked or before the
        /// provisioning started. The loaded task takes over the mark, so that it is shown read-only, and the person is
        /// told. A task that cannot be read is left to the person.
        /// </summary>
        /// <param name="implTask">The loaded implementation task a person is about to change.</param>
        /// <returns>True if the change is refused.</returns>
        public async Task<bool> RefusesAsImplementedAutomatically(WfImplTask implTask)
        {
            if (usedInMwServer || SystemContext || Phase != WorkflowPhases.implementation || apiConnection == null || implTask.Id <= 0)
            {
                return false;
            }
            WfImplTask? storedTask;
            try
            {
                storedTask = (await apiConnection.SendQueryAsync<List<WfImplTask>>(RequestQueries.getImplTaskAdditionalInfo, new { id = implTask.Id }))
                    .FirstOrDefault();
            }
            catch (Exception exception)
            {
                Log.WriteWarning(kAutomaticImplementationLogTitle, $"Whether implementation task {implTask.Id} is written automatically could not be read: {exception.Message}");
                return false;
            }
            if (storedTask == null || !IsBeingImplementedAutomatically(storedTask))
            {
                return false;
            }
            implTask.SetImplementedAutomatically(true);
            implTask.ProvisioningRunning = true;
            DisplayMessageInUi(null, userConfig.GetText("save_task"), userConfig.GetText("E8022"), true);
            return true;
        }

        /// <summary>
        /// Sets the stored group back on a loaded implementation task whose assignment was refused, so that the page does not
        /// show a group that was not stored. A task that cannot be read keeps the group it has; the read reports its failure itself.
        /// </summary>
        /// <param name="implTask">The loaded implementation task the assign dialog changed.</param>
        private async Task RestoreStoredAssignedGroup(WfImplTask implTask)
        {
            long ticketId = implTask.TicketId > 0 ? implTask.TicketId : ActTicket.Id;
            // the read reports its own failure and yields no ticket then
            WfImplTask? storedTask = dbAcc != null ? StoredImplTask(await dbAcc.LoadPreviousTicket(ticketId), implTask.Id) : null;
            if (storedTask != null)
            {
                implTask.AssignedGroup = storedTask.AssignedGroup;
            }
        }

        /// <summary>
        /// Whether a person may not promote the given request tasks into the target state, as the provisioning is still
        /// writing one of their implementation tasks below it (see <see cref="IsLeftToTheProvisioning"/>): set to the target
        /// state, the request task would pass that task, like in the promotion of the ticket. The stored tasks count, as the
        /// loaded ticket may have been loaded before a task was marked or the provisioning started, and may leave out tasks
        /// the user cannot see. The person is told; a ticket that cannot be read is left to the person.
        /// </summary>
        /// <param name="reqTasks">The request tasks to promote, e.g. a request task with the tasks of its bundle.</param>
        /// <param name="targetStateId">Target state of the promotion.</param>
        /// <returns>True if the promotion is refused.</returns>
        private async Task<bool> RefusesReqTaskPromotionAsImplementedAutomatically(List<WfReqTask> reqTasks, int targetStateId)
        {
            if (Phase < WorkflowPhases.implementation || !ActsDirectlyForPerson || dbAcc == null || reqTasks.Count == 0)
            {
                return false;
            }
            // null if it cannot be read, then the loaded tasks decide
            WfTicket? storedTicket = await dbAcc.LoadPreviousTicket(ActTicket.Id);
            WfReqTask? reqTaskBeingWritten = reqTasks.FirstOrDefault(reqTask => StoredImplTasksOf(reqTask, storedTicket)
                .Any(implTask => implTask.StateId < targetStateId && IsLeftToTheProvisioning(implTask)));
            if (reqTaskBeingWritten == null)
            {
                return false;
            }
            Log.WriteInfo(kAutomaticImplementationLogTitle, $"Request task {reqTaskBeingWritten.Id} of ticket {ActTicket.Id} is not promoted to state " +
                $"{targetStateId}: the provisioning is still writing one of its implementation tasks.");
            DisplayMessageInUi(null, userConfig.GetText("promote_task"), userConfig.GetText("E8023"), true);
            return true;
        }

        /// <summary>
        /// The stored implementation tasks of a request task and its loaded ones not stored; the loaded ones if the ticket
        /// was not read.
        /// </summary>
        private static List<WfImplTask> StoredImplTasksOf(WfReqTask reqTask, WfTicket? storedTicket)
        {
            List<WfImplTask> storedImplTasks = StoredVersion(storedTicket, reqTask)?.ImplementationTasks ?? [];
            HashSet<long> storedIds = [.. storedImplTasks.Select(implTask => implTask.Id)];
            return [.. storedImplTasks, .. reqTask.ImplementationTasks.Where(implTask => !storedIds.Contains(implTask.Id))];
        }

        /// <summary>
        /// Whether the provisioning is writing an implementation task: it is marked as written automatically, a request of
        /// its ticket carried the provisioning on when it was read (<see cref="WfImplTask.ProvisioningRunning"/>), and it
        /// has not finished the implementation phase.
        /// </summary>
        public bool IsBeingImplementedAutomatically(WfImplTask implTask)
        {
            return implTask.IsImplementedAutomatically() && implTask.ProvisioningRunning
                && stateMatrixDict.Matrices.TryGetValue(implTask.TaskType, out StateMatrix? implTaskMatrix)
                && implTask.StateId < implTaskMatrix.ImplementationLowestEndState;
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
            return FinishesBeforeItsWrittenTask(reqTask, reqTask.StateId, derivedStateId, storedTicket);
        }

        /// <summary>
        /// Whether the state derived from the implementation tasks would finish the request task, in the given state, while
        /// the provisioning is still writing one of them, see <see cref="FinishesBeforeItsWrittenTask(WfReqTask, int, WfTicket?)"/>.
        /// </summary>
        /// <param name="reqTask">Request task with its loaded implementation tasks.</param>
        /// <param name="reqTaskStateId">State the request task is in.</param>
        /// <param name="derivedStateId">State derived from its implementation tasks.</param>
        /// <param name="storedTicket">Stored ticket; null to use the loaded implementation tasks only.</param>
        private bool FinishesBeforeItsWrittenTask(WfReqTask reqTask, int reqTaskStateId, int derivedStateId, WfTicket? storedTicket)
        {
            StateMatrix reqTaskMatrix = stateMatrixDict.Matrices.TryGetValue(reqTask.TaskType, out StateMatrix? configuredMatrix)
                ? configuredMatrix
                : ActStateMatrix;
            return derivedStateId >= reqTaskMatrix.ImplementationLowestEndState && derivedStateId > reqTaskStateId
                && StoredImplTasksOf(reqTask, storedTicket).Any(implTask => implTask.StateId < derivedStateId && IsBeingImplementedAutomatically(implTask));
        }
    }
}
