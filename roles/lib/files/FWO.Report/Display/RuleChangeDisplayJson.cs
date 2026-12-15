using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Report;
using FWO.Report.Filter;
using Newtonsoft.Json;
using System.Globalization;
using System.Text;
using FWO.Data.Labelling;

namespace FWO.Ui.Display
{
    public class RuleChangeDisplayJson : RuleDisplayJson
    {
        private const string ChangeTimeFormat = "dd.MM.yyyy HH:mm:ss";
        private static readonly NetworkLocation[] kNoNetworkLocations = [];
        private static readonly ServiceWrapper[] kNoServices = [];

        public RuleChangeDisplayJson(UserConfig userConfig) : base(userConfig)
        { }

        public string DisplayChangeTime(RuleChange ruleChange)
        {
            return DisplayJsonString("change time", FormatChangeTime(ruleChange.ChangeImport.Time));
        }
        public string DisplayChangeTime(ObjectChange objectChange)
        {
            return DisplayJsonString("change time", FormatChangeTime(objectChange.ChangeImport.Time));
        }
        public string DisplayChangeTime(ServiceChange serviceChange)
        {
            return DisplayJsonString("change time", FormatChangeTime(serviceChange.ChangeImport.Time));
        }
        public string DisplayChangeTime(UserChange userChange)
        {
            return DisplayJsonString("change time", FormatChangeTime(userChange.ChangeImport.Time));
        }

        private static string FormatChangeTime(DateTime changeTime)
        {
            return changeTime.ToString(ChangeTimeFormat, CultureInfo.InvariantCulture);
        }

        public string DisplayChangeAction(RuleChange ruleChange)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'I': return DisplayJsonString("change action", userConfig.GetText("rule_added"));
                case 'D': return DisplayJsonString("change action", userConfig.GetText("rule_deleted"));
                case 'C': return DisplayJsonString("change action", userConfig.GetText("rule_modified"));
                default: return "";
            }
        }
        public string DisplayChangeAction(ObjectChange objectChange)
        {
            switch (objectChange.ChangeAction)
            {
                case 'I': return DisplayJsonString("change action", userConfig.GetText("network_object_added"));
                case 'D': return DisplayJsonString("change action", userConfig.GetText("network_object_deleted"));
                case 'C': return DisplayJsonString("change action", userConfig.GetText("network_object_modified"));
                default: return "";
            }
        }
        public string DisplayChangeAction(ServiceChange serviceChange)
        {
            switch (serviceChange.ChangeAction)
            {
                case 'I': return DisplayJsonString("change action", userConfig.GetText("service_added"));
                case 'D': return DisplayJsonString("change action", userConfig.GetText("service_deleted"));
                case 'C': return DisplayJsonString("change action", userConfig.GetText("service_modified"));
                default: return "";
            }
        }
        public string DisplayChangeAction(UserChange userChange)
        {
            switch (userChange.ChangeAction)
            {
                case 'I': return DisplayJsonString("change action", userConfig.GetText("user_added"));
                case 'D': return DisplayJsonString("change action", userConfig.GetText("user_deleted"));
                case 'C': return DisplayJsonString("change action", userConfig.GetText("user_modified"));
                default: return "";
            }
        }

        public string DisplayName(RuleChange ruleChange)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return DisplayName(ruleChange.OldRuleOrEmpty().Name);
                case 'I': return DisplayName(ruleChange.NewRuleOrEmpty().Name);
                case 'C': return DisplayName(DisplayDiff(ruleChange.OldRuleOrEmpty().Name, ruleChange.NewRuleOrEmpty().Name));
                default: return "";
            }
        }
        public string DisplayName(ObjectChange objectChange)
        {
            switch (objectChange.ChangeAction)
            {
                case 'D': return DisplayName(objectChange.OldObjectOrEmpty().Name);
                case 'I': return DisplayName(objectChange.NewObjectOrEmpty().Name);
                case 'C': return DisplayName(DisplayDiff(objectChange.OldObjectOrEmpty().Name, objectChange.NewObjectOrEmpty().Name));
                default: return "";
            }
        }
        public string DisplayName(ServiceChange serviceChange)
        {
            switch (serviceChange.ChangeAction)
            {
                case 'D': return DisplayName(serviceChange.OldServiceOrEmpty().Name);
                case 'I': return DisplayName(serviceChange.NewServiceOrEmpty().Name);
                case 'C': return DisplayName(DisplayDiff(serviceChange.OldServiceOrEmpty().Name, serviceChange.NewServiceOrEmpty().Name));
                default: return "";
            }
        }
        public string DisplayName(UserChange userChange)
        {
            switch (userChange.ChangeAction)
            {
                case 'D': return DisplayName(userChange.OldUserOrEmpty().Name);
                case 'I': return DisplayName(userChange.NewUserOrEmpty().Name);
                case 'C': return DisplayName(DisplayDiff(userChange.OldUserOrEmpty().Name, userChange.NewUserOrEmpty().Name));
                default: return "";
            }
        }

        public string DisplaySourceZones(RuleChange ruleChange)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return DisplayRuleSourceZones(ruleChange.OldRuleOrEmpty().RuleFromZones.Select(z => z.Content).ToArray());
                case 'I': return DisplayRuleSourceZones(ruleChange.NewRuleOrEmpty().RuleFromZones.Select(z => z.Content).ToArray());
                case 'C': return DisplayJsonArray("source zones", DisplayArrayDiff(ListFirewallZones(ruleChange.OldRuleOrEmpty().RuleFromZones.Select(z => z.Content).ToArray()), ListFirewallZones(ruleChange.NewRuleOrEmpty().RuleFromZones.Select(z => z.Content).ToArray())));
                default: return "";
            }
        }

        public string DisplaySourceNegated(RuleChange ruleChange)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return DisplaySourceNegated(ruleChange.OldRuleOrEmpty().SourceNegated);
                case 'I': return DisplaySourceNegated(ruleChange.NewRuleOrEmpty().SourceNegated);
                case 'C':
                    return ruleChange.OldRuleOrEmpty().SourceNegated == ruleChange.NewRuleOrEmpty().SourceNegated ?
                    DisplaySourceNegated(ruleChange.NewRuleOrEmpty().SourceNegated) :
                    DisplayJsonString("source negated", DisplayDiff(ruleChange.OldRuleOrEmpty().SourceNegated.ToString().ToLower(), ruleChange.NewRuleOrEmpty().SourceNegated.ToString().ToLower()));
                default: return "";
            }
        }

        /// <summary>
        /// Json field with the source labels of a rule change in their group structure, empty in mode objects only.
        /// </summary>
        public string DisplaySourceLabels(RuleChange ruleChange)
        {
            return ShowSourceLabelField ? DisplayLabelChange("source labels", ruleChange, rule => RuleLabelFormatter.SideLabelsToJson(rule.SourceLabels)) : "";
        }

        /// <summary>
        /// Json field with the destination labels of a rule change in their group structure, empty in mode objects only.
        /// </summary>
        public string DisplayDestinationLabels(RuleChange ruleChange)
        {
            return ShowDestinationLabelField ? DisplayLabelChange("destination labels", ruleChange, rule => RuleLabelFormatter.SideLabelsToJson(rule.DestinationLabels)) : "";
        }

        /// <summary>
        /// Json field with the rule labels of a rule change, empty if they are not shown.
        /// </summary>
        public string DisplayRuleLabels(RuleChange ruleChange)
        {
            return ShowRuleLevelLabels ? DisplayLabelChange("rule labels", ruleChange, rule => RuleLabelFormatter.RuleLabelsToJson(rule.RuleLabels)) : "";
        }

        /// <summary>
        /// The labels of the deleted or inserted rule, for a changed rule the new labels or, if they changed, the deleted and added labels.
        /// </summary>
        private static string DisplayLabelChange(string tag, RuleChange ruleChange, Func<Rule, string> labelsToJson)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return DisplayJsonPlain(tag, labelsToJson(ruleChange.OldRuleOrEmpty()));
                case 'I': return DisplayJsonPlain(tag, labelsToJson(ruleChange.NewRuleOrEmpty()));
                case 'C':
                    string oldLabels = labelsToJson(ruleChange.OldRuleOrEmpty());
                    string newLabels = labelsToJson(ruleChange.NewRuleOrEmpty());
                    return DisplayJsonPlain(tag, oldLabels == newLabels ? newLabels : $"{{\"deleted\": {oldLabels}, \"added\": {newLabels}}}");
                default: return "";
            }
        }

        public string DisplaySource(RuleChange ruleChange, ReportType reportType)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return DisplaySource(ruleChange.OldRuleOrEmpty(), reportType);
                case 'I': return DisplaySource(ruleChange.NewRuleOrEmpty(), reportType);
                case 'C':
                    return DisplayJsonArray("source", DisplayArrayDiff(ListNetworkLocations(ruleChange.OldRuleOrEmpty(), reportType, true),
                    ListNetworkLocations(ruleChange.NewRuleOrEmpty(), reportType, true)));
                default: return "";
            }
        }

        public string DisplayDestinationZones(RuleChange ruleChange)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return DisplayRuleDestinationZones(ruleChange.OldRuleOrEmpty().RuleToZones.Select(z => z.Content).ToArray());
                case 'I': return DisplayRuleDestinationZones(ruleChange.NewRuleOrEmpty().RuleToZones.Select(z => z.Content).ToArray());
                case 'C': return DisplayJsonArray("destination zones", DisplayArrayDiff(ListFirewallZones(ruleChange.OldRuleOrEmpty().RuleToZones.Select(z => z.Content).ToArray()), ListFirewallZones(ruleChange.NewRuleOrEmpty().RuleToZones.Select(z => z.Content).ToArray())));
                default: return "";
            }
        }

        public string DisplayDestinationNegated(RuleChange ruleChange)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return DisplayDestinationNegated(ruleChange.OldRuleOrEmpty().DestinationNegated);
                case 'I': return DisplayDestinationNegated(ruleChange.NewRuleOrEmpty().DestinationNegated);
                case 'C':
                    return ruleChange.OldRuleOrEmpty().DestinationNegated == ruleChange.NewRuleOrEmpty().DestinationNegated ?
                    DisplayDestinationNegated(ruleChange.NewRuleOrEmpty().DestinationNegated) :
                    DisplayJsonString("destination negated", DisplayDiff(ruleChange.OldRuleOrEmpty().DestinationNegated.ToString().ToLower(), ruleChange.NewRuleOrEmpty().DestinationNegated.ToString().ToLower()));
                default: return "";
            }
        }

        public string DisplayDestination(RuleChange ruleChange, ReportType reportType)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return DisplayDestination(ruleChange.OldRuleOrEmpty(), reportType);
                case 'I': return DisplayDestination(ruleChange.NewRuleOrEmpty(), reportType);
                case 'C':
                    return DisplayJsonArray("destination", DisplayArrayDiff(ListNetworkLocations(ruleChange.OldRuleOrEmpty(), reportType, false),
                    ListNetworkLocations(ruleChange.NewRuleOrEmpty(), reportType, false)));
                default: return "";
            }
        }

        public string DisplayServiceNegated(RuleChange ruleChange)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return DisplayServiceNegated(ruleChange.OldRuleOrEmpty().ServiceNegated);
                case 'I': return DisplayServiceNegated(ruleChange.NewRuleOrEmpty().ServiceNegated);
                case 'C':
                    return ruleChange.OldRuleOrEmpty().ServiceNegated == ruleChange.NewRuleOrEmpty().ServiceNegated ?
                    DisplayServiceNegated(ruleChange.NewRuleOrEmpty().ServiceNegated) :
                    DisplayJsonString("service negated", DisplayDiff(ruleChange.OldRuleOrEmpty().ServiceNegated.ToString().ToLower(), ruleChange.NewRuleOrEmpty().ServiceNegated.ToString().ToLower()));
                default: return "";
            }
        }

        public string DisplayServices(RuleChange ruleChange, ReportType reportType)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return DisplayServices(ruleChange.OldRuleOrEmpty(), reportType);
                case 'I': return DisplayServices(ruleChange.NewRuleOrEmpty(), reportType);
                case 'C':
                    return DisplayJsonArray("service", DisplayArrayDiff(ListServices(ruleChange.OldRuleOrEmpty(), reportType),
                    ListServices(ruleChange.NewRuleOrEmpty(), reportType)));
                default: return "";
            }
        }

        /// <summary>
        /// Displays the translated source of a NAT rule change.
        /// </summary>
        /// <param name="ruleChange">Displayed NAT rule change.</param>
        /// <param name="reportType">Report type defining the level of resolution.</param>
        /// <returns>JSON property with the translated source, the difference for changed rules.</returns>
        public string DisplayTranslatedSource(RuleChange ruleChange, ReportType reportType)
        {
            return DisplayTranslatedElements(ruleChange, "translated source", rule => ListNetworkLocations(rule.NatData?.TranslatedFroms ?? kNoNetworkLocations, reportType));
        }

        /// <summary>
        /// Displays the translated destination of a NAT rule change.
        /// </summary>
        /// <param name="ruleChange">Displayed NAT rule change.</param>
        /// <param name="reportType">Report type defining the level of resolution.</param>
        /// <returns>JSON property with the translated destination, the difference for changed rules.</returns>
        public string DisplayTranslatedDestination(RuleChange ruleChange, ReportType reportType)
        {
            return DisplayTranslatedElements(ruleChange, "translated destination", rule => ListNetworkLocations(rule.NatData?.TranslatedTos ?? kNoNetworkLocations, reportType));
        }

        /// <summary>
        /// Displays the translated services of a NAT rule change.
        /// </summary>
        /// <param name="ruleChange">Displayed NAT rule change.</param>
        /// <param name="reportType">Report type defining the level of resolution.</param>
        /// <returns>JSON property with the translated services, the difference for changed rules.</returns>
        public string DisplayTranslatedServices(RuleChange ruleChange, ReportType reportType)
        {
            return DisplayTranslatedElements(ruleChange, "translated service", rule => ListServices(rule.NatData?.TranslatedServices ?? kNoServices, reportType));
        }

        private string DisplayTranslatedElements(RuleChange ruleChange, string tag, Func<Rule, string> listElements)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return DisplayJsonArray(tag, listElements(ruleChange.OldRuleOrEmpty()));
                case 'I': return DisplayJsonArray(tag, listElements(ruleChange.NewRuleOrEmpty()));
                case 'C': return DisplayJsonArray(tag, DisplayArrayDiff(listElements(ruleChange.OldRuleOrEmpty()), listElements(ruleChange.NewRuleOrEmpty())));
                default: return "";
            }
        }

        public string DisplayAction(RuleChange ruleChange)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return DisplayAction(ruleChange.OldRuleOrEmpty().Action);
                case 'I': return DisplayAction(ruleChange.NewRuleOrEmpty().Action);
                case 'C': return DisplayAction(DisplayDiff(ruleChange.OldRuleOrEmpty().Action, ruleChange.NewRuleOrEmpty().Action));
                default: return "";
            }
        }

        public string DisplayTrack(RuleChange ruleChange)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return DisplayTrack(ruleChange.OldRuleOrEmpty().Track);
                case 'I': return DisplayTrack(ruleChange.NewRuleOrEmpty().Track);
                case 'C': return DisplayTrack(DisplayDiff(ruleChange.OldRuleOrEmpty().Track, ruleChange.NewRuleOrEmpty().Track));
                default: return "";
            }
        }

        public string DisplayEnabled(RuleChange ruleChange)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return DisplayEnabled(ruleChange.OldRuleOrEmpty().Disabled);
                case 'I': return DisplayEnabled(ruleChange.NewRuleOrEmpty().Disabled);
                case 'C':
                    return ruleChange.OldRuleOrEmpty().Disabled == ruleChange.NewRuleOrEmpty().Disabled ?
                    DisplayEnabled(ruleChange.NewRuleOrEmpty().Disabled) :
                    DisplayJsonString("disabled", DisplayDiff(ruleChange.OldRuleOrEmpty().Disabled.ToString().ToLower(), ruleChange.NewRuleOrEmpty().Disabled.ToString().ToLower()));
                default: return "";
            }
        }

        public string DisplayEnforcingGateways(RuleChange ruleChange)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return DisplayEnforcingGateways(ruleChange.OldRuleOrEmpty().EnforcingGateways);
                case 'I': return DisplayEnforcingGateways(ruleChange.NewRuleOrEmpty().EnforcingGateways);
                case 'C':
                    return DisplayJsonArray("EnforcingGateways", DisplayArrayDiff(ListEnforcingGateways(ruleChange.OldRuleOrEmpty().EnforcingGateways),
                    ListEnforcingGateways(ruleChange.NewRuleOrEmpty().EnforcingGateways)));
                default: return "";
            }
        }

        public string DisplayUid(RuleChange ruleChange)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return DisplayUid(ruleChange.OldRuleOrEmpty().Uid);
                case 'I': return DisplayUid(ruleChange.NewRuleOrEmpty().Uid);
                case 'C': return DisplayUid(DisplayDiff(ruleChange.OldRuleOrEmpty().Uid, ruleChange.NewRuleOrEmpty().Uid));
                default: return "";
            }
        }
        public string DisplayUid(ObjectChange objectChange)
        {
            switch (objectChange.ChangeAction)
            {
                case 'D': return DisplayUid(objectChange.OldObjectOrEmpty().Uid);
                case 'I': return DisplayUid(objectChange.NewObjectOrEmpty().Uid);
                case 'C': return DisplayUid(DisplayDiff(objectChange.OldObjectOrEmpty().Uid, objectChange.NewObjectOrEmpty().Uid));
                default: return "";
            }
        }
        public string DisplayUid(ServiceChange serviceChange)
        {
            switch (serviceChange.ChangeAction)
            {
                case 'D': return DisplayUid(serviceChange.OldServiceOrEmpty().Uid);
                case 'I': return DisplayUid(serviceChange.NewServiceOrEmpty().Uid);
                case 'C': return DisplayUid(DisplayDiff(serviceChange.OldServiceOrEmpty().Uid, serviceChange.NewServiceOrEmpty().Uid));
                default: return "";
            }
        }

        public string DisplayComment(RuleChange ruleChange)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return DisplayComment(ruleChange.OldRuleOrEmpty().Comment);
                case 'I': return DisplayComment(ruleChange.NewRuleOrEmpty().Comment);
                case 'C': return DisplayComment(DisplayDiff(ruleChange.OldRuleOrEmpty().Comment, ruleChange.NewRuleOrEmpty().Comment));
                default: return "";
            }
        }
        public string DisplayComment(ObjectChange objectChange)
        {
            switch (objectChange.ChangeAction)
            {
                case 'D': return DisplayComment(objectChange.OldObjectOrEmpty().Comment);
                case 'I': return DisplayComment(objectChange.NewObjectOrEmpty().Comment);
                case 'C': return DisplayComment(DisplayDiff(objectChange.OldObjectOrEmpty().Comment, objectChange.NewObjectOrEmpty().Comment));
                default: return "";
            }
        }
        public string DisplayComment(ServiceChange serviceChange)
        {
            switch (serviceChange.ChangeAction)
            {
                case 'D': return DisplayComment(serviceChange.OldServiceOrEmpty().Comment);
                case 'I': return DisplayComment(serviceChange.NewServiceOrEmpty().Comment);
                case 'C': return DisplayComment(DisplayDiff(serviceChange.OldServiceOrEmpty().Comment, serviceChange.NewServiceOrEmpty().Comment));
                default: return "";
            }
        }
        public string DisplayComment(UserChange userChange)
        {
            switch (userChange.ChangeAction)
            {
                case 'D': return DisplayComment(userChange.OldUserOrEmpty().Comment);
                case 'I': return DisplayComment(userChange.NewUserOrEmpty().Comment);
                case 'C': return DisplayComment(DisplayDiff(userChange.OldUserOrEmpty().Comment, userChange.NewUserOrEmpty().Comment));
                default: return "";
            }
        }

        public string DisplayObjectType(ObjectChange objectChange)
        {
            switch (objectChange.ChangeAction)
            {
                case 'D': return DisplayObjectType(objectChange.OldObjectOrEmpty().Type.Name);
                case 'I': return DisplayObjectType(objectChange.NewObjectOrEmpty().Type.Name);
                case 'C': return DisplayObjectType(DisplayDiff(objectChange.OldObjectOrEmpty().Type.Name, objectChange.NewObjectOrEmpty().Type.Name));
                default: return "";
            }
        }
        public string DisplayObjectType(ServiceChange serviceChange)
        {
            switch (serviceChange.ChangeAction)
            {
                case 'D': return DisplayObjectType(serviceChange.OldServiceOrEmpty().Type.Name);
                case 'I': return DisplayObjectType(serviceChange.NewServiceOrEmpty().Type.Name);
                case 'C': return DisplayObjectType(DisplayDiff(serviceChange.OldServiceOrEmpty().Type.Name, serviceChange.NewServiceOrEmpty().Type.Name));
                default: return "";
            }
        }

        public string DisplayObjectIP(ObjectChange objectChange)
        {
            switch (objectChange.ChangeAction)
            {
                case 'D': return DisplayObjectIP(NwObjDisplay.DisplayIp(objectChange.OldObjectOrEmpty().IP, objectChange.OldObjectOrEmpty().IpEnd, true));
                case 'I': return DisplayObjectIP(NwObjDisplay.DisplayIp(objectChange.NewObjectOrEmpty().IP, objectChange.NewObjectOrEmpty().IpEnd, true));
                case 'C': return DisplayObjectIP(DisplayDiff(NwObjDisplay.DisplayIp(objectChange.OldObjectOrEmpty().IP, objectChange.OldObjectOrEmpty().IpEnd, true), NwObjDisplay.DisplayIp(objectChange.NewObjectOrEmpty().IP, objectChange.NewObjectOrEmpty().IpEnd, true)));
                default: return "";
            }
        }

        public string DisplayServiceProtocol(ServiceChange serviceChange)
        {
            switch (serviceChange.ChangeAction)
            {
                case 'D': return DisplayServiceProtocol(serviceChange.OldServiceOrEmpty().Protocol?.Name ?? "");
                case 'I': return DisplayServiceProtocol(serviceChange.NewServiceOrEmpty().Protocol?.Name ?? "");
                case 'C': return DisplayServiceProtocol(DisplayDiff(serviceChange.OldServiceOrEmpty().Protocol?.Name ?? "", serviceChange.NewServiceOrEmpty().Protocol?.Name ?? ""));
                default: return "";
            }
        }
        public string DisplayServicePort(ServiceChange serviceChange)
        {
            switch (serviceChange.ChangeAction)
            {
                case 'D': return DisplayServicePort(DisplayBase.DisplayPort(serviceChange.OldServiceOrEmpty().DestinationPort, serviceChange.OldServiceOrEmpty().DestinationPortEnd, true));
                case 'I': return DisplayServicePort(DisplayBase.DisplayPort(serviceChange.NewServiceOrEmpty().DestinationPort, serviceChange.NewServiceOrEmpty().DestinationPortEnd, true));
                case 'C': return DisplayServicePort(DisplayDiff(DisplayBase.DisplayPort(serviceChange.OldServiceOrEmpty().DestinationPort, serviceChange.OldServiceOrEmpty().DestinationPortEnd, true), DisplayBase.DisplayPort(serviceChange.NewServiceOrEmpty().DestinationPort, serviceChange.NewServiceOrEmpty().DestinationPortEnd, true)));
                default: return "";
            }
        }

        public string DisplayObjectMemberNames(ObjectChange objectChange)
        {
            switch (objectChange.ChangeAction)
            {
                case 'D': return DisplayobjectMemberNames(DisplayBase.MemberNamesAsJson(objectChange.OldObjectOrEmpty().MemberNames));
                case 'I': return DisplayobjectMemberNames(DisplayBase.MemberNamesAsJson(objectChange.NewObjectOrEmpty().MemberNames));
                case 'C': return DisplayobjectMemberNames(DisplayDiff(DisplayBase.MemberNamesAsJson(objectChange.OldObjectOrEmpty().MemberNames), DisplayBase.MemberNamesAsJson(objectChange.NewObjectOrEmpty().MemberNames)));
                default: return "";
            }
        }
        public string DisplayObjectMemberNames(ServiceChange serviceChange)
        {
            switch (serviceChange.ChangeAction)
            {
                case 'D': return DisplayobjectMemberNames(DisplayBase.MemberNamesAsJson(serviceChange.OldServiceOrEmpty().MemberNames));
                case 'I': return DisplayobjectMemberNames(DisplayBase.MemberNamesAsJson(serviceChange.NewServiceOrEmpty().MemberNames));
                case 'C': return DisplayobjectMemberNames(DisplayDiff(DisplayBase.MemberNamesAsJson(serviceChange.OldServiceOrEmpty().MemberNames), DisplayBase.MemberNamesAsJson(serviceChange.NewServiceOrEmpty().MemberNames)));
                default: return "";
            }
        }

        /// <summary>
        /// Renders the difference between two element texts.
        /// </summary>
        /// <param name="oldElement">Text before the change, may be null for columns that are nullable in the database.</param>
        /// <param name="newElement">Text after the change, may be null for columns that are nullable in the database.</param>
        /// <returns>The rendered difference.</returns>
        private string DisplayDiff(string? oldElement, string? newElement)
        {
            oldElement ??= "";
            newElement ??= "";
            if (oldElement == newElement)
            {
                return oldElement;
            }

            string separator = oldElement.Length > 0 && newElement.Length > 0 ? ", " : "";
            string deletedPart = oldElement.Length > 0 ? $"{userConfig.GetText("deleted")}: {oldElement}{separator}" : "";
            string addedPart = newElement.Length > 0 ? $"{userConfig.GetText("added")}: {newElement}" : "";
            return deletedPart + addedPart;
        }

        /// <summary>
        /// Renders the difference between two element lists.
        /// </summary>
        /// <param name="oldElement">List before the change, may be null for columns that are nullable in the database.</param>
        /// <param name="newElement">List after the change, may be null for columns that are nullable in the database.</param>
        /// <returns>The rendered difference.</returns>
        private string DisplayArrayDiff(string? oldElement, string? newElement)
        {
            oldElement ??= "";
            newElement ??= "";
            if (oldElement == newElement)
            {
                return oldElement;
            }
            else
            {
                List<string> unchanged = [];
                List<string> added = [];
                List<string> deleted = [];

                oldElement = oldElement.Replace("\"", "");
                newElement = newElement.Replace("\"", "");
                AnalyzeElements(oldElement, newElement, ref unchanged, ref deleted, ref added);

                return string.Join(",", Array.ConvertAll(unchanged.ToArray(), elem => JsonConvert.ToString(elem))) + (unchanged.Count > 0 && (deleted.Count > 0 || added.Count > 0) ? "," : "")
                    + (deleted.Count > 0 ? string.Join(",", Array.ConvertAll(deleted.ToArray(), elem => JsonConvert.ToString($"{userConfig.GetText("deleted")}: {elem}"))) : "") + (deleted.Count > 0 && added.Count > 0 ? "," : "")
                    + (added.Count > 0 ? string.Join(",", Array.ConvertAll(added.ToArray(), elem => JsonConvert.ToString($"{userConfig.GetText("added")}: {elem}"))) : "");
            }
        }
    }
}
