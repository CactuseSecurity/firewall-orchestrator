using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Report;
using FWO.Middleware.Server;
using FWO.Middleware.Server.Jobs;
using FWO.Middleware.Server.Services;
using FWO.Report;
using FWO.Report.Filter;
using FWO.Test.Helpers;
using Microsoft.IdentityModel.Tokens;
using NUnit.Framework;
using NUnit.Framework.Legacy;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;

namespace FWO.Test
{
    [TestFixture]
    [NonParallelizable]
    internal class ReportJobTest
    {
        private static readonly TimeZoneInfo kBerlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
        private static readonly TimeSpan kLoopTimeout = TimeSpan.FromSeconds(10);
        private object? originalConfigFileData;

        private sealed class ReportJobApiConnection : ApiConnection
        {
            internal string? LastQuery { get; private set; }
            internal object? LastVariables { get; private set; }
            internal int GetDevicesByManagementCalls { get; private set; }
            internal int QueryCount { get; private set; }
            internal List<string> Queries { get; } = [];
            internal List<ReportSchedule> ReportSchedules { get; set; } = [];
            internal List<Ldap> LdapConnections { get; set; } = [];
            internal bool ThrowOnReportSchedules { get; set; }
            internal bool ThrowOnGetReportSchedulesAsOperationCanceled { get; set; }
            internal List<FwoNotification> Notifications { get; set; } = [];
            internal int UpdateNotificationsLastSentAffectedRows { get; set; }

            public override void SetAuthHeader(string jwt) { }
            public override void SetRole(string role) { }
            public override void SetBestRole(System.Security.Claims.ClaimsPrincipal user, List<string> targetRoleList) { }
            public override void SwitchBack() { }

            public override Task<ApiResponse<QueryResponseType>> SendQuerySafeAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null)
            {
                throw new NotImplementedException();
            }

            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, FWO.Api.Client.QueryChunkingOptions? chunkingOptions = null)
            {
                QueryCount++;
                Queries.Add(query);
                LastQuery = query;
                LastVariables = variables;
                if (ThrowOnReportSchedules && query == ReportQueries.getReportSchedules)
                {
                    throw new TaskCanceledException("Canceled in test.");
                }
                if (ThrowOnGetReportSchedulesAsOperationCanceled && query == ReportQueries.getReportSchedules)
                {
                    throw new OperationCanceledException("Canceled in test.");
                }
                if (typeof(QueryResponseType) == typeof(List<ReportSchedule>) && query == ReportQueries.getReportSchedules)
                {
                    return Task.FromResult((QueryResponseType)(object)ReportSchedules);
                }
                if (typeof(QueryResponseType) == typeof(List<FwoNotification>) && query == NotificationQueries.getNotifications)
                {
                    return Task.FromResult((QueryResponseType)(object)Notifications);
                }
                if (typeof(QueryResponseType) == typeof(List<Ldap>) && query == AuthQueries.getLdapConnections)
                {
                    return Task.FromResult((QueryResponseType)(object)LdapConnections);
                }
                if (typeof(QueryResponseType) == typeof(List<ManagementSelect>) && query == DeviceQueries.getDevicesByManagement)
                {
                    GetDevicesByManagementCalls++;
                    return Task.FromResult((QueryResponseType)(object)new List<ManagementSelect>
                    {
                        new()
                        {
                            Id = 1,
                            Name = "mgmt-1",
                            Visible = true,
                            Devices =
                            [
                                new() { Id = 11, Name = "dev-1", Visible = true },
                                new() { Id = 12, Name = "dev-2", Visible = true }
                            ]
                        }
                    });
                }
                if (typeof(QueryResponseType) == typeof(object) && query == ReportQueries.addGeneratedReport)
                {
                    return Task.FromResult((QueryResponseType)(object)new object());
                }
                if (typeof(QueryResponseType) == typeof(ReturnId) && query == NotificationQueries.updateNotificationsLastSent)
                {
                    return Task.FromResult((QueryResponseType)(object)new ReturnId { AffectedRows = UpdateNotificationsLastSentAffectedRows });
                }
                throw new NotImplementedException();
            }

            public override GraphQlApiSubscription<SubscriptionResponseType> GetSubscription<SubscriptionResponseType>(Action<Exception> exceptionHandler, GraphQlApiSubscription<SubscriptionResponseType>.SubscriptionUpdate subscriptionUpdateHandler, string subscription, object? variables = null, string? operationName = null)
            {
                throw new NotImplementedException();
            }

            public override void DisposeSubscriptions<T>() { }
            protected override void DisposeResources(bool disposing) { }

            public override Task ReconnectSubscriptionsAsync(string jwt, CancellationToken ct)
            {
                throw new NotImplementedException();
            }
        }

        [SetUp]
        public void SetUp()
        {
            originalConfigFileData = typeof(FWO.Config.File.ConfigFile)
                .GetProperty("Data", BindingFlags.Static | BindingFlags.NonPublic)!
                .GetValue(null);
        }

        [TearDown]
        public void TearDown()
        {
            typeof(FWO.Config.File.ConfigFile)
                .GetProperty("Data", BindingFlags.Static | BindingFlags.NonPublic)!
                .SetValue(null, originalConfigFileData);
        }

        private static MethodInfo GetPrivateStaticMethod(string name)
        {
            return typeof(ReportJob).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static)
                ?? throw new MissingMethodException(typeof(ReportJob).FullName, name);
        }

        private static MethodInfo GetPrivateInstanceMethod(string name)
        {
            return typeof(ReportJob).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingMethodException(typeof(ReportJob).FullName, name);
        }

        private static ReportJob CreateReportJob(ApiConnection? apiConnection = null, TimeProvider? timeProvider = null)
        {
            SetApiServerUri("http://unit-test");
            return new ReportJob(apiConnection ?? new ReportJobApiConnection(), new JwtWriter(new RsaSecurityKey(RSA.Create())), timeProvider: timeProvider);
        }

        private static ReportSchedule CreateDailyTicketReportSchedule(DateTime startTime)
        {
            return new()
            {
                Id = 17,
                Name = "scheduled-report",
                Active = true,
                StartTime = startTime,
                RepeatInterval = SchedulerInterval.Days,
                RepeatOffset = 1,
                ScheduleOwningUser = new UiUser
                {
                    DbId = 42,
                    Name = "report-user"
                },
                Template = new ReportTemplate
                {
                    Id = 7,
                    ReportParams = new ReportParams
                    {
                        ReportType = (int)ReportType.TicketReport
                    }
                }
            };
        }

        private static void SetApiServerUri(string apiServerUri)
        {
            Type configFileType = typeof(FWO.Config.File.ConfigFile);
            Type? configFileDataType = configFileType.GetNestedType("ConfigFileData", BindingFlags.NonPublic);
            object configData = Activator.CreateInstance(configFileDataType ?? throw new MissingMemberException(configFileType.FullName, "ConfigFileData"))
                ?? throw new InvalidOperationException("Could not create config file data.");
            configFileDataType.GetProperty("ApiServerUriSetting", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
                .SetValue(configData, apiServerUri);
            configFileType.GetProperty("Data", BindingFlags.Static | BindingFlags.NonPublic)!
                .SetValue(null, configData);
        }

        [Test]
        public void RoundDown_RoundsToMinuteBoundary()
        {
            MethodInfo roundDown = GetPrivateStaticMethod("RoundDown");
            DateTime input = new(2026, 3, 27, 10, 15, 42, 987, DateTimeKind.Utc);

            DateTime rounded = (DateTime)roundDown.Invoke(null, [input, TimeSpan.FromMinutes(1)])!;

            ClassicAssert.AreEqual(new DateTime(2026, 3, 27, 10, 15, 0, DateTimeKind.Utc), rounded);
        }

        [Test]
        public async Task WriteReportFile_CsvCapableReport_WritesRequestedFormats()
        {
            MethodInfo writeReportFile = GetPrivateStaticMethod("WriteReportFile");
            TestReport report = new(ReportType.TicketChangeReport, detailedView: false);
            ReportFile reportFile = new();
            List<FileFormat> fileFormats =
            [
                new() { Name = GlobalConst.kCsv },
                new() { Name = GlobalConst.kHtml },
                new() { Name = GlobalConst.kPdf },
                new() { Name = GlobalConst.kJson }
            ];
            DateTime generationEnd = new(2026, 4, 21, 10, 5, 0);

            await (Task)writeReportFile.Invoke(null, [report, fileFormats, reportFile, new FixedTimeProvider(generationEnd)])!;

            ClassicAssert.AreEqual("json-content", reportFile.Json);
            ClassicAssert.AreEqual("csv-content", reportFile.Csv);
            ClassicAssert.AreEqual("html-content", reportFile.Html);
            ClassicAssert.AreEqual("pdf-content", reportFile.Pdf);
            Assert.That(report.PdfInputs, Has.Count.EqualTo(1));
            ClassicAssert.AreEqual("html-content", report.PdfInputs[0]);
            Assert.That(reportFile.GenerationDateEnd, Is.EqualTo(generationEnd.ToUniversalTime()));
        }

        [Test]
        public async Task WriteReportFile_DetailedWorkflowReport_SkipsCsvExport()
        {
            MethodInfo writeReportFile = GetPrivateStaticMethod("WriteReportFile");
            TestReport report = new(ReportType.TicketChangeReport, detailedView: true);
            ReportFile reportFile = new();
            List<FileFormat> fileFormats =
            [
                new() { Name = GlobalConst.kCsv },
                new() { Name = GlobalConst.kJson }
            ];

            await (Task)writeReportFile.Invoke(null, [report, fileFormats, reportFile, TimeProvider.System])!;

            ClassicAssert.AreEqual("json-content", reportFile.Json);
            ClassicAssert.IsTrue(string.IsNullOrEmpty(reportFile.Csv));
            Assert.That(report.PdfInputs, Is.Empty);
        }

        [Test]
        public async Task WriteReportFile_UnsupportedFormat_Throws()
        {
            MethodInfo writeReportFile = GetPrivateStaticMethod("WriteReportFile");
            TestReport report = new(ReportType.TicketChangeReport, detailedView: false);
            ReportFile reportFile = new();

            await Assert.ThrowsAsync<NotSupportedException>(async () =>
                await (Task)writeReportFile.Invoke(null, [report, new List<FileFormat> { new() { Name = "xml" } }, reportFile, TimeProvider.System])!);
        }

        [Test]
        public async Task AdaptDeviceFilter_WithoutSelectedDevices_SelectsAllLoadedDevices()
        {
            MethodInfo adaptDeviceFilter = GetPrivateStaticMethod("AdaptDeviceFilter");
            ReportParams reportParams = new() { ReportType = (int)ReportType.Rules };
            ReportJobApiConnection apiConnection = new();

            await (Task)adaptDeviceFilter.Invoke(null, [reportParams, apiConnection])!;

            Assert.That(apiConnection.GetDevicesByManagementCalls, Is.EqualTo(1));
            Assert.That(reportParams.DeviceFilter.Managements, Has.Count.EqualTo(1));
            Assert.That(reportParams.DeviceFilter.Managements[0].Selected, Is.True);
            Assert.That(reportParams.DeviceFilter.Managements[0].Devices.All(device => device.Selected), Is.True);
        }

        [Test]
        public async Task AdaptDeviceFilter_InManagementRulebaseView_KeepsEmptyDeviceFilter()
        {
            MethodInfo adaptDeviceFilter = GetPrivateStaticMethod("AdaptDeviceFilter");
            ReportParams reportParams = new() { ReportType = (int)ReportType.Rules, ManagementRulebaseView = true };
            ReportJobApiConnection apiConnection = new();
            object[] arguments = [reportParams, apiConnection];

            await (Task)adaptDeviceFilter.Invoke(null, arguments)!;

            Assert.That(apiConnection.GetDevicesByManagementCalls, Is.EqualTo(0));
            Assert.That(reportParams.DeviceFilter.IsAnyDeviceFilterSet(), Is.False);
        }

        [Test]
        public async Task AdaptDeviceFilter_WithSelectedDevice_DoesNotReloadDevices()
        {
            MethodInfo adaptDeviceFilter = GetPrivateStaticMethod("AdaptDeviceFilter");
            ReportParams reportParams = new()
            {
                ReportType = (int)ReportType.Rules,
                DeviceFilter = new DeviceFilter(
                [
                    new()
                    {
                        Id = 1,
                        Devices = [new() { Id = 11, Selected = true }]
                    }
                ])
            };
            ReportJobApiConnection apiConnection = new();

            await (Task)adaptDeviceFilter.Invoke(null, [reportParams, apiConnection])!;

            Assert.That(apiConnection.GetDevicesByManagementCalls, Is.EqualTo(0));
            Assert.That(reportParams.DeviceFilter.Managements[0].Devices[0].Selected, Is.True);
        }

        [Test]
        public async Task AdaptDeviceFilter_ForUnusedRules_RemovesUnsupportedDevices()
        {
            MethodInfo adaptDeviceFilter = GetPrivateStaticMethod("AdaptDeviceFilter");
            ReportParams reportParams = new() { ReportType = (int)ReportType.UnusedRules };
            ReportJobApiConnection apiConnection = new();

            await (Task)adaptDeviceFilter.Invoke(null, [reportParams, apiConnection])!;

            Assert.That(apiConnection.GetDevicesByManagementCalls, Is.EqualTo(1));
            Assert.That(reportParams.DeviceFilter.Managements[0].Devices.All(device => !device.Selected), Is.True);
        }

        [Test]
        public async Task AdaptDeviceFilter_PropagatesDeviceQueryFailure()
        {
            MethodInfo adaptDeviceFilter = GetPrivateStaticMethod("AdaptDeviceFilter");
            ReportParams reportParams = new() { ReportType = (int)ReportType.Rules };
            ThrowingJobApiConnection apiConnection = new();

            await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await (Task)adaptDeviceFilter.Invoke(null, [reportParams, apiConnection])!);
        }

        [Test]
        public async Task InitUserEnvironment_RejectsLostModellingOwnership()
        {
            SetApiServerUri("http://unit-test");
            EmptyListJobApiConnection scheduler = new();
            AuthorizedContextReportJob job = new(scheduler);
            ReportSchedule schedule = CreateDailyTicketReportSchedule(new DateTime(2026, 4, 21, 10, 0, 0));
            schedule.Template.ReportParams.ReportType = (int)ReportType.Connections;

            (ApiConnection? connection, UserConfig? config) = await job.Initialize(schedule);

            Assert.That(connection, Is.Null);
            Assert.That(config, Is.Null);
            Assert.That(scheduler.Queries, Does.Contain(OwnerQueries.getOwnersForUser));
            Assert.That(job.ContextConnections.Single().DisposeCount, Is.EqualTo(1));
            Assert.Throws<ObjectDisposedException>(() => job.ContextConfigs.Single().GetUserLanguage());
        }

        [Test]
        public async Task InitUserEnvironment_DisposesContextWhenOwnershipLookupCannotReachApi()
        {
            UnreachableJobApiConnection scheduler = new();
            AuthorizedContextReportJob job = new(scheduler);
            ReportSchedule schedule = CreateDailyTicketReportSchedule(new DateTime(2026, 4, 21, 10, 0, 0));
            schedule.Template.ReportParams.ReportType = (int)ReportType.Connections;

            await Assert.ThrowsAsync<HttpRequestException>(async () => await job.Initialize(schedule));
            Assert.That(job.ContextConnections.Single().DisposeCount, Is.EqualTo(1));
            Assert.Throws<ObjectDisposedException>(() => job.ContextConfigs.Single().GetUserLanguage());
        }

        [Test]
        public async Task InitUserEnvironment_KeepsAdminAndWorkflowContexts()
        {
            SetApiServerUri("http://unit-test");
            EmptyListJobApiConnection scheduler = new();
            AuthorizedContextReportJob job = new(scheduler);
            ReportSchedule schedule = CreateDailyTicketReportSchedule(new DateTime(2026, 4, 21, 10, 0, 0));
            schedule.ScheduleOwningUser.Roles = [Roles.Admin];
            schedule.Template.ReportParams.ReportType = (int)ReportType.Connections;

            (ApiConnection? adminConnection, UserConfig? adminConfig) = await job.Initialize(schedule);
            schedule.Template.ReportParams.ReportType = (int)ReportType.TicketReport;
            (ApiConnection? workflowConnection, UserConfig? workflowConfig) = await job.Initialize(schedule);

            Assert.That(adminConnection, Is.Not.Null);
            Assert.That(adminConfig?.User.Roles, Does.Contain(Roles.Admin));
            Assert.That(workflowConnection, Is.Not.Null);
            Assert.That(workflowConfig, Is.Not.Null);
            adminConnection?.Dispose();
            workflowConnection?.Dispose();
            adminConfig?.Dispose();
            workflowConfig?.Dispose();
            Assert.That(job.ContextConnections.All(connection => connection.DisposeCount == 1), Is.True);
        }

        private sealed class AuthorizedContextReportJob(ApiConnection scheduler)
            : ReportJob(scheduler, new JwtWriter(new RsaSecurityKey(RSA.Create())))
        {
            public List<TrackingJobApiConnection> ContextConnections { get; } = [];
            public List<UserConfig> ContextConfigs { get; } = [];

            public Task<(ApiConnection?, UserConfig?)> Initialize(ReportSchedule schedule) => InitUserEnvironment(schedule);

            protected override Task<(ApiConnection, UserConfig)> CreateAuthorizedUserContext(ReportSchedule reportSchedule)
            {
                TrackingJobApiConnection connection = new();
                UserConfig config = UserConfig.ForTextOnly(new SimulatedGlobalConfig());
                ContextConnections.Add(connection);
                ContextConfigs.Add(config);
                return Task.FromResult<(ApiConnection, UserConfig)>((connection, config));
            }
        }

        private sealed class TrackingJobApiConnection : JobTestApiConnectionBase
        {
            public int DisposeCount { get; private set; }

            protected override Task<QueryResponseType> HandleQueryAsync<QueryResponseType>(string query, object? variables,
                string? operationName, FWO.Api.Client.QueryChunkingOptions? chunkingOptions) => ReturnEmptyOrDefault<QueryResponseType>();

            protected override void DisposeResources(bool disposing)
            {
                DisposeCount++;
                base.DisposeResources(disposing);
            }
        }

        [Test]
        public async Task CreateAuthorizedUserContext_LoadsUserConfigurationFromReporterApi()
        {
            using AuthorizationCaptureServer server = AuthorizationCaptureServer.ForBody(RespondToConfigQuery);
            SetApiServerUri(server.BaseUrl);
            object configData = typeof(FWO.Config.File.ConfigFile)
                .GetProperty("Data", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
            configData.GetType().GetProperty("ProductVersionSetting")!.SetValue(configData, "test-version");
            AuthorizedContextWithJwtReportJob job = new(new ReportJobApiConnection());

            (ApiConnection connection, UserConfig config) = await job.CreateContext(
                CreateDailyTicketReportSchedule(new DateTime(2026, 4, 21, 10, 0, 0)));
            try
            {
                Assert.That(connection, Is.InstanceOf<GraphQlApiConnection>());
                Assert.That(config.User.DbId, Is.EqualTo(42));
                Assert.That(config.GlobalConfig?.ProductVersion, Is.EqualTo("test-version"));
                Assert.That(server.Requests, Has.Count.GreaterThanOrEqualTo(4));
            }
            finally
            {
                config.Dispose();
                connection.Dispose();
            }
        }

        [Test]
        public async Task CreateAuthorizedUserContext_DisposesContextWhenUserIsMissing()
        {
            using AuthorizationCaptureServer server = AuthorizationCaptureServer.ForBody(RespondWithoutUser);
            SetApiServerUri(server.BaseUrl);
            SetProductVersion("test-version");
            AuthorizedContextWithJwtReportJob job = new(new ReportJobApiConnection());

            await Assert.ThrowsAsync<KeyNotFoundException>(async () =>
                await job.CreateContext(CreateDailyTicketReportSchedule(new DateTime(2026, 4, 21, 10, 0, 0))));
        }

        private static void SetProductVersion(string productVersion)
        {
            object configData = typeof(FWO.Config.File.ConfigFile)
                .GetProperty("Data", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
            configData.GetType().GetProperty("ProductVersionSetting", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
                .SetValue(configData, productVersion);
        }

        private static (HttpStatusCode StatusCode, string Content) RespondToConfigQuery(string body)
        {
            if (body.Contains("getLanguages", StringComparison.Ordinal))
                return (HttpStatusCode.OK, """{"data":{"language":[]}}""");
            if (body.Contains("getConfigItemsByUser", StringComparison.Ordinal))
                return (HttpStatusCode.OK, """{"data":{"config":[]}}""");
            if (body.Contains("getOwnUser", StringComparison.Ordinal))
                return (HttpStatusCode.OK, """{"data":{"uiuser":[{"uiuser_id":42,"uiuser_username":"report-user","uiuser_language":"English"}]}}""");
            if (body.Contains("getCustomTextsPerLanguage", StringComparison.Ordinal))
                return (HttpStatusCode.OK, """{"data":{"customtxt":[]}}""");
            return (HttpStatusCode.BadRequest, """{"errors":[{"message":"Unexpected query"}]}""");
        }

        private static (HttpStatusCode StatusCode, string Content) RespondWithoutUser(string body)
        {
            if (body.Contains("getLanguages", StringComparison.Ordinal))
                return (HttpStatusCode.OK, """{"data":{"language":[]}}""");
            if (body.Contains("getConfigItemsByUser", StringComparison.Ordinal))
                return (HttpStatusCode.OK, """{"data":{"config":[]}}""");
            if (body.Contains("getOwnUser", StringComparison.Ordinal))
                return (HttpStatusCode.OK, """{"data":{"uiuser":[]}}""");
            return (HttpStatusCode.BadRequest, """{"errors":[{"message":"Unexpected query"}]}""");
        }

        private sealed class AuthorizedContextWithJwtReportJob(ApiConnection scheduler)
            : ReportJob(scheduler, new JwtWriter(new RsaSecurityKey(RSA.Create())))
        {
            public Task<(ApiConnection, UserConfig)> CreateContext(ReportSchedule schedule) => CreateAuthorizedUserContext(schedule);

            protected override Task<string> AuthorizeScheduleOwner(ReportSchedule reportSchedule) => Task.FromResult("test-jwt");
        }

        private sealed class UnreachableJobApiConnection : JobTestApiConnectionBase
        {
            protected override Task<QueryResponseType> HandleQueryAsync<QueryResponseType>(string query, object? variables,
                string? operationName, FWO.Api.Client.QueryChunkingOptions? chunkingOptions)
            {
                throw new HttpRequestException("Simulated API outage.");
            }
        }

        [Test]
        public async Task GenerateReport_ReturnsWhenOwnerContextIsUnavailable()
        {
            SetApiServerUri("http://unit-test");
            ReportJobApiConnection scheduler = new();
            MissingContextReportJob job = new(scheduler);
            MethodInfo generateReport = GetPrivateInstanceMethod("GenerateReport");

            await (Task)generateReport.Invoke(job,
                [CreateDailyTicketReportSchedule(new DateTime(2026, 4, 21, 10, 0, 0)), new DateTime(2026, 4, 21, 10, 0, 0), CancellationToken.None])!;

            Assert.That(job.InitCalls, Is.EqualTo(1));
            Assert.That(scheduler.Queries, Is.Empty);
        }

        private sealed class MissingContextReportJob(ApiConnection scheduler)
            : ReportJob(scheduler, new JwtWriter(new RsaSecurityKey(RSA.Create())))
        {
            public int InitCalls { get; private set; }

            protected override Task<(ApiConnection?, UserConfig?)> InitUserEnvironment(ReportSchedule reportSchedule)
            {
                InitCalls++;
                return Task.FromResult<(ApiConnection?, UserConfig?)>((null, null));
            }
        }

        [TestCase(SchedulerInterval.Months)]
        [TestCase(SchedulerInterval.Years)]
        public async Task ProcessScheduledReport_AdvancesCalendarIntervals(SchedulerInterval interval)
        {
            ReportJob job = CreateReportJob();
            MethodInfo process = GetPrivateInstanceMethod("ProcessScheduledReport");
            DateTime original = new(2024, 1, 1, 10, 0, 0);
            ReportSchedule schedule = CreateDailyTicketReportSchedule(original);
            schedule.RepeatInterval = interval;

            await (Task)process.Invoke(job,
                [schedule, new DateTimeOffset(2026, 4, 21, 10, 0, 0, TimeSpan.Zero), CancellationToken.None])!;

            Assert.That(schedule.StartTime, Is.GreaterThan(original));
        }

        [Test]
        public async Task SaveReportToArchive_PersistsAllExpectedFields()
        {
            MethodInfo saveReportToArchive = GetPrivateStaticMethod("SaveReportToArchive");
            ReportJobApiConnection apiConnection = new();
            ReportFile reportFile = new()
            {
                Name = "scheduled-report",
                GenerationDateStart = new DateTime(2026, 4, 21, 10, 0, 0, DateTimeKind.Utc),
                GenerationDateEnd = new DateTime(2026, 4, 21, 10, 5, 0, DateTimeKind.Utc),
                OwningUserId = 50,
                TemplateId = 17,
                Type = (int)ReportType.TicketReport,
                Pdf = "pdf",
                Csv = "csv",
                Html = "html",
                Json = "json"
            };

            await (Task)saveReportToArchive.Invoke(null, [reportFile, "description", apiConnection])!;

            Assert.That(apiConnection.LastQuery, Is.EqualTo(ReportQueries.addGeneratedReport));
            Assert.That(GetAnonymousProperty<string>(apiConnection.LastVariables!, "report_name"), Is.EqualTo("scheduled-report"));
            Assert.That(GetAnonymousProperty<int>(apiConnection.LastVariables!, "report_owner_id"), Is.EqualTo(50));
            Assert.That(GetAnonymousProperty<int>(apiConnection.LastVariables!, "report_template_id"), Is.EqualTo(17));
            Assert.That(GetAnonymousProperty<int>(apiConnection.LastVariables!, "report_type"), Is.EqualTo((int)ReportType.TicketReport));
            Assert.That(GetAnonymousProperty<string>(apiConnection.LastVariables!, "report_pdf"), Is.EqualTo("pdf"));
            Assert.That(GetAnonymousProperty<string>(apiConnection.LastVariables!, "description"), Is.EqualTo("description"));
        }

        [Test]
        public async Task Execute_ReturnsWhenNoSchedulesAreConfigured()
        {
            ReportJobApiConnection apiConnection = new()
            {
                ReportSchedules = []
            };
            ReportJob reportJob = CreateReportJob(apiConnection);

            await reportJob.Execute(null!);

            Assert.That(apiConnection.QueryCount, Is.EqualTo(1));
            Assert.That(apiConnection.LastQuery, Is.EqualTo(ReportQueries.getReportSchedules));
        }

        [Test]
        public async Task Execute_SkipsInactiveSchedule()
        {
            ReportJobApiConnection apiConnection = new()
            {
                ReportSchedules =
                [
                    new()
                    {
                        Active = false,
                        StartTime = new DateTime(2026, 4, 21, 10, 0, 0),
                        RepeatInterval = SchedulerInterval.Days,
                        RepeatOffset = 1
                    }
                ]
            };
            ReportJob reportJob = CreateReportJob(apiConnection);

            await reportJob.Execute(null!);

            Assert.That(apiConnection.QueryCount, Is.EqualTo(1));
            Assert.That(apiConnection.LastQuery, Is.EqualTo(ReportQueries.getReportSchedules));
        }

        [Test]
        public async Task Execute_TimeoutWithoutRequestedCancellation_IsReportedAsJobFailure()
        {
            ReportJobApiConnection apiConnection = new()
            {
                ThrowOnReportSchedules = true
            };
            ReportJob reportJob = CreateReportJob(apiConnection);

            await Assert.ThrowsAsync<TaskCanceledException>(async () => await reportJob.Execute(null!));
            Assert.That(apiConnection.QueryCount, Is.EqualTo(1));
        }

        [Test]
        public async Task Execute_OperationCanceledWithoutRequestedCancellation_IsReportedAsJobFailure()
        {
            ReportJobApiConnection apiConnection = new()
            {
                ThrowOnGetReportSchedulesAsOperationCanceled = true
            };
            ReportJob reportJob = CreateReportJob(apiConnection);

            await Assert.ThrowsAsync<OperationCanceledException>(async () => await reportJob.Execute(null!));
            Assert.That(apiConnection.QueryCount, Is.EqualTo(1));
        }

        [Test]
        public async Task Execute_RequestedCancellation_StopsWithoutError()
        {
            ReportJobApiConnection apiConnection = new()
            {
                ThrowOnGetReportSchedulesAsOperationCanceled = true
            };
            ReportJob reportJob = CreateReportJob(apiConnection);
            using CancellationTokenSource cancellationTokenSource = new();
            await cancellationTokenSource.CancelAsync();

            await Assert.DoesNotThrowAsync(async () => await reportJob.Execute(null!, cancellationTokenSource.Token));
            Assert.That(apiConnection.QueryCount, Is.EqualTo(1));
        }

        [Test]
        public async Task Execute_ScheduleDueAtCurrentTime_StartsReportGeneration()
        {
            DateTime scheduleTime = new(2026, 4, 21, 10, 0, 0);
            ReportJobApiConnection apiConnection = new()
            {
                ReportSchedules = [CreateDailyTicketReportSchedule(scheduleTime)],
                LdapConnections = []
            };
            ReportJob reportJob = CreateReportJob(apiConnection, new FixedTimeProvider(scheduleTime.AddSeconds(30)));

            await reportJob.Execute(null!);

            Assert.That(apiConnection.Queries, Does.Contain(AuthQueries.getLdapConnections));
        }

        [Test]
        public async Task Execute_ScheduleNotDue_AdvancesStartTimeWithoutGeneratingReport()
        {
            DateTime scheduleTime = new(2026, 4, 21, 10, 0, 0);
            ReportSchedule reportSchedule = CreateDailyTicketReportSchedule(scheduleTime);
            ReportJobApiConnection apiConnection = new()
            {
                ReportSchedules = [reportSchedule]
            };
            ReportJob reportJob = CreateReportJob(apiConnection, new FixedTimeProvider(scheduleTime.AddHours(1)));

            await reportJob.Execute(null!);

            Assert.That(apiConnection.QueryCount, Is.EqualTo(1));
            Assert.That(reportSchedule.StartTime, Is.EqualTo(scheduleTime.AddDays(1)));
        }

        [Test]
        public async Task Execute_ScheduleInRepeatedAutumnHour_GeneratesReportOnlyOnce()
        {
            DateTimeOffset firstCheck = new(2026, 10, 24, 23, 0, 0, TimeSpan.Zero);
            DateTimeOffset lastCheck = new(2026, 10, 25, 3, 0, 0, TimeSpan.Zero);

            List<DateTimeOffset> generationTimes = await RunMinuteChecks(new DateTime(2026, 10, 1, 2, 30, 0), firstCheck, lastCheck);

            Assert.That(generationTimes, Has.Count.EqualTo(1));
            Assert.That(generationTimes[0], Is.EqualTo(new DateTimeOffset(2026, 10, 25, 2, 30, 0, TimeSpan.FromHours(2))));
        }

        [Test]
        public async Task Execute_ScheduleInMissingSpringHour_GeneratesReportOnceAfterGap()
        {
            DateTimeOffset firstCheck = new(2027, 3, 27, 23, 0, 0, TimeSpan.Zero);
            DateTimeOffset lastCheck = new(2027, 3, 28, 3, 0, 0, TimeSpan.Zero);

            List<DateTimeOffset> generationTimes = await RunMinuteChecks(new DateTime(2027, 3, 1, 2, 30, 0), firstCheck, lastCheck);

            Assert.That(generationTimes, Has.Count.EqualTo(1));
            Assert.That(generationTimes[0], Is.EqualTo(new DateTimeOffset(2027, 3, 28, 3, 0, 0, TimeSpan.FromHours(2))));
        }

        [Test]
        public async Task Execute_DailySchedule_KeepsWallClockTimeAfterAutumnSwitch()
        {
            DateTimeOffset firstCheck = new(2026, 10, 26, 4, 0, 0, TimeSpan.Zero);
            DateTimeOffset lastCheck = new(2026, 10, 26, 6, 0, 0, TimeSpan.Zero);

            List<DateTimeOffset> generationTimes = await RunMinuteChecks(new DateTime(2026, 7, 1, 6, 0, 0), firstCheck, lastCheck);

            Assert.That(generationTimes, Has.Count.EqualTo(1));
            Assert.That(generationTimes[0], Is.EqualTo(new DateTimeOffset(2026, 10, 26, 6, 0, 0, TimeSpan.FromHours(1))));
        }

        /// <summary>
        /// Runs the report check once per minute like the scheduler does, each time with the schedule as stored
        /// (the advanced start time is not persisted), and returns the check times that started a report.
        /// </summary>
        private static async Task<List<DateTimeOffset>> RunMinuteChecks(DateTime scheduleStart, DateTimeOffset firstCheck, DateTimeOffset lastCheck)
        {
            ReportJobApiConnection apiConnection = new() { LdapConnections = [] };
            SteppingTimeProvider clock = new(firstCheck, kBerlin);
            ReportJob reportJob = CreateReportJob(apiConnection, clock);
            List<DateTimeOffset> generationTimes = [];

            for (DateTimeOffset check = firstCheck; check <= lastCheck; check = check.AddMinutes(1))
            {
                clock.Now = check;
                apiConnection.ReportSchedules = [CreateDailyTicketReportSchedule(scheduleStart)];
                int ldapQueriesBefore = apiConnection.Queries.Count(query => query == AuthQueries.getLdapConnections);

                await reportJob.Execute(null!);

                if (apiConnection.Queries.Count(query => query == AuthQueries.getLdapConnections) > ldapQueriesBefore)
                {
                    generationTimes.Add(TimeZoneInfo.ConvertTime(check, kBerlin));
                }
            }
            return generationTimes;
        }

        private sealed class SteppingTimeProvider(DateTimeOffset now, TimeZoneInfo localTimeZone) : TimeProvider
        {
            public DateTimeOffset Now { get; set; } = now;

            public override DateTimeOffset GetUtcNow() => Now.ToUniversalTime();

            public override TimeZoneInfo LocalTimeZone => localTimeZone;
        }

        [Test]
        public async Task Execute_CanceledTokenIsForwardedToScheduleProcessing()
        {
            // A due schedule would start report generation (LDAP query) if the job token were not
            // forwarded through ParallelOptions, because the loop body would get an uncanceled token.
            DateTime scheduleTime = new(2026, 4, 21, 10, 0, 0);
            ReportJobApiConnection apiConnection = new()
            {
                ReportSchedules = [CreateDailyTicketReportSchedule(scheduleTime)],
                LdapConnections = []
            };
            ReportJob reportJob = CreateReportJob(apiConnection, new FixedTimeProvider(scheduleTime.AddSeconds(30)));
            using CancellationTokenSource cancellationTokenSource = new();
            await cancellationTokenSource.CancelAsync();

            await reportJob.Execute(null!, cancellationTokenSource.Token);

            Assert.That(apiConnection.QueryCount, Is.EqualTo(1));
            Assert.That(apiConnection.LastQuery, Is.EqualTo(ReportQueries.getReportSchedules));
        }

        [Test]
        public async Task ProcessScheduledReport_CanceledTokenStopsBeforeGeneratingReport()
        {
            ReportJobApiConnection apiConnection = new();
            ReportJob reportJob = CreateReportJob(apiConnection);
            MethodInfo processScheduledReport = GetPrivateInstanceMethod("ProcessScheduledReport");
            DateTime currentTimeRounded = new(2026, 4, 21, 10, 0, 0);
            ReportSchedule reportSchedule = new()
            {
                Id = 17,
                Name = "scheduled-report",
                Active = true,
                StartTime = currentTimeRounded,
                RepeatInterval = SchedulerInterval.Days,
                RepeatOffset = 1,
                ScheduleOwningUser = new UiUser
                {
                    DbId = 42,
                    Name = "report-user"
                },
                Template = new ReportTemplate
                {
                    Id = 7,
                    ReportParams = new ReportParams
                    {
                        ReportType = (int)ReportType.TicketReport
                    }
                }
            };
            using CancellationTokenSource cancellationTokenSource = new();
            await cancellationTokenSource.CancelAsync();

            await (Task)processScheduledReport.Invoke(reportJob, [reportSchedule, new DateTimeOffset(currentTimeRounded), cancellationTokenSource.Token])!;

            Assert.That(apiConnection.QueryCount, Is.EqualTo(0));
        }

        [Test]
        public async Task GenerateReport_SwallowsInitUserEnvironmentFailure()
        {
            ReportJobApiConnection apiConnection = new()
            {
                LdapConnections = []
            };
            ReportJob reportJob = CreateReportJob(apiConnection);
            ReportSchedule reportSchedule = new()
            {
                Id = 17,
                Name = "scheduled-report",
                ScheduleOwningUser = new UiUser
                {
                    DbId = 42,
                    Name = "report-user",
                    LdapConnection = new() { Id = 1 }
                },
                StartTime = new DateTime(2026, 4, 21, 10, 0, 0),
                Template = new ReportTemplate
                {
                    Id = 7,
                    ReportParams = new ReportParams
                    {
                        ReportType = (int)ReportType.TicketReport
                    }
                }
            };
            MethodInfo generateReport = GetPrivateInstanceMethod("GenerateReport");

            await (Task)generateReport.Invoke(reportJob, [reportSchedule, new DateTime(2026, 4, 21, 10, 0, 0), CancellationToken.None])!;

            Assert.That(apiConnection.QueryCount, Is.EqualTo(1));
            Assert.That(apiConnection.LastQuery, Is.EqualTo(AuthQueries.getLdapConnections));
        }

        [Test]
        public async Task GenerateReport_CompletedGeneration_ArchivesReportAndHandsItToNotifications()
        {
            ReportJobApiConnection schedulerConnection = new();
            UserContextApiConnection userConnection = new();
            UserContextReportJob reportJob = CreateUserContextReportJob(schedulerConnection, userConnection);
            MethodInfo generateReport = GetPrivateInstanceMethod("GenerateReport");

            await (Task)generateReport.Invoke(reportJob, [CreateArchivedOwnersReportSchedule(), new DateTime(2026, 4, 21, 10, 0, 0), CancellationToken.None])!;

            Assert.Multiple(() =>
            {
                Assert.That(userConnection.Queries, Does.Contain(ReportQueries.addGeneratedReport));
                Assert.That(schedulerConnection.Queries, Does.Contain(NotificationQueries.getNotifications));
            });
        }

        [Test]
        public async Task GenerateReport_CanceledDuringGeneration_NeitherArchivesNorSendsReport()
        {
            using CancellationTokenSource cancellationTokenSource = new();
            ReportJobApiConnection schedulerConnection = new();
            UserContextApiConnection userConnection = new()
            {
                OnQuery = { [ReportQueries.countReportSchedule] = cancellationTokenSource.Cancel }
            };
            UserContextReportJob reportJob = CreateUserContextReportJob(schedulerConnection, userConnection);
            MethodInfo generateReport = GetPrivateInstanceMethod("GenerateReport");

            await (Task)generateReport.Invoke(reportJob, [CreateArchivedOwnersReportSchedule(), new DateTime(2026, 4, 21, 10, 0, 0), cancellationTokenSource.Token])!;

            Assert.Multiple(() =>
            {
                Assert.That(userConnection.Queries, Does.Not.Contain(ReportQueries.addGeneratedReport));
                Assert.That(schedulerConnection.Queries, Does.Not.Contain(NotificationQueries.getNotifications));
            });
        }

        [Test]
        public async Task ProcessScheduledReport_InactiveSchedule_DoesNothing()
        {
            MethodInfo processScheduledReport = GetPrivateInstanceMethod("ProcessScheduledReport");
            ReportJob reportJob = CreateReportJob();
            DateTime startTime = new(2026, 4, 21, 10, 0, 0);
            ReportSchedule reportSchedule = new()
            {
                Active = false,
                StartTime = startTime,
                RepeatInterval = SchedulerInterval.Days,
                RepeatOffset = 1
            };

            await (Task)processScheduledReport.Invoke(reportJob, [reportSchedule, new DateTimeOffset(startTime.AddMinutes(5)), CancellationToken.None])!;

            Assert.That(reportSchedule.StartTime, Is.EqualTo(startTime));
        }

        [Test]
        public async Task ProcessScheduledReport_OverdueSchedule_AdvancesToNextFutureRun()
        {
            MethodInfo processScheduledReport = GetPrivateInstanceMethod("ProcessScheduledReport");
            ReportJob reportJob = CreateReportJob();
            ReportSchedule reportSchedule = new()
            {
                Active = true,
                StartTime = new DateTime(2026, 4, 18, 10, 0, 0),
                RepeatInterval = SchedulerInterval.Days,
                RepeatOffset = 2
            };
            DateTime currentTimeRounded = new(2026, 4, 21, 10, 5, 0);

            await (Task)processScheduledReport.Invoke(reportJob, [reportSchedule, new DateTimeOffset(currentTimeRounded), CancellationToken.None])!;

            Assert.That(reportSchedule.StartTime, Is.EqualTo(new DateTime(2026, 4, 22, 10, 0, 0)));
        }

        [TestCase(SchedulerInterval.Days, 0)]
        [TestCase(SchedulerInterval.Weeks, 0)]
        [TestCase(SchedulerInterval.Months, 0)]
        [TestCase(SchedulerInterval.Years, 0)]
        [TestCase(SchedulerInterval.Days, -1)]
        public void ProcessScheduledReport_NonPositiveRepeatOffset_SkipsScheduleWithoutLooping(SchedulerInterval interval, int repeatOffset)
        {
            MethodInfo processScheduledReport = GetPrivateInstanceMethod("ProcessScheduledReport");
            ReportJob reportJob = CreateReportJob();
            DateTime originalStartTime = new(2026, 4, 20, 10, 0, 0);
            ReportSchedule reportSchedule = new()
            {
                Active = true,
                StartTime = originalStartTime,
                RepeatInterval = interval,
                RepeatOffset = repeatOffset
            };
            DateTimeOffset currentTimeRounded = new(originalStartTime.AddDays(1));

            // the loop is synchronous, so it has to run on its own thread to be stopped by the timeout
            Task processing = Task.Run(() => (Task)processScheduledReport.Invoke(reportJob, [reportSchedule, currentTimeRounded, CancellationToken.None])!);

            Assert.That(processing.Wait(kLoopTimeout), Is.True, "Processing a schedule with a non-positive repeat offset did not return.");
            Assert.That(reportSchedule.StartTime, Is.EqualTo(originalStartTime));
        }

        [Test]
        public async Task ProcessScheduledReport_NeverRepeatedScheduleWithZeroOffset_IsNotSkipped()
        {
            MethodInfo processScheduledReport = GetPrivateInstanceMethod("ProcessScheduledReport");
            ReportJob reportJob = CreateReportJob();
            DateTime originalStartTime = new(2026, 4, 20, 10, 0, 0);
            ReportSchedule reportSchedule = new()
            {
                Active = true,
                StartTime = originalStartTime,
                RepeatInterval = SchedulerInterval.Never,
                RepeatOffset = 0
            };

            await (Task)processScheduledReport.Invoke(reportJob, [reportSchedule, new DateTimeOffset(originalStartTime.AddDays(1)), CancellationToken.None])!;

            Assert.That(reportSchedule.StartTime, Is.GreaterThan(originalStartTime.AddYears(1000)));
        }

        [Test]
        public void Execute_ScheduleWithZeroRepeatOffset_StillProcessesOtherSchedules()
        {
            DateTime scheduleTime = new(2026, 4, 21, 10, 0, 0);
            ReportSchedule brokenSchedule = CreateDailyTicketReportSchedule(scheduleTime.AddDays(-1));
            brokenSchedule.Id = 18;
            brokenSchedule.RepeatOffset = 0;
            ReportJobApiConnection apiConnection = new()
            {
                ReportSchedules = [brokenSchedule, CreateDailyTicketReportSchedule(scheduleTime)],
                LdapConnections = []
            };
            ReportJob reportJob = CreateReportJob(apiConnection, new FixedTimeProvider(scheduleTime.AddSeconds(30)));

            Task execution = Task.Run(async () => await reportJob.Execute(null!));

            Assert.That(execution.Wait(kLoopTimeout), Is.True, "The report job did not return.");
            Assert.That(apiConnection.Queries, Does.Contain(AuthQueries.getLdapConnections));
            Assert.That(brokenSchedule.StartTime, Is.EqualTo(scheduleTime.AddDays(-1)));
        }

        [TestCase(SchedulerInterval.Days, 1)]
        [TestCase(SchedulerInterval.Days, 3)]
        [TestCase(SchedulerInterval.Weeks, 1)]
        [TestCase(SchedulerInterval.Weeks, 2)]
        public void SkipElapsedDayIntervals_StartTimeFarInPast_LeavesAtMostTwoSteps(SchedulerInterval interval, int repeatOffset)
        {
            MethodInfo skipElapsedDayIntervals = GetPrivateStaticMethod("SkipElapsedDayIntervals");
            DateTime startTime = new(1, 1, 1, 10, 0, 0);
            ReportSchedule reportSchedule = new() { StartTime = startTime, RepeatInterval = interval, RepeatOffset = repeatOffset };
            DateTimeOffset nowRounded = new(2026, 11, 23, 9, 17, 0, TimeSpan.Zero);
            DateTime localNow = TimeZoneInfo.ConvertTime(nowRounded, kBerlin).DateTime;
            int intervalDays = interval == SchedulerInterval.Weeks ? repeatOffset * GlobalConst.kDaysPerWeek : repeatOffset;

            DateTime skipped = (DateTime)skipElapsedDayIntervals.Invoke(null, [reportSchedule, nowRounded, kBerlin])!;

            Assert.Multiple(() =>
            {
                Assert.That(skipped, Is.LessThan(localNow));
                Assert.That(localNow - skipped, Is.LessThanOrEqualTo(TimeSpan.FromDays(2 * intervalDays)));
                Assert.That((skipped - startTime).Ticks % TimeSpan.FromDays(intervalDays).Ticks, Is.Zero);
            });
        }

        [TestCase(SchedulerInterval.Months, 1)]
        [TestCase(SchedulerInterval.Years, 1)]
        [TestCase(SchedulerInterval.Never, 0)]
        public void SkipElapsedDayIntervals_IntervalWithoutFixedDayCount_KeepsStartTime(SchedulerInterval interval, int repeatOffset)
        {
            MethodInfo skipElapsedDayIntervals = GetPrivateStaticMethod("SkipElapsedDayIntervals");
            DateTime startTime = new(2000, 1, 31, 10, 0, 0);
            ReportSchedule reportSchedule = new() { StartTime = startTime, RepeatInterval = interval, RepeatOffset = repeatOffset };

            DateTime skipped = (DateTime)skipElapsedDayIntervals.Invoke(null, [reportSchedule, new DateTimeOffset(2026, 11, 23, 9, 17, 0, TimeSpan.Zero), kBerlin])!;

            Assert.That(skipped, Is.EqualTo(startTime));
        }

        [Test]
        public void SkipElapsedDayIntervals_StartTimeInFuture_KeepsStartTime()
        {
            MethodInfo skipElapsedDayIntervals = GetPrivateStaticMethod("SkipElapsedDayIntervals");
            DateTime startTime = new(2027, 1, 1, 10, 0, 0);
            ReportSchedule reportSchedule = new() { StartTime = startTime, RepeatInterval = SchedulerInterval.Days, RepeatOffset = 1 };

            DateTime skipped = (DateTime)skipElapsedDayIntervals.Invoke(null, [reportSchedule, new DateTimeOffset(2026, 11, 23, 9, 17, 0, TimeSpan.Zero), kBerlin])!;

            Assert.That(skipped, Is.EqualTo(startTime));
        }

        private static IEnumerable<TestCaseData> SkippedAdvanceCases()
        {
            DateTime[] startTimes = [new(1900, 1, 1, 2, 30, 0), new(2019, 10, 27, 2, 30, 0), new(2026, 3, 29, 2, 30, 0)];
            (SchedulerInterval Interval, int Offset)[] repeats = [(SchedulerInterval.Days, 1), (SchedulerInterval.Days, 3), (SchedulerInterval.Weeks, 1), (SchedulerInterval.Weeks, 2)];
            // first and second 02:47 of the autumn switch, just after the spring gap, and a regular day
            DateTimeOffset[] checks =
            [
                new(2026, 10, 25, 0, 47, 0, TimeSpan.Zero),
                new(2026, 10, 25, 1, 47, 0, TimeSpan.Zero),
                new(2027, 3, 28, 1, 5, 0, TimeSpan.Zero),
                new(2026, 11, 23, 9, 17, 0, TimeSpan.Zero)
            ];
            foreach (DateTime startTime in startTimes)
            {
                foreach ((SchedulerInterval interval, int offset) in repeats)
                {
                    foreach (DateTimeOffset check in checks)
                    {
                        yield return new TestCaseData(startTime, interval, offset, check);
                    }
                }
            }
        }

        [TestCaseSource(nameof(SkippedAdvanceCases))]
        public async Task ProcessScheduledReport_DayIntervals_AdvancesLikeStepwiseLoop(DateTime startTime, SchedulerInterval interval, int repeatOffset, DateTimeOffset nowRounded)
        {
            MethodInfo processScheduledReport = GetPrivateInstanceMethod("ProcessScheduledReport");
            ReportJob reportJob = CreateReportJob(timeProvider: new SteppingTimeProvider(nowRounded, kBerlin));
            ReportSchedule reportSchedule = new() { Active = true, StartTime = startTime, RepeatInterval = interval, RepeatOffset = repeatOffset };

            await (Task)processScheduledReport.Invoke(reportJob, [reportSchedule, nowRounded, CancellationToken.None])!;

            Assert.That(reportSchedule.StartTime, Is.EqualTo(AdvanceStepwise(startTime, interval, repeatOffset, nowRounded)));
        }

        /// <summary>
        /// Reference: the advance of the report job before whole intervals were skipped, one interval per step.
        /// </summary>
        private static DateTime AdvanceStepwise(DateTime startTime, SchedulerInterval interval, int repeatOffset, DateTimeOffset nowRounded)
        {
            int intervalDays = interval == SchedulerInterval.Weeks ? repeatOffset * GlobalConst.kDaysPerWeek : repeatOffset;
            DateTime runTime = startTime;
            while (WallClockSchedule.ToInstant(runTime.AddTicks(-(runTime.Ticks % TimeSpan.TicksPerMinute)), kBerlin) < nowRounded)
            {
                runTime = runTime.AddDays(intervalDays);
            }
            return runTime;
        }

        [Test]
        public async Task ProcessScheduledReport_UnsupportedInterval_IsHandled()
        {
            MethodInfo processScheduledReport = GetPrivateInstanceMethod("ProcessScheduledReport");
            ReportJob reportJob = CreateReportJob();
            DateTime originalStartTime = new(2026, 4, 21, 10, 0, 0);
            ReportSchedule reportSchedule = new()
            {
                Active = true,
                StartTime = originalStartTime,
                RepeatInterval = (SchedulerInterval)999,
                RepeatOffset = 1
            };

            await (Task)processScheduledReport.Invoke(reportJob, [reportSchedule, new DateTimeOffset(originalStartTime.AddMinutes(5)), CancellationToken.None])!;

            Assert.That(reportSchedule.StartTime, Is.EqualTo(originalStartTime));
        }

        [Test]
        public async Task TrySendReportViaEmail_DoesNothing_WhenUserConfigIsNull()
        {
            ReportJobApiConnection apiConnection = new();
            ReportJob reportJob = CreateReportJob(apiConnection);
            ReportSchedule reportSchedule = new()
            {
                Notifications = []
            };
            TestReport report = new(ReportType.TicketReport, detailedView: false);

            await reportJob.TrySendReportViaEmail(reportSchedule, report, null);

            Assert.That(apiConnection.QueryCount, Is.EqualTo(0));
        }

        [Test]
        public async Task TrySendReportViaEmail_LoadsNotificationsAndSkipsLastSentUpdate_WhenNoneAreConfigured()
        {
            ReportJobApiConnection apiConnection = new()
            {
                UpdateNotificationsLastSentAffectedRows = 0
            };
            ReportJob reportJob = CreateReportJob(apiConnection);
            ReportSchedule reportSchedule = new()
            {
                Notifications = []
            };
            TestReport report = new(ReportType.TicketReport, detailedView: false);
            UserConfig userConfig = UserConfig.ForTextOnly(new SimulatedGlobalConfig());

            await reportJob.TrySendReportViaEmail(reportSchedule, report, userConfig);

            Assert.That(apiConnection.LastQuery, Is.EqualTo(NotificationQueries.getNotifications));
            Assert.That(apiConnection.QueryCount, Is.EqualTo(1));
        }

        [Test]
        public async Task SaveReportToArchive_ThrowsWhenPersistenceFails()
        {
            MethodInfo saveReportToArchive = GetPrivateStaticMethod("SaveReportToArchive");
            FailingArchiveApiConnection apiConnection = new();
            ReportFile reportFile = new()
            {
                Name = "scheduled-report"
            };

            await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await (Task)saveReportToArchive.Invoke(null, [reportFile, "description", apiConnection])!);
        }

        private static UserContextReportJob CreateUserContextReportJob(ApiConnection schedulerConnection, ApiConnection userConnection)
        {
            SetApiServerUri("http://unit-test");
            return new UserContextReportJob(schedulerConnection, userConnection);
        }

        private static ReportSchedule CreateArchivedOwnersReportSchedule()
        {
            return new()
            {
                Id = 17,
                Name = "scheduled-report",
                Archive = true,
                OutputFormat = [new() { Name = GlobalConst.kJson }],
                Notifications = [new FwoNotification { Id = 3, Active = false }],
                ScheduleOwningUser = new UiUser
                {
                    DbId = 42,
                    Name = "report-user"
                },
                Template = new ReportTemplate
                {
                    Id = 7,
                    ReportParams = new ReportParams
                    {
                        ReportType = (int)ReportType.Owners
                    }
                }
            };
        }

        /// <summary>
        /// Generates reports with a given user context instead of authorizing the schedule owning user against the API server.
        /// </summary>
        private sealed class UserContextReportJob(ApiConnection schedulerConnection, ApiConnection userConnection)
            : ReportJob(schedulerConnection, new JwtWriter(new RsaSecurityKey(RSA.Create())))
        {
            protected override Task<(ApiConnection?, UserConfig?)> InitUserEnvironment(ReportSchedule reportSchedule)
            {
                return Task.FromResult<(ApiConnection?, UserConfig?)>((userConnection, UserConfig.ForTextOnly(new SimulatedGlobalConfig())));
            }
        }

        private sealed class UserContextApiConnection : JobTestApiConnectionBase
        {
            public Dictionary<string, Action> OnQuery { get; } = [];

            protected override Task<QueryResponseType> HandleQueryAsync<QueryResponseType>(string query, object? variables, string? operationName, FWO.Api.Client.QueryChunkingOptions? chunkingOptions)
            {
                if (OnQuery.TryGetValue(query, out Action? onQuery))
                {
                    onQuery();
                }
                return ReturnEmptyOrDefault<QueryResponseType>();
            }
        }

        private static T GetAnonymousProperty<T>(object obj, string propertyName)
        {
            return (T)(obj.GetType().GetProperty(propertyName)?.GetValue(obj)
                ?? throw new MissingMemberException(obj.GetType().FullName, propertyName));
        }

        private sealed class TestReport : ReportBase
        {
            internal List<string> PdfInputs { get; } = [];

            internal TestReport(ReportType reportType, bool detailedView)
                : base(new DynGraphqlQuery(""), new SimulatedUserConfig(), reportType)
            {
                ReportData = new()
                {
                    WorkflowFilter = new WorkflowFilter { DetailedView = detailedView }
                };
            }

            public override Task Generate(int elementsPerFetch, ApiConnection apiConnection, Func<ReportData, Task> callback, CancellationToken ct)
            {
                return Task.CompletedTask;
            }

            public override string ExportToCsv()
            {
                return "csv-content";
            }

            public override string ExportToJson()
            {
                return "json-content";
            }

            public override string ExportToHtml()
            {
                return "html-content";
            }

            public override string SetDescription()
            {
                return "";
            }

            public override Task<string?> ToPdf(string html)
            {
                PdfInputs.Add(html);
                return Task.FromResult<string?>("pdf-content");
            }
        }

        private sealed class FailingArchiveApiConnection : ApiConnection
        {
            public override void SetAuthHeader(string jwt) { }
            public override void SetRole(string role) { }
            public override void SetBestRole(System.Security.Claims.ClaimsPrincipal user, List<string> targetRoleList) { }
            public override void SwitchBack() { }
            public override Task<ApiResponse<QueryResponseType>> SendQuerySafeAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null)
            {
                throw new NotImplementedException();
            }
            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, FWO.Api.Client.QueryChunkingOptions? chunkingOptions = null)
            {
                if (query == ReportQueries.addGeneratedReport)
                {
                    throw new InvalidOperationException("Archive write failed.");
                }

                throw new NotImplementedException();
            }
            public override GraphQlApiSubscription<SubscriptionResponseType> GetSubscription<SubscriptionResponseType>(Action<Exception> exceptionHandler, GraphQlApiSubscription<SubscriptionResponseType>.SubscriptionUpdate subscriptionUpdateHandler, string subscription, object? variables = null, string? operationName = null)
            {
                throw new NotImplementedException();
            }
            public override void DisposeSubscriptions<T>() { }
            protected override void DisposeResources(bool disposing) { }
            public override Task ReconnectSubscriptionsAsync(string jwt, CancellationToken ct)
            {
                throw new NotImplementedException();
            }
        }
    }
}
