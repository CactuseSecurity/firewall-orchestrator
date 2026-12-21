using System.Text.Json;
using System.Text.Json.Serialization;

namespace FWO.Middleware.Server.Requests;

/// <summary>
/// Represents the GetTimeObjectIdRequest type.
/// </summary>
public sealed class GetTimeObjectIdRequest : IVisibleInRequestFilterRequest
{
    /// <summary>
    /// Optional filter container for request-visible settings. Omitted or <c>null</c> applies no restriction.
    /// </summary>
    [JsonPropertyName("filter")]
    public VisibleInRequestFilter? Filter { get; set; }

    /// <summary>
    /// Start time of the time object to look up, as ISO 8601 with offset. Omitted or <c>null</c> matches time objects
    /// without a start time. At least one of <c>startTime</c> and <c>endTime</c> is required, and <c>startTime</c> must
    /// not be later than <c>endTime</c>.
    /// </summary>
    [JsonPropertyName("startTime")]
    public DateTimeOffset? StartTime { get; set; }

    /// <summary>
    /// End time of the time object to look up, as ISO 8601 with offset. Omitted or <c>null</c> matches time objects
    /// without an end time. At least one of <c>startTime</c> and <c>endTime</c> is required, and <c>endTime</c> must
    /// not be earlier than <c>startTime</c>.
    /// </summary>
    [JsonPropertyName("endTime")]
    public DateTimeOffset? EndTime { get; set; }

    /// <summary>
    /// Additional request data. Any key captured here is unsupported and is reported back to the caller.
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalData { get; set; }
}
