using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Compliance;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Middleware;
using FWO.Data.Workflow;
using FWO.Logging;
using FWO.Middleware.Server.Services;
using FWO.Recert;
using FWO.Services;
using System.Globalization;
using FWO.Services.Workflow;
using Quartz;

namespace FWO.Middleware.Server.Jobs
{
    /// <summary>
    /// Quartz Job for daily checks
    /// </summary>
    [DisallowConcurrentExecution]
    public class DailyCheckJob : IJob
    {
        private const string LogMessageTitle = "Daily Check";
        private readonly ApiConnection apiConnection;
        private readonly GlobalConfig globalConfig;
        private readonly TokenLifetimeProvider tokenLifetimeProvider;
        private readonly TimeProvider timeProvider;

        /// <summary>
        /// Creates a new daily check job.
        /// </summary>
        /// <param name="apiConnection">GraphQL API connection.</param>
        /// <param name="globalConfig">Global configuration.</param>
        /// <param name="tokenLifetimeProvider">Provider for internal token lifetime defaults.</param>
        /// <param name="timeProvider">Clock used for import age checks.</param>
        public DailyCheckJob(ApiConnection apiConnection, GlobalConfig globalConfig, TokenLifetimeProvider? tokenLifetimeProvider = null, TimeProvider? timeProvider = null)
        {
            this.apiConnection = apiConnection;
            this.globalConfig = globalConfig;
            this.tokenLifetimeProvider = tokenLifetimeProvider ?? new TokenLifetimeProvider();
            this.timeProvider = timeProvider ?? TimeProvider.System;
        }

        /// <inheritdoc />
        public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                HashSet<DailyCheckModule> enabledModules = LoadEnabledModules();

                if (enabledModules.Contains(DailyCheckModule.DemoData))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await CheckDemoData();
                }
                if (enabledModules.Contains(DailyCheckModule.Imports))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await CheckImports();
                }
                if (enabledModules.Contains(DailyCheckModule.RecertRefresh) && globalConfig.RecRefreshDaily)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await RefreshRecert(cancellationToken);
                }
                if (enabledModules.Contains(DailyCheckModule.RecertCheck))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await CheckRecerts(cancellationToken);
                }
                if (enabledModules.Contains(DailyCheckModule.UnansweredInterfaceRequests))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await CheckUnansweredInterfaceRequestsCore(cancellationToken);
                }
                if (enabledModules.Contains(DailyCheckModule.RuleExpiryCheck))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await CheckRuleExpiry(cancellationToken);
                }
                if (enabledModules.Contains(DailyCheckModule.OwnerActiveRules))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await CheckOwnerActiveRules(cancellationToken);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                Log.WriteDebug(LogMessageTitle, $"{nameof(DailyCheckJob)} stopped.");
            }
            catch (Exception exc)
            {
                await AlertHelper.LogErrorsWithAlert(apiConnection, globalConfig, 2, LogMessageTitle, GlobalConst.kDailyCheck, AlertCode.DailyCheckError, exc);
            }
        }

        private HashSet<DailyCheckModule> LoadEnabledModules()
        {
            if (string.IsNullOrWhiteSpace(globalConfig.DailyCheckModules))
            {
                return [.. Enum.GetValues<DailyCheckModule>()];
            }

            try
            {
                List<DailyCheckModule>? modules = System.Text.Json.JsonSerializer.Deserialize<List<DailyCheckModule>>(globalConfig.DailyCheckModules);
                return modules == null
                    ? [.. Enum.GetValues<DailyCheckModule>()]
                    : [.. modules];
            }
            catch (System.Text.Json.JsonException)
            {
                Log.WriteError(LogMessageTitle, $"Could not parse daily check modules config \"{globalConfig.DailyCheckModules}\". Using all modules.");
                return [.. Enum.GetValues<DailyCheckModule>()];
            }
        }

        private async Task RefreshRecert(CancellationToken cancellationToken)
        {
            Log.WriteDebug(LogMessageTitle, "Refresh recert ownerships");
            await RecertRefresh.RecalcRecerts(apiConnection, cancellationToken);
        }

        private async Task CheckRecerts(CancellationToken cancellationToken)
        {
            if (globalConfig.RecCheckActive)
            {
                RecertCheck recertCheck = new(apiConnection, globalConfig, tokenLifetimeProvider, timeProvider);
                int emailsSent = await recertCheck.CheckRecertifications(cancellationToken);
                Log.WriteDebug(LogMessageTitle, $"Recert Check: Sent {emailsSent} emails.");
                await AlertHelper.AddLogEntry(apiConnection, 0, globalConfig.GetText("daily_recert_check"), emailsSent + globalConfig.GetText("emails_sent"), GlobalConst.kDailyCheck);
            }
        }

        private async Task CheckRuleExpiry(CancellationToken cancellationToken)
        {
            RuleExpiryCheck ruleExpiryCheck = new(apiConnection, globalConfig);
            int ruleExpiryEmailsSent = await ruleExpiryCheck.CheckRuleExpiry(cancellationToken);
            Log.WriteDebug(LogMessageTitle, $"Rule Expiry Check: Sent {ruleExpiryEmailsSent} emails.");
            await AlertHelper.AddLogEntry(apiConnection, 0, "Scheduled Daily Rule Expiry Check", ruleExpiryEmailsSent + globalConfig.GetText("emails_sent"), GlobalConst.kDailyCheck);
        }

        private async Task CheckOwnerActiveRules(CancellationToken cancellationToken)
        {
            OwnerActiveRuleCheck ownerActiveRuleCheck = new(apiConnection, globalConfig);
            int ownerActiveRuleEmailsSent = await ownerActiveRuleCheck.CheckActiveRulesByScheduler(cancellationToken);
            Log.WriteDebug(LogMessageTitle, $"Owner Active Rule Check: Sent {ownerActiveRuleEmailsSent} emails.");
            await AlertHelper.AddLogEntry(apiConnection, 0, "Scheduled Daily Owner Active Rule Check", ownerActiveRuleEmailsSent + globalConfig.GetText("emails_sent"), GlobalConst.kDailyCheck);
        }

        private struct DemoDataFlags
        {
            public bool SampleManagementExisting;
            public bool SampleCredentialExisting;
            public bool SampleUserExisting;
            public bool SampleTenantExisting;
            public bool SampleGroupExisting;
            public bool SampleOwnerExisting;

            /// <summary>
            /// Performs the AnyFlagSet operation.
            /// </summary>
            public readonly bool AnyFlagSet()
            {
                return SampleManagementExisting || SampleCredentialExisting || SampleUserExisting
                    || SampleTenantExisting || SampleGroupExisting || SampleOwnerExisting;
            }
        }

        private async Task CheckDemoData()
        {
            DemoDataFlags demoDataFlags = await CheckDemoDataExisting();

            if (demoDataFlags.AnyFlagSet())
            {
                string description = globalConfig.GetText("sample_data_found_in") + (demoDataFlags.SampleManagementExisting ? globalConfig.GetText("managements") + " " : "") +
                                                        (demoDataFlags.SampleCredentialExisting ? globalConfig.GetText("credentials") + " " : "") +
                                                        (demoDataFlags.SampleUserExisting ? globalConfig.GetText("users") + " " : "") +
                                                        (demoDataFlags.SampleTenantExisting ? globalConfig.GetText("tenants") + " " : "") +
                                                        (demoDataFlags.SampleGroupExisting ? globalConfig.GetText("groups") + " " : "") +
                                                        (demoDataFlags.SampleOwnerExisting ? globalConfig.GetText("owners") : "");
                await AlertHelper.SetAlert(apiConnection, globalConfig.GetText("sample_data"), description, GlobalConst.kDailyCheck, AlertCode.SampleDataExisting, new AlertHelper.AdditionalAlertData());
                await AlertHelper.AddLogEntry(apiConnection, 1, globalConfig.GetText("daily_sample_data_check"), description, GlobalConst.kDailyCheck);
            }
            else
            {
                await AlertHelper.AddLogEntry(apiConnection, 0, globalConfig.GetText("daily_sample_data_check"), globalConfig.GetText("no_sample_data_found"), GlobalConst.kDailyCheck);
            }
        }

        private async Task<DemoDataFlags> CheckDemoDataExisting()
        {
            List<Management> managements = await apiConnection.SendQueryAsync<List<Management>>(DeviceQueries.getManagementsDetails);
            List<Credential> credentials = await apiConnection.SendQueryAsync<List<Credential>>(DeviceQueries.getCredentialsWithoutSecrets);
            List<UiUser> users = await apiConnection.SendQueryAsync<List<UiUser>>(AuthQueries.getUsers);
            List<Tenant> tenants = await apiConnection.SendQueryAsync<List<Tenant>>(AuthQueries.getTenants);
            bool sampleGroupExisting = false;
            List<Ldap> connectedLdaps = apiConnection.SendQueryAsync<List<Ldap>>(AuthQueries.getLdapConnections).Result;
            foreach (Ldap currentLdap in connectedLdaps.Where(l => l.IsInternal() && l.HasGroupHandling()))
            {
                List<GroupGetReturnParameters> groups = await currentLdap.GetAllInternalGroups();
                sampleGroupExisting |= groups.Exists(g => new DistName(g.GroupDn).Group.EndsWith(GlobalConst.k_demo));
            }
            List<FwoOwner> owners = await apiConnection.SendQueryAsync<List<FwoOwner>>(OwnerQueries.getOwners);

            return new()
            {
                SampleManagementExisting = managements.Exists(m => m.Name.EndsWith(GlobalConst.k_demo)),
                SampleCredentialExisting = credentials.Exists(c => c.Name.EndsWith(GlobalConst.k_demo)),
                SampleUserExisting = users.Exists(u => u.Name.EndsWith(GlobalConst.k_demo)),
                SampleTenantExisting = tenants.Exists(t => t.Name.EndsWith(GlobalConst.k_demo)),
                SampleGroupExisting = sampleGroupExisting,
                SampleOwnerExisting = owners.Exists(o => o.Name.EndsWith(GlobalConst.k_demo))
            };
        }

        private async Task CheckImports()
        {
            List<ImportStatus> importStati = await apiConnection.SendQueryAsync<List<ImportStatus>>(MonitorQueries.getImportStatus);
            int importIssues = 0;
            object jsonData;
            foreach (ImportStatus imp in importStati.Where(x => !x.ImportDisabled))
            {
                if (imp.LastIncompleteImport != null && imp.LastIncompleteImport.Length > 0)
                {
                    if (imp.LastIncompleteImport[0].StartTime < timeProvider.GetUtcNow().LocalDateTime.AddHours(-globalConfig.MaxImportDuration))
                    {
                        jsonData = imp.LastIncompleteImport;
                        await AlertHelper.SetAlert(apiConnection, globalConfig.GetText("import"), globalConfig.GetText("E7011"), GlobalConst.kDailyCheck, AlertCode.ImportRunningTooLong, new AlertHelper.AdditionalAlertData { MgmtId = imp.MgmId, JsonData = jsonData });
                        importIssues++;
                    }
                }
                else if (imp.LastImport == null || imp.LastImport.Length == 0)
                {
                    jsonData = imp;
                    await AlertHelper.SetAlert(apiConnection, globalConfig.GetText("import"), globalConfig.GetText("E7012"), GlobalConst.kDailyCheck, AlertCode.NoImport, new AlertHelper.AdditionalAlertData { MgmtId = imp.MgmId, JsonData = jsonData });
                    importIssues++;
                }
                else if (imp.LastImportAttempt != null && imp.LastImportAttempt < timeProvider.GetUtcNow().LocalDateTime.AddHours(-globalConfig.MaxImportInterval))
                {
                    jsonData = imp;
                    await AlertHelper.SetAlert(apiConnection, globalConfig.GetText("import"), globalConfig.GetText("E7013"), GlobalConst.kDailyCheck, AlertCode.SuccessfulImportOverdue, new AlertHelper.AdditionalAlertData { MgmtId = imp.MgmId, JsonData = jsonData });
                    importIssues++;
                }
            }
            await AlertHelper.AddLogEntry(apiConnection, importIssues != 0 ? 1 : 0, globalConfig.GetText("daily_importer_check"),
                importIssues != 0 ? importIssues + globalConfig.GetText("import_issues_found") : globalConfig.GetText("no_import_issues_found"), GlobalConst.kDailyCheck);
        }

        private async Task CheckUnansweredInterfaceRequestsCore(CancellationToken cancellationToken)
        {
            int emailsSent = 0;
            List<Ldap> connectedLdaps = await apiConnection.SendQueryAsync<List<Ldap>>(AuthQueries.getLdapConnections);
            List<UserGroup> OwnerGroups = await MiddlewareServerServices.GetInternalGroups(connectedLdaps);
            using UserConfig userConfig = UserConfig.ForGlobalSettings(globalConfig, apiConnection, globalConfig.DefaultLanguage);
            WfHandler wfHandler = new(userConfig, apiConnection, WorkflowPhases.implementation, OwnerGroups,
                new ComplianceRequestedRulePolicyChecker(userConfig, apiConnection))
            { SystemContext = true };
            await wfHandler.Init();
            NotificationService notificationService = await NotificationService.CreateAsync(
                NotificationClient.InterfaceRequest,
                globalConfig,
                apiConnection,
                connectedLdaps,
                OwnerGroups);

            foreach (var notification in notificationService.Notifications
                .Where(notification => notification.Deadline == NotificationDeadline.RequestDate))
            {
                cancellationToken.ThrowIfCancellationRequested();
                SchedulerInterval repeatInterval = notification.RepeatIntervalAfterDeadline ?? SchedulerInterval.Days;
                int cutOffPeriod = GetInterfaceRequestCutOffPeriod(notification, repeatInterval);
                List<WfTicket> unansweredTickets = await wfHandler.GetOpenTickets(WfTaskType.new_interface.ToString(),
                    cutOffPeriod,
                    repeatInterval);
                emailsSent += await ProcessUnansweredInterfaceRequestNotification(notification, unansweredTickets, notificationService, cancellationToken);
            }
            await notificationService.UpdateNotificationsLastSent();
            Log.WriteDebug(LogMessageTitle, $"Unanswered Interface Requests Check: Sent {emailsSent} emails.");
        }

        /// <summary>
        /// Processes all unanswered interface-request tickets for one notification definition.
        /// </summary>
        /// <param name="notification">Notification definition to process.</param>
        /// <param name="unansweredTickets">Open interface-request tickets to evaluate.</param>
        /// <param name="notificationService">Service used to deliver or suppress notifications.</param>
        /// <param name="cancellationToken">Token used to cancel processing between tickets.</param>
        /// <returns>Number of emails sent for the supplied tickets.</returns>
        private async Task<int> ProcessUnansweredInterfaceRequestNotification(FwoNotification notification,
            List<WfTicket> unansweredTickets, NotificationService notificationService, CancellationToken cancellationToken)
        {
            int emailsSent = 0;
            foreach (WfTicket ticket in unansweredTickets)
            {
                cancellationToken.ThrowIfCancellationRequested();
                emailsSent += await ProcessUnansweredInterfaceRequestTicket(notification, ticket, notificationService);
            }
            return emailsSent;
        }

        /// <summary>
        /// Processes one unanswered interface-request ticket.
        /// </summary>
        /// <param name="notification">Notification definition to process.</param>
        /// <param name="ticket">Unanswered interface-request ticket.</param>
        /// <param name="notificationService">Service used to deliver or suppress the notification.</param>
        /// <returns>Number of emails sent for the ticket.</returns>
        private async Task<int> ProcessUnansweredInterfaceRequestTicket(FwoNotification notification, WfTicket ticket,
            NotificationService notificationService)
        {
            WfReqTask? requestTask = ticket.Tasks.FirstOrDefault(r => r.TaskType == WfTaskType.new_interface.ToString());
            FwoOwner? owner = requestTask?.Owners.FirstOrDefault()?.Owner;
            if (owner == null)
            {
                Log.WriteWarning(LogMessageTitle,
                    $"No owner could be resolved for unanswered interface request ticket {ticket.Id} in notification {notification.Id}.");
                return 0;
            }

            if (!FWO.Services.NotificationScheduleHelper.IsNotificationDue(owner, ticket.CreationDate, notification, globalConfig.InstallationZone()))
            {
                Log.WriteDebug(LogMessageTitle,
                    $"Reminder notification {notification.Id} is not due for unanswered interface request ticket {ticket.Id}.");
                return 0;
            }

            if (!InterfaceRequestNotificationGuard.IsActiveOwner(owner))
            {
                await SuppressInterfaceRequestNotification(notification, ticket, owner, notificationService,
                    "Requested owner is not active.", includePlaceholders: true);
                return 0;
            }

            if (!InterfaceRequestNotificationGuard.HasRequiredRequestContext(ticket, requestTask))
            {
                await SuppressInterfaceRequestNotification(notification, ticket, owner, notificationService,
                    "Interface request is incomplete.");
                return 0;
            }

            FwoOwner? requestingOwner = await GetRequestingOwner(requestTask!.GetAddInfoIntValue(AdditionalInfoKeys.ReqOwner));
            if (requestingOwner == null)
            {
                await SuppressInterfaceRequestNotification(notification, ticket, owner, notificationService,
                    "Requesting owner could not be resolved.");
                return 0;
            }

            NotificationPlaceholderResolver.NotificationPlaceholderValues placeholderValues =
                BuildRequestPlaceholderValuesFromOwner(ticket, owner, requestingOwner);
            int sentForTicket = await notificationService.SendNotification(notification, owner,
                resolvedDeadline: ticket.CreationDate, placeholderValues: placeholderValues);
            if (sentForTicket == 0)
            {
                Log.WriteWarning(LogMessageTitle,
                    $"Reminder notification {notification.Id} was due for unanswered interface request ticket {ticket.Id}, but no email was sent. Check recipient resolution and due settings.");
            }
            return sentForTicket;
        }

        /// <summary>
        /// Records an intentionally suppressed interface-request notification.
        /// </summary>
        /// <param name="notification">Notification definition being suppressed.</param>
        /// <param name="ticket">Ticket associated with the notification.</param>
        /// <param name="owner">Requested owner associated with the ticket.</param>
        /// <param name="notificationService">Service used to write the suppression record.</param>
        /// <param name="reason">Reason why delivery was suppressed.</param>
        /// <param name="includePlaceholders">Whether request-specific subject placeholders should be resolved.</param>
        private async Task SuppressInterfaceRequestNotification(FwoNotification notification, WfTicket ticket, FwoOwner owner,
            NotificationService notificationService, string reason, bool includePlaceholders = false)
        {
            NotificationPlaceholderResolver.NotificationPlaceholderValues? placeholderValues = includePlaceholders
                ? await BuildRequestPlaceholderValues(ticket, owner)
                : null;
            Log.WriteDebug(LogMessageTitle,
                $"Skipping notification {notification.Id} for unanswered interface request ticket {ticket.Id}. Reason: {reason}");
            await notificationService.LogSuppressedNotification(notification, reason, owner, placeholderValues, ticket.CreationDate);
        }

        /// <summary>
        /// Calculates the ticket creation cut-off period for unanswered interface request notifications.
        /// </summary>
        /// <param name="notification">Notification to evaluate.</param>
        /// <param name="interval">Repeat interval used for ticket lookup.</param>
        /// <returns>Cut-off period in units of the given interval.</returns>
        private static int GetInterfaceRequestCutOffPeriod(FwoNotification notification, SchedulerInterval interval)
        {
            long initialOffset = notification.InitialOffsetAfterDeadline ?? 0;
            long repeatOffset = notification.RepeatOffsetAfterDeadline ?? 0;
            long repetitions = notification.RepetitionsAfterDeadline ?? 0;
            long cutOffPeriod = initialOffset + repeatOffset * (repetitions + 1);
            long maxCutOffPeriod = GetMaximumCutOffPeriod(interval);
            return (int)Math.Max(0, Math.Min(cutOffPeriod, maxCutOffPeriod));
        }

        /// <summary>
        /// Returns the maximum supported cut-off period for the configured interval.
        /// </summary>
        /// <param name="interval">Repeat interval used for ticket lookup.</param>
        /// <returns>Maximum supported cut-off period in interval units.</returns>
        private static long GetMaximumCutOffPeriod(SchedulerInterval interval)
        {
            DateTime referenceDate = DateTime.UtcNow.Date;
            return interval switch
            {
                SchedulerInterval.Days => (long)(referenceDate - DateTime.MinValue.Date).TotalDays,
                SchedulerInterval.Weeks => (long)(referenceDate - DateTime.MinValue.Date).TotalDays / GlobalConst.kDaysPerWeek,
                SchedulerInterval.Months => ((referenceDate.Year - DateTime.MinValue.Year) * GlobalConst.kMonthsPerYear) + referenceDate.Month - DateTime.MinValue.Month,
                _ => throw new NotSupportedException("Time interval is not supported."),
            };
        }

        private async Task<NotificationPlaceholderResolver.NotificationPlaceholderValues> BuildRequestPlaceholderValues(WfTicket ticket, FwoOwner owner)
        {
            WfReqTask? reqTask = ticket.Tasks.FirstOrDefault(r => r.TaskType == WfTaskType.new_interface.ToString());
            FwoOwner? requestingOwner = await GetRequestingOwner(reqTask?.GetAddInfoIntValue(AdditionalInfoKeys.ReqOwner));
            return BuildRequestPlaceholderValuesFromOwner(ticket, owner, requestingOwner);
        }

        /// <summary>
        /// Builds interface-request placeholder values using an already resolved requesting owner.
        /// </summary>
        /// <param name="ticket">Workflow ticket containing the interface request.</param>
        /// <param name="owner">Requested owner associated with the interface.</param>
        /// <param name="requestingOwner">Owner representing the requesting application, if resolved.</param>
        /// <returns>Resolved placeholder values for the interface-request notification.</returns>
        private NotificationPlaceholderResolver.NotificationPlaceholderValues BuildRequestPlaceholderValuesFromOwner(
            WfTicket ticket, FwoOwner owner, FwoOwner? requestingOwner)
        {
            WfReqTask? reqTask = ticket.Tasks.FirstOrDefault(r => r.TaskType == WfTaskType.new_interface.ToString());
            FwoOwner effectiveRequestingOwner = requestingOwner ?? new FwoOwner();
            string interfaceName = reqTask?.Title ?? globalConfig.GetText("interface");
            string interfaceUrl = ConstructLink(owner, reqTask);
            return new NotificationPlaceholderResolver.NotificationPlaceholderValues
            {
                Application = owner,
                RequestingOwner = effectiveRequestingOwner,
                InterfaceName = interfaceName,
                InterfaceLinkText = globalConfig.GetText("request_interface"),
                InterfaceLinkUrl = interfaceUrl,
                NewInterfaceName = interfaceName,
                NewInterfaceLinkText = globalConfig.GetText("request_interface"),
                NewInterfaceLinkUrl = interfaceUrl,
                Reason = reqTask?.Reason ?? ticket.Reason ?? "",
                UserName = ticket.Requester?.Name ?? "",
                RequesterName = string.IsNullOrWhiteSpace(ticket.RequesterDisplayName) ? ticket.RequesterDn ?? "" : ticket.RequesterDisplayName,
                RequestDate = globalConfig.InstallationDate(ticket.CreationDate).ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)
            };
        }

        private async Task<FwoOwner?> GetRequestingOwner(int? ownerId)
        {
            FwoOwner? reqOwner = null;
            if (ownerId != null)
            {
                try
                {
                    reqOwner = await apiConnection.SendQueryAsync<FwoOwner>(OwnerQueries.getOwnerById, new { id = ownerId });
                }
                catch (Exception exc)
                {
                    await AlertHelper.LogErrorsWithAlert(apiConnection, globalConfig, 2, LogMessageTitle, GlobalConst.kDailyCheck, AlertCode.DailyCheckError, exc);
                }
            }
            return reqOwner;
        }

        private string ConstructLink(FwoOwner owner, WfReqTask? reqTask)
        {
            int? connId = reqTask?.GetAddInfoIntValue(AdditionalInfoKeys.ConnId);
            return $"{globalConfig.UiHostName}/{PageName.Modelling}/{owner.ExtAppId}/{connId}";
        }
    }
}
