using FWO.Api.Client;
using FWO.Basics;
using FWO.Basics.Exceptions;
using FWO.Compliance;
using FWO.Compliance.RulePositioning;
using FWO.Config.Api;
using FWO.Data;
using FWO.NetworkTopology;
using FWO.Data.Middleware;
using FWO.Data.RulePositioning;
using FWO.Middleware.Server.Requests;
using FWO.Middleware.Server.Responses;
using NetTools;
using DesignatedZoneMatrixReadResult = FWO.Data.RulePositioning.PositioningResult<
    FWO.Compliance.RulePositioning.DesignatedZoneMatrixReadValue,
    FWO.Compliance.RulePositioning.DesignatedZoneMatrixReadFailureCategory>;

namespace FWO.Middleware.Server.Services;

/// <summary>
/// Resolves network zones for stored and provided network objects.
/// </summary>
/// <param name="zoneMatrixReader">Reads the zones of a zone matrix.</param>
/// <param name="globalConfig">Config loaded at the start of the middleware. Its settings are not used, as they may have
/// changed since: every call reads the designated zone matrix and the internet zone setting as they are stored now.</param>
/// <param name="apiConnection">Connection of the middleware server, which reads the current settings.</param>
public sealed class DesignatedZoneMatrixService(IDesignatedZoneMatrixReader zoneMatrixReader, GlobalConfig globalConfig, ApiConnection apiConnection)
{
    /// <summary>
    /// Returns one page of the zones defined by the configured designated zone matrix, ordered by zone id.
    /// </summary>
    /// <param name="pageSize">Maximum number of zones returned.</param>
    /// <param name="offset">Number of zones skipped before the page; null skips none.</param>
    public async Task<ListPage<ComplianceDesignatedZoneResponse>> GetDesignatedZoneMatrixZonesAsync(int pageSize, int? offset)
    {
        using GlobalConfig currentConfig = await globalConfig.WithCurrentConfigItemsAsync(apiConnection);
        List<NetworkZone> zones = await LoadDesignatedZoneMatrixZonesAsync(currentConfig);
        ListPage<NetworkZone> page = ListPage<NetworkZone>.FromOrderedItems(zones.OrderBy(zone => zone.Id), pageSize, offset);
        List<ComplianceDesignatedZoneResponse> zoneResponses = page.Items.Select(MapDesignatedZoneResponse).ToList();
        return new ListPage<ComplianceDesignatedZoneResponse>(zoneResponses, page.HasMore);
    }

    /// <summary>
    /// Returns the zones that an object tree would occupy.
    /// </summary>
    public async Task<List<ComplianceDesignatedZoneResponse>> ResolveZonesForObjectsAsync(ResolveZonesForObjectsRequest request)
    {
        List<IPAddressRange> ranges = CollectRanges(request.Objects);
        if (ranges.Count == 0)
        {
            return [];
        }

        using GlobalConfig currentConfig = await globalConfig.WithCurrentConfigItemsAsync(apiConnection);
        List<NetworkZone> zones = await LoadDesignatedZoneMatrixZonesAsync(currentConfig);
        if (zones.Count == 0)
        {
            return [];
        }

        List<NetworkZone> resolvedZones = NetworkZoneResolver.ResolveZones(
            ranges,
            zones,
            currentConfig.AutoCalculateInternetZone,
            currentConfig.GetText("internet_local_zone"),
            out List<IPAddressRange> unassignableRanges);

        if (unassignableRanges.Count > 0)
        {
            string rangesDescription = string.Join(", ", unassignableRanges.Select(range => $"{range.Begin}-{range.End}"));
            throw new UnassignableIpRangesException($"The following IP ranges could not be assigned to a network zone: {rangesDescription}");
        }

        return resolvedZones
            .Where(IsPersistedMatrixZone)
            .OrderBy(zone => zone.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(zone => zone.Id)
            .Select(MapDesignatedZoneResponse)
            .ToList();
    }

    /// <summary>
    /// Returns the zones of the designated zone matrix each address block of the request lies in, fully or partly: one
    /// entry per address block and zone, filtered and ordered by address index, zone name and zone id. Only persisted
    /// zones are returned, never their ranges; an address block in no zone has no entry.
    /// </summary>
    /// <param name="request">The validated request.</param>
    /// <returns>The zone assignments; empty if no designated zone matrix is configured.</returns>
    public async Task<List<AddressZoneResponse>> ResolveAddressZonesAsync(ResolveAddressZonesRequest request)
    {
        List<IPAddressRange> ranges = PathAnalysisService.ToRanges(request.Addresses, ResolveAddressZonesValidationSchema.kAddressesPath);
        if (ranges.Count == 0)
        {
            return [];
        }

        using GlobalConfig currentConfig = await globalConfig.WithCurrentConfigItemsAsync(apiConnection);
        List<NetworkZone> zones = await LoadDesignatedZoneMatrixZonesAsync(currentConfig);
        List<AddressZoneResponse> assignments = [];
        for (int index = 0; index < ranges.Count && zones.Count > 0; index++)
        {
            List<NetworkZone> resolvedZones = NetworkZoneResolver.ResolveZones(
                [ranges[index]],
                zones,
                currentConfig.AutoCalculateInternetZone,
                currentConfig.GetText("internet_local_zone"));
            assignments.AddRange(resolvedZones
                .Where(IsPersistedMatrixZone)
                .Select(zone => new AddressZoneResponse { AddressIndex = index, ZoneId = zone.Id, ZoneName = zone.Name }));
        }

        return [.. assignments
            .Where(assignment => MatchesFilter(assignment, request.Options.Filter))
            .OrderBy(assignment => assignment.AddressIndex)
            .ThenBy(assignment => assignment.ZoneName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(assignment => assignment.ZoneId)];
    }

    private static bool MatchesFilter(AddressZoneResponse assignment, ResolveAddressZonesFilter? filter)
    {
        return filter == null
            || ((filter.AddressIndex == null || filter.AddressIndex == assignment.AddressIndex)
                && (filter.ZoneId == null || filter.ZoneId == assignment.ZoneId)
                && (filter.ZoneName == null || string.Equals(filter.ZoneName, assignment.ZoneName, StringComparison.OrdinalIgnoreCase)));
    }

    private async Task<List<NetworkZone>> LoadDesignatedZoneMatrixZonesAsync(GlobalConfig currentConfig)
    {
        DesignatedZoneMatrixReadResult result = await zoneMatrixReader.ReadAsync(
            currentConfig.DesignatedZoneMatrixId,
            CancellationToken.None);
        if (result.TryGetValue(out DesignatedZoneMatrixReadValue? value))
        {
            return [.. value.NetworkZones];
        }
        if (result.TryGetFailure(out DesignatedZoneMatrixReadFailureCategory failureCategory)
            && failureCategory is DesignatedZoneMatrixReadFailureCategory.ConfigurationInvalid
                or DesignatedZoneMatrixReadFailureCategory.MatrixUnavailable)
        {
            return [];
        }

        string diagnostic = (result.TryGetFailure(out failureCategory)
            ? failureCategory
            : DesignatedZoneMatrixReadFailureCategory.QueryFailed).GetDiagnostic();
        throw new InvalidOperationException(diagnostic);
    }

    private static List<IPAddressRange> CollectRanges(IEnumerable<ResolveZonesForObjectsRequest.ObjectRequest> objects)
    {
        List<IPAddressRange> ranges = [];

        foreach (ResolveZonesForObjectsRequest.ObjectRequest node in objects)
        {
            ranges.AddRange(CollectRanges(node));
        }

        return ranges;
    }

    private static List<IPAddressRange> CollectRanges(ResolveZonesForObjectsRequest.ObjectRequest node)
    {
        if (node is ResolveZonesForObjectsRequest.GroupObjectRequest group)
        {
            return CollectRanges(group.Members);
        }

        if (node is not ResolveZonesForObjectsRequest.LeafObjectRequest leaf)
        {
            throw new InvalidOperationException($"Unsupported object node type '{node.GetType().Name}'.");
        }

        if (!AddressInputNormalizer.TryValidateAndNormalize(leaf, $"'{leaf.Name}'", out NormalizedAddressBounds bounds, out string? error))
        {
            throw new InvalidOperationException($"'{leaf.Name}' passed validation but could not be converted: {error}");
        }

        NetworkObject networkObject = new()
        {
            Name = leaf.Name,
            IP = bounds.IpStart,
            IpEnd = bounds.IpEnd,
            Type = new NetworkObjectType
            {
                Name = NormalizeObjectType(leaf.Type)
            }
        };

        return ComplianceCheck.ParseIpRange(networkObject);
    }

    private static string NormalizeObjectType(string objectType)
    {
        return objectType.ToLowerInvariant() switch
        {
            ObjectType.Host => ObjectType.Host,
            ObjectType.Network => ObjectType.Network,
            ObjectType.IPRange => ObjectType.IPRange,
            _ => string.Empty
        };
    }

    private static bool IsPersistedMatrixZone(NetworkZone zone)
    {
        return zone.Id > 0;
    }

    private static ComplianceDesignatedZoneResponse MapDesignatedZoneResponse(NetworkZone zone)
    {
        return new ComplianceDesignatedZoneResponse
        {
            Id = zone.Id,
            Name = zone.Name,
            Description = zone.Description,
            IpRanges = [.. zone.IPRanges.Select(ipRange => new ComplianceDesignatedZoneIpRangeResponse
            {
                IpRange = [ipRange.Begin.ToString(), ipRange.End.ToString()]
            })]
        };
    }
}
