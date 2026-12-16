using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Config.Api.Data;
using FWO.Data;
using FWO.Data.Flow;
using FWO.Middleware.Server.Jobs;
using FWO.Middleware.Server.Services;
using FWO.Test.Helpers;
using GraphQL;
using GraphQL.Client.Http;
using GraphQL.Client.Serializer.SystemTextJson;
using Microsoft.Extensions.Hosting;
using NSubstitute;
using NUnit.Framework;
using Quartz;

// Quartz 4 returns ValueTask from IScheduler/ISchedulerFactory. The NSubstitute arrange calls below
// only record the invocation - the returned instance is never awaited, so CA2012 does not apply.
#pragma warning disable CA2012

namespace FWO.Test
{
    [TestFixture]
    internal class UpdateFlowsSchedulerServiceTest
    {
        private static readonly TimeSpan kConditionTimeout = TimeSpan.FromSeconds(10);

        [Test]
        public async Task ConfigWithFlowSync_SchedulesRequestCheckAndRequestsAllManagementsOnce()
        {
            IScheduler scheduler = CreateScheduler();
            RecordingApiConnection apiConnection = new();
            using TestApplicationLifetime appLifetime = new();
            _ = new UpdateFlowsSchedulerService(CreateFactory(scheduler), apiConnection, new SimulatedGlobalConfig(), appLifetime);
            appLifetime.Start();
            await WaitUntil(() => apiConnection.ConfigUpdateHandler != null);

            apiConnection.Emit(CreateFlowSyncConfig(60));
            await WaitUntil(() => ScheduledTriggerKeys(scheduler).Contains(UpdateFlowsJob.RequestTriggerKeyName)
                && apiConnection.Requests.Count == 1);
            apiConnection.Emit(CreateFlowSyncConfig(120));
            await WaitUntil(() => ScheduledTriggerKeys(scheduler).Count(key => key == UpdateFlowsJob.RequestTriggerKeyName) == 2);

            Assert.That(ScheduledTriggerKeys(scheduler), Does.Contain("UpdateFlowsTrigger"));
            Assert.That(apiConnection.Requests, Has.Count.EqualTo(1));
            Assert.That(apiConnection.Requests[0], Is.EqualTo(new List<int> { 3, 5 }));
        }

        /// <summary>Both polling jobs start from the current instant even when an interval spans a DST change.</summary>
        [TestCase(true, 60)]
        [TestCase(false, 60)]
        [TestCase(true, 86400)]
        [TestCase(false, 86400)]
        public async Task PollingStartsOneSecondAfterScheduling(bool flowSync, int seconds)
        {
            IScheduler scheduler = CreateScheduler();
            ISchedulerFactory factory = CreateFactory(scheduler);
            RecordingApiConnection api = new();
            using TestApplicationLifetime lifetime = new();
            DateTimeOffset now = new(2026, 11, 1, 5, 30, 0, TimeSpan.Zero);
            FixedTimeProvider clock = new(now, TimeZoneInfo.Utc);
            SimulatedGlobalConfig config = new() { InstallationTimeZone = "America/New_York" };
            await using IAsyncDisposable service = flowSync
                ? new UpdateFlowsSchedulerService(factory, api, config, lifetime, clock)
                : new UpdateRuleOwnerMappingSchedulerService(factory, api, config, lifetime, clock);
            lifetime.Start();
            await WaitUntil(() => api.ConfigUpdateHandler != null);

            string key = flowSync ? "UpdateFlowsTrigger" : "UpdateRuleOwnerMappingTrigger";
            api.Emit(flowSync ? CreateFlowSyncConfig(seconds) : [new() { Key = "updateRuleOwnerMappingSleepTime", Value = seconds.ToString() }]);
            await WaitUntil(() => ScheduledTriggerKeys(scheduler).Contains(key));
            ITrigger trigger = scheduler.ReceivedCalls().Select(call => call.GetArguments().FirstOrDefault())
                .OfType<ITrigger>().Single(trigger => trigger.Key.Name == key);

            Assert.That(trigger.StartTimeUtc, Is.EqualTo(now.AddSeconds(1)));
            Assert.That(trigger.GetFireTimeAfter(trigger.StartTimeUtc), Is.EqualTo(now.AddSeconds(1 + seconds)));
        }

        [Test]
        public async Task ConfigWithoutFlowSync_SchedulesRequestCheckButRequestsNothing()
        {
            IScheduler scheduler = CreateScheduler();
            RecordingApiConnection apiConnection = new();
            using TestApplicationLifetime appLifetime = new();
            _ = new UpdateFlowsSchedulerService(CreateFactory(scheduler), apiConnection, new SimulatedGlobalConfig(), appLifetime);
            appLifetime.Start();
            await WaitUntil(() => apiConnection.ConfigUpdateHandler != null);

            apiConnection.Emit(CreateFlowSyncConfig(0));
            await WaitUntil(() => ScheduledTriggerKeys(scheduler).Contains(UpdateFlowsJob.RequestTriggerKeyName));

            Assert.That(ScheduledTriggerKeys(scheduler), Does.Not.Contain("UpdateFlowsTrigger"));
            Assert.That(apiConnection.Requests, Is.Empty);
        }

        private static List<ConfigItem> CreateFlowSyncConfig(int sleepTime)
        {
            return [new() { Key = "flowSyncSleepTime", Value = sleepTime.ToString() }];
        }

        private static IScheduler CreateScheduler()
        {
            IScheduler scheduler = Substitute.For<IScheduler>();
            scheduler.Exists(Arg.Any<JobKey>(), Arg.Any<CancellationToken>()).Returns(_ => new ValueTask<bool>(false));
            scheduler.AddJob(Arg.Any<IJobDetail>(), Arg.Any<AddJobOptions>(), Arg.Any<CancellationToken>()).Returns(_ => default);
            scheduler.UnscheduleJob(Arg.Any<TriggerKey>(), Arg.Any<CancellationToken>()).Returns(_ => new ValueTask<bool>(false));
            scheduler.ScheduleJob(Arg.Any<ITrigger>(), Arg.Any<ScheduleJobOptions>(), Arg.Any<CancellationToken>()).Returns(_ => new ValueTask<DateTimeOffset>(DateTimeOffset.Now));
            return scheduler;
        }

        private static ISchedulerFactory CreateFactory(IScheduler scheduler)
        {
            ISchedulerFactory schedulerFactory = Substitute.For<ISchedulerFactory>();
            schedulerFactory.GetScheduler().Returns(_ => new ValueTask<IScheduler>(scheduler));
            return schedulerFactory;
        }

        private static List<string> ScheduledTriggerKeys(IScheduler scheduler)
        {
            return [.. scheduler.ReceivedCalls()
                .Where(call => call.GetMethodInfo().Name == nameof(IScheduler.ScheduleJob) && call.GetArguments().FirstOrDefault() is ITrigger)
                .Select(call => ((ITrigger)call.GetArguments()[0]!).Key.Name)];
        }

        private static async Task WaitUntil(Func<bool> condition)
        {
            Assert.That(await PollingWait.UntilAsync(() => Task.FromResult(condition()), kConditionTimeout), Is.True, "Condition was not met in time.");
        }

        private sealed class RecordingApiConnection : SimulatedApiConnection
        {
            private readonly Lock requestsLock = new();
            private readonly List<List<int>> requests = [];

            public GraphQlApiSubscription<List<ConfigItem>>.SubscriptionUpdate? ConfigUpdateHandler { get; private set; }

            public List<List<int>> Requests
            {
                get
                {
                    lock (requestsLock)
                    {
                        return [.. requests];
                    }
                }
            }

            public void Emit(List<ConfigItem> configItems)
            {
                ConfigUpdateHandler?.Invoke(configItems);
            }

            public override Task<T> SendQueryAsync<T>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                if (query == FlowQueries.getFlowSelectableManagements)
                {
                    return Task.FromResult((T)(object)new List<Management> { new() { Id = 3 }, new() { Id = 5 } });
                }
                if (query == FlowMutations.requestFlowSync)
                {
                    List<object> requestObjects = (List<object>)variables!.GetType().GetProperty("requests")!.GetValue(variables)!;
                    lock (requestsLock)
                    {
                        requests.Add([.. requestObjects.Select(request => (int)request.GetType().GetProperty("mgm_id")!.GetValue(request)!)]);
                    }
                    return Task.FromResult((T)(object)new MutationResult { AffectedRows = requestObjects.Count });
                }
                throw new AssertionException($"Unexpected query: {query}");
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
