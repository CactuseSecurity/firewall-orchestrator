using FWO.Api.Client.Queries;
using NUnit.Framework;
using NUnit.Framework.Legacy;
using System.Text.RegularExpressions;

namespace FWO.Test
{
    [TestFixture]
    [Parallelizable]
    internal partial class RuleQueriesTest
    {
        [Test]
        public void GetRuleDetailsById_ShouldSelectTypeAndIdForTopLevelSourceObjects()
        {
            string fromBlock = ExtractObjectBlock(
                RuleQueries.getRuleDetailsById,
                "rule_froms(",
                "objgrp_flats(");

            StringAssert.Contains("obj_id", fromBlock);
            StringAssert.Contains("type: stm_obj_typ {", fromBlock);
        }

        [Test]
        public void GetRuleDetailsById_ShouldSelectTypeAndIdForTopLevelDestinationObjects()
        {
            string toBlock = ExtractObjectBlock(
                RuleQueries.getRuleDetailsById,
                "rule_tos(",
                "objgrp_flats(");

            StringAssert.Contains("obj_id", toBlock);
            StringAssert.Contains("type: stm_obj_typ {", toBlock);
        }

        private static readonly List<(string name, string fragments, string labelFragment)> kReportFragmentSets =
        [
            (nameof(RuleQueries.ruleOverviewFragments), RuleQueries.ruleOverviewFragments, "ruleLabelsAtReportTime"),
            (nameof(RuleQueries.ruleDetailsForReportFragments), RuleQueries.ruleDetailsForReportFragments, "ruleLabelsAtReportTime"),
            (nameof(RuleQueries.natRuleOverviewFragments), RuleQueries.natRuleOverviewFragments, "ruleLabelsAtReportTime"),
            (nameof(RuleQueries.ruleOverviewForChangeReportFragments), RuleQueries.ruleOverviewForChangeReportFragments, "ruleLabelsAfterChange"),
            (nameof(RuleQueries.ruleDetailsForChangeReportFragments), RuleQueries.ruleDetailsForChangeReportFragments, "ruleLabelsBeforeChange"),
            (nameof(RecertQueries.ruleOpenRecertFragments), RecertQueries.ruleOpenRecertFragments, "ruleLabelsAtReportTime")
        ];

        /// <summary>
        /// Rule reports load the labels of the rules, and every fragment a report fragment set spreads is defined in it.
        /// </summary>
        [Test]
        public void ReportFragments_LoadRuleLabelsAndDefineEverySpreadFragment()
        {
            Assert.Multiple(() =>
            {
                foreach ((string name, string fragments, string labelFragment) in kReportFragmentSets)
                {
                    HashSet<string> defined = [.. FragmentDefinitionRegex().Matches(fragments).Select(match => match.Groups[1].Value)];
                    List<string> spread = [.. FragmentSpreadRegex().Matches(fragments).Select(match => match.Groups[1].Value).Distinct()];
                    Assert.That(spread, Does.Contain(labelFragment), name);
                    Assert.That(spread.Where(fragment => !defined.Contains(fragment)), Is.Empty, name);
                }
            });
        }

        private static readonly List<string> kImportIdBounds = ["end", "start"];

        private static readonly List<(string name, string query)> kCompleteQueriesWithReportLabels =
        [
            (nameof(RuleQueries.getRuleOverview), RuleQueries.getRuleOverview),
            (nameof(RuleQueries.getModelledRulesByManagementName), RuleQueries.getModelledRulesByManagementName),
            (nameof(RuleQueries.getModelledRulesByManagementComment), RuleQueries.getModelledRulesByManagementComment),
            (nameof(RuleQueries.getModelledRulesByRuleOwnerNameField), RuleQueries.getModelledRulesByRuleOwnerNameField)
        ];

        /// <summary>
        /// A complete query that spreads a fragment with the labels at report time declares the import ids the fragment
        /// filters by, else the API rejects the query.
        /// </summary>
        [Test]
        public void CompleteQueriesWithReportLabels_DeclareTheImportIds()
        {
            Assert.Multiple(() =>
            {
                foreach ((string name, string query) in kCompleteQueriesWithReportLabels)
                {
                    Assert.That(query, Does.Contain("...ruleLabelsAtReportTime"), name);
                    List<string> declaredBounds = [.. ImportIdDeclarationRegex().Matches(query).Select(match => match.Groups[1].Value).Distinct().Order()];
                    Assert.That(declaredBounds, Is.EqualTo(kImportIdBounds), name);
                }
            });
        }

        /// <summary>
        /// Rule-level labels are filtered by the import ids of their change events, like the other time dependent rule data.
        /// </summary>
        [Test]
        public void RuleLabelFragments_FilterByTheImportOfTheReport()
        {
            Assert.Multiple(() =>
            {
                Assert.That(RuleQueries.ruleOverviewFragments, Does.Contain("created_event: { import_control_id: { _lte: $import_id_end } }"));
                Assert.That(RuleQueries.ruleOverviewFragments, Does.Contain("removed_event: { import_control_id: { _gt: $import_id_start } }"));
                Assert.That(RuleQueries.ruleOverviewFragments, Does.Contain("{ removed_event_id: { _is_null: true } }"));
                Assert.That(RuleQueries.ruleDetailsForChangeReportFragments, Does.Contain("import_control_id: { _lte: $import_id_old }"));
                Assert.That(RuleQueries.ruleDetailsForChangeReportFragments, Does.Contain("import_control_id: { _lte: $import_id_new }"));
            });
        }

        [GeneratedRegex(@"fragment\s+(\w+)\s+on")]
        private static partial Regex FragmentDefinitionRegex();

        [GeneratedRegex(@"\.\.\.\s*(\w+)")]
        private static partial Regex FragmentSpreadRegex();

        [Test]
        public void DetailQueriesOfTheRuleTabDeclareAllUsedVariables()
        {
            string[] queries =
            [
                RuleQueries.getRuleDetails, RuleQueries.getNatRuleDetails, ObjectQueries.getNetworkObjectDetailsByIds,
                ObjectQueries.getNetworkServiceDetailsByIds, ObjectQueries.getUserDetailsByIds
            ];

            foreach (string query in queries)
            {
                HashSet<string> declared = [.. DeclaredVariableRegex().Matches(query).Select(match => match.Groups[1].Value)];
                HashSet<string> used = [.. UsedVariableRegex().Matches(query).Select(match => match.Groups[1].Value)];
                Assert.That(used, Is.Not.Empty);
                Assert.That(used, Is.SubsetOf(declared), query);
            }
        }

        [Test]
        public void GetNatRuleDetails_ShouldReturnDeletedVersions()
        {
            string operation = RuleQueries.getNatRuleDetails[RuleQueries.getNatRuleDetails.IndexOf("query getNatRuleDetails", StringComparison.Ordinal)..];

            Assert.That(operation, Does.Not.Contain("active: { _eq: true }"));
            Assert.That(operation, Does.Contain("{ removed: { _gt: $import_id_start } }"));
            Assert.That(operation, Does.Contain("nat_rule: { _eq: true }"));
        }

        private static string ExtractObjectBlock(string query, string startMarker, string endMarker)
        {
            int startIndex = query.IndexOf(startMarker, StringComparison.Ordinal);
            if (startIndex < 0)
            {
                Assert.Fail($"Could not find '{startMarker}' in the query.");
            }

            int objectStart = query.IndexOf("object{", startIndex, StringComparison.Ordinal);
            if (objectStart < 0)
            {
                objectStart = query.IndexOf("object {", startIndex, StringComparison.Ordinal);
            }
            if (objectStart < 0)
            {
                Assert.Fail($"Could not find object selection after '{startMarker}'.");
            }

            int endIndex = query.IndexOf(endMarker, objectStart, StringComparison.Ordinal);
            if (endIndex < 0)
            {
                Assert.Fail($"Could not find '{endMarker}' after '{startMarker}'.");
            }

            return query.Substring(objectStart, endIndex - objectStart);
        }

        [GeneratedRegex(@"\$(\w+)\s*:")]
        private static partial Regex DeclaredVariableRegex();

        [GeneratedRegex(@"\$(\w+)(?!\w|\s*:)")]
        private static partial Regex UsedVariableRegex();
        [GeneratedRegex(@"\$import_id_(start|end)\s*:\s*bigint")]
        private static partial Regex ImportIdDeclarationRegex();
    }
}
