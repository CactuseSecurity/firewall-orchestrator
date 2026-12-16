using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Config.Api;
using FWO.Config.Api.Data;
using FWO.Middleware.Server.Services;
using FWO.Test.Helpers;
using GraphQL;
using GraphQL.Client.Http;
using GraphQL.Client.Serializer.SystemTextJson;
using Microsoft.Extensions.Hosting;
using NSubstitute;
using NUnit.Framework;
using Quartz;
using System.Globalization;
using FwoSchedulerOptions = FWO.Middleware.Server.Services.QuartzSchedulerOptions;

// Quartz 4 returns ValueTask from IScheduler/ISchedulerFactory. The NSubstitute arrange calls below
// only record the invocation - the returned instance is never awaited, so CA2012 does not apply.
#pragma warning disable CA2012

namespace FWO.Test
{
    [TestFixture]
    [Parallelizable]
    internal class QuartzSchedulerServiceBaseTest
    {
        /// <summary>
        /// Generous upper bound for a polled condition. Only costs time when a test is failing
        /// anyway, so a loaded runner delays the suite rather than failing it.
        /// </summary>
        private static readonly TimeSpan kConditionTimeout = TimeSpan.FromSeconds(10);
        private static readonly TimeZoneInfo kBerlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

        private sealed class TestJob : IJob
        {
            public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default) => default;
        }

        private sealed class SubscriptionDrivenTestSchedulerService : QuartzSchedulerServiceBase<TestJob>
        {
            public SubscriptionDrivenTestSchedulerService(
                ISchedulerFactory schedulerFactory,
                ApiConnection apiConnection,
                GlobalConfig globalConfig,
                IHostApplicationLifetime appLifetime,
                TimeProvider? timeProvider = null)
                : base(
                    schedulerFactory,
                    apiConnection,
                    globalConfig,
                    appLifetime,
                    new FwoSchedulerOptions(
                        "TestScheduler",
                        "TestJob",
                        "TestTrigger",
                        ConfigQueries.subscribeExternalRequestConfigChanges),
                    timeProvider)
            { }

            protected override int SleepTime => globalConfig.ExternalRequestSleepTime;

            protected override DateTime? StartAt => globalConfig.ExternalRequestStartAt;

            protected override TimeSpan Interval => TimeSpan.FromSeconds(globalConfig.ExternalRequestSleepTime);
        }

        private sealed class HourlyConfigTestSchedulerService : QuartzSchedulerServiceBase<TestJob>
        {
            public HourlyConfigTestSchedulerService(
                ISchedulerFactory schedulerFactory,
                ApiConnection apiConnection,
                GlobalConfig globalConfig,
                IHostApplicationLifetime appLifetime,
                TimeProvider timeProvider)
                : base(
                    schedulerFactory,
                    apiConnection,
                    globalConfig,
                    appLifetime,
                    new FwoSchedulerOptions(
                        "HourlyTestScheduler",
                        "HourlyTestJob",
                        "HourlyTestTrigger",
                        ConfigQueries.subscribeImportAppDataConfigChanges),
                    timeProvider)
            { }

            protected override int SleepTime => globalConfig.ImportAppDataSleepTime;

            protected override DateTime? StartAt => globalConfig.ImportAppDataStartAt;

            protected override TimeSpan Interval => TimeSpan.FromHours(globalConfig.ImportAppDataSleepTime);
        }

        [Test]
        public async Task DisposeAsync_ReleasesTheConfigSubscriptionAndCanBeCalledTwice()
        {
            ISchedulerFactory schedulerFactory = Substitute.For<ISchedulerFactory>();
            CapturingApiConnection baseApiConnection = new();
            CapturingApiConnection dailyCheckApiConnection = new();
            using TestApplicationLifetime appLifetime = new();
            SubscriptionDrivenTestSchedulerService baseScheduler = new(schedulerFactory, baseApiConnection, new SimulatedGlobalConfig(), appLifetime);
            DailyCheckSchedulerService dailyCheckScheduler = new(schedulerFactory, dailyCheckApiConnection, new SimulatedGlobalConfig(), appLifetime);
            appLifetime.Start();
            await WaitUntil(() => baseApiConnection.ConfigUpdateHandler != null && dailyCheckApiConnection.ConfigUpdateHandler != null);

            await baseScheduler.DisposeAsync();
            await dailyCheckScheduler.DisposeAsync();

            Assert.Multiple(() =>
            {
                Assert.That(async () => await baseScheduler.DisposeAsync(), Throws.Nothing);
                Assert.That(async () => await dailyCheckScheduler.DisposeAsync(), Throws.Nothing);
            });
        }

        [Test]
        public async Task ConfigEmissionWithUnchangedSchedule_DoesNotRescheduleQuartzJob()
        {
            IScheduler scheduler = Substitute.For<IScheduler>();
            ConfigureQuartzScheduler(scheduler);
            ISchedulerFactory schedulerFactory = Substitute.For<ISchedulerFactory>();
            schedulerFactory.GetScheduler().Returns(_ => new ValueTask<IScheduler>(scheduler));
            CapturingApiConnection apiConnection = new();
            using TestApplicationLifetime appLifetime = new();

            _ = new SubscriptionDrivenTestSchedulerService(schedulerFactory, apiConnection, new SimulatedGlobalConfig(), appLifetime);
            appLifetime.Start();
            await WaitUntil(() => apiConnection.ConfigUpdateHandler != null);

            DateTime firstStart = new(2026, 1, 1, 12, 0, 0);
            apiConnection.Emit(CreateExternalRequestConfig(60, firstStart));
            await WaitUntil(async () => await ScheduleTriggerCallCount(scheduler) == 1);

            apiConnection.Emit(CreateExternalRequestConfig(60, firstStart));
            await Task.Delay(100);
            Assert.That(await ScheduleTriggerCallCount(scheduler), Is.EqualTo(1));

            apiConnection.Emit(CreateExternalRequestConfig(90, firstStart));
            await WaitUntil(async () => await ScheduleTriggerCallCount(scheduler) == 2);
        }

        [Test]
        public async Task ConfigEmission_SchedulesTriggerRelativeToTimeProvider()
        {
            IScheduler scheduler = Substitute.For<IScheduler>();
            ConfigureQuartzScheduler(scheduler);
            ISchedulerFactory schedulerFactory = Substitute.For<ISchedulerFactory>();
            schedulerFactory.GetScheduler().Returns(_ => new ValueTask<IScheduler>(scheduler));
            CapturingApiConnection apiConnection = new();
            using TestApplicationLifetime appLifetime = new();
            DateTime configuredStart = new(2026, 1, 1, 12, 0, 0);
            FixedTimeProvider timeProvider = new(new DateTime(2026, 1, 1, 12, 2, 30));

            _ = new SubscriptionDrivenTestSchedulerService(schedulerFactory, apiConnection, new SimulatedGlobalConfig(), appLifetime, timeProvider);
            appLifetime.Start();
            await WaitUntil(() => apiConnection.ConfigUpdateHandler != null);

            apiConnection.Emit(CreateExternalRequestConfig(60, configuredStart));
            await WaitUntil(async () => await ScheduleTriggerCallCount(scheduler) == 1);

            ITrigger scheduledTrigger = scheduler.ReceivedCalls()
                .Where(call => call.GetMethodInfo().Name == nameof(IScheduler.ScheduleJob))
                .Select(call => call.GetArguments()[0])
                .OfType<ITrigger>()
                .Single();
            Assert.That(scheduledTrigger.StartTimeUtc, Is.EqualTo(new DateTimeOffset(new DateTime(2026, 1, 1, 12, 3, 0))));
        }

        [Test]
        public async Task HourBasedDailySchedule_CreatedInSummer_KeepsWallClockTimeAfterAutumnSwitch()
        {
            IScheduler scheduler = Substitute.For<IScheduler>();
            ConfigureQuartzScheduler(scheduler);
            ISchedulerFactory schedulerFactory = Substitute.For<ISchedulerFactory>();
            schedulerFactory.GetScheduler().Returns(_ => new ValueTask<IScheduler>(scheduler));
            CapturingApiConnection apiConnection = new();
            using TestApplicationLifetime appLifetime = new();
            DateTimeOffset summerNow = WallClockSchedule.ToInstant(new DateTime(2026, 10, 20, 12, 0, 0), kBerlin);
            FixedTimeProvider timeProvider = new(summerNow, kBerlin);

            _ = new HourlyConfigTestSchedulerService(schedulerFactory, apiConnection, new SimulatedGlobalConfig(), appLifetime, timeProvider);
            appLifetime.Start();
            await WaitUntil(() => apiConnection.ConfigUpdateHandler != null);

            apiConnection.Emit(CreateImportAppDataConfig(24, new DateTime(2026, 1, 1, 6, 0, 0)));
            await WaitUntil(async () => await ScheduleTriggerCallCount(scheduler) == 1);

            ITrigger scheduledTrigger = scheduler.ReceivedCalls()
                .Where(call => call.GetMethodInfo().Name == nameof(IScheduler.ScheduleJob))
                .Select(call => call.GetArguments()[0])
                .OfType<ITrigger>()
                .Single();
            DateTimeOffset afterSwitch = WallClockSchedule.ToInstant(new DateTime(2026, 10, 26, 0, 0, 0), kBerlin);
            DateTimeOffset? firstRunAfterSwitch = scheduledTrigger.GetFireTimeAfter(afterSwitch);
            Assert.That(scheduledTrigger.StartTimeUtc, Is.EqualTo(WallClockSchedule.ToInstant(new DateTime(2026, 10, 21, 6, 0, 0), kBerlin)));
            Assert.That(firstRunAfterSwitch, Is.EqualTo(new DateTimeOffset(2026, 10, 26, 6, 0, 0, TimeSpan.FromHours(1))));
        }

        [Test]
        public async Task DailyCheckScheduler_SchedulesNextRunRelativeToTimeProvider()
        {
            IScheduler scheduler = Substitute.For<IScheduler>();
            ConfigureQuartzScheduler(scheduler);
            ISchedulerFactory schedulerFactory = Substitute.For<ISchedulerFactory>();
            schedulerFactory.GetScheduler().Returns(_ => new ValueTask<IScheduler>(scheduler));
            CapturingApiConnection apiConnection = new();
            using TestApplicationLifetime appLifetime = new();
            DateTime configuredStart = new(2026, 1, 1, 3, 0, 0);
            FixedTimeProvider timeProvider = new(new DateTime(2026, 1, 5, 8, 0, 0));

            _ = new DailyCheckSchedulerService(schedulerFactory, apiConnection, new SimulatedGlobalConfig(), appLifetime, timeProvider);
            appLifetime.Start();
            await WaitUntil(() => apiConnection.ConfigUpdateHandler != null);

            apiConnection.Emit(CreateDailyCheckConfig(configuredStart));
            await WaitUntil(async () => await ScheduleJobAndTriggerCallCount(scheduler) == 1);

            ITrigger scheduledTrigger = scheduler.ReceivedCalls()
                .Where(call => call.GetMethodInfo().Name == nameof(IScheduler.ScheduleJob))
                .Select(call => call.GetArguments().ElementAtOrDefault(1))
                .OfType<ITrigger>()
                .Single();
            Assert.That(scheduledTrigger.StartTimeUtc, Is.EqualTo(new DateTimeOffset(new DateTime(2026, 1, 6, 3, 0, 0))));
        }

        [Test]
        public async Task DailyCheckConfigEmissionWithUnchangedSchedule_DoesNotRecreateQuartzJob()
        {
            IScheduler scheduler = Substitute.For<IScheduler>();
            ConfigureQuartzScheduler(scheduler);
            ISchedulerFactory schedulerFactory = Substitute.For<ISchedulerFactory>();
            schedulerFactory.GetScheduler().Returns(_ => new ValueTask<IScheduler>(scheduler));
            CapturingApiConnection apiConnection = new();
            using TestApplicationLifetime appLifetime = new();

            _ = new DailyCheckSchedulerService(schedulerFactory, apiConnection, new SimulatedGlobalConfig(), appLifetime);
            appLifetime.Start();
            await WaitUntil(() => apiConnection.ConfigUpdateHandler != null);

            DateTime firstStart = new(2026, 1, 1, 3, 0, 0);
            apiConnection.Emit(CreateDailyCheckConfig(firstStart));
            await WaitUntil(async () => await ScheduleJobAndTriggerCallCount(scheduler) == 1);

            apiConnection.Emit(CreateDailyCheckConfig(firstStart));
            await Task.Delay(100);
            Assert.That(await ScheduleJobAndTriggerCallCount(scheduler), Is.EqualTo(1));

            apiConnection.Emit(CreateDailyCheckConfig(firstStart.AddHours(1)));
            await WaitUntil(async () => await ScheduleJobAndTriggerCallCount(scheduler) == 2);
        }

        [Test]
        public async Task RuleHitImportScheduler_SchedulesTriggerWithConfiguredUnit()
        {
            IScheduler scheduler = Substitute.For<IScheduler>();
            ConfigureQuartzScheduler(scheduler);
            ISchedulerFactory schedulerFactory = Substitute.For<ISchedulerFactory>();
            schedulerFactory.GetScheduler().Returns(_ => new ValueTask<IScheduler>(scheduler));
            CapturingApiConnection apiConnection = new();
            using TestApplicationLifetime appLifetime = new();
            DateTime configuredStart = DateTime.Now.Date.AddDays(1);

            _ = new ImportRuleHitsSchedulerService(schedulerFactory, apiConnection, new SimulatedGlobalConfig(), appLifetime);
            appLifetime.Start();
            await WaitUntil(() => apiConnection.ConfigUpdateHandler != null);

            apiConnection.Emit(CreateRuleHitImportConfig(2, "Days", configuredStart));
            await WaitUntil(async () => await ScheduleTriggerCallCount(scheduler) == 1);

            ICalendarIntervalTrigger scheduledTrigger = scheduler.ReceivedCalls()
                .Where(call => call.GetMethodInfo().Name == nameof(IScheduler.ScheduleJob))
                .Select(call => call.GetArguments()[0])
                .OfType<ICalendarIntervalTrigger>()
                .Single();
            Assert.Multiple(() =>
            {
                Assert.That(scheduledTrigger.RepeatInterval, Is.EqualTo(2));
                Assert.That(scheduledTrigger.RepeatIntervalUnit, Is.EqualTo(IntervalUnit.Day));
                Assert.That(scheduledTrigger.StartTimeUtc, Is.EqualTo(new DateTimeOffset(configuredStart)));
            });
        }

        [Test]
        public async Task ReportSchedulerService_StartsAndSchedulesRecurringTrigger()
        {
            IScheduler scheduler = Substitute.For<IScheduler>();
            ConfigureQuartzScheduler(scheduler);
            ISchedulerFactory schedulerFactory = Substitute.For<ISchedulerFactory>();
            schedulerFactory.GetScheduler().Returns(_ => new ValueTask<IScheduler>(scheduler));
            using TestApplicationLifetime appLifetime = new();

            _ = new ReportSchedulerService(schedulerFactory, appLifetime);
            appLifetime.Start();

            await WaitUntil(async () => await ScheduleTriggerCallCount(scheduler) == 1);
            await scheduler.Received(1).Exists(new JobKey("ReportJob"), Arg.Any<CancellationToken>());
            await scheduler.Received(1).AddJob(
                Arg.Is<IJobDetail>(job => job.Key == new JobKey("ReportJob") && job.Durable),
                Arg.Any<AddJobOptions>(),
                Arg.Any<CancellationToken>());
            await scheduler.Received(1).UnscheduleJob(new TriggerKey("ReportTrigger"), Arg.Any<CancellationToken>());
        }

        private static void ConfigureQuartzScheduler(IScheduler scheduler)
        {
            scheduler.Exists(Arg.Any<JobKey>(), Arg.Any<CancellationToken>()).Returns(_ => new ValueTask<bool>(false));
            scheduler.AddJob(Arg.Any<IJobDetail>(), Arg.Any<AddJobOptions>(), Arg.Any<CancellationToken>()).Returns(_ => default);
            scheduler.UnscheduleJob(Arg.Any<TriggerKey>(), Arg.Any<CancellationToken>()).Returns(_ => new ValueTask<bool>(false));
            scheduler.DeleteJob(Arg.Any<JobKey>(), Arg.Any<CancellationToken>()).Returns(_ => new ValueTask<bool>(true));
            scheduler.ScheduleJob(Arg.Any<ITrigger>(), Arg.Any<ScheduleJobOptions>(), Arg.Any<CancellationToken>()).Returns(_ => new ValueTask<DateTimeOffset>(DateTimeOffset.Now));
            scheduler.ScheduleJob(Arg.Any<IJobDetail>(), Arg.Any<ITrigger>(), Arg.Any<ScheduleJobOptions>(), Arg.Any<CancellationToken>()).Returns(_ => new ValueTask<DateTimeOffset>(DateTimeOffset.Now));
        }

        private static async Task<int> ScheduleTriggerCallCount(IScheduler scheduler)
        {
            try
            {
                await scheduler.Received().ScheduleJob(Arg.Any<ITrigger>(), Arg.Any<ScheduleJobOptions>(), Arg.Any<CancellationToken>());
                return scheduler.ReceivedCalls().Count(call => call.GetMethodInfo().Name == nameof(IScheduler.ScheduleJob)
                    && call.GetArguments().Length > 0
                    && call.GetArguments()[0] is ITrigger);
            }
            catch
            {
                return 0;
            }
        }

        private static async Task<int> ScheduleJobAndTriggerCallCount(IScheduler scheduler)
        {
            try
            {
                await scheduler.Received().ScheduleJob(Arg.Any<IJobDetail>(), Arg.Any<ITrigger>(), Arg.Any<ScheduleJobOptions>(), Arg.Any<CancellationToken>());
                return scheduler.ReceivedCalls().Count(call => call.GetMethodInfo().Name == nameof(IScheduler.ScheduleJob)
                    && call.GetArguments().Length > 1
                    && call.GetArguments()[0] is IJobDetail
                    && call.GetArguments()[1] is ITrigger);
            }
            catch
            {
                return 0;
            }
        }

        private static List<ConfigItem> CreateExternalRequestConfig(int sleepTime, DateTime startAt)
        {
            return
            [
                new() { Key = "externalRequestSleepTime", Value = sleepTime.ToString(CultureInfo.InvariantCulture) },
                new() { Key = "externalRequestStartAt", Value = startAt.ToString("O", CultureInfo.InvariantCulture) }
            ];
        }

        private static List<ConfigItem> CreateRuleHitImportConfig(int sleepTime, string sleepTimeUnit, DateTime startAt)
        {
            return
            [
                new() { Key = "importRuleHitsSleepTime", Value = sleepTime.ToString(CultureInfo.InvariantCulture) },
                new() { Key = "importRuleHitsSleepTimeUnit", Value = sleepTimeUnit },
                new() { Key = "importRuleHitsStartAt", Value = startAt.ToString("O", CultureInfo.InvariantCulture) }
            ];
        }

        private static List<ConfigItem> CreateImportAppDataConfig(int sleepTimeHours, DateTime startAt)
        {
            return
            [
                new() { Key = "importAppDataSleepTime", Value = sleepTimeHours.ToString(CultureInfo.InvariantCulture) },
                new() { Key = "importAppDataStartAt", Value = startAt.ToString("O", CultureInfo.InvariantCulture) }
            ];
        }

        private static List<ConfigItem> CreateDailyCheckConfig(DateTime startAt)
        {
            return
            [
                new() { Key = "dailyCheckStartAt", Value = startAt.ToString("O", CultureInfo.InvariantCulture) }
            ];
        }

        private static async Task WaitUntil(Func<bool> condition)
        {
            await WaitUntil(() => Task.FromResult(condition()));
        }

        private static async Task WaitUntil(Func<Task<bool>> condition)
        {
            Assert.That(await PollingWait.UntilAsync(condition, kConditionTimeout), Is.True,
                "Condition was not met in time.");
        }

        private sealed class CapturingApiConnection : SimulatedApiConnection
        {
            public GraphQlApiSubscription<List<ConfigItem>>.SubscriptionUpdate? ConfigUpdateHandler { get; private set; }

            public void Emit(List<ConfigItem> configItems)
            {
                ConfigUpdateHandler?.Invoke(configItems);
            }

            public override GraphQlApiSubscription<SubscriptionResponseType> GetSubscription<SubscriptionResponseType>(
                Action<Exception> exceptionHandler,
                GraphQlApiSubscription<SubscriptionResponseType>.SubscriptionUpdate subscriptionUpdateHandler,
                string subscription,
                object? variables = null,
                string? operationName = null)
            {
                if (typeof(SubscriptionResponseType) == typeof(List<ConfigItem>))
                {
                    ConfigUpdateHandler = (GraphQlApiSubscription<List<ConfigItem>>.SubscriptionUpdate)(object)subscriptionUpdateHandler;
                }

                return new SimulatedApiSubscription<SubscriptionResponseType>(
                    this,
                    new GraphQLHttpClient(new GraphQLHttpClientOptions(), new SystemTextJsonSerializer(), new()),
                    new GraphQLRequest(subscription, variables, operationName),
                    exceptionHandler,
                    subscriptionUpdateHandler);
            }
        }

        private sealed class TestApplicationLifetime : IHostApplicationLifetime, IDisposable
        {
            private readonly CancellationTokenSource started = new();
            private readonly CancellationTokenSource stopping = new();
            private readonly CancellationTokenSource stopped = new();

            public CancellationToken ApplicationStarted => started.Token;

            public CancellationToken ApplicationStopping => stopping.Token;

            public CancellationToken ApplicationStopped => stopped.Token;

            public void Start()
            {
                started.Cancel();
            }

            public void StopApplication()
            {
                stopping.Cancel();
                stopped.Cancel();
            }

            public void Dispose()
            {
                started.Dispose();
                stopping.Dispose();
                stopped.Dispose();
            }
        }
    }
}
#pragma warning restore CA2012
