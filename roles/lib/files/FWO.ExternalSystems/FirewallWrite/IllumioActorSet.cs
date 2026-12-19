using System.Text.Json.Nodes;
using FWO.Data.Labelling;

namespace FWO.ExternalSystems.FirewallWrite
{
    /// <summary>
    /// One side of one Illumio rule, as an actor list of the PCE can express it: either IP lists by name (which the PCE
    /// ORs), or labels by key and value, which the PCE ORs within a key and ANDs across keys. A label-based connection side
    /// (an OR of AND-groups) therefore becomes several actor sets, and a connection one rule per combination of the actor
    /// sets of its sides (see <see cref="LabelRuleStepPlanner"/>). The App label the rule set is scoped to is no actor:
    /// the scope implies it, and an AND-group of only that label stands for all workloads of the scope ("ams").
    /// </summary>
    public sealed class IllumioActorSet
    {
        private const string kIpListActor = "ip_list";
        private const string kLabelActor = "label";
        private const string kActorsActor = "actors";
        private const string kAllWorkloads = "ams";
        private const string kNameField = "name";
        private const string kKeyField = "key";
        private const string kValueField = "value";

        private readonly List<string> ipLists = [];
        private readonly SortedDictionary<string, SortedSet<string>> labels = new(StringComparer.Ordinal);
        private readonly List<string> groupNames = [];

        private IllumioActorSet(bool inScope)
        {
            InScope = inScope;
        }

        /// <summary>Whether the actors are an AND-group with the App label of the scope, which lies in the scope of the rule set.</summary>
        public bool InScope { get; }

        /// <summary>
        /// Whether a rule with these actors as consumers has to be an extra-scope rule (unscoped consumers): an AND-group
        /// without the App label of the scope, which an intra-scope rule would narrow down to the scope. IP lists are not
        /// restricted by the scope (as the importer reads rules, verified with the policy check of the PCE, #5937).
        /// </summary>
        public bool NeedsUnscopedConsumers => !IsIpLists && !InScope;

        /// <summary>Whether the actors are IP lists rather than labels.</summary>
        public bool IsIpLists => ipLists.Count > 0;

        /// <summary>The AND-groups (or the IP lists) the actor set stands for, as named in messages.</summary>
        public string Description => string.Join(" | ", groupNames);

        /// <summary>The actor set of IP lists by name.</summary>
        public static IllumioActorSet OfIpLists(List<string> names)
        {
            IllumioActorSet set = new(false);
            set.ipLists.AddRange(names.Distinct(StringComparer.Ordinal));
            set.groupNames.AddRange(set.ipLists);
            return set;
        }

        /// <summary>
        /// The actor set of an AND-group of labels ("key: value"); the App label of the scope is left out and puts the set
        /// in the scope.
        /// </summary>
        /// <exception cref="FirewallWriteException">Thrown for a label name without key and value, and for an AND-group with two
        /// labels of the same key, which the PCE would OR.</exception>
        public static IllumioActorSet OfLabels(string groupName, List<string> labelNames, DynamicIpLabel scope, string messagePrefix)
        {
            ArgumentNullException.ThrowIfNull(labelNames);
            ArgumentNullException.ThrowIfNull(scope);
            List<DynamicIpLabel> groupLabels = [.. labelNames.Select(name => DynamicIpLabel.FromName(name)
                ?? throw new FirewallWriteException(FirewallWriteErrorKind.InvalidTaskData, $"{messagePrefix}: '{name}' of '{groupName}' is no label \"key: value\"."))];
            string? doubleKey = groupLabels.GroupBy(label => label.Key, StringComparer.Ordinal).FirstOrDefault(sameKey => sameKey.Count() > 1)?.Key;
            if (doubleKey != null)
            {
                throw new FirewallWriteException(FirewallWriteErrorKind.Unsupported, $"{messagePrefix}: the label group '{groupName}' requires two " +
                    $"labels of the key '{doubleKey}' at once, which an Illumio rule cannot express (it allows either of them); implement the task manually.");
            }
            IllumioActorSet set = new(groupLabels.Contains(scope));
            foreach (DynamicIpLabel label in groupLabels.Where(label => label != scope))
            {
                set.labels[label.Key] = new SortedSet<string>(StringComparer.Ordinal) { label.Value };
            }
            set.groupNames.Add(groupName);
            return set;
        }

        /// <summary>
        /// Merges AND-groups that differ in the values of one key only, e.g. "App: A &amp; OS: Linux" and "App: A &amp; OS:
        /// Windows" into one actor set with both OS labels, which the PCE ORs: the merged set allows exactly what the two
        /// allow. Repeats until no two sets can be merged, so that a connection gets as few rules as possible.
        /// </summary>
        public static List<IllumioActorSet> Merged(List<IllumioActorSet> sets)
        {
            ArgumentNullException.ThrowIfNull(sets);
            List<IllumioActorSet> current = [.. sets];
            int count;
            do
            {
                count = current.Count;
                List<IllumioActorSet> merged = [];
                foreach (IllumioActorSet set in current)
                {
                    IllumioActorSet? partner = merged.Find(candidate => candidate.CanMerge(set));
                    if (partner == null)
                    {
                        merged.Add(set);
                    }
                    else
                    {
                        partner.Merge(set);
                    }
                }
                current = merged;
            }
            while (current.Count < count);
            return current;
        }

        /// <summary>
        /// The actor list of the PCE: {"ip_list":{"name":..}} per IP list, {"label":{"key":..,"value":..}} per label (the
        /// write client replaces names, keys and values by hrefs), or {"actors":"ams"} for all workloads of the scope.
        /// </summary>
        public string ToJson()
        {
            JsonArray actors;
            if (IsIpLists)
            {
                actors = [.. ipLists.Select(name => (JsonNode)new JsonObject { [kIpListActor] = new JsonObject { [kNameField] = name } })];
            }
            else if (labels.Count == 0)
            {
                actors = [new JsonObject { [kActorsActor] = kAllWorkloads }];
            }
            else
            {
                actors = [.. labels.SelectMany(entry => entry.Value.Select(value => (JsonNode)new JsonObject
                {
                    [kLabelActor] = new JsonObject { [kKeyField] = entry.Key, [kValueField] = value }
                }))];
            }
            return actors.ToJsonString();
        }

        /// <summary>Whether two label sets of the same scope have the same keys and differ in the values of one key at most.</summary>
        private bool CanMerge(IllumioActorSet other)
        {
            if (IsIpLists || other.IsIpLists || InScope != other.InScope || !labels.Keys.SequenceEqual(other.labels.Keys, StringComparer.Ordinal))
            {
                return false;
            }
            return labels.Count(entry => !entry.Value.SetEquals(other.labels[entry.Key])) <= 1;
        }

        /// <summary>Adds the values of the other set, which differ in one key at most.</summary>
        private void Merge(IllumioActorSet other)
        {
            foreach ((string key, SortedSet<string> values) in other.labels)
            {
                labels[key].UnionWith(values);
            }
            groupNames.AddRange(other.groupNames);
        }
    }
}
