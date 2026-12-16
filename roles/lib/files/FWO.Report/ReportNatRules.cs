using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Encoders;
using FWO.Report.Filter;
using FWO.Services.RuleTreeBuilder;
using FWO.Ui.Display;
using System.Text;

namespace FWO.Report
{
    public class ReportNatRules : ReportRules
    {
        public ReportNatRules(DynGraphqlQuery query, UserConfig userConfig, ReportType reportType, IRuleTreeBuilder? ruleTreeBuilder = null) : base(query, userConfig, reportType, ruleTreeBuilder) { }

        private static readonly string[] HeaderKeys =
        [
            "number", "name", "source_zone", "source", "destination_zone", "destination",
            "services", "trans_source", "trans_destination", "trans_services", "enabled", "uid", "comment"
        ];

        public override string ExportToHtml()
        {
            StringBuilder report = new();
            NatRuleDisplayHtml ruleDisplay = new(userConfig);
            ruleDisplay.SetLabelPresence(RuleDisplayBase.RulesOf(ReportData.ManagementData));
            int chapterNumber = 0;

            foreach (var managementReport in ReportData.ManagementData.Where(mgt => !mgt.Ignore && mgt.ContainsRules()))
            {
                chapterNumber++;
                report.AppendLine($"<h3 id=\"{Guid.NewGuid()}\">{HtmlOutputEncoder.EncodeText(managementReport.Name)}</h3>");
                report.AppendLine("<hr>");

                foreach (var device in managementReport.Devices)
                {
                    Rule[] deviceNatRules = UsedRuleTreeBuilder != null
                        ? GetAllRulesOfGateway(device, managementReport, UsedRuleTreeBuilder)
                        : [];
                    if (deviceNatRules.Length > 0)
                    {
                        AppendNatRuleHeadlineHtml(ref report, device.Name, ruleDisplay);

                        report.AppendLine(ExportSingleRulebaseToHtml(deviceNatRules, ruleDisplay, chapterNumber));

                        report.AppendLine("</table>");
                        report.AppendLine("<hr>");
                    }
                }
                // show all objects used in this management's rules
                AppendNetworkObjectsForManagementHtml(ref report, chapterNumber, managementReport);
                AppendNetworkServicesForManagementHtml(ref report, chapterNumber, managementReport);
                AppendUsersForManagementHtml(ref report, chapterNumber, managementReport);
            }

            return GenerateHtmlFrame(userConfig.GetText(ReportType.ToString()), Query.RawFilter, DateTime.UtcNow, report);
        }

        public string ExportSingleRulebaseToHtml(Rule[] rulebase, NatRuleDisplayHtml ruleDisplay, int chapterNumber)
        {
            StringBuilder report = new();
            foreach (var rule in rulebase)
            {
                AppendNatRuleForDeviceHtml(ref report, chapterNumber, rule, ruleDisplay);
            }
            return report.ToString();
        }

        private void AppendNatRuleHeadlineHtml(ref StringBuilder report, string? deviceName, RuleDisplayHtml labelDisplay)
        {
            report.AppendLine($"<h4 id=\"{Guid.NewGuid()}\">{HtmlOutputEncoder.EncodeText(deviceName)}</h4>");
            report.AppendLine("<table>");
            report.AppendLine("<tr>");
            foreach (string headerKey in HeaderKeys)
            {
                report.AppendLine($"<th>{userConfig.GetText(headerKey)}</th>{GetLabelsHeader(labelDisplay, headerKey)}");
            }
            report.AppendLine("</tr>");

        }

        private static string GetLabelsHeader(RuleDisplayHtml labelDisplay, string headerKey)
        {
            return headerKey switch
            {
                "name" => labelDisplay.DisplayRuleLabelsHeader(),
                "source" => labelDisplay.DisplaySourceLabelsHeader(),
                "destination" => labelDisplay.DisplayDestinationLabelsHeader(),
                _ => ""
            };
        }

        private void AppendNatRuleForDeviceHtml(ref StringBuilder report, int chapterNumber, Rule rule, NatRuleDisplayHtml ruleDisplay)
        {
            if (string.IsNullOrEmpty(rule.SectionHeader))
            {
                report.AppendLine("<tr>");
                report.AppendLine($"<td>{RuleDisplayBase.DisplayHierarchicalNumber(rule)}</td>");
                report.AppendLine($"<td>{RuleDisplayHtml.DisplayName(rule)}</td>{ruleDisplay.DisplayRuleLabelsCell(rule)}");
                report.AppendLine($"<td>{RuleDisplayBase.DisplaySourceZones(rule)}</td>");
                report.AppendLine($"<td>{ruleDisplay.DisplaySource(rule, OutputLocation.export, ReportType, chapterNumber)}</td>{ruleDisplay.DisplaySourceLabelsCell(rule)}");
                report.AppendLine($"<td>{RuleDisplayBase.DisplayDestinationZones(rule)}</td>");
                report.AppendLine($"<td>{ruleDisplay.DisplayDestination(rule, OutputLocation.export, ReportType, chapterNumber)}</td>{ruleDisplay.DisplayDestinationLabelsCell(rule)}");
                report.AppendLine($"<td>{ruleDisplay.DisplayServices(rule, OutputLocation.export, ReportType, chapterNumber)}</td>");
                report.AppendLine($"<td>{ruleDisplay.DisplayTranslatedSource(rule, OutputLocation.export, chapterNumber)}</td>");
                report.AppendLine($"<td>{ruleDisplay.DisplayTranslatedDestination(rule, OutputLocation.export, chapterNumber)}</td>");
                report.AppendLine($"<td>{ruleDisplay.DisplayTranslatedService(rule, OutputLocation.export, chapterNumber)}</td>");
                report.AppendLine($"<td>{NatRuleDisplayHtml.DisplayEnabled(rule, OutputLocation.export)}</td>");
                report.AppendLine($"<td>{RuleDisplayHtml.DisplayUid(rule)}</td>");
                report.AppendLine($"<td>{RuleDisplayHtml.DisplayComment(rule)}</td>");
                report.AppendLine("</tr>");
            }
            else
            {
                report.AppendLine("<tr>");
                report.AppendLine($"<td class=\"bg-gray\" colspan=\"{HeaderKeys.Length + ruleDisplay.LabelColumnCount}\">{HtmlOutputEncoder.EncodeText(rule.SectionHeader)}</td>");
                report.AppendLine("</tr>");
            }
        }
    }
}
