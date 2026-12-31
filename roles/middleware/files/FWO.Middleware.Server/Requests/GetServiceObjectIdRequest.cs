using System.Text.Json;
using System.Text.Json.Serialization;

namespace FWO.Middleware.Server.Requests;

/// <summary>
/// Represents the GetServiceObjectIdRequest type.
/// </summary>
public sealed class GetServiceObjectIdRequest : IVisibleInRequestFilterRequest
{
    /// <summary>
    /// Optional filter container for request-visible settings. Omitted or <c>null</c> applies no restriction.
    /// </summary>
    [JsonPropertyName("filter")]
    public VisibleInRequestFilter? Filter { get; set; }

    /// <summary>
    /// Required inclusive starting port for the service object lookup. Send this property and <see cref="PortEnd"/> as
    /// <see langword="null"/> for an unambiguous portless service; otherwise both must contain a port, including the
    /// valid port value zero. This endpoint should not be used to identify custom protocol-only services because their
    /// shared protocol and null ports are technically ambiguous.
    /// </summary>
    [JsonRequired]
    [JsonPropertyName("portStart")]
    public int? PortStart { get; set; }

    /// <summary>
    /// Required inclusive ending port for the service object lookup. Send this property and <see cref="PortStart"/> as
    /// <see langword="null"/> for an unambiguous portless service; otherwise both must contain a port, including the
    /// valid port value zero. This endpoint should not be used to identify custom protocol-only services because their
    /// shared protocol and null ports are technically ambiguous.
    /// </summary>
    [JsonRequired]
    [JsonPropertyName("portEnd")]
    public int? PortEnd { get; set; }

    /// <summary>
    /// Required protocol name or protocol id for the service object lookup.
    /// </summary>
    [JsonRequired]
    [JsonPropertyName("protocol")]
    public string Protocol { get; set; } = string.Empty;

    /// <summary>
    /// Additional request data. Any key captured here is unsupported and is reported back to the caller.
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalData { get; set; }
}
