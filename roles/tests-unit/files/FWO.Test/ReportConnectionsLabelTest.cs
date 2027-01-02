using AngleSharp;
using AngleSharp.Dom;
using FWO.Api.Client;
using FWO.Basics;
using FWO.Data.Labelling;
using FWO.Data.Modelling;
using FWO.Data.Report;
using FWO.Report;
using FWO.Report.Filter;
using FWO.Services;
using FWO.Services.Modelling;
using FWO.Test.Mocks;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// The html export, which is also the source of the pdf, shows the labels of connection sides in every report that
    /// lists connections (#6170).
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class ReportConnectionsLabelTest
    {
        private const string kConnectionName = "web to application";
        private const string kSourceLabels = "App: APP-1 AND Role: Web";
        private const string kDestinationLabels = "(App: APP-1 AND Role: App) OR (App: APP-1 AND Role: DB)";
        private const string kLabelPayload = "<img src=x onerror=console.log(1)>\"'&amp;";

        private readonly SimulatedUserConfig userConfig = new();
        private readonly DynGraphqlQuery query = new("TestFilter");

        private static ConnectionLabel Label(int andGroup, string key, string value) =>
            new() { AndGroup = andGroup, Label = new() { Value = value, Key = new() { Name = key } } };

        private static ModellingConnection LabelledConnection() => new()
        {
            Id = 101,
            Name = kConnectionName,
            SourceLabels = [Label(0, "App", "APP-1"), Label(0, "Role", "Web")],
            DestinationLabels = [Label(0, "App", "APP-1"), Label(0, "Role", "App"), Label(1, "App", "APP-1"), Label(1, "Role", "DB")]
        };

        private static List<ModellingAppServerWrapper> AppServers(string name) =>
            [new() { Content = new() { Id = 11, Number = 1, Name = name, Ip = "10.0.0.1/32", IpEnd = "10.0.0.1/32" } }];

        private static OwnerConnectionReport OwnerReport(ModellingConnection connection) => new()
        {
            Owner = new() { Name = "Application One", ExtAppId = "APP-1" },
            Connections = [connection],
            RegularConnections = [connection]
        };

        private static (string Source, string Destination) Sides(IElement row)
        {
            List<string> cells = [.. row.QuerySelectorAll("td").Select(cell => cell.TextContent.Trim())];
            return (cells[^3], cells[^1]);
        }

        /// <summary>The source and destination cells of all rows of the connection, source, services and destination are the last columns.</summary>
        private static List<(string Source, string Destination)> ConnectionSides(string html)
        {
            using IDocument document = Parse(html);
            return [.. document.QuerySelectorAll("tr")
                .Where(row => row.QuerySelectorAll("td").Any(cell => cell.TextContent == kConnectionName))
                .Select(Sides)];
        }

        private static IDocument Parse(string html) =>
            BrowsingContext.New(Configuration.Default).OpenAsync(request => request.Content(html)).GetAwaiter().GetResult();

        private string ExportConnections(ModellingConnection connection) =>
            new ReportConnections(query, userConfig, ReportType.Connections) { ReportData = new() { OwnerData = [OwnerReport(connection)] } }.ExportToHtml();

        private string ExportVariances(OwnerConnectionReport ownerReport) =>
            new ReportVariances(query, userConfig, ReportType.VarianceAnalysis) { ReportData = new() { OwnerData = [ownerReport] } }.ExportToHtml();

        [Test]
        public void ConnectionReport_ShowsLabelsOfBothSides()
        {
            Assert.That(ConnectionSides(ExportConnections(LabelledConnection())),
                Is.EqualTo(new List<(string, string)> { (kSourceLabels, kDestinationLabels) }));
        }

        [TestCase(ReportType.RecertificationEvent)]
        [TestCase(ReportType.RecertEventReport)]
        public void RecertificationReports_ShowLabelsOfBothSides(ReportType reportType)
        {
            ReportBase report = ReportBase.ConstructReport(new() { ReportParams = new() { ReportType = (int)reportType } }, userConfig);
            report.ReportData = new() { OwnerData = [OwnerReport(LabelledConnection())], ManagementData = [] };

            Assert.That(ConnectionSides(report.ExportToHtml()), Is.EqualTo(new List<(string, string)> { (kSourceLabels, kDestinationLabels) }));
        }

        /// <summary>The recertification event report is built from the json that was stored with the recertification.</summary>
        [Test]
        public async Task RecertificationEventReport_ShowsLabelsOfStoredRecertification()
        {
            RecertificateOwner recertification = new(query, userConfig, ReportType.RecertificationEvent) { ReportData = new() { OwnerData = [OwnerReport(LabelledConnection())] } };
            StoredReportApiConnection apiConnection = new(recertification.ExportToJson());

            ReportRecertEvent eventReport = new(query, userConfig, ReportType.RecertEventReport)
            {
                ReportData = new() { OwnerData = await ReportRecertEvent.GetRecertification(1, apiConnection), ManagementData = [] }
            };

            Assert.That(ConnectionSides(eventReport.ExportToHtml()), Is.EqualTo(new List<(string, string)> { (kSourceLabels, kDestinationLabels) }));
        }

        /// <summary>The report takes over the side of a used interface before the export, as the report generator does.</summary>
        [Test]
        public async Task LabelsOfUsedInterface_AreShown()
        {
            ModellingConnection connection = new() { Id = 101, Name = kConnectionName, UsedInterfaceId = 9, DestinationAppServers = AppServers("destination server") };
            ModellingConnection usedInterface = new() { Id = 9, Name = "interface", IsInterface = true, SourceLabels = LabelledConnection().SourceLabels };
            ModellingHandlerBase handler = new(new InterfaceApiConnection(usedInterface), userConfig, new(), false, DefaultInit.DoNothing, true, false);

            await handler.ExtractUsedInterface(connection);

            Assert.That(ConnectionSides(ExportConnections(connection))[0].Source, Is.EqualTo(kSourceLabels));
        }

        [Test]
        public void VarianceReport_ShowsLabelsOfMissingAndDifferingConnections()
        {
            OwnerConnectionReport ownerReport = OwnerReport(LabelledConnection());
            ownerReport.RuleDifferences = [new() { ModelledConnection = LabelledConnection(), ImplementedRules = [] }];

            Assert.That(ConnectionSides(ExportVariances(ownerReport)),
                Is.EqualTo(new List<(string, string)> { (kSourceLabels, kDestinationLabels), (kSourceLabels, kDestinationLabels) }));
        }

        [Test]
        public void GlobalCommonServices_ShowLabels()
        {
            ReportConnections report = new(query, userConfig, ReportType.Connections)
            {
                ReportData = new() { GlobalComSvc = [new() { GlobalComSvcs = [LabelledConnection()] }] }
            };

            Assert.That(ConnectionSides(report.ExportToHtml()), Is.EqualTo(new List<(string, string)> { (kSourceLabels, kDestinationLabels) }));
        }

        [Test]
        public void SideWithObjectsAndLabels_ShowsBoth()
        {
            ModellingConnection connection = LabelledConnection();
            connection.SourceAppServers = AppServers("source server");
            connection.DestinationAppServers = AppServers("destination server");

            foreach (string html in new List<string> { ExportConnections(connection), ExportVariances(OwnerReport(connection)) })
            {
                (string source, string destination) = ConnectionSides(html)[0];
                Assert.Multiple(() =>
                {
                    Assert.That(source, Does.StartWith("source server").And.EndWith(kSourceLabels));
                    Assert.That(destination, Does.StartWith("destination server").And.EndWith(kDestinationLabels));
                });
            }
        }

        [Test]
        public void LabelsOfDecommissionedInterface_AreMarkedLikeItsObjects()
        {
            ModellingConnection connection = LabelledConnection();
            connection.SrcFromInterface = true;
            connection.InterfaceIsDecommissioned = true;
            connection.SourceAppServers = AppServers("source server");

            using IDocument document = Parse(ExportConnections(connection));
            List<string> marked = [.. document.QuerySelectorAll("td [style='color: red']").Select(element => element.TextContent)];

            Assert.Multiple(() =>
            {
                Assert.That(marked, Has.Some.StartsWith("source server"));
                Assert.That(marked, Does.Contain(kSourceLabels));
                Assert.That(marked, Does.Not.Contain(kDestinationLabels), "the destination is not taken over from the interface");
            });
        }

        [Test]
        public void ConnectionWithoutLabels_GetsNoFurtherEntry()
        {
            ModellingConnection connection = new() { Id = 101, Name = kConnectionName, SourceAppServers = AppServers("source server") };

            using IDocument document = Parse(ExportConnections(connection));
            IElement row = document.QuerySelectorAll("tr").First(candidate => candidate.QuerySelectorAll("td").Any(cell => cell.TextContent == kConnectionName));
            List<IElement> cells = [.. row.QuerySelectorAll("td")];

            Assert.Multiple(() =>
            {
                Assert.That(cells[^3].QuerySelectorAll("br"), Is.Empty);
                Assert.That(cells[^3].QuerySelectorAll("a"), Has.Count.EqualTo(1));
                Assert.That(cells[^1].InnerHtml, Is.Empty);
            });
        }

        [Test]
        public void LabelKeysAndValues_AreEncoded()
        {
            ModellingConnection connection = LabelledConnection();
            connection.SourceLabels = [Label(0, kLabelPayload, "x")];
            connection.DestinationLabels = [Label(0, "x", kLabelPayload)];

            foreach (string html in new List<string> { ExportConnections(connection), ExportVariances(OwnerReport(connection)) })
            {
                using IDocument document = Parse(html);
                Assert.Multiple(() =>
                {
                    Assert.That(document.QuerySelectorAll("img, [onerror]"), Is.Empty);
                    Assert.That(html, Does.Not.Contain(kLabelPayload));
                    Assert.That(ConnectionSides(html)[0], Is.EqualTo(($"{kLabelPayload}: x", $"x: {kLabelPayload}")));
                });
            }
        }

        private sealed class StoredReportApiConnection(string json) : SimulatedApiConnection
        {
            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null,
                string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                return Task.FromResult((QueryResponseType)(object)new List<ReportFile> { new() { Id = 1, Json = json } });
            }
        }

        private sealed class InterfaceApiConnection(ModellingConnection usedInterface) : SimulatedApiConnection
        {
            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null,
                string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                return Task.FromResult((QueryResponseType)(object)new List<ModellingConnection> { usedInterface });
            }
        }
    }
}
