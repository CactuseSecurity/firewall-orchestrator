using FWO.Config.Api;
using FWO.Data.Workflow;
using FWO.Services.Workflow;

namespace FWO.Ui.Services;

/// <summary>
/// Resolves bundled request tasks for the approval and planning views: the bundles displayed as one, the tasks that
/// receive the same edit and the request task a new implementation task of a bundle is created from.
/// </summary>
internal static class TaskBundleHelper
{
    /// <summary>Groups the tasks into the bundles displayed as one, see <see cref="BundledTaskDisplay.GroupTasks"/>.</summary>
    /// <param name="tasks">The request tasks to group.</param>
    /// <param name="userConfig">The user configuration holding the bundling settings.</param>
    internal static IEnumerable<List<WfReqTask>> GroupTasks(IEnumerable<WfReqTask> tasks, UserConfig userConfig)
        => BundledTaskDisplay.GroupTasks(tasks, userConfig);

    /// <summary>
    /// Returns the number of request tasks as displayed: a bundle displayed as one counts as one task.
    /// </summary>
    /// <param name="tasks">The request tasks of a ticket.</param>
    /// <param name="userConfig">The user configuration holding the bundling settings.</param>
    internal static int CountDisplayedTasks(IEnumerable<WfReqTask> tasks, UserConfig userConfig)
        => BundledTaskDisplay.CountDisplayedTasks(tasks, userConfig);

    /// <summary>
    /// Returns whether bundled tasks are displayed as one: if configured, in all phases, except while a ticket is edited in
    /// the request phase, where each task is edited on its own. So a ticket of the request phase that is only displayed, e.g.
    /// in the ticket overview, shows its bundles like the other phases.
    /// </summary>
    /// <param name="phase">The phase of the view.</param>
    /// <param name="wfHandler">The workflow handler holding the ticket modes.</param>
    /// <param name="userConfig">The user configuration holding the bundling settings.</param>
    internal static bool DisplaysBundlesAsOne(WorkflowPhases phase, WfHandler wfHandler, UserConfig userConfig)
    {
        bool editedInRequestPhase = phase == WorkflowPhases.request && wfHandler.EditTicketMode && !wfHandler.ReadOnlyMode;
        return !editedInRequestPhase && userConfig.ReqDisplayBundledTasksAsOne && userConfig.ReqConsiderBundling;
    }

    /// <summary>
    /// Returns the request task a new implementation task of a group is created from: a single task itself, a bundle
    /// displayed as one its merged request task, which keeps the id of the first task, like automatically created ones.
    /// </summary>
    /// <param name="taskGroup">The request tasks of the group, at least one.</param>
    internal static WfReqTask CreationRequestTask(IReadOnlyList<WfReqTask> taskGroup) => taskGroup.Count > 1
        ? WfHandler.CreateMergedBundleRequestTask([.. taskGroup])
        : taskGroup[0];

    /// <summary>Returns all tasks that must receive the same bundle-level edit.</summary>
    internal static IEnumerable<WfReqTask> GetTasksToUpdate(
        IEnumerable<WfReqTask> ticketTasks, WfReqTask task, UserConfig userConfig)
    {
        string bundleId = task.GetAddInfoValue(AdditionalInfoKeys.FlowBundleId);
        if (!userConfig.ReqDisplayBundledTasksAsOne
            || !userConfig.ReqConsiderBundling
            || string.IsNullOrWhiteSpace(bundleId))
        {
            return [task];
        }

        return ticketTasks.Where(candidate =>
            candidate.TaskType == task.TaskType
            && candidate.StateId == task.StateId
            && candidate.GetAddInfoValue(AdditionalInfoKeys.FlowBundleId) == bundleId).ToList();
    }
}
