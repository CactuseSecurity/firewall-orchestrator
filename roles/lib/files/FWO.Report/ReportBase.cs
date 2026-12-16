using FWO.Api.Client;
using FWO.Basics;
using FWO.Basics.Exceptions;
using FWO.Config.Api;
using FWO.Data.Report;
using FWO.Encoders;
using FWO.Logging;
using FWO.Report.Data;
using FWO.Report.Filter;
using FWO.Services;
using FWO.Services.RuleTreeBuilder;
using System.Globalization;
using System.Text;
using System.Reflection;
using PuppeteerSharp;
using PuppeteerSharp.Media;
using PuppeteerSharp.BrowserData;
using HtmlAgilityPack;
using System.Runtime.InteropServices;
using System.Net;

namespace FWO.Report
{
    public enum RsbTab
    {
        all = 10,
        report = 20,
        rule = 30,

        usedObj = 40,
        unusedObj = 50
    }

    public enum ObjCategory
    {
        all = 0,
        nobj = 1,
        nsrv = 2,
        user = 3
    }

    public struct ObjCatString
    {
        public const string NwObj = "nwobj";
        public const string Svc = "svc";
        public const string User = "user";
    }

    public enum OutputLocation
    {
        export,
        report,
        certification
    }

    public abstract class ReportBase
    {
        protected sealed class HtmlFrameOptions
        {
            public string? OtherFilter { get; set; }
            public string? OwnerFilter { get; set; }
            public TimeFilter? TimeFilter { get; set; }
            public string FilterTextKey { get; set; } = "filter";
            public string? OtherFilterTextKey { get; set; }
        }

        private static readonly string HtmlTemplateSource = $@"
<!DOCTYPE html>
<html>
<head>
    <meta charset=""utf-8""/>
    <meta http-equiv=""Content-Security-Policy"" content=""{GlobalConst.kExportContentSecurityPolicy}""/>
      <title>##Title##</title>
         {NotificationTableBodyBuilder.HtmlTableStyleBlock}
    </head>
    <body>
        <h2>##Title##</h2>
        <p>##Date-of-Config##: ##GeneratedFor##</p>
        <p>##GeneratedOn##: ##Date##</p>
        <p>##OwnerFilters##</p>
        <p>##OtherFilters##</p>
        <p>##Filter##</p>
        <hr>
        ##ToC##
        <hr>
        ##Body##
    </body>
</html>";

        protected StringBuilder HtmlTemplate = new(HtmlTemplateSource);

        public readonly DynGraphqlQuery Query;
        public UserConfig userConfig;
        public ReportType ReportType { get; set; }
        public ReportData ReportData { get; set; } = new();
        public int CustomWidth { get; set; } = 0;
        public int CustomHeight { get; set; } = 0;
        protected int Levelshift = 0;

        protected string htmlExport = "";
        protected string htmlBodyExport = "";
        protected bool htmlBodyExportValid = false;

        private string TocHTMLTemplate = "<div id=\"toc_container\"><h2>##ToCHeader##</h2><ul class=\"toc_list\">##ToCList##</ul></div><style>#toc_container {background: #f9f9f9 none repeat scroll 0 0;border: 1px solid #aaa;display: table;font-size: 95%;margin-bottom: 1em;padding: 10px;width: 100%;}#toc_container ul{list-style-type: none;}.subli {list-style-type: square;}.toc_list ul li {margin-bottom: 4px;}.toc_list a {color: black;font-family: 'Arial';font-size: 12pt;}</style>";

        public bool GotObjectsInReport { get; protected set; } = false;

        protected const int kMaxConcurrentPdfRenders = 2;
        private static readonly SemaphoreSlim PdfRenderGate = new(kMaxConcurrentPdfRenders, kMaxConcurrentPdfRenders);
        protected const int kPdfRenderGateWaitSeconds = 120;
        protected const int kBrowserLaunchTimeoutMs = 60_000;
        protected const int kBrowserProtocolTimeoutMs = 180_000;
        protected const int kPageOperationTimeoutMs = 120_000;
        protected const int kBrowserCloseTimeoutMs = 30_000;


        protected ReportBase(DynGraphqlQuery query, UserConfig UserConfig, ReportType reportType)
        {
            Query = query;
            userConfig = UserConfig;
            ReportType = reportType;
        }

        /// <summary>
        /// Drops the cached html rendering of this report. It is only needed while an export is being
        /// prepared - keeping it afterwards pins a multi megabyte string to the report for as long as
        /// the page holds it, on top of the report data itself. The template is reset as well, because
        /// the substitutions happen in place and leave a second copy of the body inside the builder.
        /// </summary>
        public void ReleaseExportCache()
        {
            htmlExport = "";
            htmlBodyExport = "";
            htmlBodyExportValid = false;
            HtmlTemplate = new(HtmlTemplateSource);
        }

        public abstract Task Generate(int elementsPerFetch, ApiConnection apiConnection, Func<ReportData, Task> callback, CancellationToken ct);

        public virtual async Task<bool> GetObjectsInReport(int objectsPerFetch, ApiConnection apiConnection, Func<ReportData, Task> callback)
        {
            await callback(ReportData);
            // currently no further objects to be fetched
            GotObjectsInReport = true;
            return true;
        }

        public virtual Task<bool> GetObjectsForManagementInReport(Dictionary<string, object> objQueryVariables, ObjCategory objects, int maxFetchCycles, ApiConnection apiConnection, Func<ReportData, Task> callback)
        {
            throw new NotImplementedException();
        }

        /// <summary>
        /// Returns the imports of a management this report was generated for.
        /// </summary>
        /// <param name="managementId">Management id.</param>
        /// <returns>The range of imports, null if the report was not generated for the management.</returns>
        public virtual ImportRange? GetImportRange(int managementId)
        {
            return null;
        }

        public virtual bool NoRuleFound()
        {
            return true;
        }

        public virtual bool NoChangesFound()
        {
            return true;
        }

        public abstract string ExportToCsv();

        public abstract string ExportToJson();

        public abstract string ExportToHtml();

        public virtual string ExportToHtmlBody()
        {
            if (!htmlBodyExportValid)
            {
                ExportToHtml();
                if (!htmlBodyExportValid && !string.IsNullOrWhiteSpace(htmlExport))
                {
                    htmlBodyExport = htmlExport;
                    htmlBodyExportValid = true;
                }
            }
            return htmlBodyExportValid ? htmlBodyExport : htmlExport;
        }

        public abstract string SetDescription();

        public static ReportBase ConstructReport(ReportTemplate reportFilter, UserConfig userConfig, IRuleTreeBuilder? ruleTreeBuilder = null)
        {
            DynGraphqlQuery query = Compiler.Compile(reportFilter, userConfig);
            ReportType repType = (ReportType)reportFilter.ReportParams.ReportType;
            WorkflowFilter workflowFilter = BuildEffectiveWorkflowFilter(query, reportFilter.ReportParams.WorkflowFilter);
            return repType switch
            {
                ReportType.Statistics => new ReportStatistics(query, userConfig, repType),
                ReportType.Rules => new ReportRules(query, userConfig, repType, ruleTreeBuilder),
                ReportType.ResolvedRules => new ReportRules(query, userConfig, repType, ruleTreeBuilder),
                ReportType.ResolvedRulesTech => new ReportRules(query, userConfig, repType, ruleTreeBuilder),
                ReportType.Changes => new ReportChanges(query, userConfig, repType, reportFilter.ReportParams.TimeFilter, reportFilter.ReportParams.IncludeObjects),
                ReportType.ResolvedChanges => new ReportChanges(query, userConfig, repType, reportFilter.ReportParams.TimeFilter, reportFilter.ReportParams.IncludeObjects),
                ReportType.ResolvedChangesTech => new ReportChanges(query, userConfig, repType, reportFilter.ReportParams.TimeFilter, reportFilter.ReportParams.IncludeObjects),
                ReportType.NatChanges => new ReportChanges(query, userConfig, repType, reportFilter.ReportParams.TimeFilter, reportFilter.ReportParams.IncludeObjects),
                ReportType.NatRules => new ReportNatRules(query, userConfig, repType, ruleTreeBuilder),
                ReportType.Recertification => new ReportRules(query, userConfig, repType, ruleTreeBuilder),
                ReportType.UnusedRules => new ReportRules(query, userConfig, repType, ruleTreeBuilder),
                ReportType.Connections => new ReportConnections(query, userConfig, repType),
                ReportType.AppRules => new ReportAppRules(query, userConfig, repType, reportFilter.ReportParams.ModellingFilter),
                ReportType.VarianceAnalysis => new ReportVariances(query, userConfig, repType),
                ReportType.ComplianceReport => new ReportCompliance(query, userConfig, repType, reportFilter.ReportParams),
                ReportType.ComplianceDiffReport => new ReportComplianceDiff(query, userConfig, repType, reportFilter.ReportParams),
                ReportType.OwnerRecertification => new ReportOwnerRecerts(query, userConfig, repType),
                ReportType.RecertificationEvent => new RecertificateOwner(query, userConfig, repType),
                ReportType.RecertEventReport => new ReportRecertEvent(query, userConfig, repType, ruleTreeBuilder),
                ReportType.TicketReport => new ReportTickets(query, userConfig, repType, workflowFilter),
                ReportType.TicketChangeReport => new ReportTicketChanges(query, userConfig, repType, workflowFilter),
                ReportType.Owners => new ReportOwners(query, userConfig, repType),
                ReportType.GenericItems or
                ReportType.GenericRecertification or
                ReportType.GenericUnusedItems => new ReportGenericItems(query, userConfig, repType, reportFilter.ReportParams),
                _ => throw new NotSupportedException("Report Type is not supported."),
            };
        }

        private static WorkflowFilter BuildEffectiveWorkflowFilter(DynGraphqlQuery query, WorkflowFilter workflowFilter)
        {
            WorkflowFilter effectiveWorkflowFilter = new(workflowFilter);

            if (query.WorkflowTaskTypes.Count > 0)
            {
                effectiveWorkflowFilter.TaskTypes = [.. query.WorkflowTaskTypes];
            }

            if (query.WorkflowStateIds.Count > 0)
            {
                effectiveWorkflowFilter.StateIds = [.. query.WorkflowStateIds];
            }

            if (!string.IsNullOrWhiteSpace(query.WorkflowPhase))
            {
                effectiveWorkflowFilter.Phase = query.WorkflowPhase;
            }

            if (query.WorkflowReferenceDateFilter.HasValue)
            {
                effectiveWorkflowFilter.ReferenceDate = query.WorkflowReferenceDateFilter.Value;
            }

            return effectiveWorkflowFilter;
        }

        /// <summary>
        /// Builds the link from an object shown in a report to its entry in the report tab of the right sidebar.
        /// </summary>
        /// <param name="location">Output location of the report.</param>
        /// <param name="reportId">Id of the report part (e.g. "m{management id}").</param>
        /// <param name="type">Object category string.</param>
        /// <param name="chapterNumber">Chapter number.</param>
        /// <param name="id">Object id.</param>
        /// <returns>The link address.</returns>
        public static string GetLinkAddress(OutputLocation location, string reportId, string type, int chapterNumber, long id)
        {
            string page = location == OutputLocation.report ? PageName.ReportGeneration : PageName.Certification;
            string link = location == OutputLocation.export ? $"#" : $"{page}#goto-report-{reportId}-";
            return $"{link}{type}{chapterNumber}x{id}";
        }

        /// <summary>
        /// Builds the link a report uses to point at an object of its own document.
        /// Every part is encoded for the place it is written into: the icon class and the style land in
        /// double quoted attributes, the target is refused unless it stays on the document, and the name -
        /// which is a stored value and the part an attacker can reach - is written as text.
        /// </summary>
        /// <param name="symbol">Icon class of the linked object kind.</param>
        /// <param name="name">Display name of the linked object.</param>
        /// <param name="style">Inline style of the link.</param>
        /// <param name="linkAddress">Target of the link, an anchor of this document or a page of this application.</param>
        /// <returns>The html of the link.</returns>
        public static string ConstructLink(string symbol, string name, string style, string linkAddress)
        {
            return $"<span class=\"{HtmlOutputEncoder.EncodeAttribute(symbol)}\">&nbsp;</span>" +
                $"<a onclick=\"event.stopPropagation();\" href=\"{HtmlOutputEncoder.EncodeLocalUrl(linkAddress)}\" " +
                $"target=\"_top\" style=\"{HtmlOutputEncoder.EncodeAttribute(style)}\">{HtmlOutputEncoder.EncodeText(name)}</a>";
        }

        protected static string OutputCsv(string? input)
        {
            return $"{CsvOutputEncoder.EncodeCell(input)},";
        }

        protected static string EncodeHtml(string? value)
        {
            return WebUtility.HtmlEncode(value ?? "");
        }

        protected static string FormatHtmlCell(string value)
        {
            return string.IsNullOrWhiteSpace(value)
                ? ""
                : EncodeHtml(value)
                    .Replace("\r\n", "<br>")
                    .Replace("\n", "<br>")
                    .Replace("\r", "<br>");
        }

        protected string GenerateHtmlFrameBase(string title, string filter, DateTime date, StringBuilder htmlReport, HtmlFrameOptions? options = null)
        {
            if (string.IsNullOrEmpty(htmlExport))
            {
                HtmlFrameOptions frameOptions = options ?? new();
                string body = htmlReport.ToString();
                HtmlTemplate = HtmlTemplate.Replace("##Title##", title);
                ReplaceFilter(filter, frameOptions.FilterTextKey);
                HtmlTemplate = HtmlTemplate.Replace("##GeneratedOn##", userConfig.GetText("generated_on"));
                HtmlTemplate = HtmlTemplate.Replace("##Date##", userConfig.FormatTime(date));
                ReplaceDateOfConfig(frameOptions.TimeFilter);
                ReplaceOwnerFilter(frameOptions.OwnerFilter);
                ReplaceOtherFilter(frameOptions.OtherFilter, frameOptions.OtherFilterTextKey);

                string htmlToC = BuildHTMLToC(body);
                HtmlTemplate = HtmlTemplate.Replace("##ToC##", htmlToC);
                HtmlTemplate = HtmlTemplate.Replace("##Body##", body);
                htmlExport = HtmlTemplate.ToString();
                htmlBodyExport = NotificationTableBodyBuilder.HtmlTableStyleBlock + body;
                htmlBodyExportValid = true;
            }
            return htmlExport;
        }

        private void ReplaceFilter(string filter, string filterTextKey)
        {
            if (filter != "")
            {
                HtmlTemplate = HtmlTemplate.Replace("##Filter##", $"{EncodeHtml(userConfig.GetText(filterTextKey))}: {EncodeHtml(filter)}");
            }
            else
            {
                HtmlTemplate = HtmlTemplate.Replace("<p>##Filter##</p>", "");
            }
        }

        private void ReplaceDateOfConfig(TimeFilter? timeFilter)
        {
            if (ReportType.IsChangeReport() || ReportType == ReportType.TicketChangeReport)
            {
                (string startTime, string stopTime) = ReportType == ReportType.TicketChangeReport && timeFilter == null
                    ? ((string)Query.QueryVariables["ticket_time_start"], (string)Query.QueryVariables["ticket_time_end"])
                    : Query.ResolveUtcRange(timeFilter ?? new());
                string timeRange = $"{userConfig.GetText("change_time")}: " +
                    $"{userConfig.GetText("from")}: {DisplayInstant(startTime)}, " +
                    $"{userConfig.GetText("until")}: {DisplayInstant(stopTime)}";
                HtmlTemplate = HtmlTemplate.Replace("##Date-of-Config##: ##GeneratedFor##", timeRange);
            }
            else if (ReportType.HasTimeFilter())
            {
                HtmlTemplate = HtmlTemplate.Replace("##Date-of-Config##", userConfig.GetText("date_of_config"));
                HtmlTemplate = HtmlTemplate.Replace("##GeneratedFor##", DisplayInstant(Query.ReportTimeString));
            }
            else
            {
                HtmlTemplate = HtmlTemplate.Replace("<p>##Date-of-Config##: ##GeneratedFor##</p>", "");
            }
        }

        private void ReplaceOwnerFilter(string? ownerFilter)
        {
            if (!string.IsNullOrWhiteSpace(ownerFilter))
            {
                HtmlTemplate = HtmlTemplate.Replace("##OwnerFilters##", $"{EncodeHtml(userConfig.GetText("owners"))}: {EncodeHtml(ownerFilter)}");
            }
            else
            {
                HtmlTemplate = HtmlTemplate.Replace("<p>##OwnerFilters##</p>", "");
            }
        }

        private void ReplaceOtherFilter(string? otherFilter, string? otherFilterTextKey)
        {
            if (!string.IsNullOrWhiteSpace(otherFilter) && ReportType != ReportType.RecertEventReport)
            {
                if (otherFilterTextKey != null)
                {
                    HtmlTemplate = HtmlTemplate.Replace("##OtherFilters##", $"{EncodeHtml(userConfig.GetText(otherFilterTextKey))}: {EncodeHtml(otherFilter)}");
                }
                else if (ReportType.IsWorkflowReport())
                {
                    HtmlTemplate = HtmlTemplate.Replace("##OtherFilters##", $"{EncodeHtml(userConfig.GetText("workflow_filters"))}: {EncodeHtml(otherFilter)}");
                }
                else if (ReportType.IsRulebaseReport())
                {
                    HtmlTemplate = HtmlTemplate.Replace("##OtherFilters##", $"{EncodeHtml(userConfig.GetText("managements"))}: {EncodeHtml(otherFilter)}");
                }
                else if (ReportType == ReportType.OwnerRecertification)
                {
                    HtmlTemplate = HtmlTemplate.Replace("##OtherFilters##", $"{EncodeHtml(userConfig.GetText("other_filters"))}: {EncodeHtml(otherFilter)}");
                }
                else
                {
                    HtmlTemplate = HtmlTemplate.Replace("##OtherFilters##", $"{EncodeHtml(userConfig.GetText("devices"))}: {EncodeHtml(otherFilter)}");
                }
            }
            else
            {
                HtmlTemplate = HtmlTemplate.Replace("<p>##OtherFilters##</p>", "");
            }
        }

        /// <summary>Show the offset at the reported instant, with safe output for legacy labels.</summary>
        private string DisplayInstant(string value) =>
            DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset instant)
                ? userConfig.FormatTime(instant) : EncodeHtml(value);

        protected static string ToUtcString(string? timestring)
        {
            if (timestring == null)
            {
                return "";
            }
            try
            {
                return DateTime.Parse(timestring, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal).ToString("yyyy-MM-ddTHH:mm:ssK");
            }
            catch (FormatException)
            {
                return timestring;
            }
        }

        /// <summary>
        /// Runs a pdf render behind the concurrency gate.
        /// </summary>
        /// <param name="render">The render to run while holding a slot.</param>
        /// <param name="gateWaitTimeout">How long to wait for a slot. Defaults to <see cref="kPdfRenderGateWaitSeconds"/>.</param>
        protected static async Task<string?> RunGatedPdfRender(Func<Task<string?>> render, TimeSpan? gateWaitTimeout = null)
        {
            TimeSpan slotWaitTimeout = gateWaitTimeout ?? TimeSpan.FromSeconds(kPdfRenderGateWaitSeconds);
            if (!await PdfRenderGate.WaitAsync(slotWaitTimeout))
            {
                Log.WriteAlert("Report Export", $"No pdf render slot became available within {slotWaitTimeout.TotalSeconds} seconds.");
                throw new TimeoutException("Too many report exports are running at the moment. Please try again in a few minutes.");
            }
            try
            {
                return await render();
            }
            finally
            {
                PdfRenderGate.Release();
            }
        }

        /// <summary>
        /// Renders the given html in an already launched browser and shuts that browser down again afterwards.
        /// </summary>
        protected async Task<string?> RenderPdfInLaunchedBrowser(IBrowser browser, string html, PaperFormat format, SupportedBrowser wantedBrowser)
        {
            try
            {
                using IPage page = await browser.NewPageAsync();
                await PdfRenderSecurity.HardenPageAsync(page);
                await page.SetContentAsync(html, new SetContentOptions { Timeout = kPageOperationTimeoutMs });

                PuppeteerSharp.Media.PaperFormat? pupformat = GetPuppeteerPaperFormat(format) ?? throw new KeyNotFoundException();

                PdfOptions pdfOptions = new() { Outline = true, DisplayHeaderFooter = false, Landscape = true, PrintBackground = true, Format = pupformat, Timeout = kPageOperationTimeoutMs, MarginOptions = new MarginOptions { Top = "1cm", Bottom = "1cm", Left = "1cm", Right = "1cm" } };
                byte[]? pdfData = await page.PdfDataAsync(pdfOptions);

                return Convert.ToBase64String(pdfData);
            }
            catch (KeyNotFoundException)
            {
                throw new NotSupportedException("This paper kind is currently not supported. Please choose another one or \"Custom\" for a custom size.");
            }
            catch (Exception exception)
            {
                Log.WriteError("Report Export", "Rendering the report to pdf failed.", exception);
                throw;
            }
            finally
            {
                await CloseBrowserSafely(browser, wantedBrowser);
            }
        }

        /// <summary>
        /// Shuts the headless browser down without letting a stuck shutdown hold on to the render slot.
        /// </summary>
        protected static async Task CloseBrowserSafely(IBrowser browser, SupportedBrowser wantedBrowser, TimeSpan? closeTimeout = null)
        {
            try
            {
                await browser.CloseAsync().WaitAsync(closeTimeout ?? TimeSpan.FromMilliseconds(kBrowserCloseTimeoutMs));
            }
            catch (Exception exception)
            {
                Log.WriteError("Report Export", $"Closing the {wantedBrowser} instance failed, killing it instead.", exception);
            }
            finally
            {
                browser.Dispose();
            }
        }

        private async Task<string?> CreatePDFViaPuppeteer(string html, PaperFormat format)
        {
            OperatingSystem? os = Environment.OSVersion;

            string path = "";
            Platform platform = Platform.Unknown;
            const SupportedBrowser wantedBrowser = SupportedBrowser.Chrome;

            switch (os.Platform)
            {
                case PlatformID.Win32NT:
                    platform = Platform.Win32;
                    break;
                case PlatformID.Unix:
                    path = GlobalConst.ChromeBinPathLinux;
                    platform = Platform.Linux;
                    break;
                default:
                    break;
            }

            BrowserFetcher browserFetcher = new(new BrowserFetcherOptions() { Platform = platform, Browser = wantedBrowser, Path = path });

            IEnumerable<InstalledBrowser>? allInstalledBrowsers = browserFetcher.GetInstalledBrowsers().Where(_ => _.Browser == wantedBrowser);

            string? executablePath = null;

            if (!allInstalledBrowsers.Any())
            {
                if (os.Platform == PlatformID.Win32NT)
                {
                    Log.WriteInfo("Browser", $"Browser not found for Windows! Trying to download...");
                    await browserFetcher.DownloadAsync();
                    allInstalledBrowsers = browserFetcher.GetInstalledBrowsers().Where(_ => _.Browser == wantedBrowser);
                }
                else
                {
                    executablePath = SystemChromium.GetPath() ??
                        throw new EnvironmentException($"Found no installed {wantedBrowser} instances and no system chromium!");
                    Log.WriteInfo("Browser", $"No installed {wantedBrowser} found, falling back to system chromium at: {executablePath}");
                }
            }

            if (executablePath == null)
            {
                string? newestBuildId = allInstalledBrowsers.Max(_ => _.BuildId);

                if (string.IsNullOrWhiteSpace(newestBuildId))
                {
                    throw new EnvironmentException($"Invalid build ID!");
                }

                InstalledBrowser? latestInstalledBrowser = allInstalledBrowsers.Single(_ => _.BuildId == newestBuildId) ??
                    throw new EnvironmentException($"Found no installed {wantedBrowser} instances with a valid build ID!");

                Log.WriteInfo("Test Log", $"Selecting latest installed {wantedBrowser}({latestInstalledBrowser.BuildId}) at: {latestInstalledBrowser.GetExecutablePath()}");

                executablePath = latestInstalledBrowser.GetExecutablePath();
            }

            return await RunGatedPdfRender(async () =>
            {
                IBrowser browser;
                try
                {
                    browser = await Puppeteer.LaunchAsync(new LaunchOptions
                    {
                        ExecutablePath = executablePath,
                        Headless = true,
                        Args = PdfRenderSecurity.GetHardenedBrowserArgs(),
                        Timeout = kBrowserLaunchTimeoutMs,
                        ProtocolTimeout = kBrowserProtocolTimeoutMs
                    });
                }
                catch (Exception)
                {
                    Log.WriteAlert("Test Log", $"Couldn't start {wantedBrowser} instance!");
                    throw new EnvironmentException($"Couldn't start {wantedBrowser} instance!");
                }

                return await RenderPdfInLaunchedBrowser(browser, html, format, wantedBrowser);
            });
        }

        public static List<ToCHeader> CreateTOCContent(string html)
        {
            HtmlDocument doc = new();
            doc.LoadHtml(html);

            List<HtmlNode>? headings = [.. doc.DocumentNode.Descendants().Where(n => n.Name.StartsWith('h') && n.Name.Length == 2 && n.Name != "hr")];
            List<ToCHeader> tocs = [];

            int i = 0;

            foreach (HtmlNode heading in headings)
            {
                string headText = heading.InnerText.Trim();

                if (heading.Name == "h4" && tocs.Count > 0)
                {
                    tocs[i - 1].Items.Add(new ToCItem(headText, heading.Id));
                }
                else if (heading.Name == "h5" && tocs.Count > 0 && tocs[i - 1].Items.Count > 0)
                {
                    tocs[i - 1].Items[^1].SubItems.Add(new ToCItem(headText, heading.Id));
                }
                else if (heading.Name == "h6" && tocs.Count > 0 && tocs[i - 1].Items.Count > 0 && tocs[i - 1].Items[^1].SubItems.Count > 0)
                {
                    tocs[i - 1].Items[^1].SubItems[^1].SubItems.Add(new ToCItem(headText, heading.Id));
                }
                else
                {
                    tocs.Add(new(headText, heading.Id));
                    i++;
                }
            }
            return tocs;
        }

        public string BuildHTMLToC(string html)
        {
            bool tocTemplateValid = IsValidHTML(TocHTMLTemplate);

            if (!tocTemplateValid)
            {
                throw new ArgumentException(userConfig.GetText("E9302"));
            }

            List<ToCHeader>? tocHeaders = CreateTOCContent(html);
            if (tocHeaders.Count == 0)
            {
                return "";
            }

            TocHTMLTemplate = TocHTMLTemplate.Replace("##ToCHeader##", userConfig.GetText("tableofcontent"));

            StringBuilder sb = new();
            foreach (ToCHeader toCHeader in tocHeaders)
            {
                AppendHeader(sb, toCHeader);
            }

            TocHTMLTemplate = TocHTMLTemplate.Replace("##ToCList##", sb.ToString());
            bool tocValidHTML = IsValidHTML(TocHTMLTemplate);
            if (!tocValidHTML)
            {
                throw new ArgumentException(userConfig.GetText("E9302"));
            }

            return TocHTMLTemplate;
        }

        private static void AppendHeader(StringBuilder sb, ToCHeader toCHeader)
        {
            sb.AppendLine($"<li><a href=\"#{HtmlOutputEncoder.EncodeAttribute(toCHeader.Id)}\">{HtmlOutputEncoder.EncodeText(toCHeader.Title)}</a></li>");

            if (toCHeader.Items.Count > 0)
            {
                sb.AppendLine("<ul>");

                foreach (ToCItem tocItem in toCHeader.Items)
                {
                    AppendItem(sb, tocItem);
                }
                sb.AppendLine("</ul>");
            }
        }

        private static void AppendItem(StringBuilder sb, ToCItem tocItem)
        {
            sb.AppendLine($"<li class=\"subli\"><a href=\"#{HtmlOutputEncoder.EncodeAttribute(tocItem.Id)}\">{HtmlOutputEncoder.EncodeText(tocItem.Title)}</a></li>");
            if (tocItem.SubItems.Count > 0)
            {
                sb.AppendLine("<ul>");
                foreach (ToCItem subItem in tocItem.SubItems)
                {
                    AppendSubItem(sb, subItem);
                }
                sb.AppendLine("</ul>");
            }
        }

        private static void AppendSubItem(StringBuilder sb, ToCItem subItem)
        {
            sb.AppendLine($"<li class=\"subli\"><a href=\"#{HtmlOutputEncoder.EncodeAttribute(subItem.Id)}\">{HtmlOutputEncoder.EncodeText(subItem.Title)}</a></li>");
            if (subItem.SubItems.Count > 0)
            {
                sb.AppendLine("<ul>");
                foreach (ToCItem subsubItem in subItem.SubItems)
                {
                    sb.AppendLine($"<li class=\"subli\"><a href=\"#{HtmlOutputEncoder.EncodeAttribute(subsubItem.Id)}\">{HtmlOutputEncoder.EncodeText(subsubItem.Title)}</a></li>");
                }
                sb.AppendLine("</ul>");
            }
        }

        protected string Headline(string? title, int level)
        {
            return Headline(title, level, Guid.NewGuid().ToString());
        }

        /// <summary>
        /// Returns a headline with a fixed html id, e.g. as target of links within the report.
        /// </summary>
        protected string Headline(string? title, int level, string id)
        {
            return $"<h{level + Levelshift} id=\"{id}\">{HtmlOutputEncoder.EncodeText(title)}</h{level + Levelshift}>";
        }

        public static bool IsValidHTML(string html)
        {
            try
            {
                HtmlDocument? doc = new();
                doc.LoadHtml(html);
                return !doc.ParseErrors.Any();
            }
            catch (Exception)
            {
                return false;
            }

        }

        public PuppeteerSharp.Media.PaperFormat? GetPuppeteerPaperFormat(PaperFormat format)
        {
            if (format == PaperFormat.Custom)
                return new PuppeteerSharp.Media.PaperFormat(CustomWidth, CustomHeight);

            PropertyInfo[] propertyInfos = typeof(PuppeteerSharp.Media.PaperFormat).GetProperties(BindingFlags.Public | BindingFlags.Static);

            PropertyInfo? prop = propertyInfos.SingleOrDefault(_ => _.Name == format.ToString());

            if (prop == null)
                return default;

            PuppeteerSharp.Media.PaperFormat? propFormat = (PuppeteerSharp.Media.PaperFormat?)prop.GetValue(null);

            if (propFormat is null)
                return default;

            return propFormat;
        }

        public virtual async Task<string?> ToPdf(string html, PaperFormat format)
        {
            return await CreatePDFViaPuppeteer(html, format);
        }

        public virtual async Task<string?> ToPdf(string html)
        {
            return await CreatePDFViaPuppeteer(html, PaperFormat.A4);
        }

        public virtual async Task<string?> ToPdf(PaperFormat format)
        {
            return await CreatePDFViaPuppeteer(htmlExport, format);
        }

        public static string GetIconClass(ObjCategory? objCategory, string? objType)
        {
            return objType switch
            {
                ObjectType.Group when objCategory == ObjCategory.user => Icons.UserGroup,
                ObjectType.Group => Icons.ObjGroup,
                ObjectType.Host => Icons.Host,
                ObjectType.Network => Icons.Network,
                ObjectType.IPRange => Icons.Range,
                ObjectType.AccessRole => Icons.User,
                _ => objCategory switch
                {
                    ObjCategory.nobj => Icons.NwObject,
                    ObjCategory.nsrv => Icons.Service,
                    ObjCategory.user => Icons.User,
                    _ => "",
                },
            };
        }
    }
}
