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
                case 'D': return OutputHtmlDeleted(DisplayName(ruleChange.OldRule));
                case 'I': return OutputHtmlAdded(DisplayName(ruleChange.NewRule));
                case 'C': return DisplayDiff(DisplayName(ruleChange.OldRule), DisplayName(ruleChange.NewRule));
                default: ThrowErrorUnknowChangeAction(ruleChange.ChangeAction); return "";
            }
        }

        public string DisplayName(ObjectChange objectChange)
        {
            switch (objectChange.ChangeAction)
            {
                case 'D': return OutputHtmlDeleted(DisplayName(objectChange.OldObject));
                case 'I': return OutputHtmlAdded(DisplayName(objectChange.NewObject));
                case 'C': return DisplayDiff(DisplayName(objectChange.OldObject), DisplayName(objectChange.NewObject));
                default: ThrowErrorUnknowChangeAction(objectChange.ChangeAction); return "";
            }
        }

        public string DisplayName(ServiceChange serviceChange)
        {
            switch (serviceChange.ChangeAction)
            {
                case 'D': return OutputHtmlDeleted(DisplayName(serviceChange.OldService));
                case 'I': return OutputHtmlAdded(DisplayName(serviceChange.NewService));
                case 'C': return DisplayDiff(DisplayName(serviceChange.OldService), DisplayName(serviceChange.NewService));
                default: ThrowErrorUnknowChangeAction(serviceChange.ChangeAction); return "";
            }
        }

        public string DisplayName(UserChange userChange)
        {
            switch (userChange.ChangeAction)
            {
                case 'D': return OutputHtmlDeleted(DisplayName(userChange.NewUser));
                case 'I': return OutputHtmlAdded(DisplayName(userChange.NewUser));
                case 'C': return DisplayDiff(DisplayName(userChange.OldUser), DisplayName(userChange.NewUser));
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
                case 'D': return OutputHtmlDeleted(displayLabels(ruleChange.OldRule));
                case 'I': return OutputHtmlAdded(displayLabels(ruleChange.NewRule));
                case 'C': return DisplayDiff(displayLabels(ruleChange.OldRule), displayLabels(ruleChange.NewRule));
                default: ThrowErrorUnknowChangeAction(ruleChange.ChangeAction); return "";
            }
        }

        public string DisplaySourceZone(RuleChange ruleChange)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return OutputHtmlDeleted(DisplaySourceZones(ruleChange.OldRule));
                case 'I': return OutputHtmlAdded(DisplaySourceZones(ruleChange.NewRule));
                case 'C': return DisplayDiff(DisplaySourceZones(ruleChange.OldRule), DisplaySourceZones(ruleChange.NewRule));
                default: ThrowErrorUnknowChangeAction(ruleChange.ChangeAction); return "";
            }
        }

        public string DisplaySource(RuleChange ruleChange, OutputLocation location, ReportType reportType)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return OutputHtmlDeleted(DisplaySource(ruleChange.OldRule, location, reportType, 0, GlobalConst.kStyleDeleted));
                case 'I': return OutputHtmlAdded(DisplaySource(ruleChange.NewRule, location, reportType, 0, GlobalConst.kStyleAdded));
                case 'C':
                    return DisplayArrayDiff(DisplaySource(ruleChange.OldRule, location, reportType),
                                                  DisplaySource(ruleChange.NewRule, location, reportType),
                                                  ruleChange.OldRule.SourceNegated, ruleChange.NewRule.SourceNegated);
                default: ThrowErrorUnknowChangeAction(ruleChange.ChangeAction); return "";
            }
        }

        public string DisplayDestinationZone(RuleChange ruleChange)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return OutputHtmlDeleted(DisplayDestinationZones(ruleChange.OldRule));
                case 'I': return OutputHtmlAdded(DisplayDestinationZones(ruleChange.NewRule));
                case 'C': return DisplayDiff(DisplayDestinationZones(ruleChange.OldRule), DisplayDestinationZones(ruleChange.NewRule));
                default: ThrowErrorUnknowChangeAction(ruleChange.ChangeAction); return "";
            }
        }

        public string DisplayDestination(RuleChange ruleChange, OutputLocation location, ReportType reportType)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return OutputHtmlDeleted(DisplayDestination(ruleChange.OldRule, location, reportType, 0, GlobalConst.kStyleDeleted));
                case 'I': return OutputHtmlAdded(DisplayDestination(ruleChange.NewRule, location, reportType, 0, GlobalConst.kStyleAdded));
                case 'C':
                    return DisplayArrayDiff(DisplayDestination(ruleChange.OldRule, location, reportType),
                                                  DisplayDestination(ruleChange.NewRule, location, reportType),
                                                  ruleChange.OldRule.DestinationNegated, ruleChange.NewRule.DestinationNegated);
                default: ThrowErrorUnknowChangeAction(ruleChange.ChangeAction); return "";
            }
        }

        public string DisplayServices(RuleChange ruleChange, OutputLocation location, ReportType reportType)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return OutputHtmlDeleted(DisplayServices(ruleChange.OldRule, location, reportType, 0, GlobalConst.kStyleDeleted));
                case 'I': return OutputHtmlAdded(DisplayServices(ruleChange.NewRule, location, reportType, 0, GlobalConst.kStyleAdded));
                case 'C':
                    return DisplayArrayDiff(DisplayServices(ruleChange.OldRule, location, reportType),
                                                  DisplayServices(ruleChange.NewRule, location, reportType),
                                                  ruleChange.OldRule.ServiceNegated, ruleChange.NewRule.ServiceNegated);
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
                case 'D': return OutputHtmlDeleted(DisplayTranslatedSource(ruleChange.OldRule, location, 0, GlobalConst.kStyleDeleted, reportType));
                case 'I': return OutputHtmlAdded(DisplayTranslatedSource(ruleChange.NewRule, location, 0, GlobalConst.kStyleAdded, reportType));
                case 'C':
                    return DisplayArrayDiff(DisplayTranslatedSource(ruleChange.OldRule, location, 0, "", reportType),
                                                  DisplayTranslatedSource(ruleChange.NewRule, location, 0, "", reportType),
                                                  ruleChange.OldRule.NatData.TranslatedSourceNegated, ruleChange.NewRule.NatData.TranslatedSourceNegated);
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
                case 'D': return OutputHtmlDeleted(DisplayTranslatedDestination(ruleChange.OldRule, location, 0, GlobalConst.kStyleDeleted, reportType));
                case 'I': return OutputHtmlAdded(DisplayTranslatedDestination(ruleChange.NewRule, location, 0, GlobalConst.kStyleAdded, reportType));
                case 'C':
                    return DisplayArrayDiff(DisplayTranslatedDestination(ruleChange.OldRule, location, 0, "", reportType),
                                                  DisplayTranslatedDestination(ruleChange.NewRule, location, 0, "", reportType),
                                                  ruleChange.OldRule.NatData.TranslatedDestinationNegated, ruleChange.NewRule.NatData.TranslatedDestinationNegated);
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
                case 'D': return OutputHtmlDeleted(DisplayTranslatedService(ruleChange.OldRule, location, 0, GlobalConst.kStyleDeleted, reportType));
                case 'I': return OutputHtmlAdded(DisplayTranslatedService(ruleChange.NewRule, location, 0, GlobalConst.kStyleAdded, reportType));
                case 'C':
                    return DisplayArrayDiff(DisplayTranslatedService(ruleChange.OldRule, location, 0, "", reportType),
                                                  DisplayTranslatedService(ruleChange.NewRule, location, 0, "", reportType),
                                                  ruleChange.OldRule.NatData.TranslatedServiceNegated, ruleChange.NewRule.NatData.TranslatedServiceNegated);
                default: ThrowErrorUnknowChangeAction(ruleChange.ChangeAction); return "";
            }
        }

        public string DisplayAction(RuleChange ruleChange)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return OutputHtmlDeleted(DisplayAction(ruleChange.OldRule));
                case 'I': return OutputHtmlAdded(DisplayAction(ruleChange.NewRule));
                case 'C': return DisplayDiff(DisplayAction(ruleChange.OldRule), DisplayAction(ruleChange.NewRule));
                default: ThrowErrorUnknowChangeAction(ruleChange.ChangeAction); return "";
            }
        }

        public string DisplayTrack(RuleChange ruleChange)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return OutputHtmlDeleted(DisplayTrack(ruleChange.OldRule));
                case 'I': return OutputHtmlAdded(DisplayTrack(ruleChange.NewRule));
                case 'C': return DisplayDiff(DisplayTrack(ruleChange.OldRule), DisplayTrack(ruleChange.NewRule));
                default: ThrowErrorUnknowChangeAction(ruleChange.ChangeAction); return "";
            }
        }

        public string DisplayEnabled(RuleChange ruleChange, OutputLocation location)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return OutputHtmlDeleted(DisplayEnabled(ruleChange.OldRule, location));
                case 'I': return OutputHtmlAdded(DisplayEnabled(ruleChange.NewRule, location));
                case 'C': return DisplayDiff(DisplayEnabled(ruleChange.OldRule, location), DisplayEnabled(ruleChange.NewRule, location));
                default: ThrowErrorUnknowChangeAction(ruleChange.ChangeAction); return "";
            }
        }

        public string DisplayUid(RuleChange ruleChange)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return OutputHtmlDeleted(DisplayUid(ruleChange.OldRule));
                case 'I': return OutputHtmlAdded(DisplayUid(ruleChange.NewRule));
                case 'C': return DisplayDiff(DisplayUid(ruleChange.OldRule), DisplayUid(ruleChange.NewRule));
                default: ThrowErrorUnknowChangeAction(ruleChange.ChangeAction); return "";
            }
        }

        public string DisplayUid(ObjectChange objectChange)
        {
            switch (objectChange.ChangeAction)
            {
                case 'D': return OutputHtmlDeleted(HtmlOutputEncoder.EncodeText(objectChange.OldObject.Uid));
                case 'I': return OutputHtmlAdded(HtmlOutputEncoder.EncodeText(objectChange.NewObject.Uid));
                case 'C': return DisplayDiff(HtmlOutputEncoder.EncodeText(objectChange.OldObject.Uid), HtmlOutputEncoder.EncodeText(objectChange.NewObject.Uid));
                default: ThrowErrorUnknowChangeAction(objectChange.ChangeAction); return "";
            }
        }

        public string DisplayUid(ServiceChange serviceChange)
        {
            switch (serviceChange.ChangeAction)
            {
                case 'D': return OutputHtmlDeleted(HtmlOutputEncoder.EncodeText(serviceChange.OldService.Uid));
                case 'I': return OutputHtmlAdded(HtmlOutputEncoder.EncodeText(serviceChange.NewService.Uid));
                case 'C': return DisplayDiff(HtmlOutputEncoder.EncodeText(serviceChange.OldService.Uid), HtmlOutputEncoder.EncodeText(serviceChange.NewService.Uid));
                default: ThrowErrorUnknowChangeAction(serviceChange.ChangeAction); return "";
            }
        }

        public string DisplayEnforcingGateways(RuleChange ruleChange, OutputLocation location, ReportType reportType)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return OutputHtmlDeleted(DisplayEnforcingGateways(ruleChange.OldRule, location, reportType));
                case 'I': return OutputHtmlAdded(DisplayEnforcingGateways(ruleChange.NewRule, location, reportType));
                case 'C': return DisplayDiff(DisplayEnforcingGateways(ruleChange.OldRule, location, reportType), DisplayEnforcingGateways(ruleChange.NewRule, location, reportType));
                default: ThrowErrorUnknowChangeAction(ruleChange.ChangeAction); return "";
            }
        }

        public string DisplayComment(RuleChange ruleChange)
        {
            switch (ruleChange.ChangeAction)
            {
                case 'D': return OutputHtmlDeleted(DisplayComment(ruleChange.OldRule));
                case 'I': return OutputHtmlAdded(DisplayComment(ruleChange.NewRule));
                case 'C': return DisplayDiff(DisplayComment(ruleChange.OldRule), DisplayComment(ruleChange.NewRule));
                default: ThrowErrorUnknowChangeAction(ruleChange.ChangeAction); return "";
            }
        }

        public string DisplayComment(ObjectChange objectChange)
        {
            switch (objectChange.ChangeAction)
            {
                case 'D': return OutputHtmlDeleted(HtmlOutputEncoder.EncodeText(objectChange.OldObject.Comment));
                case 'I': return OutputHtmlAdded(HtmlOutputEncoder.EncodeText(objectChange.NewObject.Comment));
                case 'C': return DisplayDiff(HtmlOutputEncoder.EncodeText(objectChange.OldObject.Comment), HtmlOutputEncoder.EncodeText(objectChange.NewObject.Comment));
                default: ThrowErrorUnknowChangeAction(objectChange.ChangeAction); return "";
            }
        }

        public string DisplayComment(ServiceChange serviceChange)
        {
            switch (serviceChange.ChangeAction)
            {
                case 'D': return OutputHtmlDeleted(HtmlOutputEncoder.EncodeText(serviceChange.OldService.Comment));
                case 'I': return OutputHtmlAdded(HtmlOutputEncoder.EncodeText(serviceChange.NewService.Comment));
                case 'C': return DisplayDiff(HtmlOutputEncoder.EncodeText(serviceChange.OldService.Comment), HtmlOutputEncoder.EncodeText(serviceChange.NewService.Comment));
                default: ThrowErrorUnknowChangeAction(serviceChange.ChangeAction); return "";
            }
        }

        public string DisplayComment(UserChange userChange)
        {
            switch (userChange.ChangeAction)
            {
                case 'D': return OutputHtmlDeleted(HtmlOutputEncoder.EncodeText(userChange.OldUser.Comment));
                case 'I': return OutputHtmlAdded(HtmlOutputEncoder.EncodeText(userChange.NewUser.Comment));
                case 'C': return DisplayDiff(HtmlOutputEncoder.EncodeText(userChange.OldUser.Comment), HtmlOutputEncoder.EncodeText(userChange.NewUser.Comment));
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
                case 'D': return OutputHtmlDeleted(NwObjDisplay.DisplayIp(objectChange.OldObject.IP, objectChange.OldObject.IpEnd, true));
                case 'I': return OutputHtmlAdded(NwObjDisplay.DisplayIp(objectChange.NewObject.IP, objectChange.NewObject.IpEnd, true));
                case 'C': return DisplayDiff(NwObjDisplay.DisplayIp(objectChange.OldObject.IP, objectChange.OldObject.IpEnd, true), NwObjDisplay.DisplayIp(objectChange.NewObject.IP, objectChange.NewObject.IpEnd, true));
                default: ThrowErrorUnknowChangeAction(objectChange.ChangeAction); return "";
            }
        }

        public string DisplayObjectType(ObjectChange objectChange)
        {
            switch (objectChange.ChangeAction)
            {
                case 'D': return OutputHtmlDeleted(HtmlOutputEncoder.EncodeText(objectChange.OldObject.Type.Name));
                case 'I': return OutputHtmlAdded(HtmlOutputEncoder.EncodeText(objectChange.NewObject.Type.Name));
                case 'C': return DisplayDiff(HtmlOutputEncoder.EncodeText(objectChange.OldObject.Type.Name), HtmlOutputEncoder.EncodeText(objectChange.NewObject.Type.Name));
                default: ThrowErrorUnknowChangeAction(objectChange.ChangeAction); return "";
            }
        }

        public string DisplayServiceType(ServiceChange serviceChange)
        {
            switch (serviceChange.ChangeAction)
            {
                case 'D': return OutputHtmlDeleted(HtmlOutputEncoder.EncodeText(serviceChange.OldService.Type.Name));
                case 'I': return OutputHtmlAdded(HtmlOutputEncoder.EncodeText(serviceChange.NewService.Type.Name));
                case 'C': return DisplayDiff(HtmlOutputEncoder.EncodeText(serviceChange.OldService.Type.Name), HtmlOutputEncoder.EncodeText(serviceChange.NewService.Type.Name));
                default: ThrowErrorUnknowChangeAction(serviceChange.ChangeAction); return "";
            }
        }

        public string DisplayObjectMemberNames(ObjectChange objectChange)
        {
            switch (objectChange.ChangeAction)
            {
                case 'D': return OutputHtmlDeleted(DisplayBase.MemberNamesWithoutHtml(objectChange.OldObject.MemberNames));
                case 'I': return OutputHtmlAdded(DisplayBase.MemberNamesWithoutHtml(objectChange.NewObject.MemberNames));
                case 'C': return DisplayDiff(DisplayBase.MemberNamesWithoutHtml(objectChange.OldObject.MemberNames), DisplayBase.MemberNamesWithoutHtml(objectChange.NewObject.MemberNames));
                default: ThrowErrorUnknowChangeAction(objectChange.ChangeAction); return "";
            }
        }

        public string DisplayServiceMemberNames(ServiceChange serviceChange)
        {
            switch (serviceChange.ChangeAction)
            {
                case 'D': return OutputHtmlDeleted(DisplayBase.MemberNamesWithoutHtml(serviceChange.OldService.MemberNames));
                case 'I': return OutputHtmlAdded(DisplayBase.MemberNamesWithoutHtml(serviceChange.NewService.MemberNames));
                case 'C': return DisplayDiff(DisplayBase.MemberNamesWithoutHtml(serviceChange.OldService.MemberNames), DisplayBase.MemberNamesWithoutHtml(serviceChange.NewService.MemberNames));
                default: ThrowErrorUnknowChangeAction(serviceChange.ChangeAction); return "";
            }
        }

        public string DisplayServiceProtocol(ServiceChange serviceChange)
        {
            switch (serviceChange.ChangeAction)
            {
                case 'D': return OutputHtmlDeleted(HtmlOutputEncoder.EncodeText(serviceChange.OldService.Protocol?.Name ?? ""));
                case 'I': return OutputHtmlAdded(HtmlOutputEncoder.EncodeText(serviceChange.NewService.Protocol?.Name ?? ""));
                case 'C': return DisplayDiff(HtmlOutputEncoder.EncodeText(serviceChange.OldService.Protocol?.Name ?? ""), HtmlOutputEncoder.EncodeText(serviceChange.NewService.Protocol?.Name ?? ""));
                default: ThrowErrorUnknowChangeAction(serviceChange.ChangeAction); return "";
            }
        }

        public string DisplayServicePort(ServiceChange serviceChange)
        {
            switch (serviceChange.ChangeAction)
            {
                case 'D': return OutputHtmlDeleted(DisplayBase.DisplayPort(serviceChange.OldService.DestinationPort, serviceChange.OldService.DestinationPortEnd, true));
                case 'I': return OutputHtmlAdded(DisplayBase.DisplayPort(serviceChange.NewService.DestinationPort, serviceChange.NewService.DestinationPortEnd, true));
                case 'C': return DisplayDiff(DisplayBase.DisplayPort(serviceChange.OldService.DestinationPort, serviceChange.OldService.DestinationPortEnd, true), (DisplayBase.DisplayPort(serviceChange.NewService.DestinationPort, serviceChange.NewService.DestinationPortEnd, true)));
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
