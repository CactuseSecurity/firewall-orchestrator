using FWO.Basics;
using Newtonsoft.Json;
using System.Text.Json.Serialization;

namespace FWO.Data.Workflow
{
    public enum WfTaskType
    {
        master = 0,
        generic = 1,
        access = 2,
        rule_delete = 3,
        rule_modify = 4,
        group_create = 5,
        group_modify = 6,
        group_delete = 7,
        object_create = 8,
        object_modify = 9,
        new_interface = 11
    }

    public enum RequestAction
    {
        create,
        delete,
        modify,
        unchanged,
        addAfterCreation
    }

    public class WfTaskBase : WfStatefulObject
    {
        [JsonProperty("title"), JsonPropertyName("title")]
        public string Title { get; set; } = "";

        [JsonProperty("task_number"), JsonPropertyName("task_number")]
        public int TaskNumber { get; set; }

        [JsonProperty("task_type"), JsonPropertyName("task_type")]
        public string TaskType { get; set; } = WfTaskType.access.ToString();

        /// <summary>Whether a task type changes or deletes an existing rule: rule_modify or rule_delete.</summary>
        public static bool IsRuleChangeOrDelete(string taskType) =>
            taskType == nameof(WfTaskType.rule_modify) || taskType == nameof(WfTaskType.rule_delete);

        [JsonProperty("rule_action"), JsonPropertyName("rule_action")]
        public int? RuleAction { get; set; }

        [JsonProperty("rule_tracking"), JsonPropertyName("rule_tracking")]
        public int? Tracking { get; set; }

        [JsonProperty("start"), JsonPropertyName("start")]
        public DateTime? Start { get; set; }

        [JsonProperty("stop"), JsonPropertyName("stop")]
        public DateTime? Stop { get; set; }

        [JsonProperty("svc_grp_id"), JsonPropertyName("svc_grp_id")]
        public int? ServiceGroupId { get; set; }

        [JsonProperty("nw_obj_grp_id"), JsonPropertyName("nw_obj_grp_id")]
        public int? NetworkGroupId { get; set; }

        [JsonProperty("user_grp_id"), JsonPropertyName("user_grp_id")]
        public int? UserGroupId { get; set; }

        [JsonProperty("free_text"), JsonPropertyName("free_text")]
        public string? FreeText { get; set; }

        [JsonProperty("target_begin_date"), JsonPropertyName("target_begin_date")]
        public DateTime? TargetBeginDate { get; set; }

        [JsonProperty("target_end_date"), JsonPropertyName("target_end_date")]
        public DateTime? TargetEndDate { get; set; }

        /// <summary>Bookkeeping values of the task as serialized JSON object of strings, see <see cref="AdditionalInfoKeys"/>.</summary>
        [JsonProperty("additional_info"), JsonPropertyName("additional_info")]
        public string? AdditionalInfo { get; set; }


        public WfTaskBase()
        { }

        public WfTaskBase(WfTaskBase task) : base(task)
        {
            Title = task.Title;
            TaskNumber = task.TaskNumber;
            TaskType = task.TaskType;
            RuleAction = task.RuleAction;
            Tracking = task.Tracking;
            Start = task.Start;
            Stop = task.Stop;
            ServiceGroupId = task.ServiceGroupId;
            NetworkGroupId = task.NetworkGroupId;
            UserGroupId = task.UserGroupId;
            FreeText = task.FreeText;
            TargetBeginDate = task.TargetBeginDate;
            TargetEndDate = task.TargetEndDate;
            AdditionalInfo = task.AdditionalInfo;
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
            Title = Title.SanitizeMand(ref shortened);
            FreeText = FreeText.SanitizeOpt(ref shortened);
            return shortened;
        }

        protected static void ApplyNetworkAddress(NwObjectElement element, Cidr? cidr, Cidr? cidrEnd, string? ipString, string? ipEnd)
        {
            if (cidr != null && cidr.Valid)
            {
                element.Cidr = new Cidr(cidr.CidrString);
                element.CidrEnd = cidrEnd != null && cidrEnd.Valid ? new Cidr(cidrEnd.CidrString) : new Cidr();
                return;
            }
            if (!string.IsNullOrWhiteSpace(ipString))
            {
                element.IpString = ipString;
            }
            if (!string.IsNullOrWhiteSpace(ipEnd))
            {
                element.IpEndString = ipEnd;
            }
        }
    }
}
