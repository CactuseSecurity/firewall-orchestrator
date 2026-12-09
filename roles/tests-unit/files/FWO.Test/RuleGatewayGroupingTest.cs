using FWO.Data;
using FWO.Data.Report;
using FWO.Report;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    [Parallelizable]
    internal class RuleGatewayGroupingTest
    {
        // gateways and rulebases have separate id sequences, so the ids are chosen to differ
        private const int kGatewayId = 5;
        private const int kSecondGatewayId = 6;
        private const int kRulebaseId = 21;
        private const int kOtherRulebaseId = 22;

        private static Rule BuildRule(long id, int rulebaseId = kRulebaseId)
        {
            return new Rule { Id = id, Uid = $"rule-{id}", RulebaseId = rulebaseId };
        }

        private static RulebaseLink Link(int gatewayId, int rulebaseId, bool removed = false)
        {
            return new RulebaseLink { GatewayId = gatewayId, NextRulebaseId = rulebaseId, IsInitial = true, Removed = removed ? 99 : null };
        }

        private static ManagementReport Management(int id, int[] rulebaseIds, params DeviceReport[] gateways)
        {
            return new ManagementReport
            {
                Id = id,
                Rulebases = [.. rulebaseIds.Select(rulebaseId => new RulebaseReport { Id = rulebaseId })],
                Devices = gateways
            };
        }

        private static DeviceReport Gateway(int id, params RulebaseLink[] links)
        {
            return new DeviceReport { Id = id, Name = $"gateway {id}", RulebaseLinks = links };
        }

        [Test]
        public void ARuleIsAssignedToTheGatewayLinkingItsRulebaseNotToItsRulebaseId()
        {
            Rule rule = BuildRule(1);
            List<ManagementReport> managements = [Management(1, [kRulebaseId], Gateway(kGatewayId, Link(kGatewayId, kRulebaseId)))];

            RuleGatewayGroups groups = RuleGatewayGrouping.GroupByGateway([rule], managements);

            Assert.That(groups.RulesPerGateway.Keys, Is.EqualTo((List<int>)[kGatewayId]));
            Assert.That(groups.RulesPerGateway[kGatewayId], Is.EqualTo(new List<Rule> { rule }));
            Assert.That(groups.RulesWithoutGateway, Is.Empty);
        }

        [Test]
        public void ARuleOfARulebaseSharedByTwoGatewaysIsAssignedToBoth()
        {
            Rule rule = BuildRule(1);
            List<ManagementReport> managements =
            [
                Management(1, [kRulebaseId], Gateway(kGatewayId, Link(kGatewayId, kRulebaseId)), Gateway(kSecondGatewayId, Link(kSecondGatewayId, kRulebaseId)))
            ];

            RuleGatewayGroups groups = RuleGatewayGrouping.GroupByGateway([rule], managements);

            Assert.That(groups.RulesPerGateway.Keys, Is.EqualTo((List<int>)[kGatewayId, kSecondGatewayId]));
        }

        [Test]
        public void OnlyActiveLinksOfTheGatewayItselfCount()
        {
            // a removed link, and a link listed below a gateway but belonging to another gateway, do not make it use the rulebase
            List<ManagementReport> managements =
            [
                Management(1, [kRulebaseId],
                    Gateway(kGatewayId, Link(kGatewayId, kRulebaseId, removed: true)),
                    Gateway(kSecondGatewayId, Link(kGatewayId, kRulebaseId)))
            ];

            RuleGatewayGroups groups = RuleGatewayGrouping.GroupByGateway([BuildRule(1)], managements);

            Assert.That(groups.RulesPerGateway, Is.Empty);
            Assert.That(groups.RulesWithoutGateway.Select(rule => rule.Id), Is.EqualTo((List<long>)[1]));
        }

        [Test]
        public void OnlyGatewaysOfTheManagementHoldingTheRulebaseAreConsidered()
        {
            List<ManagementReport> managements =
            [
                Management(1, [kRulebaseId], Gateway(kGatewayId, Link(kGatewayId, kRulebaseId))),
                Management(2, [kOtherRulebaseId], Gateway(kSecondGatewayId, Link(kSecondGatewayId, kRulebaseId)))
            ];

            RuleGatewayGroups groups = RuleGatewayGrouping.GroupByGateway([BuildRule(1)], managements);

            Assert.That(groups.RulesPerGateway.Keys, Is.EqualTo((List<int>)[kGatewayId]));
        }

        [Test]
        public void RulesAreGroupedPerGatewayAndListedOnlyOnce()
        {
            Rule first = BuildRule(1);
            Rule second = BuildRule(2, kOtherRulebaseId);
            Rule unlinked = BuildRule(3, 30);
            List<ManagementReport> managements =
            [
                Management(1, [kRulebaseId, kOtherRulebaseId, 30],
                    Gateway(kGatewayId, Link(kGatewayId, kRulebaseId), Link(kGatewayId, kOtherRulebaseId)),
                    Gateway(kSecondGatewayId, Link(kSecondGatewayId, kOtherRulebaseId)))
            ];

            RuleGatewayGroups groups = RuleGatewayGrouping.GroupByGateway([first, second, first, unlinked], managements);

            Assert.That(groups.RulesPerGateway[kGatewayId], Is.EqualTo(new List<Rule> { first, second }));
            Assert.That(groups.RulesPerGateway[kSecondGatewayId], Is.EqualTo(new List<Rule> { second }));
            Assert.That(groups.RulesWithoutGateway, Is.EqualTo(new List<Rule> { unlinked }));
        }

        [Test]
        public void WithoutReportDataNoRuleHasAGateway()
        {
            RuleGatewayGroups groups = RuleGatewayGrouping.GroupByGateway([BuildRule(1)], []);

            Assert.That(groups.RulesPerGateway, Is.Empty);
            Assert.That(groups.RulesWithoutGateway, Has.Count.EqualTo(1));
        }


        [Test]
        public void ExcludeGateways_KeepsRulesOfOtherGatewaysAndListsRulesOnExcludedGatewaysOnly()
        {
            Rule sharedRule = BuildRule(1);
            Rule excludedOnlyRule = BuildRule(2);
            Rule keptRule = BuildRule(3);
            Rule ruleWithoutGateway = BuildRule(4);
            RuleGatewayGroups groups = new(new Dictionary<int, List<Rule>>
            {
                { kGatewayId, [sharedRule, excludedOnlyRule] },
                { kSecondGatewayId, [sharedRule, keptRule] }
            }, [ruleWithoutGateway]);
            HashSet<int> excluded = [kGatewayId];

            RuleGatewayExclusion exclusion = RuleGatewayGrouping.ExcludeGateways(groups, excluded);

            Assert.Multiple(() =>
            {
                Assert.That(exclusion.Groups.RulesPerGateway.Keys, Is.EqualTo((List<int>)[kSecondGatewayId]));
                Assert.That(exclusion.Groups.RulesPerGateway[kSecondGatewayId], Is.EqualTo(new List<Rule> { sharedRule, keptRule }));
                Assert.That(exclusion.Groups.RulesWithoutGateway, Is.EqualTo(new List<Rule> { ruleWithoutGateway }));
                Assert.That(exclusion.RulesOnExcludedGatewaysOnly, Is.EqualTo(new List<Rule> { excludedOnlyRule }),
                    "a rule also active on another gateway is deleted there");
            });
        }

        [Test]
        public void ExcludeGateways_RuleOnSeveralExcludedGateways_IsListedOnceInItsOrder()
        {
            Rule sharedRule = BuildRule(1);
            Rule firstOnlyRule = BuildRule(2);
            Rule secondOnlyRule = BuildRule(3);
            RuleGatewayGroups groups = new(new Dictionary<int, List<Rule>>
            {
                { kGatewayId, [firstOnlyRule, sharedRule] },
                { kSecondGatewayId, [sharedRule, secondOnlyRule] }
            }, []);
            HashSet<int> excluded = [kGatewayId, kSecondGatewayId];

            RuleGatewayExclusion exclusion = RuleGatewayGrouping.ExcludeGateways(groups, excluded);

            Assert.Multiple(() =>
            {
                Assert.That(exclusion.Groups.RulesPerGateway, Is.Empty);
                Assert.That(exclusion.RulesOnExcludedGatewaysOnly, Is.EqualTo(new List<Rule> { firstOnlyRule, sharedRule, secondOnlyRule }));
            });
        }

        [Test]
        public void ExcludeGateways_WithoutExcludedGateways_KeepsEverything()
        {
            Rule rule = BuildRule(1);
            RuleGatewayGroups groups = new(new Dictionary<int, List<Rule>> { { kGatewayId, [rule] } }, []);
            HashSet<int> none = [];

            RuleGatewayExclusion exclusion = RuleGatewayGrouping.ExcludeGateways(groups, none);

            Assert.Multiple(() =>
            {
                Assert.That(exclusion.Groups.RulesPerGateway[kGatewayId], Is.EqualTo(new List<Rule> { rule }));
                Assert.That(exclusion.RulesOnExcludedGatewaysOnly, Is.Empty);
            });
        }
    }
}
