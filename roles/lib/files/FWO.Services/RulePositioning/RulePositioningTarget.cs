using FWO.Data.Workflow;

namespace FWO.Services.RulePositioning;

/// <summary>
/// Gateway and management of an implementation task that a rule position is calculated for. The database discards the
/// position when either changes (see fworch-rule-positioning.sql), so a positioning write applies only while the task
/// still has the target it was loaded with.
/// </summary>
/// <param name="GatewayId">Gateway of the task; null if it has none.</param>
/// <param name="ManagementId">Management of the task; null if it has none.</param>
public readonly record struct RulePositioningTarget(int? GatewayId, int? ManagementId)
{
    /// <summary>Gets the current target of an implementation task.</summary>
    public static RulePositioningTarget Of(WfImplTask implementationTask) =>
        new(implementationTask.DeviceId, implementationTask.ManagementId);

    /// <summary>
    /// Gets the variables of the target condition of the positioning mutations: { _eq: id }, or { _is_null: true }
    /// without an id, as _eq: null does not test for null in Hasura.
    /// </summary>
    internal object GatewayCondition => Condition(GatewayId);

    /// <inheritdoc cref="GatewayCondition"/>
    internal object ManagementCondition => Condition(ManagementId);

    /// <summary>Condition matching exactly the given id, or no id.</summary>
    private static object Condition(int? id) =>
        id.HasValue ? new { _eq = id.Value } : new { _is_null = true };
}
