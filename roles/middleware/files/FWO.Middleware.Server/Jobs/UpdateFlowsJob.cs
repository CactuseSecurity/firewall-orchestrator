using FWO.Api.Client;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Logging;
using FWO.Services;
using FWO.Services.FlowSync;
using Quartz;

namespace FWO.Middleware.Server.Jobs
{
    /// <summary>
    /// Quartz job for synchronizing public flow mappings with flow schema tables.
    /// </summary>
    [DisallowConcurrentExecution]
    public class UpdateFlowsJob : IJob
    {
        /// <summary>
        /// Key of the frequent trigger that only handles re-sync requests (<see cref="FlowSyncRunMode.RequestsOnly"/>).
        /// The interval trigger and manual runs synchronize pending imports as well.
        /// </summary>
        public const string RequestTriggerKeyName = "UpdateFlowsRequestTrigger";

        private const string LogMessageTitle = "Update flow sync";

        private readonly ApiConnection apiConnection;
        private readonly GlobalConfig globalConfig;
        private readonly FlowSync flowSync;

        /// <summary>
        /// Creates a new flow sync job.
        /// </summary>
        /// <param name="apiConnection">GraphQL API connection.</param>
        /// <param name="globalConfig">Global configuration.</param>
        /// <param name="flowSync">Flow synchronization service.</param>
        public UpdateFlowsJob(ApiConnection apiConnection, GlobalConfig globalConfig, FlowSync flowSync)
        {
            this.apiConnection = apiConnection;
            this.globalConfig = globalConfig;
            this.flowSync = flowSync;
        }

        /// <inheritdoc />
        public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
        {
            FlowSyncRunMode mode = GetRunMode(context);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                await flowSync.Run(mode, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                Log.WriteDebug(LogMessageTitle, $"{nameof(UpdateFlowsJob)} stopped.");
            }
            catch (Exception exception) when (mode == FlowSyncRunMode.RequestsOnly)
            {
                // the request check runs every few seconds, so an alert per failure would flood the alert list
                Log.WriteError(LogMessageTitle, "Checking the flow sync requests failed.", exception);
            }
            catch (Exception exception)
            {
                await AlertHelper.LogErrorsWithAlert(apiConnection, globalConfig, 1, LogMessageTitle, GlobalConst.kImportChangeNotify, AlertCode.ImportChangeNotify, exception);
            }
        }

        /// <summary>
        /// Returns the run mode for the trigger that fired the job.
        /// </summary>
        internal static FlowSyncRunMode GetRunMode(IJobExecutionContext? context)
        {
            return context?.Trigger?.Key?.Name == RequestTriggerKeyName ? FlowSyncRunMode.RequestsOnly : FlowSyncRunMode.ImportsAndRequests;
        }
    }
}
