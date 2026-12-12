using FWO.Config.Api;
using FWO.Data.Workflow;
using System.Collections.Frozen;
using System.Runtime.CompilerServices;

namespace FWO.Ui.Services
{
    /// <summary>
    /// Applies the configured column layout to the tables of the workflow task list views (approval, planning,
    /// implementation and review): per phase the order defined by the admin and the columns the admin hid in the view of
    /// the implementation tasks only. The id column always stays first, the actions column right after it. Columns
    /// missing in a configured order keep their default position.
    /// </summary>
    public static class TaskListColumnLayout
    {
        /// <summary>Visibility showing every access task field, used to collect all columns of a table.</summary>
        private static readonly AccessTaskFieldVisibilityConfig kAllAccessFields = new() { ShowFreeText = true };
        /// <summary>Visibility showing every object task field, used to collect all columns of a table.</summary>
        private static readonly ObjectTaskFieldVisibilityConfig kAllObjectFields = new();
        /// <summary>
        /// The parsed layouts of all phases and tables per config value, so that the list views do not parse them on every
        /// render. Keyed by the string instance, which a config keeps until the value changes; an entry goes when its
        /// string is collected. The layouts are immutable, as all user sessions share them.
        /// </summary>
        private static readonly ConditionalWeakTable<string, FrozenDictionary<(WorkflowPhases, TaskListTable), TableLayout>> kParsedLayouts = [];
        /// <summary>The layout of a table without configuration: default order, no hidden columns.</summary>
        private static readonly TableLayout kDefaultLayout = new([], FrozenSet<string>.Empty);

        /// <summary>The immutable layout of one table.</summary>
        /// <param name="Order">The column keys in the configured order.</param>
        /// <param name="HiddenInImplementationView">The column keys hidden in the view of the implementation tasks only.</param>
        private sealed record TableLayout(IReadOnlyList<string> Order, FrozenSet<string> HiddenInImplementationView);

        /// <summary>
        /// Returns whether the list view of a phase can show the implementation tasks only: in planning, implementation and
        /// review, not in approval.
        /// </summary>
        /// <param name="phase">The phase.</param>
        public static bool HasImplementationView(WorkflowPhases phase) => phase != WorkflowPhases.approval;

        /// <summary>
        /// Returns all columns a table can show in the list view of a phase, in either mode, in the default order, without
        /// the id column, which always stays first. Only the columns its tasks can have are returned: implementation tasks
        /// keep the task type of their request task, so only the access table has rule implementation tasks with their
        /// rule columns (e.g. rule action and device), and only the other tasks table has time object tasks with a time
        /// restriction. Columns switched off in the field visibility settings are returned as well, as they may be switched
        /// on later.
        /// </summary>
        /// <param name="phase">The phase.</param>
        /// <param name="table">The table.</param>
        public static List<TaskListColumn> AllColumns(WorkflowPhases phase, TaskListTable table)
        {
            List<TaskListColumn> columns;
            if (HasImplementationView(phase))
            {
                columns = PlanningColumns(phase, table, PlanningTaskListMode.AllTasks);
                MergeInto(columns, PlanningColumns(phase, table, PlanningTaskListMode.ImplementationTasks));
            }
            else
            {
                columns = ApprovalTaskListRowBuilder.VisibleColumns(table, kAllAccessFields, true, kAllObjectFields, true);
            }
            columns.RemoveAll(column => column.Key == ApprovalTaskListRowBuilder.kId);
            return columns;
        }

        /// <summary>
        /// Returns the columns never shown in the view of the implementation tasks only, as the implementation tasks have no
        /// values for them (e.g. zones and reason, which only request tasks hold); empty for a phase without that view.
        /// </summary>
        /// <param name="phase">The phase.</param>
        /// <param name="table">The table.</param>
        public static HashSet<string> AlwaysHiddenInImplementationView(WorkflowPhases phase, TaskListTable table)
        {
            if (!HasImplementationView(phase))
            {
                return [];
            }
            HashSet<string> implementationKeys = [.. PlanningColumns(phase, table, PlanningTaskListMode.ImplementationTasks).Select(column => column.Key)];
            return [.. AllColumns(phase, table).Select(column => column.Key).Where(key => !implementationKeys.Contains(key))];
        }

        /// <summary>Returns the columns the admin hid in the view of the implementation tasks only.</summary>
        /// <param name="phase">The phase.</param>
        /// <param name="table">The table.</param>
        /// <param name="adminConfig">The admin default layout.</param>
        public static IReadOnlyCollection<string> HiddenInImplementationView(WorkflowPhases phase, TaskListTable table, TaskListColumnConfig adminConfig)
        {
            return adminConfig.ForPhase(phase).ForTable(table.ToString()).HiddenInImplementationView ?? [];
        }

        /// <summary>
        /// Arranges the visible columns of a table by the layout configured for the phase: removes the columns hidden in the
        /// view of the implementation tasks only and orders the others.
        /// </summary>
        /// <param name="phase">The phase of the list view.</param>
        /// <param name="table">The table.</param>
        /// <param name="columns">The visible columns in default order.</param>
        /// <param name="implementationView">Whether only the implementation tasks are shown.</param>
        /// <param name="userConfig">The user configuration holding the admin layout.</param>
        public static List<TaskListColumn> Arrange(WorkflowPhases phase, TaskListTable table, IEnumerable<TaskListColumn> columns,
            bool implementationView, UserConfig userConfig)
        {
            return ArrangeBy(columns, implementationView, CachedLayout(userConfig.ReqTaskListColumns, phase, table));
        }

        /// <summary>
        /// Arranges the visible columns of a table by the layout of a phase: removes the columns hidden in the view of the
        /// implementation tasks only and orders the others; the id column is never hidden or moved.
        /// </summary>
        /// <param name="phase">The phase of the list view.</param>
        /// <param name="table">The table.</param>
        /// <param name="columns">The visible columns in default order.</param>
        /// <param name="implementationView">Whether only the implementation tasks are shown.</param>
        /// <param name="adminConfig">The admin default layout.</param>
        public static List<TaskListColumn> Arrange(WorkflowPhases phase, TaskListTable table, IEnumerable<TaskListColumn> columns,
            bool implementationView, TaskListColumnConfig adminConfig)
        {
            return ArrangeBy(columns, implementationView, ToTableLayout(adminConfig, phase, table));
        }

        /// <summary>
        /// Orders items by the given key order. The items with a key in the order are rearranged among their own positions,
        /// all other items (and the id column) keep their position, so that items unknown to the order stay where they are
        /// by default.
        /// </summary>
        /// <param name="items">The items in default order.</param>
        /// <param name="keyOf">Returns the key of an item.</param>
        /// <param name="order">The keys in the configured order.</param>
        public static List<T> ApplyOrder<T>(IReadOnlyList<T> items, Func<T, string> keyOf, IReadOnlyList<string> order)
        {
            Dictionary<string, int> rank = [];
            foreach (string key in order.Where(key => key != ApprovalTaskListRowBuilder.kId))
            {
                rank.TryAdd(key, rank.Count);
            }
            Queue<T> rankedItems = new(items.Where(item => rank.ContainsKey(keyOf(item))).OrderBy(item => rank[keyOf(item)]));
            return [.. items.Select(item => rank.ContainsKey(keyOf(item)) ? rankedItems.Dequeue() : item)];
        }

        /// <summary>
        /// Arranges the visible columns by the layout of their table: removes the columns hidden in the view of the
        /// implementation tasks only and orders the others; the id column is never hidden or moved.
        /// </summary>
        /// <param name="columns">The visible columns in default order.</param>
        /// <param name="implementationView">Whether only the implementation tasks are shown.</param>
        /// <param name="layout">The layout of the table.</param>
        private static List<TaskListColumn> ArrangeBy(IEnumerable<TaskListColumn> columns, bool implementationView, TableLayout layout)
        {
            List<TaskListColumn> shownColumns = [.. columns.Where(column => column.Key == ApprovalTaskListRowBuilder.kId
                || !implementationView || !layout.HiddenInImplementationView.Contains(column.Key))];
            return ApplyOrder(shownColumns, column => column.Key, layout.Order);
        }

        /// <summary>Returns the layout of a table of a phase in a config value, parsing the value only the first time.</summary>
        /// <param name="configValue">The serialized layout.</param>
        /// <param name="phase">The phase.</param>
        /// <param name="table">The table.</param>
        private static TableLayout CachedLayout(string configValue, WorkflowPhases phase, TaskListTable table)
        {
            if (string.IsNullOrEmpty(configValue))
            {
                return kDefaultLayout;
            }
            FrozenDictionary<(WorkflowPhases, TaskListTable), TableLayout> layouts = kParsedLayouts.GetValue(configValue, value =>
            {
                TaskListColumnConfig config = TaskListColumnConfig.Parse(value);
                return Enum.GetValues<WorkflowPhases>()
                    .SelectMany(eachPhase => Enum.GetValues<TaskListTable>().Select(eachTable => (eachPhase, eachTable)))
                    .ToFrozenDictionary(key => key, key => ToTableLayout(config, key.eachPhase, key.eachTable));
            });
            return layouts.GetValueOrDefault((phase, table), kDefaultLayout);
        }

        /// <summary>Returns an immutable copy of the layout of a table of a phase.</summary>
        /// <param name="config">The layout of all phases and tables.</param>
        /// <param name="phase">The phase.</param>
        /// <param name="table">The table.</param>
        private static TableLayout ToTableLayout(TaskListColumnConfig config, WorkflowPhases phase, TaskListTable table)
        {
            return new([.. config.ForPhase(phase).ForTable(table.ToString()).Order],
                HiddenInImplementationView(phase, table, config).ToFrozenSet());
        }

        /// <summary>
        /// Returns the columns of the list view of a table in a phase showing implementation tasks, in a mode, with every
        /// field and every column its implementation tasks can need; the review also shows the implemented rules.
        /// </summary>
        private static List<TaskListColumn> PlanningColumns(WorkflowPhases phase, TaskListTable table, PlanningTaskListMode mode)
        {
            return PlanningTaskListRowBuilder.VisibleColumns(table, mode, kAllAccessFields, kAllObjectFields,
                PossibleImplementationColumns(table), true, phase == WorkflowPhases.review);
        }

        /// <summary>
        /// Returns the columns the implementation tasks of a table can need. Implementation tasks keep the task type of their
        /// request task: rule columns only for the access table, a time restriction only for the access table (validity of
        /// rules) and the other tasks table (time objects); a free text in every table.
        /// </summary>
        /// <param name="table">The table.</param>
        private static PlanningImplColumns PossibleImplementationColumns(TaskListTable table) => table switch
        {
            TaskListTable.Access => new(PlanningRuleColumns.All, true, true),
            TaskListTable.Other => new(PlanningRuleColumns.None, true, true),
            _ => new(PlanningRuleColumns.None, true, false)
        };

        /// <summary>Adds the columns of the source missing in the target, each right after the column preceding it in the source.</summary>
        private static void MergeInto(List<TaskListColumn> target, IEnumerable<TaskListColumn> source)
        {
            string? previousKey = null;
            foreach (TaskListColumn column in source)
            {
                if (!target.Any(existing => existing.Key == column.Key))
                {
                    int previousIndex = previousKey == null ? -1 : target.FindIndex(existing => existing.Key == previousKey);
                    target.Insert(previousIndex + 1, column);
                }
                previousKey = column.Key;
            }
        }
    }
}
