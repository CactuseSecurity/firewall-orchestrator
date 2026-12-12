using Newtonsoft.Json;
using System.Text.Json.Serialization;

namespace FWO.Data.Workflow
{
    /// <summary>
    /// Column layout of the workflow task list views, defined by the admin per phase (approval, planning, implementation,
    /// review) and per table (access, address, service, other tasks): the order and the columns hidden in the view of the
    /// implementation tasks only. All phases are stored in one config value.
    /// </summary>
    public class TaskListColumnConfig
    {
        /// <summary>The layout per phase, keyed by the phase name (see <see cref="WorkflowPhases"/>).</summary>
        [JsonProperty("phases"), JsonPropertyName("phases")]
        public Dictionary<string, TaskListPhaseColumnConfig> Phases { get; set; } = [];

        /// <summary>Returns the layout of a phase; an empty layout if none is configured.</summary>
        /// <param name="phase">The phase.</param>
        public TaskListPhaseColumnConfig ForPhase(WorkflowPhases phase)
        {
            return Phases.TryGetValue(phase.ToString(), out TaskListPhaseColumnConfig? phaseConfig) ? phaseConfig : new();
        }

        /// <summary>
        /// Parses the serialized config; an empty config if it is empty or invalid. Null values (phases, a phase, tables, a
        /// table, a key list or a key) are dropped, so that the result holds no null.
        /// </summary>
        /// <param name="serializedConfig">The serialized config.</param>
        public static TaskListColumnConfig Parse(string? serializedConfig)
        {
            if (string.IsNullOrWhiteSpace(serializedConfig))
            {
                return new TaskListColumnConfig();
            }

            try
            {
                return Normalized(System.Text.Json.JsonSerializer.Deserialize<TaskListColumnConfig>(serializedConfig));
            }
            catch (System.Text.Json.JsonException)
            {
                return new TaskListColumnConfig();
            }
        }

        /// <summary>Returns the deserialized config without null values; an empty config for null.</summary>
        /// <param name="config">The deserialized config, whose null values JSON may have set.</param>
        private static TaskListColumnConfig Normalized(TaskListColumnConfig? config)
        {
            TaskListColumnConfig normalized = new();
            foreach ((string phase, TaskListPhaseColumnConfig? phaseConfig) in config?.Phases ?? [])
            {
                if (phaseConfig != null)
                {
                    normalized.Phases[phase] = Normalized(phaseConfig);
                }
            }
            return normalized;
        }

        /// <summary>Returns the layout of a phase without null values.</summary>
        /// <param name="phaseConfig">The deserialized layout of the phase.</param>
        private static TaskListPhaseColumnConfig Normalized(TaskListPhaseColumnConfig phaseConfig)
        {
            TaskListPhaseColumnConfig normalized = new();
            foreach ((string table, TaskListTableColumnConfig? tableConfig) in phaseConfig.Tables ?? [])
            {
                if (tableConfig != null)
                {
                    normalized.Tables[table] = new TaskListTableColumnConfig
                    {
                        Order = [.. (tableConfig.Order ?? []).Where(key => key != null)],
                        HiddenInImplementationView = tableConfig.HiddenInImplementationView == null
                            ? null : [.. tableConfig.HiddenInImplementationView.Where(key => key != null)]
                    };
                }
            }
            return normalized;
        }

        /// <summary>Serializes the config for storing it as a config value.</summary>
        public string ToConfigValue()
        {
            return System.Text.Json.JsonSerializer.Serialize(this);
        }
    }

    /// <summary>Column layout of the tables of the workflow task list view of one phase.</summary>
    public class TaskListPhaseColumnConfig
    {
        /// <summary>The layout per table, keyed by the table name.</summary>
        [JsonProperty("tables"), JsonPropertyName("tables")]
        public Dictionary<string, TaskListTableColumnConfig> Tables { get; set; } = [];

        /// <summary>Returns the layout of a table; an empty layout if none is configured.</summary>
        /// <param name="table">The table name.</param>
        public TaskListTableColumnConfig ForTable(string table)
        {
            return Tables.TryGetValue(table, out TaskListTableColumnConfig? tableConfig) ? tableConfig : new();
        }
    }

    /// <summary>Column layout of one table of the workflow task list views.</summary>
    public class TaskListTableColumnConfig
    {
        /// <summary>The column keys in display order; columns not listed keep their default position.</summary>
        [JsonProperty("order"), JsonPropertyName("order")]
        public List<string> Order { get; set; } = [];

        /// <summary>
        /// The column keys hidden in the view of the implementation tasks only; null if not configured, which hides none
        /// (the columns holding request information only are always hidden there).
        /// </summary>
        [JsonProperty("hidden_in_implementation_view"), JsonPropertyName("hidden_in_implementation_view")]
        public List<string>? HiddenInImplementationView { get; set; }
    }
}
