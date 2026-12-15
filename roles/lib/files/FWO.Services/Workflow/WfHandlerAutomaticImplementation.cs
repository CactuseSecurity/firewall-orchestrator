using FWO.Basics;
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
        /// itself, see <see cref="AdditionalInfoKeys.ImplementedAutomatically"/>. Only changed marks are written; a task
        /// outside the work list, e.g. outside the request task scope, keeps its mark. A failure is only logged, as the
        /// provisioning goes on without the marks.
        /// </summary>
        /// <param name="ticket">Ticket the work list was built for, holding the stored marks.</param>
        /// <param name="workList">Work list just built from the current settings.</param>
        /// <returns>The number of marks written.</returns>
        public async Task<int> MarkAutomaticImplTasks(WfTicket ticket, ProvisioningWorkList workList)
        {
            List<(WfImplTask ImplTask, bool Automatic)> changes = [.. workList.Items
                .Where(item => item.ImplTask != null && !item.IsFinished)
                .Select(item => (ImplTask: item.ImplTask!, Automatic: item.Way == ProvisioningWay.FirewallWrite))
                .Where(change => change.ImplTask.IsImplementedAutomatically() != change.Automatic)];
            if (changes.Count == 0 || dbAcc == null)
            {
                return 0;
            }
            int written = 0;
            try
            {
                WfTicket? storedTicket = await dbAcc.LoadPreviousTicket(ticket.Id);
                foreach ((WfImplTask implTask, bool automatic) in changes)
                {
                    // a copy, so that the loaded task keeps its previous mark if the write fails
                    WfImplTask markedImplTask = new(implTask) { TicketId = ticket.Id };
                    markedImplTask.SetImplementedAutomatically(automatic);
                    if (await dbAcc.UpdateImplTaskAdditionalInfo(markedImplTask, storedTicket))
                    {
                        implTask.AdditionalInfo = markedImplTask.AdditionalInfo;
                        written++;
                    }
                }
            }
            catch (Exception exception)
            {
                Log.WriteError(kAutomaticImplementationLogTitle, $"The automatic implementation of the tasks of ticket {ticket.Id} could not be marked.", exception);
            }
            return written;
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

        /// <summary>Whether an implementation task is marked as written automatically and has not finished the implementation phase.</summary>
        private bool IsBeingImplementedAutomatically(WfImplTask implTask)
        {
            return implTask.IsImplementedAutomatically()
                && stateMatrixDict.Matrices.TryGetValue(implTask.TaskType, out StateMatrix? implTaskMatrix)
                && implTask.StateId < implTaskMatrix.ImplementationLowestEndState;
        }
    }
}
