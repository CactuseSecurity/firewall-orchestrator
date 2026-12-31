using FWO.Basics;
using FWO.Data;

namespace FWO.Services.RulePositioning;

/// <summary>Three-state result of comparing requested services with one guard service set.</summary>
internal enum PositioningServiceContainmentResult
{
    Contained,
    NotContained,
    Indeterminate
}

/// <summary>Validates and compares services used by rule-positioning algorithms.</summary>
public static class PositioningServiceSemantics
{
    /// <summary>Checks whether a service has a supported protocol and destination-port shape.</summary>
    public static bool IsValid(NetworkService? service)
    {
        if (service?.ProtoId == null)
        {
            return false;
        }
        if (service.ProtoId == GlobalConst.kAnyIpProtocolId)
        {
            return service.DestinationPort == null && service.DestinationPortEnd == null;
        }
        if (service.ProtoId < 0)
        {
            return false;
        }
        if (!IpProtocol.HasPorts(service.ProtoId))
        {
            return true;
        }
        int? port = service.DestinationPort;
        int? portEnd = service.DestinationPortEnd ?? port;
        return port is >= 1 and <= GlobalConst.kMaxPortNumber &&
            portEnd >= port && portEnd <= GlobalConst.kMaxPortNumber;
    }

    /// <summary>Checks for the canonical unrestricted IP service.</summary>
    public static bool IsCanonicalAny(NetworkService service) =>
        IsValid(service) && service.ProtoId == GlobalConst.kAnyIpProtocolId;

    /// <summary>Compares protocol and normalized destination-port semantics without using identity.</summary>
    public static bool AreEquivalent(NetworkService left, NetworkService right)
    {
        if (!IsValid(left) || !IsValid(right) || left.ProtoId != right.ProtoId)
        {
            return false;
        }
        if (!IpProtocol.HasPorts(left.ProtoId))
        {
            return true;
        }
        return left.DestinationPort == right.DestinationPort &&
            (left.DestinationPortEnd ?? left.DestinationPort) ==
            (right.DestinationPortEnd ?? right.DestinationPort);
    }

    /// <summary>Checks whether one valid guard set permits every valid requested service.</summary>
    public static bool GuardCovers(
        IReadOnlyCollection<NetworkService> requestedServices,
        IReadOnlyCollection<NetworkService> guardServices) =>
        EvaluateGuardCoverage(requestedServices, guardServices) == PositioningServiceContainmentResult.Contained;

    /// <summary>Evaluates whether one valid guard set permits every valid requested service.</summary>
    internal static PositioningServiceContainmentResult EvaluateGuardCoverage(
        IReadOnlyCollection<NetworkService> requestedServices,
        IReadOnlyCollection<NetworkService> guardServices)
    {
        if (requestedServices == null || guardServices == null ||
            requestedServices.Count == 0 || guardServices.Count == 0 ||
            requestedServices.Any(service => !IsValid(service)) ||
            guardServices.Any(service => !IsValid(service)))
        {
            return PositioningServiceContainmentResult.NotContained;
        }
        if (guardServices.Any(IsCanonicalAny))
        {
            return PositioningServiceContainmentResult.Contained;
        }

        bool hasContainedService = false;
        bool hasNotContainedService = false;
        foreach (NetworkService requested in requestedServices)
        {
            PositioningServiceContainmentResult requestedResult = EvaluateRequestedService(requested, guardServices);
            if (requestedResult == PositioningServiceContainmentResult.Indeterminate)
            {
                return requestedResult;
            }
            if (requestedResult == PositioningServiceContainmentResult.Contained)
            {
                hasContainedService = true;
            }
            else
            {
                hasNotContainedService = true;
            }
            if (hasContainedService && hasNotContainedService)
            {
                return PositioningServiceContainmentResult.Indeterminate;
            }
        }
        return hasContainedService
            ? PositioningServiceContainmentResult.Contained
            : PositioningServiceContainmentResult.NotContained;
    }

    /// <summary>Evaluates one requested service against guards of the same protocol.</summary>
    private static PositioningServiceContainmentResult EvaluateRequestedService(
        NetworkService requested,
        IReadOnlyCollection<NetworkService> guardServices)
    {
        if (IsCanonicalAny(requested))
        {
            return PositioningServiceContainmentResult.Indeterminate;
        }

        List<NetworkService> sameProtocol = [.. guardServices.Where(guard => guard.ProtoId == requested.ProtoId)];
        if (sameProtocol.Count == 0)
        {
            return PositioningServiceContainmentResult.NotContained;
        }
        if (!IpProtocol.HasPorts(requested.ProtoId))
        {
            return PositioningServiceContainmentResult.Indeterminate;
        }
        if (IsPortRangeCovered(requested, sameProtocol))
        {
            return PositioningServiceContainmentResult.Contained;
        }
        return PortRangeOverlaps(requested, sameProtocol)
            ? PositioningServiceContainmentResult.Indeterminate
            : PositioningServiceContainmentResult.NotContained;
    }

    /// <summary>Checks whether any same-protocol guard destination-port range overlaps the request.</summary>
    private static bool PortRangeOverlaps(
        NetworkService requested,
        IReadOnlyCollection<NetworkService> guardServices)
    {
        int requestedStart = requested.DestinationPort!.Value;
        int requestedEnd = requested.DestinationPortEnd ?? requestedStart;
        return guardServices.Any(guard =>
        {
            int guardStart = guard.DestinationPort!.Value;
            int guardEnd = guard.DestinationPortEnd ?? guardStart;
            return guardStart <= requestedEnd && guardEnd >= requestedStart;
        });
    }

    /// <summary>Checks coverage by the union of same-protocol guard destination-port ranges.</summary>
    private static bool IsPortRangeCovered(
        NetworkService requested,
        IReadOnlyCollection<NetworkService> guardServices)
    {
        int requestedEnd = requested.DestinationPortEnd ?? requested.DestinationPort!.Value;
        int uncoveredStart = requested.DestinationPort!.Value;
        foreach (NetworkService guard in guardServices.OrderBy(service => service.DestinationPort))
        {
            int guardStart = guard.DestinationPort!.Value;
            int guardEnd = guard.DestinationPortEnd ?? guardStart;
            if (guardEnd < uncoveredStart)
            {
                continue;
            }
            if (guardStart > uncoveredStart)
            {
                return false;
            }
            if (guardEnd >= requestedEnd)
            {
                return true;
            }
            uncoveredStart = guardEnd + 1;
        }
        return false;
    }
}
