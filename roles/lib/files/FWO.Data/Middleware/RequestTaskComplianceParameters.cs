using System.Text.Json.Serialization;

namespace FWO.Data.Middleware
{
    /// <summary>
    /// Request of the middleware endpoint <c>Workflow/RequestTaskCompliance</c>, which checks the access tasks of a stored
    /// workflow ticket against the policies of the conditional auto-promote actions with the rights of the middleware server.
    /// </summary>
    public sealed class RequestTaskComplianceParameters
    {
        /// <summary>Database id of the workflow ticket whose access tasks are checked.</summary>
        [JsonPropertyName("ticketId")]
        public long TicketId { get; set; }

        /// <summary>Optional options of the check; an empty object selects the defaults.</summary>
        [JsonPropertyName("options")]
        public RequestTaskComplianceOptions Options { get; set; } = new();
    }

    /// <summary>
    /// Options of the compliance check of the access tasks of a workflow ticket.
    /// </summary>
    public sealed class RequestTaskComplianceOptions
    {
        /// <summary>
        /// Checks all access tasks, ignoring stored positive results. Omitted, null or false reports tasks with a
        /// stored positive result as compliant without checking them again.
        /// </summary>
        [JsonPropertyName("recheckAll")]
        public bool? RecheckAll { get; set; }

        /// <summary>Maximum number of returned task results; omitted or null returns a page of the maximum size.</summary>
        [JsonPropertyName("limit")]
        public int? Limit { get; set; }

        /// <summary>Number of task results skipped before the first returned one; omitted or null skips none.</summary>
        [JsonPropertyName("offset")]
        public int? Offset { get; set; }
    }

    /// <summary>
    /// Compliance result of one access task of a workflow ticket.
    /// </summary>
    public sealed class RequestTaskComplianceResponse
    {
        /// <summary>Maximum number of violation reasons returned per task.</summary>
        public const int kMaxReasons = 100;

        /// <summary>Database id of the checked request task.</summary>
        [JsonPropertyName("taskId")]
        public long TaskId { get; set; }

        /// <summary>Whether the task complies with all policies of the conditional policy checks.</summary>
        [JsonPropertyName("isCompliant")]
        public bool IsCompliant { get; set; }

        /// <summary>Distinct violation reasons of the task, at most <see cref="kMaxReasons"/>; empty if compliant.</summary>
        [JsonPropertyName("reasons")]
        public List<string> Reasons { get; set; } = [];

        /// <summary>True if the task has more than <see cref="kMaxReasons"/> violation reasons and the list was cut.</summary>
        [JsonPropertyName("reasonsTruncated")]
        public bool ReasonsTruncated { get; set; }
    }
}
