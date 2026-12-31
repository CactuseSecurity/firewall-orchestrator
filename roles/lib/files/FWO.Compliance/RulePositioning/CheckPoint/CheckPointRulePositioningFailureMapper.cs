using FWO.Data.RulePositioning;
using FWO.Services.RulePositioning.Blocks;
using FWO.Services.RulePositioning.CheckPoint;

namespace FWO.Compliance.RulePositioning.CheckPoint;

/// <summary>Maps typed Check Point positioning causes to public failures.</summary>
internal static class CheckPointRulePositioningFailureMapper
{
    /// <summary>Maps a recipe-execution result to its public failure contract.</summary>
    internal static RulePositioningFailure MapExecutionFailure(
        string stage,
        PositioningBlockResult<CheckPointBlockValue> result)
    {
        if (result is not PositioningBlockFailure<CheckPointBlockValue> failure)
        {
            return new RulePositioningFailure(RulePositioningFailureCategory.CalculationFailed);
        }
        RulePositioningFailureCategory category = failure.Category == PositioningBlockFailureCategory.InvalidRecipe
            ? RulePositioningFailureCategory.ConfigurationInvalid
            : RulePositioningFailureCategory.CalculationFailed;
        return KnownFailure(
            stage,
            category,
            failure.Category,
            failure.Diagnostic,
            failure.OriginatingBlockKind,
            failure.Detail);
    }

    /// <summary>Creates a failure from one typed lower-level cause, with an optional detail for the technical log.</summary>
    internal static RulePositioningFailure KnownFailure(
        string stage,
        RulePositioningFailureCategory category,
        Enum specificCategory,
        string diagnostic,
        string? originatingBlockKind = null,
        string? detail = null)
    {
        string block = originatingBlockKind == null ? "" : $" / {originatingBlockKind}";
        string detailText = detail == null ? "" : $" {detail}";
        return new RulePositioningFailure(
            category,
            $"{stage}{block} / {specificCategory}: {diagnostic}{detailText}");
    }
}

/// <summary>Identifies failures originating inside a Check Point positioning strategy.</summary>
internal enum CheckPointStrategyFailureCategory
{
    UnexpectedPositionResult
}
