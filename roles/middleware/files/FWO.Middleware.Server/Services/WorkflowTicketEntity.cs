using System.Globalization;
using FWO.Basics;
using FWO.Data.Flow;
using FWO.Data.Workflow;
using FWO.Logging;
using FWO.Middleware.Server.Requests;

namespace FWO.Middleware.Server.Services;

/// <summary>
/// Identifies the kind of request-local entity represented by an internal id.
/// </summary>
internal enum WorkflowTicketEntityKind
{
    AddressObject,
    AddressGroup,
    ServiceObject,
    ServiceGroup,
    TimeObject
}

/// <summary>
/// Represents a request-local entity while a workflow ticket is being built.
/// </summary>
internal sealed record WorkflowTicketEntity(
    long Id,
    WorkflowTicketEntityKind Kind,
    string DisplayName,
    string? IpStart = null,
    string? IpEnd = null,
    int? ProtocolId = null,
    int? PortStart = null,
    int? PortEnd = null,
    DateTime? TimeStart = null,
    DateTime? TimeEnd = null,
    string LeafRequestAction = CreateTicketPredicates.kCreate)
{
    public static WorkflowTicketEntity FromAddressObject(long id, CreateTicketRequest.CreateAddressObjectRequest request)
    {
        if (string.IsNullOrEmpty(request.NormalizedIpStart))
        {
            if (!AddressInputNormalizer.TryValidateAndNormalize(request, "'addressObject'", out NormalizedAddressBounds bounds, out string? errorMessage))
            {
                throw new ArgumentException(errorMessage);
            }

            request.NormalizedIpStart = bounds.IpStart;
            request.NormalizedIpEnd = bounds.IpEnd;
        }

        return new WorkflowTicketEntity(id, WorkflowTicketEntityKind.AddressObject, request.Name, request.NormalizedIpStart, request.NormalizedIpEnd,
            LeafRequestAction: ResolveRequestAction(request.Predicate));
    }

    public static WorkflowTicketEntity FromAddressGroup(CreateTicketRequest.CreateAddressGroupRequest request)
    {
        return new WorkflowTicketEntity(request.Id, WorkflowTicketEntityKind.AddressGroup, request.Name);
    }

    public static WorkflowTicketEntity FromServiceObject(long id, CreateTicketRequest.CreateServiceObjectRequest request, Dictionary<string, int> protocolIds)
    {
        int protocolId = ResolveProtocolId(request.Protocol, protocolIds, request.PortStart, request.PortEnd);
        return new WorkflowTicketEntity(id, WorkflowTicketEntityKind.ServiceObject, request.Name,
            ProtocolId: protocolId, PortStart: request.PortStart, PortEnd: request.PortEnd,
            LeafRequestAction: ResolveRequestAction(request.Predicate));
    }

    public static WorkflowTicketEntity FromServiceGroup(CreateTicketRequest.CreateServiceGroupRequest request)
    {
        return new WorkflowTicketEntity(request.Id, WorkflowTicketEntityKind.ServiceGroup, request.Name);
    }

    public static WorkflowTicketEntity FromTimeObject(long id, CreateTicketRequest.CreateTimeObjectRequest request, TimeZoneInfo zone)
    {
        DateTime? startTime = ParseDateTime(request.StartTime, "startTime", false, zone);
        DateTime? endTime = ParseDateTime(request.EndTime, "endTime", true, zone);
        return new WorkflowTicketEntity(id, WorkflowTicketEntityKind.TimeObject, request.Name, TimeStart: startTime, TimeEnd: endTime);
    }

    public static WorkflowTicketEntity FromFlowTimeObject(FlowTimeObject flowObject)
    {
        return new WorkflowTicketEntity(flowObject.Id, WorkflowTicketEntityKind.TimeObject, flowObject.Name,
            TimeStart: flowObject.StartTime, TimeEnd: flowObject.EndTime);
    }

    private static DateTime? ParseDateTime(string value, string fieldName, bool dateOnlyMeansEndOfDay, TimeZoneInfo zone)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (DateTime.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime dateOnly))
        {
            DateTime boundary = dateOnlyMeansEndOfDay ? dateOnly.Date.AddDays(1) : dateOnly.Date;
            DateTime utc = FWO.Basics.FwoTime.ToInstant(boundary, zone).UtcDateTime;
            return dateOnlyMeansEndOfDay ? utc.AddTicks(-1) : utc;
        }

        try
        {
            DateTime parsedDateTime = DateTime.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
            return parsedDateTime.Kind == DateTimeKind.Unspecified
                ? FWO.Basics.FwoTime.ToInstant(parsedDateTime, zone).UtcDateTime
                : parsedDateTime.ToUniversalTime();
        }
        catch (FormatException exception)
        {
            throw new ArgumentException($"The time object {fieldName} '{value}' must be a valid date/time value.", fieldName, exception);
        }
    }

    private static int ResolveProtocolId(string protocol, Dictionary<string, int> protocolIds, int? portStart, int? portEnd)
    {
        if (int.TryParse(protocol, out int protocolId))
        {
            return ValidateResolvedProtocolId(protocol, protocolId, protocolIds.ContainsValue(protocolId), portStart, portEnd);
        }

        if (protocolIds.TryGetValue(protocol, out protocolId))
        {
            return ValidateResolvedProtocolId(protocol, protocolId, true, portStart, portEnd);
        }

        throw new ArgumentException($"The service object protocol '{protocol}' must match a configured STM protocol name or id.");
    }

    private static int ValidateResolvedProtocolId(string protocol, int protocolId, bool isConfigured, int? portStart, int? portEnd)
    {
        if (isConfigured && protocolId >= 0)
        {
            ValidatePortRange(protocol, portStart, portEnd);
            return protocolId;
        }

        bool isCanonicalAnyIpProtocol = isConfigured && protocolId == GlobalConst.kAnyIpProtocolId && portStart is null && portEnd is null;
        if (isCanonicalAnyIpProtocol)
        {
            return protocolId;
        }

        throw new ArgumentException($"The service object protocol '{protocol}' must match a non-negative configured STM protocol name or id, or be the canonical any-IP-protocol service without ports.");
    }

    private static void ValidatePortRange(string protocol, int? portStart, int? portEnd)
    {
        if (portStart is null && portEnd is not null)
        {
            throw new ArgumentException($"The service object protocol '{protocol}' has a 'portEnd' value without a 'portStart' value.");
        }
    }

    internal static string ResolveRequestAction(string? predicate)
    {
        return predicate?.Trim().ToLowerInvariant() switch
        {
            null or "" or CreateTicketPredicates.kCreate => RequestAction.create.ToString(),
            CreateTicketPredicates.kModify or CreateTicketPredicates.kDelete => throw new ArgumentException("not implemented yet"),
            _ => throw new ArgumentException($"Unknown predicate '{predicate}'.")
        };
    }

    /// <summary>
    /// Resolves the predicate of an address or service group entry: <c>create</c> (default) or <c>modify</c>.
    /// </summary>
    /// <param name="predicate">The predicate supplied by the caller.</param>
    /// <returns>The workflow request action of the group task.</returns>
    /// <exception cref="ArgumentException">The predicate is <c>delete</c>, which is not implemented yet, or unknown.</exception>
    internal static RequestAction ResolveGroupRequestAction(string? predicate)
    {
        if (TryResolveGroupRequestAction(predicate, out RequestAction requestAction))
        {
            return requestAction;
        }

        if (string.Equals(predicate?.Trim(), CreateTicketPredicates.kDelete, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("not implemented yet");
        }

        throw new ArgumentException($"Unknown predicate '{predicate}'.");
    }

    /// <summary>
    /// Resolves the predicate of a group entry without reporting an invalid one, which the entity index already did.
    /// </summary>
    /// <param name="predicate">The predicate supplied by the caller.</param>
    /// <param name="requestAction">The resolved request action, or <c>create</c> when the predicate is invalid.</param>
    /// <returns><c>true</c> when the predicate is <c>create</c>, <c>modify</c>, empty or null.</returns>
    internal static bool TryResolveGroupRequestAction(string? predicate, out RequestAction requestAction)
    {
        string normalizedPredicate = predicate?.Trim().ToLowerInvariant() ?? string.Empty;
        requestAction = normalizedPredicate == CreateTicketPredicates.kModify ? RequestAction.modify : RequestAction.create;
        return normalizedPredicate is "" or CreateTicketPredicates.kCreate or CreateTicketPredicates.kModify;
    }
}
