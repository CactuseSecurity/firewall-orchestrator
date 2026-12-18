using FWO.Data;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class ComplianceViolationScopeTest
    {
        [Test]
        public void KeepViolationsOfOwnManagement_RemovesViolationsOfOtherManagements()
        {
            Rule rule = new()
            {
                MgmtId = 1,
                Violations = [new ComplianceViolation { Id = 1, MgmtUid = "mgm-a" }, new ComplianceViolation { Id = 2, MgmtUid = "mgm-b" }]
            };

            ComplianceViolationScope.KeepViolationsOfOwnManagement([rule], [new Management { Id = 1, Uid = "mgm-a" }, new Management { Id = 2, Uid = "mgm-b" }]);

            Assert.That(rule.Violations.Select(violation => violation.Id), Is.EqualTo(new List<int> { 1 }));
        }

        [Test]
        public void KeepViolationsOfOwnManagement_KeepsViolationsWhenManagementUidIsUnknown()
        {
            Rule ruleWithoutKnownManagement = new()
            {
                MgmtId = 3,
                Violations = [new ComplianceViolation { Id = 1, MgmtUid = "mgm-a" }, new ComplianceViolation { Id = 2, MgmtUid = "mgm-b" }]
            };
            Rule ruleOfManagementWithoutUid = new()
            {
                MgmtId = 4,
                Violations = [new ComplianceViolation { Id = 3, MgmtUid = "mgm-c" }]
            };

            ComplianceViolationScope.KeepViolationsOfOwnManagement([ruleWithoutKnownManagement, ruleOfManagementWithoutUid], [new Management { Id = 4, Uid = "" }]);

            Assert.Multiple(() =>
            {
                Assert.That(ruleWithoutKnownManagement.Violations, Has.Count.EqualTo(2));
                Assert.That(ruleOfManagementWithoutUid.Violations, Has.Count.EqualTo(1));
            });
        }

        [Test]
        public void KeepViolationsOfOwnManagement_AcceptsMissingManagements()
        {
            Rule rule = new() { MgmtId = 1, Violations = [new ComplianceViolation { Id = 1, MgmtUid = "mgm-a" }] };

            ComplianceViolationScope.KeepViolationsOfOwnManagement([rule], null);

            Assert.That(rule.Violations, Has.Count.EqualTo(1));
        }
    }
}
