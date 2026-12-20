using System.Net;
using System.Text;
using System.Text.Json;
using FWO.Data;
using FWO.Data.Middleware;
using FWO.Data.RulePositioning;
using FWO.Data.Workflow;
using FWO.Services.RulePositioning;
using FWO.Services.Workflow;
using FWO.Test.Mocks;
using NUnit.Framework;

namespace FWO.Test;

[TestFixture]
public class ActionHandlerRulePositioningTest
{
    private const int kRequestTaskId = 31;
    private const int kGatewayId = 21;
    private static readonly string[] kResetThenCalculate = ["reset 41", "calculate 41"];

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

    [Test]
    public async Task RecalculateRulePositionAfterTargetChange_InMiddlewareRemovesThePositionAndCalculates()
    {
        RecordingRulePositioningWorkflowCaller caller = new();
        WfHandler wfHandler = new() { TicketList = [new WfTicket { Id = 7, Tasks = { RequestTask() } }] };
        ActionHandler handler = new(new SimulatedApiConnection(), wfHandler, null, true, null, null, caller);

        await handler.RecalculateRulePositionAfterTargetChange(ImplementationTask(41), 7);

        Assert.Multiple(() =>
        {
            Assert.That(caller.Events, Is.EqualTo(kResetThenCalculate));
            Assert.That(caller.LastRequestTask!.Id, Is.EqualTo(kRequestTaskId));
        });
    }

    [Test]
    public async Task RecalculateRulePositionAfterTargetChange_OutsideMiddlewareSendsARecalculationRequest()
    {
        using TestMiddlewareClient middlewareClient = new();
        RecordingWorkflowActionsHandler middlewareHandler = new(true);
        middlewareClient.UseHandler(middlewareHandler);
        SimulatedApiConnection apiConnection = new();
        WfHandler wfHandler = new((_, _, _, _) => { }, new SimulatedUserConfig(), new System.Security.Claims.ClaimsPrincipal(),
            apiConnection, middlewareClient, WorkflowPhases.planning);
        RecordingRulePositioningWorkflowCaller caller = new();
        ActionHandler handler = new(apiConnection, wfHandler, null, false, null, null, caller);
        WfImplTask implementationTask = ImplementationTask(41);
        implementationTask.StateId = 4;
        implementationTask.RulePositioningStatus = RulePositioningTaskStatus.kStored;

        await handler.RecalculateRulePositionAfterTargetChange(implementationTask, 7);

        WorkflowActionParameters sent = middlewareHandler.LastParameters!;
        Assert.Multiple(() =>
        {
            Assert.That(middlewareHandler.LastPath, Does.EndWith("/Workflow/Actions"));
            Assert.That(sent.RulePositionRecalculationOnly, Is.True);
            Assert.That(sent.EmailBundleFlushOnly, Is.False);
            Assert.That(sent.ActionId, Is.Zero);
            Assert.That(sent.Scope, Is.EqualTo(WfObjectScopes.ImplementationTask.ToString()));
            Assert.That(sent.ObjectId, Is.EqualTo(41));
            Assert.That(sent.TicketId, Is.EqualTo(7));
            Assert.That(sent.OldStateId, Is.EqualTo(4));
            Assert.That(sent.NewStateId, Is.EqualTo(4));
            Assert.That(sent.Phase, Is.EqualTo(WorkflowPhases.planning.ToString()));
            Assert.That(caller.Resets, Is.Empty);
            Assert.That(caller.CalculationCount, Is.Zero);
            Assert.That(implementationTask.HasRulePositioning(), Is.False, "the position of the previous gateway is not shown any more");
        });
    }

    [Test]
    public void RecalculateRulePositionAfterTargetChange_ThrowsWhenTheMiddlewareRefuses()
    {
        using TestMiddlewareClient middlewareClient = new();
        middlewareClient.UseHandler(new RecordingWorkflowActionsHandler(false));
        SimulatedApiConnection apiConnection = new();
        WfHandler wfHandler = new((_, _, _, _) => { }, new SimulatedUserConfig(), new System.Security.Claims.ClaimsPrincipal(),
            apiConnection, middlewareClient, WorkflowPhases.planning);
        ActionHandler handler = new(apiConnection, wfHandler);
        WfImplTask implementationTask = ImplementationTask(41);
        implementationTask.RulePositioningStatus = RulePositioningTaskStatus.kStored;

        InvalidOperationException? exception = Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await handler.RecalculateRulePositionAfterTargetChange(implementationTask, 7));

        Assert.Multiple(() =>
        {
            Assert.That(exception!.Message, Does.StartWith("Middleware rule position recalculation failed."));
            Assert.That(implementationTask.RulePositioningStatus, Is.EqualTo(RulePositioningTaskStatus.kStored));
        });
    }

    [Test]
    public void RecalculateRulePositionAfterTargetChange_WithoutMiddlewareDoesNothing()
    {
        ActionHandler handler = new(new SimulatedApiConnection(), new WfHandler());

        Assert.DoesNotThrowAsync(async () => await handler.RecalculateRulePositionAfterTargetChange(ImplementationTask(41), 7));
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

    /// <summary>Answers workflow action requests of the middleware client and records the last one.</summary>
    private sealed class RecordingWorkflowActionsHandler(bool success) : HttpMessageHandler
    {
        private static readonly JsonSerializerOptions kJsonOptions = new() { PropertyNameCaseInsensitive = true };

        public string? LastPath { get; private set; }
        public WorkflowActionParameters? LastParameters { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastPath = request.RequestUri?.AbsolutePath;
            string body = request.Content != null ? await request.Content.ReadAsStringAsync(cancellationToken) : "{}";
            LastParameters = JsonSerializer.Deserialize<WorkflowActionParameters>(body, kJsonOptions);
            string answer = $"{{\"success\":{(success ? "true" : "false")},\"messages\":[],\"errorMessage\":\"\"}}";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(answer, Encoding.UTF8, "application/json")
            };
        }
    }
}
