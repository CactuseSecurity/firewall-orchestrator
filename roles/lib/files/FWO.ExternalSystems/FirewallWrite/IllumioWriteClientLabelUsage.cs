using System.Text.Json.Nodes;

namespace FWO.ExternalSystems.FirewallWrite
{
    /// <summary>
    /// Which labels the rule sets and rules of an Illumio PCE use: as scope or actor, also as excluded one or within a label
    /// group. Labels are only taken off workloads if no rule set or rule uses them any more, as it would no longer apply to
    /// these workloads at once (labels have no draft).
    /// </summary>
    public partial class IllumioWriteClient
    {
        private const string kActiveLabelGroupsPath = "/sec_policy/active/label_groups";
        private const string kDraftLabelGroupsPath = "/sec_policy/draft/label_groups";
        private const string kLabelGroupsDescription = "the label groups";
        private const string kLabelGroupField = "label_group";
        private const string kSubGroupsField = "sub_groups";

        /// <summary>The fields of a rule that name its actors: the sides of allow and deny rules, and the actors of iptables rules.</summary>
        private static readonly IReadOnlyList<string> RuleActorFields = new List<string> { "consumers", "providers", "actors" }.AsReadOnly();

        /// <summary>
        /// The hrefs of the labels that rule sets and rules use in the active policy, which is enforced, or in the draft policy
        /// without what is pending deletion there. Disabled rule sets and rules count as well, as they can be enabled again.
        /// </summary>
        /// <exception cref="FirewallWriteException">Thrown if the rule sets or label groups cannot be read.</exception>
        private async Task<HashSet<string>> LabelsUsedByRuleSets(RenderedFirewallRequest request)
        {
            HashSet<string> labels = await LabelsUsedByRuleSets(request, kActiveRuleSetsPath, kActiveRuleSetsDescription, kActiveLabelGroupsPath);
            labels.UnionWith(await LabelsUsedByRuleSets(request, IllumioWriteDefaults.kRuleSetsPath, kRuleSetsDescription, kDraftLabelGroupsPath));
            return labels;
        }

        /// <summary>The labels used in one policy (active or draft); its label groups are only read if one is used.</summary>
        private async Task<HashSet<string>> LabelsUsedByRuleSets(RenderedFirewallRequest request, string ruleSetsPath, string ruleSetsDescription, string labelGroupsPath)
        {
            List<JsonObject> ruleSets = await ReadCollection(request, orgPath + ruleSetsPath, [], ruleSetsDescription);
            List<JsonObject> actors = [.. ruleSets.SelectMany(LiveActors)];
            HashSet<string> labels = [.. actors.Select(actor => Text(actor[kLabelField]?[kHrefField])).Where(href => href.Length > 0)];
            HashSet<string> labelGroups = [.. actors.Select(actor => Text(actor[kLabelGroupField]?[kHrefField])).Where(href => href.Length > 0)];
            if (labelGroups.Count > 0)
            {
                labels.UnionWith(LabelsOfGroups(labelGroups, await ReadCollection(request, orgPath + labelGroupsPath, [], kLabelGroupsDescription)));
            }
            return labels;
        }

        /// <summary>The scope entries of a rule set and the actors of its rules of any kind, without what is pending deletion.</summary>
        private static List<JsonObject> LiveActors(JsonObject ruleSet)
        {
            string updateType = UpdateType(ruleSet);
            if (updateType == kUpdateTypeDelete)
            {
                return [];
            }
            IEnumerable<JsonObject> scopeEntries = (ruleSet[kScopesField] as JsonArray ?? []).OfType<JsonArray>().SelectMany(scope => scope.OfType<JsonObject>());
            IEnumerable<JsonObject> rules = RuleCollections.SelectMany(collection => LiveEntries(ruleSet, collection, updateType));
            IEnumerable<JsonObject> ruleActors = rules.SelectMany(rule => RuleActorFields.SelectMany(field => (rule[field] as JsonArray ?? []).OfType<JsonObject>()));
            return [.. scopeEntries, .. ruleActors];
        }

        /// <summary>The labels of label groups and of the groups nested in them; each group is expanded once, also in a cycle.</summary>
        private static HashSet<string> LabelsOfGroups(HashSet<string> usedGroups, List<JsonObject> labelGroups)
        {
            Dictionary<string, JsonObject> groupsByHref = labelGroups.DistinctBy(group => Text(group[kHrefField]), StringComparer.Ordinal)
                .ToDictionary(group => Text(group[kHrefField]), StringComparer.Ordinal);
            HashSet<string> labels = [];
            HashSet<string> visited = [.. usedGroups];
            Queue<string> open = new(usedGroups);
            while (open.TryDequeue(out string? href))
            {
                if (groupsByHref.TryGetValue(href, out JsonObject? group))
                {
                    labels.UnionWith(HrefsOf(group[kLabelsField]));
                    foreach (string subGroup in HrefsOf(group[kSubGroupsField]).Where(visited.Add))
                    {
                        open.Enqueue(subGroup);
                    }
                }
            }
            return labels;
        }

        private static List<string> HrefsOf(JsonNode? objects) =>
            [.. (objects as JsonArray ?? []).OfType<JsonObject>().Select(item => Text(item[kHrefField])).Where(href => href.Length > 0)];
    }
}
