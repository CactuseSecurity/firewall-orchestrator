using FWO.Data.Workflow;
using SoPro.FancyTable.Components;
using System.Text.Json;

namespace FWO.Ui.Services
{
    /// <summary>
    /// Reads and updates the personal column layout of the workflow task list tables, stored per user in one config value:
    /// per phase and table the columns in the order the user arranged them, with their widths and whether they are hidden.
    /// </summary>
    public static class TaskListUserColumnLayout
    {
        /// <summary>Returns the stored layout of a table of a phase; empty if none is stored or the value is invalid.</summary>
        /// <param name="configValue">The serialized layouts of all phases and tables.</param>
        /// <param name="phase">The phase of the list view.</param>
        /// <param name="table">The table.</param>
        public static IReadOnlyList<FancyColumnLayout> Get(string configValue, WorkflowPhases phase, TaskListTable table)
        {
            return Parse(configValue).GetValueOrDefault(phase.ToString())?.GetValueOrDefault(table.ToString()) ?? [];
        }

        /// <summary>
        /// Returns the config value with the layout of a table of a phase replaced by the layout the table reports. Stored
        /// columns the table does not show right now (e.g. in the other mode or in a ticket without such tasks) keep their
        /// entry, right after the column preceding them in the stored layout.
        /// </summary>
        /// <param name="configValue">The serialized layouts of all phases and tables.</param>
        /// <param name="phase">The phase of the list view.</param>
        /// <param name="table">The table.</param>
        /// <param name="layout">The layout of all columns the table shows, in display order.</param>
        public static string Update(string configValue, WorkflowPhases phase, TaskListTable table, IReadOnlyList<FancyColumnLayout> layout)
        {
            Dictionary<string, Dictionary<string, List<FancyColumnLayout>>> layouts = Parse(configValue);
            if (!layouts.TryGetValue(phase.ToString(), out Dictionary<string, List<FancyColumnLayout>>? tables))
            {
                tables = [];
                layouts[phase.ToString()] = tables;
            }
            tables[table.ToString()] = Merged(layout, tables.GetValueOrDefault(table.ToString()) ?? []);
            return JsonSerializer.Serialize(layouts);
        }

        /// <summary>Adds the stored entries missing in the layout, each right after the entry preceding it in the stored layout.</summary>
        /// <param name="layout">The layout the table reports.</param>
        /// <param name="stored">The stored layout.</param>
        private static List<FancyColumnLayout> Merged(IReadOnlyList<FancyColumnLayout> layout, List<FancyColumnLayout> stored)
        {
            List<FancyColumnLayout> merged = [.. layout];
            string? previousKey = null;
            foreach (FancyColumnLayout entry in stored)
            {
                if (!merged.Exists(existing => existing.Key == entry.Key))
                {
                    int previousIndex = previousKey == null ? -1 : merged.FindIndex(existing => existing.Key == previousKey);
                    merged.Insert(previousIndex + 1, entry);
                }
                previousKey = entry.Key;
            }
            return merged;
        }

        /// <summary>Parses the config value; empty if it is empty or invalid. Null tables and entries without key are dropped.</summary>
        /// <param name="configValue">The serialized layouts of all phases and tables.</param>
        private static Dictionary<string, Dictionary<string, List<FancyColumnLayout>>> Parse(string configValue)
        {
            if (string.IsNullOrWhiteSpace(configValue))
            {
                return [];
            }
            try
            {
                Dictionary<string, Dictionary<string, List<FancyColumnLayout>?>?> parsed =
                    JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, List<FancyColumnLayout>?>?>>(configValue) ?? [];
                return parsed.Where(phase => phase.Value != null).ToDictionary(phase => phase.Key, phase => phase.Value!
                    .Where(table => table.Value != null)
                    .ToDictionary(table => table.Key, table => table.Value!.Where(entry => entry?.Key != null).ToList()));
            }
            catch (JsonException)
            {
                return [];
            }
        }
    }
}
