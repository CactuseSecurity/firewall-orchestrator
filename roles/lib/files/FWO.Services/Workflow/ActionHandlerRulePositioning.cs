using FWO.Data.Workflow;
using FWO.Logging;
using FWO.Services.RulePositioning;

namespace FWO.Services.Workflow;

/// <summary>Rule-positioning activation owned by the workflow action handler.</summary>
public partial class ActionHandler
{
    private readonly IRulePositioningWorkflowCaller? rulePositioningWorkflowCaller;

    /// <summary>Replaces the configured time limit of the rule positioning of one operation, for tests.</summary>
    internal TimeSpan? RulePositioningTimeout { get; set; }

    /// <summary>
    /// Time the rule positioning of one workflow operation may take in total, whatever number of implementation tasks
    /// it creates. Positions not calculated in time are calculated later by the middleware.
    /// </summary>
    private TimeSpan RulePositioningTimeLimit => RulePositioningTimeout ?? wfHandler.userConfig.GetRulePositioningTimeLimit();

    /// <summary>Usual answer time of a workflow action request without rule positioning.</summary>
    private static readonly TimeSpan kWorkflowActionBaseTimeout = TimeSpan.FromSeconds(100);

    /// <summary>
    /// Time to wait for the middleware to execute a delegated action: the usual answer time plus the time limit of the
    /// rule positioning, which the middleware spends in the same request when the action creates implementation tasks.
    /// </summary>
    internal TimeSpan WorkflowActionRequestTimeout => kWorkflowActionBaseTimeout + RulePositioningTimeLimit;

    /// <summary>Attempts positioning for one durable implementation-task creation event.</summary>
    private async Task ActivateRulePositioningForCreation(
        WfStatefulObject statefulObject,
        WfObjectScopes scope,
        WfReqTask? creatingRequestTask)
    {
        if (!useInMwServer
            || scope != WfObjectScopes.ImplementationTask
            || statefulObject is not WfImplTask implementationTask
            || !implementationTask.StateChangedByCreation())
        {
            return;
        }

        try
        {
            if (rulePositioningWorkflowCaller == null)
            {
                LogRulePositioningActivationFailure(implementationTask.Id);
                return;
            }

            WfReqTask? requestTask = creatingRequestTask ?? wfHandler.ResolveRulePositioningRequestTask(implementationTask);
            if (requestTask == null || requestTask.Id != implementationTask.ReqTaskId)
            {
                LogRulePositioningActivationFailure(implementationTask.Id);
                return;
            }

            if (rulePositioningWorkflowCaller.IsApplicable(requestTask, implementationTask))
            {
                // one time limit for all implementation tasks of the operation; the caller records a timeout for retry
                using IDisposable operationScope = RulePositioningOperationScope.Begin();
                await rulePositioningWorkflowCaller.CalculateAndPersistAsync(
                    requestTask,
                    implementationTask,
                    RulePositioningOperationScope.GetDeadline(RulePositioningTimeLimit));
            }
        }
        catch (Exception)
        {
            LogRulePositioningActivationFailure(implementationTask.Id);
        }
    }

    /// <summary>Logs a fixed, payload-free positioning activation failure.</summary>
    private static void LogRulePositioningActivationFailure(long implementationTaskId)
    {
        Log.WriteWarning("Rule positioning activation", $"Activation failed for implementation task {implementationTaskId}.");
    }
}
