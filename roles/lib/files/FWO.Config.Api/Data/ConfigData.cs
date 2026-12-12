using Newtonsoft.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using FWO.Basics;
using FWO.Data;
using FWO.Data.Ai;
using FWO.Data.Labelling;
using FWO.Data.Modelling;
using FWO.Data.Workflow;
using FWO.Data.Enums;
using FWO.Mail;
using FWO.Basics.Enums;

namespace FWO.Config.Api.Data
{
    [AttributeUsage(AttributeTargets.Property)]
    public class UserConfigDataAttribute : Attribute { }

    public class ConfigData : ICloneable
    {
        /// <summary>Config key of the certificate checking switch for firewall connections.</summary>
        public const string kImportCheckCertificatesKey = "importCheckCertificates";
        /// <summary>Config key of the certificate checking switch for external ticket systems.</summary>
        public const string kExtTicketSystemsCheckCertificatesKey = "extTicketSystemsCheckCertificates";
        /// <summary>Config key of the certificate checking switch for the email server.</summary>
        public const string kEmailCheckCertificatesKey = "emailCheckCertificates";

        public readonly bool Editable;

        [JsonProperty(nameof(DefaultLanguage)), JsonPropertyName(nameof(DefaultLanguage))]
        public virtual string DefaultLanguage { get; set; } = GlobalConst.kEnglish;

        [JsonProperty("uiHostName"), JsonPropertyName("uiHostName")]
        public string UiHostName { get; set; } = "http://localhost:5000";

        [JsonProperty("welcomeMessage"), JsonPropertyName("welcomeMessage")]
        public string WelcomeMessage { get; set; } = "";

        [JsonProperty("useCustomLogo"), JsonPropertyName("useCustomLogo")]
        public bool UseCustomLogo { get; set; }

        [JsonProperty("customLogoData"), JsonPropertyName("customLogoData")]
        public string CustomLogoData { get; set; } = "";

        [JsonProperty("availableModules"), JsonPropertyName("availableModules")]
        public string AvailableModules { get; set; } = "";

        [JsonProperty("maxMessages"), JsonPropertyName("maxMessages"), UserConfigData]
        public int MaxMessages { get; set; } = 3;

        /// <summary>
        /// Page size used when no positive elements per fetch is configured.
        /// </summary>
        public const int kDefaultElementsPerFetch = 100;

        private int elementsPerFetch = kDefaultElementsPerFetch;

        /// <summary>
        /// Number of elements fetched with one query when paging. A value below 1 is replaced by
        /// <see cref="kDefaultElementsPerFetch"/>, as a page size of 0 would never advance the paging.
        /// </summary>
        [JsonProperty("elementsPerFetch"), JsonPropertyName("elementsPerFetch"), UserConfigData]
        public int ElementsPerFetch
        {
            get => elementsPerFetch;
            set => elementsPerFetch = value > 0 ? value : kDefaultElementsPerFetch;
        }

        [JsonProperty("ruleLabelDisplayMode"), JsonPropertyName("ruleLabelDisplayMode")]
        public RuleLabelDisplayMode RuleLabelDisplayMode { get; set; } = RuleLabelDisplayMode.LabelColumns;

        [JsonProperty("showRuleLevelLabels"), JsonPropertyName("showRuleLevelLabels")]
        public bool ShowRuleLevelLabels { get; set; } = true;

        [JsonProperty("appLabelKey"), JsonPropertyName("appLabelKey")]
        public string AppLabelKey { get; set; } = "App";

        [JsonProperty("appLabelValueFormat"), JsonPropertyName("appLabelValueFormat")]
        public string AppLabelValueFormat { get; set; } = LabelValueFormat.kDefault;

        [JsonProperty("groupLabelValueFormat"), JsonPropertyName("groupLabelValueFormat")]
        public string GroupLabelValueFormat { get; set; } = LabelValueFormat.kDefault;

        [JsonProperty("labelBasedModelling"), JsonPropertyName("labelBasedModelling")]
        public bool LabelBasedModelling { get; set; } = false;

        [JsonProperty("labelModellingMode"), JsonPropertyName("labelModellingMode")]
        public LabelModellingMode LabelModellingMode { get; set; } = LabelModellingMode.Standard;

        [JsonProperty("maxInitialFetchesRightSidebar"), JsonPropertyName("maxInitialFetchesRightSidebar")]
        public int MaxInitialFetchesRightSidebar { get; set; } = 10;

        [JsonProperty("autoFillRightSidebar"), JsonPropertyName("autoFillRightSidebar")]
        public bool AutoFillRightSidebar { get; set; } = false;

        /// <summary>Gets or sets the default management rulebase view for new rules reports.</summary>
        [JsonProperty("defaultManagementRulebaseView"), JsonPropertyName("defaultManagementRulebaseView"), UserConfigData]
        public bool DefaultManagementRulebaseView { get; set; } = false;

        [JsonProperty("unusedTolerance"), JsonPropertyName("unusedTolerance"), UserConfigData]
        public int UnusedTolerance { get; set; } = 400;

        [JsonProperty("creationTolerance"), JsonPropertyName("creationTolerance"), UserConfigData]
        public int CreationTolerance { get; set; } = 90;

        [JsonProperty("availableReportTypes"), JsonPropertyName("availableReportTypes")]
        public string AvailableReportTypes { get; set; } = "[]";

        [JsonProperty("reportTypeVisibilityByRole"), JsonPropertyName("reportTypeVisibilityByRole")]
        public string ReportTypeVisibilityByRole { get; set; } = "{}";

        [JsonProperty("dataRetentionTime"), JsonPropertyName("dataRetentionTime")]
        public int DataRetentionTime { get; set; } = 731;

        [JsonProperty("importSleepTime"), JsonPropertyName("importSleepTime")]
        public int ImportSleepTime { get; set; } = 40;

        /// <summary>
        /// Whether TLS certificates of all firewall management connections are checked: importer, autodiscovery
        /// and Check Point change requests.
        /// </summary>
        [JsonProperty(kImportCheckCertificatesKey), JsonPropertyName(kImportCheckCertificatesKey)]
        public bool ImportCheckCertificates { get; set; } = true;

        [JsonProperty("importSuppressCertificateWarnings"), JsonPropertyName("importSuppressCertificateWarnings")]
        public bool ImportSuppressCertificateWarnings { get; set; } = false;

        [JsonProperty("autoDiscoverSleepTime"), JsonPropertyName("autoDiscoverSleepTime")]
        public int AutoDiscoverSleepTime { get; set; } = 24;

        [JsonProperty("autoDiscoverStartAt"), JsonPropertyName("autoDiscoverStartAt")]
        public DateTime AutoDiscoverStartAt { get; set; } = DateTime.Now;

        [JsonProperty("fwApiElementsPerFetch"), JsonPropertyName("fwApiElementsPerFetch")]
        public int FwApiElementsPerFetch { get; set; } = 150;

        /// <summary>
        /// Whether the importer skips rules using features it cannot represent (e.g. Azure geo-location filters)
        /// with a warning instead of failing the import.
        /// </summary>
        [JsonProperty("importSkipUnsupportedRules"), JsonPropertyName("importSkipUnsupportedRules")]
        public bool ImportSkipUnsupportedRules { get; set; } = true;

        [Obsolete("Use notification entries with NotificationClient.ImportChange instead.")]
        [JsonProperty("impChangeNotifyRecipients"), JsonPropertyName("impChangeNotifyRecipients")]
        public string ImpChangeNotifyRecipients { get; set; } = "";

        [Obsolete("Use notification entries with NotificationClient.ImportChange instead.")]
        [JsonProperty("impChangeNotifySubject"), JsonPropertyName("impChangeNotifySubject")]
        public string ImpChangeNotifySubject { get; set; } = "";

        [Obsolete("Use notification entries with NotificationClient.ImportChange instead.")]
        [JsonProperty("impChangeNotifyBody"), JsonPropertyName("impChangeNotifyBody")]
        public string ImpChangeNotifyBody { get; set; } = "";

        [JsonProperty("impChangeNotifyActive"), JsonPropertyName("impChangeNotifyActive")]
        public bool ImpChangeNotifyActive { get; set; } = false;

        [JsonProperty("impChangeIncludeObjectChanges"), JsonPropertyName("impChangeIncludeObjectChanges")]
        public bool ImpChangeIncludeObjectChanges { get; set; } = false;

        [Obsolete("Use notification entries with NotificationClient.ImportChange instead.")]
        [JsonProperty("impChangeNotifyType"), JsonPropertyName("impChangeNotifyType")]
        public int ImpChangeNotifyType { get; set; }

        [JsonProperty("impChangeNotifySleepTime"), JsonPropertyName("impChangeNotifySleepTime")]
        public int ImpChangeNotifySleepTime { get; set; } = 60;

        [JsonProperty("impChangeNotifyStartAt"), JsonPropertyName("impChangeNotifyStartAt")]
        public DateTime ImpChangeNotifyStartAt { get; set; } = DateTime.Now;

        [JsonProperty("updateRuleOwnerMappingSleepTime"), JsonPropertyName("updateRuleOwnerMappingSleepTime")]
        public int UpdateRuleOwnerMappingSleepTime { get; set; } = 60;

        [JsonProperty("varianceNameFieldWaitTime"), JsonPropertyName("varianceNameFieldWaitTime")]
        public int VarianceNameFieldWaitTime { get; set; } = 0;

        [JsonProperty("flowSyncSleepTime"), JsonPropertyName("flowSyncSleepTime")]
        public int FlowSyncSleepTime { get; set; } = 0;

        [JsonProperty("externalRequestSleepTime"), JsonPropertyName("externalRequestSleepTime")]
        public int ExternalRequestSleepTime { get; set; } = 60;

        [JsonProperty("externalRequestStartAt"), JsonPropertyName("externalRequestStartAt")]
        public DateTime ExternalRequestStartAt { get; set; } = DateTime.Now;

        /// <summary>
        /// Interval in minutes in which the middleware performs the state actions with event "While set".
        /// </summary>
        [JsonProperty("whileSetActionSleepTime"), JsonPropertyName("whileSetActionSleepTime")]
        public int WhileSetActionSleepTime { get; set; } = 10;

        [JsonProperty("recertificationMode"), JsonPropertyName("recertificationMode")]
        public RecertificationMode RecertificationMode { get; set; } = RecertificationMode.RuleByRule;

        [JsonProperty("recertificationPeriod"), JsonPropertyName("recertificationPeriod")]
        public int RecertificationPeriod { get; set; } = 365;

        [JsonProperty("initialRecertificationPeriod"), JsonPropertyName("initialRecertificationPeriod")]
        public int InitialRecertificationPeriod { get; set; } = 365;

        [JsonProperty("initialRecertifier"), JsonPropertyName("initialRecertifier")]
        public string InitialRecertifier { get; set; } = "";

        [JsonProperty("recertificationNoticePeriod"), JsonPropertyName("recertificationNoticePeriod")]
        public int RecertificationNoticePeriod { get; set; } = 30;

        [JsonProperty("recertificationDisplayPeriod"), JsonPropertyName("recertificationDisplayPeriod"), UserConfigData]
        public int RecertificationDisplayPeriod { get; set; } = 30;

        [JsonProperty("ruleRemovalGracePeriod"), JsonPropertyName("ruleRemovalGracePeriod")]
        public int RuleRemovalGracePeriod { get; set; } = 60;

        [JsonProperty("commentRequired"), JsonPropertyName("commentRequired")]
        public bool CommentRequired { get; set; } = false;

        [JsonProperty("recAutocreateDeleteTicket"), JsonPropertyName("recAutocreateDeleteTicket")]
        public bool RecAutoCreateDeleteTicket { get; set; } = false;

        [JsonProperty("recDeleteRuleTicketTitle"), JsonPropertyName("recDeleteRuleTicketTitle")]
        public string RecDeleteRuleTicketTitle { get; set; } = "";

        [JsonProperty("recDeleteRuleTicketReason"), JsonPropertyName("recDeleteRuleTicketReason")]
        public string RecDeleteRuleTicketReason { get; set; } = "";

        [JsonProperty("recDeleteRuleReqTaskTitle"), JsonPropertyName("recDeleteRuleReqTaskTitle")]
        public string RecDeleteRuleReqTaskTitle { get; set; } = "";

        [JsonProperty("recDeleteRuleReqTaskReason"), JsonPropertyName("recDeleteRuleReqTaskReason")]
        public string RecDeleteRuleReqTaskReason { get; set; } = "";

        [JsonProperty("recDeleteRuleTicketPriority"), JsonPropertyName("recDeleteRuleTicketPriority")]
        public int RecDeleteRuleTicketPriority { get; set; } = 3;

        [JsonProperty("recDeleteRuleInitState"), JsonPropertyName("recDeleteRuleInitState")]
        public int RecDeleteRuleInitState { get; set; } = 0;

        [JsonProperty("recCheckActive"), JsonPropertyName("recCheckActive")]
        public bool RecCheckActive { get; set; } = false;

        [JsonProperty("recCheckParams"), JsonPropertyName("recCheckParams")]
        public string RecCheckParams { get; set; } = System.Text.Json.JsonSerializer.Serialize(new RecertCheckParams());

        [JsonProperty("recCheckEmailSubject"), JsonPropertyName("recCheckEmailSubject")]
        [Obsolete("Migrated to notification subjects in version 9.5.3.")]
        public string RecCheckEmailSubject { get; set; } = "";

        [JsonProperty("recCheckEmailUpcomingText"), JsonPropertyName("recCheckEmailUpcomingText")]
        public string RecCheckEmailUpcomingText { get; set; } = "";

        [JsonProperty("recCheckEmailOverdueText"), JsonPropertyName("recCheckEmailOverdueText")]
        public string RecCheckEmailOverdueText { get; set; } = "";

        [JsonProperty("recRefreshStartup"), JsonPropertyName("recRefreshStartup")]
        public bool RecRefreshStartup { get; set; } = false;

        [JsonProperty("recRefreshDaily"), JsonPropertyName("recRefreshDaily")]
        public bool RecRefreshDaily { get; set; } = false;

        [JsonProperty("pwMinLength"), JsonPropertyName("pwMinLength")]
        public int PwMinLength { get; set; } = 15;

        [JsonProperty("pwUpperCaseRequired"), JsonPropertyName("pwUpperCaseRequired")]
        public bool PwUpperCaseRequired { get; set; } = false;

        [JsonProperty("pwLowerCaseRequired"), JsonPropertyName("pwLowerCaseRequired")]
        public bool PwLowerCaseRequired { get; set; } = false;

        [JsonProperty("pwNumberRequired"), JsonPropertyName("pwNumberRequired")]
        public bool PwNumberRequired { get; set; } = false;

        [JsonProperty("pwSpecialCharactersRequired"), JsonPropertyName("pwSpecialCharactersRequired")]
        public bool PwSpecialCharactersRequired { get; set; } = false;

        [JsonProperty("emailServerAddress"), JsonPropertyName("emailServerAddress")]
        public string EmailServerAddress { get; set; } = "";

        [JsonProperty("emailPort"), JsonPropertyName("emailPort")]
        public int EmailPort { get; set; }

        [JsonProperty("emailTls"), JsonPropertyName("emailTls")]
        public EmailEncryptionMethod EmailTls { get; set; } = EmailEncryptionMethod.None;

        [JsonProperty("emailUser"), JsonPropertyName("emailUser")]
        public string EmailUser { get; set; } = "";

        [JsonProperty("emailPassword"), JsonPropertyName("emailPassword")]
        public string EmailPassword { get; set; } = "";

        [JsonProperty("emailSenderAddress"), JsonPropertyName("emailSenderAddress")]
        public string EmailSenderAddress { get; set; } = "";

        /// <summary>
        /// Whether the TLS certificate of the email server is checked (StartTls and Tls only).
        /// </summary>
        [JsonProperty(kEmailCheckCertificatesKey), JsonPropertyName(kEmailCheckCertificatesKey)]
        public bool EmailCheckCertificates { get; set; } = true;

        [JsonProperty("useDummyEmailAddress"), JsonPropertyName("useDummyEmailAddress")]
        public bool UseDummyEmailAddress { get; set; } = false;

        [JsonProperty("dummyEmailAddress"), JsonPropertyName("dummyEmailAddress")]
        public string DummyEmailAddress { get; set; } = "";

        [JsonProperty("notificationLanguage"), JsonPropertyName("notificationLanguage")]
        public string NotificationLanguage { get; set; } = "";

        [JsonProperty("minCollapseAllDevices"), JsonPropertyName("minCollapseAllDevices"), UserConfigData]
        public int MinCollapseAllDevices { get; set; } = 15;

        [JsonProperty("messageViewTime"), JsonPropertyName("messageViewTime"), UserConfigData]
        public int MessageViewTime { get; set; } = 7;

        [JsonProperty("dailyCheckStartAt"), JsonPropertyName("dailyCheckStartAt")]
        public DateTime DailyCheckStartAt { get; set; } = DateTime.Now;

        [JsonProperty("dailyCheckModules"), JsonPropertyName("dailyCheckModules")]
        public string DailyCheckModules { get; set; } = "";

        [JsonProperty("maxImportDuration"), JsonPropertyName("maxImportDuration")]
        public int MaxImportDuration { get; set; } = 4;

        [JsonProperty("maxImportInterval"), JsonPropertyName("maxImportInterval")]
        public int MaxImportInterval { get; set; } = 12;

        [JsonProperty("importScriptTimeout"), JsonPropertyName("importScriptTimeout")]
        public int ImportScriptTimeout { get; set; } = 60;

        [JsonProperty("maxRestResponseObjectLimit"), JsonPropertyName("maxRestResponseObjectLimit")]
        public int MaxRestResponseObjectLimit { get; set; } = GlobalConst.kDefaultMaxRestResponseObjectLimit;

        /// <summary>
        /// Returns the usable page size of the REST list endpoints for a configured maxRestResponseObjectLimit:
        /// a value below 1 selects the default, a value from 1 to below <see cref="GlobalConst.kMinRestResponseObjectLimit"/>
        /// the minimum and a value above <see cref="GlobalConst.kMaxRestResponseObjectLimitCeiling"/> the ceiling, so the
        /// setting can neither disable nor lift the result cap, nor make clients reading whole lists send one request per
        /// few items.
        /// </summary>
        /// <param name="configuredLimit">Configured maximum page size.</param>
        public static int GetUsableMaxRestResponseObjectLimit(int configuredLimit)
        {
            if (configuredLimit < 1)
            {
                return GlobalConst.kDefaultMaxRestResponseObjectLimit;
            }
            return Math.Clamp(configuredLimit, GlobalConst.kMinRestResponseObjectLimit, GlobalConst.kMaxRestResponseObjectLimitCeiling);
        }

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

        [JsonProperty("ruleOwnershipMode"), JsonPropertyName("ruleOwnershipMode")]
        public RuleOwnershipMode RuleOwnershipMode { get; set; } = RuleOwnershipMode.mixed;

        [JsonProperty("allowServerInConn"), JsonPropertyName("allowServerInConn")]
        public bool AllowServerInConn { get; set; } = true;

        [JsonProperty("allowServiceInConn"), JsonPropertyName("allowServiceInConn")]
        public bool AllowServiceInConn { get; set; } = true;

        /// <summary>AI provider of the AI harness, see <see cref="AiSettings.Provider"/>.</summary>
        [JsonProperty(AiSettings.kProviderKey), JsonPropertyName(AiSettings.kProviderKey)]
        public AiProvider AiProvider { get; set; } = AiProvider.None;

        /// <summary>AI model, see <see cref="AiSettings.Model"/>.</summary>
        [JsonProperty(AiSettings.kModelKey), JsonPropertyName(AiSettings.kModelKey)]
        public string AiModel { get; set; } = "";

        /// <summary>Custom base URL of the AI provider, see <see cref="AiSettings.Endpoint"/>.</summary>
        [JsonProperty(AiSettings.kEndpointKey), JsonPropertyName(AiSettings.kEndpointKey)]
        public string AiEndpoint { get; set; } = "";

        /// <summary>Credential holding the API key of the AI provider, see <see cref="AiSettings.CredentialId"/>.</summary>
        [JsonProperty(AiSettings.kCredentialIdKey), JsonPropertyName(AiSettings.kCredentialIdKey)]
        public int AiCredentialId { get; set; } = 0;

        /// <summary>Authentication at the AI provider, see <see cref="AiSettings.AuthMethod"/>.</summary>
        [JsonProperty(AiSettings.kAuthMethodKey), JsonPropertyName(AiSettings.kAuthMethodKey)]
        public AiAuthMethod AiAuthMethod { get; set; } = AiAuthMethod.ApiKey;

        /// <summary>Token URL of OAuth 2.0, see <see cref="AiSettings.TokenUrl"/>.</summary>
        [JsonProperty(AiSettings.kTokenUrlKey), JsonPropertyName(AiSettings.kTokenUrlKey)]
        public string AiTokenUrl { get; set; } = "";

        /// <summary>
        /// Additional HTTP headers sent to the AI provider as JSON array of objects with name and value, none if empty, see
        /// <see cref="AiSettings.CustomHeaders"/>.
        /// </summary>
        [JsonProperty(AiSettings.kCustomHeadersKey), JsonPropertyName(AiSettings.kCustomHeadersKey)]
        public string AiCustomHeaders { get; set; } = AiCustomHeaderList.kNone;

        /// <summary>Context window of the AI model, see <see cref="AiSettings.ContextWindowTokens"/>.</summary>
        [JsonProperty(AiSettings.kContextWindowTokensKey), JsonPropertyName(AiSettings.kContextWindowTokensKey)]
        public int AiContextWindowTokens { get; set; } = 0;

        /// <summary>Maximum number of output tokens, see <see cref="AiSettings.MaxOutputTokens"/>.</summary>
        [JsonProperty(AiSettings.kMaxOutputTokensKey), JsonPropertyName(AiSettings.kMaxOutputTokensKey)]
        public int AiMaxOutputTokens { get; set; } = 0;

        /// <summary>Timeout of a request to the AI provider in seconds, see <see cref="AiSettings.RequestTimeoutSeconds"/>.</summary>
        [JsonProperty(AiSettings.kRequestTimeoutSecondsKey), JsonPropertyName(AiSettings.kRequestTimeoutSecondsKey)]
        public int AiRequestTimeoutSeconds { get; set; } = AiSettings.kDefaultRequestTimeoutSeconds;

        /// <summary>How much the AI model may reason, see <see cref="AiSettings.ReasoningEffort"/>.</summary>
        [JsonProperty(AiSettings.kReasoningEffortKey), JsonPropertyName(AiSettings.kReasoningEffortKey)]
        public AiReasoningEffort AiReasoningEffort { get; set; } = AiReasoningEffort.ProviderDefault;

        /// <summary>Maximum number of model requests per turn, see <see cref="AiSettings.MaxIterationsPerRequest"/>.</summary>
        [JsonProperty(AiSettings.kMaxIterationsPerRequestKey), JsonPropertyName(AiSettings.kMaxIterationsPerRequestKey)]
        public int AiMaxIterationsPerRequest { get; set; } = AiSettings.kDefaultMaxIterationsPerRequest;

        /// <summary>Maximum number of consecutive failed tool call rounds, see <see cref="AiSettings.MaxConsecutiveErrorsPerRequest"/>.</summary>
        [JsonProperty(AiSettings.kMaxConsecutiveErrorsPerRequestKey), JsonPropertyName(AiSettings.kMaxConsecutiveErrorsPerRequestKey)]
        public int AiMaxConsecutiveErrorsPerRequest { get; set; } = AiSettings.kDefaultMaxConsecutiveErrorsPerRequest;

        /// <summary>Compaction reserve of the agent, see <see cref="AiSettings.CompactionReserveTokens"/>.</summary>
        [JsonProperty(AiSettings.kCompactionReserveTokensKey), JsonPropertyName(AiSettings.kCompactionReserveTokensKey)]
        public int AiCompactionReserveTokens { get; set; } = 0;

        /// <summary>Whether the users may chat with the AI assistant, see <see cref="AiSettings.ChatEnabled"/>.</summary>
        [JsonProperty(AiSettings.kChatKey), JsonPropertyName(AiSettings.kChatKey)]
        public bool AiChatEnabled { get; set; } = false;

        /// <summary>
        /// Whether modellers may let the AI assistant check the functional reason of a connection or interface, see
        /// <see cref="AiSettings.ReasonCheckEnabled"/>.
        /// </summary>
        [JsonProperty(AiSettings.kReasonCheckKey), JsonPropertyName(AiSettings.kReasonCheckKey)]
        public bool AiReasonCheckEnabled { get; set; } = false;

        /// <summary>
        /// Roles allowed to chat with the AI assistant as JSON array of role names, every user if empty, see
        /// <see cref="AiSettings.ChatRoles"/>.
        /// </summary>
        [JsonProperty(AiSettings.kChatRolesKey), JsonPropertyName(AiSettings.kChatRolesKey)]
        public string AiChatRoles { get; set; } = AiFunctionRoles.kNoRestriction;

        /// <summary>
        /// Roles allowed to let the AI assistant check the functional reason as JSON array of role names, every user if
        /// empty, see <see cref="AiSettings.ReasonCheckRoles"/>.
        /// </summary>
        [JsonProperty(AiSettings.kReasonCheckRolesKey), JsonPropertyName(AiSettings.kReasonCheckRolesKey)]
        public string AiReasonCheckRoles { get; set; } = AiFunctionRoles.kNoRestriction;

        [JsonProperty("overviewDisplayLines"), JsonPropertyName("overviewDisplayLines"), UserConfigData]
        public int OverviewDisplayLines { get; set; } = 3;

        [JsonProperty("reducedProtocolSet"), JsonPropertyName("reducedProtocolSet")]
        public bool ReducedProtocolSet { get; set; } = true;

        [JsonProperty("reducedProtocolSetProtocols"), JsonPropertyName("reducedProtocolSetProtocols")]
        public string ReducedProtocolSetProtocols { get; set; } = System.Text.Json.JsonSerializer.Serialize(ProtocolNames.DefaultReducedProtocolNames);

        [JsonProperty("createApplicationZones"), JsonPropertyName("createApplicationZones")]
        public bool CreateAppZones { get; set; }

        [JsonProperty("dnsLookup"), JsonPropertyName("dnsLookup")]
        public bool DnsLookup { get; set; } = false;

        [JsonProperty("overwriteExistingNames"), JsonPropertyName("overwriteExistingNames")]
        public bool OverwriteExistingNames { get; set; } = false;

        [JsonProperty("autoReplaceAppServer"), JsonPropertyName("autoReplaceAppServer")]
        public bool AutoReplaceAppServer { get; set; } = false;

        [JsonProperty("importAppDataPath"), JsonPropertyName("importAppDataPath")]
        public string ImportAppDataPath { get; set; } = "";

        [JsonProperty("importAppDataScriptArgs"), JsonPropertyName("importAppDataScriptArgs")]
        public string ImportAppDataScriptArgs { get; set; } = "";

        [JsonProperty("importAppDataSleepTime"), JsonPropertyName("importAppDataSleepTime")]
        public int ImportAppDataSleepTime { get; set; } = 24;

        [JsonProperty("importAppDataStartAt"), JsonPropertyName("importAppDataStartAt")]
        public DateTime ImportAppDataStartAt { get; set; } = DateTime.Now;

        [JsonProperty("importLogDataPath"), JsonPropertyName("importLogDataPath")]
        public string ImportLogDataPath { get; set; } = "[]";

        [JsonProperty("importLogDataScriptArgs"), JsonPropertyName("importLogDataScriptArgs")]
        public string ImportLogDataScriptArgs { get; set; } = "";

        [JsonProperty("importLogDataSleepTime"), JsonPropertyName("importLogDataSleepTime")]
        public int ImportLogDataSleepTime { get; set; } = 0;

        [JsonProperty("importLogDataSleepTimeUnit"), JsonPropertyName("importLogDataSleepTimeUnit")]
        public LogDataImportIntervalUnit ImportLogDataSleepTimeUnit { get; set; } = LogDataImportIntervalUnit.Hours;

        [JsonProperty("importLogDataStartAt"), JsonPropertyName("importLogDataStartAt")]
        public DateTime ImportLogDataStartAt { get; set; } = DateTime.Now;

        [JsonProperty("importLogDataMaxEntries"), JsonPropertyName("importLogDataMaxEntries")]
        public int ImportLogDataMaxEntries { get; set; } = 1000;

        [JsonProperty("importRuleHitsSleepTime"), JsonPropertyName("importRuleHitsSleepTime")]
        public int ImportRuleHitsSleepTime { get; set; } = 1;

        [JsonProperty("importRuleHitsSleepTimeUnit"), JsonPropertyName("importRuleHitsSleepTimeUnit")]
        public RuleHitImportIntervalUnit ImportRuleHitsSleepTimeUnit { get; set; } = RuleHitImportIntervalUnit.Days;

        [JsonProperty("importRuleHitsStartAt"), JsonPropertyName("importRuleHitsStartAt")]
        public DateTime ImportRuleHitsStartAt { get; set; } = DateTime.Now.Date;

        [JsonProperty("logDataRetentionDays"), JsonPropertyName("logDataRetentionDays")]
        public int LogDataRetentionDays { get; set; } = 90;

        [JsonProperty("allowLogDataPortWithoutProtocol"), JsonPropertyName("allowLogDataPortWithoutProtocol")]
        public bool AllowLogDataPortWithoutProtocol { get; set; } = false;

        [JsonProperty("resolveLogDataDns"), JsonPropertyName("resolveLogDataDns")]
        public bool ResolveLogDataDns { get; set; } = true;

        [JsonProperty("replaceExistingLogData"), JsonPropertyName("replaceExistingLogData")]
        public bool ReplaceExistingLogData { get; set; } = true;

        [JsonProperty("showLogDataInConnections"), JsonPropertyName("showLogDataInConnections")]
        public bool ShowLogDataInConnections { get; set; } = false;

        [JsonProperty("hideLogTimeColumn"), JsonPropertyName("hideLogTimeColumn")]
        public bool HideLogTimeColumn { get; set; } = true;

        /// <summary>
        /// Includes the time next to the import date, which ends the aggregation period, in the log heading.
        /// </summary>
        [JsonProperty("showLogImportTimeInHeading"), JsonPropertyName("showLogImportTimeInHeading")]
        public bool ShowLogImportTimeInHeading { get; set; } = false;

        [JsonProperty("defaultLogTimeRangeInSeconds"), JsonPropertyName("defaultLogTimeRangeInSeconds")]
        public int DefaultLogTimeRangeInSeconds { get; set; } = GlobalConst.kDefaultLogTimeRangeInSeconds;

        [JsonProperty(nameof(OwnerSoruceMappingID)), JsonPropertyName(nameof(OwnerSoruceMappingID))]
        public int OwnerSoruceMappingID { get; set; } = 0;

        [JsonProperty(nameof(CustomFieldOwnerKey)), JsonPropertyName(nameof(CustomFieldOwnerKey))]
        public string CustomFieldOwnerKey { get; set; } = "";

        [JsonProperty("ruleOwnerMappingLogLevel"), JsonPropertyName("ruleOwnerMappingLogLevel")]
        public RuleOwnerMappingLogLevel RuleOwnerMappingLogLevel { get; set; } = RuleOwnerMappingLogLevel.Warning;

        [JsonProperty(nameof(CustomFieldChangeIdKey)), JsonPropertyName(nameof(CustomFieldChangeIdKey))]
        public string CustomFieldChangeIdKey { get; set; } = GlobalConst.kDefaultChangeIdKeys;

        [JsonProperty("rolesWithAppDataImport"), JsonPropertyName("rolesWithAppDataImport")]
        public string RolesWithAppDataImport { get; set; } = "[]";

        [JsonProperty("ownerDataImportSyncUsers"), JsonPropertyName("ownerDataImportSyncUsers")]
        public bool OwnerDataImportSyncUsers { get; set; } = true;

        [JsonProperty("importSubnetDataPath"), JsonPropertyName("importSubnetDataPath")]
        public string ImportSubnetDataPath { get; set; } = "";

        [JsonProperty("importSubnetDataSleepTime"), JsonPropertyName("importSubnetDataSleepTime")]
        public int ImportSubnetDataSleepTime { get; set; } = 24;

        [JsonProperty("importSubnetDataStartAt"), JsonPropertyName("importSubnetDataStartAt")]
        public DateTime ImportSubnetDataStartAt { get; set; } = DateTime.Now;

        [JsonProperty("modNamingConvention"), JsonPropertyName("modNamingConvention")]
        public string ModNamingConvention { get; set; } = "";

        [JsonProperty("modIconify"), JsonPropertyName("modIconify"), UserConfigData]
        public bool ModIconify { get; set; } = true;

        [JsonProperty("modCommonAreas"), JsonPropertyName("modCommonAreas")]
        public string ModCommonAreas { get; set; } = "";

        [JsonProperty("modSpecUserAreas"), JsonPropertyName("modSpecUserAreas")]
        public string ModSpecUserAreas { get; set; } = "";

        [JsonProperty("modUpdatableObjAreas"), JsonPropertyName("modUpdatableObjAreas")]
        public string ModUpdatableObjAreas { get; set; } = "";

        [JsonProperty("modComSvcExcludedAreas"), JsonPropertyName("modComSvcExcludedAreas")]
        public string ModComSvcExcludedAreas { get; set; } = "";

        [JsonProperty("modAppServerTypes"), JsonPropertyName("modAppServerTypes")]
        public string ModAppServerTypes { get; set; } = "";

        [JsonProperty("modReqInterfaceName"), JsonPropertyName("modReqInterfaceName")]
        public string ModReqInterfaceName { get; set; } = "";

        [JsonProperty("flowNamingSourceManagementRanking"), JsonPropertyName("flowNamingSourceManagementRanking")]
        public string FlowNamingSourceManagementRanking { get; set; } = "[]";

        [JsonProperty("flowZoneGroupNamePatterns"), JsonPropertyName("flowZoneGroupNamePatterns")]
        public string FlowZoneGroupNamePatterns { get; set; } = "[]";

        [Obsolete("Use notification entries with NotificationClient.InterfaceRequest instead.")]
        [JsonProperty("modReqEmailReceiver"), JsonPropertyName("modReqEmailReceiver")]
        public string ModReqEmailReceiver { get; set; } = nameof(EmailRecipientOption.None);

        [Obsolete("Use notification recipient selection for NotificationClient.InterfaceRequest instead.")]
        [JsonProperty("modReqEmailRequesterInCc"), JsonPropertyName("modReqEmailRequesterInCc")]
        public bool ModReqEmailRequesterInCc { get; set; } = true;

        [JsonProperty("modReqEmailOtherAddresses"), JsonPropertyName("modReqEmailOtherAddresses")]
        public string ModReqEmailOtherAddresses { get; set; } = "";

        [Obsolete("Use notification entries with NotificationClient.InterfaceRequest instead.")]
        [JsonProperty("modReqEmailSubject"), JsonPropertyName("modReqEmailSubject")]
        public string ModReqEmailSubject { get; set; } = "";

        [Obsolete("Use notification entries with NotificationClient.InterfaceRequest instead.")]
        [JsonProperty("modReqEmailBody"), JsonPropertyName("modReqEmailBody")]
        public string ModReqEmailBody { get; set; } = "";

        [Obsolete("Use notification entries with NotificationClient.InterfaceRequest instead.")]
        [JsonProperty("modUnansweredReqEmailBody"), JsonPropertyName("modUnansweredReqEmailBody")]
        public string ModUnansweredReqEmailBody { get; set; } = "";

        [JsonProperty("ruleExpiryEmailBody"), JsonPropertyName("ruleExpiryEmailBody")]
        public string RuleExpiryEmailBody { get; set; } = "";

        [JsonProperty("ownerActiveRuleEmailBody"), JsonPropertyName("ownerActiveRuleEmailBody")]
        public string OwnerActiveRuleEmailBody { get; set; } = "";

        [JsonProperty("ruleExpiryInitiatorKeys"), JsonPropertyName("ruleExpiryInitiatorKeys")]
        public string RuleExpiryInitiatorKeys { get; set; } = "";

        [JsonProperty("modReqTicketTitle"), JsonPropertyName("modReqTicketTitle")]
        public string ModReqTicketTitle { get; set; } = "";

        [JsonProperty("modReqTaskTitle"), JsonPropertyName("modReqTaskTitle")]
        public string ModReqTaskTitle { get; set; } = "";

        [Obsolete("Use notification entries with NotificationClient.InterfaceDecomm instead.")]
        [JsonProperty("modDecommEmailReceiver"), JsonPropertyName("modDecommEmailReceiver")]
        public string ModDecommEmailReceiver { get; set; } = nameof(EmailRecipientOption.None);

        [Obsolete("Use notification entries with NotificationClient.InterfaceDecomm instead.")]
        [JsonProperty("modDecommEmailOtherAddresses"), JsonPropertyName("modDecommEmailOtherAddresses")]
        public string ModDecommEmailOtherAddresses { get; set; } = "";

        [Obsolete("Use notification entries with NotificationClient.InterfaceDecomm instead.")]
        [JsonProperty("modDecommEmailSubject"), JsonPropertyName("modDecommEmailSubject")]
        public string ModDecommEmailSubject { get; set; } = "";

        [Obsolete("Use notification entries with NotificationClient.InterfaceDecomm instead.")]
        [JsonProperty("modDecommEmailBody"), JsonPropertyName("modDecommEmailBody")]
        public string ModDecommEmailBody { get; set; } = "";

        [JsonProperty("modIntegrationMode"), JsonPropertyName("modIntegrationMode")]
        public ModIntegrationMode ModIntegrationMode { get; set; } = ModIntegrationMode.FullyIntegrated;

        [JsonProperty("modIntegrationStates"), JsonPropertyName("modIntegrationStates")]
        public string ModIntegrationStates { get; set; } = "[]";

        [JsonProperty("modIntegrationStateMarker"), JsonPropertyName("modIntegrationStateMarker")]
        public string ModIntegrationStateMarker { get; set; } = ModIntegrationStateConfig.DefaultMarker;

        [JsonProperty("modRolloutActive"), JsonPropertyName("modRolloutActive")]
        public bool ModRolloutActive { get; set; } = true;

        [JsonProperty("modRolloutBundleTasks"), JsonPropertyName("modRolloutBundleTasks")]
        public bool ModRolloutBundleTasks { get; set; } = false;

        [JsonProperty("modRolloutNatHeuristic"), JsonPropertyName("modRolloutNatHeuristic")]
        public bool ModRolloutNatHeuristic { get; set; } = false;

        [JsonProperty("modRolloutRemovedAppServers"), JsonPropertyName("modRolloutRemovedAppServers")]
        public bool ModRolloutRemovedAppServers { get; set; } = false;

        [JsonProperty("modRequestOnlyOwnObjects"), JsonPropertyName("modRequestOnlyOwnObjects")]
        public bool ModRequestOnlyOwnObjects { get; set; } = false;

        [JsonProperty("modRolloutErrorText"), JsonPropertyName("modRolloutErrorText")]
        public string ModRolloutErrorText { get; set; } = "";

        [JsonProperty("modRecertActive"), JsonPropertyName("modRecertActive")]
        public bool ModRecertActive { get; set; } = false;

        [JsonProperty("uiTheme"), JsonPropertyName("uiTheme")]
        public string UiTheme { get; set; } = "fwo";

        [JsonProperty("uiThemeBrand"), JsonPropertyName("uiThemeBrand")]
        public string UiThemeBrand { get; set; } = "#054b8c";

        [JsonProperty("uiThemeNav"), JsonPropertyName("uiThemeNav")]
        public string UiThemeNav { get; set; } = "#054b8c";

        [JsonProperty("uiThemeHeading"), JsonPropertyName("uiThemeHeading")]
        public string UiThemeHeading { get; set; } = "#2684be";

        [JsonProperty("uiThemePageBg"), JsonPropertyName("uiThemePageBg")]
        public string UiThemePageBg { get; set; } = "#eef2f6";

        [JsonProperty("uiThemeTableHead"), JsonPropertyName("uiThemeTableHead")]
        public string UiThemeTableHead { get; set; } = "#e3e9f0";

        [JsonProperty("uiThemeSoftColors"), JsonPropertyName("uiThemeSoftColors")]
        public bool UiThemeSoftColors { get; set; } = false;

        [JsonProperty("modRecertExpectAllModelled"), JsonPropertyName("modRecertExpectAllModelled")]
        public bool ModRecertExpectAllModelled { get; set; } = false;

        [JsonProperty("modRecertText"), JsonPropertyName("modRecertText")]
        public string ModRecertText { get; set; } = "";

        [JsonProperty("externalRequestWaitCycles"), JsonPropertyName("externalRequestWaitCycles")]
        public int ExternalRequestWaitCycles { get; set; } = 0;

        /// <summary>
        /// Whether TLS certificates of all external ticket systems are checked.
        /// </summary>
        [JsonProperty(kExtTicketSystemsCheckCertificatesKey), JsonPropertyName(kExtTicketSystemsCheckCertificatesKey)]
        public bool ExtTicketSystemsCheckCertificates { get; set; } = true;

        /// <summary>
        /// Collects the certificate checking switches needed by external ticket system connections.
        /// </summary>
        /// <returns>The switches for firewall connections and ticket systems.</returns>
        public ExternalCertificateChecks GetExternalCertificateChecks()
        {
            return new ExternalCertificateChecks(ImportCheckCertificates, ExtTicketSystemsCheckCertificates);
        }

        /// <summary>
        /// Lists the certificate checking switches that are off, so that the connections they cover accept any
        /// server certificate. Upgraded installations keep a switch off when it was off before.
        /// </summary>
        /// <returns>The config keys of the switches that are off, in a fixed order; empty when all are on.</returns>
        public List<string> GetUncheckedCertificateSwitches()
        {
            List<string> uncheckedSwitches = [];
            if (!ImportCheckCertificates)
            {
                uncheckedSwitches.Add(kImportCheckCertificatesKey);
            }
            if (!ExtTicketSystemsCheckCertificates)
            {
                uncheckedSwitches.Add(kExtTicketSystemsCheckCertificatesKey);
            }
            if (!EmailCheckCertificates)
            {
                uncheckedSwitches.Add(kEmailCheckCertificatesKey);
            }
            return uncheckedSwitches;
        }

        [JsonProperty("modExtraConfigs"), JsonPropertyName("modExtraConfigs")]
        public string ModExtraConfigs { get; set; } = "";

        [JsonProperty("modModelledMarker"), JsonPropertyName("modModelledMarker")]
        public string ModModelledMarker { get; set; } = "FWOC";

        [JsonProperty("modModelledMarkerLocation"), JsonPropertyName("modModelledMarkerLocation")]
        public string ModModelledMarkerLocation { get; set; } = MarkerLocation.Rulename;

        [JsonProperty("ruleRecognitionOption"), JsonPropertyName("ruleRecognitionOption")]
        public string RuleRecognitionOption { get; set; } = "";

        [JsonProperty("varianceAnalysisSleepTime"), JsonPropertyName("varianceAnalysisSleepTime")]
        public int VarianceAnalysisSleepTime { get; set; } = 0;

        [JsonProperty("varianceAnalysisStartAt"), JsonPropertyName("varianceAnalysisStartAt")]
        public DateTime VarianceAnalysisStartAt { get; set; } = DateTime.Now;

        [JsonProperty("varianceAnalysisSync"), JsonPropertyName("varianceAnalysisSync")]
        public bool VarianceAnalysisSync { get; set; } = false;

        [JsonProperty("varianceAnalysisRefresh"), JsonPropertyName("varianceAnalysisRefresh")]
        public bool VarianceAnalysisRefresh { get; set; } = false;

        [JsonProperty("resolveNetworkAreas"), JsonPropertyName("resolveNetworkAreas"), UserConfigData]
        public bool ResolveNetworkAreas { get; set; } = false;

        [JsonProperty("complianceCheckSleepTime"), JsonPropertyName("complianceCheckSleepTime")]
        public int ComplianceCheckSleepTime { get; set; } = 0;

        [JsonProperty("complianceCheckStartAt"), JsonPropertyName("complianceCheckStartAt")]
        public DateTime ComplianceCheckStartAt { get; set; } = DateTime.Now;

        [JsonProperty("complianceCheckPolicy"), JsonPropertyName("complianceCheckPolicy")]
        public int ComplianceCheckPolicyId { get; set; } = 0;

        [JsonProperty("designatedZoneMatrix"), JsonPropertyName("designatedZoneMatrix")]
        public int DesignatedZoneMatrixId { get; set; } = 0;

        [JsonProperty("complianceCheckMailRecipients"), JsonPropertyName("complianceCheckMailRecipients")]
        public string ComplianceCheckMailRecipients { get; set; } = "";

        [JsonProperty("complianceCheckMailSubject"), JsonPropertyName("complianceCheckMailSubject")]
        public string ComplianceCheckMailSubject { get; set; } = "";

        [JsonProperty("complianceCheckMailBody"), JsonPropertyName("complianceCheckMailBody")]
        public string ComplianceCheckMailBody { get; set; } = "";

        [JsonProperty("matrixAllowNestedZones"), JsonPropertyName("matrixAllowNestedZones")]
        public bool MatrixAllowNestedZones { get; set; } = false;

        [JsonProperty("complianceCheckScheduledDiffReportsIntervals"), JsonPropertyName("complianceCheckScheduledDiffReportsIntervals")]
        public string ComplianceCheckScheduledDiffReportsIntervals { get; set; } = "";

        [JsonProperty("complianceCheckInternetZoneObject"), JsonPropertyName("complianceCheckInternetZoneObject")]
        public string ComplianceCheckInternetZoneObject { get; set; } = "";

        [JsonProperty("complianceCheckMaxPrintedViolations"), JsonPropertyName("complianceCheckMaxPrintedViolations")]
        public int ComplianceCheckMaxPrintedViolations { get; set; } = 0;

        [JsonProperty("sortMatrixByID"), JsonPropertyName("sortMatrixByID")]
        public bool SortMatrixByID { get; set; } = false;

        [JsonProperty("complianceCheckRelevantManagements"), JsonPropertyName("complianceCheckRelevantManagements")]
        public string ComplianceCheckRelevantManagements { get; set; } = "";

        [Obsolete("Legacy report scheduler migration data. Use report schedule notifications instead.")]
        [JsonProperty("reportSchedulerConfig"), JsonPropertyName("reportSchedulerConfig")]
        public string ReportSchedulerConfig { get; set; } = "";

        [JsonProperty("debugConfig"), JsonPropertyName("debugConfig")]
        public string DebugConfig { get; set; } = "";

        [JsonProperty("autoCalculateInternetZone"), JsonPropertyName("autoCalculateInternetZone")]
        public bool AutoCalculateInternetZone { get; set; } = true;

        [JsonProperty("autoCalculateUndefinedInternalZone"), JsonPropertyName("autoCalculateUndefinedInternalZone")]
        public bool AutoCalculateUndefinedInternalZone { get; set; } = true;

        [JsonProperty("internalZoneRange_10_0_0_0_8"), JsonPropertyName("internalZoneRange_10_0_0_0_8")]
        public bool InternalZoneRange_10_0_0_0_8 { get; set; } = true;

        [JsonProperty("internalZoneRange_172_16_0_0_12"), JsonPropertyName("internalZoneRange_172_16_0_0_12")]
        public bool InternalZoneRange_172_16_0_0_12 { get; set; } = true;

        [JsonProperty("internalZoneRange_192_168_0_0_16"), JsonPropertyName("internalZoneRange_192_168_0_0_16")]
        public bool InternalZoneRange_192_168_0_0_16 { get; set; } = true;

        [JsonProperty("internalZoneRange_0_0_0_0_8"), JsonPropertyName("internalZoneRange_0_0_0_0_8")]
        public bool InternalZoneRange_0_0_0_0_8 { get; set; } = true;

        [JsonProperty("internalZoneRange_127_0_0_0_8"), JsonPropertyName("internalZoneRange_127_0_0_0_8")]
        public bool InternalZoneRange_127_0_0_0_8 { get; set; } = true;

        [JsonProperty("internalZoneRange_169_254_0_0_16"), JsonPropertyName("internalZoneRange_169_254_0_0_16")]
        public bool InternalZoneRange_169_254_0_0_16 { get; set; } = true;

        [JsonProperty("internalZoneRange_224_0_0_0_4"), JsonPropertyName("internalZoneRange_224_0_0_0_4")]
        public bool InternalZoneRange_224_0_0_0_4 { get; set; } = true;

        [JsonProperty("internalZoneRange_240_0_0_0_4"), JsonPropertyName("internalZoneRange_240_0_0_0_4")]
        public bool InternalZoneRange_240_0_0_0_4 { get; set; } = true;

        [JsonProperty("internalZoneRange_255_255_255_255_32"), JsonPropertyName("internalZoneRange_255_255_255_255_32")]
        public bool InternalZoneRange_255_255_255_255_32 { get; set; } = true;

        [JsonProperty("internalZoneRange_192_0_2_0_24"), JsonPropertyName("internalZoneRange_192_0_2_0_24")]
        public bool InternalZoneRange_192_0_2_0_24 { get; set; } = true;

        [JsonProperty("internalZoneRange_198_51_100_0_24"), JsonPropertyName("internalZoneRange_198_51_100_0_24")]
        public bool InternalZoneRange_198_51_100_0_24 { get; set; } = true;

        [JsonProperty("internalZoneRange_203_0_113_0_24"), JsonPropertyName("internalZoneRange_203_0_113_0_24")]
        public bool InternalZoneRange_203_0_113_0_24 { get; set; } = true;

        [JsonProperty("internalZoneRange_100_64_0_0_10"), JsonPropertyName("internalZoneRange_100_64_0_0_10")]
        public bool InternalZoneRange_100_64_0_0_10 { get; set; } = true;

        [JsonProperty("internalZoneRange_192_0_0_0_24"), JsonPropertyName("internalZoneRange_192_0_0_0_24")]
        public bool InternalZoneRange_192_0_0_0_24 { get; set; } = true;

        [JsonProperty("internalZoneRange_192_88_99_0_24"), JsonPropertyName("internalZoneRange_192_88_99_0_24")]
        public bool InternalZoneRange_192_88_99_0_24 { get; set; } = true;

        [JsonProperty("internalZoneRange_198_18_0_0_15"), JsonPropertyName("internalZoneRange_198_18_0_0_15")]
        public bool InternalZoneRange_198_18_0_0_15 { get; set; } = true;

        [JsonProperty("autoCalculatedZonesAtTheEnd"), JsonPropertyName("autoCalculatedZonesAtTheEnd")]
        public bool AutoCalculatedZonesAtTheEnd { get; set; } = true;

        [JsonProperty("treatDynamicAndDomainObjectsAsInternet"), JsonPropertyName("treatDynamicAndDomainObjectsAsInternet")]
        public bool TreatDynamicAndDomainObjectsAsInternet { get; set; } = true;

        [JsonProperty("showShortColumnsInComplianceReports"), JsonPropertyName("showShortColumnsInComplianceReports")]
        public bool ShowShortColumnsInComplianceReports { get; set; } = true;

        [JsonProperty("importedMatrixReadOnly"), JsonPropertyName("importedMatrixReadOnly")]
        public bool ImportedMatrixReadOnly { get; set; } = true;

        [JsonProperty("accessTokenLifetime"), JsonPropertyName("accessTokenLifetime")]
        public int AccessTokenLifetime { get; set; } = 1;

        [JsonProperty("accessTokenLifetimeUnit"), JsonPropertyName("accessTokenLifetimeUnit")]
        public TokenLifetimeUnit AccessTokenLifetimeUnit { get; set; } = TokenLifetimeUnit.Hours;

        [JsonProperty("refreshTokenLifetime"), JsonPropertyName("refreshTokenLifetime")]
        public int RefreshTokenLifetime { get; set; } = 1;

        [JsonProperty("refreshTokenLifetimeUnit"), JsonPropertyName("refreshTokenLifetimeUnit")]
        public TokenLifetimeUnit RefreshTokenLifetimeUnit { get; set; } = TokenLifetimeUnit.Days;

        /// <summary>
        /// Maximum duration of a session from its login, together with <see cref="SessionMaxLifetimeUnit"/>: refreshing
        /// the tokens does not extend a session beyond it. Never shorter than the refresh-token lifetime.
        /// </summary>
        [JsonProperty("sessionMaxLifetime"), JsonPropertyName("sessionMaxLifetime")]
        public int SessionMaxLifetime { get; set; } = 1;

        /// <summary>Unit of <see cref="SessionMaxLifetime"/>.</summary>
        [JsonProperty("sessionMaxLifetimeUnit"), JsonPropertyName("sessionMaxLifetimeUnit")]
        public TokenLifetimeUnit SessionMaxLifetimeUnit { get; set; } = TokenLifetimeUnit.Days;

        [JsonProperty("pathAnalysisAlgorithm"), JsonPropertyName("pathAnalysisAlgorithm")]
        public long PathAnalysisAlgorithm { get; set; } = GlobalConst.kPathAnalysisAlgorithmNone;

        [JsonProperty("complianceCheckElementsPerFetch"), JsonPropertyName("complianceCheckElementsPerFetch")]
        public int ComplianceCheckElementsPerFetch { get; set; } = 500;

        [JsonProperty("complianceCheckAvailableProcessors"), JsonPropertyName("complianceCheckAvailableProcessors")]
        public int ComplianceCheckAvailableProcessors { get; set; } = 4;

        [JsonProperty("complianceFilterOutInitialViolations"), JsonPropertyName("complianceFilterOutInitialViolations")]
        public bool ComplianceFilterOutInitialViolations { get; set; } = false;

        [JsonProperty("complianceDiffFilterExistingViolations"), JsonPropertyName("complianceDiffFilterExistingViolations")]
        public bool ComplianceDiffFilterExistingViolations { get; set; } = false;

        [JsonProperty("reportingPersonalPreferredCollapseState"), JsonPropertyName("reportingPersonalPreferredCollapseState"), UserConfigData]
        public PreferredCollapseState ReportingPersonalPreferredCollapseState { get; set; } = PreferredCollapseState.Collapsed;

        [JsonProperty("allowFullRollback"), JsonPropertyName("allowFullRollback")]
        public bool AllowFullRollback { get; set; } = false;

        public ConfigData(bool editable = false)
        {
            Editable = editable;
        }

        public object Clone()
        {
            // Watch out for references they need to be deep cloned (currently none)
            ConfigData configData = (ConfigData)MemberwiseClone();
            return configData;
        }

        public object CloneEditable()
        {
            object clone = Clone();
            typeof(ConfigData).GetProperty("Editable")?.SetValue(clone, true);
            return clone;
        }
    }
}
