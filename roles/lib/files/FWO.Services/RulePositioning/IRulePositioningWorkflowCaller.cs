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
    /// so that it is not retried.
    /// </summary>
    /// <returns>True if the status was written.</returns>
    Task<bool> RecordNotRetriedAsync(long implementationTaskId);

    /// <summary>
    /// Removes the position of an implementation task with its status, failure and attempts, as for a newly created task,
    /// because its gateway was changed and the stored position belongs to the previous one.
    /// </summary>
    /// <returns>True if the position was removed.</returns>
    Task<bool> ResetAsync(long implementationTaskId);
}

/// <summary>Stable outcomes of a rule-positioning workflow call.</summary>
public enum RulePositioningWorkflowStatus
{
    NotApplicable,
    Stored,
    ClearedAfterFailure,
    PersistenceFailed,
    TimedOut
}

/// <summary>Safe typed result of one rule-positioning workflow call.</summary>
public sealed record RulePositioningWorkflowOutcome(
    RulePositioningWorkflowStatus Status,
    RulePositioningFailureCategory? FailureCategory = null);
