using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Encoders;
using FWO.Logging;
using FWO.Report;
using Microsoft.AspNetCore.Components;
using System.Data;
using System.Data.Common;

namespace FWO.Ui.Display
{
    public class RuleChangeDisplayHtml : RuleDisplayHtml
    {
        private const string kLineBreak = "<br>";
        private static readonly string[] kLineBreakSeparators = [kLineBreak];

        public RuleChangeDisplayHtml(UserConfig userConfig) : base(userConfig)
        { }

        public string DisplayChangeTime(RuleChange ruleChange)
        {
            return userConfig.FormatTime(ruleChange.ChangeImport.Time);
        }

        public string DisplayChangeTime(ObjectChange objectChange)
        {
            return userConfig.FormatTime(objectChange.ChangeImport.Time);
        }

        public string DisplayChangeTime(ServiceChange serviceChange)
        {
            return userConfig.FormatTime(serviceChange.ChangeImport.Time);
        }
        public string DisplayChangeTime(UserChange userChange)
        {
            return userConfig.FormatTime(userChange.ChangeImport.Time);
        }

        public string DisplayChangeAction(RuleChange ruleChange)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'I': return userConfig.GetText("rule_added");
                case 'D': return userConfig.GetText("rule_deleted");
                case 'C': return userConfig.GetText("rule_modified");
                default: ThrowErrorUnknowChangeAction(ruleChange.ChangeAction); return "";
            }
        }

        public string DisplayChangeAction(ObjectChange objectChange)
        {
            switch (objectChange.ChangeAction)
            {
                case 'I': return userConfig.GetText("network_object_added");
                case 'D': return userConfig.GetText("network_object_deleted");
                case 'C': return userConfig.GetText("network_object_modified");
                default: ThrowErrorUnknowChangeAction(objectChange.ChangeAction); return "";
            }
        }

        public string DisplayChangeAction(ServiceChange serviceChange)
        {
            switch (serviceChange.ChangeAction)
            {
                case 'I': return userConfig.GetText("service_added");
                case 'D': return userConfig.GetText("service_deleted");
                case 'C': return userConfig.GetText("service_modified");
                default: ThrowErrorUnknowChangeAction(serviceChange.ChangeAction); return "";
            }
        }

        public string DisplayChangeAction(UserChange userChange)
        {
            switch (userChange.ChangeAction)
            {
                case 'I': return userConfig.GetText("user_added");
                case 'D': return userConfig.GetText("user_deleted");
                case 'C': return userConfig.GetText("user_modified");
                default: ThrowErrorUnknowChangeAction(userChange.ChangeAction); return "";
            }
        }

        public string DisplayName(RuleChange ruleChange)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return OutputHtmlDeleted(DisplayName(ruleChange.OldRuleOrEmpty()));
                case 'I': return OutputHtmlAdded(DisplayName(ruleChange.NewRuleOrEmpty()));
                case 'C': return DisplayDiff(DisplayName(ruleChange.OldRuleOrEmpty()), DisplayName(ruleChange.NewRuleOrEmpty()));
                default: ThrowErrorUnknowChangeAction(ruleChange.ChangeAction); return "";
            }
        }

        public string DisplayName(ObjectChange objectChange)
        {
            switch (objectChange.ChangeAction)
            {
                case 'D': return OutputHtmlDeleted(DisplayName(objectChange.OldObjectOrEmpty()));
                case 'I': return OutputHtmlAdded(DisplayName(objectChange.NewObjectOrEmpty()));
                case 'C': return DisplayDiff(DisplayName(objectChange.OldObjectOrEmpty()), DisplayName(objectChange.NewObjectOrEmpty()));
                default: ThrowErrorUnknowChangeAction(objectChange.ChangeAction); return "";
            }
        }

        public string DisplayName(ServiceChange serviceChange)
        {
            switch (serviceChange.ChangeAction)
            {
                case 'D': return OutputHtmlDeleted(DisplayName(serviceChange.OldServiceOrEmpty()));
                case 'I': return OutputHtmlAdded(DisplayName(serviceChange.NewServiceOrEmpty()));
                case 'C': return DisplayDiff(DisplayName(serviceChange.OldServiceOrEmpty()), DisplayName(serviceChange.NewServiceOrEmpty()));
                default: ThrowErrorUnknowChangeAction(serviceChange.ChangeAction); return "";
            }
        }

        public string DisplayName(UserChange userChange)
        {
            switch (userChange.ChangeAction)
            {
                case 'D': return OutputHtmlDeleted(DisplayName(userChange.OldUserOrEmpty()));
                case 'I': return OutputHtmlAdded(DisplayName(userChange.NewUserOrEmpty()));
                case 'C': return DisplayDiff(DisplayName(userChange.OldUserOrEmpty()), DisplayName(userChange.NewUserOrEmpty()));
                default: ThrowErrorUnknowChangeAction(userChange.ChangeAction); return "";
            }
        }

        /// <summary>
        /// Cell of the source labels column of a rule change, empty if the column is not shown.
        /// </summary>
        public string DisplaySourceLabelsCell(RuleChange ruleChange)
        {
            return ShowSourceLabelColumn ? $"<td>{DisplayLabelChange(ruleChange, DisplaySourceLabels)}</td>" : "";
        }

        /// <summary>
        /// Cell of the destination labels column of a rule change, empty if the column is not shown.
        /// </summary>
        public string DisplayDestinationLabelsCell(RuleChange ruleChange)
        {
            return ShowDestinationLabelColumn ? $"<td>{DisplayLabelChange(ruleChange, DisplayDestinationLabels)}</td>" : "";
        }

        /// <summary>
        /// Cell of the rule labels column of a rule change, empty if the column is not shown.
        /// </summary>
        public string DisplayRuleLabelsCell(RuleChange ruleChange)
        {
            return ShowRuleLevelLabels ? $"<td>{DisplayLabelChange(ruleChange, DisplayRuleLabels)}</td>" : "";
        }

        /// <summary>
        /// Encoded labels of the changed rule: the old ones if it was deleted, the new ones if it was inserted, else the difference.
        /// </summary>
        public string DisplayLabelChange(RuleChange ruleChange, Func<FWO.Data.Rule, string> displayLabels)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return OutputHtmlDeleted(displayLabels(ruleChange.OldRuleOrEmpty()));
                case 'I': return OutputHtmlAdded(displayLabels(ruleChange.NewRuleOrEmpty()));
                case 'C': return DisplayDiff(displayLabels(ruleChange.OldRuleOrEmpty()), displayLabels(ruleChange.NewRuleOrEmpty()));
                default: ThrowErrorUnknowChangeAction(ruleChange.ChangeAction); return "";
            }
        }

        public string DisplaySourceZone(RuleChange ruleChange)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return OutputHtmlDeleted(DisplaySourceZones(ruleChange.OldRuleOrEmpty()));
                case 'I': return OutputHtmlAdded(DisplaySourceZones(ruleChange.NewRuleOrEmpty()));
                case 'C': return DisplayDiff(DisplaySourceZones(ruleChange.OldRuleOrEmpty()), DisplaySourceZones(ruleChange.NewRuleOrEmpty()));
                default: ThrowErrorUnknowChangeAction(ruleChange.ChangeAction); return "";
            }
        }

        public string DisplaySource(RuleChange ruleChange, OutputLocation location, ReportType reportType)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return OutputHtmlDeleted(DisplaySource(ruleChange.OldRuleOrEmpty(), location, reportType, 0, GlobalConst.kStyleDeleted));
                case 'I': return OutputHtmlAdded(DisplaySource(ruleChange.NewRuleOrEmpty(), location, reportType, 0, GlobalConst.kStyleAdded));
                case 'C':
                    return DisplayArrayDiff(DisplaySource(ruleChange.OldRuleOrEmpty(), location, reportType),
                                                  DisplaySource(ruleChange.NewRuleOrEmpty(), location, reportType),
                                                  ruleChange.OldRuleOrEmpty().SourceNegated, ruleChange.NewRuleOrEmpty().SourceNegated);
                default: ThrowErrorUnknowChangeAction(ruleChange.ChangeAction); return "";
            }
        }

        public string DisplayDestinationZone(RuleChange ruleChange)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return OutputHtmlDeleted(DisplayDestinationZones(ruleChange.OldRuleOrEmpty()));
                case 'I': return OutputHtmlAdded(DisplayDestinationZones(ruleChange.NewRuleOrEmpty()));
                case 'C': return DisplayDiff(DisplayDestinationZones(ruleChange.OldRuleOrEmpty()), DisplayDestinationZones(ruleChange.NewRuleOrEmpty()));
                default: ThrowErrorUnknowChangeAction(ruleChange.ChangeAction); return "";
            }
        }

        public string DisplayDestination(RuleChange ruleChange, OutputLocation location, ReportType reportType)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return OutputHtmlDeleted(DisplayDestination(ruleChange.OldRuleOrEmpty(), location, reportType, 0, GlobalConst.kStyleDeleted));
                case 'I': return OutputHtmlAdded(DisplayDestination(ruleChange.NewRuleOrEmpty(), location, reportType, 0, GlobalConst.kStyleAdded));
                case 'C':
                    return DisplayArrayDiff(DisplayDestination(ruleChange.OldRuleOrEmpty(), location, reportType),
                                                  DisplayDestination(ruleChange.NewRuleOrEmpty(), location, reportType),
                                                  ruleChange.OldRuleOrEmpty().DestinationNegated, ruleChange.NewRuleOrEmpty().DestinationNegated);
                default: ThrowErrorUnknowChangeAction(ruleChange.ChangeAction); return "";
            }
        }

        public string DisplayServices(RuleChange ruleChange, OutputLocation location, ReportType reportType)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return OutputHtmlDeleted(DisplayServices(ruleChange.OldRuleOrEmpty(), location, reportType, 0, GlobalConst.kStyleDeleted));
                case 'I': return OutputHtmlAdded(DisplayServices(ruleChange.NewRuleOrEmpty(), location, reportType, 0, GlobalConst.kStyleAdded));
                case 'C':
                    return DisplayArrayDiff(DisplayServices(ruleChange.OldRuleOrEmpty(), location, reportType),
                                                  DisplayServices(ruleChange.NewRuleOrEmpty(), location, reportType),
                                                  ruleChange.OldRuleOrEmpty().ServiceNegated, ruleChange.NewRuleOrEmpty().ServiceNegated);
                default: ThrowErrorUnknowChangeAction(ruleChange.ChangeAction); return "";
            }
        }

        /// <summary>
        /// Displays the translated source of a NAT rule change.
        /// </summary>
        /// <param name="ruleChange">NAT rule change.</param>
        /// <param name="location">Output location defining how object links are built.</param>
        /// <param name="reportType">Report type the objects are linked for.</param>
        /// <returns>The translated source, for modified rules as difference between old and new version.</returns>
        public string DisplayTranslatedSource(RuleChange ruleChange, OutputLocation location, ReportType reportType)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return OutputHtmlDeleted(DisplayTranslatedSource(ruleChange.OldRuleOrEmpty(), location, 0, GlobalConst.kStyleDeleted, reportType));
                case 'I': return OutputHtmlAdded(DisplayTranslatedSource(ruleChange.NewRuleOrEmpty(), location, 0, GlobalConst.kStyleAdded, reportType));
                case 'C':
                    return DisplayArrayDiff(DisplayTranslatedSource(ruleChange.OldRuleOrEmpty(), location, 0, "", reportType),
                                                  DisplayTranslatedSource(ruleChange.NewRuleOrEmpty(), location, 0, "", reportType),
                                                  ruleChange.OldRuleOrEmpty().NatData.TranslatedSourceNegated, ruleChange.NewRuleOrEmpty().NatData.TranslatedSourceNegated);
                default: ThrowErrorUnknowChangeAction(ruleChange.ChangeAction); return "";
            }
        }

        /// <summary>
        /// Displays the translated destination of a NAT rule change.
        /// </summary>
        /// <param name="ruleChange">NAT rule change.</param>
        /// <param name="location">Output location defining how object links are built.</param>
        /// <param name="reportType">Report type the objects are linked for.</param>
        /// <returns>The translated destination, for modified rules as difference between old and new version.</returns>
        public string DisplayTranslatedDestination(RuleChange ruleChange, OutputLocation location, ReportType reportType)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return OutputHtmlDeleted(DisplayTranslatedDestination(ruleChange.OldRuleOrEmpty(), location, 0, GlobalConst.kStyleDeleted, reportType));
                case 'I': return OutputHtmlAdded(DisplayTranslatedDestination(ruleChange.NewRuleOrEmpty(), location, 0, GlobalConst.kStyleAdded, reportType));
                case 'C':
                    return DisplayArrayDiff(DisplayTranslatedDestination(ruleChange.OldRuleOrEmpty(), location, 0, "", reportType),
                                                  DisplayTranslatedDestination(ruleChange.NewRuleOrEmpty(), location, 0, "", reportType),
                                                  ruleChange.OldRuleOrEmpty().NatData.TranslatedDestinationNegated, ruleChange.NewRuleOrEmpty().NatData.TranslatedDestinationNegated);
                default: ThrowErrorUnknowChangeAction(ruleChange.ChangeAction); return "";
            }
        }

        /// <summary>
        /// Displays the translated services of a NAT rule change.
        /// </summary>
        /// <param name="ruleChange">NAT rule change.</param>
        /// <param name="location">Output location defining how service links are built.</param>
        /// <param name="reportType">Report type the services are linked for.</param>
        /// <returns>The translated services, for modified rules as difference between old and new version.</returns>
        public string DisplayTranslatedServices(RuleChange ruleChange, OutputLocation location, ReportType reportType)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return OutputHtmlDeleted(DisplayTranslatedService(ruleChange.OldRuleOrEmpty(), location, 0, GlobalConst.kStyleDeleted, reportType));
                case 'I': return OutputHtmlAdded(DisplayTranslatedService(ruleChange.NewRuleOrEmpty(), location, 0, GlobalConst.kStyleAdded, reportType));
                case 'C':
                    return DisplayArrayDiff(DisplayTranslatedService(ruleChange.OldRuleOrEmpty(), location, 0, "", reportType),
                                                  DisplayTranslatedService(ruleChange.NewRuleOrEmpty(), location, 0, "", reportType),
                                                  ruleChange.OldRuleOrEmpty().NatData.TranslatedServiceNegated, ruleChange.NewRuleOrEmpty().NatData.TranslatedServiceNegated);
                default: ThrowErrorUnknowChangeAction(ruleChange.ChangeAction); return "";
            }
        }

        public string DisplayAction(RuleChange ruleChange)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return OutputHtmlDeleted(DisplayAction(ruleChange.OldRuleOrEmpty()));
                case 'I': return OutputHtmlAdded(DisplayAction(ruleChange.NewRuleOrEmpty()));
                case 'C': return DisplayDiff(DisplayAction(ruleChange.OldRuleOrEmpty()), DisplayAction(ruleChange.NewRuleOrEmpty()));
                default: ThrowErrorUnknowChangeAction(ruleChange.ChangeAction); return "";
            }
        }

        public string DisplayTrack(RuleChange ruleChange)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return OutputHtmlDeleted(DisplayTrack(ruleChange.OldRuleOrEmpty()));
                case 'I': return OutputHtmlAdded(DisplayTrack(ruleChange.NewRuleOrEmpty()));
                case 'C': return DisplayDiff(DisplayTrack(ruleChange.OldRuleOrEmpty()), DisplayTrack(ruleChange.NewRuleOrEmpty()));
                default: ThrowErrorUnknowChangeAction(ruleChange.ChangeAction); return "";
            }
        }

        public string DisplayEnabled(RuleChange ruleChange, OutputLocation location)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return OutputHtmlDeleted(DisplayEnabled(ruleChange.OldRuleOrEmpty(), location));
                case 'I': return OutputHtmlAdded(DisplayEnabled(ruleChange.NewRuleOrEmpty(), location));
                case 'C': return DisplayDiff(DisplayEnabled(ruleChange.OldRuleOrEmpty(), location), DisplayEnabled(ruleChange.NewRuleOrEmpty(), location));
                default: ThrowErrorUnknowChangeAction(ruleChange.ChangeAction); return "";
            }
        }

        public string DisplayUid(RuleChange ruleChange)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return OutputHtmlDeleted(DisplayUid(ruleChange.OldRuleOrEmpty()));
                case 'I': return OutputHtmlAdded(DisplayUid(ruleChange.NewRuleOrEmpty()));
                case 'C': return DisplayDiff(DisplayUid(ruleChange.OldRuleOrEmpty()), DisplayUid(ruleChange.NewRuleOrEmpty()));
                default: ThrowErrorUnknowChangeAction(ruleChange.ChangeAction); return "";
            }
        }

        public string DisplayUid(ObjectChange objectChange)
        {
            switch (objectChange.ChangeAction)
            {
                case 'D': return OutputHtmlDeleted(HtmlOutputEncoder.EncodeText(objectChange.OldObjectOrEmpty().Uid));
                case 'I': return OutputHtmlAdded(HtmlOutputEncoder.EncodeText(objectChange.NewObjectOrEmpty().Uid));
                case 'C': return DisplayDiff(HtmlOutputEncoder.EncodeText(objectChange.OldObjectOrEmpty().Uid), HtmlOutputEncoder.EncodeText(objectChange.NewObjectOrEmpty().Uid));
                default: ThrowErrorUnknowChangeAction(objectChange.ChangeAction); return "";
            }
        }

        public string DisplayUid(ServiceChange serviceChange)
        {
            switch (serviceChange.ChangeAction)
            {
                case 'D': return OutputHtmlDeleted(HtmlOutputEncoder.EncodeText(serviceChange.OldServiceOrEmpty().Uid));
                case 'I': return OutputHtmlAdded(HtmlOutputEncoder.EncodeText(serviceChange.NewServiceOrEmpty().Uid));
                case 'C': return DisplayDiff(HtmlOutputEncoder.EncodeText(serviceChange.OldServiceOrEmpty().Uid), HtmlOutputEncoder.EncodeText(serviceChange.NewServiceOrEmpty().Uid));
                default: ThrowErrorUnknowChangeAction(serviceChange.ChangeAction); return "";
            }
        }

        public string DisplayEnforcingGateways(RuleChange ruleChange, OutputLocation location, ReportType reportType)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return OutputHtmlDeleted(DisplayEnforcingGateways(ruleChange.OldRuleOrEmpty(), location, reportType));
                case 'I': return OutputHtmlAdded(DisplayEnforcingGateways(ruleChange.NewRuleOrEmpty(), location, reportType));
                case 'C': return DisplayDiff(DisplayEnforcingGateways(ruleChange.OldRuleOrEmpty(), location, reportType), DisplayEnforcingGateways(ruleChange.NewRuleOrEmpty(), location, reportType));
                default: ThrowErrorUnknowChangeAction(ruleChange.ChangeAction); return "";
            }
        }

        public string DisplayComment(RuleChange ruleChange)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return OutputHtmlDeleted(DisplayComment(ruleChange.OldRuleOrEmpty()));
                case 'I': return OutputHtmlAdded(DisplayComment(ruleChange.NewRuleOrEmpty()));
                case 'C': return DisplayDiff(DisplayComment(ruleChange.OldRuleOrEmpty()), DisplayComment(ruleChange.NewRuleOrEmpty()));
                default: ThrowErrorUnknowChangeAction(ruleChange.ChangeAction); return "";
            }
        }

        public string DisplayComment(ObjectChange objectChange)
        {
            switch (objectChange.ChangeAction)
            {
                case 'D': return OutputHtmlDeleted(HtmlOutputEncoder.EncodeText(objectChange.OldObjectOrEmpty().Comment));
                case 'I': return OutputHtmlAdded(HtmlOutputEncoder.EncodeText(objectChange.NewObjectOrEmpty().Comment));
                case 'C': return DisplayDiff(HtmlOutputEncoder.EncodeText(objectChange.OldObjectOrEmpty().Comment), HtmlOutputEncoder.EncodeText(objectChange.NewObjectOrEmpty().Comment));
                default: ThrowErrorUnknowChangeAction(objectChange.ChangeAction); return "";
            }
        }

        public string DisplayComment(ServiceChange serviceChange)
        {
            switch (serviceChange.ChangeAction)
            {
                case 'D': return OutputHtmlDeleted(HtmlOutputEncoder.EncodeText(serviceChange.OldServiceOrEmpty().Comment));
                case 'I': return OutputHtmlAdded(HtmlOutputEncoder.EncodeText(serviceChange.NewServiceOrEmpty().Comment));
                case 'C': return DisplayDiff(HtmlOutputEncoder.EncodeText(serviceChange.OldServiceOrEmpty().Comment), HtmlOutputEncoder.EncodeText(serviceChange.NewServiceOrEmpty().Comment));
                default: ThrowErrorUnknowChangeAction(serviceChange.ChangeAction); return "";
            }
        }

        public string DisplayComment(UserChange userChange)
        {
            switch (userChange.ChangeAction)
            {
                case 'D': return OutputHtmlDeleted(HtmlOutputEncoder.EncodeText(userChange.OldUserOrEmpty().Comment));
                case 'I': return OutputHtmlAdded(HtmlOutputEncoder.EncodeText(userChange.NewUserOrEmpty().Comment));
                case 'C': return DisplayDiff(HtmlOutputEncoder.EncodeText(userChange.OldUserOrEmpty().Comment), HtmlOutputEncoder.EncodeText(userChange.NewUserOrEmpty().Comment));
                default: ThrowErrorUnknowChangeAction(userChange.ChangeAction); return "";
            }
        }

        public string DisplayStyle(RuleChange ruleChange)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return GlobalConst.kStyleDeleted;
                case 'I': return GlobalConst.kStyleAdded;
                case 'C': return "";
                default: ThrowErrorUnknowChangeAction(ruleChange.ChangeAction); return "";
            }
        }

        public string DisplayStyle(ObjectChange objectChange)
        {
            switch (objectChange.ChangeAction)
            {
                case 'D': return GlobalConst.kStyleDeleted;
                case 'I': return GlobalConst.kStyleAdded;
                case 'C': return "";
                default: ThrowErrorUnknowChangeAction(objectChange.ChangeAction); return "";
            }
        }

        public string DisplayStyle(ServiceChange serviceChange)
        {
            switch (serviceChange.ChangeAction)
            {
                case 'D': return GlobalConst.kStyleDeleted;
                case 'I': return GlobalConst.kStyleAdded;
                case 'C': return "";
                default: ThrowErrorUnknowChangeAction(serviceChange.ChangeAction); return "";
            }
        }

        public string DisplayStyle(UserChange userChange)
        {
            switch (userChange.ChangeAction)
            {
                case 'D': return GlobalConst.kStyleDeleted;
                case 'I': return GlobalConst.kStyleAdded;
                case 'C': return "";
                default: ThrowErrorUnknowChangeAction(userChange.ChangeAction); return "";
            }
        }

        public string DisplayObjectIP(ObjectChange objectChange)
        {
            switch (objectChange.ChangeAction)
            {
                case 'D': return OutputHtmlDeleted(NwObjDisplay.DisplayIp(objectChange.OldObjectOrEmpty().IP, objectChange.OldObjectOrEmpty().IpEnd, true));
                case 'I': return OutputHtmlAdded(NwObjDisplay.DisplayIp(objectChange.NewObjectOrEmpty().IP, objectChange.NewObjectOrEmpty().IpEnd, true));
                case 'C': return DisplayDiff(NwObjDisplay.DisplayIp(objectChange.OldObjectOrEmpty().IP, objectChange.OldObjectOrEmpty().IpEnd, true), NwObjDisplay.DisplayIp(objectChange.NewObjectOrEmpty().IP, objectChange.NewObjectOrEmpty().IpEnd, true));
                default: ThrowErrorUnknowChangeAction(objectChange.ChangeAction); return "";
            }
        }

        public string DisplayObjectType(ObjectChange objectChange)
        {
            switch (objectChange.ChangeAction)
            {
                case 'D': return OutputHtmlDeleted(HtmlOutputEncoder.EncodeText(objectChange.OldObjectOrEmpty().Type.Name));
                case 'I': return OutputHtmlAdded(HtmlOutputEncoder.EncodeText(objectChange.NewObjectOrEmpty().Type.Name));
                case 'C': return DisplayDiff(HtmlOutputEncoder.EncodeText(objectChange.OldObjectOrEmpty().Type.Name), HtmlOutputEncoder.EncodeText(objectChange.NewObjectOrEmpty().Type.Name));
                default: ThrowErrorUnknowChangeAction(objectChange.ChangeAction); return "";
            }
        }

        public string DisplayServiceType(ServiceChange serviceChange)
        {
            switch (serviceChange.ChangeAction)
            {
                case 'D': return OutputHtmlDeleted(HtmlOutputEncoder.EncodeText(serviceChange.OldServiceOrEmpty().Type.Name));
                case 'I': return OutputHtmlAdded(HtmlOutputEncoder.EncodeText(serviceChange.NewServiceOrEmpty().Type.Name));
                case 'C': return DisplayDiff(HtmlOutputEncoder.EncodeText(serviceChange.OldServiceOrEmpty().Type.Name), HtmlOutputEncoder.EncodeText(serviceChange.NewServiceOrEmpty().Type.Name));
                default: ThrowErrorUnknowChangeAction(serviceChange.ChangeAction); return "";
            }
        }

        public string DisplayObjectMemberNames(ObjectChange objectChange)
        {
            switch (objectChange.ChangeAction)
            {
                case 'D': return OutputHtmlDeleted(DisplayBase.MemberNamesWithoutHtml(objectChange.OldObjectOrEmpty().MemberNames));
                case 'I': return OutputHtmlAdded(DisplayBase.MemberNamesWithoutHtml(objectChange.NewObjectOrEmpty().MemberNames));
                case 'C': return DisplayDiff(DisplayBase.MemberNamesWithoutHtml(objectChange.OldObjectOrEmpty().MemberNames), DisplayBase.MemberNamesWithoutHtml(objectChange.NewObjectOrEmpty().MemberNames));
                default: ThrowErrorUnknowChangeAction(objectChange.ChangeAction); return "";
            }
        }

        public string DisplayServiceMemberNames(ServiceChange serviceChange)
        {
            switch (serviceChange.ChangeAction)
            {
                case 'D': return OutputHtmlDeleted(DisplayBase.MemberNamesWithoutHtml(serviceChange.OldServiceOrEmpty().MemberNames));
                case 'I': return OutputHtmlAdded(DisplayBase.MemberNamesWithoutHtml(serviceChange.NewServiceOrEmpty().MemberNames));
                case 'C': return DisplayDiff(DisplayBase.MemberNamesWithoutHtml(serviceChange.OldServiceOrEmpty().MemberNames), DisplayBase.MemberNamesWithoutHtml(serviceChange.NewServiceOrEmpty().MemberNames));
                default: ThrowErrorUnknowChangeAction(serviceChange.ChangeAction); return "";
            }
        }

        public string DisplayServiceProtocol(ServiceChange serviceChange)
        {
            switch (serviceChange.ChangeAction)
            {
                case 'D': return OutputHtmlDeleted(HtmlOutputEncoder.EncodeText(serviceChange.OldServiceOrEmpty().Protocol?.Name ?? ""));
                case 'I': return OutputHtmlAdded(HtmlOutputEncoder.EncodeText(serviceChange.NewServiceOrEmpty().Protocol?.Name ?? ""));
                case 'C': return DisplayDiff(HtmlOutputEncoder.EncodeText(serviceChange.OldServiceOrEmpty().Protocol?.Name ?? ""), HtmlOutputEncoder.EncodeText(serviceChange.NewServiceOrEmpty().Protocol?.Name ?? ""));
                default: ThrowErrorUnknowChangeAction(serviceChange.ChangeAction); return "";
            }
        }

        public string DisplayServicePort(ServiceChange serviceChange)
        {
            switch (serviceChange.ChangeAction)
            {
                case 'D': return OutputHtmlDeleted(DisplayBase.DisplayPort(serviceChange.OldServiceOrEmpty().DestinationPort, serviceChange.OldServiceOrEmpty().DestinationPortEnd, true));
                case 'I': return OutputHtmlAdded(DisplayBase.DisplayPort(serviceChange.NewServiceOrEmpty().DestinationPort, serviceChange.NewServiceOrEmpty().DestinationPortEnd, true));
                case 'C': return DisplayDiff(DisplayBase.DisplayPort(serviceChange.OldServiceOrEmpty().DestinationPort, serviceChange.OldServiceOrEmpty().DestinationPortEnd, true), (DisplayBase.DisplayPort(serviceChange.NewServiceOrEmpty().DestinationPort, serviceChange.NewServiceOrEmpty().DestinationPortEnd, true)));
                default: ThrowErrorUnknowChangeAction(serviceChange.ChangeAction); return "";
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
                return (oldElement.Length > 0 ? $"{userConfig.GetText("deleted")}: <p style=\"{GlobalConst.kStyleDeleted}\">{oldElement}<br></p>" : "")
                    + (newElement.Length > 0 ? $"{userConfig.GetText("added")}: <p style=\"{GlobalConst.kStyleAdded}\">{newElement}</p>" : "");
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

            string oldText = StripParagraphMarkup(oldElement);
            string newText = StripParagraphMarkup(newElement);
            List<string> unchanged = [];
            List<string> deleted = [];
            List<string> added = [];

            if (oldNegated != newNegated)
            {
                deleted.Add(SetStyle(oldText, GlobalConst.kStyleDeleted));
                added.Add(SetStyle(newText, GlobalConst.kStyleAdded));
            }
            else
            {
                AnalyzeStyledElements(oldText, newText, unchanged, deleted, added);
            }

            return RenderDiffGroups(unchanged, deleted, added);
        }

        /// <summary>
        /// Removes the paragraph markup and line breaks the comparison must ignore.
        /// </summary>
        /// <param name="element">Rendered element text.</param>
        /// <returns>The text without paragraph markup.</returns>
        private static string StripParagraphMarkup(string element)
        {
            return element.Replace("<p>", "").Replace("</p>", "").Replace("\r\n", "");
        }

        /// <summary>
        /// Sorts the line break separated elements into unchanged, deleted and added, styling the changed ones.
        /// </summary>
        /// <param name="oldElement">List before the change.</param>
        /// <param name="newElement">List after the change.</param>
        /// <param name="unchanged">Receives the elements present before and after the change.</param>
        /// <param name="deleted">Receives the styled elements only present before the change.</param>
        /// <param name="added">Receives the styled elements only present after the change.</param>
        private static void AnalyzeStyledElements(string oldElement, string newElement, List<string> unchanged, List<string> deleted, List<string> added)
        {
            string[] oldAr = oldElement.Split(kLineBreakSeparators, StringSplitOptions.RemoveEmptyEntries);
            string[] newAr = newElement.Split(kLineBreakSeparators, StringSplitOptions.RemoveEmptyEntries);

            foreach (string item in oldAr)
            {
                if (newAr.Contains(item))
                {
                    unchanged.Add(item);
                }
                else
                {
                    deleted.Add(SetStyle(item, GlobalConst.kStyleDeleted));
                }
            }
            foreach (string item in newAr)
            {
                if (!oldAr.Contains(item))
                {
                    added.Add(SetStyle(item, GlobalConst.kStyleAdded));
                }
            }
        }

        /// <summary>
        /// Renders the sorted diff groups as report html.
        /// </summary>
        /// <param name="unchanged">Elements present before and after the change.</param>
        /// <param name="deleted">Styled elements only present before the change.</param>
        /// <param name="added">Styled elements only present after the change.</param>
        /// <returns>The rendered difference.</returns>
        private string RenderDiffGroups(List<string> unchanged, List<string> deleted, List<string> added)
        {
            string unchangedHtml = unchanged.Count > 0 ? $"<p>{string.Join(kLineBreak, unchanged)}<br></p>" : "";
            string deletedHtml = deleted.Count > 0 ? $"{userConfig.GetText("deleted")}: <p style=\"{GlobalConst.kStyleDeleted}\">{string.Join(kLineBreak, deleted)}<br></p>" : "";
            string addedHtml = added.Count > 0 ? $"{userConfig.GetText("added")}: <p style=\"{GlobalConst.kStyleAdded}\">{string.Join(kLineBreak, added)}</p>" : "";
            return unchangedHtml + deletedHtml + addedHtml;
        }

        private static string OutputHtmlDeleted(string? input)
        {
            return input != null && input != "" ? $"<p style=\"{GlobalConst.kStyleDeleted}\">{input}</p>" : "";
        }

        private static string OutputHtmlAdded(string? input)
        {
            return input != null && input != "" ? $"<p style=\"{GlobalConst.kStyleAdded}\">{input}</p>" : "";
        }

        private static string SetStyle(string input, string style)
        {
            return input.Replace("style=\"\"", $"style=\"{style}\"");
        }

        private static void ThrowErrorUnknowChangeAction(char action)
        {
            Log.WriteError("Unknown Change Action", $"found an unexpected change action [{action}]");
        }
    }
}
