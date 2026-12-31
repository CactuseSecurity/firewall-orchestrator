using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace FWO.ExternalSystems.FirewallWrite
{
    /// <summary>
    /// Reads Guardicore segmentation rules as the rule list returns them: whether a rule belongs to a modelled connection
    /// (its marker in the comment), which protocols it has, and whether it already is as FWO would write it.
    /// </summary>
    public static partial class GuardicoreRules
    {
        private const string kLabels = "labels";
        private const string kSubnets = "subnets";
        private const string kOrLabels = "or_labels";
        private const string kAndLabels = "and_labels";
        private static readonly ImmutableArray<string> SideKeys = ["source", "destination"];
        private static readonly ImmutableArray<string> TextKeys = ["section_position", "action", "ruleset_name", "comments"];
        private const string kScope = "scope";
        private const string kDeletedState = "DELETED";

        /// <summary>Field telling whether a rule is enabled; a rule without it is enabled.</summary>
        public const string kEnabled = "enabled";

        /// <summary>State of a rule that is as published.</summary>
        private const string kUnchangedState = "UNCHANGED";

        /// <summary>Network profile of a rule that names none: the corporate network, as the rule edit sets it.</summary>
        private const string kDefaultNetworkProfile = "CORPORATE";

        /// <summary>
        /// The fields of a rule that the rule edit (PUT, PolicyRuleEditScheme) takes as the rule list returns them; the
        /// edit rejects all other fields of the list (e.g. author, hit_count, state) as unknown.
        /// </summary>
        private static readonly ImmutableArray<string> EditableKeys =
        [
            "section_position", "action", "enabled", "ruleset_name", "comments", "ip_protocols", "ports", "port_ranges",
            "exclude_ports", "exclude_port_ranges", "icmp_matches", "network_profile", "attributes"
        ];

        /// <summary>The fields of a rule side that the rule edit takes as the rule list returns them.</summary>
        private static readonly ImmutableArray<string> EditableSideKeys =
            ["address_classification", "subnets", "domains", "processes", "windows_services", "label_group_ids", "asset_ids", "user_group_ids"];

        /// <summary>
        /// The fields of a rule side that the rule list returns as objects and the rule edit takes as ids, by the name of
        /// the edit field.
        /// </summary>
        private static readonly FrozenDictionary<string, string> SideReferenceKeys = new Dictionary<string, string>
        {
            { "label_groups", "label_group_ids" },
            { "assets", "asset_ids" },
            { "user_groups", "user_group_ids" }
        }.ToFrozenDictionary(StringComparer.Ordinal);

        /// <summary>The id of a rule; empty if it has none.</summary>
        public static string Id(JsonNode? rule) => GuardicoreLabelCriteria.Text(rule?["id"]);

        /// <summary>
        /// A connection marker: the configured marker (e.g. "FWOC", which may contain digits but must not end with one)
        /// followed by the id of the connection (e.g. "FWOC12"), without whitespace.
        /// </summary>
        [GeneratedRegex(@"^\S*[^\d\s]\d+$", RegexOptions.CultureInvariant)]
        private static partial Regex MarkerPattern();

        /// <summary>
        /// Whether a comment names the marker of a connection (e.g. "FWOC12") as a whole word: "FWOC123", "XFWOC12" and
        /// "FWOC12x" name other things. A marker without prefix or id (e.g. a shortened one) is never found, so it cannot
        /// match the markers of other connections.
        /// </summary>
        public static bool HasMarker(string? comment, string marker)
        {
            if (string.IsNullOrEmpty(comment) || !MarkerPattern().IsMatch(marker))
            {
                return false;
            }
            for (int index = comment.IndexOf(marker, StringComparison.Ordinal); index >= 0;
                index = comment.IndexOf(marker, index + 1, StringComparison.Ordinal))
            {
                if (IsWholeWord(comment, index, index + marker.Length))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Reads the id of the connection a comment names by its marker as a whole word (see <see cref="HasMarker"/>): the
        /// digits following the first whole-word occurrence of the configured marker, e.g. "12" for "FWOC12" in "see FWOC12".
        /// The variance analysis reads markers this way for the managements whose rules the writer finds by
        /// <see cref="HasMarker"/>, so both count the same rules as rules of a connection.
        /// </summary>
        /// <param name="comment">Comment of a rule.</param>
        /// <param name="markerPrefix">The configured marker, e.g. "FWOC".</param>
        /// <returns>The id of the connection, null if the comment names none.</returns>
        public static string? FindConnectionId(string? comment, string? markerPrefix)
        {
            if (string.IsNullOrEmpty(comment) || string.IsNullOrEmpty(markerPrefix))
            {
                return null;
            }
            for (int index = comment.IndexOf(markerPrefix, StringComparison.Ordinal); index >= 0;
                index = comment.IndexOf(markerPrefix, index + 1, StringComparison.Ordinal))
            {
                int idStart = index + markerPrefix.Length;
                int idEnd = idStart;
                while (idEnd < comment.Length && char.IsAsciiDigit(comment[idEnd]))
                {
                    idEnd++;
                }
                if (idEnd > idStart && IsWholeWord(comment, index, idEnd))
                {
                    return comment[idStart..idEnd];
                }
            }
            return null;
        }

        /// <summary>Whether the text between start and end is neither preceded nor followed by a letter or digit.</summary>
        private static bool IsWholeWord(string text, int start, int end) =>
            (start == 0 || !char.IsLetterOrDigit(text[start - 1])) && (end == text.Length || !char.IsLetterOrDigit(text[end]));

        /// <summary>Whether a rule lies in the given section and names the marker in its comment.</summary>
        public static bool BelongsTo(JsonNode? rule, string section, string marker) =>
            string.Equals(GuardicoreLabelCriteria.Text(rule?["section_position"]), section, StringComparison.OrdinalIgnoreCase)
            && HasMarker(GuardicoreLabelCriteria.Text(rule?["comments"]), marker);

        /// <summary>Whether a rule has exactly the one given protocol.</summary>
        public static bool HasOnlyProtocol(JsonNode? rule, string protocol)
        {
            List<string> protocols = Texts(rule?["ip_protocols"]);
            return protocols.Count == 1 && string.Equals(protocols[0], protocol, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Whether a rule is deleted but not yet published (state DELETED); the next revision removes it.</summary>
        public static bool IsDeleted(JsonNode? rule) =>
            string.Equals(GuardicoreLabelCriteria.Text(rule?["state"]), kDeletedState, StringComparison.OrdinalIgnoreCase);

        /// <summary>Whether a rule is as published (state UNCHANGED), so that a revert brings it back after a change.</summary>
        public static bool IsUnchanged(JsonNode? rule) =>
            string.Equals(GuardicoreLabelCriteria.Text(rule?["state"]), kUnchangedState, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Returns a rule as the rule list returns it in the form the rule edit (PUT) takes, e.g. to restore it: only the
        /// editable fields, and ids instead of the label, label group, asset and user group objects of the list (in the
        /// scope and in the sides). The edit resets fields it is not given, so all editable fields are kept.
        /// </summary>
        /// <param name="rule">The rule as the rule list returns it.</param>
        public static JsonObject EditBody(JsonObject rule)
        {
            ArgumentNullException.ThrowIfNull(rule);
            JsonObject body = [];
            foreach (string key in EditableKeys.Where(rule.ContainsKey))
            {
                body[key] = rule[key]?.DeepClone();
            }
            if (rule.ContainsKey(kScope))
            {
                body[kScope] = Ids(rule[kScope]);
            }
            foreach (string side in SideKeys)
            {
                body[side] = EditSide(rule[side]);
            }
            return body;
        }

        /// <summary>A rule side in the form the rule edit takes, see <see cref="EditBody"/>.</summary>
        private static JsonObject EditSide(JsonNode? side)
        {
            JsonObject edit = [];
            if (side is not JsonObject fields)
            {
                return edit;
            }
            if (fields[kLabels] is JsonObject labels)
            {
                JsonArray andGroups = [.. Items(labels[kOrLabels]).Select(group => (JsonNode?)new JsonObject { [kAndLabels] = Ids(group?[kAndLabels]) })];
                edit[kLabels] = new JsonObject { [kOrLabels] = andGroups };
            }
            foreach (string key in EditableSideKeys.Where(fields.ContainsKey))
            {
                edit[key] = fields[key]?.DeepClone();
            }
            foreach ((string readKey, string editKey) in SideReferenceKeys.Where(reference => fields.ContainsKey(reference.Key)))
            {
                IEnumerable<string> ids = Texts(edit[editKey]).Concat(Items(fields[readKey]).Select(ReferenceId)).Distinct(StringComparer.Ordinal);
                edit[editKey] = new JsonArray([.. ids.Select(id => (JsonNode?)JsonValue.Create(id))]);
            }
            return edit;
        }

        /// <summary>The ids of a list of references (objects with an id, or ids).</summary>
        private static JsonArray Ids(JsonNode? references) =>
            [.. Items(references).Select(ReferenceId).Select(id => (JsonNode?)JsonValue.Create(id))];

        /// <summary>Whether a rule is enabled: its enabled field, true if it has none.</summary>
        public static bool IsEnabled(JsonNode? rule)
        {
            return rule?[kEnabled] is not JsonValue enabled || !enabled.TryGetValue(out bool isEnabled) || isEnabled;
        }

        /// <summary>
        /// Whether an existing rule already is as the target rule: same section, action, state, ruleset, comment, protocols,
        /// ports and sides, and the same fields a replace resets when the target does not name them: excluded ports and
        /// port ranges, ICMP matches, scope and attributes (all empty unless named) and network profile (corporate unless
        /// named). Labels are compared by their ids, as AND groups in any order; a side with other fields than labels and
        /// subnets (e.g. assets or processes) never matches.
        /// </summary>
        public static bool Matches(JsonNode existing, JsonNode target)
        {
            ArgumentNullException.ThrowIfNull(existing);
            ArgumentNullException.ThrowIfNull(target);
            return Canonical(existing) == Canonical(target);
        }

        private static string Canonical(JsonNode rule)
        {
            JsonObject canonical = [];
            foreach (string key in TextKeys)
            {
                canonical[key] = GuardicoreLabelCriteria.Text(rule[key]).ToUpperInvariant();
            }
            canonical[kEnabled] = IsEnabled(rule);
            canonical["ip_protocols"] = Sorted(Texts(rule["ip_protocols"]).Select(protocol => protocol.ToUpperInvariant()));
            canonical["ports"] = Sorted(Texts(rule["ports"]));
            canonical["port_ranges"] = PortRanges(rule["port_ranges"]);
            canonical["exclude_ports"] = Sorted(Texts(rule["exclude_ports"]));
            canonical["exclude_port_ranges"] = PortRanges(rule["exclude_port_ranges"]);
            canonical["icmp_matches"] = Sorted(Items(rule["icmp_matches"]).Select(CanonicalJson));
            string networkProfile = GuardicoreLabelCriteria.Text(rule["network_profile"]).ToUpperInvariant();
            canonical["network_profile"] = networkProfile.Length > 0 ? networkProfile : kDefaultNetworkProfile;
            canonical["attributes"] = Sorted(rule["attributes"] is JsonObject attributes
                ? attributes.Where(attribute => IsFilled(attribute.Value)).Select(attribute => $"{attribute.Key}={CanonicalJson(attribute.Value)}")
                : []);
            canonical[kScope] = Sorted(Items(rule[kScope]).Select(ReferenceId));
            foreach (string side in SideKeys)
            {
                canonical[side] = CanonicalSide(rule[side]);
            }
            return canonical.ToJsonString();
        }

        private static JsonObject CanonicalSide(JsonNode? side)
        {
            IEnumerable<string> andGroups = Items(side?[kLabels]?[kOrLabels]).Select(group =>
                string.Join("&", Items(group?[kAndLabels]).Select(ReferenceId).Order(StringComparer.Ordinal)));
            IEnumerable<string> otherFields = side is JsonObject fields
                ? fields.Where(field => field.Key != kLabels && field.Key != kSubnets && IsFilled(field.Value)).Select(field => field.Key)
                : [];
            return new JsonObject
            {
                [kLabels] = Sorted(andGroups),
                [kSubnets] = Sorted(Texts(side?[kSubnets])),
                ["other"] = Sorted(otherFields)
            };
        }

        private static JsonArray PortRanges(JsonNode? ranges) => Sorted(Items(ranges).Select(range =>
            $"{GuardicoreLabelCriteria.Text(range?["start"])}-{GuardicoreLabelCriteria.Text(range?["end"])}"));

        /// <summary>A JSON value with the properties of its objects sorted, so that the order of the properties does not matter.</summary>
        private static string CanonicalJson(JsonNode? node) => node switch
        {
            JsonObject obj => "{" + string.Join(",", obj.OrderBy(property => property.Key, StringComparer.Ordinal)
                .Select(property => $"\"{property.Key}\":{CanonicalJson(property.Value)}")) + "}",
            JsonArray array => "[" + string.Join(",", array.Select(CanonicalJson)) + "]",
            null => "null",
            _ => node.ToJsonString()
        };

        /// <summary>The id of a reference (a label, label group, asset or user group): the id itself, or an object with the id.</summary>
        private static string ReferenceId(JsonNode? reference) => reference is JsonObject label ? Id(label) : GuardicoreLabelCriteria.Text(reference);

        private static bool IsFilled(JsonNode? value) => value switch
        {
            null => false,
            JsonArray array => array.Count > 0,
            JsonObject obj => obj.Count > 0,
            _ => GuardicoreLabelCriteria.Text(value).Length > 0
        };

        private static List<JsonNode?> Items(JsonNode? node) => node is JsonArray array ? [.. array] : [];

        private static List<string> Texts(JsonNode? node) => [.. Items(node).Select(GuardicoreLabelCriteria.Text)];

        private static JsonArray Sorted(IEnumerable<string> values) =>
            [.. values.Order(StringComparer.Ordinal).Select(value => (JsonNode)JsonValue.Create(value))];
    }
}
