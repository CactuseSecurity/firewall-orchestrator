using System.Text.Json;
using System.Text.Json.Serialization;

namespace FWO.Middleware.Server.Requests;

/// <summary>
/// Represents the GetAddressGroupsRequest type.
/// </summary>
public sealed class GetAddressGroupsRequest : IFlowCatalogGroupFilterRequest, IPagedListRequest
{
    /// <summary>
    /// Optional filter container for request-visible settings. Omitted or <c>null</c> applies no restriction.
    /// </summary>
    [JsonPropertyName("filter")]
    public FlowCatalogGroupFilter? Filter { get; set; }

    /// <summary>
    /// Optional option container controlling the response shape. Omitted or <c>null</c> uses the defaults.
    /// </summary>
    [JsonPropertyName("option")]
    public AddressGroupsOption? Option { get; set; }

    /// <summary>
    /// Maximum number of items returned, between 1 and the configured <c>maxRestResponseObjectLimit</c> (default
    /// 10000). When omitted or null, a page of that size is returned. Items are ordered by name and id, so <c>limit</c>
    /// and <c>offset</c> page the result deterministically; the <c>X-Has-More</c> response header tells whether further
    /// items follow.
    /// </summary>
    [JsonPropertyName("limit")]
    public int? Limit { get; set; }

    /// <summary>
    /// Number of items skipped before the first returned item, at least 0. When omitted or null, no item is skipped.
    /// </summary>
    [JsonPropertyName("offset")]
    public int? Offset { get; set; }

    /// <summary>
    /// Additional request data. Any key captured here is unsupported and is reported back to the caller.
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalData { get; set; }
}
