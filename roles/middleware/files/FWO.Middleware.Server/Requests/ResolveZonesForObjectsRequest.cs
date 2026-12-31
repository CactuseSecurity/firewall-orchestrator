using System.Text.Json;
using System.Text.Json.Serialization;

namespace FWO.Middleware.Server.Requests;

/// <summary>
/// Represents the request body for resolving zones for object trees.
/// </summary>
public sealed class ResolveZonesForObjectsRequest : IRequestWithRootAdditionalData
{
    /// <summary>
    /// Root objects whose zones are resolved, each a leaf or a group.
    /// </summary>
    [JsonPropertyName("objects")]
    public List<ObjectRequest> Objects { get; set; } = [];

    /// <summary>
    /// Additional request data. Any key captured here is unsupported and is reported back to the caller.
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalData { get; set; }

    /// <summary>
    /// Represents one object in the zone resolution tree.
    /// </summary>
    [JsonConverter(typeof(ResolveZonesForObjectsRequestObjectConverter))]
    public abstract class ObjectRequest : IRequestWithAdditionalData
    {
        /// <summary>
        /// Display name of the object.
        /// </summary>
        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        /// <summary>
        /// Additional request data. Any key captured here is unsupported and is reported back to the caller.
        /// </summary>
        [JsonExtensionData]
        public Dictionary<string, JsonElement>? AdditionalData { get; set; }
    }

    /// <summary>
    /// Represents a leaf object with IP data.
    /// </summary>
    public sealed class LeafObjectRequest : ObjectRequest, IAddressInput
    {
        /// <summary>
        /// Required object type of a leaf: <c>host</c>, <c>network</c> or <c>ip_range</c>.
        /// </summary>
        [JsonPropertyName("type")]
        public string Type { get; set; } = string.Empty;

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
    }

    /// <summary>
    /// Represents a group object with nested members.
    /// </summary>
    public sealed class GroupObjectRequest : ObjectRequest
    {
        /// <summary>
        /// Member objects of the group, each a leaf or a nested group.
        /// </summary>
        [JsonPropertyName("members")]
        public List<ObjectRequest> Members { get; set; } = [];
    }
}

/// <summary>
/// Serializes and deserializes zone resolution object nodes without a synthetic discriminator.
/// </summary>
public sealed class ResolveZonesForObjectsRequestObjectConverter : JsonConverter<ResolveZonesForObjectsRequest.ObjectRequest>
{
    /// <inheritdoc />
    public override ResolveZonesForObjectsRequest.ObjectRequest? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            throw new JsonException("Expected an object.");
        }

        using JsonDocument document = JsonDocument.ParseValue(ref reader);
        JsonElement root = document.RootElement;
        Type targetType = root.TryGetProperty("members", out _) ? typeof(ResolveZonesForObjectsRequest.GroupObjectRequest) : typeof(ResolveZonesForObjectsRequest.LeafObjectRequest);
        return (ResolveZonesForObjectsRequest.ObjectRequest?)root.Deserialize(targetType, options);
    }

    /// <inheritdoc />
    public override void Write(Utf8JsonWriter writer, ResolveZonesForObjectsRequest.ObjectRequest value, JsonSerializerOptions options)
    {
        switch (value)
        {
            case ResolveZonesForObjectsRequest.GroupObjectRequest group:
                JsonSerializer.Serialize(writer, group, options);
                break;
            case ResolveZonesForObjectsRequest.LeafObjectRequest leaf:
                JsonSerializer.Serialize(writer, leaf, options);
                break;
            default:
                throw new JsonException($"Unsupported object node type '{value.GetType().Name}'.");
        }
    }
}
