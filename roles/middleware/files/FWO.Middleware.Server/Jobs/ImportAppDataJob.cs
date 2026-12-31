using FWO.Api.Client;
using FWO.Basics;
using FWO.Basics.Exceptions;
using FWO.Config.Api;
using FWO.Data;
using FWO.Logging;
using FWO.Services.Modelling;
using Quartz;
using FWO.Services;

namespace FWO.Middleware.Server.Jobs
{
    /// <summary>
    /// Quartz Job for importing app data and adjusting app server names
    /// </summary>
    [DisallowConcurrentExecution]
    public class ImportAppDataJob : IJob
    {
        private const string LogMessageTitleImport = "Import App Data";
        private const string LogMessageTitleAdjust = "Adjust App Server Names";
        private readonly ApiConnection apiConnection;
        private readonly GlobalConfig globalConfig;

        /// <summary>
        /// Creates a new job for importing app data and adjusting app server names.
        /// </summary>
        /// <param name="apiConnection">GraphQL API connection.</param>
        /// <param name="globalConfig">Global configuration.</param>
        public ImportAppDataJob(ApiConnection apiConnection, GlobalConfig globalConfig)
        {
            this.apiConnection = apiConnection;
            this.globalConfig = globalConfig;
        }

        /// <summary>Runs the configured app data import and returns failed sources.</summary>
        protected virtual async Task<List<string>> RunConfiguredImport(CancellationToken cancellationToken)
        {
            using AppDataImport import = new(apiConnection, globalConfig);
            return await import.Run(cancellationToken);
        }

        /// <inheritdoc />
        public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
        {
            try
            {
                Log.WriteDebug(LogMessageTitleImport, "Process started");

                await ImportAppData(cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                await AdjustAppServerNames(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                Log.WriteDebug(LogMessageTitleImport, $"{nameof(ImportAppDataJob)} stopped.");
            }
        }

        private async Task ImportAppData(CancellationToken cancellationToken)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                List<string> failedImports = await RunConfiguredImport(cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                if (failedImports.Count > 0)
                {
                    throw new ProcessingFailedException($"{LogMessageTitleImport} failed for {string.Join(", ", failedImports)}.");
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exc)
            {
                await AlertHelper.LogErrorsWithAlert(apiConnection, globalConfig, 2, LogMessageTitleImport, GlobalConst.kImportAppData, AlertCode.ImportAppData, exc);
            }
        }

        private async Task AdjustAppServerNames(CancellationToken cancellationToken)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (globalConfig.DnsLookup)
                {
                    using UserConfig userConfig = UserConfig.ForGlobalSettings(globalConfig, apiConnection);
                    userConfig.User.Name = Roles.MiddlewareServer;
                    await AppServerHelper.AdjustAppServerNames(apiConnection, userConfig, cancellationToken);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exc)
            {
                await AlertHelper.LogErrorsWithAlert(apiConnection, globalConfig, 1, LogMessageTitleAdjust, GlobalConst.kAdjustAppServerNames, AlertCode.AdjustAppServerNames, exc);
            }
        }
    }
}
