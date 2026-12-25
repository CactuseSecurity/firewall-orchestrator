using FWO.Data.Middleware;
using FWO.Ui.Pages.Settings;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>Guards the texts of the danger zone that removes FWO's objects from a test management.</summary>
    [TestFixture]
    [Parallelizable]
    internal class TestManagementResetDisplayTest
    {
        private sealed class ResetTexts : SimulatedUserConfig
        {
            public override string GetText(string key) => key switch
            {
                "U5125" => "{0} rules, {1} rule sets, {2} IP lists, {3} workloads.",
                "U5126" => "Only the first {0}.",
                "U5127" => "{0} deleted, {1} failed, {2} skipped.",
                "rule" => "Rule",
                "rule_set" => "Rule set",
                "ip_list" => "IP list",
                "workload_labels" => "Labels of workload",
                _ => base.GetText(key)
            };
        }

        private static TestResetObject Item(string kind) => new(kind, "id", "name", "");

        [Test]
        public void PreviewSummary_CountsEachKindAndNotesACut()
        {
            List<TestResetObject> objects = [Item(TestResetObjectKinds.kRule), Item(TestResetObjectKinds.kRule), Item(TestResetObjectKinds.kRuleSet),
                Item(TestResetObjectKinds.kIpList), Item(TestResetObjectKinds.kWorkloadLabel)];

            using (Assert.EnterMultipleScope())
            {
                Assert.That(TestManagementResetDisplay.PreviewSummary(objects, false, new ResetTexts()), Is.EqualTo("2 rules, 1 rule sets, 1 IP lists, 1 workloads."));
                Assert.That(TestManagementResetDisplay.PreviewSummary([], true, new ResetTexts()),
                    Is.EqualTo($"0 rules, 0 rule sets, 0 IP lists, 0 workloads. Only the first {TestManagementResetLimits.kMaxResetObjects}."));
            }
        }

        [Test]
        public void ResultSummary_CountsAndAddsTheMessage()
        {
            TestManagementResetResult result = new(false, [Item(TestResetObjectKinds.kRule)], [new(Item(TestResetObjectKinds.kIpList), "in use")], 2, "Reverted.");

            Assert.That(TestManagementResetDisplay.ResultSummary(result, new ResetTexts()), Is.EqualTo("1 deleted, 1 failed, 2 skipped. Reverted."));
        }

        [TestCase(TestResetObjectKinds.kRule, "Rule")]
        [TestCase(TestResetObjectKinds.kRuleSet, "Rule set")]
        [TestCase(TestResetObjectKinds.kIpList, "IP list")]
        [TestCase(TestResetObjectKinds.kWorkloadLabel, "Labels of workload")]
        [TestCase("service", "service")]
        public void KindName_IsLocalizedAndAnUnknownKindShownAsIs(string kind, string expected)
        {
            Assert.That(TestManagementResetDisplay.KindName(kind, new ResetTexts()), Is.EqualTo(expected));
        }
    }
}
