using FWO.Basics;
using FWO.Data;
using FWO.Data.Report;
using FWO.Data.Workflow;
using FWO.Report;
using FWO.Report.Data.ViewData;
using FWO.Report.Filter;
using NUnit.Framework;
using System.Text.Json;

namespace FWO.Test
{
    /// <summary>
    /// The JSON exports of the statistics, ticket and compliance reports serialize their report data indented.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class ReportJsonExportTest
    {
        [Test]
        public void StatisticsReport_ExportsGlobalStatisticsAndManagementsNotIgnored()
        {
            ReportStatistics report = new(new DynGraphqlQuery(""), new SimulatedUserConfig(), ReportType.Statistics);
            report.ReportData.ManagementData.Add(new ManagementReport { Name = "shown management" });
            report.ReportData.ManagementData.Add(new ManagementReport { Name = "ignored management", Ignore = true });

            string json = report.ExportToJson();

            List<string?> names = ReadArray(json).Select(management => management.GetProperty("name").GetString()).ToList();
            Assert.Multiple(() =>
            {
                Assert.That(json, Does.Contain(Environment.NewLine));
                Assert.That(names, Is.EqualTo(new List<string?> { "global statistics", "shown management" }));
            });
        }

        [Test]
        public void TicketReport_ExportsTheTickets()
        {
            ReportTickets report = new(new DynGraphqlQuery(""), new SimulatedUserConfig(), ReportType.TicketReport, new WorkflowFilter());
            report.ReportData.Tickets.Add(new WfTicket { Id = 17, Title = "ticket title" });

            string json = report.ExportToJson();

            Assert.Multiple(() =>
            {
                Assert.That(json, Does.Contain(Environment.NewLine));
                Assert.That(ReadArray(json).Single().GetProperty("id").GetInt64(), Is.EqualTo(17));
            });
        }

        [Test]
        public void ComplianceReport_ExportsTheRuleViewData()
        {
            ReportCompliance report = new(new DynGraphqlQuery(""), new SimulatedUserConfig(), ReportType.ComplianceReport);
            report.ReportData.RuleViewData = [new RuleViewData { Name = "compliance rule" }];

            string json = report.ExportToJson();

            Assert.Multiple(() =>
            {
                Assert.That(json, Does.Contain(Environment.NewLine));
                Assert.That(ReadArray(json), Has.Count.EqualTo(1));
                Assert.That(json, Does.Contain("compliance rule"));
            });
        }

        private static List<JsonElement> ReadArray(string json)
        {
            using JsonDocument document = JsonDocument.Parse(json);
            return [.. document.RootElement.EnumerateArray().Select(element => element.Clone())];
        }
    }
}
