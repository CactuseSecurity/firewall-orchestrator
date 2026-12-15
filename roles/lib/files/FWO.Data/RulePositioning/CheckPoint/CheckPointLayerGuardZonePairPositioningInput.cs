using System.Collections.ObjectModel;

namespace FWO.Data.RulePositioning.CheckPoint;

/// <summary>Immutable Check Point layer-guard zone-pair calculation inputs.</summary>
public sealed record CheckPointLayerGuardZonePairPositioningInput
{
    /// <summary>Gets the normalized creation-rule address ranges.</summary>
    public CreationRuleNetworkInput NetworkInput { get; }
    /// <summary>Gets the flattened semantic services requested by the creation rule.</summary>
    public IReadOnlyList<NetworkService> RequestedServices { get; }
    /// <summary>Gets the fixed-import inline-layer guard snapshot.</summary>
    public CheckPointLayerGuardSnapshot GuardSnapshot { get; }

    /// <summary>Creates layer-guard zone-pair input without depending on higher-level calculation assemblies.</summary>
    public CheckPointLayerGuardZonePairPositioningInput(
        CreationRuleNetworkInput networkInput,
        IReadOnlyCollection<NetworkService> requestedServices,
        CheckPointLayerGuardSnapshot guardSnapshot)
    {
        NetworkInput = networkInput ?? throw new ArgumentNullException(nameof(networkInput));
        ArgumentNullException.ThrowIfNull(requestedServices);
        if (requestedServices.Count == 0 || requestedServices.Any(service => service == null))
        {
            throw new ArgumentException("Requested services must contain semantic leaves.", nameof(requestedServices));
        }
        RequestedServices = new ReadOnlyCollection<NetworkService>(
            requestedServices.Select(service => new NetworkService(service)).ToList());
        GuardSnapshot = guardSnapshot ?? throw new ArgumentNullException(nameof(guardSnapshot));
    }

}
