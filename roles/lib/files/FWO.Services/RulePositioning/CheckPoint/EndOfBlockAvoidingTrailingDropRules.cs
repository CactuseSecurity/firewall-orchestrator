using FWO.Basics;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.RulePositioning;
using FWO.Data.RulePositioning.CheckPoint;
using FWO.Services.RulePositioning.Blocks;

namespace FWO.Services.RulePositioning.CheckPoint;

/// <summary>
/// Resolves the ending boundary of a selected scope without placing after trailing blocking rules.
/// </summary>
public sealed class EndOfBlockAvoidingTrailingDropRules : CheckPointBoundaryBlock
{
    /// <summary>Stable serialized kind for end placement before trailing blocking rules.</summary>
    public const string kKind = "check-point.end-of-avoiding-trailing-drop-rules";

    /// <inheritdoc />
    public override string Kind => kKind;

    /// <summary>Creates an ending boundary for one scope block.</summary>
    public EndOfBlockAvoidingTrailingDropRules(
        IPositioningBlock<CheckPointPositioningContext, CheckPointBlockValue> scopeBlock)
        : base(scopeBlock)
    { }

    /// <inheritdoc />
    protected override CheckPointRulePosition ResolvePopulatedScope(
        CheckPointScopeValue scope,
        ProvisioningPositioningAlgorithm algorithm)
    {
        IReadOnlyList<RulebaseGraphRule> rules = ScopeRules(scope);
        RulebaseGraphRule? firstTrailingDropRule = FirstTrailingDropRule(rules);
        return firstTrailingDropRule == null
            ? Position(scope.Layer.Uid, CheckPointPositionAnchorKind.Below, rules[^1].Uid, algorithm)
            : Position(scope.Layer.Uid, CheckPointPositionAnchorKind.Above, firstTrailingDropRule.Uid, algorithm);
    }

    /// <inheritdoc />
    protected override CheckPointRulePosition ResolveSectionScope(
        CheckPointScopeValue scope,
        ProvisioningPositioningAlgorithm algorithm)
    {
        RulebaseGraphRule? firstTrailingDropRule = FirstTrailingDropRule(ScopeRules(scope));
        return firstTrailingDropRule == null
            ? SectionPosition(scope, CheckPointPositionAnchorKind.Bottom, algorithm)
            : Position(scope.Layer.Uid, CheckPointPositionAnchorKind.Above, firstTrailingDropRule.Uid, algorithm);
    }

    /// <inheritdoc />
    protected override CheckPointRulePosition ResolveEmptyLayer(
        CheckPointScopeValue scope,
        ProvisioningPositioningAlgorithm algorithm)
    {
        return Position(scope.Layer.Uid, CheckPointPositionAnchorKind.Bottom, null, algorithm);
    }

    /// <summary>Finds the first enabled rule in the effective blocking group at the end of a scope.</summary>
    private static RulebaseGraphRule? FirstTrailingDropRule(IReadOnlyList<RulebaseGraphRule> rules)
    {
        RulebaseGraphRule? firstTrailingDropRule = null;
        for (int index = rules.Count - 1; index >= 0; index--)
        {
            RulebaseGraphRule rule = rules[index];
            if (rule.Disabled)
            {
                continue;
            }
            if (!RuleActions.IsDropAction(rule.Action))
            {
                break;
            }
            firstTrailingDropRule = rule;
        }
        return firstTrailingDropRule;
    }
}
