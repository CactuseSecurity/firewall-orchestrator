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
