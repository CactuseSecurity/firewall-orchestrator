using FWO.Data;
using FWO.Data.Workflow;
using FWO.Services.RulePositioning;
using FWO.Services.Workflow;
using NUnit.Framework;

namespace FWO.Test;

[TestFixture]
public class ActionHandlerRulePositioningTest
{
    private const int kRequestTaskId = 31;
    private const int kGatewayId = 21;

    [Test]
    public async Task DoStateChangeActions_TasksOfOneOperationShareOneTimeLimit()
    {
        List<(CancellationToken Token, bool CancelledAtStart)> calls = [];
        RecordingRulePositioningWorkflowCaller caller = new()
        {
            Calculation = async cancellationToken =>
            {
                calls.Add((cancellationToken, cancellationToken.IsCancellationRequested));
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ContinueWith(_ => { }, TaskScheduler.Default);
                return new RulePositioningWorkflowOutcome(RulePositioningWorkflowStatus.TimedOut);
            }
        };
        ActionHandler handler = Handler(caller, TimeSpan.FromMilliseconds(30));

        using (RulePositioningOperationScope.Begin())
        {
            await handler.DoStateChangeActions(ImplementationTask(41), WfObjectScopes.ImplementationTask, creatingRequestTask: RequestTask());
            await handler.DoStateChangeActions(ImplementationTask(42), WfObjectScopes.ImplementationTask, creatingRequestTask: RequestTask());
        }

        Assert.Multiple(() =>
        {
            Assert.That(calls, Has.Count.EqualTo(2));
            Assert.That(calls[1].Token, Is.EqualTo(calls[0].Token));
            Assert.That(calls[0].CancelledAtStart, Is.False);
            Assert.That(calls[1].CancelledAtStart, Is.True);
        });
    }

    [Test]
    public async Task DoStateChangeActions_SeparateOperationsGetSeparateTimeLimits()
    {
        List<CancellationToken> tokens = [];
        RecordingRulePositioningWorkflowCaller caller = new()
        {
            Calculation = cancellationToken =>
            {
                tokens.Add(cancellationToken);
                return Task.FromResult(new RulePositioningWorkflowOutcome(RulePositioningWorkflowStatus.Stored));
            }
        };
        ActionHandler handler = Handler(caller, TimeSpan.FromMinutes(1));

        await handler.DoStateChangeActions(ImplementationTask(41), WfObjectScopes.ImplementationTask, creatingRequestTask: RequestTask());
        await handler.DoStateChangeActions(ImplementationTask(42), WfObjectScopes.ImplementationTask, creatingRequestTask: RequestTask());

        Assert.Multiple(() =>
        {
            Assert.That(tokens, Has.Count.EqualTo(2));
            Assert.That(tokens[1], Is.Not.EqualTo(tokens[0]));
            Assert.That(RulePositioningOperationScope.IsActive, Is.False);
        });
    }

    [Test]
    public void WorkflowActionRequestTimeout_AddsTheConfiguredPositioningTimeLimit()
    {
        WfHandler wfHandler = new();
        wfHandler.userConfig.RulePositioningTimeout = 240;
        ActionHandler handler = new(new SimulatedApiConnection(), wfHandler);

        Assert.That(handler.WorkflowActionRequestTimeout, Is.EqualTo(TimeSpan.FromSeconds(340)));
    }

    [Test]
    public void WorkflowActionRequestTimeout_UsesTheTestOverride()
    {
        ActionHandler handler = Handler(new RecordingRulePositioningWorkflowCaller(), TimeSpan.FromSeconds(5));

        Assert.That(handler.WorkflowActionRequestTimeout, Is.EqualTo(TimeSpan.FromSeconds(105)));
    }

    private static ActionHandler Handler(RecordingRulePositioningWorkflowCaller caller, TimeSpan timeLimit)
    {
        return new ActionHandler(new SimulatedApiConnection(), new WfHandler(), null, true, null, null, caller)
        {
            RulePositioningTimeout = timeLimit
        };
    }

    private static WfReqTask RequestTask()
    {
        WfReqTask requestTask = new()
        {
            Id = kRequestTaskId,
            ManagementId = 11,
            TaskType = WfTaskType.access.ToString(),
            RequestAction = RequestAction.create.ToString()
        };
        requestTask.SetDeviceList([kGatewayId]);
        return requestTask;
    }

    private static WfImplTask ImplementationTask(long id)
    {
        WfImplTask implementationTask = new()
        {
            Id = id,
            ReqTaskId = kRequestTaskId,
            DeviceId = kGatewayId,
            TaskType = WfTaskType.access.ToString(),
            ImplAction = RequestAction.create.ToString()
        };
        implementationTask.MarkCreatedStateChanged(1);
        return implementationTask;
    }
}
