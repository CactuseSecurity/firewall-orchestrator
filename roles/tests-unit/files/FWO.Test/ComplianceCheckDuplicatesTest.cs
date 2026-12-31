using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Data;
using FWO.Test.Fixtures;
using NSubstitute;
using NUnit.Framework;
using System.Collections.Concurrent;
using System.Reflection;

namespace FWO.Test
{
    /// <summary>
    /// Verifies that a criterion linked twice to a policy is checked once, and that violations stored twice are removed
    /// down to one.
    /// </summary>
    [TestFixture]
    internal class ComplianceCheckDuplicatesTest : ComplianceCheckTestFixture
    {
        private const int kPolicyId = 1;
        private const int kCriterionId = 7;
        private const string kMgmtUid = "mgmt-1";
        private static readonly List<int> kSelectedPolicyIds = [kPolicyId];

        [SetUp]
        public override void SetUpTest()
        {
            base.SetUpTest();
        }

        [Test]
        public async Task GetRuleViolations_CriterionLinkedTwice_ReportsEachViolationOnce()
        {
            await SetUpBasic(setupRelevantManagements: true);
            SetUpPolicy(CreateForbiddenServiceCriterion(), CreateForbiddenServiceCriterion());
            Rule rule = CreateRuleWithService("svc-1", "ssh", 6, "TCP", 22);
            rule.Id = 1;
            rule.Uid = "rule-1";
            rule.Action = RuleActions.Accept;

            List<ComplianceViolation>? violations = await ComplianceCheck.GetRuleViolations(kSelectedPolicyIds, [rule]);

            Assert.That(violations, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task PostProcessRulesAsync_ViolationStoredTwice_RemovesAllButTheOldest()
        {
            Rule rule = CreateRule(1);
            rule.Violations.Add(CreateViolation(rule, 11, "forbidden"));
            rule.Violations.Add(CreateViolation(rule, 10, "forbidden"));
            SetCurrentViolations(CreateViolation(rule, 0, "forbidden"));

            await ComplianceCheck.PostProcessRulesAsync([rule]);

            List<int> expectedRemovedIds = [11];
            Assert.Multiple(() =>
            {
                Assert.That(GetViolationsToRemove().Select(violation => violation.Id), Is.EqualTo(expectedRemovedIds));
                Assert.That(GetViolationsToAdd(), Is.Empty);
            });
        }

        [Test]
        public async Task PostProcessRulesAsync_ObsoleteViolationStoredTwice_RemovesBoth()
        {
            Rule rule = CreateRule(1);
            rule.Violations.Add(CreateViolation(rule, 10, "obsolete"));
            rule.Violations.Add(CreateViolation(rule, 11, "obsolete"));
            SetCurrentViolations();

            await ComplianceCheck.PostProcessRulesAsync([rule]);

            List<int> expectedRemovedIds = [10, 11];
            Assert.That(GetViolationsToRemove().Select(violation => violation.Id).Order(), Is.EqualTo(expectedRemovedIds));
        }

        [Test]
        public async Task PostProcessRulesAsync_SameStoredViolationListedTwice_IsKept()
        {
            Rule rule = CreateRule(1);
            rule.Violations.Add(CreateViolation(rule, 10, "forbidden"));
            SetCurrentViolations(CreateViolation(rule, 0, "forbidden"));

            await ComplianceCheck.PostProcessRulesAsync([rule, rule]);

            Assert.Multiple(() =>
            {
                Assert.That(GetViolationsToRemove(), Is.Empty);
                Assert.That(GetViolationsToAdd(), Is.Empty);
            });
        }

        [Test]
        public async Task PostProcessRulesAsync_NewViolationFoundTwice_IsAddedOnce()
        {
            Rule rule = CreateRule(1);
            SetCurrentViolations(CreateViolation(rule, 0, "new"), CreateViolation(rule, 0, "new"));

            await ComplianceCheck.PostProcessRulesAsync([rule]);

            Assert.That(GetViolationsToAdd(), Has.Count.EqualTo(1));
        }

        private static ComplianceCriterion CreateForbiddenServiceCriterion()
        {
            return new ComplianceCriterion
            {
                Id = kCriterionId,
                Name = "Forbidden services",
                CriterionType = nameof(CriterionType.ForbiddenService),
                Content = "22/6"
            };
        }

        private void SetUpPolicy(params ComplianceCriterion[] criteria)
        {
            CompliancePolicy policy = new()
            {
                Id = kPolicyId,
                Criteria = [.. criteria.Select(criterion => new ComplianceCriterionWrapper { Content = criterion })]
            };

            ApiConnection.AsSub()
                .SendQueryAsync<CompliancePolicy>(ComplianceQueries.getPolicyById, Arg.Any<object>())
                .Returns(policy);
        }

        private Rule CreateRule(int ruleId)
        {
            Rule rule = CreateSimpleRule(ruleId);
            rule.Uid = $"rule-{ruleId}";
            return rule;
        }

        private static ComplianceViolation CreateViolation(Rule rule, int violationId, string details)
        {
            return new ComplianceViolation
            {
                Id = violationId,
                RuleId = (int)rule.Id,
                RuleUid = rule.Uid ?? "",
                MgmtUid = kMgmtUid,
                PolicyId = kPolicyId,
                CriterionId = kCriterionId,
                Details = details
            };
        }

        private void SetCurrentViolations(params ComplianceViolation[] violations)
        {
            ComplianceCheck.CurrentViolationsInCheck.Clear();
            ComplianceCheck.CurrentViolationsInCheck.AddRange(violations);
        }

        private List<ComplianceViolation> GetViolationsToRemove()
        {
            return [.. GetPrivateField<ConcurrentBag<ComplianceViolation>>("_violationsToRemove")];
        }

        private List<ComplianceViolationBase> GetViolationsToAdd()
        {
            return [.. GetPrivateField<ConcurrentBag<ComplianceViolationBase>>("_violationsToAdd")];
        }

        private T GetPrivateField<T>(string fieldName)
        {
            FieldInfo field = typeof(FWO.Compliance.ComplianceCheck).GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingFieldException(nameof(FWO.Compliance.ComplianceCheck), fieldName);
            return (T)field.GetValue(ComplianceCheck)!;
        }
    }
}
