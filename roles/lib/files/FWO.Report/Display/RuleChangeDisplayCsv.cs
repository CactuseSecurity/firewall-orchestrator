using FWO.Basics;
using FWO.Data;
using FWO.Config.Api;
using FWO.Report.Filter;
using FWO.Data.Labelling;

namespace FWO.Ui.Display
{
    public class RuleChangeDisplayCsv : RuleDisplayCsv
    {
        public RuleChangeDisplayCsv(UserConfig userConfig) : base(userConfig)
        { }

        public string DisplayChangeTime(RuleChange ruleChange)
        {
            return OutputCsv(FwoTime.Iso(ruleChange.ChangeImport.Time));
        }

        public string DisplayChangeTime(ObjectChange objectChange)
        {
            return OutputCsv(FwoTime.Iso(objectChange.ChangeImport.Time));
        }
        public string DisplayChangeTime(ServiceChange serviceChange)
        {
            return OutputCsv(FwoTime.Iso(serviceChange.ChangeImport.Time));
        }
        public string DisplayChangeTime(UserChange userChange)
        {
            return OutputCsv(FwoTime.Iso(userChange.ChangeImport.Time));
        }

        public string DisplayChangeAction(RuleChange ruleChange)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'I': return OutputCsv(userConfig.GetText("rule_added"));
                case 'D': return OutputCsv(userConfig.GetText("rule_deleted"));
                case 'C': return OutputCsv(userConfig.GetText("rule_modified"));
                default: return ",";
            }
        }
        public string DisplayChangeAction(ObjectChange objectChange)
        {
            switch (objectChange.ChangeAction)
            {
                case 'I': return OutputCsv(userConfig.GetText("network_object_added"));
                case 'D': return OutputCsv(userConfig.GetText("network_object_deleted"));
                case 'C': return OutputCsv(userConfig.GetText("network_object_modified"));
                default: return ",";
            }
        }

        public string DisplayChangeAction(ServiceChange serviceChange)
        {
            switch (serviceChange.ChangeAction)
            {
                case 'I': return OutputCsv(userConfig.GetText("service_added"));
                case 'D': return OutputCsv(userConfig.GetText("service_deleted"));
                case 'C': return OutputCsv(userConfig.GetText("service_modified"));
                default: return ",";
            }
        }

        public string DisplayChangeAction(UserChange userChange)
        {
            switch (userChange.ChangeAction)
            {
                case 'I': return OutputCsv(userConfig.GetText("user_added"));
                case 'D': return OutputCsv(userConfig.GetText("user_deleted"));
                case 'C': return OutputCsv(userConfig.GetText("user_modified"));
                default: return ",";
            }
        }

        public string DisplayName(RuleChange ruleChange)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return OutputCsv(DisplayName(ruleChange.OldRuleOrEmpty()));
                case 'I': return OutputCsv(DisplayName(ruleChange.NewRuleOrEmpty()));
                case 'C': return OutputCsv(DisplayDiff(DisplayName(ruleChange.OldRuleOrEmpty()), DisplayName(ruleChange.NewRuleOrEmpty())));
                default: return ",";
            }
        }

        public string DisplayName(ObjectChange objectChange)
        {
            switch (objectChange.ChangeAction)
            {
                case 'D': return OutputCsv(DisplayName(objectChange.OldObjectOrEmpty()));
                case 'I': return OutputCsv(DisplayName(objectChange.NewObjectOrEmpty()));
                case 'C': return OutputCsv(DisplayDiff(DisplayName(objectChange.OldObjectOrEmpty()), DisplayName(objectChange.NewObjectOrEmpty())));
                default: return ",";
            }
        }
        public string DisplayName(ServiceChange serviceChange)
        {
            switch (serviceChange.ChangeAction)
            {
                case 'D': return OutputCsv(DisplayName(serviceChange.OldServiceOrEmpty()));
                case 'I': return OutputCsv(DisplayName(serviceChange.NewServiceOrEmpty()));
                case 'C': return OutputCsv(DisplayDiff(DisplayName(serviceChange.OldServiceOrEmpty()), DisplayName(serviceChange.NewServiceOrEmpty())));
                default: return ",";
            }
        }
        public string DisplayName(UserChange userChange)
        {
            switch (userChange.ChangeAction)
            {
                case 'D': return OutputCsv(DisplayName(userChange.OldUserOrEmpty()));
                case 'I': return OutputCsv(DisplayName(userChange.NewUserOrEmpty()));
                case 'C': return OutputCsv(DisplayDiff(DisplayName(userChange.OldUserOrEmpty()), DisplayName(userChange.NewUserOrEmpty())));
                default: return ",";
            }
        }

        /// <summary>
        /// Csv field of the source labels of a rule change, empty if csv contains no side labels.
        /// </summary>
        public string DisplaySourceLabelsCsv(RuleChange ruleChange)
        {
            return ShowSourceLabelField ? OutputCsv(DisplayLabelChange(ruleChange, rule => FormatSideLabelsCsv(rule.SourceLabels))) : "";
        }

        /// <summary>
        /// Csv field of the destination labels of a rule change, empty if csv contains no side labels.
        /// </summary>
        public string DisplayDestinationLabelsCsv(RuleChange ruleChange)
        {
            return ShowDestinationLabelField ? OutputCsv(DisplayLabelChange(ruleChange, rule => FormatSideLabelsCsv(rule.DestinationLabels))) : "";
        }

        /// <summary>
        /// Csv field of the rule labels of a rule change, empty if they are not shown.
        /// </summary>
        public string DisplayRuleLabelsCsv(RuleChange ruleChange)
        {
            return ShowRuleLevelLabels ? OutputCsv(DisplayLabelChange(ruleChange, rule => RuleLabelFormatter.FormatRuleLabels(rule.RuleLabels))) : "";
        }

        private string DisplayLabelChange(RuleChange ruleChange, Func<Rule, string> displayLabels)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return displayLabels(ruleChange.OldRuleOrEmpty());
                case 'I': return displayLabels(ruleChange.NewRuleOrEmpty());
                case 'C': return DisplayDiff(displayLabels(ruleChange.OldRuleOrEmpty()), displayLabels(ruleChange.NewRuleOrEmpty()));
                default: return "";
            }
        }

        public string DisplaySourceZone(RuleChange ruleChange)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return OutputCsv(ListFirewallZones(ruleChange.OldRuleOrEmpty().RuleFromZones.Select(z => z.Content).ToArray()));
                case 'I': return OutputCsv(ListFirewallZones(ruleChange.NewRuleOrEmpty().RuleFromZones.Select(z => z.Content).ToArray()));
                case 'C': return OutputCsv(DisplayDiff(ListFirewallZones(ruleChange.OldRuleOrEmpty().RuleFromZones.Select(z => z.Content).ToArray()), ListFirewallZones(ruleChange.NewRuleOrEmpty().RuleFromZones.Select(z => z.Content).ToArray())));
                default: return ",";
            }
        }

        public string DisplaySource(RuleChange ruleChange, ReportType reportType)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return OutputCsv(DisplaySource(ruleChange.OldRuleOrEmpty(), reportType));
                case 'I': return OutputCsv(DisplaySource(ruleChange.NewRuleOrEmpty(), reportType));
                case 'C': return OutputCsv(DisplayArrayDiff(DisplaySource(ruleChange.OldRuleOrEmpty(), reportType), DisplaySource(ruleChange.NewRuleOrEmpty(), reportType), ruleChange.OldRuleOrEmpty().SourceNegated, ruleChange.NewRuleOrEmpty().SourceNegated));
                default: return ",";
            }
        }

        public string DisplayDestinationZone(RuleChange ruleChange)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return OutputCsv(ListFirewallZones(ruleChange.OldRuleOrEmpty().RuleToZones.Select(z => z.Content).ToArray()));
                case 'I': return OutputCsv(ListFirewallZones(ruleChange.NewRuleOrEmpty().RuleToZones.Select(z => z.Content).ToArray()));
                case 'C': return OutputCsv(DisplayDiff(ListFirewallZones(ruleChange.OldRuleOrEmpty().RuleToZones.Select(z => z.Content).ToArray()), ListFirewallZones(ruleChange.NewRuleOrEmpty().RuleToZones.Select(z => z.Content).ToArray())));
                default: return ",";
            }
        }

        public string DisplayDestination(RuleChange ruleChange, ReportType reportType)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return OutputCsv(DisplayDestination(ruleChange.OldRuleOrEmpty(), reportType));
                case 'I': return OutputCsv(DisplayDestination(ruleChange.NewRuleOrEmpty(), reportType));
                case 'C': return OutputCsv(DisplayArrayDiff(DisplayDestination(ruleChange.OldRuleOrEmpty(), reportType), DisplayDestination(ruleChange.NewRuleOrEmpty(), reportType), ruleChange.OldRuleOrEmpty().DestinationNegated, ruleChange.NewRuleOrEmpty().DestinationNegated));
                default: return ",";
            }
        }

        public string DisplayServices(RuleChange ruleChange, ReportType reportType)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return OutputCsv(DisplayServices(ruleChange.OldRuleOrEmpty(), reportType));
                case 'I': return OutputCsv(DisplayServices(ruleChange.NewRuleOrEmpty(), reportType));
                case 'C': return OutputCsv(DisplayArrayDiff(DisplayServices(ruleChange.OldRuleOrEmpty(), reportType), DisplayServices(ruleChange.NewRuleOrEmpty(), reportType), ruleChange.OldRuleOrEmpty().ServiceNegated, ruleChange.NewRuleOrEmpty().ServiceNegated));
                default: return ",";
            }
        }

        public string DisplayAction(RuleChange ruleChange)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return OutputCsv(DisplayAction(ruleChange.OldRuleOrEmpty()));
                case 'I': return OutputCsv(DisplayAction(ruleChange.NewRuleOrEmpty()));
                case 'C': return OutputCsv(DisplayDiff(DisplayAction(ruleChange.OldRuleOrEmpty()), DisplayAction(ruleChange.NewRuleOrEmpty())));
                default: return ",";
            }
        }

        public string DisplayTrack(RuleChange ruleChange)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return OutputCsv(DisplayTrack(ruleChange.OldRuleOrEmpty()));
                case 'I': return OutputCsv(DisplayTrack(ruleChange.NewRuleOrEmpty()));
                case 'C': return OutputCsv(DisplayDiff(DisplayTrack(ruleChange.OldRuleOrEmpty()), DisplayTrack(ruleChange.NewRuleOrEmpty())));
                default: return ",";
            }
        }

        public string DisplayEnabled(RuleChange ruleChange)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return OutputCsv(DisplayEnabled(ruleChange.OldRuleOrEmpty()));
                case 'I': return OutputCsv(DisplayEnabled(ruleChange.NewRuleOrEmpty()));
                case 'C': return OutputCsv(DisplayDiff(DisplayEnabled(ruleChange.OldRuleOrEmpty()), DisplayEnabled(ruleChange.NewRuleOrEmpty())));
                default: return ",";
            }
        }

        public string DisplayenforcingDevice(RuleChange ruleChange)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return OutputCsv(DisplayEnforcingGateways(ruleChange.OldRuleOrEmpty()));
                case 'I': return OutputCsv(DisplayEnforcingGateways(ruleChange.NewRuleOrEmpty()));
                case 'C': return OutputCsv(DisplayDiff(DisplayEnforcingGateways(ruleChange.OldRuleOrEmpty()), DisplayEnforcingGateways(ruleChange.NewRuleOrEmpty())));
                default: return ",";
            }
        }

        public string DisplayUid(RuleChange ruleChange)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return OutputCsv(DisplayUid(ruleChange.OldRuleOrEmpty()));
                case 'I': return OutputCsv(DisplayUid(ruleChange.NewRuleOrEmpty()));
                case 'C': return OutputCsv(DisplayDiff(DisplayUid(ruleChange.OldRuleOrEmpty()), DisplayUid(ruleChange.NewRuleOrEmpty())));
                default: return ",";
            }
        }
        public string DisplayUid(ObjectChange objectChange)
        {
            switch (objectChange.ChangeAction)
            {
                case 'D': return OutputCsv(DisplayUid(objectChange.OldObjectOrEmpty()));
                case 'I': return OutputCsv(DisplayUid(objectChange.NewObjectOrEmpty()));
                case 'C': return OutputCsv(DisplayDiff(DisplayUid(objectChange.OldObjectOrEmpty()), DisplayUid(objectChange.NewObjectOrEmpty())));
                default: return ",";
            }
        }
        public string DisplayUid(ServiceChange serviceChange)
        {
            switch (serviceChange.ChangeAction)
            {
                case 'D': return OutputCsv(DisplayUid(serviceChange.OldServiceOrEmpty()));
                case 'I': return OutputCsv(DisplayUid(serviceChange.NewServiceOrEmpty()));
                case 'C': return OutputCsv(DisplayDiff(DisplayUid(serviceChange.OldServiceOrEmpty()), DisplayUid(serviceChange.NewServiceOrEmpty())));
                default: return ",";
            }
        }

        public string DisplayComment(RuleChange ruleChange)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return OutputCsv(DisplayComment(ruleChange.OldRuleOrEmpty()));
                case 'I': return OutputCsv(DisplayComment(ruleChange.NewRuleOrEmpty()));
                case 'C': return OutputCsv(DisplayDiff(DisplayComment(ruleChange.OldRuleOrEmpty()), DisplayComment(ruleChange.NewRuleOrEmpty())));
                default: return "";
            }
        }

        public string DisplayComment(ObjectChange objectChange)
        {
            switch (objectChange.ChangeAction)
            {
                case 'D': return OutputCsv(DisplayComment(objectChange.OldObjectOrEmpty()));
                case 'I': return OutputCsv(DisplayComment(objectChange.NewObjectOrEmpty()));
                case 'C': return OutputCsv(DisplayDiff(DisplayComment(objectChange.OldObjectOrEmpty()), DisplayComment(objectChange.NewObjectOrEmpty())));
                default: return "";
            }
        }
        public string DisplayComment(ServiceChange serviceChange)
        {
            switch (serviceChange.ChangeAction)
            {
                case 'D': return OutputCsv(DisplayComment(serviceChange.OldServiceOrEmpty()));
                case 'I': return OutputCsv(DisplayComment(serviceChange.NewServiceOrEmpty()));
                case 'C': return OutputCsv(DisplayDiff(DisplayComment(serviceChange.OldServiceOrEmpty()), DisplayComment(serviceChange.NewServiceOrEmpty())));
                default: return "";
            }
        }

        public string DisplayComment(UserChange userChange)
        {
            switch (userChange.ChangeAction)
            {
                case 'D': return OutputCsv(DisplayComment(userChange.OldUserOrEmpty()));
                case 'I': return OutputCsv(DisplayComment(userChange.NewUserOrEmpty()));
                case 'C': return OutputCsv(DisplayDiff(DisplayComment(userChange.OldUserOrEmpty()), DisplayComment(userChange.NewUserOrEmpty())));
                default: return "";
            }
        }

        public string DisplayObjectType(ObjectChange objectChange)
        {
            switch (objectChange.ChangeAction)
            {
                case 'D': return OutputCsv(objectChange.OldObjectOrEmpty().Type.Name);
                case 'I': return OutputCsv(objectChange.NewObjectOrEmpty().Type.Name);
                case 'C': return OutputCsv(DisplayDiff(objectChange.OldObjectOrEmpty().Type.Name, objectChange.NewObjectOrEmpty().Type.Name));
                default: return "";
            }
        }

        public string DisplayObjectIp(ObjectChange objectChange)
        {
            switch (objectChange.ChangeAction)
            {
                case 'D': return OutputCsv(NwObjDisplay.DisplayIp(objectChange.OldObjectOrEmpty().IP, objectChange.OldObjectOrEmpty().IpEnd, true));
                case 'I': return OutputCsv(NwObjDisplay.DisplayIp(objectChange.NewObjectOrEmpty().IP, objectChange.NewObjectOrEmpty().IpEnd, true));
                case 'C': return OutputCsv(DisplayDiff(NwObjDisplay.DisplayIp(objectChange.OldObjectOrEmpty().IP, objectChange.OldObjectOrEmpty().IpEnd, true), NwObjDisplay.DisplayIp(objectChange.NewObjectOrEmpty().IP, objectChange.NewObjectOrEmpty().IpEnd, true)));
                default: return "";
            }
        }
        public string DisplayObjectMemberNames(ObjectChange objectChange)
        {
            switch (objectChange.ChangeAction)
            {
                case 'D': return OutputCsv(DisplayBase.MemberNamesAsCSV(objectChange.OldObjectOrEmpty().MemberNames));
                case 'I': return OutputCsv(DisplayBase.MemberNamesAsCSV(objectChange.NewObjectOrEmpty().MemberNames));
                case 'C': return OutputCsv(DisplayDiff(DisplayBase.MemberNamesAsCSV(objectChange.OldObjectOrEmpty().MemberNames), DisplayBase.MemberNamesAsCSV(objectChange.NewObjectOrEmpty().MemberNames)));
                default: return "";
            }
        }

        public string DisplayServiceMemberNames(ServiceChange serviceChange)
        {
            switch (serviceChange.ChangeAction)
            {
                case 'D': return OutputCsv(DisplayBase.MemberNamesAsCSV(serviceChange.OldServiceOrEmpty().MemberNames));
                case 'I': return OutputCsv(DisplayBase.MemberNamesAsCSV(serviceChange.NewServiceOrEmpty().MemberNames));
                case 'C': return OutputCsv(DisplayDiff(DisplayBase.MemberNamesAsCSV(serviceChange.OldServiceOrEmpty().MemberNames), DisplayBase.MemberNamesAsCSV(serviceChange.NewServiceOrEmpty().MemberNames)));
                default: return "";
            }
        }

        public string DisplayServiceType(ServiceChange serviceChange)
        {
            switch (serviceChange.ChangeAction)
            {
                case 'D': return OutputCsv(serviceChange.OldServiceOrEmpty().Type.Name);
                case 'I': return OutputCsv(serviceChange.NewServiceOrEmpty().Type.Name);
                case 'C': return OutputCsv(DisplayDiff(serviceChange.OldServiceOrEmpty().Type.Name, serviceChange.NewServiceOrEmpty().Type.Name));
                default: return "";
            }
        }

        public string DisplayServiceProtocol(ServiceChange serviceChange)
        {
            switch (serviceChange.ChangeAction)
            {
                case 'D': return OutputCsv(serviceChange.OldServiceOrEmpty().Protocol?.Name ?? "");
                case 'I': return OutputCsv(serviceChange.NewServiceOrEmpty().Protocol?.Name ?? "");
                case 'C': return OutputCsv(DisplayDiff(serviceChange.OldServiceOrEmpty().Protocol?.Name ?? "", serviceChange.NewServiceOrEmpty().Protocol?.Name ?? ""));
                default: return "";
            }
        }

        public string DisplayServicePort(ServiceChange serviceChange)
        {
            switch (serviceChange.ChangeAction)
            {
                case 'D': return OutputCsv(DisplayBase.DisplayPort(serviceChange.OldServiceOrEmpty().DestinationPort, serviceChange.OldServiceOrEmpty().DestinationPortEnd, true));
                case 'I': return OutputCsv(DisplayBase.DisplayPort(serviceChange.NewServiceOrEmpty().DestinationPort, serviceChange.NewServiceOrEmpty().DestinationPortEnd, true));
                case 'C': return OutputCsv(DisplayDiff(DisplayBase.DisplayPort(serviceChange.OldServiceOrEmpty().DestinationPort, serviceChange.OldServiceOrEmpty().DestinationPortEnd, true), (DisplayBase.DisplayPort(serviceChange.NewServiceOrEmpty().DestinationPort, serviceChange.NewServiceOrEmpty().DestinationPortEnd, true))));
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
            else
            {
                return (oldElement.Length > 0 ? $" {userConfig.GetText("deleted")}: {oldElement}" : "")
                    + (newElement.Length > 0 ? $" {userConfig.GetText("added")}: {newElement}" : "");
            }
        }

        /// <summary>
        /// Renders the difference between two element lists.
        /// </summary>
        /// <param name="oldElement">List before the change, may be null for columns that are nullable in the database.</param>
        /// <param name="newElement">List after the change, may be null for columns that are nullable in the database.</param>
        /// <param name="oldNegated">Negation state before the change.</param>
        /// <param name="newNegated">Negation state after the change.</param>
        /// <returns>The rendered difference.</returns>
        private string DisplayArrayDiff(string? oldElement, string? newElement, bool oldNegated, bool newNegated)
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
                if (oldNegated != newNegated)
                {
                    deleted.Add(oldElement);
                    added.Add(newElement);
                }
                else
                {
                    AnalyzeElements(oldElement, newElement, ref unchanged, ref deleted, ref added);
                }

                return string.Join(" ", unchanged)
                    + (deleted.Count > 0 ? $" {userConfig.GetText("deleted")}: {string.Join(",", deleted)}" : "")
                    + (added.Count > 0 ? $" {userConfig.GetText("added")}: {string.Join(",", added)}" : "");
            }
        }
    }
}
