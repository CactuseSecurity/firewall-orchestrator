using FWO.Data;
using FWO.Data.Flow;

namespace FWO.Services.Flow
{
    /// <summary>
    /// Collects, per management, which objects keep which rules out of the flow data, and turns this into log lines,
    /// the description of the flow sync alert, and the rows stored for Settings > Flow.
    /// The aggregate skip count alone does not tell an admin what to map; this report names the objects, most
    /// blocking first. Objects without flow object that no rule uses yet are stored as well if they can be mapped, with
    /// no blocked rules, because future rules and flow requests need them; log lines and alert only count the blocking
    /// objects.
    /// </summary>
    internal sealed class FlowSyncSkipReport
    {
        internal const int kMaxReportedCauses = 20;
        internal const int kMaxExampleRules = 3;
        internal const int kMaxAlertCauses = 5;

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
            List<FlowSyncSkipCause> distinctCauses = [.. causes.Distinct()];
            foreach (var cause in distinctCauses)
            {
                if (!entries.TryGetValue(cause, out var entry))
                {
                    entry = new CauseEntry(cause);
                    entries.Add(cause, entry);
                }
                entry.RuleIds.Add(rule.Id);
                if (distinctCauses.Count == 1)
                {
                    entry.SoleBlockerRuleCount++;
                }
                if (entry.ExampleRules.Count < kMaxExampleRules)
                {
                    entry.ExampleRules.Add(ruleLabel);
                }
            }
        }

        /// <summary>
        /// Records an object that has no flow object, whether rules use it or not, so that an admin can map it before
        /// rules or flow requests need it. Only objects that can be mapped are recorded this way: the others (e.g. empty
        /// groups, or application objects that Check Point imports as service groups containing only themselves) are
        /// numerous and nothing can be done about them; they are listed only while they block rules. An object already
        /// recorded with blocked rules stays as it is; causes without an object are ignored.
        /// </summary>
        public void AddUnmappedObject(FlowSyncSkipCause cause)
        {
            if (cause.HasObject && FlowSyncSkipCauseEntry.IsMappableReason(cause.Reason) && !entries.ContainsKey(cause))
            {
                entries.Add(cause, new CauseEntry(cause));
            }
        }

        /// <summary>
        /// Builds the log lines for the report: a summary line, then one line per object (most blocked rules first, at
        /// most <see cref="kMaxReportedCauses"/>), and a closing line if more objects were found. Empty if no rule was skipped.
        /// </summary>
        public List<string> BuildLogLines(int mgmId)
        {
            if (SkippedRuleCount == 0)
            {
                return [];
            }

            List<CauseEntry> orderedEntries = GetBlockingEntries();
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
        /// Builds the description of the flow sync alert: the management, the number of skipped rules and blocking
        /// objects, and the objects blocking the most rules (at most <see cref="kMaxAlertCauses"/>) by name with their
        /// rule counts. The text only depends on the management name, the skipped rules and their objects, so an
        /// unchanged situation gives the same text in every sync. Empty if no rule was skipped.
        /// </summary>
        /// <param name="managementName">Name of the management, shown because the alert pages list only its id.</param>
        public string BuildAlertDescription(string managementName)
        {
            if (SkippedRuleCount == 0)
            {
                return "";
            }

            List<CauseEntry> orderedEntries = GetBlockingEntries();
            string objectCount = orderedEntries.Count == 1 ? "1 object" : $"{orderedEntries.Count} objects";
            IEnumerable<string> shownEntries = orderedEntries
                .Take(kMaxAlertCauses)
                .Select(entry => $"{DescribeObjectShort(entry.Cause)} ({DescribeRuleCount(entry.RuleCount)})");
            return $"{DescribeRuleCount(SkippedRuleCount)} of management \"{managementName}\" cannot be added to the flow data, " +
                $"blocked by {objectCount}. Most blocking: {string.Join(", ", shownEntries)}. " +
                "Settings > Flow lists all of them under Network Objects, Service Objects and Time Objects.";
        }

        /// <summary>
        /// Builds the rows stored in flow.sync_skip_cause for the management, one per object without flow object with
        /// its blocked rules (none for an object no rule uses). Causes without an object (empty rule field, unknown)
        /// cannot be stored and are left out.
        /// </summary>
        /// <param name="mgmId">Management of the blocked rules.</param>
        public List<FlowSyncSkipCauseInsert> BuildSkipCauseInserts(int mgmId)
        {
            List<FlowSyncSkipCauseInsert> inserts = [];
            foreach (CauseEntry entry in GetOrderedEntries().Where(entry => entry.Cause.HasObject))
            {
                FlowSyncSkipCauseInsert insert = new()
                {
                    ManagementId = mgmId,
                    Reason = entry.Cause.Reason.ToString(),
                    BlockedRuleCount = entry.RuleCount,
                    SoleBlockerRuleCount = entry.SoleBlockerRuleCount,
                    Rules = new FlowSyncSkipCauseRuleData { Data = [.. entry.RuleIds.Select(ruleId => new FlowSyncSkipCauseRuleInsert { RuleId = ruleId })] }
                };
                if (!TrySetObjectId(insert, entry.Cause))
                {
                    continue;
                }
                inserts.Add(insert);
            }
            return inserts;
        }

        /// <summary>
        /// Sets the object column that matches the kind of the cause. Returns false for an unknown kind.
        /// </summary>
        private static bool TrySetObjectId(FlowSyncSkipCauseInsert insert, FlowSyncSkipCause cause)
        {
            switch (cause.ObjectKind)
            {
                case FlowSyncSkipCauseFinder.kKindService:
                case FlowSyncSkipCauseFinder.kKindServiceGroup:
                    insert.ServiceId = cause.ObjectId;
                    return true;
                case FlowSyncSkipCauseFinder.kKindNetworkObject:
                case FlowSyncSkipCauseFinder.kKindNetworkGroup:
                    insert.NetworkObjectId = cause.ObjectId;
                    return true;
                case FlowSyncSkipCauseFinder.kKindTimeObject:
                    insert.TimeObjectId = cause.ObjectId;
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// Returns the entries that block at least one rule, the most blocked rules first.
        /// </summary>
        private List<CauseEntry> GetBlockingEntries()
        {
            return [.. GetOrderedEntries().Where(entry => entry.RuleCount > 0)];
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
        /// Describes the object of a cause by kind, database id, uid and protocol for the middleware log.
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
        /// Describes the object of a cause by kind and name for the alert, where admins find it in Settings > Flow.
        /// </summary>
        private static string DescribeObjectShort(FlowSyncSkipCause cause)
        {
            if (cause.Reason == FlowSyncSkipReason.Unknown)
            {
                return "an unknown object";
            }
            if (cause.Reason == FlowSyncSkipReason.RuleFieldEmpty)
            {
                return $"the empty rule {cause.ObjectKind}";
            }
            return $"{cause.ObjectKind} \"{cause.ObjectName}\"";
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
        /// Collects the rules blocked by one cause, how many of them only this cause blocks, and a few examples.
        /// </summary>
        private sealed class CauseEntry(FlowSyncSkipCause cause)
        {
            public FlowSyncSkipCause Cause { get; } = cause;
            public List<long> RuleIds { get; } = [];
            public int RuleCount => RuleIds.Count;
            public int SoleBlockerRuleCount { get; set; }
            public List<string> ExampleRules { get; } = [];
        }
    }
}
