using Newtonsoft.Json;
using System.Text.Json.Serialization;
using FWO.Basics;
using FWO.Data;
using FWO.Data.Labelling;
using FWO.Data.Modelling;
using FWO.Data.Enums;

namespace FWO.Config.Api.Data
{
    /// <summary>The settings of the modelling: general settings, labels, notifications and log data.</summary>
    public partial class ConfigData
    {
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

        [JsonProperty("allowServerInConn"), JsonPropertyName("allowServerInConn")]
        public bool AllowServerInConn { get; set; } = true;

        [JsonProperty("allowServiceInConn"), JsonPropertyName("allowServiceInConn")]
        public bool AllowServiceInConn { get; set; } = true;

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

        [JsonProperty("importLogDataPath"), JsonPropertyName("importLogDataPath")]
        public string ImportLogDataPath { get; set; } = "[]";

        [JsonProperty("importLogDataScriptArgs"), JsonPropertyName("importLogDataScriptArgs"), SensitiveConfigData]
        public string ImportLogDataScriptArgs { get; set; } = "";

        [JsonProperty("importLogDataSleepTime"), JsonPropertyName("importLogDataSleepTime")]
        public int ImportLogDataSleepTime { get; set; } = 0;

        [JsonProperty("importLogDataSleepTimeUnit"), JsonPropertyName("importLogDataSleepTimeUnit")]
        public LogDataImportIntervalUnit ImportLogDataSleepTimeUnit { get; set; } = LogDataImportIntervalUnit.Hours;

        [JsonProperty("importLogDataMaxEntries"), JsonPropertyName("importLogDataMaxEntries")]
        public int ImportLogDataMaxEntries { get; set; } = 1000;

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

        [JsonProperty("modNamingConvention"), JsonPropertyName("modNamingConvention")]
        public string ModNamingConvention { get; set; } = "";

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

        /// <summary>
        /// Whether services missing on a management are requested in object tasks of their own before the rule tasks, with
        /// names generated from protocol and ports ("tcp_8080", "icmp_all"); only in the fully integrated mode, and not on
        /// managements handing tasks to an external ticket system or writing labels. On for new installations.
        /// </summary>
        [JsonProperty("modRequestServicesAsObjects"), JsonPropertyName("modRequestServicesAsObjects")]
        public bool ModRequestServicesAsObjects { get; set; } = false;

        /// <summary>Whether connections can be limited in time by time objects, which are requested on Check Point managements.</summary>
        [JsonProperty("modTimeObjects"), JsonPropertyName("modTimeObjects")]
        public bool ModTimeObjects { get; set; } = false;

        [JsonProperty("modRolloutErrorText"), JsonPropertyName("modRolloutErrorText")]
        public string ModRolloutErrorText { get; set; } = "";

        [JsonProperty("modRecertActive"), JsonPropertyName("modRecertActive")]
        public bool ModRecertActive { get; set; } = false;

        [JsonProperty("modRecertExpectAllModelled"), JsonPropertyName("modRecertExpectAllModelled")]
        public bool ModRecertExpectAllModelled { get; set; } = false;

        [JsonProperty("modRecertText"), JsonPropertyName("modRecertText")]
        public string ModRecertText { get; set; } = "";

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
        public DateTime VarianceAnalysisStartAt { get; set; }

        [JsonProperty("varianceAnalysisSync"), JsonPropertyName("varianceAnalysisSync")]
        public bool VarianceAnalysisSync { get; set; } = false;

        [JsonProperty("varianceAnalysisRefresh"), JsonPropertyName("varianceAnalysisRefresh")]
        public bool VarianceAnalysisRefresh { get; set; } = false;
    }
}
