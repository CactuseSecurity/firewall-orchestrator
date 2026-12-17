using System.Globalization;
using System.Text;
using FWO.Basics;
using FWO.Data;
using FWO.Data.Labelling;
using FWO.Data.Report;
using FWO.Config.Api;
using FWO.Encoders;
using FWO.Report;
using FWO.Report.Filter;

namespace FWO.Ui.Display
{
    public class RuleDisplayBase(UserConfig userConfig)
    {
        protected UserConfig userConfig = userConfig;

        /// <summary>ISO calendar date, used where no user format applies (machine-readable output).</summary>
        protected const string kIsoDateFormat = "yyyy-MM-dd";

        // whether the reported rules carry labels; until a report sets them, the label columns are shown
        private bool hasSourceLabels = true;
        private bool hasDestinationLabels = true;
        private bool hasRuleLabels = true;
        private static readonly RuleChange[] kNoRuleChanges = [];

        /// <summary>
        /// True if the source and destination labels get own columns.
        /// </summary>
        public bool ShowSideLabelColumns => userConfig.RuleLabelDisplayMode == RuleLabelDisplayMode.LabelColumns;

        /// <summary>
        /// True if the source labels column (html) or field (csv, json) is shown: according to the settings, and only
        /// if a reported rule has source labels, so that reports without labels stay unchanged.
        /// </summary>
        public bool ShowSourceLabelColumn => ShowSideLabelColumns && hasSourceLabels;

        /// <summary>
        /// True if the destination labels column (html) is shown, see <see cref="ShowSourceLabelColumn"/>.
        /// </summary>
        public bool ShowDestinationLabelColumn => ShowSideLabelColumns && hasDestinationLabels;

        /// <summary>
        /// True if csv and json contain the source labels.
        /// </summary>
        public bool ShowSourceLabelField => ShowSideLabelFields && hasSourceLabels;

        /// <summary>
        /// True if csv and json contain the destination labels.
        /// </summary>
        public bool ShowDestinationLabelField => ShowSideLabelFields && hasDestinationLabels;

        /// <summary>
        /// Notes which kinds of labels the reported rules carry, so that only label columns with content are shown.
        /// </summary>
        /// <param name="rules">All rules of the report.</param>
        public void SetLabelPresence(IEnumerable<Rule> rules)
        {
            List<Rule> reportedRules = [.. rules];
            hasSourceLabels = reportedRules.Exists(rule => rule.SourceLabels is { Count: > 0 });
            hasDestinationLabels = reportedRules.Exists(rule => rule.DestinationLabels is { Count: > 0 });
            hasRuleLabels = reportedRules.Exists(rule => rule.RuleLabels is { Count: > 0 });
        }

        /// <summary>
        /// Notes which kinds of labels the rules before and after the reported changes carry.
        /// An added rule has no old version and a deleted rule no new version: the API delivers null for them.
        /// </summary>
        /// <param name="ruleChanges">All rule changes of the report.</param>
        public void SetLabelPresence(IEnumerable<RuleChange> ruleChanges)
        {
            List<RuleChange> changes = [.. ruleChanges];
            List<Rule?> ruleVersions = [.. changes.Select(change => change.OldRule), .. changes.Select(change => change.NewRule)];
            SetLabelPresence(ruleVersions.OfType<Rule>());
        }

        /// <summary>
        /// All rules of the given managements.
        /// </summary>
        public static IEnumerable<Rule> RulesOf(IEnumerable<ManagementReport> managements)
        {
            return managements.SelectMany(management => management.Rulebases).SelectMany(rulebase => rulebase.Rules);
        }

        /// <summary>
        /// All rule changes of the given managements.
        /// </summary>
        public static IEnumerable<RuleChange> RuleChangesOf(IEnumerable<ManagementReport> managements)
        {
            return managements.SelectMany(management => management.RuleChanges ?? kNoRuleChanges);
        }

        /// <summary>
        /// True if the source and destination labels are shown below the objects of their cell.
        /// </summary>
        public bool ShowSideLabelsWithObjects => userConfig.RuleLabelDisplayMode == RuleLabelDisplayMode.LabelsWithObjects;

        /// <summary>
        /// True if the source and destination labels replace the objects built from them in their cell.
        /// </summary>
        public bool ReplaceLabelObjects => userConfig.RuleLabelDisplayMode == RuleLabelDisplayMode.LabelsReplaceObjects;

        /// <summary>
        /// True if the source and destination labels are shown in the cell of their side (with or instead of the label objects).
        /// </summary>
        public bool ShowSideLabelsInCell => ShowSideLabelsWithObjects || ReplaceLabelObjects;

        /// <summary>
        /// Returns the network locations of a rule side to show: all of them, or, if the labels replace the label objects,
        /// all but the groups built from the labels of the side.
        /// </summary>
        /// <param name="locations">The network locations of the side.</param>
        /// <param name="labels">The ORed AND-groups of labels of the side.</param>
        /// <returns>The network locations to show.</returns>
        public NetworkLocation[] DisplayedNetworkLocations(NetworkLocation[] locations, List<Dictionary<string, List<string>>>? labels)
        {
            if (!ReplaceLabelObjects || labels is not { Count: > 0 })
            {
                return locations;
            }
            HashSet<string> labelObjectNames = RuleLabelFormatter.LabelObjectNames(labels);
            return [.. locations.Where(location => !IsLabelObject(location.Object, labelObjectNames))];
        }

        private static bool IsLabelObject(NetworkObject networkObject, HashSet<string> labelObjectNames)
        {
            return networkObject.Type.Name == ObjectType.Group && labelObjectNames.Contains(networkObject.Name);
        }

        /// <summary>
        /// True if csv and json contain the source and destination labels (as own fields in every mode but objects only).
        /// </summary>
        public bool ShowSideLabelFields => userConfig.RuleLabelDisplayMode != RuleLabelDisplayMode.ObjectsOnly;

        /// <summary>
        /// True if the labels of the rule as a whole get an own column.
        /// </summary>
        public bool ShowRuleLevelLabels => userConfig.ShowRuleLevelLabels && hasRuleLabels;

        /// <summary>
        /// Number of additional label columns of the html tables.
        /// </summary>
        public int LabelColumnCount => (ShowSourceLabelColumn ? 1 : 0) + (ShowDestinationLabelColumn ? 1 : 0) + (ShowRuleLevelLabels ? 1 : 0);

        private readonly CustomFieldKeyCache changeIdKeyCache = new();

        /// <summary>
        /// Resolves the change identifier from the first configured matching rule custom field.
        /// </summary>
        /// <param name="rule">Rule containing the serialized custom fields.</param>
        /// <returns>The configured custom field value, an error description, or an empty string.</returns>
        public string DisplayChangeId(Rule rule)
        {
            string keysJson = userConfig.GlobalConfig?.CustomFieldChangeIdKey ?? GlobalConst.kDefaultChangeIdKeys;
            string? value = CustomFieldResolver.ExtractCustomFieldValue<string>(rule, changeIdKeyCache.GetKeys(keysJson),
                out string? errorMessage, CustomFieldKeyMatching.IgnoreCase);
            return value ?? errorMessage ?? "";
        }

        public static string DisplayHierarchicalNumber(Rule rule)
        {
            return rule.DisplayOrderNumberString;
        }

        public static string DisplayEnabled(Rule rule, OutputLocation location)
        {
            if (location == OutputLocation.export)
            {
                return $"<b>{(rule.Disabled ? "N" : "Y")}</b>";
            }
            else
            {
                return $"<div class=\"{(rule.Disabled ? Icons.Close : Icons.Check)}\"></div>";
            }
        }

        /// <summary>
        /// Calendar day of the rule's last change, or of its creation, in the display zone of the configuration.
        /// Without a configuration the day is taken in UTC.
        /// </summary>
        public static DateOnly? LastModifiedDay(Rule rule, UserConfig? config)
        {
            DateTime? lastModified = rule.LastModified ?? rule.Metadata?.Created;
            if (!lastModified.HasValue)
            {
                return null;
            }
            return config == null ? DateOnly.FromDateTime(FwoTime.Utc(lastModified.Value)) : config.DisplayDate(lastModified.Value);
        }

        /// <summary>
        /// Day of the rule's last change in the user's zone and date format, or as ISO date in UTC without a configuration.
        /// </summary>
        public static string DisplayLastModified(Rule rule, UserConfig? config)
        {
            DateOnly? day = LastModifiedDay(rule, config);
            if (!day.HasValue)
            {
                return "";
            }
            return config == null ? day.Value.ToString(kIsoDateFormat, CultureInfo.InvariantCulture) : config.FormatDate(day);
        }

        /// <summary>
        /// Day of the rule's last change in the zone and date format of this display's user.
        /// </summary>
        public string DisplayLastModified(Rule rule) => DisplayLastModified(rule, userConfig);

        public static string DisplayIsCompliant(Rule rule, OutputLocation location)
        {
            if (rule.Compliance != ComplianceViolationType.NotAssessable)
            {
                bool isCompliant = true;

                if (rule.Compliance != ComplianceViolationType.None)
                {
                    isCompliant = false;
                }

                if (location == OutputLocation.export)
                {
                    return $"<b>{(isCompliant ? "Y" : "N")}</b>";
                }
                else
                {
                    return $"<div class=\"oi {(isCompliant ? "oi-check" : "oi-x")}\"></div>";
                }
            }
            else
            {
                return "Not Evaluable";
            }
        }

        public static string DisplayViolationDetails(Rule rule)
        {
            string violationDetails = "<p>";
            bool notFirst = false;

            foreach (ComplianceViolation violation in rule.Violations)
            {
                if (notFirst)
                {
                    violationDetails += "<br>";
                }

                violationDetails += HtmlOutputEncoder.EncodeText(violation.Details);
                notFirst = true;
            }

            violationDetails += "</p>";

            return violationDetails;
        }

        public static string DisplayName(Rule rule)
        {
            return rule.Name ?? "";
        }

        public static string DisplayName(NetworkObject nto)
        {
            return nto.Name ?? "";
        }

        public static string DisplayName(NetworkService nts)
        {
            return nts.Name ?? "";
        }

        public static string DisplayName(NetworkUser ntu)
        {
            return ntu.Name ?? "";
        }

        public static string DisplaySourceZones(Rule rule)
        {
            if (rule.RuleFromZones.Length != 0)
            {
                string ruleZones = "";
                bool notFirst = false;

                foreach (ZoneWrapper zoneWrapper in rule.RuleFromZones)
                {
                    if (notFirst)
                    {
                        ruleZones += "<br>";
                    }

                    ruleZones += HtmlOutputEncoder.EncodeText(zoneWrapper.Content.Name);
                    notFirst = true;
                }
                return ruleZones;
            }
            else
            {
                return "";
            }
        }

        public static string DisplayDestinationZones(Rule rule)
        {
            if (rule.RuleToZones.Length != 0)
            {
                string ruleZones = "";
                bool notFirst = false;

                foreach (ZoneWrapper zoneWrapper in rule.RuleToZones)
                {
                    if (notFirst)
                    {
                        ruleZones += "<br>";
                    }

                    ruleZones += HtmlOutputEncoder.EncodeText(zoneWrapper.Content.Name);
                    notFirst = true;
                }
                return ruleZones;
            }
            else
            {
                return "";
            }
        }

        public static string DisplayAction(Rule rule)
        {
            return rule.Action;
        }

        public static string DisplayTrack(Rule rule)
        {
            return rule.Track;
        }

        public static string DisplayUid(Rule rule)
        {
            return rule.Uid ?? "";
        }
        public static string DisplayUid(NetworkObject nwo)
        {
            return nwo.Uid ?? "";
        }
        public static string DisplayUid(NetworkService nws)
        {
            return nws.Uid ?? "";
        }

        public static string DisplayComment(Rule rule)
        {
            return rule.Comment ?? "";
        }

        public static StringBuilder DisplayNetworkLocation(NetworkLocation userNetworkObject, ReportType reportType, string? userName = null, string? objName = null)
        {
            StringBuilder result = new();

            if (userNetworkObject.User != null && userNetworkObject.User.Id > 0)
            {
                result.Append($"{userName ?? userNetworkObject.User.Name}@");
            }

            if (!reportType.IsTechReport())
            {
                result.Append($"{objName ?? userNetworkObject.Object.Name}");
            }
            if (userNetworkObject.Object.Type.Name != ObjectType.Group)
            {
                bool showIpinBrackets = !reportType.IsTechReport();
                result.Append(NwObjDisplay.DisplayIp(
                    userNetworkObject.Object.IP,
                    userNetworkObject.Object.IpEnd,
                    userNetworkObject.Object.Type.Name,
                    showIpinBrackets));
            }
            return reportType == ReportType.VarianceAnalysis ? DisplayWithIcon(result, ObjCategory.nobj, userNetworkObject.Object.Type.Name) : result;
        }

        public static StringBuilder DisplayService(NetworkService service, ReportType reportType, string? serviceName = null)
        {
            StringBuilder result = DisplayBase.DisplayService(service, reportType.IsTechReport(), serviceName);
            return reportType == ReportType.VarianceAnalysis ? DisplayWithIcon(result, ObjCategory.nsrv, service.Type.Name) : result;
        }

        public static StringBuilder DisplayGateway(Device gateway, ReportType reportType, string? gatewayName = null)
        {
            return DisplayBase.DisplayGateway(gateway, reportType.IsTechReport(), gatewayName);
        }

        public static StringBuilder RemoveLastChars(StringBuilder s, int count)
        {
            return s.Remove(s.ToString().Length - count, count);
        }

        public static List<NetworkLocation> GetResolvedNetworkLocations(NetworkLocation[] locationArray)
        {
            HashSet<NetworkLocation> collectedUserNetworkObjects = [];
            foreach (NetworkLocation networkObject in locationArray)
            {
                if (networkObject.Object.Type.Name == ObjectType.Group)
                {
                    foreach (GroupFlat<NetworkObject> nwObject in networkObject.Object.ObjectGroupFlats)
                    {
                        if (nwObject.Object != null && nwObject.Object.Type.Name != ObjectType.Group || networkObject.Object.ObjectGroupFlats.Length == 1)    // leave out group level altogether, except for empty groups
                        {
                            collectedUserNetworkObjects.Add(new NetworkLocation(networkObject.User, nwObject.Object));
                        }
                    }
                }
                else
                {
                    collectedUserNetworkObjects.Add(networkObject);
                }
            }
            List<NetworkLocation> userNwObjectList = [.. collectedUserNetworkObjects];
            userNwObjectList.Sort();
            return userNwObjectList;
        }

        public static List<NetworkService> GetNetworkServices(ServiceWrapper[] serviceArray)
        {
            HashSet<NetworkService> collectedServices = [];
            foreach (ServiceWrapper service in serviceArray)
            {
                foreach (GroupFlat<NetworkService> nwService in service.Content.ServiceGroupFlats)
                {
                    if (nwService.Object != null && nwService.Object.Type.Name != ObjectType.Group)
                    {
                        collectedServices.Add(nwService.Object);
                    }
                }

                if (service.Content.ServiceGroupFlats.Length == 0)
                {
                    collectedServices.Add(service.Content);
                }

            }
            List<NetworkService> serviceList = [.. collectedServices];
            serviceList.Sort(delegate (NetworkService x, NetworkService y) { return x.Name.CompareTo(y.Name); });
            return serviceList;
        }

        protected static void AnalyzeElements(string oldElement, string newElement, ref List<string> unchanged, ref List<string> deleted, ref List<string> added)
        {
            string[] separatingStrings = [","];
            string[] oldAr = oldElement.Split(separatingStrings, StringSplitOptions.RemoveEmptyEntries);
            string[] newAr = newElement.Split(separatingStrings, StringSplitOptions.RemoveEmptyEntries);

            foreach (var item in oldAr)
            {
                if (newAr.Contains(item))
                {
                    unchanged.Add(item);
                }
                else
                {
                    string deletedItem = item;
                    deleted.Add(deletedItem);
                }
            }
            foreach (var item in newAr)
            {
                if (!oldAr.Contains(item))
                {
                    string newItem = item;
                    added.Add(newItem);
                }
            }
        }

        /// <summary>
        /// Renders a network location as html. Names are encoded, unless the caller passes already rendered
        /// html for them, such as a link built by <see cref="ReportBase.ConstructLink"/>.
        /// </summary>
        /// <param name="networkLocation">The user and object to display.</param>
        /// <param name="reportType">Report type deciding which parts are shown.</param>
        /// <param name="userHtml">Rendered html for the user, or null to show the encoded user name.</param>
        /// <param name="objectHtml">Rendered html for the object, or null to show the encoded object name.</param>
        /// <returns>Html that is safe to place between tags.</returns>
        protected static string DisplayNetworkLocationHtml(NetworkLocation networkLocation, ReportType reportType, string? userHtml = null, string? objectHtml = null)
        {
            return DisplayNetworkLocation(networkLocation, reportType,
                userHtml ?? HtmlOutputEncoder.EncodeText(networkLocation.User?.Name),
                objectHtml ?? HtmlOutputEncoder.EncodeText(networkLocation.Object.Name)).ToString();
        }

        /// <summary>
        /// Renders a service as html. The name is encoded, unless the caller passes already rendered html for it.
        /// </summary>
        /// <param name="service">The service to display.</param>
        /// <param name="reportType">Report type deciding which parts are shown.</param>
        /// <param name="serviceNameHtml">Rendered html for the service name, or null to show the encoded name.</param>
        /// <returns>Html that is safe to place between tags.</returns>
        protected static string DisplayServiceHtml(NetworkService service, ReportType reportType, string? serviceNameHtml = null)
        {
            StringBuilder result = new();
            if (reportType.IsTechReport())
            {
                result.Append(HtmlOutputEncoder.EncodeText(DisplayBase.DisplayService(service, true).ToString()));
            }
            else
            {
                result.Append(serviceNameHtml ?? HtmlOutputEncoder.EncodeText(service.Name));
                result.Append(HtmlOutputEncoder.EncodeText(DisplayBase.DisplayServiceDetails(service)));
            }
            return (reportType == ReportType.VarianceAnalysis ? DisplayWithIcon(result, ObjCategory.nsrv, service.Type.Name) : result).ToString();
        }

        private static StringBuilder DisplayWithIcon(StringBuilder outputString, ObjCategory? objCategory, string? objType)
        {
            string symbol = ReportBase.GetIconClass(objCategory, objType);
            return new($"<span class=\"{symbol}\">{outputString}</span>");
        }
    }
}
