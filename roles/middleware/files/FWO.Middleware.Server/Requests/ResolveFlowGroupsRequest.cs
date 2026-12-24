using System.Text.Json;
using System.Text.Json.Serialization;

namespace FWO.Middleware.Server.Requests;

/// <summary>
/// Represents the request for resolving explicitly referenced Flow groups.
/// </summary>
public sealed class ResolveFlowGroupsRequest : IRequestWithRootAdditionalData
{
    /// <summary>Requested network group IDs.</summary>
    [JsonPropertyName("networkGroupIds")]
    public List<long> NetworkGroupIds { get; set; } = [];
    /// <summary>Requested network group names.</summary>
    [JsonPropertyName("networkGroupNames")]
    public List<string> NetworkGroupNames { get; set; } = [];
    /// <summary>Requested service group IDs.</summary>
    [JsonPropertyName("serviceGroupIds")]
    public List<long> ServiceGroupIds { get; set; } = [];
    /// <summary>Requested service group names.</summary>
    [JsonPropertyName("serviceGroupNames")]
    public List<string> ServiceGroupNames { get; set; } = [];
    /// <summary>
    /// Additional request data. Any key captured here is unsupported and is reported back to the caller.
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalData { get; set; }
}
