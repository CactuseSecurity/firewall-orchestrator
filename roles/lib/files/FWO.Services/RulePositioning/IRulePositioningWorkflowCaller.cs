using FWO.Data.RulePositioning;
using FWO.Data.Workflow;

namespace FWO.Services.RulePositioning;

/// <summary>Calculates and persists one implementation task's semantic rule position.</summary>
public interface IRulePositioningWorkflowCaller
{
    /// <summary>Checks task shape and identity before loading any external context.</summary>
    bool IsApplicable(WfReqTask? requestTask, WfImplTask? implementationTask);

    /// <summary>
    /// Runs one best-effort calculation and persistence attempt and records its status on the implementation task.
    /// A calculation that the token stops is recorded as timed out, so that it is retried, and is not thrown.
    /// </summary>
    Task<RulePositioningWorkflowOutcome> CalculateAndPersistAsync(
        WfReqTask requestTask,
        WfImplTask implementationTask,
        CancellationToken cancellationToken);

    /// <summary>
    /// Records that the position of an implementation task is not calculated, as the task cannot be positioned any more,
    /// so that it is not retried. Nothing is recorded if the gateway or management of the task is not the given one
    /// any more: the task then waits for the calculation for its new target.
    /// </summary>
    /// <param name="implementationTaskId">Implementation task to give up.</param>
    /// <param name="target">Gateway and management of the task when it was given up.</param>
    /// <returns>True if the status was written.</returns>
    Task<bool> RecordNotRetriedAsync(long implementationTaskId, RulePositioningTarget target);
}

/// <summary>Stable outcomes of a rule-positioning workflow call.</summary>
public enum RulePositioningWorkflowStatus
{
    NotApplicable,
    Stored,
    ClearedAfterFailure,
    PersistenceFailed,
    TimedOut,
    /// <summary>The gateway or management of the task was changed during the calculation; its result was not stored.</summary>
    TargetChanged
}

/// <summary>Safe typed result of one rule-positioning workflow call.</summary>
public sealed record RulePositioningWorkflowOutcome(
    RulePositioningWorkflowStatus Status,
    RulePositioningFailureCategory? FailureCategory = null);
