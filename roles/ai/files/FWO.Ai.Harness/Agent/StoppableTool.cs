using Microsoft.Extensions.AI;

namespace FWO.Ai.Harness.Agent;

/// <summary>
/// Tool of one run that the user can stop (see <see cref="RunStop"/>), and that runs together with the other tool calls
/// the model asked for in the same step, at most a given number at a time. After a stop:
/// <list type="bullet">
/// <item>a call that has not started does not run; its result tells the model so (<see cref="kNotRunResult"/>),</item>
/// <item>a call going on gets the grace period of the stop to finish and keep its real result; one still going on after
/// it is cancelled (an MCP tool through notifications/cancelled), and its result tells the model that it may have
/// partially run (<see cref="kStoppedResult"/>), as its outcome is unknown,</item>
/// <item>the agent loop ends after the calls of the step instead of asking the model again.</item>
/// </list>
/// A tool that changes data should therefore pass its cancellation token on and stop only before it writes.
/// </summary>
internal sealed class StoppableTool : DelegatingAIFunction
{
    /// <summary>Result of a tool call that did not run as the user stopped the answer before it started.</summary>
    internal const string kNotRunResult = "Not run: the user stopped the answer before this tool call started.";

    /// <summary>Result of a tool call that was cancelled as the user stopped the answer while it was running.</summary>
    internal const string kStoppedResult = "Stopped: the user stopped the answer while this tool call was running, so it was cancelled. "
        + "It may have partially run.";

    private readonly RunStop runStop;
    private readonly SemaphoreSlim callSlots;

    /// <summary>
    /// Wraps a tool for one run.
    /// </summary>
    /// <param name="tool">Tool of the run, e.g. an MCP tool, possibly requiring approval</param>
    /// <param name="runStop">Stop of the run</param>
    /// <param name="callSlots">Slots of the tool calls running at the same time, shared by the tools of the run</param>
    private StoppableTool(AIFunction tool, RunStop runStop, SemaphoreSlim callSlots) : base(tool)
    {
        this.runStop = runStop;
        this.callSlots = callSlots;
    }

    /// <summary>
    /// Returns a new list of the tools of a run in which every function can be stopped. Tools that are not functions
    /// are taken over as they are. Whether a function requires approval is kept, as it is read through the wrapper.
    /// </summary>
    /// <param name="tools">Tools of the run</param>
    /// <param name="runStop">Stop of the run</param>
    /// <param name="callSlots">Slots of the tool calls running at the same time, shared by the tools of the run</param>
    internal static List<AITool> WrapAll(IEnumerable<AITool> tools, RunStop runStop, SemaphoreSlim callSlots)
    {
        ArgumentNullException.ThrowIfNull(tools);
        ArgumentNullException.ThrowIfNull(runStop);
        ArgumentNullException.ThrowIfNull(callSlots);
        return tools.Select(tool => tool is AIFunction function ? new StoppableTool(function, runStop, callSlots) : tool).ToList();
    }

    /// <summary>
    /// Runs the call once a slot is free, unless the run was stopped before.
    /// </summary>
    /// <returns>The result of the tool, or the result telling the model that the call did not run or was stopped.</returns>
    protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
    {
        if (!await TryEnterSlotAsync(cancellationToken))
        {
            EndAgentLoopAfterThisStep();
            return kNotRunResult;
        }
        try
        {
            return await InvokeUntilCancelledAsync(arguments, cancellationToken);
        }
        finally
        {
            callSlots.Release();
        }
    }

    /// <summary>
    /// Waits for a free slot.
    /// </summary>
    /// <returns>Whether the call got a slot; false if the run was stopped before.</returns>
    /// <exception cref="OperationCanceledException">The request of the run ended.</exception>
    private async Task<bool> TryEnterSlotAsync(CancellationToken cancellationToken)
    {
        using CancellationTokenSource waitCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, runStop.StopToken);
        try
        {
            await callSlots.WaitAsync(waitCancellation.Token);
        }
        catch (OperationCanceledException) when (runStop.IsStopRequested && !cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        if (runStop.IsStopRequested)
        {
            callSlots.Release();
            return false;
        }
        return true;
    }

    /// <summary>
    /// Runs the call until it ends or the grace period after a stop is over.
    /// </summary>
    /// <exception cref="Exception">The tool failed; the agent loop passes the failure to the model without details.</exception>
    private async Task<object?> InvokeUntilCancelledAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
    {
        using CancellationTokenSource callCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, runStop.ToolToken);
        try
        {
            object? result = await base.InvokeCoreAsync(arguments, callCancellation.Token);
            EndAgentLoopIfStopped();
            return result;
        }
        catch (Exception) when (IsCancelledByStop(cancellationToken))
        {
            EndAgentLoopAfterThisStep();
            return kStoppedResult;
        }
        catch (Exception) when (runStop.IsStopRequested)
        {
            EndAgentLoopAfterThisStep();
            throw;
        }
    }

    /// <summary>
    /// Tells whether the call was cancelled by the end of the grace period after a stop, not by the end of the request.
    /// </summary>
    private bool IsCancelledByStop(CancellationToken cancellationToken)
    {
        return runStop.IsStopRequested && runStop.ToolToken.IsCancellationRequested && !cancellationToken.IsCancellationRequested;
    }

    /// <summary>
    /// Ends the agent loop after the calls of this step if the run was stopped.
    /// </summary>
    private void EndAgentLoopIfStopped()
    {
        if (runStop.IsStopRequested)
        {
            EndAgentLoopAfterThisStep();
        }
    }

    /// <summary>
    /// Ends the agent loop after the calls of this step: the model is not asked again, so that the run ends with the
    /// results of the calls.
    /// </summary>
    private static void EndAgentLoopAfterThisStep()
    {
        FunctionInvocationContext? invocationContext = FunctionInvokingChatClient.CurrentContext;
        if (invocationContext != null)
        {
            invocationContext.Terminate = true;
        }
    }
}
