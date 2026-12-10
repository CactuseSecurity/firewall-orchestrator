using FWO.Data.DeviceSpecificSettings;
using FWO.Services.RulePositioning.CheckPoint;
using CheckPointGraphRecipeSelectionResult = FWO.Data.RulePositioning.PositioningResult<
    FWO.Services.RulePositioning.Blocks.PositioningRecipe<FWO.Data.RulePositioning.CheckPoint.CheckPointPositioningContext,
        FWO.Services.RulePositioning.CheckPoint.CheckPointBlockValue>,
    FWO.Compliance.RulePositioning.CheckPoint.CheckPointGraphRecipeSelectionFailureCategory>;

namespace FWO.Compliance.RulePositioning.CheckPoint;

/// <summary>Immutable request inputs used to select a graph-only Check Point recipe.</summary>
public sealed record CheckPointGraphPositioningRecipeInput(string? AppId, bool IsCommonServiceRule)
{
    /// <summary>Gets the external application ID with surrounding whitespace removed.</summary>
    public string? AppId { get; } = AppId?.Trim();
}

/// <summary>Selects complete graph-only Check Point positioning recipes.</summary>
public interface ICheckPointGraphPositioningRecipeCatalog
{
    /// <summary>Determines whether the catalog supports the exact algorithm.</summary>
    bool SupportsAlgorithm(ProvisioningPositioningAlgorithm positioningAlgorithm);

    /// <summary>Selects one complete recipe for the supplied algorithm and request inputs.</summary>
    CheckPointGraphRecipeSelectionResult SelectRecipe(
        ProvisioningPositioningAlgorithm positioningAlgorithm,
        CheckPointGraphPositioningRecipeInput input);
}

/// <summary>Stable graph-only recipe selection failure categories.</summary>
public enum CheckPointGraphRecipeSelectionFailureCategory
{
    NoMatchingRecipe,
    InvalidRecipe,
    InvalidInput
}

/// <summary>Provides Check Point recipes for the initial layer and application sections.</summary>
public sealed class CheckPointGraphPositioningRecipeCatalog : ICheckPointGraphPositioningRecipeCatalog
{
    private const string kCommonServiceSectionPrefix = "ComSvc ";

    /// <inheritdoc />
    public bool SupportsAlgorithm(ProvisioningPositioningAlgorithm positioningAlgorithm) =>
        positioningAlgorithm is ProvisioningPositioningAlgorithm.DefaultEndOfRulebase
            or ProvisioningPositioningAlgorithm.CheckPointEndOfAppSection
            or ProvisioningPositioningAlgorithm.CheckPointEndOfAppSectionDistinguishCommonServices;

    /// <inheritdoc />
    public CheckPointGraphRecipeSelectionResult SelectRecipe(
        ProvisioningPositioningAlgorithm positioningAlgorithm,
        CheckPointGraphPositioningRecipeInput input)
    {
        if (!SupportsAlgorithm(positioningAlgorithm))
        {
            return CheckPointGraphRecipeSelectionResult.Failure(CheckPointGraphRecipeSelectionFailureCategory.NoMatchingRecipe);
        }
        if (positioningAlgorithm == ProvisioningPositioningAlgorithm.DefaultEndOfRulebase)
        {
            CheckPointLayerScopeBlock initialLayer = new(CheckPointLayerSelector.InitialLayer());
            return CheckPointGraphRecipeSelectionResult.Success(new(new EndOfBlock(initialLayer)));
        }
        if (string.IsNullOrEmpty(input?.AppId))
        {
            return CheckPointGraphRecipeSelectionResult.Failure(CheckPointGraphRecipeSelectionFailureCategory.InvalidInput);
        }

        string targetSectionName = positioningAlgorithm == ProvisioningPositioningAlgorithm.CheckPointEndOfAppSectionDistinguishCommonServices
            && input.IsCommonServiceRule
            ? kCommonServiceSectionPrefix + input.AppId
            : input.AppId;
        CheckPointCrossLayerSectionScopeBlock section = new(CheckPointSectionSelector.ByNormalizedName(targetSectionName));
        return CheckPointGraphRecipeSelectionResult.Success(new(new EndOfBlockAvoidingTrailingDropRules(section)));
    }
}
