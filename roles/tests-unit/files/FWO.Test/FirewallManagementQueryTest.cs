using FWO.Api.Client.Queries;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Guards the separation of firewall and generic (non-firewall) managements: generic device types have
    /// stm_dev_typ ids above 1000, so the management lists of the firewall functions only return ids up to 1000,
    /// while the explicit "all" variants also return generic managements.
    /// </summary>
    [TestFixture]
    internal class FirewallManagementQueryTest
    {
        private const string kFirewallOnlyFilter = "dev_typ_id: { _lte: 1000 }";

        // the queries are read lazily: reading them during test discovery would initialize the query classes
        // before the TestInitializer points FWO_BASE_DIR at the repository
        private static IEnumerable<TestCaseData> FirewallOnlyQueries()
        {
            yield return new TestCaseData(new Func<string>(() => DeviceQueries.getDevicesByManagement)).SetName("getDevicesByManagement");
            yield return new TestCaseData(new Func<string>(() => DeviceQueries.getManagementsForRulebaseReporting)).SetName("getManagementsForRulebaseReporting");
            yield return new TestCaseData(new Func<string>(() => DeviceQueries.getManagementNames)).SetName("getManagementNames");
            yield return new TestCaseData(new Func<string>(() => DeviceQueries.getManagementsWithRulebases)).SetName("getManagementsWithRulebases");
            yield return new TestCaseData(new Func<string>(() => ImportQueries.getManagementsForRuleHitImport)).SetName("getManagementsForRuleHitImport");
            yield return new TestCaseData(new Func<string>(() => FlowQueries.getFlowSelectableManagements)).SetName("getFlowSelectableManagements");
        }

        [TestCaseSource(nameof(FirewallOnlyQueries))]
        public void FirewallQueries_ReturnFirewallManagementsOnly(Func<string> query)
        {
            Assert.That(query(), Does.Contain(kFirewallOnlyFilter));
        }

        [Test]
        public void AllManagementQueries_IncludeGenericManagements()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DeviceQueries.getAllManagementNames, Does.Contain("query getAllManagementNames"));
                Assert.That(DeviceQueries.getAllManagementNames, Does.Not.Contain("dev_typ_id: {"));
                Assert.That(DeviceQueries.getAllDevicesByManagement, Does.Contain("query getAllDevicesByManagement"));
                Assert.That(DeviceQueries.getAllDevicesByManagement, Does.Not.Contain("dev_typ_id: {"));
            });
        }

        [Test]
        public void AllManagementQueries_DifferFromFirewallQueriesOnlyByTheFilter()
        {
            Assert.Multiple(() =>
            {
                Assert.That(StripFilter(DeviceQueries.getManagementNames, "getManagementNames"),
                    Is.EqualTo(Normalize(DeviceQueries.getAllManagementNames, "getAllManagementNames")));
                Assert.That(StripFilter(DeviceQueries.getDevicesByManagement, "getDevicesByManagement"),
                    Is.EqualTo(Normalize(DeviceQueries.getAllDevicesByManagement, "getAllDevicesByManagement")));
            });
        }

        private static string StripFilter(string query, string operationName)
        {
            string withoutFilter = query
                .Replace("where: { " + kFirewallOnlyFilter + " } ", "")
                .Replace(kFirewallOnlyFilter + " ", "");
            return Normalize(withoutFilter, operationName);
        }

        private static string Normalize(string query, string operationName)
        {
            string withoutName = query.Replace("query " + operationName, "query");
            return string.Concat(withoutName.Where(character => !char.IsWhiteSpace(character)));
        }
    }
}
