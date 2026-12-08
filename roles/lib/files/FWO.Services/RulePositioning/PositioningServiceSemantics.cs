using FWO.Basics;
using FWO.Data;

namespace FWO.Services.RulePositioning;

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
        IReadOnlyCollection<NetworkService> guardServices)
    {
        if (requestedServices == null || guardServices == null ||
            requestedServices.Count == 0 || guardServices.Count == 0 ||
            requestedServices.Any(service => !IsValid(service)) ||
            guardServices.Any(service => !IsValid(service)))
        {
            return false;
        }
        if (guardServices.Any(IsCanonicalAny))
        {
            return true;
        }
        return requestedServices.All(requested =>
            guardServices.Any(guard => AreEquivalent(requested, guard)));
    }
}
