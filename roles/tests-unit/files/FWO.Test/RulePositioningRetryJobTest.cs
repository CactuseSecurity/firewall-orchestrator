using System.Reflection;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Config.Api.Data;
using FWO.Data.Workflow;
using FWO.Middleware.Server.Jobs;
using FWO.Middleware.Server.Services;
using FWO.Services.RulePositioning;
using NUnit.Framework;
using Quartz;

namespace FWO.Test;

[TestFixture]
public class RulePositioningRetryJobTest
{
    private const long kTicketId = 7;
    private static readonly ConfigItem[] kShortTimeLimit = [new() { Key = "rulePositioningTimeout", Value = "3", User = 0 }];

    [Test]
    public async Task Execute_RetriesWaitingTasksWithTheCurrentTimeLimit()
    {
        JobApiConnection api = new();
        RecordingRulePositioningWorkflowCaller caller = new();
        RulePositioningRetryJob job = new(api, new SimulatedGlobalConfig(), new WorkflowTicketLocks(), caller);

        await job.Execute(null!);

        Assert.Multiple(() =>
        {
            Assert.That(api.Queries[0], Is.EqualTo(ConfigQueries.getConfigItemsByUser));
            Assert.That(caller.CalculationCount, Is.EqualTo(1));
            Assert.That(caller.LastImplementationTask!.Id, Is.EqualTo(41));
            Assert.That(caller.LastCancellationToken.CanBeCanceled, Is.True);
        });
    }

    [Test]
    public async Task Execute_ReportsAFailedRunAsJobFailure()
    {
        JobApiConnection api = new() { AwaitingQueryFails = true };
        RulePositioningRetryJob job = new(api, new SimulatedGlobalConfig(), new WorkflowTicketLocks(),
            new RecordingRulePositioningWorkflowCaller());

        await Assert.ThrowsAsync<JobExecutionException>(async () => await job.Execute(null!));
    }

    [Test]
    public async Task Execute_EndsQuietlyWhenStopped()
    {
        JobApiConnection api = new();
        RulePositioningRetryJob job = new(api, new SimulatedGlobalConfig(), new WorkflowTicketLocks(),
            new RecordingRulePositioningWorkflowCaller());
        using CancellationTokenSource stop = new();
        stop.Cancel();

        await Assert.DoesNotThrowAsync(async () => await job.Execute(null!, stop.Token));
    }

    [Test]
    public void SchedulerService_RunsEveryFiveMinutes()
    {
        RulePositioningRetrySchedulerService service = new(null!, new JobApiConnection(), new SimulatedGlobalConfig(),
            new NotStartingLifetime());

        Assert.Multiple(() =>
        {
            Assert.That(GetProtected<int>(service, "SleepTime"), Is.EqualTo(RulePositioningRetrySchedulerService.kIntervalMinutes));
            Assert.That(GetProtected<TimeSpan>(service, "Interval"), Is.EqualTo(TimeSpan.FromMinutes(5)));
            Assert.That(GetProtected<DateTime?>(service, "StartAt"), Is.Not.Null);
            Assert.That(GetProtected<string>(service, "IntervalLogSuffix"), Is.EqualTo("m"));
        });
    }

    private static TValue GetProtected<TValue>(object instance, string propertyName)
    {
        PropertyInfo property = instance.GetType().GetProperty(propertyName, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingMemberException(instance.GetType().Name, propertyName);
        return (TValue)property.GetValue(instance)!;
    }

    private sealed class NotStartingLifetime : Microsoft.Extensions.Hosting.IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => CancellationToken.None;
        public CancellationToken ApplicationStopping => CancellationToken.None;
        public CancellationToken ApplicationStopped => CancellationToken.None;

        public void StopApplication()
        {
            // the test host is never stopped
        }
    }

    private sealed class JobApiConnection : SimulatedApiConnection
    {
        public bool AwaitingQueryFails { get; init; }
        public List<string> Queries { get; } = [];

        public override Task<T> SendQueryAsync<T>(string query, object? variables = null, string? operationName = null,
            QueryChunkingOptions? chunkingOptions = null)
        {
            Queries.Add(query);
            if (query == ConfigQueries.getConfigItemsByUser)
            {
                return Task.FromResult((T)(object)kShortTimeLimit);
            }
            if (query == ConfigQueries.getCustomTextsPerLanguage)
            {
                return Task.FromResult((T)(object)new List<UiText>());
            }
            if (query == RequestQueries.getImplTasksAwaitingRulePositioning)
            {
                if (AwaitingQueryFails)
                {
                    throw new InvalidOperationException("query failed");
                }
                List<RulePositioningRetryRunner.AwaitingImplTask> awaiting =
                    [new() { Id = 41, ReqTask = new() { TicketId = kTicketId } }];
                return Task.FromResult((T)(object)awaiting);
            }
            if (query == RequestQueries.getTicketById)
            {
                WfReqTask reqTask = new() { Id = 31, TicketId = kTicketId, ImplementationTasks = [new() { Id = 41, ReqTaskId = 31 }] };
                return Task.FromResult((T)(object)new WfTicket { Id = kTicketId, Tasks = [reqTask] });
            }
            throw new InvalidOperationException($"Unexpected query in retry job test: {query}");
        }
    }
}
