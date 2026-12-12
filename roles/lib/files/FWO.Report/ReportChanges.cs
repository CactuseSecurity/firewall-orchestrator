using FWO.Api.Client;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Report;
using FWO.Encoders;
using FWO.Logging;
using FWO.Report.Filter;
using FWO.Ui.Display;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System.Text;

namespace FWO.Report
{
    public class ReportChanges : ReportDevicesBase
    {
        private const int ColumnCount = 14;
        private const int NatColumnCount = 17;

        private readonly TimeFilter timeFilter;
        private readonly bool IncludeObjects;

        public ReportChanges(DynGraphqlQuery query, UserConfig userConfig, ReportType reportType, TimeFilter timeFilter, bool includeObjects) : base(query, userConfig, reportType)
        {
            this.timeFilter = timeFilter;
            IncludeObjects = includeObjects;
        }

        public override async Task Generate(int elementsPerFetch, ApiConnection apiConnection, Func<ReportData, Task> callback, CancellationToken ct)
        {
            // the paging advances by the page size, so a page size of 0 would fetch the same page forever
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(elementsPerFetch);
            Query.QueryVariables[QueryVar.Limit] = elementsPerFetch;
            Query.QueryVariables[QueryVar.Offset] = 0;

            (string startTime, string stopTime) = DynGraphqlQuery.ResolveTimeRange(timeFilter);
            Dictionary<int, List<long>> managementImportIds = [];
            int queriesNeeded = 0;

            queriesNeeded += await FetchInitialManagementData(apiConnection, startTime, stopTime, managementImportIds);

            queriesNeeded += await FetchAdditionalChanges(apiConnection, managementImportIds, elementsPerFetch, callback, queriesNeeded, ct);

            Log.WriteDebug("Generate Changes Report", $"Finished generating changes report with {queriesNeeded} queries.");
        }

        private async Task<int> FetchInitialManagementData(ApiConnection apiConnection, string startTime, string stopTime, Dictionary<int, List<long>> managementImportIds)
        {
            int queriesNeeded = 0;
            List<ManagementReport> managementsWithRelevantImportId = await GetRelevantImportIds(apiConnection, startTime);
            List<ManagementReport> managementsWithImportIds = await GetImportIdsInTimeRange(apiConnection, startTime, stopTime, ruleChangeRequired: true, IncludeObjects);
            foreach (var management in managementsWithRelevantImportId)
            {
                List<long> importIdLastBeforeRange = [management.RelevantImportId ?? -1];
                List<long> importIdsInRange = [.. managementsWithImportIds.Where(m => m.Id == management.Id).SelectMany(m => m.ImportControls).Select(ic => ic.ControlId).DefaultIfEmpty(0)];
                List<long> relevantImportIds = [.. importIdLastBeforeRange, .. importIdsInRange];

                SetMgtQueryVars(management.Id, relevantImportIds[0], relevantImportIds[1], IncludeObjects);
                ManagementReport managementReport = (await apiConnection.SendQueryAsync<List<ManagementReport>>(Query.FullQuery, Query.QueryVariables)).First();

                queriesNeeded += 1;
                ReportData.ManagementData.Add(managementReport);
                managementImportIds.Add(management.Id, relevantImportIds);
            }
            return queriesNeeded;
        }

        private async Task<int> FetchAdditionalChanges(ApiConnection apiConnection, Dictionary<int, List<long>> managementImportIds, int elementsPerFetch,
            Func<ReportData, Task> callback, int queriesNeeded, CancellationToken ct)
        {
            Query.QueryVariables[QueryVar.Offset] = elementsPerFetch;
            int maxImports = managementImportIds.Values.Select(v => v.Count).Max();

            if (maxImports <= 2)    // Case last two (changes report - notification mail)
            {
                return queriesNeeded;
            }

            for (int i = 1; i < maxImports; i++)
            {
                bool continueFetching = true;
                while (continueFetching)
                {
                    if (ct.IsCancellationRequested)
                    {
                        Log.WriteDebug("Generate Changes Report", "Task cancelled");
                        ct.ThrowIfCancellationRequested();
                    }

                    (bool anyContinue, int queries) = await ProcessManagementsForAdditionalChanges(apiConnection, managementImportIds, i, elementsPerFetch);
                    queriesNeeded += queries;
                    continueFetching = anyContinue;

                    await callback(ReportData);
                    Query.QueryVariables[QueryVar.Offset] = (int)Query.QueryVariables[QueryVar.Offset] + elementsPerFetch;
                }
                Query.QueryVariables[QueryVar.Offset] = 0;
            }
            return queriesNeeded;
        }

        private async Task<(bool anyContinue, int queries)> ProcessManagementsForAdditionalChanges(ApiConnection apiConnection, Dictionary<int, List<long>> managementImportIds, int i, int elementsPerFetch)
        {
            bool anyContinue = false;
            int queries = 0;

            foreach (var management in ReportData.ManagementData)
            {
                if (managementImportIds.TryGetValue(management.Id, out List<long>? importIds) && importIds.Count > i) // Null check
                {
                    long importIdOld = importIds[i - 1];
                    long importIdNew = importIds[i];
                    SetMgtQueryVars(management.Id, importIdOld, importIdNew, IncludeObjects);

                    ManagementReport newData = (await apiConnection.SendQueryAsync<List<ManagementReport>>(Query.FullQuery, Query.QueryVariables)).First(); // Error
                    (bool newObjects, Dictionary<string, int> maxAddedCounts) = management.Merge(newData);
                    queries++;

                    if (newObjects && maxAddedCounts.Values.Any(v => v >= elementsPerFetch))
                    {
                        anyContinue = true;
                    }
                }
            }
            return (anyContinue, queries);
        }

        private void SetMgtQueryVars(int mgmId, long importIdOld, long importIdNew, bool includeObjectsInChangesReport)
        {
            Query.QueryVariables[QueryVar.MgmId] = mgmId;
            Query.QueryVariables[QueryVar.ImportIdOld] = importIdOld;
            Query.QueryVariables[QueryVar.ImportIdNew] = importIdNew;
            Query.QueryVariables[QueryVar.IncludeObjectsInChangesReport] = includeObjectsInChangesReport;
        }

        /// <summary>
        /// Fetches the details of the objects shown in the change report of one management (right sidebar report tab):
        /// the object versions referenced by the reported changes and the members of the fetched groups.
        /// Group members are limited to the period the report was generated for. Given import ids are only used
        /// if the report was not generated for the management.
        /// </summary>
        /// <param name="objQueryVariables">Query variables, must contain management id, limit and offset.</param>
        /// <param name="objects">Object category to fetch.</param>
        /// <param name="maxFetchCycles">Maximum number of fetches.</param>
        /// <param name="apiConnection">Api connection.</param>
        /// <param name="callback">Called after every fetch.</param>
        /// <returns>True if all objects could be fetched within maxFetchCycles.</returns>
        public override async Task<bool> GetObjectsForManagementInReport(Dictionary<string, object> objQueryVariables, ObjCategory objects, int maxFetchCycles, ApiConnection apiConnection, Func<ReportData, Task> callback)
        {
            if (!objQueryVariables.TryGetValue(QueryVar.MgmIds, out object? mgmIdValue) || !objQueryVariables.TryGetValue(QueryVar.Limit, out object? limitValue) || !objQueryVariables.ContainsKey(QueryVar.Offset))
            {
                throw new ArgumentException("Given objQueryVariables dictionary does not contain variable for management id, limit or offset");
            }
            int mgmId = (int)mgmIdValue;
            ManagementReport managementReport = ReportData.ManagementData.FirstOrDefault(m => m.Id == mgmId) ?? throw new ArgumentException("Given management id does not exist for this report");

            int elementsPerFetch = (int)limitValue;
            Dictionary<string, object> importRangeVariables = GetImportRangeVariables(mgmId, objQueryVariables);
            ChangeReportObjectFetcher fetcher = new(apiConnection, importRangeVariables, objects, elementsPerFetch, maxFetchCycles);
            return await fetcher.Fetch(managementReport, () => callback(ReportData));
        }

        private Dictionary<string, object> GetImportRangeVariables(int mgmId, Dictionary<string, object> objQueryVariables)
        {
            Dictionary<string, object> importRangeVariables = [];
            if (GetImportRange(mgmId) is ImportRange importRange)
            {
                importRangeVariables[QueryVar.ImportIdStart] = importRange.Start;
                importRangeVariables[QueryVar.ImportIdEnd] = importRange.End;
                return importRangeVariables;
            }
            if (objQueryVariables.TryGetValue(QueryVar.ImportIdStart, out object? importIdStart))
            {
                importRangeVariables[QueryVar.ImportIdStart] = importIdStart;
            }
            if (objQueryVariables.TryGetValue(QueryVar.ImportIdEnd, out object? importIdEnd))
            {
                importRangeVariables[QueryVar.ImportIdEnd] = importIdEnd;
            }
            return importRangeVariables;
        }

        public override string SetDescription()
        {
            int managementCounter = 0;
            int deviceCounter = 0;
            int ruleChangeCounter = 0;
            foreach (var management in ReportData.ManagementData.Where(mgt => !mgt.Ignore && mgt.Devices != null &&
                    Array.Exists(mgt.Devices, device => device.RuleChanges != null && device.RuleChanges.Length > 0)))
            {
                managementCounter++;
                foreach (var device in management.Devices.Where(dev => dev.RuleChanges != null && dev.RuleChanges.Length > 0))
                {
                    deviceCounter++;
                    ruleChangeCounter += device.RuleChanges!.Length;
                }
            }
            return $"{managementCounter} {userConfig.GetText("managements")}, {deviceCounter} {userConfig.GetText("gateways")}, {ruleChangeCounter} {userConfig.GetText("changes")}";
        }

        public override string ExportToCsv()
        {
            if (ReportType.IsResolvedReport())
            {
                StringBuilder report = new();
                RuleChangeDisplayCsv ruleChangeDisplayCsv = new(userConfig);
                ruleChangeDisplayCsv.SetLabelPresence(RuleDisplayBase.RuleChangesOf(ReportData.ManagementData));

                report.Append(DisplayReportHeaderCsv());
                report.AppendLine("\"Rules\"");
                report.AppendLine($"\"management-name\",\"change-time\",\"change-type\",\"rule-name\",{ruleChangeDisplayCsv.DisplayRuleLabelsCsvHeader()}\"source-zone\",\"source\",{ruleChangeDisplayCsv.DisplaySourceLabelsCsvHeader()}\"destination-zone\",\"destination\",{ruleChangeDisplayCsv.DisplayDestinationLabelsCsvHeader()}\"service\",\"action\",\"track\",\"rule-enabled\",\"enforcing_device\",\"rule-uid\",\"rule-comment\"");

                foreach (var management in ReportData.ManagementData.Where(mgt => !mgt.Ignore))
                {
                    AppendRuleChangeRowsCSV(report, management, ruleChangeDisplayCsv);

                    if (IncludeObjects)
                    {
                        report.AppendLine($"#");
                        report.AppendLine("\"Network objects\"");
                        report.AppendLine($"\"management-name\",\"change-time\",\"change-type\",\"object-name\",\"type\",\"ip_address\",\"members\",\"object-uid\",\"object-comment\"");

                        AppendObjectChangeRowsCSV(report, management, ruleChangeDisplayCsv);

                        report.AppendLine($"#");
                        report.AppendLine("\"Service objects\"");
                        report.AppendLine($"\"management-name\",\"change-time\",\"change-type\",\"service-name\",\"type\",\"protocol\",\"port\",\"members\",\"service-uid\",\"service-comment\"");

                        AppendServiceChangeRowsCSV(report, management, ruleChangeDisplayCsv);

                        AppendUserChangeRowsCSV(report, management, ruleChangeDisplayCsv);
                    }
                }
                return report.ToString();
            }
            else
            {
                throw new NotImplementedException();
            }
        }

        private void AppendRuleChangeRowsCSV(StringBuilder report, ManagementReport management, RuleChangeDisplayCsv ruleChangeDisplayCsv)
        {
            if (management.RuleChanges != null && management.RuleChanges.Length > 0)
            {
                foreach (var ruleChange in management.RuleChanges)
                {
                    report.Append(ruleChangeDisplayCsv.OutputCsv(management.Name));
                    report.Append(ruleChangeDisplayCsv.DisplayChangeTime(ruleChange));
                    report.Append(ruleChangeDisplayCsv.DisplayChangeAction(ruleChange));
                    report.Append(ruleChangeDisplayCsv.DisplayName(ruleChange) + ruleChangeDisplayCsv.DisplayRuleLabelsCsv(ruleChange));
                    report.Append(ruleChangeDisplayCsv.DisplaySourceZone(ruleChange));
                    report.Append(ruleChangeDisplayCsv.DisplaySource(ruleChange, ReportType) + ruleChangeDisplayCsv.DisplaySourceLabelsCsv(ruleChange));
                    report.Append(ruleChangeDisplayCsv.DisplayDestinationZone(ruleChange));
                    report.Append(ruleChangeDisplayCsv.DisplayDestination(ruleChange, ReportType) + ruleChangeDisplayCsv.DisplayDestinationLabelsCsv(ruleChange));
                    report.Append(ruleChangeDisplayCsv.DisplayServices(ruleChange, ReportType));
                    report.Append(ruleChangeDisplayCsv.DisplayAction(ruleChange));
                    report.Append(ruleChangeDisplayCsv.DisplayTrack(ruleChange));
                    report.Append(ruleChangeDisplayCsv.DisplayEnabled(ruleChange));
                    report.Append(ruleChangeDisplayCsv.DisplayenforcingDevice(ruleChange));
                    report.Append(ruleChangeDisplayCsv.DisplayUid(ruleChange));
                    report.Append(ruleChangeDisplayCsv.DisplayComment(ruleChange));
                    report = RuleDisplayBase.RemoveLastChars(report, 1); // remove last chars (comma)
                    report.AppendLine("");
                }
            }
        }

        private static void AppendObjectChangeRowsCSV(StringBuilder report, ManagementReport management, RuleChangeDisplayCsv ruleChangeDisplayCsv)
        {
            if (management.ObjectChanges != null && management.ObjectChanges.Length > 0)
            {
                foreach (var objectChange in management.ObjectChanges)
                {
                    report.Append(ruleChangeDisplayCsv.OutputCsv(management.Name));
                    report.Append(ruleChangeDisplayCsv.DisplayChangeTime(objectChange));
                    report.Append(ruleChangeDisplayCsv.DisplayChangeAction(objectChange));
                    report.Append(ruleChangeDisplayCsv.DisplayName(objectChange));
                    report.Append(ruleChangeDisplayCsv.DisplayObjectType(objectChange));
                    report.Append(ruleChangeDisplayCsv.DisplayObjectIp(objectChange));
                    report.Append(ruleChangeDisplayCsv.DisplayObjectMemberNames(objectChange));
                    report.Append(ruleChangeDisplayCsv.DisplayUid(objectChange));
                    report.Append(ruleChangeDisplayCsv.DisplayComment(objectChange));
                    report = RuleDisplayBase.RemoveLastChars(report, 1); // remove last chars (comma)
                    report.AppendLine("");
                }
            }
        }

        private static void AppendServiceChangeRowsCSV(StringBuilder report, ManagementReport management, RuleChangeDisplayCsv ruleChangeDisplayCsv)
        {
            if (management.ServiceChanges != null && management.ServiceChanges.Length > 0)
            {
                foreach (var serviceChange in management.ServiceChanges)
                {
                    report.Append(ruleChangeDisplayCsv.OutputCsv(management.Name));
                    report.Append(ruleChangeDisplayCsv.DisplayChangeTime(serviceChange));
                    report.Append(ruleChangeDisplayCsv.DisplayChangeAction(serviceChange));
                    report.Append(ruleChangeDisplayCsv.DisplayName(serviceChange));
                    report.Append(ruleChangeDisplayCsv.DisplayServiceType(serviceChange));
                    report.Append(ruleChangeDisplayCsv.DisplayServiceProtocol(serviceChange));
                    report.Append(ruleChangeDisplayCsv.DisplayServicePort(serviceChange));
                    report.Append(ruleChangeDisplayCsv.DisplayServiceMemberNames(serviceChange));
                    report.Append(ruleChangeDisplayCsv.DisplayUid(serviceChange));
                    report.Append(ruleChangeDisplayCsv.DisplayComment(serviceChange));
                    report = RuleDisplayBase.RemoveLastChars(report, 1); // remove last chars (comma)
                    report.AppendLine("");
                }
            }
        }

        private static void AppendUserChangeRowsCSV(StringBuilder report, ManagementReport management, RuleChangeDisplayCsv ruleChangeDisplayCsv)
        {
            if (management.UserChanges != null && management.UserChanges.Length > 0)
            {
                report.AppendLine($"#");
                report.AppendLine("\"User objects\"");
                report.AppendLine($"\"management-name\",\"change-time\",\"change-type\",\"user-name\",\"user-comment\"");

                foreach (var userChange in management.UserChanges)
                {
                    report.Append(ruleChangeDisplayCsv.OutputCsv(management.Name));
                    report.Append(ruleChangeDisplayCsv.DisplayChangeTime(userChange));
                    report.Append(ruleChangeDisplayCsv.DisplayChangeAction(userChange));
                    report.Append(ruleChangeDisplayCsv.DisplayName(userChange));
                    report.Append(ruleChangeDisplayCsv.DisplayComment(userChange));
                    report = RuleDisplayBase.RemoveLastChars(report, 1); // remove last chars (comma)
                    report.AppendLine("");
                }
            }
        }

        public override string ExportToHtml()
        {
            StringBuilder report = new();
            RuleChangeDisplayHtml ruleChangeDisplayHtml = new(userConfig);
            ruleChangeDisplayHtml.SetLabelPresence(RuleDisplayBase.RuleChangesOf(ReportData.ManagementData));

            foreach (var management in ReportData.ManagementData.Where(mgt => !mgt.Ignore))
            {
                report.AppendLine($"<h3 id=\"{Guid.NewGuid()}\">{HtmlOutputEncoder.EncodeText(management.Name)}</h3>");
                report.AppendLine("<hr>");
                report.AppendLine($"<h4 id=\"{Guid.NewGuid()}\">Rules</h4>");

                report.AppendLine("<table>");
                report.AppendLine("<tr>");
                report.AppendLine($"<th>{userConfig.GetText("change_time")}</th>");
                report.AppendLine($"<th>{userConfig.GetText("change_type")}</th>");
                report.AppendLine($"<th>{userConfig.GetText("name")}</th>{ruleChangeDisplayHtml.DisplayRuleLabelsHeader()}");
                report.AppendLine($"<th>{userConfig.GetText("source_zone")}</th>");
                report.AppendLine($"<th>{userConfig.GetText("source")}</th>{ruleChangeDisplayHtml.DisplaySourceLabelsHeader()}");
                report.AppendLine($"<th>{userConfig.GetText("destination_zone")}</th>");
                report.AppendLine($"<th>{userConfig.GetText("destination")}</th>{ruleChangeDisplayHtml.DisplayDestinationLabelsHeader()}");
                report.AppendLine($"<th>{userConfig.GetText("services")}</th>");
                if (ReportType == ReportType.NatChanges)
                {
                    report.AppendLine($"<th>{userConfig.GetText("trans_source")}</th>");
                    report.AppendLine($"<th>{userConfig.GetText("trans_destination")}</th>");
                    report.AppendLine($"<th>{userConfig.GetText("trans_services")}</th>");
                }
                report.AppendLine($"<th>{userConfig.GetText("action")}</th>");
                report.AppendLine($"<th>{userConfig.GetText("track")}</th>");
                report.AppendLine($"<th>{userConfig.GetText("enabled")}</th>");
                report.AppendLine($"<th>{userConfig.GetText("enforcing_devices")}</th>");
                report.AppendLine($"<th>{userConfig.GetText("uid")}</th>");
                report.AppendLine($"<th>{userConfig.GetText("comment")}</th>");
                report.AppendLine("</tr>");


                AppendRuleChangeRowsHTML(report, management, ruleChangeDisplayHtml);

                report.AppendLine("</table>");
                report.AppendLine("<hr>");

                if (IncludeObjects)
                {
                    report.AppendLine($"<h4 id=\"{Guid.NewGuid()}\">Network objects</h4>");
                    report.AppendLine("<table>");
                    report.AppendLine("<tr>");
                    report.AppendLine($"<th>{userConfig.GetText("change_time")}</th>");
                    report.AppendLine($"<th>{userConfig.GetText("change_type")}</th>");
                    report.AppendLine($"<th>{userConfig.GetText("name")}</th>");
                    report.AppendLine($"<th>{userConfig.GetText("type")}</th>");
                    report.AppendLine($"<th>{userConfig.GetText("ip_address")}</th>");
                    report.AppendLine($"<th>{userConfig.GetText("members")}</th>");
                    report.AppendLine($"<th>{userConfig.GetText("uid")}</th>");
                    report.AppendLine($"<th>{userConfig.GetText("comment")}</th>");
                    report.AppendLine("</tr>");

                    AppendObjectChangeRowsHTML(report, management, ruleChangeDisplayHtml);

                    report.AppendLine("</table>");
                    report.AppendLine("<hr>");

                    report.AppendLine($"<h4 id=\"{Guid.NewGuid()}\">Service objects</h4>");
                    report.AppendLine("<table>");
                    report.AppendLine("<tr>");
                    report.AppendLine($"<th>{userConfig.GetText("change_time")}</th>");
                    report.AppendLine($"<th>{userConfig.GetText("change_type")}</th>");
                    report.AppendLine($"<th>{userConfig.GetText("name")}</th>");
                    report.AppendLine($"<th>{userConfig.GetText("type")}</th>");
                    report.AppendLine($"<th>{userConfig.GetText("protocol")}</th>");
                    report.AppendLine($"<th>{userConfig.GetText("port")}</th>");
                    report.AppendLine($"<th>{userConfig.GetText("members")}</th>");
                    report.AppendLine($"<th>{userConfig.GetText("uid")}</th>");
                    report.AppendLine($"<th>{userConfig.GetText("comment")}</th>");
                    report.AppendLine("</tr>");

                    AppendServiceChangeRowsHTML(report, management, ruleChangeDisplayHtml);

                    report.AppendLine("</table>");
                    report.AppendLine("<hr>");

                    AppendUserChangeRowsHTML(report, management, ruleChangeDisplayHtml);
                }
            }

            return GenerateHtmlFrame(userConfig.GetText(ReportType.ToString()), Query.RawFilter, DateTime.Now, report, timeFilter);
        }

        private void AppendRuleChangeRowsHTML(StringBuilder report, ManagementReport management, RuleChangeDisplayHtml ruleChangeDisplayHtml)
        {
            if (management.RuleChanges != null && management.RuleChanges.Length > 0)
            {
                foreach (var ruleChange in management.RuleChanges)
                {
                    report.AppendLine("<tr>");
                    report.AppendLine($"<td>{ruleChangeDisplayHtml.DisplayChangeTime(ruleChange)}</td>");
                    report.AppendLine($"<td>{ruleChangeDisplayHtml.DisplayChangeAction(ruleChange)}</td>");
                    report.AppendLine($"<td>{ruleChangeDisplayHtml.DisplayName(ruleChange)}</td>{ruleChangeDisplayHtml.DisplayRuleLabelsCell(ruleChange)}");
                    report.AppendLine($"<td>{ruleChangeDisplayHtml.DisplaySourceZone(ruleChange)}</td>");
                    report.AppendLine($"<td>{ruleChangeDisplayHtml.DisplaySource(ruleChange, OutputLocation.export, ReportType)}</td>{ruleChangeDisplayHtml.DisplaySourceLabelsCell(ruleChange)}");
                    report.AppendLine($"<td>{ruleChangeDisplayHtml.DisplayDestinationZone(ruleChange)}</td>");
                    report.AppendLine($"<td>{ruleChangeDisplayHtml.DisplayDestination(ruleChange, OutputLocation.export, ReportType)}</td>{ruleChangeDisplayHtml.DisplayDestinationLabelsCell(ruleChange)}");
                    report.AppendLine($"<td>{ruleChangeDisplayHtml.DisplayServices(ruleChange, OutputLocation.export, ReportType)}</td>");
                    AppendTranslatedRuleChangeCellsHTML(report, ruleChange, ruleChangeDisplayHtml);
                    report.AppendLine($"<td>{ruleChangeDisplayHtml.DisplayAction(ruleChange)}</td>");
                    report.AppendLine($"<td>{ruleChangeDisplayHtml.DisplayTrack(ruleChange)}</td>");
                    report.AppendLine($"<td>{ruleChangeDisplayHtml.DisplayEnabled(ruleChange, OutputLocation.export)}</td>");
                    report.AppendLine($"<td>{ruleChangeDisplayHtml.DisplayEnforcingGateways(ruleChange, OutputLocation.export, ReportType)}</td>");
                    report.AppendLine($"<td>{ruleChangeDisplayHtml.DisplayUid(ruleChange)}</td>");
                    report.AppendLine($"<td>{ruleChangeDisplayHtml.DisplayComment(ruleChange)}</td>");
                    report.AppendLine("</tr>");
                }
            }
            else
            {
                report.AppendLine("<tr>");
                int baseColumnCount = ReportType == ReportType.NatChanges ? NatColumnCount : ColumnCount;
                report.AppendLine($"<td colspan=\"{baseColumnCount + ruleChangeDisplayHtml.LabelColumnCount}\">{userConfig.GetText("no_changes_found")}</td>");
                report.AppendLine("</tr>");
            }
        }

        /// <summary>
        /// Appends the translated source, destination and services of a NAT rule change; other change reports have no such columns.
        /// </summary>
        /// <param name="report">Report the cells are appended to.</param>
        /// <param name="ruleChange">Displayed rule change.</param>
        /// <param name="ruleChangeDisplayHtml">Html display helper.</param>
        private void AppendTranslatedRuleChangeCellsHTML(StringBuilder report, RuleChange ruleChange, RuleChangeDisplayHtml ruleChangeDisplayHtml)
        {
            if (ReportType != ReportType.NatChanges)
            {
                return;
            }
            report.AppendLine($"<td>{ruleChangeDisplayHtml.DisplayTranslatedSource(ruleChange, OutputLocation.export, ReportType)}</td>");
            report.AppendLine($"<td>{ruleChangeDisplayHtml.DisplayTranslatedDestination(ruleChange, OutputLocation.export, ReportType)}</td>");
            report.AppendLine($"<td>{ruleChangeDisplayHtml.DisplayTranslatedServices(ruleChange, OutputLocation.export, ReportType)}</td>");
        }

        private void AppendObjectChangeRowsHTML(StringBuilder report, ManagementReport management, RuleChangeDisplayHtml ruleChangeDisplayHtml)
        {
            if (management.ObjectChanges != null && management.ObjectChanges.Length > 0)
            {
                foreach (var objectChange in management.ObjectChanges)
                {
                    report.AppendLine("<tr>");
                    report.AppendLine($"<td>{ruleChangeDisplayHtml.DisplayChangeTime(objectChange)}</td>");
                    report.AppendLine($"<td>{ruleChangeDisplayHtml.DisplayChangeAction(objectChange)}</td>");
                    report.AppendLine($"<td>{ruleChangeDisplayHtml.DisplayName(objectChange)}</td>");
                    report.AppendLine($"<td>{ruleChangeDisplayHtml.DisplayObjectType(objectChange)}</td>");
                    report.AppendLine($"<td>{ruleChangeDisplayHtml.DisplayObjectIP(objectChange)}</td>");
                    report.AppendLine($"<td>{ruleChangeDisplayHtml.DisplayObjectMemberNames(objectChange)}</td>");
                    report.AppendLine($"<td>{ruleChangeDisplayHtml.DisplayUid(objectChange)}</td>");
                    report.AppendLine($"<td>{ruleChangeDisplayHtml.DisplayComment(objectChange)}</td>");
                    report.AppendLine("</tr>");
                }
            }
            else
            {
                report.AppendLine("<tr>");
                report.AppendLine($"<td colspan=\"{ColumnCount}\">{userConfig.GetText("no_changes_found")}</td>");
                report.AppendLine("</tr>");
            }
        }
        private void AppendServiceChangeRowsHTML(StringBuilder report, ManagementReport management, RuleChangeDisplayHtml ruleChangeDisplayHtml)
        {
            if (management.ServiceChanges != null && management.ServiceChanges.Length > 0)
            {
                foreach (var serviceChange in management.ServiceChanges)
                {
                    report.AppendLine("<tr>");
                    report.AppendLine($"<td>{ruleChangeDisplayHtml.DisplayChangeTime(serviceChange)}</td>");
                    report.AppendLine($"<td>{ruleChangeDisplayHtml.DisplayChangeAction(serviceChange)}</td>");
                    report.AppendLine($"<td>{ruleChangeDisplayHtml.DisplayName(serviceChange)}</td>");
                    report.AppendLine($"<td>{ruleChangeDisplayHtml.DisplayServiceType(serviceChange)}</td>");
                    report.AppendLine($"<td>{ruleChangeDisplayHtml.DisplayServiceProtocol(serviceChange)}</td>");
                    report.AppendLine($"<td>{ruleChangeDisplayHtml.DisplayServicePort(serviceChange)}</td>");
                    report.AppendLine($"<td>{ruleChangeDisplayHtml.DisplayServiceMemberNames(serviceChange)}</td>");
                    report.AppendLine($"<td>{ruleChangeDisplayHtml.DisplayUid(serviceChange)}</td>");
                    report.AppendLine($"<td>{ruleChangeDisplayHtml.DisplayComment(serviceChange)}</td>");
                    report.AppendLine("</tr>");
                }
            }
            else
            {
                report.AppendLine("<tr>");
                report.AppendLine($"<td colspan=\"{ColumnCount}\">{userConfig.GetText("no_changes_found")}</td>");
                report.AppendLine("</tr>");
            }
        }
        private void AppendUserChangeRowsHTML(StringBuilder report, ManagementReport management, RuleChangeDisplayHtml ruleChangeDisplayHtml)
        {
            if (management.UserChanges != null && management.UserChanges.Length > 0)
            {
                report.AppendLine($"<h4 id=\"{Guid.NewGuid()}\">User objects</h4>");
                report.AppendLine("<table>");
                report.AppendLine("<tr>");
                report.AppendLine($"<th>{userConfig.GetText("change_time")}</th>");
                report.AppendLine($"<th>{userConfig.GetText("change_type")}</th>");
                report.AppendLine($"<th>{userConfig.GetText("name")}</th>");
                report.AppendLine($"<th>{userConfig.GetText("comment")}</th>");
                report.AppendLine("</tr>");

                if (management.UserChanges != null && management.UserChanges.Length > 0)
                {
                    foreach (var userChange in management.UserChanges)
                    {
                        report.AppendLine("<tr>");
                        report.AppendLine($"<td>{ruleChangeDisplayHtml.DisplayChangeTime(userChange)}</td>");
                        report.AppendLine($"<td>{ruleChangeDisplayHtml.DisplayChangeAction(userChange)}</td>");
                        report.AppendLine($"<td>{ruleChangeDisplayHtml.DisplayName(userChange)}</td>");
                        report.AppendLine($"<td>{ruleChangeDisplayHtml.DisplayComment(userChange)}</td>");
                        report.AppendLine("</tr>");
                    }
                }
                else
                {
                    report.AppendLine("<tr>");
                    report.AppendLine($"<td colspan=\"{ColumnCount}\">{userConfig.GetText("no_changes_found")}</td>");
                    report.AppendLine("</tr>");
                }
                report.AppendLine("</table>");
                report.AppendLine("<hr>");
            }
        }

        public override string ExportToJson()
        {
            if (ReportType.IsResolvedReport() || ReportType.IsChangeReport())
            {
                return ExportResolvedChangesToJson();
            }
            else
            {
                return "";
            }
        }

        private string ExportResolvedChangesToJson()
        {
            RuleChangeDisplayJson ruleChangeDisplayJson = new(userConfig);
            ruleChangeDisplayJson.SetLabelPresence(RuleDisplayBase.RuleChangesOf(ReportData.ManagementData));
            JObject report = ParseJsonObjectFragment(DisplayReportHeaderJson());
            JArray managements = [];
            foreach (var management in ReportData.ManagementData.Where(mgt => !mgt.Ignore))
            {
                JObject managementReport = new()
                {
                    ["rule changes"] = BuildRuleChangeArrayJson(management, ruleChangeDisplayJson)
                };

                if (IncludeObjects)
                {
                    AddOptionalArray(managementReport, "Network Object changes", BuildObjectChangeArrayJson(management, ruleChangeDisplayJson));
                    AddOptionalArray(managementReport, "Service Object changes", BuildServiceChangeArrayJson(management, ruleChangeDisplayJson));
                    AddOptionalArray(managementReport, "User Object changes", BuildUserChangeArrayJson(management, ruleChangeDisplayJson));
                }
                managements.Add(new JObject
                {
                    [management.Name] = managementReport
                });
            }

            report["managements"] = managements;
            return report.ToString(Formatting.Indented);
        }

        private static void AddOptionalArray(JObject target, string propertyName, JArray values)
        {
            if (values.Count > 0)
            {
                target[propertyName] = values;
            }
        }

        private static JObject BuildJsonObject(Action<StringBuilder> appendProperties)
        {
            StringBuilder properties = new();
            appendProperties(properties);
            return ParseJsonObjectFragment(properties.ToString());
        }

        private static JObject ParseJsonObjectFragment(string jsonFragment)
        {
            string trimmedFragment = jsonFragment.Trim().TrimEnd(',');
            return string.IsNullOrEmpty(trimmedFragment) ? [] : JObject.Parse($"{{{trimmedFragment}}}");
        }

        private JArray BuildRuleChangeArrayJson(ManagementReport management, RuleChangeDisplayJson ruleChangeDisplayJson)
        {
            JArray changes = [];
            if (management.RuleChanges != null && management.RuleChanges.Length > 0)
            {
                foreach (var ruleChange in management.RuleChanges)
                {
                    changes.Add(BuildJsonObject(sb =>
                    {
                        sb.Append(ruleChangeDisplayJson.DisplayChangeTime(ruleChange));
                        sb.Append(ruleChangeDisplayJson.DisplayChangeAction(ruleChange));
                        sb.Append(ruleChangeDisplayJson.DisplayName(ruleChange));
                        sb.Append(ruleChangeDisplayJson.DisplayRuleLabels(ruleChange));
                        sb.Append(ruleChangeDisplayJson.DisplaySourceZones(ruleChange));
                        sb.Append(ruleChangeDisplayJson.DisplaySourceNegated(ruleChange));
                        sb.Append(ruleChangeDisplayJson.DisplaySource(ruleChange, ReportType));
                        sb.Append(ruleChangeDisplayJson.DisplaySourceLabels(ruleChange));
                        sb.Append(ruleChangeDisplayJson.DisplayDestinationZones(ruleChange));
                        sb.Append(ruleChangeDisplayJson.DisplayDestinationNegated(ruleChange));
                        sb.Append(ruleChangeDisplayJson.DisplayDestination(ruleChange, ReportType));
                        sb.Append(ruleChangeDisplayJson.DisplayDestinationLabels(ruleChange));
                        sb.Append(ruleChangeDisplayJson.DisplayServiceNegated(ruleChange));
                        sb.Append(ruleChangeDisplayJson.DisplayServices(ruleChange, ReportType));
                        AppendTranslatedRuleChangeJson(sb, ruleChange, ruleChangeDisplayJson);
                        sb.Append(ruleChangeDisplayJson.DisplayAction(ruleChange));
                        sb.Append(ruleChangeDisplayJson.DisplayTrack(ruleChange));
                        sb.Append(ruleChangeDisplayJson.DisplayEnabled(ruleChange));
                        sb.Append(ruleChangeDisplayJson.DisplayEnforcingGateways(ruleChange));
                        sb.Append(ruleChangeDisplayJson.DisplayUid(ruleChange));
                        sb.Append(ruleChangeDisplayJson.DisplayComment(ruleChange));
                    }));
                }
            }
            return changes;
        }

        /// <summary>
        /// Appends the translated source, destination and services of a NAT rule change; other change reports have no such properties.
        /// </summary>
        /// <param name="properties">JSON properties of the rule change the translated part is appended to.</param>
        /// <param name="ruleChange">Displayed rule change.</param>
        /// <param name="ruleChangeDisplayJson">Json display helper.</param>
        private void AppendTranslatedRuleChangeJson(StringBuilder properties, RuleChange ruleChange, RuleChangeDisplayJson ruleChangeDisplayJson)
        {
            if (ReportType != ReportType.NatChanges)
            {
                return;
            }
            properties.Append(ruleChangeDisplayJson.DisplayTranslatedSource(ruleChange, ReportType));
            properties.Append(ruleChangeDisplayJson.DisplayTranslatedDestination(ruleChange, ReportType));
            properties.Append(ruleChangeDisplayJson.DisplayTranslatedServices(ruleChange, ReportType));
        }

        private static JArray BuildObjectChangeArrayJson(ManagementReport management, RuleChangeDisplayJson ruleChangeDisplayJson)
        {
            JArray changes = [];
            if (management.ObjectChanges != null && management.ObjectChanges.Length > 0)
            {
                foreach (var objectChange in management.ObjectChanges)
                {
                    changes.Add(BuildJsonObject(sb =>
                    {
                        sb.Append(ruleChangeDisplayJson.DisplayChangeTime(objectChange));
                        sb.Append(ruleChangeDisplayJson.DisplayChangeAction(objectChange));
                        sb.Append(ruleChangeDisplayJson.DisplayName(objectChange));
                        sb.Append(ruleChangeDisplayJson.DisplayObjectType(objectChange));
                        sb.Append(ruleChangeDisplayJson.DisplayObjectIP(objectChange));
                        sb.Append(ruleChangeDisplayJson.DisplayObjectMemberNames(objectChange));
                        sb.Append(ruleChangeDisplayJson.DisplayUid(objectChange));
                        sb.Append(ruleChangeDisplayJson.DisplayComment(objectChange));
                    }));
                }
            }
            return changes;
        }

        private static JArray BuildServiceChangeArrayJson(ManagementReport management, RuleChangeDisplayJson ruleChangeDisplayJson)
        {
            JArray changes = [];
            if (management.ServiceChanges != null && management.ServiceChanges.Length > 0)
            {
                foreach (var serviceChange in management.ServiceChanges)
                {
                    changes.Add(BuildJsonObject(sb =>
                    {
                        sb.Append(ruleChangeDisplayJson.DisplayChangeTime(serviceChange));
                        sb.Append(ruleChangeDisplayJson.DisplayChangeAction(serviceChange));
                        sb.Append(ruleChangeDisplayJson.DisplayName(serviceChange));
                        sb.Append(ruleChangeDisplayJson.DisplayObjectType(serviceChange));
                        sb.Append(ruleChangeDisplayJson.DisplayServiceProtocol(serviceChange));
                        sb.Append(ruleChangeDisplayJson.DisplayServicePort(serviceChange));
                        sb.Append(ruleChangeDisplayJson.DisplayObjectMemberNames(serviceChange));
                        sb.Append(ruleChangeDisplayJson.DisplayUid(serviceChange));
                        sb.Append(ruleChangeDisplayJson.DisplayComment(serviceChange));
                    }));
                }
            }
            return changes;
        }

        private static JArray BuildUserChangeArrayJson(ManagementReport management, RuleChangeDisplayJson ruleChangeDisplayJson)
        {
            JArray changes = [];
            if (management.UserChanges != null && management.UserChanges.Length > 0)
            {
                foreach (var userChange in management.UserChanges)
                {
                    changes.Add(BuildJsonObject(sb =>
                    {
                        sb.Append(ruleChangeDisplayJson.DisplayChangeTime(userChange));
                        sb.Append(ruleChangeDisplayJson.DisplayChangeAction(userChange));
                        sb.Append(ruleChangeDisplayJson.DisplayName(userChange));
                        sb.Append(ruleChangeDisplayJson.DisplayComment(userChange));
                    }));
                }
            }
            return changes;
        }
    }
}
