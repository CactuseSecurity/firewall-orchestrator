using System.Globalization;
using System.Text.Json.Nodes;

namespace FWO.ExternalSystems.FirewallWrite
{
    /// <summary>
    /// Reads Illumio rules (sec_rules) as the PCE returns them: the connection a rule belongs to by the marker in its
    /// description, its enabled state, and whether it already is as FWO would write it.
    /// </summary>
    public static class IllumioRules
    {
        /// <summary>Field of a rule with its description, which carries the connection marker.</summary>
        public const string kDescription = "description";

        /// <summary>Field of a rule with its enabled state.</summary>
        public const string kEnabled = "enabled";

        private const string kNull = "null";

        /// <summary>
        /// Whether a rule belongs to the modelled connection of the marker: the marker is a whole word of its description, as
        /// for Guardicore rule comments (see <see cref="GuardicoreRules.HasMarker"/>).
        /// </summary>
        public static bool BelongsTo(JsonNode? rule, string marker) => GuardicoreRules.HasMarker(Text(rule?[kDescription]), marker);

        /// <summary>Whether a rule or rule set is enabled; one that does not name its state is.</summary>
        public static bool IsEnabled(JsonNode? rule) =>
            rule?[kEnabled] is not JsonValue value || !value.TryGetValue(out bool enabled) || enabled;

        /// <summary>
        /// Whether an existing rule already is as the target rule in every field the target names (a PUT changes these
        /// only). Lists are compared in any order, and empty values (null, false, "", [] and {}) are equal to missing ones, as
        /// the PCE leaves out some fields that are not set.
        /// </summary>
        public static bool Matches(JsonNode existing, JsonObject target)
        {
            ArgumentNullException.ThrowIfNull(existing);
            ArgumentNullException.ThrowIfNull(target);
            return target.All(field => Canonical(existing[field.Key]) == Canonical(field.Value));
        }

        /// <summary>A text of a JSON value: the string, or the JSON of another value; empty for null and objects.</summary>
        public static string Text(JsonNode? node)
        {
            if (node is not JsonValue value)
            {
                return "";
            }
            return value.TryGetValue(out string? text) ? text : value.ToJsonString();
        }

        /// <summary>A canonical text of a JSON value, null for an empty value: lists sorted, object fields sorted by name.</summary>
        private static string? Canonical(JsonNode? node)
        {
            return node switch
            {
                JsonArray list => Joined('[', [.. list.Select(Canonical).OfType<string>().Order(StringComparer.Ordinal)], ']'),
                JsonObject fields => Joined('{', [.. fields.Select(field => (field.Key, Value: Canonical(field.Value)))
                    .Where(field => field.Value != null).OrderBy(field => field.Key, StringComparer.Ordinal)
                    .Select(field => $"{field.Key}:{field.Value}")], '}'),
                JsonValue value => CanonicalValue(value),
                _ => null
            };
        }

        /// <summary>
        /// The canonical form of a JSON value: strings quoted, numbers in invariant form (so that 6 and 6.0 are equal), true as
        /// is; null for false, an empty string and null, which the PCE leaves out.
        /// </summary>
        private static string? CanonicalValue(JsonValue value)
        {
            if (value.TryGetValue(out bool flag))
            {
                return flag ? bool.TrueString : null;
            }
            if (value.TryGetValue(out string? text))
            {
                return text.Length > 0 ? JsonValue.Create(text).ToJsonString() : null;
            }
            if (value.TryGetValue(out decimal number))
            {
                return number.ToString(CultureInfo.InvariantCulture);
            }
            string json = value.ToJsonString();
            return json == kNull ? null : json;
        }

        /// <summary>The items joined and enclosed, or null for no items (an empty list or object counts as missing).</summary>
        private static string? Joined(char open, List<string> items, char close) =>
            items.Count == 0 ? null : open + string.Join(',', items) + close;
    }
}
