namespace FWO.Basics
{
    /// <summary>
    /// Global string constants used e.g. as database keys etc.
    /// </summary>
    public struct GlobalConst
    {
        public const string kFwoProdName = "fworch";
        public const string kFwoBaseDir = "/usr/local/" + kFwoProdName;
        public const string kMainKeyFile = kFwoBaseDir + "/etc/secrets/main_key";

        public const string kEnglish = "English";
        public const string kUserRolesSelection = "user_roles";
        public const int kTenant0Id = 1;
        // tenant ids are generated from 1 upwards, so no tenant has this id
        public const int kUnresolvedTenantId = 0;

        public const int kSessionExpirationTimeDefault = 720; // 60 * 12

        public const int kSidebarLeftWidth = 300;
        public const int kGlobLibraryWidth = kSidebarLeftWidth + 400;
        public const int kObjLibraryWidth = kSidebarLeftWidth + 300;
        public const int kSidebarRightWidth = 300;
        public const int kMinutesToMilliseconds = 60000;
        public const int kDaysPerWeek = 7;
        public const int kMonthsPerYear = 12;
        public const int kMaxPortNumber = 65535;
        public const int kAnyIpProtocolId = -1;
        // log time range of a log data import file which does not name its own (one week)
        public const int kDefaultLogTimeRangeInSeconds = kDaysPerWeek * (int)TimeSpan.SecondsPerDay;
        // an import script is waited for with a timeout in milliseconds which has to fit into an int
        public const int kMaxImportScriptTimeoutMinutes = int.MaxValue / kMinutesToMilliseconds;
        // largest data import file (app, area, log data) read into the middleware: 256 MiB
        public const long kMaxImportFileBytes = 256L * 1024 * 1024;
        // page size of the REST list endpoints, configurable as maxRestResponseObjectLimit
        public const int kDefaultMaxRestResponseObjectLimit = 10000;
        // lowest configurable page size, so clients reading a whole list (e.g. the UI) need few requests per list
        public const int kMinRestResponseObjectLimit = 100;
        // highest configurable page size, so the setting cannot lift the result cap of the REST list endpoints
        public const int kMaxRestResponseObjectLimitCeiling = 100000;
        public const int kOwnerResponsibleTypeMain = 1;
        public const int kOwnerResponsibleTypeSupporting = 2;
        public const int kOwnerResponsibleTypeOptionalEscalation = 3;

        public const string kHtml = "html";
        public const string kPdf = "pdf";
        public const string kJson = "json";
        public const string kCsv = "csv";

        public const string kAutodiscovery = "autodiscovery";
        public const string kDailyCheck = "dailycheck";
        public const string kWorkflow = "workflow";
        public const string kUi = "ui";
        public const string kCertification = "Certification";
        public const string kImportAppData = "importAppData";
        public const string kImportLogData = "importLogData";
        public const string kImportRuleHits = "importRuleHits";
        public const string kAdjustAppServerNames = "adjustAppServerNames";
        public const string kImportAreaSubnetData = "importAreaSubnetData";
        public const string kImportZoneMatrixData = "importZoneMatrixData";
        public const string kVarianceAnalysis = "varianceAnalysis";
        public const string kVarianceRuleOwnerPrefilter = "varianceRuleOwnerPrefilter";
        public const string kManual = "manual";
        // change_history.module: names the subsystem that wrote a history row and therefore
        // which enum its object_type has to be read against. Workflow rows use the same literal as
        // their change_source, because the workflow module has exactly one provenance. Keeping it a
        // single constant avoids two identical literals that would silently drift apart.
        public const string kModuleModelling = "modelling";
        public const string kModuleWorkflow = "workflow";
        public const string kCSV_ = "CSV_";
        public const string kDoku_ = "Doku_";
        public const string k_user = "_user";
        public const string k_user2 = "-user";
        public const string kUpdatable = "updatable";
        public const string kNAT = "NAT";
        public const string k_demo = "_demo";
        public const string kClosed = "closed";

        public const string kPlaceholderMarker = "@@";
        public const string kModellerGroup = "ModellerGroup_";
        public const string kImportChangeNotify = "importChangeNotify";
        public const string kSystemUser = "system";
        public const string kRuleOwnerMapping = "ruleOwnerMapping";
        public const string kExternalRequest = "externalRequest";
        public const string kComplianceCheck = "complianceCheck";
        public const string kFlowSync = "flowSync";
        public const long kPathAnalysisAlgorithmNone = 1;
        public const long kPathAnalysisAlgorithmNetworkZoneTree = 2;
        public const long kPathAnalysisAlgorithmForEachDevice = 3;
        public const long kPathAnalysisAlgorithmFirstDevice = 4;

        public const string kLdapInternalPostfix = "dc=" + kFwoProdName + ",dc=internal";
        public const int kLdapInternalId = 1;
        public const string kDummyAppRole = "DummyAppRole";
        public const string kUndefinedText = "(undefined text)";

        public const string kStyleHighlightedRed = "color: red;";

        /// <summary>
        /// Content security policy of an exported report or notification document.
        /// The export is a self contained document: it carries its styles inline and loads nothing else,
        /// so everything but inline styling is denied. This keeps a reference that was smuggled into a
        /// stored value from being fetched - by the headless browser that renders the pdf, and by the
        /// browser of whoever opens the exported html afterwards.
        /// </summary>
        public const string kExportContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; font-src 'none'; img-src 'none'; script-src 'none'; frame-src 'none'; connect-src 'none'; form-action 'none'; base-uri 'none'";
        public const string kStyleHighlightedGreen = "color: green;";
        public const string kStyleDeleted = "color: red; text-decoration: line-through red;";
        public const string kStyleAdded = "color: green; text-decoration: bold;";
        public const string kStyleMissing = kStyleHighlightedRed;
        public const string kStyleSurplus = "color: #b45309;";

        // root owned, outside the fworch home; keep in step with fworch_browser_dir (inventory/group_vars/all.yml)
        public const string ChromeBinPathLinux = "/usr/local/lib/fworch";
        public const string ChromiumHeadlessBinPathLinux = "/usr/local/lib/fworch/chromium-headless";
        public const string TestPDFFilePath = "pdffile.pdf";
        public const string TestPDFHtmlTemplate = "<html><body><h1>test</h1><h2>test mit puppteer</h2></body></html>";

        public const int MaxUploadFileSize = 5 * 1024 * 1024; // 5 MB

        // qad: these two strings should be replaced by customer specific setting values asap
        public const string kField2 = "field-2";
        public const string kDatumRegelpr = "Datum-Regelpruefung";

        // fallback used whenever the CustomFieldChangeIdKey setting is unavailable
        public const string kDefaultChangeIdKeys = "[\"field-2\",\"ChangeID\"]";

        public const string BrowserResourceSaving = "This may occur when a browser goes into resource saving mode";
    }

    public struct PageName
    {
        public const string ReportGeneration = "report/generation";
        public const string Certification = "certification";
        public const string Modelling = "networkmodelling";
    }

    public struct ObjectType
    {
        public const string Group = "group";
        public const string Host = "host";
        public const string Network = "network";
        public const string IPRange = "ip_range";
        public const string DynamicNetObj = "dynamic_net_obj";
        public const string AccessRole = "access-role";
        public const string Domain = "domain";

        /// <summary>
        /// Determines whether a network object has an address range that is resolved only at policy evaluation time.
        /// </summary>
        public static bool IsDynamicallyResolvedObject(string objectTypeName)
        {
            return objectTypeName == DynamicNetObj || objectTypeName == Domain || objectTypeName == AccessRole;
        }
    }

    public struct ServiceType
    {
        public const string Group = "group";
        public const string SimpleService = "simple";
        public const string Rpc = "rpc";
    }

    public struct MarkerLocation
    {
        public const string Rulename = "rulename";
        public const string Comment = "comment";
        public const string Customfields = "customfields";
    }

    public struct QueryVar
    {
        public const string Limit = "limit";
        public const string Offset = "offset";
        public const string Time = "time";
        public const string ImportIdStart = "import_id_start";
        public const string ImportIdEnd = "import_id_end";
        public const string ImportIdOld = "import_id_old";
        public const string ImportIdNew = "import_id_new";
        public const string IncludeObjectsInChangesReport = "include_objects_in_changes_report";
        public const string MgmIds = "mgmIds";
        public const string MgmId = "mgmId";
        public const string ManagementId = "management_id";
        public const string RuleIds = "ruleIds";
        public const string RuleId = "rule_id";
        public const string NwObjIds = "nwObjIds";
        public const string SvcIds = "svcIds";
        public const string UserIds = "userIds";
        public const string RulebaseIds = "rulebaseIds";
    }

    public struct Placeholder
    {
        public const string APPNAME = "@@APPNAME@@";
        public const string APPID = "@@APPID@@";

        public const string ACTION = "@@ACTION@@";
        public const string CHANGEACTION = "@@CHANGEACTION@@";
        public const string COMMENT = "@@COMMENT@@";
        public const string CONN_NUMBER = "@@CONN_NUMBER@@";
        public const string CONTENT = "@@CONTENT@@";
        public const string COUNT = "@@COUNT@@";
        public const string DATE = "@@DATE@@";
        public const string DAYS = "@@DAYS@@";
        public const string DESTINATIONS = "@@DESTINATIONS@@";
        public const string FAIL_NUMBER = "@@FAIL_NUMBER@@";
        public const string GROUPNAME = "@@GROUPNAME@@";
        public const string IMPLTASK_ID = "@@IMPLTASK_ID@@";
        public const string IMPLTASK_TITLE = "@@IMPLTASK_TITLE@@";
        public const string INTERFACE_LINK = "@@INTERFACE_LINK@@";
        public const string INTERFACE_NAME = "@@INTERFACE_NAME@@";
        public const string IP = "@@IP@@";
        public const string MANAGEMENT_ID = "@@MANAGEMENT_ID@@";
        public const string MANAGEMENT_NAME = "@@MANAGEMENT_NAME@@";
        public const string MEMBERS = "@@MEMBERS@@";
        public const string NEW_INTERFACE_LINK = "@@NEW_INTERFACE_LINK@@";
        public const string NEW_INTERFACE_NAME = "@@NEW_INTERFACE_NAME@@";
        public const string OBJECT_DETAILS = "@@OBJECT_DETAILS@@";
        public const string OBJECTNAME = "@@OBJECTNAME@@";
        public const string OBJECT_TYPE = "@@OBJECT_TYPE@@";
        public const string OBJUPDSTATUS = "@@OBJUPDSTATUS@@";
        public const string OK_NUMBER = "@@OK_NUMBER@@";
        public const string ONBEHALF = "@@ONBEHALF@@";
        public const string ORDERNAME = "@@ORDERNAME@@";
        public const string PORT = "@@PORT@@";
        public const string PRIORITY = "@@PRIORITY@@";
        public const string PROTOCOLNAME = "@@PROTOCOLNAME@@";
        public const string PROTOCOLID = "@@PROTOCOLID@@";
        public const string REASON = "@@REASON@@";
        public const string REQUESTDATE = "@@REQUESTDATE@@";
        public const string REQUESTER = "@@REQUESTER@@";
        public const string REQUESTING_APPNAME = "@@REQUESTING_APPNAME@@";
        public const string REQUESTING_APPID = "@@REQUESTING_APPID@@";
        public const string REQTASK_ID = "@@REQTASK_ID@@";
        public const string REQTASK_TITLE = "@@REQTASK_TITLE@@";
        public const string RULE_NUMBER = "@@RULE_NUMBER@@";
        public const string RULE_TABLE = "@@RULE_TABLE@@";
        public const string SERVICENAME = "@@SERVICENAME@@";
        public const string SERVICES = "@@SERVICES@@";
        public const string SOURCES = "@@SOURCES@@";
        public const string STATECHANGE_COMMENT = "@@STATECHANGE_COMMENT@@";
        public const string STATUS = "@@STATUS@@";
        public const string TASKCOMMENT = "@@TASKCOMMENT@@";
        public const string TASKS = "@@TASKS@@";
        public const string TICKET_ID = "@@TICKET_ID@@";
        public const string TICKET_SUBJECT = "@@TICKET_SUBJECT@@";
        public const string TICKET_TITLE = "@@TICKET_TITLE@@";
        public const string TIME_INTERVAL = "@@TIME_INTERVAL@@";
        public const string TYPE = "@@TYPE@@";
        public const string USER_NAME = "@@USER_NAME@@";
    }

    public enum OwnerMappingSourceStm
    {
        Disabled = 0,
        IpBased = 1,
        CustomField = 2,
        NameField = 3,
        Manual = 4
    }

    public struct ImportType
    {
        public const int RULE = 1;
        public const int OWNER = 2;
        public const int ADMIN_VIA_REINITIALIZE_BTN = 3;
        public const int LOG = 4;
    }

    public struct ChangelogActionType
    {
        public const Char INSERT = 'I';
        public const Char CHANGE = 'C';
        public const Char DELETE = 'D';
        public const Char DEACTIVATE = 'X';
        public const Char REACTIVATE = 'R';
    }

    public struct RuleActions
    {
        public const string Accept = "accept";
        public const string Deny = "deny";
        public const string Any = "any";
        public const string Reject = "reject";
        public const string Drop = "drop";

        /// <summary>
        /// Check Point parent rule that hands matching traffic to an inline layer; the rules of that layer decide.
        /// </summary>
        public const string InnerLayer = "inner layer";

        /// <summary>
        /// Returns whether the normalized action name blocks traffic.
        /// </summary>
        public static bool IsDropAction(string? action)
        {
            return action == Drop || action == Reject || action == Deny;
        }

        /// <summary>
        /// Returns whether a rule with this normalized action lets matching traffic pass, as accept does. Besides accept these
        /// are e.g. inform, ask, client auth or permit. Drop actions do not, nor does an inner layer parent rule, whose
        /// inline layer decides; a rule without action is not regarded as permitting either.
        /// </summary>
        public static bool IsPermittingAction(string? action)
        {
            return !string.IsNullOrEmpty(action) && !IsDropAction(action) && action != InnerLayer;
        }
    }

    public enum ChunkMergeMode
    {
        None = 0,
        MutationAffectedRowsAndReturning = 1,
        TopLevelArrayConcat = 2,
        MutationAffectedRowsOnly = 3
    }
}
