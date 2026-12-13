using FWO.Api.Client;
using FWO.Data.Workflow;

namespace FWO.Services.Workflow
{
    /// <summary>
    /// Loads the active state matrix configuration of all task types with one query, when the first matrix needs it, for
    /// the matrices of one initialization (see <see cref="StateMatrixDict"/>) instead of one query per task type.
    /// </summary>
    public sealed class StateMatrixConfigurationBatch
    {
        private Dictionary<WfTaskType, StateMatrixConfigurationSnapshot>? snapshots;

        /// <summary>
        /// Hands out the snapshot of a task type. Each snapshot is handed out once, as the matrix taking it keeps and changes
        /// its values; a task type asked for again is loaded on its own.
        /// </summary>
        /// <param name="apiConnection">Connection to load the configuration with.</param>
        /// <param name="taskType">The task type.</param>
        public async Task<StateMatrixConfigurationSnapshot> Take(ApiConnection apiConnection, WfTaskType taskType)
        {
            snapshots ??= await StateMatrixConfigurationRepository.LoadActiveForAllTaskTypes(apiConnection);
            if (snapshots.Remove(taskType, out StateMatrixConfigurationSnapshot? snapshot))
            {
                return snapshot;
            }
            return await StateMatrixConfigurationRepository.Load(apiConnection, taskType);
        }
    }
}
