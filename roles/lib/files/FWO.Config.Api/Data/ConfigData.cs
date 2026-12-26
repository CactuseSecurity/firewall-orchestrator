using Newtonsoft.Json;
using System.Text.Json.Serialization;
using FWO.Basics;
using FWO.Data;
using FWO.Data.Enums;
using FWO.Mail;
using FWO.Basics.Enums;

namespace FWO.Config.Api.Data
{
    [AttributeUsage(AttributeTargets.Property)]
    public class UserConfigDataAttribute : Attribute { }

    /// <summary>
    /// Marks a setting whose value must never be written to a log, e.g. a password or a header that may carry a secret.
    /// Changes of such a setting are audited without the value.
    /// </summary>
    [AttributeUsage(AttributeTargets.Property)]
    public class SensitiveConfigDataAttribute : Attribute
    {
        /// <summary>
        /// True for a URL whose scheme, host and port may be logged. The rest is hidden, as its path or query may carry a key.
        /// </summary>
        public bool ShowUrlHost { get; init; }
    }

    public partial class ConfigData : ICloneable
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
        public DateTime AutoDiscoverStartAt { get; set; }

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
        public DateTime ImpChangeNotifyStartAt { get; set; }

        [JsonProperty("updateRuleOwnerMappingSleepTime"), JsonPropertyName("updateRuleOwnerMappingSleepTime")]
        public int UpdateRuleOwnerMappingSleepTime { get; set; } = 60;

        [JsonProperty("varianceNameFieldWaitTime"), JsonPropertyName("varianceNameFieldWaitTime")]
        public int VarianceNameFieldWaitTime { get; set; } = 0;

        [JsonProperty("flowSyncSleepTime"), JsonPropertyName("flowSyncSleepTime")]
        public int FlowSyncSleepTime { get; set; } = 0;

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

        [JsonProperty("emailPassword"), JsonPropertyName("emailPassword"), SensitiveConfigData]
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
        public DateTime DailyCheckStartAt { get; set; }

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

        [JsonProperty("ruleOwnershipMode"), JsonPropertyName("ruleOwnershipMode")]
        public RuleOwnershipMode RuleOwnershipMode { get; set; } = RuleOwnershipMode.mixed;

        [JsonProperty("importAppDataPath"), JsonPropertyName("importAppDataPath")]
        public string ImportAppDataPath { get; set; } = "";

        [JsonProperty("importAppDataScriptArgs"), JsonPropertyName("importAppDataScriptArgs"), SensitiveConfigData]
        public string ImportAppDataScriptArgs { get; set; } = "";

        [JsonProperty("importAppDataSleepTime"), JsonPropertyName("importAppDataSleepTime")]
        public int ImportAppDataSleepTime { get; set; } = 24;

        [JsonProperty("importAppDataStartAt"), JsonPropertyName("importAppDataStartAt")]
        public DateTime ImportAppDataStartAt { get; set; }

        [JsonProperty("importLogDataStartAt"), JsonPropertyName("importLogDataStartAt")]
        public DateTime ImportLogDataStartAt { get; set; }

        [JsonProperty("importRuleHitsSleepTime"), JsonPropertyName("importRuleHitsSleepTime")]
        public int ImportRuleHitsSleepTime { get; set; } = 1;

        [JsonProperty("importRuleHitsSleepTimeUnit"), JsonPropertyName("importRuleHitsSleepTimeUnit")]
        public RuleHitImportIntervalUnit ImportRuleHitsSleepTimeUnit { get; set; } = RuleHitImportIntervalUnit.Days;

        [JsonProperty("importRuleHitsStartAt"), JsonPropertyName("importRuleHitsStartAt")]
        public DateTime ImportRuleHitsStartAt { get; set; }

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
        public DateTime ImportSubnetDataStartAt { get; set; }

        [JsonProperty("modIconify"), JsonPropertyName("modIconify"), UserConfigData]
        public bool ModIconify { get; set; } = true;

        [JsonProperty("flowNamingSourceManagementRanking"), JsonPropertyName("flowNamingSourceManagementRanking")]
        public string FlowNamingSourceManagementRanking { get; set; } = "[]";

        [JsonProperty("flowZoneGroupNamePatterns"), JsonPropertyName("flowZoneGroupNamePatterns")]
        public string FlowZoneGroupNamePatterns { get; set; } = "[]";

        [JsonProperty("ruleExpiryEmailBody"), JsonPropertyName("ruleExpiryEmailBody")]
        public string RuleExpiryEmailBody { get; set; } = "";

        [JsonProperty("ownerActiveRuleEmailBody"), JsonPropertyName("ownerActiveRuleEmailBody")]
        public string OwnerActiveRuleEmailBody { get; set; } = "";

        [JsonProperty("ruleExpiryInitiatorKeys"), JsonPropertyName("ruleExpiryInitiatorKeys")]
        public string RuleExpiryInitiatorKeys { get; set; } = "";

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

        [JsonProperty("resolveNetworkAreas"), JsonPropertyName("resolveNetworkAreas"), UserConfigData]
        public bool ResolveNetworkAreas { get; set; } = false;

        [Obsolete("Legacy report scheduler migration data. Use report schedule notifications instead.")]
        [JsonProperty("reportSchedulerConfig"), JsonPropertyName("reportSchedulerConfig")]
        public string ReportSchedulerConfig { get; set; } = "";

        [JsonProperty("debugConfig"), JsonPropertyName("debugConfig")]
        public string DebugConfig { get; set; } = "";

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
