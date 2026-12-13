using System.Text.Json;
using System.Text.Json.Serialization;

namespace FWO.Middleware.Server.Requests;

/// <summary>
/// Represents the GetPolicyIdsRequest type.
/// </summary>
public sealed class GetPolicyIdsRequest : IRequestWithRootAdditionalData, IPagedListRequest
{
    /// <summary>
    /// Gets or sets the maximum number of returned policies, 1 to the configured maximum; null returns a page of the
    /// maximum size. Policies are ordered by name and id.
    /// </summary>
    [JsonPropertyName("limit")]
    public int? Limit { get; set; }

    /// <summary>
    /// Gets or sets the number of policies skipped before the first returned policy, at least 0; null skips none.
    /// </summary>
    [JsonPropertyName("offset")]
    public int? Offset { get; set; }

    /// <summary>
    /// Gets the AdditionalData value.
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalData { get; set; }
}
