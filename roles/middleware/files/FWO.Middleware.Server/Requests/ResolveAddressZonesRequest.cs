using FWO.Middleware.Server.OpenApi;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FWO.Middleware.Server.Requests;

/// <summary>
/// Request of the resolution of address blocks to the zones of the designated zone matrix.
/// </summary>
/// <remarks>
/// The authoritative description of every key is kept in <see cref="ResolveAddressZonesValidationSchema"/>, so API
/// documentation and validation help text cannot diverge. The XML documentation below repeats it for the generated
/// OpenAPI document.
/// </remarks>
public sealed class ResolveAddressZonesRequest : IRequestWithRootAdditionalData
{
    private ResolveAddressZonesRequestOptions options = new();

    /// <summary>
    /// Gets or sets the address blocks whose zones are resolved. Required, 1 to
    /// <see cref="FWO.Data.Middleware.ResolveAddressZonesParameters.kMaxAddresses"/> entries, each with exactly one of
    /// <c>ipHost</c>, <c>ipNetwork</c> or <c>ipRange</c>; null entries are rejected.
    /// </summary>
    /// <remarks>
    /// Nullable rather than marked as required for the deserializer, so that an omitted key is reported by the
    /// aggregating validator together with every other error of the request.
    /// </remarks>
    [OpenApiRequired]
    [JsonPropertyName("addresses")]
    public List<AddressInputRequest?>? Addresses { get; set; }

    /// <summary>
    /// Gets or sets the optional options. Defaults to an empty object; an explicit <c>null</c> is treated like the default.
    /// </summary>
    [JsonPropertyName("options")]
    public ResolveAddressZonesRequestOptions Options
    {
        get => options;
        set => options = value ?? new ResolveAddressZonesRequestOptions();
    }

    /// <summary>
    /// Gets or sets the additional request data. Any key captured here is unsupported and is reported back to the caller.
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalData { get; set; }
}

/// <summary>
/// Options of the resolution of address blocks to zones.
/// </summary>
public sealed class ResolveAddressZonesRequestOptions : IRequestWithAdditionalData
{
    /// <summary>
    /// Gets or sets the maximum number of returned zone assignments, between 1 and the configured
    /// <c>maxRestResponseObjectLimit</c> (default 10000). Omitted or null returns a page of that size; the
    /// <c>X-Has-More</c> response header tells whether more follow.
    /// </summary>
    [JsonPropertyName("limit")]
    public int? Limit { get; set; }

    /// <summary>
    /// Gets or sets the number of zone assignments skipped before the first returned one, at least 0. Omitted or null skips none.
    /// </summary>
    [JsonPropertyName("offset")]
    public int? Offset { get; set; }

    /// <summary>
    /// Gets or sets the optional filter on the zone assignments. Omitted or null returns all of them.
    /// </summary>
    [JsonPropertyName("filter")]
    public ResolveAddressZonesFilter? Filter { get; set; }

    /// <summary>
    /// Gets or sets the additional request data. Any key captured here is unsupported and is reported back to the caller.
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalData { get; set; }
}

/// <summary>
/// Filter on the zone assignments. Every key matches a field of <see cref="FWO.Data.Middleware.AddressZoneResponse"/>
/// and is nullable; a key that is omitted or <c>null</c> does not restrict the result. Supplied keys are combined with AND.
/// </summary>
public sealed class ResolveAddressZonesFilter : IRequestWithAdditionalData
{
    /// <summary>Maximum length of the <c>zoneName</c> filter.</summary>
    public const int kMaxZoneNameLength = 1000;

    /// <summary>Gets or sets the optional exact address index filter, at least 0.</summary>
    [JsonPropertyName("addressIndex")]
    public int? AddressIndex { get; set; }

    /// <summary>Gets or sets the optional exact zone id filter, greater than 0.</summary>
    [JsonPropertyName("zoneId")]
    public int? ZoneId { get; set; }

    /// <summary>
    /// Gets or sets the optional zone name filter: only zones with exactly this name, case-insensitive, not empty,
    /// at most <see cref="kMaxZoneNameLength"/> characters.
    /// </summary>
    [JsonPropertyName("zoneName")]
    public string? ZoneName { get; set; }

    /// <summary>
    /// Gets or sets the additional request data. Any key captured here is unsupported and is reported back to the caller.
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalData { get; set; }
}
