using FWO.Data;
using FWO.Data.Workflow;

namespace FWO.Services.Workflow
{
    /// <summary>
    /// Records the start and stop times of request and implementation tasks at the events that start or finish them, always
    /// with the time of the event. A time already recorded is kept. A task finished without recorded work keeps an empty start.
    /// </summary>
    public partial class WfHandler
    {
        /// <summary>
        /// Records the start of the automatic or external processing of a request task and, if given, of its implementation
        /// task, and stores a newly set start without triggering state actions. A start already recorded is kept, e.g. when a
        /// firewall write is retried.
        /// </summary>
        /// <param name="reqTask">The request task processed, or the request task of the processed implementation task.</param>
        /// <param name="implTask">The implementation task processed; null if the request task is processed itself.</param>
        public async Task RecordProcessingStart(WfReqTask reqTask, WfImplTask? implTask = null)
        {
            DateTime now = DateTime.UtcNow;
            if (implTask != null && implTask.Start == null)
            {
                implTask.Start = now;
                await PersistImplTaskState(implTask, null, false);
            }
            if (reqTask.Start == null)
            {
                reqTask.Start = now;
                await PersistReqTaskState(reqTask, null, false);
            }
        }

        /// <summary>
        /// Stores the state of a request task. Records the stop if the task enters a finished state with this change, and
        /// reports a transition the state matrix does not configure.
        /// </summary>
        /// <param name="reqTask">The request task.</param>
        /// <param name="auditMatrix">State matrix the transition is checked against; null to store without the check.</param>
        /// <param name="triggerActions">Whether the state actions are executed.</param>
        /// <param name="storedTicket">The stored ticket of the task, if already loaded.</param>
        /// <param name="placeholderData">Data for the placeholders of notifications.</param>
        private async Task PersistReqTaskState(WfReqTask reqTask, StateMatrix? auditMatrix, bool triggerActions = true,
            WfTicket? storedTicket = null, NotificationPlaceholderData? placeholderData = null)
        {
            RecordStopOnFinish(reqTask);
            if (dbAcc == null)
            {
                return;
            }
            if (auditMatrix != null)
            {
                AuditUnexpectedStateTransition(reqTask, WfObjectScopes.RequestTask, auditMatrix);
            }
            await dbAcc.UpdateReqTaskStateInDb(reqTask, triggerActions, storedTicket, placeholderData);
        }

        /// <summary>
        /// Stores the state of an implementation task. Records the stop if the task enters a finished state with this change,
        /// and reports a transition the state matrix does not configure. In the middleware a finished task also loses its mark
        /// as written automatically, see <see cref="RemoveMarkOfFinishedImplTask"/>.
        /// </summary>
        /// <param name="implTask">The implementation task.</param>
        /// <param name="auditMatrix">State matrix the transition is checked against; null to store without the check.</param>
        /// <param name="triggerActions">Whether the state actions are executed.</param>
        /// <param name="storedTicket">The stored ticket of the task, if already loaded.</param>
        /// <param name="placeholderData">Data for the placeholders of notifications.</param>
        private async Task PersistImplTaskState(WfImplTask implTask, StateMatrix? auditMatrix, bool triggerActions = true,
            WfTicket? storedTicket = null, NotificationPlaceholderData? placeholderData = null)
        {
            RecordStopOnFinish(implTask);
            if (dbAcc == null)
            {
                return;
            }
            if (auditMatrix != null)
            {
                AuditUnexpectedStateTransition(implTask, WfObjectScopes.ImplementationTask, auditMatrix);
            }
            if (usedInMwServer)
            {
                // loaded here instead of in the state update, which takes it over, so that the stored mark is known
                storedTicket ??= await dbAcc.LoadPreviousTicket(implTask.TicketId);
            }
            await dbAcc.UpdateImplTaskStateInDb(implTask, triggerActions, storedTicket, placeholderData);
            await RemoveMarkOfFinishedImplTask(implTask, storedTicket);
        }

        /// <summary>
        /// Sets the stop of a task that enters a finished state with this change: the lowest end state of the implementation
        /// phase or above, e.g. implemented or rejected. A stop already recorded is kept, and a task that was finished before
        /// is left as it is, so that storing it again does not invent a stop.
        /// </summary>
        /// <param name="task">The request or implementation task.</param>
        private void RecordStopOnFinish(WfTaskBase task)
        {
            if (task.Stop == null && stateMatrixDict.Matrices.TryGetValue(task.TaskType, out StateMatrix? taskMatrix)
                && EntersStateRange(task, taskMatrix.ImplementationLowestEndState))
            {
                task.Stop = DateTime.UtcNow;
            }
        }

        /// <summary>
        /// Sets the start of an implementation task moved into a working state of the implementation phase without starting
        /// work on it, e.g. by changing its state. A task moved directly into an end state keeps an empty start, as the
        /// begin of its work is unknown.
        /// </summary>
        /// <param name="implTask">The implementation task.</param>
        /// <param name="implementationMatrix">The state matrix of the implementation phase for the task type.</param>
        internal static void RecordWorkStart(WfImplTask implTask, StateMatrix implementationMatrix)
        {
            if (implTask.Start == null && EntersStateRange(implTask, implementationMatrix.LowestStartedState)
                && implTask.StateId < implementationMatrix.LowestEndState)
            {
                implTask.Start = DateTime.UtcNow;
            }
        }

        /// <summary>
        /// Takes the earliest start of the implementation tasks of a request task over as its start, if it has none yet. Its
        /// stop is recorded when it enters a finished state, that is when its last implementation task is finished.
        /// </summary>
        /// <param name="reqTask">The request task.</param>
        internal static void SyncReqTaskStartTime(WfReqTask reqTask)
        {
            reqTask.Start ??= reqTask.ImplementationTasks.Min(implTask => implTask.Start);
        }

        /// <summary>
        /// Whether the state of the object changed with this change from below the given state to this state or above.
        /// </summary>
        /// <param name="statefulObject">The object whose state may have changed.</param>
        /// <param name="lowestState">The lowest state of the range.</param>
        private static bool EntersStateRange(WfStatefulObject statefulObject, int lowestState)
        {
            return statefulObject.StateChanged() && statefulObject.ChangedFrom() < lowestState && statefulObject.StateId >= lowestState;
        }
    }
}
