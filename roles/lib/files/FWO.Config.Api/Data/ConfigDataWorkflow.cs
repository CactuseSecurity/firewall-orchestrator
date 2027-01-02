using Newtonsoft.Json;
using System.Text.Json.Serialization;
using FWO.Basics;
using FWO.Data.Workflow;

namespace FWO.Config.Api.Data
{
    /// <summary>The settings of the workflow (keys starting with "req").</summary>
    public partial class ConfigData
    {
        [JsonProperty("reqAvailableTaskTypes"), JsonPropertyName("reqAvailableTaskTypes")]
        public string ReqAvailableTaskTypes { get; set; } = "";

        [JsonProperty("reqTicketFieldVisibility"), JsonPropertyName("reqTicketFieldVisibility")]
        public string ReqTicketFieldVisibility { get; set; } = System.Text.Json.JsonSerializer.Serialize(new TicketFieldVisibilityConfig());

        [JsonProperty("reqOwnerBased"), JsonPropertyName("reqOwnerBased")]
        public bool ReqOwnerBased { get; set; } = false;

        [JsonProperty("reqVisibilityBased"), JsonPropertyName("reqVisibilityBased")]
        public bool ReqVisibilityBased { get; set; } = false;

        [JsonProperty("reqReducedView"), JsonPropertyName("reqReducedView")]
        public bool ReqReducedView { get; set; } = false;

        [JsonProperty("reqUseFlowDb"), JsonPropertyName("reqUseFlowDb")]
        public bool ReqUseFlowDb { get; set; } = false;

        [JsonProperty("reqApiTicketInitialStateId"), JsonPropertyName("reqApiTicketInitialStateId")]
        public int ReqApiTicketInitialStateId { get; set; } = -1;

        /// <summary>Prefix shown before the ticket ids, e.g. FWOT for FWOT123; display only, the stored id stays numeric.</summary>
        [JsonProperty("reqTicketPrefix"), JsonPropertyName("reqTicketPrefix")]
        public string ReqTicketPrefix { get; set; } = TicketIdFormat.kDefaultPrefix;

        /// <summary>Returns the ticket id with the configured ticket prefix, e.g. FWOT123; empty for no id.</summary>
        /// <param name="ticketId">The numeric ticket id.</param>
        public string FormatTicketId(long? ticketId) => TicketIdFormat.Format(ticketId, ReqTicketPrefix);

        /// <summary>Reads a ticket id entered with or without the configured ticket prefix.</summary>
        /// <param name="input">The entered text.</param>
        /// <param name="ticketId">The numeric ticket id; 0 if the text is no ticket id.</param>
        /// <returns>True if the text is a positive ticket id.</returns>
        public bool TryParseTicketId(string? input, out long ticketId) => TicketIdFormat.TryParse(input, ReqTicketPrefix, out ticketId);

        [JsonProperty("reqFlowIntegration"), JsonPropertyName("reqFlowIntegration")]
        public string ReqFlowIntegration { get; set; } = System.Text.Json.JsonSerializer.Serialize(new FlowIntegrationConfig());

        [JsonProperty("reqTimeObjectOriginSuffixes"), JsonPropertyName("reqTimeObjectOriginSuffixes")]
        public string ReqTimeObjectOriginSuffixes { get; set; } = "{\"requester\":\"\",\"approver\":\"\"}";

        [JsonProperty("reqAllowManualOwnerAdmin"), JsonPropertyName("reqAllowManualOwnerAdmin")]
        public bool AllowManualOwnerAdmin { get; set; } = false;

        [JsonProperty("reqPriorities"), JsonPropertyName("reqPriorities")]
        public string ReqPriorities { get; set; } = "[]";

        [JsonProperty("reqCreateRequestTaskSortConfig"), JsonPropertyName("reqCreateRequestTaskSortConfig")]
        public string ReqCreateRequestTaskSortConfig { get; set; } = System.Text.Json.JsonSerializer.Serialize(new CreateRequestTaskSortConfig());

        /// <summary>
        /// Whether and how the requester enters the affected devices in an access request task.
        /// </summary>
        [JsonProperty("reqDeviceInput"), JsonPropertyName("reqDeviceInput")]
        public ReqDeviceInputOptions ReqDeviceInput { get; set; } = ReqDeviceInputOptions.never;

        [JsonProperty("reqConsiderBundling"), JsonPropertyName("reqConsiderBundling")]
        public bool ReqConsiderBundling { get; set; } = false;

        [JsonProperty("reqDisplayBundledTasksAsOne"), JsonPropertyName("reqDisplayBundledTasksAsOne")]
        public bool ReqDisplayBundledTasksAsOne { get; set; } = false;

        /// <summary>
        /// Planned: network objects, services and time objects are created by their own object_create tasks only,
        /// groups just assign them. Currently without effect.
        /// </summary>
        [JsonProperty("reqCreateObjectsSeparately"), JsonPropertyName("reqCreateObjectsSeparately")]
        public bool ReqCreateObjectsSeparately { get; set; } = false;

        [JsonProperty("reqActivatePathAnalysis"), JsonPropertyName("reqActivatePathAnalysis")]
        public bool ReqActivatePathAnalysis { get; set; } = true;

        /// <summary>
        /// The most distinct pairs of a source and a destination address the routing based path analysis analyzes for
        /// one request task, each one database query; with more, e.g. between two large groups, it analyzes none and
        /// says so. At least 1.
        /// </summary>
        [JsonProperty("reqPathAnalysisMaxPaths"), JsonPropertyName("reqPathAnalysisMaxPaths")]
        public int ReqPathAnalysisMaxPaths { get; set; } = GlobalConst.kDefaultPathAnalysisMaxPaths;

        [JsonProperty("reqShowCompliance"), JsonPropertyName("reqShowCompliance")]
        public bool ReqShowCompliance { get; set; } = false;

        [JsonProperty("reqAllowedChangesByApprover"), JsonPropertyName("reqAllowedChangesByApprover")]
        public string ReqAllowedChangesByApprover { get; set; } = System.Text.Json.JsonSerializer.Serialize(new ApproverAllowedChangesConfig());

        [JsonProperty("reqAllowOwnerChangesByPlanner"), JsonPropertyName("reqAllowOwnerChangesByPlanner")]
        public bool ReqAllowOwnerChangesByPlanner { get; set; } = false;

        [JsonProperty("reqApprovalEditMode"), JsonPropertyName("reqApprovalEditMode")]
        public ApprovalEditMode ReqApprovalEditMode { get; set; } = ApprovalEditMode.Classic;

        [JsonProperty("reqPlannerEditMode"), JsonPropertyName("reqPlannerEditMode")]
        public PlannerEditMode ReqPlannerEditMode { get; set; } = PlannerEditMode.Classic;

        /// <summary>Whether the list view of the planning starts with the request tasks or with the implementation tasks only.</summary>
        [JsonProperty("reqPlannerListWithRequestTasks"), JsonPropertyName("reqPlannerListWithRequestTasks")]
        public bool ReqPlannerListWithRequestTasks { get; set; } = true;

        /// <summary>Whether the list view of the implementation starts with the request tasks or with the implementation tasks only.</summary>
        [JsonProperty("reqImplementerListWithRequestTasks"), JsonPropertyName("reqImplementerListWithRequestTasks")]
        public bool ReqImplementerListWithRequestTasks { get; set; } = false;

        /// <summary>Whether the list view of the review starts with the request tasks or with the implementation tasks only.</summary>
        [JsonProperty("reqReviewerListWithRequestTasks"), JsonPropertyName("reqReviewerListWithRequestTasks")]
        public bool ReqReviewerListWithRequestTasks { get; set; } = false;

        /// <summary>
        /// Default column layout of the workflow task list views of all phases (see <see cref="TaskListColumnConfig"/>): per
        /// phase and table the order and the columns hidden in the view of the implementation tasks only; empty for the
        /// built-in layout.
        /// </summary>
        [JsonProperty("reqTaskListColumns"), JsonPropertyName("reqTaskListColumns")]
        public string ReqTaskListColumns { get; set; } = "";

        /// <summary>
        /// Personal column layout of the workflow task list views: per phase and table the order, widths and hidden columns
        /// the user set in the table; empty if the user changed none.
        /// </summary>
        [JsonProperty("reqTaskListUserColumnLayouts"), JsonPropertyName("reqTaskListUserColumnLayouts"), UserConfigData]
        public string ReqTaskListUserColumnLayouts { get; set; } = "";

        [JsonProperty("reqImplementerEditMode"), JsonPropertyName("reqImplementerEditMode")]
        public ImplementerEditMode ReqImplementerEditMode { get; set; } = ImplementerEditMode.Classic;

        [JsonProperty("reqReviewerEditMode"), JsonPropertyName("reqReviewerEditMode")]
        public ReviewerEditMode ReqReviewerEditMode { get; set; } = ReviewerEditMode.Classic;

        /// <summary>Four eyes principle: the planner of a ticket may not review it.</summary>
        [JsonProperty("reqReviewFourEyes"), JsonPropertyName("reqReviewFourEyes")]
        public bool ReqReviewFourEyes { get; set; } = false;

        [JsonProperty("reqImplicitApprovalComment"), JsonPropertyName("reqImplicitApprovalComment")]
        public string ReqImplicitApprovalComment { get; set; } = "Automatically approved because the request task was promoted beyond the approval phase.";

        /// <summary>
        /// Label of the ticket reference from a preceding workflow (e.g. "ChangeId"). An empty label hides the reference in the UI.
        /// </summary>
        [JsonProperty("reqPreWorkflowTicketReferenceLabel"), JsonPropertyName("reqPreWorkflowTicketReferenceLabel")]
        public string ReqPreWorkflowTicketReferenceLabel { get; set; } = "";

        [JsonProperty("externalRequestSleepTime"), JsonPropertyName("externalRequestSleepTime")]
        public int ExternalRequestSleepTime { get; set; } = 60;

        [JsonProperty("externalRequestStartAt"), JsonPropertyName("externalRequestStartAt")]
        public DateTime ExternalRequestStartAt { get; set; }

        /// <summary>
        /// Interval in minutes in which the middleware performs the state actions with event "While set".
        /// </summary>
        [JsonProperty("whileSetActionSleepTime"), JsonPropertyName("whileSetActionSleepTime")]
        public int WhileSetActionSleepTime { get; set; } = 10;

        /// <summary>
        /// Time in seconds that one workflow operation may spend on calculating the rule positions of the implementation
        /// tasks it creates. Positions not calculated in time are calculated later by the middleware.
        /// </summary>
        [JsonProperty("rulePositioningTimeout"), JsonPropertyName("rulePositioningTimeout")]
        public int RulePositioningTimeout { get; set; } = kDefaultRulePositioningTimeout;

        /// <summary>Default of <see cref="RulePositioningTimeout"/> in seconds.</summary>
        public const int kDefaultRulePositioningTimeout = 60;

        /// <summary>Largest accepted value of <see cref="RulePositioningTimeout"/> in seconds.</summary>
        public const int kMaximumRulePositioningTimeout = 3600;

        /// <summary>
        /// Time limit of the rule positioning of one workflow operation: the configured seconds, the default if the value
        /// is not positive, at most <see cref="kMaximumRulePositioningTimeout"/>.
        /// </summary>
        public TimeSpan GetRulePositioningTimeLimit()
        {
            int seconds = RulePositioningTimeout > 0 ? RulePositioningTimeout : kDefaultRulePositioningTimeout;
            return TimeSpan.FromSeconds(Math.Min(seconds, kMaximumRulePositioningTimeout));
        }

        [JsonProperty("externalRequestWaitCycles"), JsonPropertyName("externalRequestWaitCycles")]
        public int ExternalRequestWaitCycles { get; set; } = 0;

        /// <summary>
        /// Whether TLS certificates of all external ticket systems are checked.
        /// </summary>
        [JsonProperty(kExtTicketSystemsCheckCertificatesKey), JsonPropertyName(kExtTicketSystemsCheckCertificatesKey)]
        public bool ExtTicketSystemsCheckCertificates { get; set; } = true;

        [JsonProperty("pathAnalysisAlgorithm"), JsonPropertyName("pathAnalysisAlgorithm")]
        public long PathAnalysisAlgorithm { get; set; } = GlobalConst.kPathAnalysisAlgorithmNone;
    }
}
