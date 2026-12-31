using FWO.Basics;
using Newtonsoft.Json;
using System.Text.Json.Serialization;

namespace FWO.Data.Workflow
{
    public class WfTicketBase : WfStatefulObject
    {
        [JsonProperty("id"), JsonPropertyName("id")]
        public long Id { get; set; }

        [JsonProperty("title"), JsonPropertyName("title")]
        public string Title { get; set; } = "";

        [JsonProperty("date_created"), JsonPropertyName("date_created")]
        public DateTime CreationDate { get; set; }

        [JsonProperty("date_completed"), JsonPropertyName("date_completed")]
        public DateTime? CompletionDate { get; set; }

        [JsonProperty("requester"), JsonPropertyName("requester")]
        public UiUser? Requester { get; set; }

        [JsonProperty("requester_dn"), JsonPropertyName("requester_dn")]
        public string? RequesterDn { get; set; } = "";

        [JsonProperty("requester_group"), JsonPropertyName("requester_group")]
        public string? RequesterGroup { get; set; }

        [JsonProperty("additional_info"), JsonPropertyName("additional_info")]
        public string? AdditionalInfo { get; set; }

        [JsonProperty("tenant_id"), JsonPropertyName("tenant_id")]
        public int? TenantId { get; set; }

        [JsonProperty("reason"), JsonPropertyName("reason")]
        public string? Reason { get; set; }

        [JsonProperty("external_ticket_id"), JsonPropertyName("external_ticket_id")]
        public string? ExternalTicketId { get; set; }

        [JsonProperty("external_ticket_source"), JsonPropertyName("external_ticket_source")]
        public int? ExternalTicketSource { get; set; }

        [JsonProperty("pre_workflow_ticket_reference"), JsonPropertyName("pre_workflow_ticket_reference")]
        public string? PreWorkflowTicketReference { get; set; }

        [JsonProperty("ticket_deadline"), JsonPropertyName("ticket_deadline")]
        public DateOnly? DeadlineDate { get; set; }

        /// <summary>Calendar value for existing date editors and workflow helpers.</summary>
        [Newtonsoft.Json.JsonIgnore, System.Text.Json.Serialization.JsonIgnore]
        public DateTime? Deadline
        {
            get => DeadlineDate?.ToDateTime(TimeOnly.MinValue);
            set => DeadlineDate = FWO.Basics.FwoTime.CalendarDate(value);
        }

        [JsonProperty("ticket_priority"), JsonPropertyName("ticket_priority")]
        public int? Priority { get; set; }

        [JsonProperty("locked"), JsonPropertyName("locked")]
        // Locks request-task content and structure, but not ticket header metadata such as title, priority, deadline, or reason.
        public bool Locked { get; set; }


        public WfTicketBase()
        { }

        public WfTicketBase(WfTicketBase ticket) : base(ticket)
        {
            Id = ticket.Id;
            Title = ticket.Title;
            CreationDate = ticket.CreationDate;
            CompletionDate = ticket.CompletionDate;
            Requester = ticket.Requester;
            RequesterDn = ticket.RequesterDn;
            RequesterGroup = ticket.RequesterGroup;
            AdditionalInfo = ticket.AdditionalInfo;
            TenantId = ticket.TenantId;
            Reason = ticket.Reason;
            ExternalTicketId = ticket.ExternalTicketId;
            ExternalTicketSource = ticket.ExternalTicketSource;
            PreWorkflowTicketReference = ticket.PreWorkflowTicketReference;
            Deadline = ticket.Deadline;
            Priority = ticket.Priority;
            Locked = ticket.Locked;
        }

        public override bool Sanitize()
        {
            bool shortened = base.Sanitize();
            Title = Title.SanitizeMand(ref shortened);
            RequesterDn = RequesterDn.SanitizeLdapPathOpt(ref shortened);
            RequesterGroup = RequesterGroup.SanitizeLdapPathOpt(ref shortened);
            Reason = Reason.SanitizeOpt(ref shortened);
            ExternalTicketId = ExternalTicketId.SanitizeOpt(ref shortened);
            PreWorkflowTicketReference = PreWorkflowTicketReference.SanitizeOpt(ref shortened);
            return shortened;
        }

        /// <summary>
        /// Gets a string value from the ticket's optional JSON additional information.
        /// Malformed or non-object JSON is treated as missing information.
        /// </summary>
        /// <param name="key">The additional-information key to read.</param>
        /// <returns>The stored value, or an empty string when it is unavailable or malformed.</returns>
        public string GetAdditionalInfoValue(string key)
        {
            if (string.IsNullOrWhiteSpace(AdditionalInfo))
            {
                return "";
            }

            try
            {
                Dictionary<string, string>? additionalInfo = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(AdditionalInfo);
                return additionalInfo != null && additionalInfo.TryGetValue(key, out string? value) ? value : "";
            }
            catch (System.Text.Json.JsonException)
            {
                return "";
            }
        }
    }
}
