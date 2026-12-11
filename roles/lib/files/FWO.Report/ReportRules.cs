using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Basics.Enums;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Report;
using FWO.Encoders;
using FWO.Services.RuleTreeBuilder;
using FWO.Logging;
using FWO.Report.Filter;
using FWO.Ui.Display;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using System.Diagnostics;
using System.Globalization;
using Rule = FWO.Data.Rule;

namespace FWO.Report
{
    public class ReportRules(DynGraphqlQuery query, UserConfig userConfig, ReportType reportType, IRuleTreeBuilder? ruleTreeBuilder = null) : ReportDevicesBase(query, userConfig, reportType)
    {
        /// <summary>Checks the selected management rulebases when the Rules report uses management view.</summary>
        public override bool NoRuleFound()
        {
            if (!Query.ManagementRulebaseView)
                return base.NoRuleFound();

            return !ReportData.ManagementData.Any(management => management.ContainsRulebaseRules());
        }

        private const int ColumnCount = 14;
        private static readonly JsonSerializerOptions IndentedJsonSerializerOptions = new() { WriteIndented = true };
        protected bool UseAdditionalFilter = false;

        /// <summary>
        /// Flattened real rules (non-header) for each device in each management, used for export and JSON output.
        /// </summary>
        private readonly Dictionary<(int deviceId, int managementId), Rule[]> _rulesCache = [];

        private readonly IRuleTreeBuilder? ruleTreeBuilderFromScope = ruleTreeBuilder;

        /// <summary>
        /// The <see cref="IRuleTreeBuilder"/> actually used to build the rule trees in <see cref="TryBuildRuleTree"/>
        /// (either the scoped instance passed to the constructor, or one resolved from DI). Subclasses use this
        /// to read the header-inclusive flattened rules straight from the builder's own cache instead of retaining
        /// a second copy of the rule arrays (see <see cref="GetAllRulesOfGateway"/>).
        /// </summary>
        protected IRuleTreeBuilder? UsedRuleTreeBuilder { get; private set; }

        public override async Task Generate(int elementsPerFetch, ApiConnection apiConnection, Func<ReportData, Task> callback, CancellationToken ct)
        {
            Log.WriteDebug("Generate Rules Report", "Generating report...");

            // Prepare execution time logging

            Stopwatch totalStopwatch = Stopwatch.StartNew();
            Stopwatch phaseStopwatch = Stopwatch.StartNew();

            if ((ReportType == ReportType.Rules || ReportType == ReportType.NatRules)
                && !string.IsNullOrWhiteSpace(Query.StandardRulesStructureQuery) && !string.IsNullOrWhiteSpace(Query.StandardRulesPageQuery))
            {
                await GenerateStandardRulesReport(elementsPerFetch, apiConnection, callback, phaseStopwatch, totalStopwatch, ct);
                return;
            }

            // Initial fetch

            Query.QueryVariables[QueryVar.Limit] = elementsPerFetch;
            Query.QueryVariables[QueryVar.Offset] = 0;
            bool keepFetching = true;

            List<ManagementReport> managementsWithRelevantImportId = await GetRelevantImportIds(apiConnection);
            ReportData.ManagementData = [];
            foreach (var management in managementsWithRelevantImportId)
            {
                SetMgtQueryVars(management);    // this includes mgm_id AND relevant import ID!
                List<ManagementReport> result = await apiConnection.SendQueryAsync<List<ManagementReport>>(Query.FullQuery, Query.QueryVariables);
                ManagementReport managementReport = result[0];
                managementReport.Import = management.Import;
                ScopeToSelectedRulebasesIfRequired(managementReport);
                ReportData.ManagementData.Add(managementReport);
            }

            await LogExecutionTime(phaseStopwatch, "Initial fetch", true);

            // Fill report data

            while (keepFetching)
            {
                if (ct.IsCancellationRequested)
                {
                    Log.WriteDebug("Generate Rules Report", "Task cancelled");
                    ct.ThrowIfCancellationRequested();
                }
                keepFetching = false;
                Query.QueryVariables[QueryVar.Offset] = (int)Query.QueryVariables[QueryVar.Offset] + elementsPerFetch;
                foreach (var management in managementsWithRelevantImportId)
                {
                    SetMgtQueryVars(management);
                    ManagementReport? mgtToFill = ReportData.ManagementData.FirstOrDefault(m => m.Id == management.Id);
                    if (mgtToFill != null)
                    {
                        (bool newObjects, Dictionary<string, int> maxAddedCounts) = mgtToFill.Merge((await apiConnection.SendQueryAsync<List<ManagementReport>>(Query.FullQuery, Query.QueryVariables))[0]);
                        // new objects might have been added, but if none reached the limit of elementsPerFetch, we can stop fetching
                        keepFetching = newObjects && maxAddedCounts["Rules"] >= elementsPerFetch; // limit is only set on rules for rule report query
                    }
                }
                await callback(ReportData);
            }

            await LogExecutionTime(phaseStopwatch, "Filling report data", true);

            if (!ReportType.IsRulebaseReport())
            {
                TryBuildRuleTree();
            }

            await LogExecutionTime(phaseStopwatch, "Building rule tree", false);
            await LogExecutionTime(totalStopwatch, "Generating Rules Report", false);
        }

        /// <summary>
        /// Generates standard Rules reports by fetching the static rulebase graph once and paging rules flat by management.
        /// </summary>
        private async Task GenerateStandardRulesReport(int elementsPerFetch, ApiConnection apiConnection, Func<ReportData, Task> callback,
            Stopwatch phaseStopwatch, Stopwatch totalStopwatch, CancellationToken ct)
        {
            Query.QueryVariables[QueryVar.Limit] = elementsPerFetch;
            Query.QueryVariables[QueryVar.Offset] = 0;

            List<ManagementReport> managementsWithRelevantImportId = await GetRelevantImportIds(apiConnection);
            ReportData.ManagementData = [];
            foreach (ManagementReport management in managementsWithRelevantImportId)
            {
                ct.ThrowIfCancellationRequested();
                SetMgtQueryVars(management);
                Dictionary<string, object> structureQueryVariables = StandardRulesQueryVariables.BuildStructureQueryVariables(Query.StandardRulesStructureQuery, Query.QueryVariables);
                List<ManagementReport> result = await apiConnection.SendQueryAsync<List<ManagementReport>>(Query.StandardRulesStructureQuery, structureQueryVariables);
                if (result.Count == 0)
                {
                    continue;
                }
                ManagementReport managementReport = result[0];
                managementReport.Import = management.Import;
                ScopeToSelectedRulebasesIfRequired(managementReport);
                ReportData.ManagementData.Add(managementReport);
            }

            await LogExecutionTime(phaseStopwatch, "Initial structure fetch", true);

            foreach (ManagementReport management in managementsWithRelevantImportId)
            {
                ct.ThrowIfCancellationRequested();
                SetMgtQueryVars(management);
                Query.QueryVariables[QueryVar.Offset] = 0;

                ManagementReport? managementReport = ReportData.ManagementData.FirstOrDefault(report => report.Id == management.Id);
                if (managementReport == null)
                {
                    continue;
                }

                int[] scopedRulebaseIds = Query.ManagementRulebaseView
                    ? [.. managementReport.Rulebases.Select(rulebase => rulebase.Id)]
                    : GetRulebaseIdsForSelectedDevices(managementReport);
                if (scopedRulebaseIds.Length == 0)
                {
                    Log.WriteDebug("Generate Rules Report", $"Skipping rule paging: management={management.Id}, scopedRulebases=0");
                    continue;
                }
                Query.QueryVariables[QueryVar.RulebaseIds] = scopedRulebaseIds;

                bool keepFetching = true;
                while (keepFetching)
                {
                    ct.ThrowIfCancellationRequested();

                    List<Rule> rules = await apiConnection.SendQueryAsync<List<Rule>>(Query.StandardRulesPageQuery, Query.QueryVariables);
                    RuleAttachCounts attachCounts = AttachRulesToRulebases(managementReport, rules);
                    keepFetching = rules.Count >= elementsPerFetch;
                    Query.QueryVariables[QueryVar.Offset] = (int)Query.QueryVariables[QueryVar.Offset] + elementsPerFetch;
                    await callback(ReportData);
                }
            }

            await LogExecutionTime(phaseStopwatch, "Filling report data", true);

            TryBuildRuleTree();

            await LogExecutionTime(phaseStopwatch, "Building rule tree", false);
            await LogExecutionTime(totalStopwatch, "Generating Rules Report", false);
        }

        /// <summary>
        /// Restricts the management report to the selected rulebase chains when the Rules report uses management view.
        /// </summary>
        private void ScopeToSelectedRulebasesIfRequired(ManagementReport managementReport)
        {
            if (Query.ManagementRulebaseView)
            {
                RulebaseChainScope.ScopeToSelectedRulebases(managementReport, Query.SelectedRulebaseIds);
            }
        }

        /// <summary>
        /// Collects the rulebases reachable from the selected devices' active rulebase links.
        /// </summary>
        internal static int[] GetRulebaseIdsForSelectedDevices(ManagementReport managementReport)
        {
            HashSet<int> knownRulebaseIds = [.. managementReport.Rulebases.Select(rulebase => rulebase.Id)];

            return [.. managementReport.Devices
                .SelectMany(device => device.RulebaseLinks ?? [])
                .SelectMany(link => new[] { link.NextRulebaseId, link.FromRulebaseId ?? 0 })
                .Where(rulebaseId => rulebaseId > 0 && knownRulebaseIds.Contains(rulebaseId))
                .Distinct()
                .OrderBy(rulebaseId => rulebaseId)];
        }

        internal readonly record struct RuleAttachCounts(int Attached, int Skipped);

        /// <summary>
        /// Appends a flat page of rules to the matching rulebase shells already present in the management report.
        /// </summary>
        internal static RuleAttachCounts AttachRulesToRulebases(ManagementReport managementReport, List<Rule> rules)
        {
            if (rules.Count == 0)
            {
                return new RuleAttachCounts(0, 0);
            }

            Dictionary<int, List<Rule>> rulesByRulebaseId = rules
                .GroupBy(rule => rule.RulebaseId)
                .ToDictionary(group => group.Key, group => group.ToList());

            int attachedRules = 0;
            foreach (RulebaseReport rulebase in managementReport.Rulebases)
            {
                if (!rulesByRulebaseId.TryGetValue(rulebase.Id, out List<Rule>? rulebaseRules))
                {
                    continue;
                }

                if (rulebase.Rules.Length == 0)
                {
                    rulebase.Rules = [.. rulebaseRules];
                    attachedRules += rulebaseRules.Count;
                    continue;
                }

                int originalLength = rulebase.Rules.Length;
                Rule[] existingRules = rulebase.Rules;
                Array.Resize(ref existingRules, originalLength + rulebaseRules.Count);
                rulebaseRules.CopyTo(existingRules, originalLength);
                rulebase.Rules = existingRules;
                attachedRules += rulebaseRules.Count;
            }

            return new RuleAttachCounts(attachedRules, rules.Count - attachedRules);
        }

        private static Task LogExecutionTime(Stopwatch stopwatch, string phaseName, bool reset)
        {
            stopwatch.Stop();
            TimeSpan elapsed = stopwatch.Elapsed;
            Log.WriteDebug("Generate Rules Report", $"{phaseName} completed. Execution times: {double.Round(elapsed.TotalMilliseconds)} milliseconds");

            if (reset)
            {
                stopwatch.Reset();
                stopwatch.Start();
            }

            return Task.CompletedTask;
        }

        protected void TryBuildRuleTree()
        {
            // Use scoped IRuleTreeBuilder from the caller when available

            IRuleTreeBuilder? scopedRuleTreeBuilder = ruleTreeBuilderFromScope;

            if (scopedRuleTreeBuilder == null && Services.ServiceProvider.Services == null)
            {
                Log.WriteError("Generate Rules Report", "Cannot build rule tree: IServiceProvider not set and no scoped IRuleTreeBuilder provided");
                return;
            }

            if (scopedRuleTreeBuilder == null)
            {
                try
                {
                    scopedRuleTreeBuilder = Services.ServiceProvider.Services!.GetRequiredService<IRuleTreeBuilder>();
                }
                catch (InvalidOperationException exception)
                {
                    Log.WriteError("Generate Rules Report", "Cannot build rule tree: scoped IRuleTreeBuilder must be provided by the caller", exception);
                    return;
                }
            }

            if (scopedRuleTreeBuilder == null)
            {
                Log.WriteError("Generate Rules Report", "Cannot build rule tree: IRuleTreeBuilder service not found");
                return;
            }

            // Build rule tree for each device in each management

            scopedRuleTreeBuilder.ClearCachedRuleTrees();
            _rulesCache.Clear();
            UsedRuleTreeBuilder = scopedRuleTreeBuilder;

            int ruleCount = 0;

            foreach (ManagementReport managementReport in ReportData.ManagementData)
            {
                foreach (DeviceReport deviceReport in managementReport.Devices)
                {
                    bool suppressEmptyHeaders = ReportType == ReportType.NatRules || !string.IsNullOrWhiteSpace(Query.RawFilter);
                    HashSet<int>? referencedRulebaseIds = deviceReport.ReferencedRulebaseTreeIds.Count > 0 ? [.. deviceReport.ReferencedRulebaseTreeIds.Keys] : null;
                    List<Rule> allRules = scopedRuleTreeBuilder.BuildRuleTree(managementReport.Rulebases, deviceReport.RulebaseLinks, managementReport.Id, deviceReport.Id,
                        suppressEmptyHeaders, referencedRulebaseIds);
                    ApplyPreferredCollapseState(scopedRuleTreeBuilder, managementReport.Id, deviceReport.Id);

                    Rule[] rulesArray = GetRealRulesForExport(allRules);
                    _rulesCache[(deviceReport.Id, managementReport.Id)] = rulesArray;

                    // Add all rule ids to ReportedRuleIds of management, that are not already in that list

                    managementReport.ReportedRuleIds.AddRange(
                        rulesArray.Select(r => r.Id).Except(managementReport.ReportedRuleIds)
                    );

                    ruleCount += rulesArray.Length;
                }
            }

            ReportData.ElementsCount = ruleCount;
        }

        /// <summary>
        /// Applies the user's preferred initial collapse state to the generated rule tree.
        /// </summary>
        private void ApplyPreferredCollapseState(IRuleTreeBuilder scopedRuleTreeBuilder, int managementId, int deviceId)
        {
            if (!scopedRuleTreeBuilder.RuleTreeCache.TryGetValue((managementId, deviceId), out RuleTreeItem? ruleTree))
            {
                return;
            }

            switch (userConfig.ReportingPersonalPreferredCollapseState)
            {
                case PreferredCollapseState.Collapsed:
                    RuleTreeItem.SetExpandedRecursively(ruleTree, false);
                    break;
                case PreferredCollapseState.Expanded:
                    RuleTreeItem.SetExpandedRecursively(ruleTree, true);
                    break;
                case PreferredCollapseState.Intermediate:
                default:
                    break;
            }
        }

        /// <summary>
        /// Filters the flattened tree result down to the real (non-header) rules that exports operate on.
        /// </summary>
        private static Rule[] GetRealRulesForExport(IEnumerable<Rule> flattenedRules)
        {
            return [.. flattenedRules.Where(rule => string.IsNullOrEmpty(rule.SectionHeader))];
        }

        protected virtual void SetMgtQueryVars(ManagementReport management)
        {
            Query.QueryVariables[QueryVar.MgmId] = new[] { management.Id };
            Query.QueryVariables[QueryVar.ImportIdStart] = management.RelevantImportId ?? -1;
            Query.QueryVariables[QueryVar.ImportIdEnd] = management.RelevantImportId ?? -1;
        }

        public override async Task<bool> GetObjectsInReport(int objectsPerFetch, ApiConnection apiConnection, Func<ReportData, Task> callback) // to be called when exporting
        {
            bool gotAllObjects = true; //whether the fetch count limit was reached during fetching

            if (!GotObjectsInReport)
            {
                foreach (var managementReport in ReportData.ManagementData.Where(x => x.Import.ImportAggregate.ImportAggregateMax.RelevantImportId is not null))
                {
                    // set query variables for object query
                    var objQueryVariables = new Dictionary<string, object>
                    {
                        { QueryVar.MgmIds, managementReport.Id },
                        { QueryVar.Limit, objectsPerFetch },
                        { QueryVar.Offset, 0 },
                    };

                    // get objects for this management in the current report
                    gotAllObjects &= await GetObjectsForManagementInReport(objQueryVariables, ObjCategory.all, int.MaxValue, apiConnection, callback);
                }
                GotObjectsInReport = true;
            }

            return gotAllObjects;
        }

        public override async Task<bool> GetObjectsForManagementInReport(Dictionary<string, object> objQueryVariables, ObjCategory objects, int maxFetchCycles, ApiConnection apiConnection, Func<ReportData, Task> callback)
        {
            if (!objQueryVariables.ContainsKey(QueryVar.MgmIds) || !objQueryVariables.ContainsKey(QueryVar.Limit) || !objQueryVariables.ContainsKey(QueryVar.Offset))
                throw new ArgumentException("Given objQueryVariables dictionary does not contain variable for management id, limit or offset");

            int mid = (int)objQueryVariables.GetValueOrDefault(QueryVar.MgmIds)!;
            ManagementReport managementReport = ReportData.ManagementData.FirstOrDefault(m => m.Id == mid) ?? throw new ArgumentException("Given management id does not exist for this report");

            if (managementReport.ReportedRuleIds.Count == 0)
            {
                managementReport.ReportedRuleIds.AddRange(managementReport.GetAllRuleIds());
            }
            Dictionary<string, object> fetchQueryVariables = new(objQueryVariables)
            {
                [QueryVar.RuleIds] = "{" + string.Join(", ", managementReport.ReportedRuleIds) + "}",
            };

            if (!fetchQueryVariables.ContainsKey(QueryVar.ImportIdStart))
            {
                fetchQueryVariables.Add(QueryVar.ImportIdStart, managementReport.Import.ImportAggregate.ImportAggregateMax.RelevantImportId!);
            }
            if (!fetchQueryVariables.ContainsKey(QueryVar.ImportIdEnd))
            {
                fetchQueryVariables.Add(QueryVar.ImportIdEnd, managementReport.Import.ImportAggregate.ImportAggregateMax.RelevantImportId!);
            }

            string getObjQuery = GetQuery(objects);
            bool keepFetching = true;
            int fetchCount = 0;
            int elementsPerFetch = (int)fetchQueryVariables.GetValueOrDefault(QueryVar.Limit)!;
            ManagementReport filteredObjects;
            ManagementReport allFilteredObjects = new();
            while (keepFetching && ++fetchCount <= maxFetchCycles)
            {
                filteredObjects = (await apiConnection.SendQueryAsync<List<ManagementReport>>(getObjQuery, fetchQueryVariables))[0];

                if (fetchCount == 1)
                {
                    allFilteredObjects = filteredObjects;
                    keepFetching = GetFetchedObjectCounts(filteredObjects, objects).Any(count => count >= elementsPerFetch);
                }
                else
                {
                    (bool newObjects, Dictionary<string, int> maxAddedCounts) = allFilteredObjects.Merge(filteredObjects);
                    keepFetching = newObjects && maxAddedCounts.Values.Any(v => v >= elementsPerFetch);
                }

                FillReport(allFilteredObjects, managementReport, objects);

                fetchQueryVariables[QueryVar.Offset] = (int)fetchQueryVariables[QueryVar.Offset] + elementsPerFetch;

                await callback(ReportData);
            }

            Log.WriteDebug("Lazy Fetch", $"Fetched sidebar objects in {fetchCount - 1} cycle(s) ({elementsPerFetch} at a time)");

            return fetchCount <= maxFetchCycles;
        }

        private static IEnumerable<int> GetFetchedObjectCounts(ManagementReport filteredObjects, ObjCategory objects)
        {
            if (objects == ObjCategory.all || objects == ObjCategory.nobj)
            {
                yield return filteredObjects.ReportObjects.Length;
            }
            if (objects == ObjCategory.all || objects == ObjCategory.nsrv)
            {
                yield return filteredObjects.ReportServices.Length;
            }
            if (objects == ObjCategory.all || objects == ObjCategory.user)
            {
                yield return filteredObjects.ReportUsers.Length;
            }
        }

        private void FillReport(ManagementReport allFilteredObjects, ManagementReport managementReport, ObjCategory objects)
        {
            if (UseAdditionalFilter)
            {
                AdditionalFilter(allFilteredObjects, managementReport.RelevantObjectIds);
            }

            if (objects == ObjCategory.all || objects == ObjCategory.nobj)
            {
                managementReport.ReportObjects = allFilteredObjects.ReportObjects;
            }
            if (objects == ObjCategory.all || objects == ObjCategory.nsrv)
            {
                managementReport.ReportServices = allFilteredObjects.ReportServices;
            }
            if (objects == ObjCategory.all || objects == ObjCategory.user)
            {
                managementReport.ReportUsers = allFilteredObjects.ReportUsers;
            }
        }

        private static string GetQuery(ObjCategory objects)
        {
            return objects switch
            {
                ObjCategory.all => ObjectQueries.getReportFilteredObjectDetails,
                ObjCategory.nobj => ObjectQueries.getReportFilteredNetworkObjectDetails,
                ObjCategory.nsrv => ObjectQueries.getReportFilteredNetworkServiceDetails,
                ObjCategory.user => ObjectQueries.getReportFilteredUserDetails,
                _ => "",
            };
        }

        private static void AdditionalFilter(ManagementReport mgt, List<long> relevantObjectIds)
        {
            mgt.ReportObjects = [.. mgt.ReportObjects.Where(o => relevantObjectIds.Contains(o.Id))];
        }

        public static Rule[] GetRulesByRulebaseId(int rulebaseId, ManagementReport managementReport)
        {
            Rule[]? rules = managementReport.Rulebases.FirstOrDefault(rb => rb.Id == rulebaseId)?.Rules;
            if (rules != null)
            {
                return rules;
            }
            return [];
        }

        public static Rule[] GetInitialRulesOfGateway(DeviceReport deviceReport, ManagementReport managementReport)
        {
            int? initialRulebaseId = deviceReport.GetInitialRulebaseId(managementReport);
            if (initialRulebaseId != null)
            {
                Rule[]? rules = GetRulesByRulebaseId((int)initialRulebaseId, managementReport);
                if (rules != null)
                {
                    return rules;
                }
            }
            return [];
        }

        public static Rule[] GetAllRulesOfGateway(DeviceReport deviceReport, ManagementReport managementReport, IRuleTreeBuilder ruleTreeBuilder)
        {
            if (ruleTreeBuilder.RuleTreeCache.TryGetValue((managementReport.Id, deviceReport.Id), out RuleTreeItem? ruleTreeFromCache))
            {
                return ruleTreeBuilder.FlattenedRules[ruleTreeFromCache];
            }
            else
            {
                return [];
            }
        }

        public override string SetDescription()
        {
            if (Query.ManagementRulebaseView)
            {
                List<ManagementReport> reportedManagements = [.. ReportData.ManagementData.Where(management => !management.Ignore)];
                int managementCount = reportedManagements.Count(management => management.ContainsRulebaseRules());
                int ruleCount = reportedManagements.Sum(management => management.CountRulebaseRules());
                return $"{managementCount} {userConfig.GetText("managements")}, {ruleCount} {userConfig.GetText("rules")}";
            }

            int managementCounter = 0;
            int deviceCounter = 0;
            int ruleCounter = 0;
            foreach (var mgt in ReportData.ManagementData.Where(mgt => !mgt.Ignore && mgt.Devices != null && mgt.ContainsRules()))
            {
                managementCounter++;
                foreach (var device in mgt.Devices.Where(dev => dev.ContainsRules()))
                {
                    deviceCounter++;
                    // use the cached rules count, relying on the fact that the rule tree has already been built and cached
                    ruleCounter += _rulesCache.TryGetValue((device.Id, mgt.Id), out Rule[]? cachedRules) ? cachedRules.Length : 0;
                }
            }
            return $"{managementCounter} {userConfig.GetText("managements")}, {deviceCounter} {userConfig.GetText("gateways")}, {ruleCounter} {userConfig.GetText("rules")}";
        }

        public override string ExportToCsv()
        {
            if (!ReportType.IsResolvedReport())
            {
                throw new NotImplementedException();
            }
            StringBuilder report = new();
            RuleDisplayCsv ruleDisplayCsv = new(userConfig);
            ruleDisplayCsv.SetLabelPresence(_rulesCache.Values.SelectMany(rules => rules));

            report.Append(DisplayReportHeaderCsv());
            report.AppendLine(
                $"\"management-name\",\"device-name\",\"rule-number\",\"rule-name\",{ruleDisplayCsv.DisplayRuleLabelsCsvHeader()}\"source-zone\",\"source\",{ruleDisplayCsv.DisplaySourceLabelsCsvHeader()}\"destination-zone\",\"destination\",{ruleDisplayCsv.DisplayDestinationLabelsCsvHeader()}\"service\",\"action\",\"track\",\"rule-enabled\",\"rule-uid\",\"rule-comment\",\"last-modified\"");

            var managementReports = ReportData.ManagementData.Where(mgt => !mgt.Ignore && Array.Exists(mgt.Devices, device => device.ContainsRules()));
            foreach (var managementReport in managementReports)
            {
                foreach (var gateway in managementReport.Devices)
                {
                    if (!gateway.ContainsRules())
                    {
                        continue;
                    }

                    foreach (RuleTreeItem row in GetExportRows(managementReport, gateway))
                    {
                        if (IsHeaderRow(row))
                        {
                            report.AppendLine(ruleDisplayCsv.DisplayHeaderRowCsv(managementReport.Name, gateway.Name, row.Data.DisplayOrderNumberString, row.Data.SectionHeader));
                        }
                        else if (row.IsRulebaseReference)
                        {
                            report.AppendLine(ruleDisplayCsv.DisplayHeaderRowCsv(managementReport.Name, gateway.Name, "", GetRulebaseReferenceText(managementReport, gateway, row)));
                        }
                        else
                        {
                            report.AppendLine(GetRuleCsv(ruleDisplayCsv, managementReport.Name, gateway.Name, row.Data));
                        }
                    }
                }
            }
            return report.ToString();
        }

        private string GetRuleCsv(RuleDisplayCsv ruleDisplayCsv, string? managementName, string? gatewayName, Rule rule)
        {
            StringBuilder row = new();
            row.Append(ruleDisplayCsv.OutputCsv(managementName));
            row.Append(ruleDisplayCsv.OutputCsv(gatewayName));
            row.Append(ruleDisplayCsv.DisplayNumberCsv(rule));
            row.Append(ruleDisplayCsv.DisplayNameCsv(rule) + ruleDisplayCsv.DisplayRuleLabelsCsv(rule));
            row.Append(ruleDisplayCsv.DisplaySourceZoneCsv(rule));
            row.Append(ruleDisplayCsv.DisplaySourceCsv(rule, ReportType) + ruleDisplayCsv.DisplaySourceLabelsCsv(rule));
            row.Append(ruleDisplayCsv.DisplayDestinationZoneCsv(rule));
            row.Append(ruleDisplayCsv.DisplayDestinationCsv(rule, ReportType) + ruleDisplayCsv.DisplayDestinationLabelsCsv(rule));
            row.Append(ruleDisplayCsv.DisplayServicesCsv(rule, ReportType));
            row.Append(ruleDisplayCsv.DisplayActionCsv(rule));
            row.Append(ruleDisplayCsv.DisplayTrackCsv(rule));
            row.Append(ruleDisplayCsv.DisplayEnabledCsv(rule));
            row.Append(ruleDisplayCsv.DisplayUidCsv(rule));
            row.Append(ruleDisplayCsv.DisplayCommentCsv(rule));
            row.Append(ruleDisplayCsv.DisplayLastModifiedCsv(rule));
            return RuleDisplayBase.RemoveLastChars(row, 1).ToString();
        }

        /// <summary>
        /// Plain text of a reference row for csv and json: the rulebase name and the rule tree listing it completely.
        /// </summary>
        private string GetRulebaseReferenceText(ManagementReport managementReport, DeviceReport device, RuleTreeItem row)
        {
            return $"{row.Header} - {userConfig.GetText("rulebase_listed_above")}: {GetReferenceListingTreeName(managementReport, device, row)}";
        }

        public override string ExportToJson()
        {
            if (ReportType.IsResolvedReport())
            {
                // JSON code for resolved rules is stripped from all unneccessary balast, only containing the resolved rules
                // object tables are not needed as the objects within the rules fully describe the rules (no groups)
                return ExportResolvedRulesToJson();
            }
            else if (ReportType.IsRuleReport())
            {
                return System.Text.Json.JsonSerializer.Serialize(
                    ReportData.ManagementData.Where(mgt => !mgt.Ignore),
                    IndentedJsonSerializerOptions);
            }
            else
            {
                return "";
            }
        }

        private string ExportResolvedRulesToJson()
        {
            RuleDisplayJson ruleDisplayJson = new(userConfig);
            ruleDisplayJson.SetLabelPresence(_rulesCache.Values.SelectMany(rules => rules));

            return ExportToJson(
                hasItems: dev => dev.ContainsRules(),
                getItems: (dev, mgmt) => GetExportRows(mgmt, dev).Select(row => (Management: mgmt, Device: dev, Row: row)),
                renderItem: item => GetRowJson(ruleDisplayJson, item.Management, item.Device, item.Row),
                itemsPropertyName: "rules"
            );
        }

        /// <summary>
        /// Json object of one row of a rule tree: a header object for policies, layers, sections and rulebase references, else the rule.
        /// </summary>
        private string GetRowJson(RuleDisplayJson ruleDisplayJson, ManagementReport managementReport, DeviceReport device, RuleTreeItem row)
        {
            if (row.IsRulebaseReference)
            {
                return ruleDisplayJson.DisplayTreeHeaderJsonObject("rulebase reference", "", row.Header, GetReferenceListingTreeName(managementReport, device, row));
            }
            if (IsHeaderRow(row))
            {
                string headerType = row.IsOrderedLayerHeader ? "layer" : row.IsSectionHeader ? "section" : "policy";
                return ruleDisplayJson.DisplayTreeHeaderJsonObject(headerType, row.Data.DisplayOrderNumberString, row.Data.SectionHeader);
            }
            return ruleDisplayJson.DisplayRuleJsonObject(row.Data, ReportType);
        }

        public override string ExportToHtml()
        {
            StringBuilder report = new();
            int chapterNumber = 0;
            ConstructHtmlReport(ref report, ReportData.ManagementData, chapterNumber);
            return GenerateHtmlFrame(userConfig.GetText(ReportType.ToString()), Query.RawFilter, DateTime.Now, report);
        }

        public void ConstructHtmlReport(ref StringBuilder report, List<ManagementReport> managementData, int chapterNumber, int levelshift = 0)
        {
            RuleDisplayHtml ruleDisplayHtml = new(userConfig);
            ruleDisplayHtml.SetLabelPresence(RuleDisplayBase.RulesOf(managementData));
            Levelshift = levelshift;

            foreach (ManagementReport managementReport in managementData.Where(IsManagementWithReportedRules))
            {
                chapterNumber++;
                report.AppendLine(Headline(managementReport.Name, 3));
                report.AppendLine("<hr>");

                AppendRulesForManagementHtml(ref report, managementReport, chapterNumber, ruleDisplayHtml);

                // show all objects used in this management's rules
                AppendObjectsForManagementHtml(ref report, chapterNumber, managementReport);
            }
        }

        /// <summary>
        /// Checks whether a management is part of the report: not ignored and containing rules of its devices
        /// or, in management rulebases view, of its rulebases.
        /// </summary>
        private bool IsManagementWithReportedRules(ManagementReport managementReport)
        {
            return !managementReport.Ignore && managementReport.ContainsRules();
        }

        /// <summary>
        /// Appends the rules of a management grouped by rulebase (rulebase reports, management rulebases view) or by device.
        /// </summary>
        private void AppendRulesForManagementHtml(ref StringBuilder report, ManagementReport managementReport, int chapterNumber, RuleDisplayHtml ruleDisplayHtml)
        {
            if (ReportType.IsRulebaseReport())
            {
                foreach (var rulebase in managementReport.Rulebases)
                {
                    AppendRulesForRulebaseHtml(ref report, rulebase, chapterNumber, ruleDisplayHtml);
                }
                return;
            }

            foreach (var device in managementReport.Devices.Where(device => device.RulebaseLinks != null))
            {
                AppendRulesForDeviceHtml(ref report, managementReport, device, chapterNumber, ruleDisplayHtml);
            }
        }

        private void AppendRuleHeadlineHtml(ref StringBuilder report, RuleDisplayHtml labelDisplay)
        {
            report.AppendLine("<tr>");
            if (!ReportType.IsRulebaseReport())
            {
                report.AppendLine($"<th>{userConfig.GetText("number")}</th>");
            }
            if (ReportType == ReportType.Recertification)
            {
                report.AppendLine($"<th>{userConfig.GetText("next_recert_date")}</th>");
                report.AppendLine($"<th>{userConfig.GetText("owner")}</th>");
                report.AppendLine($"<th>{userConfig.GetText("ip_matches")}</th>");
                report.AppendLine($"<th>{userConfig.GetText("last_hit")}</th>");
                report.AppendLine("<th>LastModified</th>");
            }
            if (ReportType == ReportType.UnusedRules)
            {
                report.AppendLine($"<th>{userConfig.GetText("last_hit")}</th>");
                report.AppendLine("<th>LastModified</th>");
            }
            report.AppendLine($"<th>{userConfig.GetText("name")}</th>{labelDisplay.DisplayRuleLabelsHeader()}");
            report.AppendLine($"<th>{userConfig.GetText("source_zone")}</th>");
            report.AppendLine($"<th>{userConfig.GetText("source")}</th>{labelDisplay.DisplaySourceLabelsHeader()}");
            report.AppendLine($"<th>{userConfig.GetText("destination_zone")}</th>");
            report.AppendLine($"<th>{userConfig.GetText("destination")}</th>{labelDisplay.DisplayDestinationLabelsHeader()}");
            report.AppendLine($"<th>{userConfig.GetText("services")}</th>");
            report.AppendLine($"<th>{userConfig.GetText("action")}</th>");
            report.AppendLine($"<th>{userConfig.GetText("track")}</th>");
            report.AppendLine($"<th>{userConfig.GetText("enabled")}</th>");
            report.AppendLine($"<th>{userConfig.GetText("uid")}</th>");
            report.AppendLine($"<th>{userConfig.GetText("comment")}</th>");
            if (ReportType != ReportType.Recertification && ReportType != ReportType.UnusedRules)
            {
                report.AppendLine("<th>LastModified</th>");
            }
            report.AppendLine("</tr>");
        }

        private void AppendRulesForDeviceHtml(ref StringBuilder report, ManagementReport managementReport, DeviceReport device, int chapterNumber, RuleDisplayHtml ruleDisplayHtml)
        {
            if (device.ContainsRules())
            {
                report.AppendLine(Query.ManagementRulebaseView
                    ? Headline(device.Name, 4, DeviceReportExtensions.GetRuleTreeAnchorId(managementReport.Id, device.Id))
                    : Headline(device.Name, 4));
                report.AppendLine("<table>");
                AppendRuleHeadlineHtml(ref report, ruleDisplayHtml);

                foreach (RuleTreeItem row in GetExportRows(managementReport, device))
                {
                    if (IsHeaderRow(row))
                    {
                        report.AppendLine(RuleDisplayHtml.DisplaySectionHeader(row.Data, GetRuleTableColumnCount(ruleDisplayHtml)));
                    }
                    else if (row.IsRulebaseReference)
                    {
                        AppendRulebaseReferenceHtml(ref report, managementReport, device, row, ruleDisplayHtml.LabelColumnCount);
                    }
                    else
                    {
                        AppendRuleHtml(ref report, row.Data, chapterNumber, ruleDisplayHtml, GatewayHitContext.For(managementReport, device, row.Data, Query.ManagementRulebaseView));
                    }
                }
                report.AppendLine("</table>");
                report.AppendLine("<hr>");
            }
        }

        private void AppendRulesForRulebaseHtml(ref StringBuilder report, RulebaseReport rulebase, int chapterNumber, RuleDisplayHtml ruleDisplayHtml)
        {
            if (rulebase.Rules.Length > 0)
            {
                report.AppendLine(Headline(rulebase.Name, 4));
                report.AppendLine("<table>");
                AppendRuleHeadlineHtml(ref report, ruleDisplayHtml);
                foreach (var rule in rulebase.Rules)
                {
                    AppendRuleHtml(ref report, rule, chapterNumber, ruleDisplayHtml);
                }
                report.AppendLine("</table>");
                report.AppendLine("<hr>");
            }
        }

        /// <summary>
        /// Returns the complete rows of a rule tree for exports in display order, like the interactive report shows them
        /// fully expanded: policy, ordered layer and section headers, the real rules (including inline layers) and,
        /// in management rulebases view, the references to rulebases listed completely in another rule tree.
        /// Falls back to the real rules only if no rule tree was built, and to no rows if no rules are cached either.
        /// </summary>
        internal IReadOnlyList<RuleTreeItem> GetExportRows(ManagementReport managementReport, DeviceReport device)
        {
            if (UsedRuleTreeBuilder != null
                && UsedRuleTreeBuilder.RuleTreeCache.TryGetValue((managementReport.Id, device.Id), out RuleTreeItem? ruleTree))
            {
                return [.. ruleTree.ElementsFlat.Where(row => row.IsRule || row.IsRulebaseReference || IsHeaderRow(row))];
            }
            if (_rulesCache.TryGetValue((device.Id, managementReport.Id), out Rule[]? rules))
            {
                return [.. rules.Select(rule => new RuleTreeItem { Data = rule, IsRule = true })];
            }
            return [];
        }

        /// <summary>
        /// Checks whether a rule tree row is a policy, ordered layer or section header.
        /// </summary>
        internal static bool IsHeaderRow(RuleTreeItem row)
        {
            return row.IsOrderedLayerHeader || row.IsSectionHeader || row.IsPolicyHeader;
        }

        /// <summary>
        /// Returns the name of the rule tree that lists the rulebase of a reference row completely.
        /// </summary>
        internal static string GetReferenceListingTreeName(ManagementReport managementReport, DeviceReport device, RuleTreeItem row)
        {
            int listingTreeId = device.ReferencedRulebaseTreeIds.GetValueOrDefault(row.ReferencedRulebaseId);
            return managementReport.Devices.FirstOrDefault(tree => tree.Id == listingTreeId)?.Name ?? "";
        }

        /// <summary>
        /// Appends a row linking to the rule tree that lists the referenced rulebase completely.
        /// </summary>
        private void AppendRulebaseReferenceHtml(ref StringBuilder report, ManagementReport managementReport, DeviceReport device, RuleTreeItem row, int labelColumnCount)
        {
            int listingTreeId = device.ReferencedRulebaseTreeIds.GetValueOrDefault(row.ReferencedRulebaseId);
            string listingTreeName = GetReferenceListingTreeName(managementReport, device, row);
            string anchorId = DeviceReportExtensions.GetRuleTreeAnchorId(managementReport.Id, listingTreeId);
            report.AppendLine($"<tr><td colspan=\"{ColumnCount + labelColumnCount}\"><b>{HtmlOutputEncoder.EncodeText(row.Header)}</b> - {userConfig.GetText("rulebase_listed_above")}: "
                + $"<a href=\"#{anchorId}\">{HtmlOutputEncoder.EncodeText(listingTreeName)}</a></td></tr>");
        }

        private void AppendRuleHtml(ref StringBuilder report, Rule rule, int chapterNumber, RuleDisplayHtml ruleDisplayHtml, GatewayHitContext? gateway = null)
        {
            report.AppendLine("<tr>");
            if (!ReportType.IsRulebaseReport())
            {
                report.AppendLine($"<td>{rule.DisplayOrderNumberString}</td>");
            }
            if (ReportType == ReportType.Recertification)
            {
                report.AppendLine($"<td>{RuleDisplayHtml.DisplayNextRecert(rule.Metadata)}</td>");
                report.AppendLine($"<td>{RuleDisplayHtml.DisplayOwner(rule.Metadata)}</td>");
                report.AppendLine($"<td>{RuleDisplayHtml.DisplayRecertIpMatches(rule.Metadata)}</td>");
                report.AppendLine($"<td>{ruleDisplayHtml.DisplayLastHit(rule.Metadata, gateway)}</td>");
                report.AppendLine($"<td>{RuleDisplayBase.DisplayLastModified(rule)}</td>");
            }
            if (ReportType == ReportType.UnusedRules)
            {
                report.AppendLine($"<td>{ruleDisplayHtml.DisplayLastHit(rule.Metadata, gateway)}</td>");
                report.AppendLine($"<td>{RuleDisplayBase.DisplayLastModified(rule)}</td>");
            }
            report.AppendLine($"<td>{RuleDisplayHtml.DisplayName(rule)}</td>{ruleDisplayHtml.DisplayRuleLabelsCell(rule)}");
            report.AppendLine($"<td>{RuleDisplayBase.DisplaySourceZones(rule)}</td>");
            report.AppendLine($"<td>{ruleDisplayHtml.DisplaySource(rule, OutputLocation.export, ReportType, chapterNumber)}</td>{ruleDisplayHtml.DisplaySourceLabelsCell(rule)}");
            report.AppendLine($"<td>{RuleDisplayBase.DisplayDestinationZones(rule)}</td>");
            report.AppendLine($"<td>{ruleDisplayHtml.DisplayDestination(rule, OutputLocation.export, ReportType, chapterNumber)}</td>{ruleDisplayHtml.DisplayDestinationLabelsCell(rule)}");
            report.AppendLine($"<td>{ruleDisplayHtml.DisplayServices(rule, OutputLocation.export, ReportType, chapterNumber)}</td>");
            report.AppendLine($"<td>{RuleDisplayHtml.DisplayAction(rule)}</td>");
            report.AppendLine($"<td>{RuleDisplayHtml.DisplayTrack(rule)}</td>");
            report.AppendLine($"<td>{RuleDisplayBase.DisplayEnabled(rule, OutputLocation.export)}</td>");
            report.AppendLine($"<td>{RuleDisplayHtml.DisplayUid(rule)}</td>");
            report.AppendLine($"<td>{RuleDisplayHtml.DisplayComment(rule)}</td>");
            if (ReportType != ReportType.Recertification && ReportType != ReportType.UnusedRules)
            {
                report.AppendLine($"<td>{RuleDisplayBase.DisplayLastModified(rule)}</td>");
            }
            report.AppendLine("</tr>");
        }

        /// <summary>
        /// Number of columns of the html rule table of this report type, as written by <see cref="AppendRuleHeadlineHtml"/>.
        /// </summary>
        private int GetRuleTableColumnCount(RuleDisplayHtml labelDisplay)
        {
            // name, source zone, source, destination zone, destination, services, action, track, enabled, uid, comment
            int columnCount = 11 + labelDisplay.LabelColumnCount;
            if (!ReportType.IsRulebaseReport())
            {
                columnCount++; // number
            }
            columnCount += ReportType switch
            {
                ReportType.Recertification => 5, // next recert, owner, ip matches, last hit, last modified
                ReportType.UnusedRules => 2,     // last hit, last modified
                _ => 1                           // last modified
            };
            return columnCount;
        }

        private void AppendObjectsForManagementHtml(ref StringBuilder report, int chapterNumber, ManagementReport managementReport)
        {
            AppendNetworkObjectsForManagementHtml(ref report, chapterNumber, managementReport);
            AppendNetworkServicesForManagementHtml(ref report, chapterNumber, managementReport);
            AppendUsersForManagementHtml(ref report, chapterNumber, managementReport);
        }

        protected void AppendNetworkObjectsForManagementHtml(ref StringBuilder report, int chapterNumber, ManagementReport managementReport)
        {
            if (managementReport.ReportObjects != null && managementReport.ReportObjects.Length > 0 && !ReportType.IsResolvedReport())
            {
                report.AppendLine(Headline(userConfig.GetText("network_objects"), 4));
                report.AppendLine("<table>");
                report.AppendLine("<tr>");
                report.AppendLine($"<th>{userConfig.GetText("number")}</th>");
                report.AppendLine($"<th>{userConfig.GetText("name")}</th>");
                report.AppendLine($"<th>{userConfig.GetText("type")}</th>");
                report.AppendLine($"<th>{userConfig.GetText("ip_address")}</th>");
                report.AppendLine($"<th>{userConfig.GetText("members")}</th>");
                report.AppendLine($"<th>{userConfig.GetText("uid")}</th>");
                report.AppendLine($"<th>{userConfig.GetText("comment")}</th>");
                report.AppendLine("</tr>");
                int objNumber = 1;
                foreach (var nwobj in managementReport.ReportObjects)
                {
                    report.AppendLine($"<tr style=\"{(nwobj.Highlighted ? GlobalConst.kStyleHighlightedRed : "")}\">");
                    report.AppendLine($"<td>{objNumber++}</td>");
                    report.AppendLine($"<td><a name=\"{ObjCatString.NwObj}{chapterNumber}x{nwobj.Id}\">{HtmlOutputEncoder.EncodeText(nwobj.Name)}</a></td>");
                    report.AppendLine($"<td>{(nwobj.Type.Name != "" ? userConfig.GetText(nwobj.Type.Name) : "")}</td>");
                    report.AppendLine($"<td>{NwObjDisplay.DisplayIp(nwobj.IP, nwobj.IpEnd, nwobj.Type.Name)}</td>");
                    report.AppendLine(DisplayBase.MemberNamesAsHtml(nwobj.MemberNames));
                    report.AppendLine($"<td>{HtmlOutputEncoder.EncodeText(nwobj.Uid)}</td>");
                    report.AppendLine($"<td>{HtmlOutputEncoder.EncodeText(nwobj.Comment)}</td>");
                    report.AppendLine("</tr>");
                }
                report.AppendLine("</table>");
                report.AppendLine("<hr>");
            }
        }

        protected void AppendNetworkServicesForManagementHtml(ref StringBuilder report, int chapterNumber, ManagementReport managementReport)
        {
            if (managementReport.ReportServices != null && managementReport.ReportServices.Length > 0 && !ReportType.IsResolvedReport())
            {
                report.AppendLine(Headline(userConfig.GetText("network_services"), 4));
                report.AppendLine("<table>");
                report.AppendLine("<tr>");
                report.AppendLine($"<th>{userConfig.GetText("number")}</th>");
                report.AppendLine($"<th>{userConfig.GetText("name")}</th>");
                report.AppendLine($"<th>{userConfig.GetText("type")}</th>");
                report.AppendLine($"<th>{userConfig.GetText("protocol")}</th>");
                report.AppendLine($"<th>{userConfig.GetText("port")}</th>");
                report.AppendLine($"<th>{userConfig.GetText("members")}</th>");
                report.AppendLine($"<th>{userConfig.GetText("uid")}</th>");
                report.AppendLine($"<th>{userConfig.GetText("comment")}</th>");
                report.AppendLine("</tr>");
                int objNumber = 1;
                foreach (var svcobj in managementReport.ReportServices)
                {
                    AppendServiceForManagementHtml(ref report, chapterNumber, objNumber++, svcobj);
                }
                report.AppendLine("</table>");
                report.AppendLine("<hr>");
            }
        }

        private void AppendServiceForManagementHtml(ref StringBuilder report, int chapterNumber, int objNumber, NetworkService svcobj)
        {
            report.AppendLine("<tr>");
            report.AppendLine($"<td>{objNumber}</td>");
            report.AppendLine($"<td><a name=\"{ObjCatString.Svc}{chapterNumber}x{svcobj.Id}\">{HtmlOutputEncoder.EncodeText(svcobj.Name)}</a></td>");
            report.AppendLine($"<td>{(svcobj.Type.Name != "" ? userConfig.GetText(svcobj.Type.Name) : "")}</td>");
            report.AppendLine($"<td>{((svcobj.Type.Name != ServiceType.Group && svcobj.Protocol != null) ? svcobj.Protocol.Name : "")}</td>");
            if (svcobj.DestinationPortEnd != null && svcobj.DestinationPortEnd != svcobj.DestinationPort)
            {
                report.AppendLine($"<td>{svcobj.DestinationPort}-{svcobj.DestinationPortEnd}</td>");
            }
            else
            {
                report.AppendLine($"<td>{svcobj.DestinationPort}</td>");
            }
            report.AppendLine(DisplayBase.MemberNamesAsHtml(svcobj.MemberNames));
            report.AppendLine($"<td>{HtmlOutputEncoder.EncodeText(svcobj.Uid)}</td>");
            report.AppendLine($"<td>{HtmlOutputEncoder.EncodeText(svcobj.Comment)}</td>");
            report.AppendLine("</tr>");
        }

        protected void AppendUsersForManagementHtml(ref StringBuilder report, int chapterNumber, ManagementReport managementReport)
        {
            if (managementReport.ReportUsers != null && managementReport.ReportUsers.Length > 0 && !ReportType.IsResolvedReport())
            {
                report.AppendLine(Headline(userConfig.GetText("users"), 4));
                report.AppendLine("<table>");
                report.AppendLine("<tr>");
                report.AppendLine($"<th>{userConfig.GetText("number")}</th>");
                report.AppendLine($"<th>{userConfig.GetText("name")}</th>");
                report.AppendLine($"<th>{userConfig.GetText("type")}</th>");
                report.AppendLine($"<th>{userConfig.GetText("members")}</th>");
                report.AppendLine($"<th>{userConfig.GetText("uid")}</th>");
                report.AppendLine($"<th>{userConfig.GetText("comment")}</th>");
                report.AppendLine("</tr>");
                int objNumber = 1;
                foreach (var userobj in managementReport.ReportUsers)
                {
                    report.AppendLine("<tr>");
                    report.AppendLine($"<td>{objNumber++}</td>");
                    report.AppendLine($"<td><a name=\"{ObjCatString.User}{chapterNumber}x{userobj.Id}\">{HtmlOutputEncoder.EncodeText(userobj.Name)}</a></td>");
                    report.AppendLine($"<td>{(userobj.Type.Name != "" ? userConfig.GetText(userobj.Type.Name) : "")}</td>");
                    report.AppendLine(userobj.MemberNamesAsHtml());
                    report.AppendLine($"<td>{HtmlOutputEncoder.EncodeText(userobj.Uid)}</td>");
                    report.AppendLine($"<td>{HtmlOutputEncoder.EncodeText(userobj.Comment)}</td>");
                    report.AppendLine("</tr>");
                }
                report.AppendLine("</table>");
                report.AppendLine("<hr>");
            }
        }
    }
}
