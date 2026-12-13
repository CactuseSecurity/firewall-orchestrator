using FWO.Data.Workflow;

namespace FWO.Services.Workflow
{
    /// <summary>
    /// Binds modelling objects named in a ticket to the owners of its request tasks: the object ids come from the task
    /// data, which the workflow roles can edit, so an object of another owner must not be changed for the ticket.
    /// </summary>
    public static class WorkflowTaskOwners
    {
        /// <summary>
        /// Collects the owners of the given request tasks.
        /// </summary>
        public static HashSet<int> GetTaskOwnerIds(IEnumerable<WfReqTask> tasks)
        {
            return [.. tasks.SelectMany(task => task.Owners).Select(ownerData => ownerData.Owner.Id)];
        }

        /// <summary>
        /// Checks whether a modelling object belongs to one of the owners of the request tasks.
        /// </summary>
        public static bool BelongsToTaskOwner(int? appId, HashSet<int> taskOwnerIds)
        {
            return appId != null && taskOwnerIds.Contains(appId.Value);
        }
    }
}
