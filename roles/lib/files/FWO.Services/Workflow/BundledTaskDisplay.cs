using FWO.Config.Api;
using FWO.Data.Workflow;

namespace FWO.Services.Workflow
{
    /// <summary>
    /// Groups bundled request tasks as they are displayed, so that the workflow pages, the ticket report and its exports
    /// show and count a bundle the same way.
    /// </summary>
    public static class BundledTaskDisplay
    {
        /// <summary>
        /// Groups the tasks into the bundles displayed as one, each ordered by task id: if bundled tasks are displayed
        /// as one, tasks with the same bundle id and state form one group; object and group tasks and unbundled tasks
        /// always form a group of their own.
        /// </summary>
        /// <param name="tasks">The request tasks to group.</param>
        /// <param name="userConfig">The user configuration holding the bundling settings.</param>
        public static IEnumerable<List<WfReqTask>> GroupTasks(IEnumerable<WfReqTask> tasks, UserConfig userConfig)
        {
            if (!userConfig.ReqDisplayBundledTasksAsOne || !userConfig.ReqConsiderBundling)
            {
                return tasks.Select(task => new List<WfReqTask> { task });
            }

            return tasks.GroupBy(task =>
            {
                if (WfObjectTaskHelper.IsManagementObjectTask(task.TaskType))
                {
                    return $"task:{task.Id}";
                }

                string bundleId = task.GetAddInfoValue(AdditionalInfoKeys.FlowBundleId);
                return string.IsNullOrWhiteSpace(bundleId)
                    ? $"task:{task.Id}"
                    : $"bundle:{bundleId}:state:{task.StateId}";
            }).Select(group => group.OrderBy(task => task.Id).ToList());
        }

        /// <summary>
        /// Returns the number of request tasks as displayed: a bundle displayed as one counts as one task.
        /// </summary>
        /// <param name="tasks">The request tasks of a ticket.</param>
        /// <param name="userConfig">The user configuration holding the bundling settings.</param>
        public static int CountDisplayedTasks(IEnumerable<WfReqTask> tasks, UserConfig userConfig) => GroupTasks(tasks, userConfig).Count();
    }
}
