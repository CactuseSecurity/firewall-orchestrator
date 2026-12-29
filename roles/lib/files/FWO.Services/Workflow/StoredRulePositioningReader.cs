using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Data.Workflow;

namespace FWO.Services.Workflow;

/// <summary>
/// Reads the stored rule positions of implementation tasks with the state of their calculation into the loaded tasks, so
/// that an open page shows a position the middleware calculated after the tasks were loaded.
/// </summary>
public static class StoredRulePositioningReader
{
    /// <summary>
    /// Reads the stored rule positions of implementation tasks and takes them over into the tasks.
    /// </summary>
    /// <param name="apiConnection">Connection with the permissions of the user of the page.</param>
    /// <param name="implementationTasks">Stored implementation tasks to update.</param>
    /// <returns>Number of tasks whose rule position or state of its calculation changed.</returns>
    public static async Task<int> Refresh(ApiConnection apiConnection, IReadOnlyCollection<WfImplTask> implementationTasks)
    {
        List<long> ids = [.. implementationTasks.Select(task => task.Id).Where(id => id > 0).Distinct()];
        if (ids.Count == 0)
        {
            return 0;
        }
        List<WfImplTask>? storedTasks = await apiConnection.SendQueryAsync<List<WfImplTask>>(
            RequestQueries.getImplTasksRulePositioning, new { ids });
        return TakeOver(implementationTasks, storedTasks ?? []);
    }

    /// <summary>Takes the stored rule positions over into the tasks with the same ids.</summary>
    /// <param name="implementationTasks">Loaded implementation tasks to update.</param>
    /// <param name="storedTasks">Implementation tasks as read from the database.</param>
    /// <returns>Number of tasks whose rule position or state of its calculation changed.</returns>
    internal static int TakeOver(IEnumerable<WfImplTask> implementationTasks, IEnumerable<WfImplTask> storedTasks)
    {
        Dictionary<long, WfImplTask> storedById = storedTasks.GroupBy(task => task.Id).ToDictionary(group => group.Key, group => group.First());
        int changed = 0;
        foreach (WfImplTask implementationTask in implementationTasks)
        {
            if (storedById.TryGetValue(implementationTask.Id, out WfImplTask? storedTask))
            {
                changed += IsChanged(implementationTask, storedTask) ? 1 : 0;
                implementationTask.TakeOverRulePositioning(storedTask);
            }
        }
        return changed;
    }

    /// <summary>Whether the stored rule positioning of a task differs from the loaded one.</summary>
    private static bool IsChanged(WfImplTask implementationTask, WfImplTask storedTask) =>
        (implementationTask.RulePosition == null) != (storedTask.RulePosition == null)
        || implementationTask.RulePositioningStatus != storedTask.RulePositioningStatus
        || implementationTask.RulePositioningFailure != storedTask.RulePositioningFailure
        || implementationTask.RulePositioningAttempts != storedTask.RulePositioningAttempts
        || implementationTask.RulePositioningTime != storedTask.RulePositioningTime;
}
