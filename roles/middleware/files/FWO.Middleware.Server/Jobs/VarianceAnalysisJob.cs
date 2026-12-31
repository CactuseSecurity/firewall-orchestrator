using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Modelling;
using FWO.Data.Report;
using FWO.Logging;
using FWO.Report;
using FWO.Services;
using FWO.Services.Modelling;
using FWO.Services.Workflow;
using Quartz;

namespace FWO.Middleware.Server.Jobs
{
    /// <summary>
    /// Quartz Job for variance analysis
    /// </summary>
    [DisallowConcurrentExecution]
    public class VarianceAnalysisJob : IJob
    {
        private const string LogMessageTitle = "Scheduled Variance Analysis";
        private readonly ApiConnection apiConnection;
        private readonly GlobalConfig globalConfig;

        /// <summary>
        /// Creates a new variance analysis job.
        /// </summary>
        /// <param name="apiConnection">GraphQL API connection.</param>
        /// <param name="globalConfig">Global configuration.</param>
        public VarianceAnalysisJob(ApiConnection apiConnection, GlobalConfig globalConfig)
        {
            this.apiConnection = apiConnection;
            this.globalConfig = globalConfig;
        }

        /// <summary>Analyses and stores the status of an owner's connections.</summary>
        protected virtual Task<bool> AnalyseConnections(ModellingVarianceAnalysis analysis, List<ModellingConnection> connections,
            long dummyAppRoleId, CancellationToken cancellationToken) =>
            analysis.AnalyseConnsForStatusAsync(connections, dummyAppRoleId, cancellationToken);

        /// <inheritdoc />
        public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
        {
            await VarianceAnalysis(cancellationToken);
        }

        private async Task VarianceAnalysis(CancellationToken cancellationToken)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                ExtStateHandler extStateHandler = new(apiConnection);
                ModellingVarianceAnalysis? varianceAnalysis = null;
                using UserConfig userConfig = UserConfig.ForGlobalSettings(globalConfig, apiConnection, globalConfig.DefaultLanguage);

                List<FwoOwner> owners = await apiConnection.SendQueryAsync<List<FwoOwner>>(OwnerQueries.getOwners);
                cancellationToken.ThrowIfCancellationRequested();
                ReportBase? report = await ReportGenerator.GenerateFromTemplate(new ReportTemplate("", new() { ReportType = (int)ReportType.Connections, ModellingFilter = new() { SelectedOwners = owners } }), apiConnection, userConfig, DefaultInit.DoNothing, cancellationToken);
                // a canceled generation returns partial owner data, which must not be analysed
                cancellationToken.ThrowIfCancellationRequested();
                if (report == null || report.ReportData.OwnerData.Count == 0)
                {
                    Log.WriteInfo(LogMessageTitle, "No data found.");
                    return;
                }
                foreach (OwnerConnectionReport owner in report.ReportData.OwnerData)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    // a prefilter fall back only reaches the debug log here, see LogPrefilterFallbackToDb
                    varianceAnalysis = new(apiConnection, extStateHandler, userConfig, owner.Owner, DefaultInit.DoNothing)
                    {
                        LogPrefilterFallbackToDb = false
                    };
                    // same state as on the modelling page, so the shared selection excludes the same connections
                    foreach (ModellingConnection connection in owner.Connections)
                    {
                        connection.SyncState(owner.DummyAppRoleId, userConfig.ModRolloutRemovedAppServers);
                    }
                    if (!await AnalyseConnections(varianceAnalysis, owner.Connections, owner.DummyAppRoleId, cancellationToken))
                    {
                        Log.WriteError(LogMessageTitle, $"Variance Analysis failed for owner {owner.Name}.");
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                Log.WriteDebug(LogMessageTitle, $"{nameof(VarianceAnalysisJob)} stopped.");
            }
            catch (Exception exc)
            {
                await AlertHelper.LogErrorsWithAlert(apiConnection, globalConfig, 1, LogMessageTitle, GlobalConst.kVarianceAnalysis, AlertCode.VarianceAnalysis, exc);
            }
        }
    }
}
