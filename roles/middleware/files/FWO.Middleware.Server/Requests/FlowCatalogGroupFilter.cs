using System.Text.Json;
using System.Text.Json.Serialization;

namespace FWO.Middleware.Server.Requests;

/// <summary>
/// Represents filters and response-shaping flags accepted by Flow Catalog group endpoints.
/// </summary>
public sealed class FlowCatalogGroupFilter
{
    /// <summary>
    /// Optional. <c>true</c> returns only objects shown in the request module, <c>false</c> only objects hidden there.
    /// Omitted or <c>null</c> applies no restriction.
    /// </summary>
    [JsonPropertyName("visibleInRequest")]
    public bool? VisibleInRequest { get; set; }

    /// <summary>
    /// Whether group members include their technical object details.
    /// </summary>
    [JsonPropertyName("includeTechnicalDetails")]
    public bool? IncludeTechnicalDetails { get; set; }

    /// <summary>
    /// Additional request data. Any key captured here is unsupported and is reported back to the caller.
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalData { get; set; }
}
