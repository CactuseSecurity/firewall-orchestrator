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
        /// <summary>Whether a requested access rule belongs to a common service.</summary>
        public const string IsCommonServiceRule = "IsCommonServiceRule";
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
    }

    public class WfReqTaskBase : WfTaskBase
    {
        public const int kAllDevicesId = -1;

        [JsonProperty("request_action"), JsonPropertyName("request_action")]
        public string RequestAction { get; set; } = Workflow.RequestAction.create.ToString();

        [JsonProperty("reason"), JsonPropertyName("reason")]
        public string? Reason { get; set; }

        [JsonProperty("additional_info"), JsonPropertyName("additional_info")]
        public string? AdditionalInfo { get; set; }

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
            AdditionalInfo = reqtask.AdditionalInfo;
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

        public int? GetAddInfoIntValue(string key)
        {
            if (int.TryParse(GetAddInfoValue(key), out int value))
            {
                return value;
            }
            return null;
        }

        public int GetAddInfoIntValueOrZero(string key)
        {
            if (int.TryParse(GetAddInfoValue(key), out int value))
            {
                return value;
            }
            return 0;
        }

        public long? GetAddInfoLongValue(string key)
        {
            if (long.TryParse(GetAddInfoValue(key), out long value))
            {
                return value;
            }
            return null;
        }

        /// <summary>Returns the boolean value stored under the key, or null if there is none.</summary>
        /// <param name="key">Additional info key.</param>
        public bool? GetAddInfoBoolValue(string key)
        {
            if (bool.TryParse(GetAddInfoValue(key), out bool value))
            {
                return value;
            }
            return null;
        }

        /// <summary>Reads the request's common-service flag. Missing or malformed legacy metadata means an ordinary rule.</summary>
        public bool IsCommonServiceRule()
        {
            try
            {
                return GetAddInfoBoolValue(AdditionalInfoKeys.IsCommonServiceRule) ?? false;
            }
            catch (System.Text.Json.JsonException)
            {
                return false;
            }
        }

        public string GetAddInfoValue(string key)
        {
            Dictionary<string, string>? addInfo = GetAddInfos();
            if (addInfo != null && addInfo.TryGetValue(key, out string? value))
            {
                return value;
            }
            return "";
        }

        public void SetAddInfo(string key, string newValue)
        {
            Dictionary<string, string>? addInfo = GetAddInfos();
            if (addInfo == null)
            {
                addInfo = new() { { key, newValue } };
            }
            else
            {
                if (!addInfo.TryAdd(key, newValue))
                {
                    addInfo[key] = newValue;
                }
            }
            AdditionalInfo = System.Text.Json.JsonSerializer.Serialize(addInfo);
        }

        public void RemoveAddInfo(string key)
        {
            Dictionary<string, string>? addInfo = GetAddInfos();
            if (addInfo == null || !addInfo.Remove(key))
            {
                return;
            }
            AdditionalInfo = addInfo.Count > 0 ? System.Text.Json.JsonSerializer.Serialize(addInfo) : null;
        }

        private Dictionary<string, string>? GetAddInfos()
        {
            if (AdditionalInfo != null && AdditionalInfo != "")
            {
                return System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(AdditionalInfo);
            }
            return null;
        }

        public override bool Sanitize()
        {
            bool shortened = base.Sanitize();
            Reason = Reason.SanitizeOpt(ref shortened);
            return shortened;
        }
    }
}
