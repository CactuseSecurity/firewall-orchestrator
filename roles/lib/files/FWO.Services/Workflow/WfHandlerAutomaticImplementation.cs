using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Data;
using FWO.Data.Workflow;
using FWO.Logging;

namespace FWO.Services.Workflow
{
    /// <summary>
    /// Marks the implementation tasks the provisioning writes to the firewall itself, and hides those still open from
    /// the users implementing tasks by hand, so they do not act on a task that is being written (#6040).
    /// </summary>
    public partial class WfHandler
    {
        private const string kAutomaticImplementationLogTitle = "Automatic Implementation";

        /// <summary>
        /// Whether the tickets loaded by this handler leave out the open implementation tasks the provisioning writes
        /// itself: only in the implementation phase of the UI, and not for admins and auditors, who see every task.
        /// </summary>
        private bool HidesAutomaticImplTasks => !usedInMwServer && !SystemContext && Phase == WorkflowPhases.implementation
            && !userConfig.CanUseAnyRole(Roles.Admin, Roles.Auditor);

        /// <summary>
        /// Stores with each open implementation task of the work list whether the provisioning writes it to the firewall
        /// itself, see <see cref="AdditionalInfoKeys.ImplementedAutomatically"/>. A task whose request task is still being
        /// planned is not marked yet, as the planner works on it; it is marked when the provisioning reaches it after the
        /// planning. Only changed marks are written; a task outside the work list, e.g. outside the request task scope,
        /// keeps its mark. A failure is only logged, as the provisioning goes on without the marks.
        /// </summary>
        /// <param name="ticket">Ticket the work list was built for, holding the stored marks.</param>
        /// <param name="workList">Work list just built from the current settings.</param>
        /// <returns>The number of marks written.</returns>
        public async Task<int> MarkAutomaticImplTasks(WfTicket ticket, ProvisioningWorkList workList)
        {
            List<(WfImplTask ImplTask, bool Automatic)> changes = [.. workList.Items
                .Where(item => item.ImplTask != null && !item.IsFinished)
                .Select(item => (ImplTask: item.ImplTask!, Automatic: item.Way == ProvisioningWay.FirewallWrite && !item.WaitsForPlanning))
                .Where(change => change.ImplTask.IsImplementedAutomatically() != change.Automatic)];
            return await WriteMarks(ticket.Id, changes);
        }

        /// <summary>
        /// Removes the mark of the open implementation tasks of a ticket the provisioning no longer writes itself, e.g. as
        /// it stopped or discarded their request, so that they are shown to the users implementing tasks by hand again.
        /// A failure is only logged, it never throws.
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
                Log.WriteError(kAutomaticImplementationLogTitle, $"The tasks of ticket {ticket.Id} to be shown again could not be determined.", exception);
                return 0;
            }
            int cleared = await WriteMarks(ticket.Id, changes);
            if (cleared > 0)
            {
                Log.WriteInfo(kAutomaticImplementationLogTitle, $"Ticket {ticket.Id}: {cleared} implementation tasks are no longer written automatically and are shown again.");
            }
            return cleared;
        }

        /// <summary>
        /// Persists the state of an implementation task. A task the provisioning wrote, or that reached the end state of
        /// the implementation phase otherwise, loses its mark: set back to an open state later, e.g. a rejected task to be
        /// corrected, it is implemented by a person. The mark is looked up in the stored task as well, as the given one
        /// may have been loaded before the provisioning marked it, e.g. in the monitoring. Only the middleware and admins
        /// may write the additional info: an admin removes the mark in the UI as well, e.g. in the monitoring with the
        /// state actions suppressed; a task another person finishes in the UI loses its mark when the middleware runs the
        /// actions of its new state, see <see cref="HandBackFinishedImplTask"/>.
        /// </summary>
        private async Task PersistImplTaskState(WfImplTask implTask, bool triggerActions, WfTicket? storedTicket = null,
            NotificationPlaceholderData? placeholderData = null)
        {
            if (dbAcc == null)
            {
                return;
            }
            bool writesAsAdmin = !usedInMwServer && apiConnection != null && userConfig.CanUseAnyRole(Roles.Admin);
            if (!usedInMwServer && !writesAsAdmin)
            {
                await dbAcc.UpdateImplTaskStateInDb(implTask, triggerActions, storedTicket, placeholderData);
                return;
            }
            // loaded here instead of in the state update, which takes it over
            storedTicket ??= await dbAcc.LoadPreviousTicket(implTask.TicketId);
            await dbAcc.UpdateImplTaskStateInDb(implTask, triggerActions, storedTicket, placeholderData);
            bool marked = implTask.IsImplementedAutomatically() || StoredImplTask(storedTicket, implTask.Id)?.IsImplementedAutomatically() == true;
            if (!marked || !IsImplTaskFinished(implTask))
            {
                return;
            }
            if (writesAsAdmin)
            {
                // the role the page runs with may be another one of the admin, which may not write the additional info
                await apiConnection!.RunWithRole(Roles.Admin, () => WriteMarks(implTask.TicketId, [(implTask, false)]));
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
            WfTicket? storedTicket;
            try
            {
                // loaded after a state change, so that the history entry shows the stored state
                storedTicket = await dbAcc.LoadPreviousTicket(ticketId);
            }
            catch (Exception exception)
            {
                Log.WriteError(kAutomaticImplementationLogTitle, $"The automatic implementation of the tasks of ticket {ticketId} could not be marked.", exception);
                return 0;
            }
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
        /// Leaves out of a loaded ticket the implementation tasks the provisioning is still writing, see
        /// <see cref="HidesAutomaticImplTasks"/>, and the request tasks left without any implementation task by that, as
        /// nothing of them is implemented by hand. A task that reached the end state of the implementation phase, e.g.
        /// rejected after a failed write, stays visible.
        /// </summary>
        /// <param name="ticket">Loaded ticket; its task lists are narrowed in place.</param>
        /// <returns>False if nothing of the ticket is left to implement by hand.</returns>
        private bool RemoveAutomaticImplTasks(WfTicket ticket)
        {
            int hiddenReqTasks = 0;
            List<WfReqTask> remainingReqTasks = [];
            foreach (WfReqTask reqTask in ticket.Tasks)
            {
                int implTaskCount = reqTask.ImplementationTasks.Count;
                reqTask.ImplementationTasks = [.. reqTask.ImplementationTasks.Where(implTask => !IsBeingImplementedAutomatically(implTask))];
                if (implTaskCount > 0 && reqTask.ImplementationTasks.Count == 0)
                {
                    hiddenReqTasks++;
                    continue;
                }
                remainingReqTasks.Add(reqTask);
            }
            ticket.Tasks = remainingReqTasks;
            if (hiddenReqTasks > 0)
            {
                Log.WriteDebug(kAutomaticImplementationLogTitle, $"Ticket {ticket.Id}: {hiddenReqTasks} request tasks are implemented automatically and not shown.");
            }
            return hiddenReqTasks == 0 || ticket.Tasks.Count > 0;
        }

        /// <summary>
        /// Whether an implementation task is shown read-only and labelled as implemented automatically: in the
        /// implementation phase of the UI, as long as the provisioning is writing it. Only admins and auditors see such a
        /// task, as it is hidden from everybody else (see <see cref="HidesAutomaticImplTasks"/>); they intervene in the
        /// monitoring of the external requests instead.
        /// </summary>
        /// <param name="implTask">The implementation task.</param>
        public bool IsReadOnlyAsImplementedAutomatically(WfImplTask implTask)
        {
            return !usedInMwServer && !SystemContext && Phase == WorkflowPhases.implementation && IsBeingImplementedAutomatically(implTask);
        }

        /// <summary>
        /// Whether a person in the implementation phase of the UI may not change an implementation task, as the stored task
        /// shows that the provisioning is writing it: the page may have loaded it before it was marked. The loaded task
        /// takes over the mark, so that it is shown read-only, and the person is told. A task that cannot be read is left
        /// to the person.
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
            DisplayMessageInUi(null, userConfig.GetText("save_task"), userConfig.GetText("E8022"), true);
            return true;
        }

        /// <summary>Whether an implementation task is marked as written automatically and has not finished the implementation phase.</summary>
        public bool IsBeingImplementedAutomatically(WfImplTask implTask)
        {
            return implTask.IsImplementedAutomatically()
                && stateMatrixDict.Matrices.TryGetValue(implTask.TaskType, out StateMatrix? implTaskMatrix)
                && implTask.StateId < implTaskMatrix.ImplementationLowestEndState;
        }
    }
}
