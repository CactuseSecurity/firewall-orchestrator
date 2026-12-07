using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace FWO.Data.Labelling
{
    /// <summary>
    /// Formats the labels of rules for reports and the UI. The labels of a rule side are ORed AND-groups:
    /// the labels within a group are joined by AND, the groups by OR.
    /// </summary>
    public static class RuleLabelFormatter
    {
        /// <summary>
        /// Joins the labels of an AND-group.
        /// </summary>
        public const string kAnd = " AND ";

        /// <summary>
        /// Joins the AND-groups of a side.
        /// </summary>
        public const string kOr = " OR ";

        private const string kLabelSeparator = ", ";

        // names of the network objects an importer builds from labels (see GcNetworkObjectCollector.add_label /
        // add_and_labels of the Guardicore importer): "key: value", for an AND-group the sorted labels joined by " & "
        private const string kLabelObjectAndSeparator = " & ";

        /// <summary>
        /// Formats the labels of a rule side, e.g. "(AppRole: AR1 AND Stage: Prod) OR (AppRole: AR2)".
        /// A single group is not put in brackets. Returns an empty string without labels.
        /// </summary>
        /// <param name="groups">The ORed AND-groups of the side.</param>
        /// <returns>The formatted labels, not encoded.</returns>
        public static string FormatSideLabels(List<Dictionary<string, List<string>>>? groups)
        {
            List<string> formattedGroups = [.. (groups ?? [])
                .Select(group => string.Join(kAnd, FormatLabels(group)))
                .Where(formattedGroup => formattedGroup.Length > 0)];
            if (formattedGroups.Count <= 1)
            {
                return formattedGroups.FirstOrDefault() ?? "";
            }
            return string.Join(kOr, formattedGroups.Select(formattedGroup => $"({formattedGroup})"));
        }

        /// <summary>
        /// Returns the names of the network objects an importer builds from the AND-groups of a rule side, one per group,
        /// e.g. "Stage: Prod" for a single label and "OS: Linux &amp; Stage: Prod" for an AND-group.
        /// </summary>
        /// <param name="groups">The ORed AND-groups of the side.</param>
        /// <returns>The object names, empty without labels.</returns>
        public static HashSet<string> LabelObjectNames(List<Dictionary<string, List<string>>>? groups)
        {
            HashSet<string> names = new(StringComparer.Ordinal);
            foreach (Dictionary<string, List<string>> group in groups ?? [])
            {
                List<string> labels = [.. FormatLabels(group).Distinct()];
                labels.Sort(StringComparer.Ordinal);
                if (labels.Count > 0)
                {
                    names.Add(string.Join(kLabelObjectAndSeparator, labels));
                }
            }
            return names;
        }

        /// <summary>
        /// Formats the labels of a rule as a whole, e.g. "App: APP-1, App: APP-2". Returns an empty string without labels.
        /// </summary>
        /// <param name="labels">The rule-level labels.</param>
        /// <returns>The formatted labels, not encoded.</returns>
        public static string FormatRuleLabels(List<RuleLabelAssignment>? labels)
        {
            return string.Join(kLabelSeparator, FormatLabels(GroupRuleLabels(labels)));
        }

        /// <summary>
        /// Returns the labels of a rule side in the group structure they are stored in, as JSON:
        /// [{"key": "value" | ["value", ...], ...}, ...], or null without labels.
        /// </summary>
        /// <param name="groups">The ORed AND-groups of the side.</param>
        /// <returns>The JSON text.</returns>
        public static string SideLabelsToJson(List<Dictionary<string, List<string>>>? groups)
        {
            return JsonConvert.SerializeObject(groups is { Count: > 0 } ? groups : null, Formatting.None, new RuleLabelsJsonConverter());
        }

        /// <summary>
        /// Returns the rule-level labels as JSON object {"key": "value" | ["value", ...], ...}.
        /// </summary>
        /// <param name="labels">The rule-level labels.</param>
        /// <returns>The JSON text.</returns>
        public static string RuleLabelsToJson(List<RuleLabelAssignment>? labels)
        {
            JObject result = [];
            foreach ((string key, List<string> values) in GroupRuleLabels(labels))
            {
                result[key] = values.Count == 1 ? new JValue(values[0]) : new JArray(values);
            }
            return result.ToString(Formatting.None);
        }

        private static Dictionary<string, List<string>> GroupRuleLabels(List<RuleLabelAssignment>? labels)
        {
            Dictionary<string, List<string>> valuesByKey = [];
            foreach (LabelValue label in (labels ?? []).Select(assignment => assignment.Label))
            {
                if (!valuesByKey.TryGetValue(label.Key.Name, out List<string>? values))
                {
                    values = [];
                    valuesByKey[label.Key.Name] = values;
                }
                if (!values.Contains(label.Value))
                {
                    values.Add(label.Value);
                }
            }
            return valuesByKey;
        }

        private static IEnumerable<string> FormatLabels(Dictionary<string, List<string>> valuesByKey)
        {
            return valuesByKey.SelectMany(label => label.Value.Select(value => $"{label.Key}: {value}"));
        }
    }
}
