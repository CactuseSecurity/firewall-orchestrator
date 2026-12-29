using System.Text.Json.Serialization;
using FWO.Data.RulePositioning;
using Newtonsoft.Json;

namespace FWO.Data.Workflow
{
    public class WfImplTask : WfTaskBase
    {
        [JsonProperty("id"), JsonPropertyName("id")]
        public long Id { get; set; }

        [JsonProperty("reqtask_id"), JsonPropertyName("reqtask_id")]
        public long ReqTaskId { get; set; }

        [JsonProperty("device_id"), JsonPropertyName("device_id")]
        public int? DeviceId { get; set; }

        /// <summary>
        /// Management the task is implemented on. For non-gateway tasks, null means the management of the request
        /// task. For gateway-bound tasks, the management is derived from the gateway and a stored value must match it.
        /// </summary>
        [JsonProperty("mgm_id"), JsonPropertyName("mgm_id")]
        public int? ManagementId { get; set; }

        [JsonProperty("implementation_action"), JsonPropertyName("implementation_action")]
        public string ImplAction { get; set; } = RequestAction.create.ToString();

        [JsonProperty("elements"), JsonPropertyName("elements")]
        public List<WfImplElement> ImplElements { get; set; } = [];

        [JsonProperty("comments"), JsonPropertyName("comments")]
        public List<WfCommentDataHelper> Comments { get; set; } = [];

        [JsonProperty("rule_position"), JsonPropertyName("rule_position")]
        public RulePosition? RulePosition { get; set; }

        /// <summary>Status of the last rule positioning attempt, see <see cref="RulePositioningTaskStatus"/>; null if none was made.</summary>
        [JsonProperty("rule_positioning_status"), JsonPropertyName("rule_positioning_status")]
        public string? RulePositioningStatus { get; set; }

        /// <summary>Failure category of the last failed rule positioning attempt.</summary>
        [JsonProperty("rule_positioning_failure"), JsonPropertyName("rule_positioning_failure")]
        public string? RulePositioningFailure { get; set; }

        /// <summary>Number of rule positioning attempts started for this task.</summary>
        [JsonProperty("rule_positioning_attempts"), JsonPropertyName("rule_positioning_attempts")]
        public int RulePositioningAttempts { get; set; }

        /// <summary>Instant of the start or end of the last rule positioning attempt.</summary>
        [JsonProperty("rule_positioning_time"), JsonPropertyName("rule_positioning_time")]
        public DateTime? RulePositioningTime { get; set; }

        /// <summary>Whether the task holds a rule position or the state of its calculation.</summary>
        public bool HasRulePositioning() => RulePosition != null || RulePositioningStatus != null;

        /// <summary>
        /// Whether the rule position of the task is still to be calculated: the calculation is running or waits for its
        /// first attempt, or it timed out and is retried. A failed or given up calculation is not.
        /// </summary>
        public bool AwaitsRulePositionCalculation() => RulePosition == null
            && (RulePositioningStatus == RulePositioningTaskStatus.kPending
                || (RulePositioningStatus == RulePositioningTaskStatus.kTimedOut
                    && RulePositioningAttempts < RulePositioningTaskStatus.kMaxAttempts));

        /// <summary>
        /// Removes the rule position with the state of its calculation, as for a newly created task, e.g. because the
        /// position was removed in the database after the gateway or management of the task was changed.
        /// </summary>
        public void ClearRulePositioning()
        {
            RulePosition = null;
            RulePositioningStatus = null;
            RulePositioningFailure = null;
            RulePositioningAttempts = 0;
            RulePositioningTime = null;
        }

        /// <summary>
        /// Takes the rule position with the state of its calculation over from another copy of the task, e.g. the one
        /// read back from the database after the position was calculated anew.
        /// </summary>
        /// <param name="implTask">Copy of the task holding the rule position to take over.</param>
        public void TakeOverRulePositioning(WfImplTask implTask)
        {
            RulePosition = implTask.RulePosition?.DeepCopy();
            RulePositioningStatus = implTask.RulePositioningStatus;
            RulePositioningFailure = implTask.RulePositioningFailure;
            RulePositioningAttempts = implTask.RulePositioningAttempts;
            RulePositioningTime = implTask.RulePositioningTime;
        }

        public List<WfImplElement> RemovedElements { get; set; } = [];
        public long TicketId { get; set; }

        /// <summary>
        /// Whether an external request of the ticket of the task carried the provisioning on when the task was read, or
        /// wrote this single task started by its own action: only then does the mark
        /// <see cref="AdditionalInfoKeys.ImplementedAutomatically"/> count, so that the marks a stopped provisioning left
        /// behind need no cleanup. Read only, computed by the database (provisioning_running).
        /// </summary>
        [JsonProperty("provisioning_running"), JsonPropertyName("provisioning_running")]
        public bool ProvisioningRunning { get; set; }

        /// <summary>Separates the uids stored under <see cref="AdditionalInfoKeys.ImplementedRuleUids"/>.</summary>
        public const char kRuleUidSeparator = ',';

        /// <summary>
        /// Uids of the firewall rules the firewall write created, changed or deleted for this task, as the firewall
        /// answered them, shown in the review phase. Read from the additional info, see <see cref="SetImplementedRuleUids"/>.
        /// </summary>
        public List<string> GetImplementedRuleUids() =>
            [.. GetAddInfoValue(AdditionalInfoKeys.ImplementedRuleUids)
                .Split(kRuleUidSeparator, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)];


        public WfImplTask()
        { }

        public WfImplTask(WfImplTask implTask) : base(implTask)
        {
            Id = implTask.Id;
            ReqTaskId = implTask.ReqTaskId;
            ImplAction = implTask.ImplAction;
            DeviceId = implTask.DeviceId;
            ManagementId = implTask.ManagementId;
            ImplElements = implTask.ImplElements;
            Comments = implTask.Comments;
            TakeOverRulePositioning(implTask);
            RemovedElements = implTask.RemovedElements;
            TicketId = implTask.TicketId;
            ProvisioningRunning = implTask.ProvisioningRunning;
        }


        public WfImplTask(WfReqTask reqtask, bool copyComments = true)
        {
            Id = 0;
            Title = reqtask.Title;
            ReqTaskId = reqtask.Id;
            TaskNumber = 0;
            StateId = reqtask.StateId;
            TaskType = reqtask.TaskType;
            ImplAction = reqtask.RequestAction;
            RuleAction = reqtask.RuleAction;
            Tracking = reqtask.Tracking;
            Start = null;
            Stop = null;
            ServiceGroupId = reqtask.ServiceGroupId;
            NetworkGroupId = reqtask.NetworkGroupId;
            UserGroupId = reqtask.UserGroupId;
            CurrentHandler = reqtask.CurrentHandler;
            RecentHandler = reqtask.RecentHandler;
            AssignedGroup = reqtask.AssignedGroup;
            TargetBeginDate = reqtask.TargetBeginDate;
            TargetEndDate = reqtask.TargetEndDate;
            FreeText = reqtask.FreeText;
            DeviceId = null;
            TicketId = reqtask.TicketId;
            if (reqtask.Elements != null && reqtask.Elements.Count > 0)
            {
                if (reqtask.TaskType == WfTaskType.rule_delete.ToString() || reqtask.TaskType == WfTaskType.rule_modify.ToString())
                {
                    DeviceId = reqtask.Elements.FirstOrDefault(element => element.Field == ElemFieldType.rule.ToString())?.DeviceId;
                }
                ImplElements = [];
                foreach (WfReqElement element in reqtask.Elements)
                {
                    ImplElements.Add(new WfImplElement(element));
                }
            }
            if (copyComments)
            {
                foreach (var comm in reqtask.Comments)
                {
                    comm.Comment.Scope = WfObjectScopes.ImplementationTask.ToString();
                    Comments.Add(comm);
                }
            }
        }

        public override bool Sanitize()
        {
            bool shortened = base.Sanitize();
            return shortened;
        }

        public List<NwObjectElement> GetNwObjectElements(ElemFieldType field)
        {
            List<NwObjectElement> elements = [];
            foreach (var implElem in ImplElements)
            {
                if (implElem.Field == field.ToString())
                {
                    NwObjectElement element = new()
                    {
                        ElemId = implElem.Id,
                        TaskId = implElem.ImplTaskId,
                        NetworkId = implElem.NetworkId,
                        FlowNetworkObjectId = implElem.FlowNetworkObjectId,
                        FlowNetworkGroupId = implElem.FlowNetworkGroupId,
                        Name = implElem.Name,
                        GroupName = implElem.GroupName ?? ""
                    };
                    ApplyNetworkAddress(element, implElem.Cidr, implElem.CidrEnd, implElem.IpString, implElem.IpEnd);
                    elements.Add(element);
                }
            }
            return elements;
        }

        public List<NwServiceElement> GetServiceElements()
        {
            List<NwServiceElement> elements = [];
            foreach (var implElem in ImplElements)
            {
                if (implElem.Field == ElemFieldType.service.ToString())
                {
                    elements.Add(new NwServiceElement()
                    {
                        ElemId = implElem.Id,
                        TaskId = implElem.ImplTaskId,
                        Port = implElem.Port,
                        PortEnd = implElem.PortEnd,
                        ProtoId = implElem.ProtoId ?? 0,
                        HasProtocol = implElem.ProtoId != null,
                        ServiceId = implElem.ServiceId,
                        FlowServiceObjectId = implElem.FlowServiceObjectId,
                        FlowServiceGroupId = implElem.FlowServiceGroupId,
                        Name = implElem.Name,
                        GroupName = implElem.GroupName
                    });
                }
            }
            return elements;
        }

        /// <summary>
        /// Stores the uids of the firewall rules written for this task in the additional info, replacing those of an
        /// earlier write; blank and repeated uids are left out, and no uid removes the entry.
        /// </summary>
        /// <param name="ruleUids">Uids of the written rules.</param>
        public void SetImplementedRuleUids(IEnumerable<string> ruleUids)
        {
            List<string> uids = [.. ruleUids.Where(uid => !string.IsNullOrWhiteSpace(uid)).Select(uid => uid.Trim()).Distinct()];
            if (uids.Count == 0)
            {
                RemoveAddInfo(AdditionalInfoKeys.ImplementedRuleUids);
                return;
            }
            SetAddInfo(AdditionalInfoKeys.ImplementedRuleUids, string.Join(kRuleUidSeparator, uids));
        }

        /// <summary>
        /// Whether the provisioning writes this task to the firewall itself, as stored in the additional info, see
        /// <see cref="AdditionalInfoKeys.ImplementedAutomatically"/>; the mark counts only while the provisioning of the
        /// ticket runs, see <see cref="ProvisioningRunning"/>. Additional info that is no JSON object of strings, e.g.
        /// written by an integration over the API, holds no mark: the task is shown like any other, so that a malformed
        /// task cannot break the page or the provisioning it is read in.
        /// </summary>
        public bool IsImplementedAutomatically()
        {
            try
            {
                return GetAddInfoBoolValue(AdditionalInfoKeys.ImplementedAutomatically) == true;
            }
            catch (System.Text.Json.JsonException)
            {
                return false;
            }
        }

        /// <summary>
        /// Stores in the additional info whether the provisioning writes this task to the firewall itself; false removes
        /// the entry.
        /// </summary>
        /// <param name="implementedAutomatically">Whether the task is written automatically.</param>
        public void SetImplementedAutomatically(bool implementedAutomatically)
        {
            if (implementedAutomatically)
            {
                SetAddInfo(AdditionalInfoKeys.ImplementedAutomatically, bool.TrueString.ToLowerInvariant());
                return;
            }
            RemoveAddInfo(AdditionalInfoKeys.ImplementedAutomatically);
        }

        /// <summary>The distinct, non-empty uids of the existing rules the task names, in the order of its elements.</summary>
        public List<string> GetRuleUids() =>
            [.. GetRuleElements().Select(rule => rule.RuleUid).Where(uid => !string.IsNullOrWhiteSpace(uid)).Distinct()];

        public List<NwRuleElement> GetRuleElements()
        {
            List<NwRuleElement> elements = [];
            foreach (var implElem in ImplElements)
            {
                if (implElem.Field == ElemFieldType.rule.ToString())
                {
                    elements.Add(new NwRuleElement()
                    {
                        ElemId = implElem.Id,
                        TaskId = implElem.ImplTaskId,
                        RuleUid = implElem.RuleUid ?? "",
                        Name = implElem.Name
                    });
                }
            }
            return elements;
        }
    }
}
