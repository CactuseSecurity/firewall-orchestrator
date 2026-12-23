using FWO.Data;
using FWO.Data.Workflow;
using FWO.Services.Workflow;

namespace FWO.Ui.Services
{
    /// <summary>
    /// Builds the list of current handlers of a ticket shown in the ticket tables.
    /// </summary>
    public static class TicketHandlerDisplay
    {
        /// <summary>
        /// Returns the names of the current handlers of a ticket, each handler once: either those of the tasks in the
        /// current phase of the page, or those of all tasks of the ticket that are not completed yet.
        /// </summary>
        /// <param name="ticket">The ticket.</param>
        /// <param name="phase">The phase of the page.</param>
        /// <param name="displayMode">Which handlers are shown.</param>
        /// <param name="wfHandler">The workflow handler, for the state matrices of the task types.</param>
        /// <returns>The comma separated names, empty if there are none or handlers are not shown.</returns>
        public static string Names(WfTicket ticket, WorkflowPhases phase, TicketHandlerDisplayMode displayMode, WfHandler wfHandler)
        {
            if (displayMode == TicketHandlerDisplayMode.None)
            {
                return "";
            }
            IEnumerable<UiUser?> handlers = displayMode == TicketHandlerDisplayMode.CurrentPhase
                ? GetCurrentPhaseHandlers(ticket, phase, wfHandler)
                : GetAllActiveTaskHandlers(ticket, wfHandler);

            return string.Join(", ", handlers
                .Where(handler => handler != null)
                .GroupBy(HandlerKey)
                .Select(group => group.First()!.Name)
                .Where(name => !string.IsNullOrWhiteSpace(name)));
        }

        private static IEnumerable<UiUser?> GetCurrentPhaseHandlers(WfTicket ticket, WorkflowPhases phase, WfHandler wfHandler)
        {
            foreach (WfReqTask task in ticket.Tasks.Where(task => IsInCurrentPhase(task, wfHandler)))
            {
                if (phase < WorkflowPhases.implementation)
                {
                    yield return task.CurrentHandler;
                }
                else
                {
                    foreach (WfImplTask implTask in task.ImplementationTasks.Where(implTask => IsInCurrentPhase(implTask, wfHandler)))
                    {
                        yield return implTask.CurrentHandler;
                    }
                }
            }
        }

        private static IEnumerable<UiUser?> GetAllActiveTaskHandlers(WfTicket ticket, WfHandler wfHandler)
        {
            foreach (WfReqTask task in ticket.Tasks.Where(task => task.StateId < wfHandler.MasterStateMatrix.MinTicketCompleted))
            {
                yield return task.CurrentHandler;
                foreach (WfImplTask implTask in task.ImplementationTasks)
                {
                    yield return implTask.CurrentHandler;
                }
            }
        }

        private static bool IsInCurrentPhase(WfStatefulObject statefulObject, WfHandler wfHandler)
        {
            StateMatrix matrix = wfHandler.StateMatrix(
                statefulObject is WfReqTask task ? task.TaskType : ((WfImplTask)statefulObject).TaskType);
            return statefulObject.StateId >= matrix.LowestInputState && statefulObject.StateId < matrix.LowestEndState;
        }

        private static string HandlerKey(UiUser? handler)
        {
            return handler?.DbId > 0
                ? $"id:{handler.DbId}"
                : $"dn:{handler?.Dn ?? handler?.Name ?? ""}";
        }
    }
}
