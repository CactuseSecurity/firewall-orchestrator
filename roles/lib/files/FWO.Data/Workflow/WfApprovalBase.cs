using FWO.Basics;
using Newtonsoft.Json;
using System.Text.Json.Serialization;

namespace FWO.Data.Workflow
{
    public class WfApprovalBase : WfStatefulObject
    {
        [JsonProperty("date_opened"), JsonPropertyName("date_opened")]
        public DateTime DateOpened { get; set; } = DateTime.UtcNow;

        [JsonProperty("approval_date"), JsonPropertyName("approval_date")]
        public DateTime? ApprovalDate { get; set; }

        [JsonProperty("approval_deadline"), JsonPropertyName("approval_deadline")]
        public DateOnly? DeadlineDate { get; set; }

        /// <summary>Calendar value for existing date editors and workflow helpers.</summary>
        [Newtonsoft.Json.JsonIgnore, System.Text.Json.Serialization.JsonIgnore]
        public DateTime? Deadline
        {
            get => DeadlineDate?.ToDateTime(TimeOnly.MinValue);
            set => DeadlineDate = FWO.Basics.FwoTime.CalendarDate(value);
        }

        [JsonProperty("approver_group"), JsonPropertyName("approver_group")]
        public string? ApproverGroup { get; set; }

        [JsonProperty("approver"), JsonPropertyName("approver")]
        public string? ApproverDn { get; set; } = "";

        [JsonProperty("tenant_id"), JsonPropertyName("tenant_id")]
        public int? TenantId { get; set; }

        [JsonProperty("initial_approval"), JsonPropertyName("initial_approval")]
        public bool InitialApproval { get; set; } = true;


        public WfApprovalBase()
        { }

        public WfApprovalBase(WfApprovalBase approval) : base(approval)
        {
            DateOpened = approval.DateOpened;
            ApprovalDate = approval.ApprovalDate;
            Deadline = approval.Deadline;
            ApproverGroup = approval.ApproverGroup;
            ApproverDn = approval.ApproverDn;
            TenantId = approval.TenantId;
            InitialApproval = approval.InitialApproval;
        }

        public override bool Sanitize()
        {
            bool shortened = base.Sanitize();
            ApproverGroup = ApproverGroup.SanitizeLdapPathOpt(ref shortened);
            ApproverDn = ApproverDn.SanitizeLdapPathOpt(ref shortened);
            return shortened;
        }
    }
}
