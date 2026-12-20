using FWO.Data.Workflow;
using FWO.Logging;
using FWO.Services.RulePositioning;

namespace FWO.Services.Workflow;

/// <summary>
/// Starts the rule positioning of an implementation task inside the middleware server: after the task was created, and
/// after its gateway or management was changed. Both calculate the same way, within the time limit of the workflow
/// operation; a position not calculated in time is calculated later by the middleware.
/// </summary>
public sealed class RulePositioningActivation
{
    private const string kLogTitle = "Rule positioning activation";

    private readonly WfHandler wfHandler;
    private readonly IRulePositioningWorkflowCaller? positioningCaller;

    /// <summary>Replaces the configured time limit of the rule positioning of one operation, for tests.</summary>
    internal TimeSpan? TimeLimitOverride { get; set; }

    /// <summary>
    /// Time the rule positioning of one workflow operation may take in total, whatever number of implementation tasks
    /// it positions.
    /// </summary>
    public TimeSpan TimeLimit => TimeLimitOverride ?? wfHandler.userConfig.GetRulePositioningTimeLimit();

    /// <summary>Creates the activation of a workflow handler.</summary>
    /// <param name="wfHandler">Workflow handler holding the loaded ticket of the implementation tasks.</param>
    /// <param name="positioningCaller">Calculates and stores one position; null outside the middleware server.</param>
    public RulePositioningActivation(WfHandler wfHandler, IRulePositioningWorkflowCaller? positioningCaller)
    {
        this.wfHandler = wfHandler;
        this.positioningCaller = positioningCaller;
    }

    /// <summary>
    /// Calculates and stores the position of an implementation task, if it needs one. Failures are logged, not thrown,
    /// as the position is calculated besides the workflow operation.
    /// </summary>
    /// <param name="implementationTask">Implementation task to position.</param>
    /// <param name="knownRequestTask">
    /// Request-task context the caller already holds, e.g. the merged bundle task that created the implementation task;
    /// resolved from the loaded ticket if null.
    /// </param>
    public async Task Activate(WfImplTask implementationTask, WfReqTask? knownRequestTask = null)
    {
        try
        {
            if (positioningCaller == null)
            {
                LogActivationFailure(implementationTask.Id);
                return;
            }

            WfReqTask? requestTask = knownRequestTask ?? wfHandler.ResolveRulePositioningRequestTask(implementationTask);
            if (requestTask == null || requestTask.Id != implementationTask.ReqTaskId)
            {
                LogActivationFailure(implementationTask.Id);
                return;
            }

            if (positioningCaller.IsApplicable(requestTask, implementationTask))
            {
                // one time limit for all implementation tasks of the operation; the caller records a timeout for retry
                using IDisposable operationScope = RulePositioningOperationScope.Begin();
                await positioningCaller.CalculateAndPersistAsync(
                    requestTask,
                    implementationTask,
                    RulePositioningOperationScope.GetDeadline(TimeLimit));
            }
        }
        catch (Exception)
        {
            LogActivationFailure(implementationTask.Id);
        }
    }

    /// <summary>
    /// Calculates the position of an implementation task anew after its gateway or management was changed. The stored
    /// position belongs to the previous gateway, so it is removed first, as are the status and the attempts of its
    /// calculation: the task is then positioned like a newly created one, and keeps no position if it needs none any
    /// more.
    /// </summary>
    /// <param name="implementationTask">Implementation task as stored with its new gateway.</param>
    public async Task Recalculate(WfImplTask implementationTask)
    {
        if (positioningCaller == null)
        {
            LogActivationFailure(implementationTask.Id);
            return;
        }

        if (await positioningCaller.ResetAsync(implementationTask.Id))
        {
            implementationTask.RulePosition = null;
            implementationTask.RulePositioningStatus = null;
            implementationTask.RulePositioningFailure = null;
            implementationTask.RulePositioningAttempts = 0;
            implementationTask.RulePositioningTime = null;
        }
        else
        {
            Log.WriteWarning(kLogTitle, $"The previous rule position of implementation task {implementationTask.Id} could not be removed.");
        }
        await Activate(implementationTask);
    }

    /// <summary>Logs a fixed, payload-free positioning activation failure.</summary>
    private static void LogActivationFailure(long implementationTaskId)
    {
        Log.WriteWarning(kLogTitle, $"Activation failed for implementation task {implementationTaskId}.");
    }
}
