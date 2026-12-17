using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Logging;
using FWO.DeviceAutoDiscovery;
using FWO.Logging;
using FWO.Services;
using Quartz;
using System.Linq;
using FWO.Services.Logging;

namespace FWO.Middleware.Server.Jobs
{
    /// <summary>
    /// Quartz Job for autodiscovery
    /// </summary>
    [DisallowConcurrentExecution]
    public class AutoDiscoverJob : IJob
    {
        private const string LogMessageTitle = "Autodiscovery";
        private readonly ApiConnection apiConnection;
        private readonly GlobalConfig globalConfig;
        private long? lastMgmtAlertId;

        /// <summary>
        /// Creates a new autodiscovery job.
        /// </summary>
        /// <param name="apiConnection">GraphQL API connection.</param>
        /// <param name="globalConfig">Global configuration.</param>
        public AutoDiscoverJob(ApiConnection apiConnection, GlobalConfig globalConfig)
        {
            this.apiConnection = apiConnection;
            this.globalConfig = globalConfig;
        }

        /// <summary>Creates the discovery handler for a management.</summary>
        protected virtual AutoDiscoveryBase CreateDiscovery(Management management) =>
            new(management, apiConnection, globalConfig.ImportCheckCertificates);

        /// <inheritdoc />
        public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                List<Management> managements = await apiConnection.SendQueryAsync<List<Management>>(DeviceQueries.getManagementsDetails);
                foreach (Management superManagement in managements.Where(x => x.DeviceType.CanBeSupermanager() || x.DeviceType.CanBeAutodiscovered(x)))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await ProcessManagement(superManagement, cancellationToken);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                Log.WriteDebug(LogMessageTitle, $"{nameof(AutoDiscoverJob)} stopped.");
            }
            catch (Exception exc)
            {
                await AlertHelper.LogErrorsWithAlert(apiConnection, globalConfig, 1, LogMessageTitle, GlobalConst.kAutodiscovery, AlertCode.Autodiscovery, exc);
            }
        }

        /// <summary>Discovers one management, records its changes, and reports failures without stopping other managements.</summary>
        private async Task ProcessManagement(Management superManagement, CancellationToken cancellationToken)
        {
            bool discoveryCompleted = false;
            try
            {
                AutoDiscoveryBase autodiscovery = CreateDiscovery(superManagement);
                List<Management> diffList = await autodiscovery.Run(cancellationToken);
                discoveryCompleted = true;
                List<ActionItem> actions = autodiscovery.ConvertToActions(diffList);
                int changeCounter = 0;

                foreach (ActionItem action in actions)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (action.ActionType == ActionCode.AddGatewayToNewManagement.ToString())
                    {
                        action.RefAlertId = lastMgmtAlertId;
                    }
                    action.AlertId = await SetAlert(action);
                    if (action.AlertId == null)
                    {
                        throw new InvalidOperationException($"Could not record autodiscovery action for management '{superManagement.Name}'.");
                    }
                    changeCounter++;
                }
                await AlertHelper.AddLogEntry(apiConnection, 0, globalConfig.GetText("scheduled_autodiscovery"),
                    changeCounter > 0 ? changeCounter + globalConfig.GetText("changes_found") : globalConfig.GetText("found_no_changes"),
                    GlobalConst.kAutodiscovery, superManagement.Id);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception excMgm)
            {
                Log.WriteError(LogMessageTitle, $"Ran into exception while auto-discovering management {superManagement.Name} (id: {superManagement.Id}) ", excMgm);
                ActionItem actionException = new()
                {
                    Number = 0,
                    ActionType = FailureActionCode(excMgm, discoveryCompleted).ToString(),
                    ManagementId = superManagement.Id,
                    Supermanager = superManagement.Name,
                    JsonData = excMgm.Message
                };
                await ReportDiscoveryFailure(superManagement, actionException, excMgm, cancellationToken);
            }
        }

        /// <summary>Classifies failures by whether discovery had already returned changes.</summary>
        private static ActionCode FailureActionCode(Exception error, bool discoveryCompleted)
        {
            if (discoveryCompleted || error is DiscoveryProcessingException)
            {
                return ActionCode.DiscoveryProcessingFailed;
            }
            return error is MailKit.Security.AuthenticationException
                ? ActionCode.WaitForTempLoginFailureToPass
                : ActionCode.DiscoveryQueryFailed;
        }

        /// <summary>Attempts to record a discovery failure without interrupting discovery of other managements.</summary>
        private async Task ReportDiscoveryFailure(Management management, ActionItem action, Exception discoveryError, CancellationToken cancellationToken)
        {
            try
            {
                await SetAlert(action);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception alertError)
            {
                Log.WriteError(LogMessageTitle, $"Could not record autodiscovery alert for management {management.Name} (id: {management.Id}).", alertError);
            }

            try
            {
                await AlertHelper.AddLogEntry(apiConnection, 1, globalConfig.GetText("scheduled_autodiscovery"),
                    $"Ran into exception while handling management {management.Name} (id: {management.Id}): " + discoveryError.Message,
                    GlobalConst.kAutodiscovery, management.Id);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception logError)
            {
                Log.WriteError(LogMessageTitle, $"Could not record autodiscovery log for management {management.Name} (id: {management.Id}).", logError);
            }
        }

        /// <summary>Persists an autodiscovery alert and records its prompt log.</summary>
        protected virtual async Task<long?> SetAlert(ActionItem action)
        {
            string title = "Supermanagement: " + action.Supermanager;
            lastMgmtAlertId = await AlertHelper.SetAlert(apiConnection, title, action.ActionType ?? "", GlobalConst.kAutodiscovery, AlertCode.Autodiscovery,
                new AlertHelper.AdditionalAlertData
                {
                    MgmtId = action.ManagementId,
                    JsonData = action.JsonData?.ToString(),
                    DevId = action.DeviceId,
                    RefAlertId = action.RefAlertId,
                    CompareDesc = true,
                    RelatedDescriptions = action.ActionType is nameof(ActionCode.DiscoveryQueryFailed)
                        or nameof(ActionCode.DiscoveryProcessingFailed) or nameof(ActionCode.WaitForTempLoginFailureToPass)
                        ? [nameof(ActionCode.DiscoveryQueryFailed), nameof(ActionCode.DiscoveryProcessingFailed), nameof(ActionCode.WaitForTempLoginFailureToPass)]
                        : null
                });
            if (lastMgmtAlertId == null)
            {
                return null;
            }
            if (!AutodiscoveryLogMapper.TryMapPromptAction(action, out AutodiscoveryLogMapper.PromptLogData? logData))
            {
                Log.WriteWarning("Logging", $"Unmapped autodiscovery action type: {action.ActionType}");
                return lastMgmtAlertId;
            }
            if (logData != null)
            {
                await PromptLogHelper.LogPrompt(new PromptLogRequest
                {
                    PromptEvent = PromptLogEvent.Created,
                    Object = logData.Object,
                    Operation = logData.Operation,
                    UserId = "AutodiscoveryJob",
                    Timestamp = DateTime.UtcNow,
                    Origin = ChangeLogOrigin.Autodiscovery,
                    Fields = logData.Fields
                });
            }
            return lastMgmtAlertId;
        }
    }
}
