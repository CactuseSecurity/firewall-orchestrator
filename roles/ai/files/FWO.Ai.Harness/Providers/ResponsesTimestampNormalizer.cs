using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FWO.Ai.Harness.Providers;

/// <summary>
/// Rounds the timestamps of an answer of the Responses API (created_at and completed_at, in seconds since 1970) down to
/// whole seconds if they have fractional seconds, e.g. 1764665604.512 or 1.764665604E9. Some OpenAI compatible gateways
/// send such values, while the OpenAI SDK reads these timestamps as integers and fails with a
/// <see cref="FormatException"/> otherwise (2.14 reads created_at, later versions completed_at too). It looks at the
/// timestamps of the JSON object itself (a buffered answer) and of its response object (an event of a streamed answer).
/// </summary>
internal static class ResponsesTimestampNormalizer
{
    private const string kResponseProperty = "response";

    private static readonly List<string> kTimestampProperties = ["created_at", "completed_at"];

    private static ReadOnlySpan<byte> CreatedAtName => "\"created_at\""u8;

    private static ReadOnlySpan<byte> CompletedAtName => "\"completed_at\""u8;

    /// <summary>
    /// Returns the JSON object with its timestamps rounded down to whole seconds, as UTF-8; null if no timestamp has
    /// fractional seconds, or if the text is no JSON object, which the SDK then reports itself.
    /// </summary>
    /// <param name="utf8Json">JSON text as UTF-8</param>
    internal static byte[]? Normalize(ReadOnlySpan<byte> utf8Json)
    {
        if (utf8Json.IndexOf(CreatedAtName) < 0 && utf8Json.IndexOf(CompletedAtName) < 0)
        {
            return null;
        }
        JsonObject? root = ParseObject(utf8Json);
        if (root == null)
        {
            return null;
        }
        bool rootChanged = RoundDownTimestamps(root);
        bool responseChanged = root[kResponseProperty] is JsonObject response && RoundDownTimestamps(response);
        if (!rootChanged && !responseChanged)
        {
            return null;
        }
        return Encoding.UTF8.GetBytes(root.ToJsonString());
    }

    /// <summary>
    /// Parses the text as JSON object; null if it is no valid JSON or no object.
    /// </summary>
    private static JsonObject? ParseObject(ReadOnlySpan<byte> utf8Json)
    {
        try
        {
            return JsonNode.Parse(utf8Json) as JsonObject;
        }
        catch (JsonException)
        {
            // left to the SDK, which reports the answer it cannot read
            return null;
        }
    }

    /// <summary>
    /// Rounds every timestamp of the object down to whole seconds; tells whether one changed.
    /// </summary>
    private static bool RoundDownTimestamps(JsonObject container)
    {
        bool changed = false;
        foreach (string property in kTimestampProperties)
        {
            changed |= RoundDown(container, property);
        }
        return changed;
    }

    /// <summary>
    /// Rounds a timestamp of the object down to whole seconds if it is a number with fractional seconds that fits into
    /// an integer; tells whether it changed. A missing timestamp or null, e.g. completed_at of an unfinished answer,
    /// stays.
    /// </summary>
    private static bool RoundDown(JsonObject container, string property)
    {
        if (container[property] is not JsonValue value || value.GetValueKind() != JsonValueKind.Number
            || value.TryGetValue(out long _) || !value.TryGetValue(out double seconds))
        {
            return false;
        }
        double wholeSeconds = Math.Floor(seconds);
        if (!double.IsFinite(wholeSeconds) || Math.Abs(wholeSeconds) >= long.MaxValue)
        {
            return false;
        }
        container[property] = (long)wholeSeconds;
        return true;
    }
}
