using FWO.Ai.Harness.Agent;
using Microsoft.Extensions.AI;
using NUnit.Framework;

namespace FWO.Ai.Tests;

/// <summary>
/// Tests the tools of a run the user can stop: a call that has not started does not run, a call going on keeps the
/// result it finishes within the grace period and is cancelled after it, the calls of a step wait for a free slot, the
/// agent loop ends after the step of a stop, and the approval requirement is kept.
/// </summary>
[TestFixture]
[Parallelizable]
internal class HarnessStoppableToolTest
{
    private const string kToolName = "wait_for_release";
    private const string kResult = "released";
    private const string kFailure = "tool failed";
    private const string kCallId = "call-wait";
    private const string kQuestion = "Please wait.";
    private const string kAnswer = "Done.";
    private const int kLongGraceSeconds = 60;
    private const int kSingleSlot = 1;
    private const int kTwoSlots = 2;

    private static readonly TimeSpan kLongGrace = TimeSpan.FromSeconds(kLongGraceSeconds);
    private static readonly List<ChatMessage> kQuestionMessages = [new(ChatRole.User, kQuestion)];

    /// <summary>
    /// Verifies that a call of a run that was not stopped returns the result of the tool.
    /// </summary>
    [Test]
    public async Task Invoke_WithoutStop_ReturnsResultOfTool()
    {
        WaitingTool waitingTool = new();
        waitingTool.Release();
        using RunStop runStop = new(kLongGrace);
        using SemaphoreSlim slots = new(kTwoSlots);
        AIFunction tool = Wrap(waitingTool.Function, runStop, slots);

        object? result = await tool.InvokeAsync();

        Assert.That(result?.ToString(), Is.EqualTo(kResult));
    }

    /// <summary>
    /// Verifies that a call starting after the stop does not run and tells the model so.
    /// </summary>
    [Test]
    public async Task Invoke_AfterStop_DoesNotRunTheTool()
    {
        WaitingTool waitingTool = new();
        using RunStop runStop = new(kLongGrace);
        using SemaphoreSlim slots = new(kTwoSlots);
        AIFunction tool = Wrap(waitingTool.Function, runStop, slots);
        runStop.RequestStop();

        object? result = await tool.InvokeAsync();

        Assert.That(result, Is.EqualTo(StoppableTool.kNotRunResult));
        Assert.That(waitingTool.Started.IsCompleted, Is.False);
        Assert.That(slots.CurrentCount, Is.EqualTo(kTwoSlots));
    }

    /// <summary>
    /// Verifies that a call going on at the stop keeps the result it finishes within the grace period.
    /// </summary>
    [Test]
    public async Task Invoke_StoppedWhileRunning_KeepsResultFinishedWithinGracePeriod()
    {
        WaitingTool waitingTool = new();
        using RunStop runStop = new(kLongGrace);
        using SemaphoreSlim slots = new(kTwoSlots);
        AIFunction tool = Wrap(waitingTool.Function, runStop, slots);

        Task<object?> call = tool.InvokeAsync().AsTask();
        await waitingTool.Started;
        runStop.RequestStop();
        waitingTool.Release();

        Assert.That((await call)?.ToString(), Is.EqualTo(kResult));
        Assert.That(waitingTool.Cancelled, Is.False);
    }

    /// <summary>
    /// Verifies that a call still going on after the grace period is cancelled and tells the model that it may have
    /// partially run.
    /// </summary>
    [Test]
    public async Task Invoke_StillRunningAfterGracePeriod_IsCancelled()
    {
        WaitingTool waitingTool = new();
        using RunStop runStop = new(TimeSpan.Zero);
        using SemaphoreSlim slots = new(kTwoSlots);
        AIFunction tool = Wrap(waitingTool.Function, runStop, slots);

        Task<object?> call = tool.InvokeAsync().AsTask();
        await waitingTool.Started;
        runStop.RequestStop();

        Assert.That(await call, Is.EqualTo(StoppableTool.kStoppedResult));
        Assert.That(waitingTool.Cancelled, Is.True);
        Assert.That(slots.CurrentCount, Is.EqualTo(kTwoSlots));
    }

    /// <summary>
    /// Verifies that a call waits while all slots are taken, and does not run if the run is stopped in the meantime.
    /// </summary>
    [Test]
    public async Task Invoke_WhileAllSlotsAreTaken_WaitsAndDoesNotRunAfterStop()
    {
        WaitingTool firstTool = new();
        WaitingTool secondTool = new();
        using RunStop runStop = new(kLongGrace);
        using SemaphoreSlim slots = new(kSingleSlot);

        Task<object?> firstCall = Wrap(firstTool.Function, runStop, slots).InvokeAsync().AsTask();
        await firstTool.Started;
        Task<object?> secondCall = Wrap(secondTool.Function, runStop, slots).InvokeAsync().AsTask();
        runStop.RequestStop();
        firstTool.Release();

        Assert.That(await secondCall, Is.EqualTo(StoppableTool.kNotRunResult));
        Assert.That((await firstCall)?.ToString(), Is.EqualTo(kResult));
        Assert.That(secondTool.Started.IsCompleted, Is.False);
    }

    /// <summary>
    /// Verifies that the end of the request cancels a call as it did before, without a result of a stop.
    /// </summary>
    [Test]
    public async Task Invoke_RequestEnded_IsCancelled()
    {
        WaitingTool waitingTool = new();
        using CancellationTokenSource request = new();
        using RunStop runStop = new(kLongGrace, request.Token);
        using SemaphoreSlim slots = new(kTwoSlots);
        AIFunction tool = Wrap(waitingTool.Function, runStop, slots);

        Task<object?> call = tool.InvokeAsync(cancellationToken: request.Token).AsTask();
        await waitingTool.Started;
        await request.CancelAsync();

        await Assert.CatchAsync<OperationCanceledException>(async () => await call);
    }

    /// <summary>
    /// Verifies that a tool failing after the stop passes its failure on.
    /// </summary>
    [Test]
    public async Task Invoke_ToolFailingAfterStop_PassesTheFailureOn()
    {
        using RunStop runStop = new(kLongGrace);
        using SemaphoreSlim slots = new(kTwoSlots);
        AIFunction failingTool = AIFunctionFactory.Create(() =>
        {
            runStop.RequestStop();
            throw new InvalidOperationException(kFailure);
        }, kToolName);

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await Wrap(failingTool, runStop, slots).InvokeAsync());
    }

    /// <summary>
    /// Verifies that the agent loop ends after the step in which the run was stopped, with the result of the call, and
    /// does not ask the model again.
    /// </summary>
    [Test]
    public async Task AgentLoop_StoppedDuringToolCall_EndsAfterTheStep()
    {
        WaitingTool waitingTool = new();
        using RunStop runStop = new(kLongGrace);
        using SemaphoreSlim slots = new(kTwoSlots);
        ScriptedChatClient providerClient = new ScriptedChatClient().RespondWithFunctionCall(kCallId, kToolName).RespondWithText(kAnswer);
        using IChatClient agentLoop = providerClient.AsBuilder().UseFunctionInvocation().Build();
        ChatOptions options = new() { Tools = [Wrap(waitingTool.Function, runStop, slots)] };

        Task<ChatResponse> response = agentLoop.GetStreamingResponseAsync(kQuestionMessages, options).ToChatResponseAsync();
        await waitingTool.Started;
        runStop.RequestStop();
        waitingTool.Release();
        ChatResponse finishedResponse = await response;

        Assert.That(providerClient.ReceivedMessages, Has.Count.EqualTo(1));
        Assert.That(finishedResponse.Messages[^1].Role, Is.EqualTo(ChatRole.Tool));
        Assert.That(finishedResponse.Messages[^1].Contents.OfType<FunctionResultContent>().Single().Result?.ToString(), Is.EqualTo(kResult));
    }

    /// <summary>
    /// Verifies that wrapping keeps whether a function requires approval, and takes over tools that are not functions.
    /// </summary>
    [Test]
    public void WrapAll_KeepsApprovalRequirementAndOtherTools()
    {
        using RunStop runStop = new(kLongGrace);
        using SemaphoreSlim slots = new(kTwoSlots);
        WaitingTool waitingTool = new();
        AITool otherTool = new HostedWebSearchTool();
        List<AITool> tools = [new ApprovalRequiredAIFunction(waitingTool.Function), waitingTool.Function, otherTool];

        List<AITool> wrappedTools = StoppableTool.WrapAll(tools, runStop, slots);

        Assert.That(wrappedTools[0], Is.InstanceOf<StoppableTool>());
        Assert.That(wrappedTools[0].GetService<ApprovalRequiredAIFunction>(), Is.Not.Null);
        Assert.That(wrappedTools[1].GetService<ApprovalRequiredAIFunction>(), Is.Null);
        Assert.That(wrappedTools[1].Name, Is.EqualTo(kToolName));
        Assert.That(wrappedTools[2], Is.SameAs(otherTool));
        Assert.Throws<ArgumentNullException>(() => StoppableTool.WrapAll(null!, runStop, slots));
        Assert.Throws<ArgumentNullException>(() => StoppableTool.WrapAll(tools, null!, slots));
        Assert.Throws<ArgumentNullException>(() => StoppableTool.WrapAll(tools, runStop, null!));
    }

    /// <summary>
    /// Wraps a single function.
    /// </summary>
    private static AIFunction Wrap(AIFunction function, RunStop runStop, SemaphoreSlim slots)
    {
        List<AITool> tools = [function];
        return (AIFunction)StoppableTool.WrapAll(tools, runStop, slots).Single();
    }

    /// <summary>
    /// A tool that waits until it is released or cancelled, and records whether it started and was cancelled.
    /// </summary>
    private sealed class WaitingTool
    {
        private readonly TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int cancelled;

        /// <summary>
        /// Creates the tool.
        /// </summary>
        internal WaitingTool()
        {
            Function = AIFunctionFactory.Create(WaitAsync, kToolName);
        }

        /// <summary>The function of the tool.</summary>
        internal AIFunction Function { get; }

        /// <summary>Completes once the tool runs.</summary>
        internal Task Started => started.Task;

        /// <summary>Whether the call of the tool was cancelled.</summary>
        internal bool Cancelled => Volatile.Read(ref cancelled) != 0;

        /// <summary>
        /// Lets the tool return its result.
        /// </summary>
        internal void Release()
        {
            released.TrySetResult();
        }

        /// <summary>
        /// Waits for the release or the cancellation of the call.
        /// </summary>
        private async Task<string> WaitAsync(CancellationToken cancellationToken)
        {
            started.TrySetResult();
            try
            {
                await released.Task.WaitAsync(cancellationToken);
                return kResult;
            }
            catch (OperationCanceledException)
            {
                Volatile.Write(ref cancelled, 1);
                throw;
            }
        }
    }
}
