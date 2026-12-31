using FWO.Basics;
using Newtonsoft.Json;
using System.Text.Json.Serialization;

namespace FWO.Data.Workflow
{
    /// <summary>
    /// Whether the requester enters the affected devices in an access request task. Devices entered there take
    /// precedence over the path analysis algorithm when the implementation tasks are created automatically.
    /// </summary>
    public enum ReqDeviceInputOptions
    {
        /// <summary>No device field in the request task.</summary>
        never,
        /// <summary>Mandatory device field; one implementation task per selected device.</summary>
        enterInReqTask,
        /// <summary>Like enterInReqTask, but selecting all devices creates exactly one implementation task.</summary>
        oneTaskForAllDevices
    }

    public struct AdditionalInfoKeys
    {
        public const string ConnId = "ConnId";
        public const string ReqOwner = "ReqOwner";
        public const string GrpName = "GrpName";
        /// <summary>
        /// Modelling object type of the group of a group task (a name of ModellingTypes.ModObjectType, e.g. "AppRole"),
        /// which the firewall write takes instead of guessing it from the group name.
        /// </summary>
        public const string GrpType = "GrpType";
        public const string GroupId = "GroupId";
        public const string RequestContactName = "requestContactName";
        public const string RequestContactId = "requestContactId";
        public const string RequestorName = "requestorName";
        public const string RequestorId = "requestorId";
        /// <summary>
        /// Dn (else login name) of the user who called the createTicket REST endpoint, taken from the JWT; unlike
        /// <see cref="RequestorName"/> and <see cref="RequestorId"/> it cannot be chosen by the caller.
        /// </summary>
        public const string ActualRequester = "actualRequester";
        public const string ExtIcketId = "ExtIcketId";
        public const string AppRoleId = "AppRoleId";
        public const string SvcGrpId = "SvcGrpId";
        public const string FlowBundleId = "FlowBundleId";
        /// <summary>Dn of the user who last worked on the request task in the planning phase, see the four eyes principle of the review.</summary>
        public const string Planner = "Planner";
        /// <summary>Stored result ("true" or "false") of the compliance check of an access task.</summary>
        public const string ComplianceOk = "compliance_ok";
        /// <summary>Extra configurations of the modelled connection as requested, see ModellingRequestExtraConfigs.</summary>
        public const string ExtraConfigs = "ExtraConfigs";
        /// <summary>Extra configurations of the interface the modelled connection uses, as requested.</summary>
        public const string InterfaceExtraConfigs = "InterfaceExtraConfigs";
        /// <summary>
        /// Marker of the modelled connection of a rule task (e.g. "FWOC123"), by which rules written for it are found
        /// again (Guardicore: the rule comment).
        /// </summary>
        public const string ConnMarker = "ConnMarker";
        /// <summary>
        /// Name "key: value" of the label a group task of a management that writes labels writes (an app role, app zone or
        /// network area with its value in the configured format), e.g. "AppRole: FWO-Produktion (AR5003080-005)".
        /// </summary>
        public const string LabelName = "LabelName";
        /// <summary>
        /// Name "key: value" of the existing label of the group under another value (former name or format), which the
        /// firewall write renames to <see cref="LabelName"/>; absent if the label keeps its name.
        /// </summary>
        public const string FormerLabelName = "FormerLabelName";
        /// <summary>
        /// Uids of the firewall rules the firewall write created, changed or deleted for an implementation task, as the
        /// firewall answered them, separated by <see cref="WfImplTask.kRuleUidSeparator"/>; shown in the review phase.
        /// </summary>
        public const string ImplementedRuleUids = "ImplementedRuleUids";
        /// <summary>
        /// "true" if the provisioning writes the implementation task to the firewall itself, so no person implements it;
        /// set by the middleware whenever it builds the provisioning work list, absent otherwise. The mark counts only
        /// while a request of the ticket carries the provisioning on, see <see cref="WfImplTask.ProvisioningRunning"/>.
        /// </summary>
        public const string ImplementedAutomatically = "ImplementedAutomatically";
    }

    public class WfReqTaskBase : WfTaskBase
    {
        public const int kAllDevicesId = -1;

        [JsonProperty("request_action"), JsonPropertyName("request_action")]
        public string RequestAction { get; set; } = Workflow.RequestAction.create.ToString();

        [JsonProperty("reason"), JsonPropertyName("reason")]
        public string? Reason { get; set; }

        [JsonProperty("last_recert_date"), JsonPropertyName("last_recert_date")]
        public DateTime? LastRecertDate { get; set; }

        [JsonProperty("mgm_id"), JsonPropertyName("mgm_id")]
        public int? ManagementId { get; set; }

        [JsonProperty("locked"), JsonPropertyName("locked")]
        public bool Locked { get; set; }

        [JsonProperty("devices"), JsonPropertyName("devices")]
        public string SelectedDevices
        {
            get => System.Text.Json.JsonSerializer.Serialize<List<int>>(DeviceList) ?? throw new JsonException("DeviceList could not be parsed.");
            set
            {
                if (value != null && value != "")
                {
                    DeviceList = System.Text.Json.JsonSerializer.Deserialize<List<int>>(value) ?? throw new JsonException("value could not be parsed.");
                }
            }
        }

        protected List<int> DeviceList { get; set; } = [];


        public WfReqTaskBase()
        { }

        public WfReqTaskBase(WfReqTaskBase reqtask) : base(reqtask)
        {
            RequestAction = reqtask.RequestAction;
            Reason = reqtask.Reason;
            LastRecertDate = reqtask.LastRecertDate;
            SelectedDevices = reqtask.SelectedDevices;
            ManagementId = reqtask.ManagementId;
            Locked = reqtask.Locked;
        }

        public virtual List<int> GetDeviceList()
        {
            return DeviceList;
        }

        public bool HasAllDevicesSelected()
        {
            return GetDeviceList().Contains(kAllDevicesId);
        }

        public virtual List<int> GetResolvedDeviceList(List<Device> devices)
        {
            if (HasAllDevicesSelected())
            {
                return [.. devices.Select(device => device.Id)];
            }
            return GetDeviceList();
        }

        public void SetDeviceList(List<int> deviceIds)
        {
            DeviceList = [.. deviceIds];
        }

        public void SetDeviceList(List<Device> devList)
        {
            SetDeviceList([.. devList.Select(dev => dev.Id)]);
        }

        public override bool Sanitize()
        {
            bool shortened = base.Sanitize();
            Reason = Reason.SanitizeOpt(ref shortened);
            return shortened;
        }
    }
}
