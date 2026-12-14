using FWO.Data;
using FWO.Data.Report;

namespace FWO.Report
{
    /// <summary>
    /// Rules of a report grouped by the gateways they are active on, and the rules that are active on none of them.
    /// </summary>
    /// <param name="RulesPerGateway">Rules per gateway id, in the order the gateways appear in the report.</param>
    /// <param name="RulesWithoutGateway">Rules whose rulebase is not linked to any gateway of the report.</param>
    public sealed record RuleGatewayGroups(Dictionary<int, List<Rule>> RulesPerGateway, List<Rule> RulesWithoutGateway);

    /// <summary>
    /// Rule groups without the excluded gateways, and the rules that were active on excluded gateways only.
    /// </summary>
    /// <param name="Groups">The groups of the gateways that were not excluded.</param>
    /// <param name="RulesOnExcludedGatewaysOnly">Rules that are active on no gateway besides the excluded ones.</param>
    public sealed record RuleGatewayExclusion(RuleGatewayGroups Groups, List<Rule> RulesOnExcludedGatewaysOnly);

    /// <summary>
    /// Assigns rules to the gateways that use them. A rule belongs to its rulebase, and one rulebase can be linked to
    /// several gateways, so a rule may be assigned to more than one gateway.
    /// </summary>
    public static class RuleGatewayGrouping
    {
        /// <summary>
        /// Groups the rules by every gateway of their management whose active rulebase links reach the rule's rulebase.
        /// </summary>
        /// <param name="rules">Rules to group, e.g. the rules selected for a delete ticket.</param>
        /// <param name="managements">Report data holding the gateways with their rulebase links and the rulebases.</param>
        /// <returns>The rules per gateway id and the rules that reach no gateway.</returns>
        public static RuleGatewayGroups GroupByGateway(IEnumerable<Rule> rules, IEnumerable<ManagementReport> managements)
        {
            List<ManagementReport> managementList = [.. managements];
            Dictionary<int, List<Rule>> rulesPerGateway = [];
            List<Rule> rulesWithoutGateway = [];

            foreach (Rule rule in rules)
            {
                List<DeviceReport> gateways = GetGatewaysOfRule(rule, managementList);
                if (gateways.Count == 0)
                {
                    rulesWithoutGateway.Add(rule);
                    continue;
                }
                foreach (DeviceReport gateway in gateways)
                {
                    if (!rulesPerGateway.TryGetValue(gateway.Id, out List<Rule>? gatewayRules))
                    {
                        gatewayRules = [];
                        rulesPerGateway.Add(gateway.Id, gatewayRules);
                    }
                    if (!gatewayRules.Contains(rule))
                    {
                        gatewayRules.Add(rule);
                    }
                }
            }

            return new RuleGatewayGroups(rulesPerGateway, rulesWithoutGateway);
        }

        /// <summary>
        /// Removes gateways from grouped rules, e.g. the gateways left out of all workflows, which get no ticket. A rule
        /// that is also active on another gateway stays with that gateway.
        /// </summary>
        /// <param name="groups">Rules grouped by gateway.</param>
        /// <param name="excludedGatewayIds">Gateways to remove.</param>
        /// <returns>The remaining groups and the rules that were active on removed gateways only.</returns>
        public static RuleGatewayExclusion ExcludeGateways(RuleGatewayGroups groups, IReadOnlySet<int> excludedGatewayIds)
        {
            // the same rule object is grouped to every gateway of its rulebase, so the rules are compared by reference
            Dictionary<int, List<Rule>> keptRulesPerGateway = [];
            List<Rule> excludedRules = [];
            HashSet<Rule> excludedRuleSet = new(ReferenceEqualityComparer.Instance);
            foreach ((int gatewayId, List<Rule> rules) in groups.RulesPerGateway)
            {
                if (excludedGatewayIds.Contains(gatewayId))
                {
                    foreach (Rule rule in rules)
                    {
                        bool firstOccurrence = excludedRuleSet.Add(rule);
                        if (firstOccurrence)
                        {
                            excludedRules.Add(rule);
                        }
                    }
                }
                else
                {
                    keptRulesPerGateway.Add(gatewayId, rules);
                }
            }
            HashSet<Rule> keptRules = new(keptRulesPerGateway.Values.SelectMany(rules => rules), ReferenceEqualityComparer.Instance);
            List<Rule> rulesOnExcludedGatewaysOnly = [.. excludedRules.Where(rule => !keptRules.Contains(rule))];
            return new RuleGatewayExclusion(new RuleGatewayGroups(keptRulesPerGateway, groups.RulesWithoutGateway), rulesOnExcludedGatewaysOnly);
        }

        /// <summary>
        /// Returns the gateways of the managements holding the rule's rulebase that are linked to that rulebase.
        /// </summary>
        private static List<DeviceReport> GetGatewaysOfRule(Rule rule, List<ManagementReport> managements)
        {
            return [.. managements
                .Where(management => management.Rulebases.Any(rulebase => rulebase.Id == rule.RulebaseId))
                .SelectMany(management => management.Devices)
                .Where(gateway => gateway.IsLinked(rule))
                .DistinctBy(gateway => gateway.Id)];
        }
    }
}
