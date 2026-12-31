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
    /// Verifies that forbidden service criteria compare protocols by number, whatever notation criterion and service use.
    /// </summary>
    [TestFixture]
    internal class ComplianceCheckForbiddenServiceTest : ComplianceCheckTestFixture
    {
        private const int kPolicyId = 1;
        private const int kCriterionId = 7;
        private const string kInvalidEntriesLog = "has invalid entries";
        private static readonly List<int> kSelectedPolicyIds = [kPolicyId];

        [SetUp]
        public override void SetUpTest()
        {
            base.SetUpTest();
        }

        [Test]
        public async Task GetRuleViolations_RequestedServiceWithProtocolIdOnly_MatchesProtocolName()
        {
            await SetUpPolicy("443/TCP");
            Rule rule = CreateRule(1, protoId: 6, protocolName: null, port: 443);

            List<ComplianceViolation>? violations = await ComplianceCheck.GetRuleViolations(kSelectedPolicyIds, [rule]);

            Assert.That(violations, Has.Count.EqualTo(1));
            Assert.Multiple(() =>
            {
                Assert.That(violations!.Single().Type, Is.Not.EqualTo(ComplianceViolationType.NotAssessable));
                Assert.That(violations!.Single().CriterionId, Is.EqualTo(kCriterionId));
            });
        }

        [Test]
        public async Task GetRuleViolations_ServiceWithProtocolNameOnly_MatchesProtocolNumber()
        {
            await SetUpPolicy("443/6");
            Rule rule = CreateRule(1, protoId: null, protocolName: "tcp", port: 443);

            List<ComplianceViolation>? violations = await ComplianceCheck.GetRuleViolations(kSelectedPolicyIds, [rule]);

            Assert.That(violations, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task GetRuleViolations_ServiceWithoutPort_CountsAsAllPorts()
        {
            await SetUpPolicy("22/6");
            Rule rule = CreateRule(1, protoId: 6, protocolName: "TCP", port: null);

            List<ComplianceViolation>? violations = await ComplianceCheck.GetRuleViolations(kSelectedPolicyIds, [rule]);

            Assert.That(violations, Has.Count.EqualTo(1));
        }

        [TestCase("*/1", 1)]
        [TestCase("*/ICMP", 1)]
        [TestCase("*/17", 0)]
        public async Task GetRuleViolations_WholeProtocol_ViolatedByServiceOfThatProtocol(string content, int expectedViolations)
        {
            await SetUpPolicy(content);
            Rule rule = CreateRule(1, protoId: 1, protocolName: "ICMP", port: null);

            List<ComplianceViolation>? violations = await ComplianceCheck.GetRuleViolations(kSelectedPolicyIds, [rule]);

            Assert.That(violations, Has.Count.EqualTo(expectedViolations));
        }

        [TestCase("22/ICMP")]
        [TestCase("22/1")]
        public async Task GetRuleViolations_PortForProtocolWithoutPorts_IsNotAssessable(string content)
        {
            await SetUpPolicy(content);
            Rule rule = CreateRule(1, protoId: 1, protocolName: "ICMP", port: null);

            List<ComplianceViolation>? violations = await ComplianceCheck.GetRuleViolations(kSelectedPolicyIds, [rule]);

            List<ComplianceViolationType> expectedTypes = [ComplianceViolationType.NotAssessable];
            Assert.That(violations, Is.Not.Null);
            Assert.That(violations!.Select(violation => violation.Type), Is.EqualTo(expectedTypes));
        }

        [Test]
        public async Task GetRuleViolations_OtherProtocolOnSamePort_IsCompliant()
        {
            await SetUpPolicy("22/6");
            Rule rule = CreateRule(1, protoId: 17, protocolName: "UDP", port: 22);

            List<ComplianceViolation>? violations = await ComplianceCheck.GetRuleViolations(kSelectedPolicyIds, [rule]);

            Assert.That(violations, Is.Empty);
        }

        [Test]
        public async Task GetRuleViolations_InvalidEntry_ReportsNotAssessableAndChecksValidEntries()
        {
            await SetUpPolicy("22/SSH,443/6");
            Rule rule = CreateRule(1, protoId: 6, protocolName: "TCP", port: 443);

            List<ComplianceViolation>? violations = await ComplianceCheck.GetRuleViolations(kSelectedPolicyIds, [rule]);

            Assert.That(violations, Is.Not.Null);
            Assert.Multiple(() =>
            {
                Assert.That(violations!.Count(violation => violation.Type == ComplianceViolationType.NotAssessable), Is.EqualTo(1));
                Assert.That(violations!.Count(violation => violation.Type != ComplianceViolationType.NotAssessable), Is.EqualTo(1));
                Assert.That(violations!.All(violation => violation.CriterionId == kCriterionId), Is.True);
            });
        }

        [Test]
        public async Task PostProcessRulesAsync_InvalidEntry_RemovesViolationTheValidEntriesNoLongerFind()
        {
            // The rule had an SSH service (stored violation 10), which was replaced by HTTPS.
            await SetUpPolicy("22/6,22/SSH");
            Rule rule = CreateRule(1, protoId: 6, protocolName: "TCP", port: 443);
            List<ComplianceViolation>? violations = await ComplianceCheck.GetRuleViolations(kSelectedPolicyIds, [rule]);
            ComplianceViolation notAssessable = violations!.Single();
            rule.Violations.Add(CreateStoredViolation(notAssessable, 10, "Forbidden service: ssh"));
            rule.Violations.Add(CreateStoredViolation(notAssessable, 11, notAssessable.Details));

            await ComplianceCheck.PostProcessRulesAsync([rule]);

            List<int> expectedRemovedIds = [10];
            Assert.Multiple(() =>
            {
                Assert.That(notAssessable.Type, Is.EqualTo(ComplianceViolationType.NotAssessable));
                Assert.That(GetViolationsToRemove().Select(violation => violation.Id), Is.EqualTo(expectedRemovedIds));
            });
        }

        [Test]
        public async Task GetRuleViolations_InvalidEntryForSeveralRules_LogsOnceAndLoadsProtocolsOnce()
        {
            await SetUpPolicy("22/SSH");
            List<Rule> rules = [CreateRule(1, 6, "TCP", 80), CreateRule(2, 6, "TCP", 81), CreateRule(3, 6, "TCP", 82)];

            List<ComplianceViolation>? violations = await ComplianceCheck.GetRuleViolations(kSelectedPolicyIds, rules);

            Assert.That(violations, Has.Count.EqualTo(rules.Count));
            Assert.That(violations!.All(violation => violation.Type == ComplianceViolationType.NotAssessable), Is.True);
            Logger.AsSub().Received(1).TryWriteError(Arg.Any<string>(), Arg.Is<string>(message => message.Contains(kInvalidEntriesLog)), Arg.Any<bool>());
            await ApiConnection.AsSub().Received(1).SendQueryAsync<List<IpProtocol>>(StmQueries.getIpProtocols);
        }

        [Test]
        public async Task GetRuleViolations_PolicyWithoutForbiddenService_DoesNotLoadProtocols()
        {
            await SetUpBasic(setupRelevantManagements: true);
            SetUpPolicyCriterion(new ComplianceCriterion
            {
                Id = kCriterionId,
                Name = "Minimum CIDR",
                CriterionType = nameof(CriterionType.MinimumCIDRLength),
                Content = "8"
            });

            await ComplianceCheck.GetRuleViolations(kSelectedPolicyIds, [CreateRule(1, 6, "TCP", 22)]);

            await ApiConnection.AsSub().DidNotReceive().SendQueryAsync<List<IpProtocol>>(StmQueries.getIpProtocols);
        }

        private async Task SetUpPolicy(string content)
        {
            await SetUpBasic(setupRelevantManagements: true);
            SetUpPolicyCriterion(new ComplianceCriterion
            {
                Id = kCriterionId,
                Name = "Forbidden services",
                CriterionType = nameof(CriterionType.ForbiddenService),
                Content = content
            });
        }

        private void SetUpPolicyCriterion(ComplianceCriterion criterion)
        {
            CompliancePolicy policy = new()
            {
                Id = kPolicyId,
                Criteria = [new ComplianceCriterionWrapper { Content = criterion }]
            };

            ApiConnection.AsSub()
                .SendQueryAsync<CompliancePolicy>(ComplianceQueries.getPolicyById, Arg.Any<object>())
                .Returns(policy);
        }

        /// <summary>
        /// Creates a violation as stored in the database for the same rule, policy and criterion as the given violation.
        /// </summary>
        private static ComplianceViolation CreateStoredViolation(ComplianceViolation current, int violationId, string details)
        {
            return new ComplianceViolation
            {
                Id = violationId,
                RuleId = current.RuleId,
                RuleUid = current.RuleUid,
                MgmtUid = current.MgmtUid,
                PolicyId = current.PolicyId,
                CriterionId = current.CriterionId,
                Details = details
            };
        }

        private List<ComplianceViolation> GetViolationsToRemove()
        {
            FieldInfo field = typeof(FWO.Compliance.ComplianceCheck).GetField("_violationsToRemove", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingFieldException(nameof(FWO.Compliance.ComplianceCheck), "_violationsToRemove");
            return [.. (ConcurrentBag<ComplianceViolation>)field.GetValue(ComplianceCheck)!];
        }

        private Rule CreateRule(int ruleId, int? protoId, string? protocolName, int? port)
        {
            Rule rule = CreateRuleWithService($"svc-{ruleId}", $"service {ruleId}", protoId ?? 0, protocolName ?? "", port);
            rule.Id = ruleId;
            rule.Uid = $"rule-{ruleId}";
            rule.Action = RuleActions.Accept;

            NetworkService service = rule.Services[0].Content;
            service.ProtoId = protoId;
            service.Protocol = protocolName == null ? null : new NetworkProtocol { Name = protocolName };
            return rule;
        }
    }
}
