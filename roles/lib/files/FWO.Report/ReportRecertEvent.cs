using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data.Report;
using FWO.Logging;
using FWO.Report.Filter;
using FWO.Services.RuleTreeBuilder;
using System.Text;
using System.Text.Json;

namespace FWO.Report
{
    public class ReportRecertEvent(DynGraphqlQuery query, UserConfig userConfig, ReportType reportType, IRuleTreeBuilder? ruleTreeBuilder = null) : ReportRules(query, userConfig, reportType, ruleTreeBuilder)
    {
        public override string ExportToHtml()
        {
            StringBuilder report = new();
            int chapterNumber = 0;
            RecertificateOwner recertOwner = new(Query, userConfig, ReportType);
            recertOwner.AppendOwnerData(ref report, ReportData.OwnerData, chapterNumber, 1);
            report.AppendLine(Headline(userConfig.GetText("recertified_rules"), 3));
            ConstructHtmlReport(ref report, ReportData.ManagementData, chapterNumber, 1);
            return GenerateHtmlFrame(userConfig.GetText(ReportType.ToString()), Query.RawFilter, DateTime.UtcNow, report);
        }

        public static async Task<List<OwnerConnectionReport>> GetRecertification(long? reportId, ApiConnection apiConnection)
        {
            try
            {
                if (reportId != null)
                {
                    ReportFile reportFile = (await apiConnection.SendQueryAsync<List<ReportFile>>(ReportQueries.getGeneratedReport, new { report_id = reportId }))[0];
                    if (reportFile.Json != null)
                    {
                        return JsonSerializer.Deserialize<List<OwnerConnectionReport>>(reportFile.Json) ?? [];
                    }
                }
            }
            catch (Exception exception)
            {
                Log.WriteError("Report Recertification Event", "Fetch generated recertification failed", exception);
            }
            return [];
        }
    }
}
