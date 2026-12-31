using FWO.Basics;
using Newtonsoft.Json;
using System.Text.Json.Serialization;

namespace FWO.Data.Workflow
{
    /// <summary>
    /// The time object of an implementation task, with what decides whether its name is still taken by the task: the states
    /// of the ticket and of the task, the time the task was finished and the last successful import of its management.
    /// </summary>
    public class ImplementationTimeObject
    {
        [JsonProperty("name"), JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonProperty("start_time"), JsonPropertyName("start_time")]
        public DateTime? StartTime { get; set; }

        [JsonProperty("end_time"), JsonPropertyName("end_time")]
        public DateTime? EndTime { get; set; }

        [JsonProperty("impltask"), JsonPropertyName("impltask")]
        public ImplementationTimeObjectTask? Task { get; set; }

        /// <summary>
        /// Whether the task still takes the name: while its ticket is open, and after that as long as the finished task is
        /// not contained in an import. From then on the imported time objects tell whether the name is in use. A rejected
        /// task created nothing, so it frees the name when the ticket is completed, although it has a stop as well.
        /// </summary>
        /// <param name="ticketCompletedState">Lowest state of a completed ticket.</param>
        /// <param name="rejectedTaskState">State of a rejected task; null if it is not known, a rejected task then takes the
        /// name until the next import like an implemented one.</param>
        public bool TakesName(int ticketCompletedState, int? rejectedTaskState)
        {
            if (Task?.ReqTask?.Ticket is { } ticket && ticket.StateId < ticketCompletedState)
            {
                return true;
            }
            // a task without its own management is implemented on the one of the request task; without both there is no
            // import to wait for
            ImplementationTimeObjectManagement? management = Task?.Management ?? Task?.ReqTask?.Management;
            if (Task?.Stop is not DateTime finished || Task.StateId == rejectedTaskState || management == null)
            {
                return false;
            }
            DateTime? importStart = management.LastImportStart();
            return importStart == null || FwoTime.Utc(importStart.Value) < FwoTime.Utc(finished);
        }
    }

    /// <summary>The implementation task of an <see cref="ImplementationTimeObject"/>.</summary>
    public class ImplementationTimeObjectTask
    {
        [JsonProperty("state_id"), JsonPropertyName("state_id")]
        public int StateId { get; set; }

        [JsonProperty("stop"), JsonPropertyName("stop")]
        public DateTime? Stop { get; set; }

        [JsonProperty("reqtask"), JsonPropertyName("reqtask")]
        public ImplementationTimeObjectRequest? ReqTask { get; set; }

        /// <summary>The management the task is implemented on; null means the management of the request task.</summary>
        [JsonProperty("management"), JsonPropertyName("management")]
        public ImplementationTimeObjectManagement? Management { get; set; }
    }

    /// <summary>The request task an <see cref="ImplementationTimeObjectTask"/> belongs to.</summary>
    public class ImplementationTimeObjectRequest
    {
        [JsonProperty("ticket"), JsonPropertyName("ticket")]
        public ImplementationTimeObjectTicket? Ticket { get; set; }

        /// <summary>The management the request is for; null if it is for all managements.</summary>
        [JsonProperty("management"), JsonPropertyName("management")]
        public ImplementationTimeObjectManagement? Management { get; set; }
    }

    /// <summary>The ticket an <see cref="ImplementationTimeObjectRequest"/> belongs to.</summary>
    public class ImplementationTimeObjectTicket
    {
        [JsonProperty("state_id"), JsonPropertyName("state_id")]
        public int StateId { get; set; }
    }

    /// <summary>The management of an <see cref="ImplementationTimeObjectTask"/> with its last successful import.</summary>
    public class ImplementationTimeObjectManagement
    {
        [JsonProperty("import_controls"), JsonPropertyName("import_controls")]
        public List<ImportControl> Imports { get; set; } = [];

        /// <summary>The super manager, which imports its sub managers and records the import under its own id.</summary>
        [JsonProperty("management"), JsonPropertyName("management")]
        public ImplementationTimeObjectManagement? SuperManager { get; set; }

        /// <summary>Start of the last successful import of the management or of its super manager; null if there is none.</summary>
        public DateTime? LastImportStart()
        {
            DateTime? own = Imports.Max(import => import.StartTime);
            DateTime? viaSuperManager = SuperManager?.LastImportStart();
            return own == null || viaSuperManager > own ? viaSuperManager : own;
        }
    }
}
