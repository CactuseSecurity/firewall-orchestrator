using FWO.Data;

namespace FWO.Services
{
    /// <summary>
    /// Collects, per management, which objects keep which rules out of the flow data, and turns this into log lines
    /// and the description of a monitoring log entry.
    /// The aggregate skip count alone does not tell an admin what to map; this report names the objects, most
    /// blocking first, with a few example rules and the place where they can be mapped manually.
    /// </summary>
    internal sealed class FlowSyncSkipReport
    {
        internal const int kMaxReportedCauses = 20;
        internal const int kMaxExampleRules = 3;
        internal const int kMaxMonitoringCauses = 5;

        private readonly Dictionary<FlowSyncSkipCause, CauseEntry> entries = [];

        /// <summary>
        /// Number of rules added to the report.
        /// </summary>
        public int SkippedRuleCount { get; private set; }

        /// <summary>
        /// Records a skipped rule and the objects that caused the skip.
        /// </summary>
        public void AddSkippedRule(Rule rule, IEnumerable<FlowSyncSkipCause> causes)
        {
            SkippedRuleCount++;
            string ruleLabel = DescribeRule(rule);
            foreach (var cause in causes.Distinct())
            {
                if (!entries.TryGetValue(cause, out var entry))
                {
                    entry = new CauseEntry(cause);
                    entries.Add(cause, entry);
                }
                entry.RuleCount++;
                if (entry.ExampleRules.Count < kMaxExampleRules)
                {
                    entry.ExampleRules.Add(ruleLabel);
                }
            }
        }

        /// <summary>
        /// Builds the log lines for the report: a header, one line per object (most blocked rules first, at most
        /// <see cref="kMaxReportedCauses"/>), and a closing line if more objects were found. Empty if no rule was skipped.
        /// </summary>
        public List<string> BuildLogLines(int mgmId)
        {
            if (SkippedRuleCount == 0)
            {
                return [];
            }

            List<CauseEntry> orderedEntries = GetOrderedEntries();
            int shownCount = Math.Min(orderedEntries.Count, kMaxReportedCauses);

            List<string> lines =
            [
                $"Objects that keep {SkippedRuleCount} rules of management {mgmId} out of the flow data " +
                $"(showing {shownCount} of {orderedEntries.Count}; a rule can be blocked by more than one object):"
            ];
            lines.AddRange(orderedEntries.Take(shownCount).Select(DescribeEntry));
            if (orderedEntries.Count > shownCount)
            {
                int hiddenRuleCount = orderedEntries.Skip(shownCount).Sum(entry => entry.RuleCount);
                lines.Add($"{orderedEntries.Count - shownCount} more objects of management {mgmId} not shown, blocking {hiddenRuleCount} rule references.");
            }
            return lines;
        }

        /// <summary>
        /// Builds the description of the monitoring log entry: the number of skipped rules and the objects blocking the
        /// most rules (at most <see cref="kMaxMonitoringCauses"/>), without example rules. The text only depends on the
        /// skipped rules and their objects, so an unchanged situation gives the same text in every sync.
        /// Empty if no rule was skipped.
        /// </summary>
        public string BuildMonitoringDescription()
        {
            if (SkippedRuleCount == 0)
            {
                return "";
            }

            List<CauseEntry> orderedEntries = GetOrderedEntries();
            IEnumerable<string> shownEntries = orderedEntries
                .Take(kMaxMonitoringCauses)
                .Select(entry => $"{DescribeObject(entry.Cause)} blocks {DescribeRuleCount(entry.RuleCount)}: {DescribeReason(entry.Cause)}");
            string description = $"{DescribeRuleCount(SkippedRuleCount)} of this management cannot be added to the flow data. " +
                $"Objects blocking the most rules: {string.Join(" ", shownEntries)}";
            if (orderedEntries.Count > kMaxMonitoringCauses)
            {
                description += $" {orderedEntries.Count - kMaxMonitoringCauses} more objects are listed in the middleware log.";
            }
            return description;
        }

        /// <summary>
        /// Returns the entries with the most blocked rules first, in a stable order.
        /// </summary>
        private List<CauseEntry> GetOrderedEntries()
        {
            return [.. entries.Values
                .OrderByDescending(entry => entry.RuleCount)
                .ThenBy(entry => entry.Cause.ObjectKind, StringComparer.Ordinal)
                .ThenBy(entry => entry.Cause.ObjectName, StringComparer.Ordinal)
                .ThenBy(entry => entry.Cause.ObjectId)];
        }

        /// <summary>
        /// Describes one object, how many rules it blocks, and what can be done about it.
        /// </summary>
        private static string DescribeEntry(CauseEntry entry)
        {
            string examples = string.Join(", ", entry.ExampleRules);
            if (entry.RuleCount > entry.ExampleRules.Count)
            {
                examples += ", ...";
            }
            return $"{DescribeObject(entry.Cause)} blocks {DescribeRuleCount(entry.RuleCount)} ({examples}): {DescribeReason(entry.Cause)}";
        }

        /// <summary>
        /// Returns the number of rules with the matching singular or plural noun.
        /// </summary>
        private static string DescribeRuleCount(int ruleCount)
        {
            return ruleCount == 1 ? "1 rule" : $"{ruleCount} rules";
        }

        /// <summary>
        /// Describes the object of a cause by kind, name, id and uid.
        /// </summary>
        private static string DescribeObject(FlowSyncSkipCause cause)
        {
            if (cause.Reason == FlowSyncSkipReason.Unknown)
            {
                return "An unknown object";
            }
            if (cause.Reason == FlowSyncSkipReason.RuleFieldEmpty)
            {
                return $"The rule {cause.ObjectKind}";
            }
            string protocol = string.IsNullOrEmpty(cause.Protocol) ? "" : $", protocol {cause.Protocol}";
            return $"{Capitalize(cause.ObjectKind)} \"{cause.ObjectName}\" (id {cause.ObjectId}, uid \"{cause.ObjectUid}\"{protocol})";
        }

        /// <summary>
        /// Explains the reason of a cause and where the object can be mapped manually, if it can.
        /// </summary>
        private static string DescribeReason(FlowSyncSkipCause cause)
        {
            return cause.Reason switch
            {
                FlowSyncSkipReason.ServiceWithoutProtocol => "has no IP protocol, so it cannot be mapped to a flow service object.",
                FlowSyncSkipReason.ServiceWithoutPorts => "has a protocol but no ports and is not mapped; map it to a custom flow service object under Settings > Flow > Service Objects.",
                FlowSyncSkipReason.NetworkObjectWithoutIp => "has no IP address and is not mapped; map it to a custom flow network object under Settings > Flow > Network Objects.",
                FlowSyncSkipReason.TimeObjectWithoutTimes => "has neither start nor end time and is not mapped; map it to a custom flow time object under Settings > Flow > Time Objects.",
                FlowSyncSkipReason.GroupWithoutMembers => "has no members that can be used in the flow data.",
                FlowSyncSkipReason.GroupNotInFlow => "has no flow group, although all of its members resolve; see the group messages of this sync.",
                FlowSyncSkipReason.RuleFieldEmpty => "is empty.",
                _ => "the object that blocks the rule could not be determined."
            };
        }

        /// <summary>
        /// Describes a rule by its uid, or by its id if it has no uid.
        /// </summary>
        private static string DescribeRule(Rule rule)
        {
            return string.IsNullOrWhiteSpace(rule.Uid) ? $"rule id {rule.Id}" : $"rule uid \"{rule.Uid}\"";
        }

        /// <summary>
        /// Returns the text with an upper case first letter.
        /// </summary>
        private static string Capitalize(string text)
        {
            return text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];
        }

        /// <summary>
        /// Counts the rules blocked by one cause and keeps a few of them as examples.
        /// </summary>
        private sealed class CauseEntry(FlowSyncSkipCause cause)
        {
            public FlowSyncSkipCause Cause { get; } = cause;
            public int RuleCount { get; set; }
            public List<string> ExampleRules { get; } = [];
        }
    }
}
