using Newtonsoft.Json;
using System.Text.Json.Serialization;

namespace FWO.Data.Flow
{
    /// <summary>
    /// Why an object keeps a rule out of the flow data. Stored by name in flow.sync_skip_cause.reason.
    /// </summary>
    public enum FlowSyncSkipReason
    {
        /// <summary>The service has no IP protocol, so no flow service object can represent it.</summary>
        ServiceWithoutProtocol,
        /// <summary>The service has a protocol but no ports and is not mapped manually.</summary>
        ServiceWithoutPorts,
        /// <summary>The network object has no IP address and is not mapped manually.</summary>
        NetworkObjectWithoutIp,
        /// <summary>The time object has neither start nor end time and is not mapped manually.</summary>
        TimeObjectWithoutTimes,
        /// <summary>The group has no member that is not a group itself.</summary>
        GroupWithoutMembers,
        /// <summary>All members of the group resolve, but the group has no flow group.</summary>
        GroupNotInFlow,
        /// <summary>The rule has no object in one of its fields.</summary>
        RuleFieldEmpty,
        /// <summary>The rule was skipped, but no single object could be named as the cause.</summary>
        Unknown
    }

    /// <summary>
    /// The kind of normalized object a stored skip cause refers to, i.e. which of its object columns is set.
    /// </summary>
    public enum FlowSyncSkipCauseKind
    {
        /// <summary>A network object or network group (obj_id).</summary>
        NetworkObject,
        /// <summary>A service or service group (svc_id).</summary>
        Service,
        /// <summary>A time object (time_obj_id).</summary>
        TimeObject
    }

    /// <summary>
    /// An object that kept rules of a management out of the flow data in the last flow sync of that management,
    /// as stored in flow.sync_skip_cause and shown in Settings > Flow.
    /// </summary>
    public class FlowSyncSkipCauseEntry
    {
        private static readonly HashSet<FlowSyncSkipReason> kMappableReasons =
        [
            FlowSyncSkipReason.ServiceWithoutPorts,
            FlowSyncSkipReason.NetworkObjectWithoutIp,
            FlowSyncSkipReason.TimeObjectWithoutTimes
        ];

        [JsonProperty("skip_cause_id"), JsonPropertyName("skip_cause_id")]
        public long Id { get; set; }

        /// <summary>
        /// Management of the blocked rules. With super-managements the object can belong to another management.
        /// </summary>
        [JsonProperty("mgm_id"), JsonPropertyName("mgm_id")]
        public int ManagementId { get; set; }

        [JsonProperty("reason"), JsonPropertyName("reason")]
        public string ReasonName { get; set; } = "";

        [JsonProperty("blocked_rule_count"), JsonPropertyName("blocked_rule_count")]
        public int BlockedRuleCount { get; set; }

        /// <summary>
        /// Number of rules that only this object keeps out of the flow data, i.e. rules that become complete when only
        /// this object is mapped.
        /// </summary>
        [JsonProperty("sole_blocker_rule_count"), JsonPropertyName("sole_blocker_rule_count")]
        public int SoleBlockerRuleCount { get; set; }

        [JsonProperty("sync_time"), JsonPropertyName("sync_time")]
        public DateTime SyncTime { get; set; }

        [JsonProperty("management"), JsonPropertyName("management")]
        public Management? Management { get; set; }

        [JsonProperty("nw_object"), JsonPropertyName("nw_object")]
        public NetworkObject? NetworkObject { get; set; }

        [JsonProperty("nw_service"), JsonPropertyName("nw_service")]
        public NetworkService? Service { get; set; }

        [JsonProperty("time_object"), JsonPropertyName("time_object")]
        public TimeObject? TimeObject { get; set; }

        /// <summary>
        /// Name of the management of the blocked rules, or its id if the name was not loaded.
        /// </summary>
        public string ManagementName => Management?.Name ?? $"#{ManagementId}";

        /// <summary>
        /// The stored reason, or <see cref="FlowSyncSkipReason.Unknown"/> if the name is not known.
        /// </summary>
        public FlowSyncSkipReason Reason =>
            Enum.TryParse(ReasonName, out FlowSyncSkipReason reason) ? reason : FlowSyncSkipReason.Unknown;

        /// <summary>
        /// Which kind of object this cause refers to.
        /// </summary>
        public FlowSyncSkipCauseKind Kind
        {
            get
            {
                if (Service != null)
                {
                    return FlowSyncSkipCauseKind.Service;
                }
                return TimeObject != null ? FlowSyncSkipCauseKind.TimeObject : FlowSyncSkipCauseKind.NetworkObject;
            }
        }

        /// <summary>
        /// Database id of the normalized object.
        /// </summary>
        public long ObjectId => Service?.Id ?? TimeObject?.Id ?? NetworkObject?.Id ?? 0;

        /// <summary>
        /// Name of the normalized object.
        /// </summary>
        public string ObjectName => Service?.Name ?? TimeObject?.Name ?? NetworkObject?.Name ?? "";

        /// <summary>
        /// Uid of the normalized object.
        /// </summary>
        public string ObjectUid => Service?.Uid ?? TimeObject?.Uid ?? NetworkObject?.Uid ?? "";

        /// <summary>
        /// True if the object can be mapped to a custom flow object, so that the rules can reach the flow data.
        /// </summary>
        public bool IsMappable => IsMappableReason(Reason);

        /// <summary>
        /// True if an object with this reason can be mapped to a custom flow object.
        /// </summary>
        public static bool IsMappableReason(FlowSyncSkipReason reason) => kMappableReasons.Contains(reason);

        /// <summary>
        /// True if the object has been mapped to a flow object since the last flow sync of the management. Its rules
        /// reach the flow data with the next flow sync.
        /// </summary>
        public bool IsMappedSinceSync =>
            Service?.FlowServiceObjectId != null || Service?.FlowServiceGroupId != null
            || TimeObject?.FlowTimeObjectId != null
            || NetworkObject?.FlowNetworkObjectId != null || NetworkObject?.FlowNetworkGroupId != null;
    }

    /// <summary>
    /// Insert input of one flow.sync_skip_cause row with its blocked rules.
    /// </summary>
    public class FlowSyncSkipCauseInsert
    {
        [JsonProperty("mgm_id"), JsonPropertyName("mgm_id")]
        public int ManagementId { get; set; }

        [JsonProperty("obj_id"), JsonPropertyName("obj_id")]
        public long? NetworkObjectId { get; set; }

        [JsonProperty("svc_id"), JsonPropertyName("svc_id")]
        public long? ServiceId { get; set; }

        [JsonProperty("time_obj_id"), JsonPropertyName("time_obj_id")]
        public long? TimeObjectId { get; set; }

        [JsonProperty("reason"), JsonPropertyName("reason")]
        public string Reason { get; set; } = "";

        [JsonProperty("blocked_rule_count"), JsonPropertyName("blocked_rule_count")]
        public int BlockedRuleCount { get; set; }

        [JsonProperty("sole_blocker_rule_count"), JsonPropertyName("sole_blocker_rule_count")]
        public int SoleBlockerRuleCount { get; set; }

        [JsonProperty("rules"), JsonPropertyName("rules")]
        public FlowSyncSkipCauseRuleData Rules { get; set; } = new();
    }

    /// <summary>
    /// Nested insert input of the blocked rules of a skip cause.
    /// </summary>
    public class FlowSyncSkipCauseRuleData
    {
        [JsonProperty("data"), JsonPropertyName("data")]
        public List<FlowSyncSkipCauseRuleInsert> Data { get; set; } = [];
    }

    /// <summary>
    /// Insert input of one blocked rule of a skip cause.
    /// </summary>
    public class FlowSyncSkipCauseRuleInsert
    {
        [JsonProperty("rule_id"), JsonPropertyName("rule_id")]
        public long RuleId { get; set; }
    }

    /// <summary>
    /// A blocked rule of a skip cause, as shown in Settings > Flow.
    /// </summary>
    public class FlowSyncSkipCauseRule
    {
        [JsonProperty("rule"), JsonPropertyName("rule")]
        public Rule Rule { get; set; } = new();
    }

    /// <summary>
    /// A request to synchronize the flow data of a management again, e.g. after a manual mapping (flow.sync_request).
    /// </summary>
    public class FlowSyncRequest
    {
        [JsonProperty("mgm_id"), JsonPropertyName("mgm_id")]
        public int ManagementId { get; set; }

        [JsonProperty("first_requested_at"), JsonPropertyName("first_requested_at")]
        public DateTime FirstRequestedAt { get; set; }

        [JsonProperty("last_requested_at"), JsonPropertyName("last_requested_at")]
        public DateTime LastRequestedAt { get; set; }

        [JsonProperty("run_now"), JsonPropertyName("run_now")]
        public bool RunNow { get; set; }
    }

    /// <summary>
    /// Decides when a requested re-sync is due. A series of mappings leads to one sync: it starts once no mapping was
    /// saved for <see cref="kQuietPeriod"/>, but at the latest <see cref="kMaxWait"/> after the first request, or at
    /// once if the admin asked for it.
    /// </summary>
    public static class FlowSyncRequestTiming
    {
        /// <summary>Time without a new request after which the sync starts.</summary>
        public static readonly TimeSpan kQuietPeriod = TimeSpan.FromMinutes(2);

        /// <summary>Longest time a request waits while further requests keep coming in.</summary>
        public static readonly TimeSpan kMaxWait = TimeSpan.FromMinutes(10);

        /// <summary>
        /// Returns true if the request is to be handled now.
        /// </summary>
        /// <param name="request">The stored request.</param>
        /// <param name="nowUtc">The current time in UTC.</param>
        public static bool IsDue(FlowSyncRequest request, DateTime nowUtc)
        {
            return request.RunNow
                || request.LastRequestedAt.ToUniversalTime() <= nowUtc - kQuietPeriod
                || request.FirstRequestedAt.ToUniversalTime() <= nowUtc - kMaxWait;
        }

        /// <summary>
        /// Returns the managements whose requests are due.
        /// </summary>
        public static List<int> GetDueManagementIds(IEnumerable<FlowSyncRequest> requests, DateTime nowUtc)
        {
            return [.. requests.Where(request => IsDue(request, nowUtc)).Select(request => request.ManagementId).Distinct()];
        }

        /// <summary>
        /// Returns the time in UTC from which the request is due, unless further requests come in. The middleware checks
        /// for due requests every few seconds, so the sync starts shortly after.
        /// </summary>
        public static DateTime GetDueTimeUtc(FlowSyncRequest request)
        {
            DateTime lastRequestedUtc = request.LastRequestedAt.ToUniversalTime();
            if (request.RunNow)
            {
                return lastRequestedUtc;
            }
            DateTime afterQuietPeriod = lastRequestedUtc + kQuietPeriod;
            DateTime afterMaxWait = request.FirstRequestedAt.ToUniversalTime() + kMaxWait;
            return afterQuietPeriod < afterMaxWait ? afterQuietPeriod : afterMaxWait;
        }
    }

    /// <summary>
    /// When the flow data of a management was last synchronized (flow.sync_status).
    /// </summary>
    public class FlowSyncStatus
    {
        [JsonProperty("mgm_id"), JsonPropertyName("mgm_id")]
        public int ManagementId { get; set; }

        [JsonProperty("last_started_at"), JsonPropertyName("last_started_at")]
        public DateTime? LastStartedAt { get; set; }

        [JsonProperty("last_finished_at"), JsonPropertyName("last_finished_at")]
        public DateTime? LastFinishedAt { get; set; }

        [JsonProperty("last_succeeded"), JsonPropertyName("last_succeeded")]
        public bool? LastSucceeded { get; set; }

        /// <summary>
        /// True if the last sync started and has not finished yet.
        /// </summary>
        public bool IsRunning => LastStartedAt != null && (LastFinishedAt == null || LastFinishedAt < LastStartedAt);
    }
}
