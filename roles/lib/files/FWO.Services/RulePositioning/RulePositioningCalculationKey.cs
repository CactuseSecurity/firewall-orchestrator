using System.Globalization;
using FWO.Data.RulePositioning;

namespace FWO.Services.RulePositioning;

/// <summary>
/// Keys of the inputs a rule position depends on apart from the gateway, so that gateways sharing the same rulebase
/// graph get one calculation. A calculated position names layers, sections and rules only by their uids, so it holds
/// for every gateway whose policy is the same graph.
/// </summary>
public static class RulePositioningCalculationKey
{
    /// <summary>
    /// Builds the key of a calculation from the device type, the rulebase graph, the positioning settings and the
    /// global configuration. A positioning strategy that starts to read a further setting has to add it here.
    /// </summary>
    /// <param name="context">Context of the calculation.</param>
    /// <param name="graph">Rulebase graph of the gateway.</param>
    public static string Build(RulePositioningContext context, RulebaseGraphReadValue graph)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(graph);
        IEnumerable<string> replacements = context.EffectiveSettings.CheckPointLayerGuardZoneNameReplacements
            .Select(replacement => $"{replacement.Key.ToUpperInvariant()}={replacement.Value}")
            .Order(StringComparer.Ordinal);
        string deviceTypeId = context.TargetGateway.DeviceType?.Id.ToString(CultureInfo.InvariantCulture) ?? "";
        return string.Join('|',
            deviceTypeId,
            context.EffectiveSettings.PositioningAlgorithm.ToString(),
            context.EffectiveSettings.CheckPointLayerGuardSectionNameTemplate,
            string.Join(',', replacements),
            context.Configuration?.ToString() ?? "",
            graph.StructureKey);
    }
}
