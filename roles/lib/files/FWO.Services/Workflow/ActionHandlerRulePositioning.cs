using FWO.Data.Middleware;
using FWO.Data.Workflow;

namespace FWO.Services.Workflow;

/// <summary>
/// Triggers of the rule positioning of implementation tasks: inside the middleware server they start the positioning,
/// elsewhere they delegate it to the middleware, as every workflow action.
/// </summary>
public partial class ActionHandler
{
    /// <summary>Starts the rule positioning of implementation tasks inside the middleware server.</summary>
    public RulePositioningActivation RulePositioning { get; }

    /// <summary>Replaces the configured time limit of the rule positioning of one operation, for tests.</summary>
    internal TimeSpan? RulePositioningTimeout
    {
        get => RulePositioning.TimeLimitOverride;
        set => RulePositioning.TimeLimitOverride = value;
    }

    /// <summary>Usual answer time of a workflow action request without rule positioning.</summary>
    private static readonly TimeSpan kWorkflowActionBaseTimeout = TimeSpan.FromSeconds(100);

    /// <summary>
    /// Time to wait for the middleware to execute a delegated action: the usual answer time plus the time limit of the
    /// rule positioning, which the middleware spends in the same request when the action positions implementation tasks.
    /// </summary>
    internal TimeSpan WorkflowActionRequestTimeout => kWorkflowActionBaseTimeout + RulePositioning.TimeLimit;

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
        await RulePositioning.Activate(implementationTask, creatingRequestTask);
    }

    /// <summary>
    /// Calculates the rule position of an implementation task anew after its gateway or management was changed, the
    /// same way as after its creation: inside the middleware server directly, elsewhere by a request to the middleware,
    /// which loads the stored task with its ticket.
    /// </summary>
    /// <param name="implementationTask">Implementation task as stored with its new gateway.</param>
    /// <param name="ticketId">Ticket of the implementation task.</param>
    /// <exception cref="InvalidOperationException">The middleware did not execute the request.</exception>
    public async Task RecalculateRulePositionAfterTargetChange(WfImplTask implementationTask, long ticketId)
    {
        if (useInMwServer)
        {
            await RulePositioning.Recalculate(implementationTask);
            return;
        }
        if (wfHandler.MiddlewareClient == null)
        {
            return;
        }

        WorkflowActionParameters parameters = new()
        {
            Scope = WfObjectScopes.ImplementationTask.ToString(),
            ObjectId = implementationTask.Id,
            TicketId = ticketId,
            OldStateId = implementationTask.StateId,
            NewStateId = implementationTask.StateId,
            Phase = wfHandler.Phase.ToString(),
            ExecutionMode = wfHandler.userConfig.ExecutionMode,
            RulePositionRecalculationOnly = true
        };
        await SendRequestOnlyToMiddleware(parameters, WorkflowActionRequestTimeout, "Middleware rule position recalculation failed.");
        // the middleware removed the position of the previous gateway; the new one is shown once the ticket is reloaded
        implementationTask.ClearRulePositioning();
    }
}
