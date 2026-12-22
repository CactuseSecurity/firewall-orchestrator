using System.Reflection;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Data;
using FWO.Data.RulePositioning;
using FWO.Data.Workflow;
using FWO.Middleware.Server.Services;
using FWO.Services.RulePositioning;
using NUnit.Framework;

namespace FWO.Test;

[TestFixture]
public class RulePositioningRetryRunnerTest
{
    private const long kFirstTicketId = 7;
    private const long kSecondTicketId = 8;
    private static readonly int[] kBundleGatewayIds = [21, 22];
    private static readonly int[] kFirstGatewayIds = [21];
    /// <summary>
    /// Tasks given up with the gateway and management they had, which guard the write against a later change of either.
    /// </summary>
    private static readonly (long, RulePositioningTarget)[] kGivenUpWithTarget =
        [(40, new(7, 3)), (41, new(8, 4)), (52, new(9, null))];
    private static readonly RulePositioningTarget[] kTargetOfTheTicket = [new(23, 24)];
    private static readonly DateTimeOffset kNow = new(2026, 12, 16, 9, 0, 0, TimeSpan.Zero);

    [Test]
    public async Task Run_RetriesWaitingTasksTicketByTicketInOneTimeLimit()
    {
        RetryApiConnection api = new();
        api.Awaiting.AddRange([Awaiting(41, kFirstTicketId), Awaiting(42, kFirstTicketId), Awaiting(51, kSecondTicketId)]);
        api.Tickets[kFirstTicketId] = Ticket(kFirstTicketId, 31, 41, 42, 43);
        api.Tickets[kSecondTicketId] = Ticket(kSecondTicketId, 32, 51);
        List<CancellationToken> tokens = [];
        RecordingRulePositioningWorkflowCaller caller = new()
        {
            Calculation = token =>
            {
                tokens.Add(token);
                return Task.FromResult(new RulePositioningWorkflowOutcome(RulePositioningWorkflowStatus.Stored));
            }
        };

        int attempted = await Runner(api, caller, new WorkflowTicketLocks()).Run(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(attempted, Is.EqualTo(3));
            Assert.That(caller.Calls.Select(call => call.ImplementationTask.Id), Is.EqualTo(new long[] { 41, 42, 51 }));
            Assert.That(caller.Calls[0].RequestTask.Id, Is.EqualTo(31));
            Assert.That(caller.Calls[2].RequestTask.Id, Is.EqualTo(32));
            Assert.That(tokens[1], Is.EqualTo(tokens[0]));
            Assert.That(tokens[2], Is.Not.EqualTo(tokens[0]));
            Assert.That(api.TicketReads, Is.EqualTo(2));
        });
    }

    [Test]
    public async Task Run_QueriesWithStaleLimitMaxAttemptsAndRunLimit()
    {
        RetryApiConnection api = new();
        RulePositioningRetryRunner runner = Runner(api, new RecordingRulePositioningWorkflowCaller(), new WorkflowTicketLocks());

        int attempted = await runner.Run(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(attempted, Is.Zero);
            Assert.That(api.StaleBefore, Is.EqualTo(kNow.UtcDateTime - runner.StalePendingAge));
            Assert.That(api.MaxAttempts, Is.EqualTo(RulePositioningTaskStatus.kMaxAttempts));
            Assert.That(api.Limit, Is.EqualTo(RulePositioningRetryRunner.kMaxTasksPerRun));
        });
    }

    [Test]
    public async Task Run_SkipsTicketsLockedByWorkflowActions()
    {
        RetryApiConnection api = new();
        api.Awaiting.Add(Awaiting(41, kFirstTicketId));
        api.Tickets[kFirstTicketId] = Ticket(kFirstTicketId, 31, 41);
        WorkflowTicketLocks locks = new();
        RecordingRulePositioningWorkflowCaller caller = new();

        using IDisposable? actionLock = locks.TryAcquireImmediately(kFirstTicketId, "workflow action");
        int attempted = await Runner(api, caller, locks).Run(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(attempted, Is.Zero);
            Assert.That(caller.CalculationCount, Is.Zero);
            Assert.That(api.TicketReads, Is.Zero);
        });
    }

    [Test]
    public async Task Run_GivesUpTasksWithoutTicketOrMissingFromTheirTicket()
    {
        RetryApiConnection api = new();
        api.Awaiting.AddRange([new() { Id = 40, DeviceId = 7, ManagementId = 3 }, Awaiting(41, kFirstTicketId, 8, 4), Awaiting(52, kSecondTicketId, 9)]);
        api.Tickets[kSecondTicketId] = Ticket(kSecondTicketId, 32, 51);
        RecordingRulePositioningWorkflowCaller caller = new();

        string output = await Helpers.ConsoleOutput.CaptureAsync(async () =>
            await Runner(api, caller, new WorkflowTicketLocks()).Run(CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(caller.CalculationCount, Is.Zero);
            Assert.That(caller.NotRetried.Zip(caller.NotRetriedTargets), Is.EquivalentTo(kGivenUpWithTarget));
            Assert.That(api.TicketReads, Is.EqualTo(2));
            Assert.That(output, Does.Contain("Implementation task 40 has no ticket"));
            Assert.That(output, Does.Contain($"Implementation task 52 is not part of ticket {kSecondTicketId}"));
        });
    }

    [Test]
    public async Task Run_GivesUpTasksThatAreNotApplicableAnyMore()
    {
        RetryApiConnection api = new();
        api.Awaiting.AddRange([Awaiting(41, kFirstTicketId), Awaiting(42, kFirstTicketId)]);
        api.Tickets[kFirstTicketId] = Ticket(kFirstTicketId, 31, 41, 42);
        // the gateway and management of the loaded task count, not the ones of the selection
        api.Tickets[kFirstTicketId].Tasks[0].ImplementationTasks[0].DeviceId = 23;
        api.Tickets[kFirstTicketId].Tasks[0].ImplementationTasks[0].ManagementId = 24;
        int calculations = 0;
        RecordingRulePositioningWorkflowCaller caller = new()
        {
            // the first task (41) does not need a position any more, e.g. because its request task was changed
            Calculation = _ => Task.FromResult(new RulePositioningWorkflowOutcome(++calculations == 1
                ? RulePositioningWorkflowStatus.NotApplicable
                : RulePositioningWorkflowStatus.Stored))
        };

        int attempted = await Runner(api, caller, new WorkflowTicketLocks()).Run(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(attempted, Is.EqualTo(1));
            Assert.That(caller.CalculationCount, Is.EqualTo(2));
            Assert.That(caller.NotRetried, Is.EqualTo(new long[] { 41 }));
            Assert.That(caller.NotRetriedTargets, Is.EqualTo(kTargetOfTheTicket));
        });
    }

    [Test]
    public async Task Run_LogsWhenGivingUpCannotBeRecorded()
    {
        RetryApiConnection api = new();
        api.Awaiting.Add(new() { Id = 40 });
        RecordingRulePositioningWorkflowCaller caller = new() { NotRetriedRecorded = false };

        string output = await Helpers.ConsoleOutput.CaptureAsync(async () =>
            await Runner(api, caller, new WorkflowTicketLocks()).Run(CancellationToken.None));

        Assert.That(output, Does.Contain("retries of implementation task 40 could not be recorded"));
    }

    [Test]
    public async Task Run_DoesNotHoldTheTicketLockDuringTheCalculation()
    {
        RetryApiConnection api = new();
        api.Awaiting.Add(Awaiting(41, kFirstTicketId));
        api.Tickets[kFirstTicketId] = Ticket(kFirstTicketId, 31, 41);
        WorkflowTicketLocks locks = new();
        bool actionGotLock = false;
        RecordingRulePositioningWorkflowCaller caller = new()
        {
            Calculation = async cancellationToken =>
            {
                // a workflow action on the same ticket must not wait for a long running retry
                using IDisposable? actionLock = await locks.TryAcquireAsync(kFirstTicketId, "workflow action", cancellationToken)
                    .WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
                actionGotLock = actionLock != null;
                return new RulePositioningWorkflowOutcome(RulePositioningWorkflowStatus.Stored);
            }
        };

        int attempted = await Runner(api, caller, locks).Run(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(attempted, Is.EqualTo(1));
            Assert.That(actionGotLock, Is.True);
            Assert.That(locks.Count, Is.Zero);
        });
    }

    [Test]
    public async Task Run_StopsBetweenTicketsWhenCancelled()
    {
        RetryApiConnection api = new();
        api.Awaiting.Add(Awaiting(41, kFirstTicketId));
        using CancellationTokenSource stop = new();
        stop.Cancel();

        await Assert.CatchAsync<OperationCanceledException>(async () =>
            await Runner(api, new RecordingRulePositioningWorkflowCaller(), new WorkflowTicketLocks()).Run(stop.Token));
    }

    [Test]
    public async Task Run_LastTimedOutAttemptIsLoggedAsGivenUp()
    {
        RetryApiConnection api = new();
        api.Awaiting.Add(Awaiting(41, kFirstTicketId));
        api.Tickets[kFirstTicketId] = Ticket(kFirstTicketId, 31, 41);
        api.Tickets[kFirstTicketId].Tasks[0].ImplementationTasks[0].RulePositioningAttempts = RulePositioningTaskStatus.kMaxAttempts - 1;
        RecordingRulePositioningWorkflowCaller caller = new() { Outcome = new(RulePositioningWorkflowStatus.TimedOut) };

        string output = await Helpers.ConsoleOutput.CaptureAsync(async () =>
            await Runner(api, caller, new WorkflowTicketLocks()).Run(CancellationToken.None));

        Assert.That(output, Does.Contain("is not retried any more"));
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task Run_PositionsABundledTaskForTheWholeBundleIfBundlesAreConsidered(bool considerBundling)
    {
        RetryApiConnection api = new();
        api.Awaiting.Add(Awaiting(41, kFirstTicketId));
        WfReqTask firstTask = new()
        {
            Id = 31,
            TicketId = kFirstTicketId,
            ImplementationTasks = [new WfImplTask { Id = 41, ReqTaskId = 31 }]
        };
        WfReqTask secondTask = new() { Id = 32, TicketId = kFirstTicketId };
        firstTask.SetDeviceList([21]);
        secondTask.SetDeviceList([22]);
        firstTask.SetAddInfo(AdditionalInfoKeys.FlowBundleId, "bundle-31-32");
        secondTask.SetAddInfo(AdditionalInfoKeys.FlowBundleId, "bundle-31-32");
        api.Tickets[kFirstTicketId] = new WfTicket { Id = kFirstTicketId, Tasks = [firstTask, secondTask] };
        RecordingRulePositioningWorkflowCaller caller = new();
        RulePositioningRetryRunner runner = new(api, caller, new WorkflowTicketLocks(), TimeSpan.FromMinutes(1),
            new FixedTimeProvider(kNow), considerBundling);

        int attempted = await runner.Run(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(attempted, Is.EqualTo(1));
            Assert.That(caller.LastImplementationTask!.Id, Is.EqualTo(41));
            Assert.That(caller.LastRequestTask!.Id, Is.EqualTo(31));
            Assert.That(caller.LastRequestTask.GetDeviceList(), considerBundling ? Is.EquivalentTo(kBundleGatewayIds) : Is.EqualTo(kFirstGatewayIds));
        });
    }

    [Test]
    public async Task Run_PassesTheHoldingRequestTaskIfTheContextCannotBeResolved()
    {
        RetryApiConnection api = new();
        api.Awaiting.Add(Awaiting(41, kFirstTicketId));
        // the implementation task names a request task that is not part of the ticket
        api.Tickets[kFirstTicketId] = new WfTicket
        {
            Id = kFirstTicketId,
            Tasks = [new WfReqTask { Id = 31, TicketId = kFirstTicketId, ImplementationTasks = [new WfImplTask { Id = 41, ReqTaskId = 99 }] }]
        };
        RecordingRulePositioningWorkflowCaller caller = new();

        await Runner(api, caller, new WorkflowTicketLocks()).Run(CancellationToken.None);

        Assert.That(caller.LastRequestTask!.Id, Is.EqualTo(31));
    }

    [TestCase(1, 10)]
    [TestCase(60, 600)]
    [TestCase(3600, 7200)]
    public void RetryTimeLimit_IsTenTimesTheOperationLimitAtMostTwoHours(int operationSeconds, int expectedSeconds)
    {
        RulePositioningRetryRunner runner = new(new RetryApiConnection(), new RecordingRulePositioningWorkflowCaller(),
            new WorkflowTicketLocks(), TimeSpan.FromSeconds(operationSeconds));

        Assert.Multiple(() =>
        {
            Assert.That(runner.RetryTimeLimit, Is.EqualTo(TimeSpan.FromSeconds(expectedSeconds)));
            Assert.That(runner.StalePendingAge, Is.EqualTo(runner.RetryTimeLimit + RulePositioningRetryRunner.kPendingMargin));
        });
    }

    private static RulePositioningRetryRunner Runner(ApiConnection api, IRulePositioningWorkflowCaller caller, WorkflowTicketLocks locks)
    {
        return new RulePositioningRetryRunner(api, caller, locks, TimeSpan.FromMinutes(1), new FixedTimeProvider(kNow));
    }

    private static RulePositioningRetryRunner.AwaitingImplTask Awaiting(long implTaskId, long ticketId, int? gatewayId = null,
        int? managementId = null)
    {
        return new() { Id = implTaskId, DeviceId = gatewayId, ManagementId = managementId, ReqTask = new() { TicketId = ticketId } };
    }

    private static WfTicket Ticket(long ticketId, long reqTaskId, params long[] implTaskIds)
    {
        WfReqTask reqTask = new()
        {
            Id = reqTaskId,
            TicketId = ticketId,
            ImplementationTasks = [.. implTaskIds.Select(id => new WfImplTask { Id = id, ReqTaskId = reqTaskId })]
        };
        return new WfTicket { Id = ticketId, Tasks = [reqTask] };
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class RetryApiConnection : SimulatedApiConnection
    {
        public List<RulePositioningRetryRunner.AwaitingImplTask> Awaiting { get; } = [];
        public Dictionary<long, WfTicket> Tickets { get; } = [];
        public int TicketReads { get; private set; }
        public DateTime? StaleBefore { get; private set; }
        public int? MaxAttempts { get; private set; }
        public int? Limit { get; private set; }

        public override Task<T> SendQueryAsync<T>(string query, object? variables = null, string? operationName = null,
            QueryChunkingOptions? chunkingOptions = null)
        {
            if (query == RequestQueries.getImplTasksAwaitingRulePositioning)
            {
                StaleBefore = Read<DateTime>(variables, "staleBefore");
                MaxAttempts = Read<int>(variables, "maxAttempts");
                Limit = Read<int>(variables, "limit");
                return Task.FromResult((T)(object)Awaiting);
            }
            if (query == RequestQueries.getTicketById)
            {
                TicketReads++;
                long id = Read<long>(variables, "id");
                return Task.FromResult((T)(object)(Tickets.TryGetValue(id, out WfTicket? ticket) ? ticket : null)!);
            }
            throw new InvalidOperationException($"Unexpected query in retry runner test: {query}");
        }

        private static TValue Read<TValue>(object? variables, string name)
        {
            PropertyInfo property = variables!.GetType().GetProperty(name)
                ?? throw new InvalidOperationException($"Missing variable {name}.");
            return (TValue)property.GetValue(variables)!;
        }
    }
}
