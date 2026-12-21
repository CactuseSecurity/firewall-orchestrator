using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Data;
using FWO.Data.Report;
using FWO.Config.Api;
using FWO.Logging;
using FWO.Report;
using FWO.Services;
using Newtonsoft.Json;
using System.Text.Json.Serialization;
using System.Text;

namespace FWO.Middleware.Server
{
    /// <summary>
    /// Class handling the Import Change Notification
    /// </summary>
    public class ImportChangeNotifier : IDisposable
    {
        /// <summary>
        /// Api Connection
        /// </summary>
        protected readonly ApiConnection apiConnection;

        /// <summary>
        /// Global Config
        /// </summary>
        protected GlobalConfig globalConfig;

        private ReportBase? changeReport;

        private ReportBase? natChangeReport;

        private struct ImportToNotify
        {
            /// <summary>
            /// Gets the ControlId value.
            /// </summary>
            [JsonProperty("control_id"), JsonPropertyName("control_id")]
            public long ControlId { get; set; }

            /// <summary>
            /// Gets the MgmtId value.
            /// </summary>
            [JsonProperty("mgm_id"), JsonPropertyName("mgm_id")]
            public int MgmtId { get; set; }

            /// <summary>
            /// Gets the Mgmt value.
            /// </summary>
            [JsonProperty("management"), JsonPropertyName("management")]
            public ImportManagement Mgmt { get; set; }

            /// <summary>
            /// Gets the StopTime value.
            /// </summary>
            [JsonProperty("stop_time"), JsonPropertyName("stop_time")]
            public DateTime StopTime { get; set; }

            /// <summary>
            /// Gets the RelevantChanges value.
            /// </summary>
            [JsonProperty("security_relevant_changes_counter"), JsonPropertyName("security_relevant_changes_counter")]
            public int RelevantChanges { get; set; }
        };
        private struct ImportManagement
        {
            /// <summary>
            /// Gets the MgmtName value.
            /// </summary>
            [JsonProperty("mgm_name"), JsonPropertyName("mgm_name")]
            public string MgmtName { get; set; }
        }

        /// <summary>
        /// Content of the rule change notifications.
        /// </summary>
        private enum RuleChangeNotificationContent
        {
            /// <summary>Rule changes report.</summary>
            RuleChanges,
            /// <summary>NAT changes report, as the imports only contain NAT rule changes and no NAT rule change notification resolved a recipient.</summary>
            NatChanges,
            /// <summary>No rule change notification, as the imports only contain NAT rule changes, which the NAT rule change notifications report.</summary>
            None
        }

        private List<ImportToNotify> importsToNotify = [];

        private bool WorkInProgress = false;
        private readonly DeviceFilter deviceFilter = new();
        private List<int> importedManagements = [];
        private readonly UserConfig userConfig;
        private bool disposed = false;
        private const string LogMessageTitle = "Import Change Notifier";


        /// <summary>
        /// Constructor for Import Change Notifier
        /// </summary>
        public ImportChangeNotifier(ApiConnection apiConnection, GlobalConfig globalConfig)
        {
            this.apiConnection = apiConnection;
            this.globalConfig = globalConfig;
            userConfig = UserConfig.ForGlobalSettings(globalConfig, apiConnection, globalConfig.DefaultLanguage);
        }

        /// <inheritdoc />
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        /// <summary>
        /// Releases resources used by the notifier.
        /// </summary>
        protected virtual void Dispose(bool disposing)
        {
            if (!disposed)
            {
                if (disposing)
                {
                    userConfig.Dispose();
                }
                disposed = true;
            }
        }

        /// <summary>
        /// Run the Import Change Notifier
        /// </summary>
        /// <param name="cancellationToken">Stops before the first notification is sent; imports then remain unnotified.</param>
        public async Task Run(CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (WorkInProgress)
            {
                return;
            }
            WorkInProgress = true;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                NotificationService ruleChangeNotificationService = await NotificationService.CreateAsync(NotificationClient.ImportChange, globalConfig, apiConnection);
                NotificationService natChangeNotificationService = await NotificationService.CreateAsync(NotificationClient.ImportNatChange, globalConfig, apiConnection);
                if (ruleChangeNotificationService.Notifications.Count == 0 && natChangeNotificationService.Notifications.Count == 0)
                {
                    Log.WriteDebug(LogMessageTitle, "No notification configured for import changes. Imports remain unnotified.");
                    return;
                }
                cancellationToken.ThrowIfCancellationRequested();
                if (await NewImportFound(natChangeNotificationService.Notifications.Count > 0))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await NotifyImportChanges(ruleChangeNotificationService, natChangeNotificationService, cancellationToken);
                }
            }
            finally
            {
                WorkInProgress = false;
            }
        }

        /// <summary>
        /// Sends the rule change notifications and the NAT rule change notifications for the imports found and marks the imports as notified.
        /// NAT rule change notifications are only sent if the NAT changes report contains changes of NAT rules or of the objects
        /// used in them (or could not be generated). If the imports only contain NAT rule changes, these are reported by the
        /// NAT rule change notifications only; if no NAT rule change notification is configured or none of them resolved a
        /// recipient, the rule change notifications carry the NAT changes report instead of the empty rule changes report.
        /// Only for such imports, the rule change notifications are sent after the NAT rule change notifications; otherwise
        /// they are sent first, so that a failure of the NAT rule change notifications (e.g. of their attachment) cannot hold them back.
        /// </summary>
        /// <param name="ruleChangeNotificationService">Notification service holding the rule change notifications.</param>
        /// <param name="natChangeNotificationService">Notification service holding the NAT rule change notifications.</param>
        /// <param name="cancellationToken">Stops before the first notification is sent; imports then remain unnotified.</param>
        private async Task NotifyImportChanges(NotificationService ruleChangeNotificationService, NotificationService natChangeNotificationService,
            CancellationToken cancellationToken)
        {
            bool natChangeNotificationsConfigured = natChangeNotificationService.Notifications.Count > 0;
            bool notifyRuleChanges = ruleChangeNotificationService.Notifications.Count > 0 && HasRuleChangesToNotify();
            changeReport = null;
            natChangeReport = null;
            // with NAT rule change notifications configured, the rule changes report is also needed to recognize imports with NAT rule changes only
            if (notifyRuleChanges && (natChangeNotificationsConfigured
                || ruleChangeNotificationService.Notifications.Any(notification => notification.Layout != NotificationLayout.SimpleText)))
            {
                changeReport = await GenerateChangeReport(ReportType.Changes, cancellationToken);
            }
            bool onlyNatChangesPossible = changeReport != null && !HasAnyChanges(changeReport);
            if (natChangeNotificationsConfigured || onlyNatChangesPossible)
            {
                // the NAT changes report is needed to decide whether there are any NAT rule changes to notify about
                natChangeReport = await GenerateChangeReport(ReportType.NatChanges, cancellationToken);
            }
            // last checkpoint: once the first notification is sent, all of them are sent and the imports marked as notified
            cancellationToken.ThrowIfCancellationRequested();
            // only for imports with NAT rule changes only, the content of the rule change notifications depends on the
            // NAT rule change notifications reaching someone
            bool ruleChangeNotificationsWaitForNat = notifyRuleChanges && ImportsContainOnlyNatChanges(changeReport, natChangeReport);
            if (notifyRuleChanges && !ruleChangeNotificationsWaitForNat)
            {
                await SendNotifications(ruleChangeNotificationService, CreateBody(), changeReport);
            }
            bool natChangeNotificationsResolvedRecipients = natChangeNotificationsConfigured && HasNatChangesToNotify(natChangeReport)
                && await SendNatChangeNotifications(natChangeNotificationService);
            if (ruleChangeNotificationsWaitForNat)
            {
                await SendRuleChangeNotifications(ruleChangeNotificationService, natChangeNotificationsResolvedRecipients);
            }
            await SetImportsNotified();
        }

        /// <summary>
        /// Sends the NAT rule change notifications, with the NAT changes report if it could be generated.
        /// </summary>
        /// <param name="natChangeNotificationService">Notification service holding the NAT rule change notifications.</param>
        /// <returns>True if at least one NAT rule change notification resolved a recipient.</returns>
        private async Task<bool> SendNatChangeNotifications(NotificationService natChangeNotificationService)
        {
            string natBody = natChangeReport != null ? CreateNatChangesBody(natChangeReport) : CreateBody();
            bool recipientsResolved = await SendNotifications(natChangeNotificationService, natBody, natChangeReport);
            if (!recipientsResolved)
            {
                Log.WriteWarning(LogMessageTitle, "No NAT rule change notification resolved a recipient.");
            }
            return recipientsResolved;
        }

        /// <summary>
        /// Rule change notifications are sent for security-relevant rule changes and, if configured, for object changes.
        /// Imports with object changes only are also found if NAT rule change notifications are configured,
        /// these must not trigger rule change notifications unless object changes are to be notified.
        /// </summary>
        /// <returns>True if the rule change notifications have to be sent.</returns>
        private bool HasRuleChangesToNotify()
        {
            return userConfig.GlobalConfig!.ImpChangeIncludeObjectChanges || importsToNotify.Any(import => import.RelevantChanges > 0);
        }

        /// <summary>
        /// NAT rule change notifications are sent if the NAT changes report contains changes of NAT rules or of objects,
        /// services or users used in NAT rules. If the report could not be generated, they are sent anyway (without report),
        /// as NAT rule changes cannot be ruled out.
        /// </summary>
        /// <param name="natReport">Generated NAT changes report or null if its generation failed.</param>
        /// <returns>True if the NAT rule change notifications have to be sent.</returns>
        private static bool HasNatChangesToNotify(ReportBase? natReport)
        {
            return natReport == null || HasAnyChanges(natReport);
        }

        /// <summary>
        /// Sends the rule change notifications with the content chosen by <see cref="ChooseRuleChangeNotificationContent"/>.
        /// </summary>
        /// <param name="ruleChangeNotificationService">Notification service holding the rule change notifications.</param>
        /// <param name="natChangeNotificationsResolvedRecipients">True if at least one NAT rule change notification resolved a recipient.</param>
        private async Task SendRuleChangeNotifications(NotificationService ruleChangeNotificationService, bool natChangeNotificationsResolvedRecipients)
        {
            switch (ChooseRuleChangeNotificationContent(changeReport, natChangeReport, natChangeNotificationsResolvedRecipients))
            {
                case RuleChangeNotificationContent.NatChanges when natChangeReport != null:
                    await SendNotifications(ruleChangeNotificationService, CreateNatChangesBody(natChangeReport), natChangeReport);
                    break;
                case RuleChangeNotificationContent.None:
                    Log.WriteDebug(LogMessageTitle, "Imports only contain NAT rule changes, which are reported by the NAT rule change notifications.");
                    break;
                default:
                    await SendNotifications(ruleChangeNotificationService, CreateBody(), changeReport);
                    break;
            }
        }

        /// <summary>
        /// Chooses the content of the rule change notifications. Imports with NAT rule changes only are reported by the
        /// NAT rule change notifications, so that they are not notified twice. If no NAT rule change notification is configured
        /// or none of them resolved a recipient, the empty rule changes report is replaced by the NAT changes report, so that
        /// the changes are not lost.
        /// </summary>
        /// <param name="changeReport">Generated rule changes report or null if it was not needed or its generation failed.</param>
        /// <param name="natReport">Generated NAT changes report or null if it was not needed or its generation failed.</param>
        /// <param name="natChangeNotificationsResolvedRecipients">True if at least one NAT rule change notification resolved a recipient
        /// (also if it only logs the notification).</param>
        /// <returns>Content of the rule change notifications.</returns>
        private static RuleChangeNotificationContent ChooseRuleChangeNotificationContent(ReportBase? changeReport, ReportBase? natReport,
            bool natChangeNotificationsResolvedRecipients)
        {
            if (!ImportsContainOnlyNatChanges(changeReport, natReport))
            {
                return RuleChangeNotificationContent.RuleChanges;
            }
            return natChangeNotificationsResolvedRecipients ? RuleChangeNotificationContent.None : RuleChangeNotificationContent.NatChanges;
        }

        /// <summary>
        /// The imports only contain NAT rule changes (or changes of objects used in NAT rules) if the rule changes report is
        /// empty while the NAT changes report is not.
        /// </summary>
        /// <param name="changeReport">Generated rule changes report or null if it was not needed or its generation failed.</param>
        /// <param name="natReport">Generated NAT changes report or null if it was not needed or its generation failed.</param>
        /// <returns>True if both reports exist and only the NAT changes report contains changes.</returns>
        private static bool ImportsContainOnlyNatChanges(ReportBase? changeReport, ReportBase? natReport)
        {
            return changeReport != null && !HasAnyChanges(changeReport) && natReport != null && HasAnyChanges(natReport);
        }

        /// <summary>
        /// Checks whether a change report contains any rule, object, service or user changes.
        /// </summary>
        /// <param name="report">Generated change report.</param>
        /// <returns>True if the report contains at least one change.</returns>
        private static bool HasAnyChanges(ReportBase report)
        {
            return report.ReportData.ManagementData.Any(management => management.RuleChanges?.Length > 0 || CountObjectChanges(management) > 0);
        }

        /// <summary>
        /// Counts the object, service and user changes of a management in a change report.
        /// </summary>
        /// <param name="management">Management of a generated change report.</param>
        /// <returns>Number of object, service and user changes.</returns>
        private static int CountObjectChanges(ManagementReport management)
        {
            return (management.ObjectChanges?.Length ?? 0) + (management.ServiceChanges?.Length ?? 0) + (management.UserChanges?.Length ?? 0);
        }

        /// <summary>
        /// Sends all notifications of the notification service and updates their last sent date.
        /// </summary>
        /// <param name="notificationService">Notification service holding the notifications to send.</param>
        /// <param name="body">Body of the notifications.</param>
        /// <param name="report">Report to send with the notifications, if any.</param>
        /// <returns>True if at least one notification resolved a recipient, also if it was then only logged or its delivery failed.</returns>
        private static async Task<bool> SendNotifications(NotificationService notificationService, string body, ReportBase? report)
        {
            if (notificationService.Notifications.Count == 0)
            {
                return false;
            }
            bool recipientsResolved = false;
            foreach (FwoNotification notification in notificationService.Notifications)
            {
                NotificationDeliveryResult result = await notificationService.SendNotificationWithResult(notification, null, body, report);
                recipientsResolved |= result != NotificationDeliveryResult.NoRecipients;
            }
            await notificationService.UpdateNotificationsLastSent();
            return recipientsResolved;
        }

        /// <summary>
        /// Looks for imports to notify. Imports with object changes only are included if object changes are to be notified
        /// or if NAT rule change notifications are configured, as object changes may change NAT rules without a new rule version.
        /// </summary>
        /// <param name="natChangeNotificationsConfigured">True if NAT rule change notifications are configured.</param>
        /// <returns>True if there are imports to notify.</returns>
        private async Task<bool> NewImportFound(bool natChangeNotificationsConfigured)
        {
            if (userConfig.GlobalConfig!.ImpChangeIncludeObjectChanges || natChangeNotificationsConfigured)
            {
                importsToNotify = await apiConnection.SendQueryAsync<List<ImportToNotify>>(ReportQueries.getImportsToNotifyForAnyChanges);
            }
            else
            {
                importsToNotify = await apiConnection.SendQueryAsync<List<ImportToNotify>>(ReportQueries.getImportsToNotifyForRuleChanges);
            }

            importedManagements = [];
            foreach (var impMgt in importsToNotify.Select(i => i.MgmtId).Where(m => !importedManagements.Contains(m)))
            {
                importedManagements.Add(impMgt);
            }

            return importsToNotify.Count > 0;
        }

        private async Task<ReportBase?> GenerateChangeReport(ReportType reportType, CancellationToken cancellationToken)
        {
            try
            {
                return await ReportGenerator.GenerateFromTemplate(new ReportTemplate("", await SetFilters(reportType)), apiConnection, userConfig, DefaultInit.DoNothing, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                Log.WriteError(LogMessageTitle, $"Generation of {reportType} report leads to exception.", exception);
                return null;
            }
        }

        private async Task<ReportParams> SetFilters(ReportType reportType)
        {
            deviceFilter.Managements = [];
            var result = await apiConnection.SendQueryAsync<List<ManagementSelect>>(DeviceQueries.getDevicesByManagementOrSuperMgm);
            List<ManagementSelect> selectedManagements = [];

            foreach (ManagementSelect management in result.Where(m => importedManagements.Contains(m.Id)))
            {
                if (management.IsSuperManager)
                {
                    selectedManagements.AddRange(management.subManagers);
                }
                else
                {
                    selectedManagements.Add(management);
                }
            }

            deviceFilter.Managements = [.. selectedManagements.DistinctBy(m => m.Id)];

            deviceFilter.ApplyFullDeviceSelection(true);

            return new((int)reportType, deviceFilter)
            {
                // the NAT changes report only contains changes of objects used in NAT rules, which are always notified
                IncludeObjects = reportType == ReportType.NatChanges || userConfig.GlobalConfig!.ImpChangeIncludeObjectChanges,
                TimeFilter = new()
                {
                    TimeRangeType = TimeRangeType.Fixeddates,
                    StartTime = importsToNotify[0].StopTime,
                    EndTime = importsToNotify[^1].StopTime.AddSeconds(1)
                }
            };
        }

        /// <summary>
        /// Creates the notification body for rule changes, listing the number of security-relevant rule changes per management.
        /// Managements with object changes only are left out unless object changes are to be notified.
        /// </summary>
        /// <returns>Notification body.</returns>
        private string CreateBody()
        {
            StringBuilder body = new();
            foreach (var mgmtId in importedManagements)
            {
                int mgmtCounter = 0;
                foreach (var imp in importsToNotify.Where(x => x.MgmtId == mgmtId))
                {
                    mgmtCounter += imp.RelevantChanges;
                }
                if (mgmtCounter == 0 && !userConfig.GlobalConfig!.ImpChangeIncludeObjectChanges)
                {
                    continue;
                }
                if (body.Length > 0)
                {
                    body.AppendLine();
                    body.AppendLine();
                }
                body.Append($"{importsToNotify.FirstOrDefault(x => x.MgmtId == mgmtId).Mgmt.MgmtName} (id={mgmtId}): {mgmtCounter} {userConfig.GetText("changes")}");
            }
            return body.ToString();
        }

        /// <summary>
        /// Creates the notification body for NAT rule changes, listing the number of NAT rule changes and of changes of
        /// objects used in NAT rules per management.
        /// </summary>
        /// <param name="report">Generated NAT changes report.</param>
        /// <returns>Notification body.</returns>
        private string CreateNatChangesBody(ReportBase report)
        {
            StringBuilder body = new();
            foreach (ManagementReport management in report.ReportData.ManagementData)
            {
                int ruleChanges = management.RuleChanges?.Length ?? 0;
                int objectChanges = CountObjectChanges(management);
                if (ruleChanges == 0 && objectChanges == 0)
                {
                    continue;
                }
                if (body.Length > 0)
                {
                    body.AppendLine();
                    body.AppendLine();
                }
                body.Append($"{management.Name} (id={management.Id}): {ruleChanges} {userConfig.GetText("nat_rule_changes")}");
                if (objectChanges > 0)
                {
                    body.Append($", {objectChanges} {userConfig.GetText("nat_object_changes")}");
                }
            }
            return body.ToString();
        }

        private async Task SetImportsNotified()
        {
            try
            {
                await apiConnection.SendQueryAsync<ReturnId>(ReportQueries.setImportsNotified, new { ids = importsToNotify.ConvertAll(x => x.ControlId) });
            }
            catch (Exception exception)
            {
                Log.WriteError(LogMessageTitle, $"Could not mark imports as notified.", exception);
            }
        }
    }
}
