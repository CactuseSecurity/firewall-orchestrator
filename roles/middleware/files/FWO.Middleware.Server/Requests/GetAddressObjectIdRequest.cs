using System.Text.Json;
using System.Text.Json.Serialization;

namespace FWO.Middleware.Server.Requests;

/// <summary>
/// Represents the GetAddressObjectIdRequest type.
/// </summary>
public sealed class GetAddressObjectIdRequest : IVisibleInRequestFilterRequest, IAddressInput
{
    /// <summary>
    /// Optional filter container for request-visible settings. Omitted or <c>null</c> applies no restriction.
    /// </summary>
    [JsonPropertyName("filter")]
    public VisibleInRequestFilter? Filter { get; set; }

    /// <summary>
    /// One maskless IPv4 or IPv6 address.
    /// </summary>
    [JsonPropertyName("ipHost")]
    public string IpHost { get; set; } = string.Empty;

    /// <summary>
    /// One IPv4 or IPv6 CIDR network. Host bits are normalized.
    /// </summary>
    [JsonPropertyName("ipNetwork")]
    public string IpNetwork { get; set; } = string.Empty;

    /// <summary>
    /// An inclusive range containing exactly two maskless addresses.
    /// </summary>
    [JsonPropertyName("ipRange")]
    public List<string>? IpRange { get; set; }

    internal string NormalizedIpStart { get; set; } = string.Empty;

    internal string NormalizedIpEnd { get; set; } = string.Empty;

    /// <summary>
    /// Additional request data. Any key captured here is unsupported and is reported back to the caller.
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalData { get; set; }
}
