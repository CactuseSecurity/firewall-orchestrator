using FWO.Data.Middleware;
using FWO.Middleware.Server.Services;

namespace FWO.Middleware.Server.Requests;

/// <summary>
/// Holds the single authoritative description of every key of the address zone resolution request. Validation help
/// text is built from these definitions, so API documentation and validation messages cannot contradict one another.
/// </summary>
public static class ResolveAddressZonesValidationSchema
{
    /// <summary>Name of the endpoint used in validation messages.</summary>
    public const string kEndpointName = "resolveAddressZones";

    /// <summary>JSON path of the root request object.</summary>
    public const string kRootPath = "";

    /// <summary>JSON path of the addresses key.</summary>
    public const string kAddressesPath = "addresses";

    /// <summary>JSON path of the options object.</summary>
    public const string kOptionsPath = "options";

    /// <summary>JSON path of the limit key.</summary>
    public const string kLimitPath = "options.limit";

    /// <summary>JSON path of the offset key.</summary>
    public const string kOffsetPath = "options.offset";

    /// <summary>JSON path of the filter object.</summary>
    public const string kFilterPath = "options.filter";

    /// <summary>JSON path of the address index filter.</summary>
    public const string kAddressIndexFilterPath = "options.filter.addressIndex";

    /// <summary>JSON path of the zone id filter.</summary>
    public const string kZoneIdFilterPath = "options.filter.zoneId";

    /// <summary>JSON path of the zone name filter.</summary>
    public const string kZoneNameFilterPath = "options.filter.zoneName";

    private const string kNoRestriction = "Null applies no restriction.";

    /// <summary>Description of the addresses key, also used in its validation messages.</summary>
    public static readonly string kAddressesDescription =
        $"Address blocks whose zones are resolved. Required, 1 to {ResolveAddressZonesParameters.kMaxAddresses} entries, " +
        "each with exactly one of 'ipHost', 'ipNetwork' or 'ipRange'.";

    /// <summary>Description of the address index filter, also used in its validation message.</summary>
    public static readonly string kAddressIndexFilterDescription =
        $"Optional exact filter on the position of the address block in '{kAddressesPath}', at least 0. {kNoRestriction}";

    /// <summary>Description of the zone id filter, also used in its validation message.</summary>
    public static readonly string kZoneIdFilterDescription = $"Optional exact zone id filter, greater than 0. {kNoRestriction}";

    /// <summary>Description of the zone name filter, also used in its validation message.</summary>
    public static readonly string kZoneNameFilterDescription =
        "Optional zone name filter: only zones with exactly this name, case-insensitive, not empty, " +
        $"at most {ResolveAddressZonesFilter.kMaxZoneNameLength} characters. {kNoRestriction}";

    private static readonly List<RequestKeyDefinition> kRootKeys =
    [
        new RequestKeyDefinition("addresses", kAddressesDescription),
        new RequestKeyDefinition("options", "Optional options. Defaults to {}.")
    ];

    private static readonly List<RequestKeyDefinition> kOptionsKeys =
    [
        new RequestKeyDefinition("limit", "Optional page size of the zone assignments, which are ordered by address index, " +
            $"zone name and zone id. {ListPaging.kLimitDescription}"),
        new RequestKeyDefinition("offset", ListPaging.kOffsetDescription),
        new RequestKeyDefinition("filter", "Optional filter on the zone assignments. Omitted or null returns all of them.")
    ];

    private static readonly List<RequestKeyDefinition> kFilterKeys =
    [
        new RequestKeyDefinition("addressIndex", kAddressIndexFilterDescription),
        new RequestKeyDefinition("zoneId", kZoneIdFilterDescription),
        new RequestKeyDefinition("zoneName", kZoneNameFilterDescription)
    ];

    /// <summary>Gets the allowed root keys.</summary>
    public static IReadOnlyList<RequestKeyDefinition> RootKeys => kRootKeys;

    /// <summary>Gets the allowed keys inside <c>options</c>.</summary>
    public static IReadOnlyList<RequestKeyDefinition> OptionsKeys => kOptionsKeys;

    /// <summary>Gets the allowed keys inside <c>options.filter</c>.</summary>
    public static IReadOnlyList<RequestKeyDefinition> FilterKeys => kFilterKeys;
}
