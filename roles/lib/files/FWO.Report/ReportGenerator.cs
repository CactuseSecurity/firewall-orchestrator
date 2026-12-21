using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Modelling;
using FWO.Data.Report;
using FWO.Logging;
using FWO.Services.Modelling;
using FWO.Services.RuleTreeBuilder;
using FWO.Services.Workflow;

namespace FWO.Report
{
    public static class ReportGenerator
    {
        /// <summary>
        /// What the owners of one connection related report share while it is generated.
        /// </summary>
        /// <param name="RuleOwnerWaitState">One state for all owners, so a report over several owners
        /// waits for the rule_owner mapping and reports its fallback once, not once per owner.</param>
        /// <param name="Token">The report's token, so cancelling the report also stops a wait for the
        /// rule_owner mapping run.</param>
        private sealed record OwnerReportRun(RuleOwnerWaitState RuleOwnerWaitState, CancellationToken Token);

        /// <summary>
        /// Generates a report from the given template.
        /// </summary>
        /// <remarks>
        /// When <paramref name="token"/> is canceled, the partially generated report is returned (the UI shows it
        /// after the user stops a generation). Callers that persist or send the report must check the token afterwards.
        /// Any other cancellation, such as a query timeout, fails the generation and returns null.
        /// A failed generation is also passed to <paramref name="displayMessageInUi"/>, so that the user can tell it from a report without data.
        /// </remarks>
        public static async Task<ReportBase?> GenerateFromTemplate(ReportTemplate reportTemplate, ApiConnection apiConnection, UserConfig userConfig, Action<Exception?, string, string, bool> displayMessageInUi, CancellationToken? token = null, IRuleTreeBuilder? ruleTreeBuilder = null)
        {
            try
            {
                ReportBase report = ReportBase.ConstructReport(reportTemplate, userConfig, ruleTreeBuilder);
                CancellationToken canToken = token == null ? new() : (CancellationToken)token;
                await DoGeneration(report, reportTemplate, apiConnection, userConfig, displayMessageInUi, canToken);
                return report;
            }
            catch (Exception exception)
            {
                Log.WriteError("Report Generator", $"Generating report leads to exception.", exception);
                ShowGenerationFailure(exception, userConfig, displayMessageInUi);
                return null;
            }
        }

        /// <summary>
        /// Tells the user about a failed report generation. A failure of the message display itself is only logged,
        /// as the generation reports its failure by returning null.
        /// </summary>
        /// <param name="exception">Exception that failed the generation.</param>
        /// <param name="userConfig">User config for the message title.</param>
        /// <param name="displayMessageInUi">Callback showing the message to the user (a no-op for callers without UI).</param>
        private static void ShowGenerationFailure(Exception exception, UserConfig userConfig, Action<Exception?, string, string, bool> displayMessageInUi)
        {
            try
            {
                displayMessageInUi(exception, userConfig.GetText("generate_report"), "", true);
            }
            catch (Exception displayException)
            {
                Log.WriteWarning("Report Generator", $"Report generation failure could not be displayed: {displayException.Message}");
            }
        }

        private static async Task DoGeneration(ReportBase report, ReportTemplate reportTemplate, ApiConnection apiConnection, UserConfig userConfig, Action<Exception?, string, string, bool> displayMessageInUi, CancellationToken token)
        {
            try
            {
                if (report.ReportType.IsConnectionRelatedReport())
                {
                    await GenerateConnectionRelatedReport(report, reportTemplate, apiConnection, userConfig, displayMessageInUi, token);
                }
                else if (report.ReportType.IsOwnerReport())
                {
                    await GenerateOwnerReport(report, reportTemplate, apiConnection, token);
                }
                else if (report.ReportType == ReportType.Statistics)
                {
                    await GenerateStatisticsReport(report, reportTemplate, apiConnection, token);
                }
                else
                {
                    await report.Generate(userConfig.ElementsPerFetch, apiConnection,
                        rep =>
                        {
                            report.ReportData.ManagementData = rep.ManagementData;
                            SetRelevantManagementsForReport(report.ReportData.ManagementData, reportTemplate.ReportParams);
                            return Task.CompletedTask;
                        }, token);
                    if (report.ReportType == ReportType.RecertEventReport)
                    {
                        report.ReportData.OwnerData = await ReportRecertEvent.GetRecertification(reportTemplate.ReportParams.ModellingFilter.ReportId, apiConnection);
                    }
                }
            }
            // only a cancellation by the caller leaves a partial report; any other cancellation (e.g. a query timeout)
            // is a failed generation, as an incomplete report would look like a report without data
            catch (OperationCanceledException e) when (token.IsCancellationRequested)
            {
                Log.WriteDebug("Generate Report", $"Cancelled: {e.Message}");
            }
        }

        private static async Task GenerateOwnerReport(ReportBase report, ReportTemplate reportTemplate, ApiConnection apiConnection, CancellationToken token)
        {
            await report.Generate(0, apiConnection,
                rep =>
                {
                    report.ReportData.OwnerData.AddRange(rep.OwnerData);
                    return Task.CompletedTask;
                }, token);
            report.ReportData.RecertificationDisplayPeriod = reportTemplate.ReportParams.RecertFilter.RecertificationDisplayPeriod;
            report.ReportData.MergeOwnerRecertTables = reportTemplate.ReportParams.ModellingFilter.MergeOwnerRecertTables;
            if (report.ReportType == ReportType.OwnerRecertification)
            {
                report.ReportData.OwnerAddInfoFilter = new(reportTemplate.ReportParams.ModellingFilter.OwnerAddInfoFilter);
                if (string.IsNullOrWhiteSpace(report.ReportData.OwnerAddInfoFilter.Name)
                    && !string.IsNullOrWhiteSpace(reportTemplate.ReportParams.ModellingFilter.OwnerAdditionalInfoKey))
                {
                    report.ReportData.OwnerAddInfoFilter = new AddInfoFilter
                    {
                        Name = reportTemplate.ReportParams.ModellingFilter.OwnerAdditionalInfoKey,
                        Mode = AddInfoFilterMode.display_only
                    };
                }

                if (!string.IsNullOrWhiteSpace(report.ReportData.OwnerAddInfoFilter.Name))
                {
                    report.ReportData.OwnerAdditionalInfoKey = report.ReportData.OwnerAddInfoFilter.Name;
                }
            }
            DateOnly today = report.userConfig.Today();
            DateOnly cutoff = today.AddDays(report.ReportData.RecertificationDisplayPeriod);
            foreach (var owner in report.ReportData.OwnerData.Select(o => o.Owner))
            {
                if (!owner.RecertActive)
                {
                    continue;
                }
                DateTime? effectiveNextRecertDate = owner.GetEffectiveNextRecertDate(report.userConfig.RecertificationPeriod, report.userConfig.InstallationZone());
                DateOnly? dueDate = FwoTime.CalendarDate(effectiveNextRecertDate);
                if (dueDate < today)
                {
                    owner.RecertOverdue = true;
                }
                else if (dueDate <= cutoff)
                {
                    owner.RecertUpcoming = true;
                }
            }
        }

        private static async Task GenerateConnectionRelatedReport(ReportBase report, ReportTemplate reportTemplate, ApiConnection apiConnection, UserConfig userConfig, Action<Exception?, string, string, bool> displayMessageInUi, CancellationToken token)
        {
            ModellingAppRole dummyAppRole = new();
            List<ModellingAppRole> dummyAppRoles = await apiConnection.SendQueryAsync<List<ModellingAppRole>>(ModellingQueries.getDummyAppRole);
            if (dummyAppRoles.Count > 0)
            {
                dummyAppRole = dummyAppRoles[0];
            }
            OwnerReportRun run = new(new(), token);
            foreach (var selectedOwner in reportTemplate.ReportParams.ModellingFilter.SelectedOwners)
            {
                OwnerConnectionReport actOwnerData = new(dummyAppRole.Id) { Name = selectedOwner.Display(""), Owner = selectedOwner };
                report.ReportData.OwnerData.Add(actOwnerData);
                await report.Generate(userConfig.ElementsPerFetch, apiConnection,
                    rep =>
                    {
                        actOwnerData.Connections = rep.OwnerData[0].Connections;
                        return Task.CompletedTask;
                    }, token);
                await PrepareConnReportData(actOwnerData, report, reportTemplate.ReportParams.ModellingFilter, apiConnection, userConfig, displayMessageInUi, run);
            }
            if (report.ReportType == ReportType.Connections)
            {
                List<ModellingConnection> comSvcs = await apiConnection.SendQueryAsync<List<ModellingConnection>>(ModellingQueries.getCommonServices);
                if (comSvcs.Count > 0)
                {
                    report.ReportData.GlobalComSvc = [new() { GlobalComSvcs = comSvcs, Name = userConfig.GetText("global_common_services") }];
                }
            }
        }

        private static async Task PrepareConnReportData(OwnerConnectionReport ownerReport, ReportBase report, ModellingFilter modellingFilter,
            ApiConnection apiConnection, UserConfig userConfig, Action<Exception?, string, string, bool> displayMessageInUi, OwnerReportRun run)
        {
            ModellingHandlerBase handlerBase = new(apiConnection, userConfig, new(), false, displayMessageInUi, true, false);
            foreach (var conn in ownerReport.Connections)
            {
                await handlerBase.ExtractUsedInterface(conn);
            }
            if (report.ReportType == ReportType.VarianceAnalysis)
            {
                await PrepareVarianceData(report, ownerReport, modellingFilter, apiConnection, userConfig, displayMessageInUi, run);
            }
            ownerReport.Name = ownerReport.Owner.Name;
            ownerReport.RegularConnections = [.. ownerReport.Connections.Where(x => !x.IsInterface && !x.IsCommonService && !x.GetBoolProperty(ConState.InterfaceRejected.ToString()))];
            ownerReport.Interfaces = [.. ownerReport.Connections.Where(x => x.IsInterface && !(x.GetBoolProperty(ConState.Rejected.ToString()) || x.GetBoolProperty(ConState.Decommissioned.ToString())))];
            ownerReport.CommonServices = [.. ownerReport.Connections.Where(x => !x.IsInterface && x.IsCommonService && !x.GetBoolProperty(ConState.InterfaceRejected.ToString()))];
        }

        private static async Task PrepareVarianceData(ReportBase report, OwnerConnectionReport ownerReport, ModellingFilter modellingFilter, ApiConnection apiConnection,
            UserConfig userConfig, Action<Exception?, string, string, bool> displayMessageInUi, OwnerReportRun run)
        {
            SelectConnectionsToAnalyse(ownerReport, userConfig);
            ExtStateHandler extStateHandler = new(apiConnection);
            ModellingVarianceAnalysis varianceAnalysis = new(apiConnection, extStateHandler, userConfig, ownerReport.Owner, displayMessageInUi)
            {
                CancellationToken = run.Token,
                WaitState = run.RuleOwnerWaitState
            };
            ModellingVarianceResult result = await varianceAnalysis.AnalyseRulesVsModelledConnections(ownerReport.Connections, modellingFilter, cancellationToken: run.Token);
            ownerReport.Connections = result.ConnsNotImplemented;
            ownerReport.RuleDifferences = result.RuleDifferences;
            ownerReport.MissingAppRoles = result.MissingAppRoles;
            ownerReport.DifferingAppRoles = result.DifferingAppRoles;
            ownerReport.AppRoleStats = result.AppRoleStats;
            ownerReport.ImplementationState = await varianceAnalysis.GetSuccessfulRequestState();
            if (modellingFilter.RulesForDeletedConns)
            {
                ownerReport.RulesForDeletedConns = result.DeletedConnRuleDataToReport();
            }
            if (modellingFilter.AnalyseRemainingRules)
            {
                ownerReport.UnmodelledRules = result.UnmodelledRuleDataToReport();
                ownerReport.UnmodelledRules = await ReportAppRules.PrepareAppRulesReport(ownerReport.UnmodelledRules, modellingFilter, apiConnection, ownerReport.Owner.Id);
            }

            if (report is ReportVariances reportVariances)
            {
                reportVariances.ReportData.ElementsCount += reportVariances.MissARCounter + reportVariances.DiffARCounter + reportVariances.MissConnCounter + reportVariances.DiffConnCounter;
            }
        }

        /// <summary>
        /// Restricts the owner's connections to the ones the variance analysis looks at, using the same
        /// selection as the connection status and the request. The others are kept with their reason,
        /// so the report lists them instead of dropping them silently.
        /// </summary>
        internal static void SelectConnectionsToAnalyse(OwnerConnectionReport ownerReport, UserConfig userConfig)
        {
            foreach (ModellingConnection conn in ownerReport.Connections)
            {
                conn.SyncState(ownerReport.DummyAppRoleId, userConfig.ModRolloutRemovedAppServers);
            }
            ModellingVarianceConnectionSelection selection = ModellingVarianceConnectionSelector.Select(ownerReport.Connections,
                ownerReport.DummyAppRoleId, userConfig.ModRolloutRemovedAppServers);
            ownerReport.ExcludedConnections = selection.Excluded;
            ownerReport.Connections = [.. selection.Analysed.OrderByDescending(conn => conn.IsCommonService)];
            ownerReport.ModelledConnectionsCount = ownerReport.Connections.Count(conn => !conn.IsDocumentationOnly());
        }

        private static async Task GenerateStatisticsReport(ReportBase report, ReportTemplate reportTemplate, ApiConnection apiConnection, CancellationToken token)
        {
            report.ReportData.GlobalStats = new();
            await report.Generate(0, apiConnection,
                rep =>
                {
                    report.ReportData.ManagementData = rep.ManagementData;
                    SetRelevantManagements(report.ReportData.ManagementData, reportTemplate.ReportParams.DeviceFilter);
                    foreach (var mgm in report.ReportData.ManagementData.Where(mgt => !mgt.Ignore))
                    {
                        mgm.EnforceValidity();
                        report.ReportData.GlobalStats.RuleStatistics.ObjectAggregate.ObjectCount += mgm.RuleStatistics.ObjectAggregate.ObjectCount;
                        report.ReportData.GlobalStats.NetworkObjectStatistics.ObjectAggregate.ObjectCount += mgm.NetworkObjectStatistics.ObjectAggregate.ObjectCount;
                        report.ReportData.GlobalStats.ServiceObjectStatistics.ObjectAggregate.ObjectCount += mgm.ServiceObjectStatistics.ObjectAggregate.ObjectCount;
                        report.ReportData.GlobalStats.UserObjectStatistics.ObjectAggregate.ObjectCount += mgm.UserObjectStatistics.ObjectAggregate.ObjectCount;
                        report.ReportData.GlobalStats.UnusedRulesStatistics.ObjectAggregate.ObjectCount += mgm.UnusedRulesStatistics.ObjectAggregate.ObjectCount;
                    }
                    return Task.CompletedTask;
                }, token);
        }

        /// <summary>
        /// Marks managements outside the device selection as ignored. Not applied in management rulebases view,
        /// where the selected rulebases already define the scope and managements may have no gateway at all.
        /// </summary>
        internal static void SetRelevantManagementsForReport(List<ManagementReport> managementsReport, ReportParams reportParams)
        {
            if (!reportParams.IsManagementRulebaseView())
            {
                SetRelevantManagements(managementsReport, reportParams.DeviceFilter);
            }
        }

        private static void SetRelevantManagements(List<ManagementReport> managementsReport, DeviceFilter deviceFilter)
        {
            if (deviceFilter.IsAnyDeviceFilterSet())
            {
                List<int> relevantManagements = deviceFilter.GetSelectedManagements();
                foreach (var mgm in managementsReport)
                {
                    mgm.Ignore = !relevantManagements.Contains(mgm.Id);
                }
            }
        }
    }
}
