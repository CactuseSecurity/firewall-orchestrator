using FWO.Basics;
using FWO.Config.Api;
using FWO.Data.Workflow;

namespace FWO.Ui.Services
{
    /// <summary>
    /// Decides whether the workflow task views explain why their zone columns stay empty: no designated zone matrix is
    /// configured (Settings > Network matrix).
    /// </summary>
    public static class ZoneMatrixHint
    {
        /// <summary>Text key of the hint.</summary>
        public const string kTextKey = "U8009";

        /// <summary>Roles that may resolve address ranges to the zones of the designated zone matrix.</summary>
        public static readonly IReadOnlyList<string> kZoneResolutionRoles =
            [.. Roles.ZoneResolutionRolesList.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)];

        /// <summary>
        /// Returns whether the hint is shown: no designated zone matrix is configured, the user would see zones (a role
        /// that may resolve them) and the tasks have zone columns (access tasks or network object and group tasks).
        /// </summary>
        /// <param name="userConfig">The configuration of the user.</param>
        /// <param name="taskGroups">The displayed request tasks, grouped into single tasks and bundles.</param>
        public static bool IsShown(UserConfig userConfig, IEnumerable<List<WfReqTask>> taskGroups)
        {
            if (userConfig.DesignatedZoneMatrixId > 0 || !userConfig.CanUseAnyRole(kZoneResolutionRoles))
            {
                return false;
            }
            List<TaskListTable> tables = ApprovalTaskListRowBuilder.UsedTables(taskGroups);
            return tables.Contains(TaskListTable.Access) || tables.Contains(TaskListTable.Address);
        }
    }
}
