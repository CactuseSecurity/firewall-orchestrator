using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Config.File;
using FWO.Data;
using FWO.Data.Report;
using FWO.Logging;
using FWO.Middleware.Server.Controllers;
using FWO.Middleware.Server.Services;
using FWO.Report;
using FWO.Services;
using Quartz;

namespace FWO.Middleware.Server.Jobs
{
    /// <summary>
    /// Quartz job that checks report schedules and generates reports when due.
    /// </summary>
    [DisallowConcurrentExecution]
    public class ReportJob : IJob
    {
        private const string LogMessageTitle = "Report Scheduling";
        private static readonly TimeSpan CheckScheduleInterval = TimeSpan.FromMinutes(1);

        private readonly ApiConnection apiConnectionScheduler;
        private readonly GlobalConfig? scheduleConfig;
        private readonly JwtWriter jwtWriter;
        private readonly TokenLifetimeProvider tokenLifetimeProvider;
        private readonly TimeProvider timeProvider;
        private readonly string apiServerUri;

        /// <summary>
        /// Creates a new report scheduling job.
        /// </summary>
        /// <param name="apiConnectionScheduler">API connection used by the scheduler.</param>
        /// <param name="jwtWriter">JWT writer to authorize users.</param>
        /// <param name="tokenLifetimeProvider">Provider for token lifetime defaults.</param>
        /// <param name="timeProvider">Clock used to detect due schedules and stamp generated reports.</param>
        /// <param name="scheduleConfig">Installation clock for recurring reports.</param>
        public ReportJob(ApiConnection apiConnectionScheduler, JwtWriter jwtWriter, TokenLifetimeProvider? tokenLifetimeProvider = null, TimeProvider? timeProvider = null, GlobalConfig? scheduleConfig = null)
        {
            this.apiConnectionScheduler = apiConnectionScheduler;
            this.scheduleConfig = scheduleConfig;
            this.jwtWriter = jwtWriter;
            this.tokenLifetimeProvider = tokenLifetimeProvider ?? new TokenLifetimeProvider();
            this.timeProvider = timeProvider ?? TimeProvider.System;
            apiServerUri = ConfigFile.ApiServerUri ?? throw new ArgumentException("Missing api server url on startup.");
        }

        /// <inheritdoc />
        public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
        {
            try
            {
                Log.WriteDebug(LogMessageTitle, "Process started");
                DateTimeOffset nowRounded = RoundDownInstant(timeProvider.GetUtcNow(), CheckScheduleInterval);
                List<ReportSchedule> scheduledReports = await apiConnectionScheduler.SendQueryAsync<List<ReportSchedule>>(ReportQueries.getReportSchedules);

                if (scheduledReports is null || scheduledReports.Count == 0)
                {
                    return;
                }

                await Parallel.ForEachAsync(scheduledReports, new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount, CancellationToken = cancellationToken },
                    async (reportSchedule, ct) => await ProcessScheduledReport(reportSchedule, nowRounded, ct));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                Log.WriteDebug(LogMessageTitle, $"{nameof(ReportJob)} stopped.");
            }
        }

        /// <summary>
        /// Generates the report of a schedule if one of its runs is due at the current check.
        /// </summary>
        /// <remarks>
        /// The schedule start is a wall clock of the installation, so runs are advanced in wall-clock time
        /// (AddDays/AddMonths) but compared as instants. A run inside the spring gap is due at the first valid
        /// time after the gap, and a run in the hour that occurs twice in autumn is due only at its first occurrence.
        /// </remarks>
        /// <param name="reportSchedule">Schedule to check.</param>
        /// <param name="nowRounded">Current check time, rounded down to the check interval.</param>
        /// <param name="ct">Cancellation token.</param>
        private async Task ProcessScheduledReport(ReportSchedule reportSchedule, DateTimeOffset nowRounded, CancellationToken ct)
        {
            try
            {
                if (reportSchedule.Active)
                {
                    if (!reportSchedule.HasValidRepeatOffset())
                    {
                        // an offset below 1 never moves the start time forward, so the loop below would not end
                        Log.WriteError(LogMessageTitle, $"Scheduled report \"{reportSchedule.Name}\" with id \"{reportSchedule.Id}\" is skipped: " +
                            $"repeat offset {reportSchedule.RepeatOffset} is not positive for interval {reportSchedule.RepeatInterval}.");
                        return;
                    }
                    TimeZoneInfo zone = scheduleConfig?.InstallationZone(timeProvider.LocalTimeZone) ?? timeProvider.LocalTimeZone;
                    reportSchedule.StartTime = SkipElapsedDayIntervals(reportSchedule, nowRounded, zone);
                    // Add schedule interval as long as schedule time is smaller than current time
                    while (GetDueInstant(reportSchedule.StartTime, zone) < nowRounded)
                    {
                        reportSchedule.StartTime = reportSchedule.RepeatInterval switch
                        {
                            SchedulerInterval.Days => reportSchedule.StartTime.AddDays(reportSchedule.RepeatOffset),
                            SchedulerInterval.Weeks => reportSchedule.StartTime.AddDays(reportSchedule.RepeatOffset * GlobalConst.kDaysPerWeek),
                            SchedulerInterval.Months => reportSchedule.StartTime.AddMonths(reportSchedule.RepeatOffset),
                            SchedulerInterval.Years => reportSchedule.StartTime.AddYears(reportSchedule.RepeatOffset),
                            SchedulerInterval.Never => reportSchedule.StartTime.AddYears(42_42),
                            _ => throw new NotSupportedException("Time interval is not supported."),
                        };
                    }

                    if (GetDueInstant(reportSchedule.StartTime, zone) == nowRounded)
                    {
                        ct.ThrowIfCancellationRequested();
                        DateTime localNowRounded = TimeZoneInfo.ConvertTime(nowRounded, zone).DateTime;
                        await GenerateReport(reportSchedule, localNowRounded, ct);
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                Log.WriteDebug(LogMessageTitle, $"{nameof(ReportJob)} stopped.");
            }
            catch (Exception exception)
            {
                Log.WriteError(LogMessageTitle, "Checking scheduled reports lead to exception.", exception);
            }
        }

        /// <summary>
        /// Moves the start time of a daily or weekly schedule forward by whole intervals to shortly before the current check,
        /// so that the stepping loop runs only a few times even for a start time far in the past.
        /// </summary>
        /// <remarks>
        /// Adding days is exact in wall-clock time, so the result is a run time that stepping one interval at a time reaches as well.
        /// One interval (at least one day) is kept as margin, so the result stays before the current check across DST changes.
        /// Months and years are not skipped: AddMonths clamps the day of month, so a jump could give another run time than stepping.
        /// </remarks>
        /// <param name="reportSchedule">Schedule whose start time is advanced.</param>
        /// <param name="nowRounded">Current check time, rounded down to the check interval.</param>
        /// <param name="zone">Time zone of the schedule's wall clock.</param>
        /// <returns>The advanced start time, or the unchanged start time if nothing can be skipped.</returns>
        private static DateTime SkipElapsedDayIntervals(ReportSchedule reportSchedule, DateTimeOffset nowRounded, TimeZoneInfo zone)
        {
            DateTime startTime = reportSchedule.StartTime;
            long intervalDays = reportSchedule.RepeatInterval switch
            {
                SchedulerInterval.Days => reportSchedule.RepeatOffset,
                SchedulerInterval.Weeks => (long)reportSchedule.RepeatOffset * GlobalConst.kDaysPerWeek,
                _ => 0
            };
            DateTime localNow = TimeZoneInfo.ConvertTime(nowRounded, zone).DateTime;
            if (intervalDays <= 0 || startTime >= localNow)
            {
                return startTime;
            }

            long elapsedDays = (localNow - startTime).Ticks / TimeSpan.TicksPerDay;
            long skippedIntervals = (elapsedDays / intervalDays) - 1;
            if (skippedIntervals <= 0)
            {
                return startTime;
            }
            return startTime.AddDays(skippedIntervals * intervalDays);
        }

        private async Task GenerateReport(ReportSchedule reportSchedule, DateTime dateTimeNowRounded, CancellationToken token)
        {
            ApiConnection? apiConnectionUserContext = null;
            UserConfig? userConfig = null;

            try
            {
                Log.WriteInfo(LogMessageTitle, $"Generating scheduled report \"{reportSchedule.Name}\" with id \"{reportSchedule.Id}\" for user \"{reportSchedule.ScheduleOwningUser.Name}\" with id \"{reportSchedule.ScheduleOwningUser.DbId}\" ...");

                (apiConnectionUserContext, userConfig) = await InitUserEnvironment(reportSchedule);
                if (apiConnectionUserContext == null || userConfig == null)
                {
                    return;
                }

                ReportFile reportFile = new()
                {
                    Name = $"{reportSchedule.Name}_{dateTimeNowRounded:yyyy-MM-dd}",
                    GenerationDateStart = timeProvider.GetUtcNow().UtcDateTime,
                    TemplateId = reportSchedule.Template.Id,
                    OwningUserId = reportSchedule.ScheduleOwningUser.DbId,
                    Type = reportSchedule.Template.ReportParams.ReportType,
                };

                await apiConnectionUserContext.SendQueryAsync<object>(ReportQueries.countReportSchedule, new { report_schedule_id = reportSchedule.Id });
                await AdaptDeviceFilter(reportSchedule.Template.ReportParams, apiConnectionUserContext);

                ReportBase? report = await ReportGenerator.GenerateFromTemplate(reportSchedule.Template, apiConnectionUserContext, userConfig, DefaultInit.DoNothing, token);
                // a canceled generation returns a partial report, which must neither be archived nor sent
                token.ThrowIfCancellationRequested();
                if (report != null)
                {
                    await report.GetObjectsInReport(int.MaxValue, apiConnectionUserContext, _ => Task.CompletedTask);
                    token.ThrowIfCancellationRequested();

                    await WriteReportFile(report, reportSchedule.OutputFormat, reportFile, timeProvider);
                    token.ThrowIfCancellationRequested();

                    Log.WriteInfo(LogMessageTitle, $"Scheduled report \"{reportSchedule.Name}\" with id \"{reportSchedule.Id}\" for user \"{reportSchedule.ScheduleOwningUser.Name}\" with id \"{reportSchedule.ScheduleOwningUser.DbId}\" successfully generated.");

                    if (reportSchedule.Archive)
                    {
                        await SaveReportToArchive(reportFile, report.SetDescription(), apiConnectionUserContext);
                    }

                    if (reportSchedule.Notifications.Count != 0)
                    {
                        token.ThrowIfCancellationRequested();
                        await TrySendReportViaEmail(reportSchedule, report, userConfig);
                    }
                }
                else
                {
                    Log.WriteInfo(LogMessageTitle, $"Scheduled report \"{reportSchedule.Name}\" with id \"{reportSchedule.Id}\" for user \"{reportSchedule.ScheduleOwningUser.Name}\" with id \"{reportSchedule.ScheduleOwningUser.DbId}\" was empty.");
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                Log.WriteDebug(LogMessageTitle, $"{nameof(ReportJob)} stopped.");
            }
            catch (Exception exception)
            {
                Log.WriteError(LogMessageTitle, $"Generating scheduled report \"{reportSchedule.Name}\" with id \"{reportSchedule.Id}\" lead to exception.", exception);
            }
            finally
            {
                userConfig?.Dispose();
                userConfig = null; // Clear reference to prevent memory leak through exception stack traces
                apiConnectionUserContext?.Dispose();
                apiConnectionUserContext = null; // Clear reference to prevent memory leak through exception stack traces
            }
        }

        /// <summary>
        /// Authorizes the schedule owning user and builds the API connection and user config the report is generated with.
        /// </summary>
        /// <returns>Both null if the report must not be generated for this user.</returns>
        protected virtual async Task<(ApiConnection?, UserConfig?)> InitUserEnvironment(ReportSchedule reportSchedule)
        {
            ApiConnection? apiConnectionUserContext = null;
            UserConfig? userConfig = null;
            try
            {
                (apiConnectionUserContext, userConfig) = await CreateAuthorizedUserContext(reportSchedule);

                ReportType reportType = (ReportType)reportSchedule.Template.ReportParams.ReportType;
                if (reportType.IsModellingReport() || reportType.IsWorkflowReport())
                {
                    userConfig.User.Roles = reportSchedule.ScheduleOwningUser.Roles;
                    userConfig.User.Groups = reportSchedule.ScheduleOwningUser.Groups;
                    await UiUserHandler.GetOwnershipsFromOwnerLdap(apiConnectionScheduler, userConfig.User);
                    Log.WriteDebug(LogMessageTitle, $"Scheduled report context: reportType={reportType}, reqOwnerBased={userConfig.ReqOwnerBased}, userId={userConfig.User.DbId}, roles=[{string.Join(", ", userConfig.User.Roles)}], groupCount={userConfig.User.Groups.Count}, ownershipCount={userConfig.User.Ownerships.Count}, ownerIds=[{string.Join(", ", userConfig.User.Ownerships)}]");
                }

                if (reportType.IsModellingReport())
                {
                    bool canAccessAllOwners = reportSchedule.ScheduleOwningUser.Roles.Contains(Roles.Admin)
                        || reportSchedule.ScheduleOwningUser.Roles.Contains(Roles.Auditor);
                    if (!canAccessAllOwners
                        && !userConfig.User.Ownerships.Contains(reportSchedule.Template.ReportParams.ModellingFilter.SelectedOwner.Id)
                        && !userConfig.User.Ownerships.Contains(0))
                    {
                        Log.WriteInfo(LogMessageTitle, "Report not generated as owner is not valid anymore.");
                        UserConfig rejectedUserConfig = userConfig;
                        userConfig = null;
                        rejectedUserConfig.Dispose();
                        ApiConnection rejectedApiConnection = apiConnectionUserContext;
                        apiConnectionUserContext = null;
                        rejectedApiConnection.Dispose();
                        return (null, null);
                    }
                }

                return (apiConnectionUserContext, userConfig);
            }
            catch
            {
                userConfig?.Dispose();
                apiConnectionUserContext?.Dispose();
                throw;
            }
        }

        /// <summary>Authorizes the schedule owner and creates their API and configuration context.</summary>
        protected virtual async Task<(ApiConnection, UserConfig)> CreateAuthorizedUserContext(ReportSchedule reportSchedule)
        {
            string jwt = await AuthorizeScheduleOwner(reportSchedule);
            ApiConnection? apiConnectionUserContext = null;
            GlobalConfig? globalConfig = null;
            try
            {
                apiConnectionUserContext = new GraphQlApiConnection(apiServerUri, jwt);
                globalConfig = await GlobalConfig.ConstructAsync(apiConnectionUserContext, exitOnFailure: false);
                UserConfig userConfig = await UserConfig.ConstructAsync(globalConfig, apiConnectionUserContext, reportSchedule.ScheduleOwningUser.DbId, owningGlobalConfig: true);
                globalConfig = null; // ownership was transferred to userConfig
                return (apiConnectionUserContext, userConfig);
            }
            catch
            {
                globalConfig?.Dispose();
                apiConnectionUserContext?.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Authorizes the user who owns a scheduled report.
        /// </summary>
        protected virtual async Task<string> AuthorizeScheduleOwner(ReportSchedule reportSchedule)
        {
            List<Ldap> connectedLdaps = await apiConnectionScheduler.SendQueryAsync<List<Ldap>>(AuthQueries.getLdapConnections);
            AuthManager authManager = new(jwtWriter, connectedLdaps, apiConnectionScheduler, tokenLifetimeProvider);
            return await authManager.AuthorizeUserAsync(reportSchedule.ScheduleOwningUser, validatePassword: false);
        }

        private static async Task AdaptDeviceFilter(ReportParams reportParams, ApiConnection apiConnectionUser)
        {
            try
            {
                if (reportParams.IsManagementRulebaseView())
                {
                    // scoped by the selected rulebases, which may belong to managements without any gateway
                    return;
                }
                if (!reportParams.DeviceFilter.IsAnyDeviceFilterSet())
                {
                    // For scheduling no device selection means "all".
                    reportParams.DeviceFilter.Managements = await apiConnectionUser.SendQueryAsync<List<ManagementSelect>>(DeviceQueries.getDevicesByManagement);
                    reportParams.DeviceFilter.ApplyFullDeviceSelection(true);
                }

                if (reportParams.ReportType == (int)ReportType.UnusedRules)
                {
                    reportParams.DeviceFilter = (await ReportDevicesBase.GetUsageDataUnsupportedDevices(apiConnectionUser, reportParams.DeviceFilter)).reducedDeviceFilter;
                }
            }
            catch (Exception)
            {
                Log.WriteError(LogMessageTitle, "Could not adapt device filter.");
                throw;
            }
        }

        private static async Task WriteReportFile(ReportBase report, List<FileFormat> fileFormats, ReportFile reportFile, TimeProvider timeProvider)
        {
            reportFile.Json = report.ExportToJson();
            foreach (FileFormat format in fileFormats)
            {
                switch (format.Name)
                {
                    case GlobalConst.kCsv:
                        if (report.ReportType.SupportsCsvExport(report.ReportData.WorkflowFilter.DetailedView))
                        {
                            reportFile.Csv = report.ExportToCsv();
                        }
                        else
                        {
                            Log.WriteInfo(LogMessageTitle, $"Skipping CSV export for report schedule output because report type {report.ReportType} does not support CSV in the current configuration.");
                        }
                        break;

                    case GlobalConst.kHtml:
                        reportFile.Html = report.ExportToHtml();
                        break;

                    case GlobalConst.kPdf:
                        string html = report.ExportToHtml();
                        reportFile.Pdf = await report.ToPdf(html);
                        break;

                    case GlobalConst.kJson:
                        break;

                    default:
                        throw new NotSupportedException("Output format is not supported.");
                }
            }

            reportFile.GenerationDateEnd = timeProvider.GetUtcNow().UtcDateTime;
        }

        private static async Task SaveReportToArchive(ReportFile reportFile, string desc, ApiConnection apiConnectionUser)
        {
            try
            {
                var queryVariables = new
                {
                    report_name = reportFile.Name,
                    report_start_time = reportFile.GenerationDateStart,
                    report_end_time = reportFile.GenerationDateEnd,
                    report_owner_id = reportFile.OwningUserId,
                    report_template_id = reportFile.TemplateId,
                    report_pdf = reportFile.Pdf,
                    report_csv = reportFile.Csv,
                    report_html = reportFile.Html,
                    report_json = reportFile.Json,
                    report_type = reportFile.Type,
                    description = desc,
                    read_only = false,
                };

                await apiConnectionUser.SendQueryAsync<object>(ReportQueries.addGeneratedReport, queryVariables);
            }
            catch (Exception)
            {
                Log.WriteError(LogMessageTitle, $"Could not save report \"{reportFile.Name}\".");
                throw;
            }
        }

        /// <summary>
        /// Sends report emails via the notification service for all persisted report notifications on the schedule.
        /// </summary>
        public async Task TrySendReportViaEmail(ReportSchedule reportSchedule, ReportBase report, UserConfig? userConfig = null)
        {
            if (userConfig?.GlobalConfig is GlobalConfig globalConfig)
            {
                NotificationService notificationService = await NotificationService.CreateAsync(NotificationClient.Report, globalConfig, apiConnectionScheduler);
                await notificationService.SendBundledNotifications(reportSchedule.Notifications, null, null, report);

                int updatedNotifications = await notificationService.UpdateNotificationsLastSent();
                if (updatedNotifications > 0)
                {
                    Log.WriteInfo(LogMessageTitle, "Report email notifications sent successfully.");
                }
            }
        }


        private static DateTime RoundDown(DateTime dateTime, TimeSpan roundInterval)
        {
            long delta = dateTime.Ticks % roundInterval.Ticks;
            return new DateTime(dateTime.Ticks - delta, dateTime.Kind);
        }

        /// <summary>
        /// Rounds an instant down to the check interval in UTC, independently of DST changes.
        /// </summary>
        private static DateTimeOffset RoundDownInstant(DateTimeOffset instant, TimeSpan roundInterval)
        {
            return new DateTimeOffset(RoundDown(instant.UtcDateTime, roundInterval), TimeSpan.Zero);
        }

        /// <summary>
        /// Gets the instant at which a schedule run given as wall clock of the installation is due.
        /// </summary>
        private static DateTimeOffset GetDueInstant(DateTime scheduledWallClock, TimeZoneInfo zone)
        {
            return WallClockSchedule.ToInstant(RoundDown(scheduledWallClock, CheckScheduleInterval), zone);
        }
    }
}
