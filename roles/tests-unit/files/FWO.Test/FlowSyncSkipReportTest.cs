using FWO.Data;
using FWO.Data.Flow;
using FWO.Services;
using FWO.Services.Flow;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class FlowSyncSkipReportTest
    {
        private const int kMgmId = 7;
        private const string kMgmName = "Branch-HAM";

        private static readonly FlowSyncSkipCause kIcmpCause =
            new(FlowSyncSkipReason.ServiceWithoutPorts, FlowSyncSkipCauseFinder.kKindService, 3, "icmp-echo", "uid-3", "icmp");
        private static readonly FlowSyncSkipCause kFqdnCause =
            new(FlowSyncSkipReason.NetworkObjectWithoutIp, FlowSyncSkipCauseFinder.kKindNetworkObject, 1, "www.example.com", "uid-1");

        [Test]
        public void AddUnmappedObject_IsStoredWithoutRulesButNotLoggedOrAlerted()
        {
            FlowSyncSkipReport report = new();
            report.AddUnmappedObject(kFqdnCause);

            List<FlowSyncSkipCauseInsert> inserts = report.BuildSkipCauseInserts(kMgmId);

            Assert.Multiple(() =>
            {
                Assert.That(inserts.Single().NetworkObjectId, Is.EqualTo(1));
                Assert.That(inserts.Single().BlockedRuleCount, Is.Zero);
                Assert.That(inserts.Single().SoleBlockerRuleCount, Is.Zero);
                Assert.That(inserts.Single().Rules.Data, Is.Empty);
                Assert.That(report.BuildLogLines(kMgmId), Is.Empty);
                Assert.That(report.BuildAlertDescription(kMgmName), Is.Empty);
            });
        }

        [Test]
        public void AddUnmappedObject_KeepsTheBlockedRulesOfAnObjectAlreadyRecordedAndOnlyCountsBlockingObjects()
        {
            FlowSyncSkipReport report = new();
            report.AddSkippedRule(CreateRule(1, "r-1"), [kIcmpCause]);
            report.AddUnmappedObject(kIcmpCause);
            report.AddUnmappedObject(kFqdnCause);
            report.AddUnmappedObject(new FlowSyncSkipCause(FlowSyncSkipReason.Unknown, "rule", 0));
            report.AddUnmappedObject(new FlowSyncSkipCause(FlowSyncSkipReason.GroupWithoutMembers, FlowSyncSkipCauseFinder.kKindServiceGroup, 9, "#hashtags", "uid-9"));
            report.AddUnmappedObject(new FlowSyncSkipCause(FlowSyncSkipReason.ServiceWithoutProtocol, FlowSyncSkipCauseFinder.kKindService, 10, "app", "uid-10"));

            List<FlowSyncSkipCauseInsert> inserts = report.BuildSkipCauseInserts(kMgmId);

            Assert.Multiple(() =>
            {
                Assert.That(inserts, Has.Count.EqualTo(2));
                Assert.That(inserts.Single(insert => insert.ServiceId == 3).BlockedRuleCount, Is.EqualTo(1));
                Assert.That(report.BuildLogLines(kMgmId)[0], Does.Contain("showing 1 of 1"));
                Assert.That(report.BuildAlertDescription(kMgmName), Does.Contain("blocked by 1 object."));
            });
        }

        [Test]
        public void BuildLogLines_IsEmptyWithoutSkippedRules()
        {
            FlowSyncSkipReport report = new();

            Assert.That(report.BuildLogLines(kMgmId), Is.Empty);
            Assert.That(report.SkippedRuleCount, Is.Zero);
        }

        [Test]
        public void BuildLogLines_NamesObjectsMostBlockingFirstWithExampleRules()
        {
            FlowSyncSkipReport report = new();
            report.AddSkippedRule(CreateRule(1, "r-1"), [kFqdnCause]);
            report.AddSkippedRule(CreateRule(2, "r-2"), [kIcmpCause, kFqdnCause]);
            report.AddSkippedRule(CreateRule(3, ""), [kIcmpCause]);
            report.AddSkippedRule(CreateRule(4, "r-4"), [kIcmpCause]);

            List<string> lines = report.BuildLogLines(kMgmId);

            Assert.That(report.SkippedRuleCount, Is.EqualTo(4));
            Assert.That(lines, Is.EqualTo(new List<string>
            {
                "Objects that keep 4 rules of management 7 out of the flow data (showing 2 of 2; a rule can be blocked by more than one object):",
                "Service \"icmp-echo\" (id 3, uid \"uid-3\", protocol icmp) blocks 3 rules (rule uid \"r-2\", rule id 3, rule uid \"r-4\"): " +
                    "has a protocol but no ports and is not mapped; map it to a custom flow service object under Settings > Flow > Service Objects.",
                "Network object \"www.example.com\" (id 1, uid \"uid-1\") blocks 2 rules (rule uid \"r-1\", rule uid \"r-2\"): " +
                    "has no IP address and is not mapped; map it to a custom flow network object under Settings > Flow > Network Objects."
            }));
        }

        [Test]
        public void BuildLogLines_LimitsExampleRules()
        {
            FlowSyncSkipReport report = new();
            for (int ruleId = 1; ruleId <= FlowSyncSkipReport.kMaxExampleRules + 1; ruleId++)
            {
                report.AddSkippedRule(CreateRule(ruleId, $"r-{ruleId}"), [kIcmpCause]);
            }

            string line = report.BuildLogLines(kMgmId)[1];

            Assert.That(line, Does.Contain("blocks 4 rules (rule uid \"r-1\", rule uid \"r-2\", rule uid \"r-3\", ...)"));
        }

        [Test]
        public void BuildLogLines_CountsCauseOnlyOncePerRule()
        {
            FlowSyncSkipReport report = new();
            report.AddSkippedRule(CreateRule(1, "r-1"), [kIcmpCause, kIcmpCause]);

            Assert.That(report.BuildLogLines(kMgmId)[1], Does.Contain("blocks 1 rule (rule uid \"r-1\")"));
        }

        [Test]
        public void BuildLogLines_LimitsReportedObjectsAndSummarizesTheRest()
        {
            FlowSyncSkipReport report = new();
            int causeCount = FlowSyncSkipReport.kMaxReportedCauses + 2;
            for (int id = 1; id <= causeCount; id++)
            {
                FlowSyncSkipCause cause = new(FlowSyncSkipReason.ServiceWithoutProtocol, FlowSyncSkipCauseFinder.kKindService, id, $"svc-{id:D2}", $"uid-{id}");
                report.AddSkippedRule(CreateRule(id, $"r-{id}"), [cause]);
            }

            List<string> lines = report.BuildLogLines(kMgmId);

            Assert.That(lines, Has.Count.EqualTo(FlowSyncSkipReport.kMaxReportedCauses + 2));
            Assert.That(lines[0], Does.Contain($"(showing {FlowSyncSkipReport.kMaxReportedCauses} of {causeCount};"));
            Assert.That(lines[1], Does.StartWith("Service \"svc-01\""));
            Assert.That(lines[^1], Is.EqualTo("2 more objects of management 7 not shown, blocking 2 rule references."));
        }

        [TestCase(FlowSyncSkipReason.ServiceWithoutProtocol, "has no IP protocol, so it cannot be mapped to a flow service object.")]
        [TestCase(FlowSyncSkipReason.TimeObjectWithoutTimes, "under Settings > Flow > Time Objects.")]
        [TestCase(FlowSyncSkipReason.GroupWithoutMembers, "has no members that can be used in the flow data.")]
        [TestCase(FlowSyncSkipReason.GroupNotInFlow, "has no flow group, although all of its members resolve")]
        public void BuildLogLines_ExplainsReason(FlowSyncSkipReason reason, string expectedText)
        {
            FlowSyncSkipReport report = new();
            report.AddSkippedRule(CreateRule(1, "r-1"), [new FlowSyncSkipCause(reason, FlowSyncSkipCauseFinder.kKindServiceGroup, 5, "obj", "uid-5")]);

            Assert.That(report.BuildLogLines(kMgmId)[1], Does.Contain(expectedText));
        }

        [Test]
        public void BuildLogLines_DescribesEmptyRuleFieldsAndUnknownCauses()
        {
            FlowSyncSkipReport report = new();
            report.AddSkippedRule(CreateRule(1, "r-1"), [new FlowSyncSkipCause(FlowSyncSkipReason.RuleFieldEmpty, FlowSyncSkipCauseFinder.kFieldSource, 0)]);
            report.AddSkippedRule(CreateRule(2, "r-2"), [new FlowSyncSkipCause(FlowSyncSkipReason.Unknown, "rule", 0)]);

            List<string> lines = report.BuildLogLines(kMgmId);

            Assert.That(lines, Does.Contain("The rule source blocks 1 rule (rule uid \"r-1\"): is empty."));
            Assert.That(lines, Does.Contain("An unknown object blocks 1 rule (rule uid \"r-2\"): the object that blocks the rule could not be determined."));
        }

        [Test]
        public void BuildAlertDescription_IsEmptyWithoutSkippedRules()
        {
            Assert.That(new FlowSyncSkipReport().BuildAlertDescription(kMgmName), Is.Empty);
        }

        [Test]
        public void BuildAlertDescription_NamesManagementTotalsAndBlockingObjectsWithoutInstructions()
        {
            FlowSyncSkipReport report = new();
            report.AddSkippedRule(CreateRule(1, "r-1"), [kIcmpCause, kFqdnCause]);
            report.AddSkippedRule(CreateRule(2, "r-2"), [kIcmpCause]);

            string description = report.BuildAlertDescription(kMgmName);

            Assert.That(description, Is.EqualTo(
                "2 rules of management \"Branch-HAM\" cannot be added to the flow data, blocked by 2 objects. " +
                "Most blocking: service \"icmp-echo\" (2 rules), network object \"www.example.com\" (1 rule). " +
                "Settings > Flow lists all of them under Network Objects, Service Objects and Time Objects."));
        }

        [Test]
        public void BuildAlertDescription_NamesAtMostFiveObjects()
        {
            string description = CreateReportWithCauses(FlowSyncSkipReport.kMaxAlertCauses + 3).BuildAlertDescription(kMgmName);

            Assert.That(description, Does.Contain($"blocked by {FlowSyncSkipReport.kMaxAlertCauses + 3} objects"));
            Assert.That(description, Does.Contain($"\"svc-{FlowSyncSkipReport.kMaxAlertCauses:D2}\""));
            Assert.That(description, Does.Not.Contain($"\"svc-{FlowSyncSkipReport.kMaxAlertCauses + 1:D2}\""));
        }

        [Test]
        public void BuildAlertDescription_DescribesCausesWithoutObject()
        {
            FlowSyncSkipReport report = new();
            report.AddSkippedRule(CreateRule(1, "r-1"), [new FlowSyncSkipCause(FlowSyncSkipReason.RuleFieldEmpty, FlowSyncSkipCauseFinder.kFieldSource, 0)]);
            report.AddSkippedRule(CreateRule(2, "r-2"), [new FlowSyncSkipCause(FlowSyncSkipReason.Unknown, "rule", 0)]);

            string description = report.BuildAlertDescription(kMgmName);

            Assert.That(description, Does.Contain("blocked by 2 objects"));
            Assert.That(description, Does.Contain("the empty rule source (1 rule)"));
            Assert.That(description, Does.Contain("an unknown object (1 rule)"));
        }

        [Test]
        public void BuildAlertDescription_IsTheSameForTheSameSituation()
        {
            FlowSyncSkipReport first = new();
            FlowSyncSkipReport second = new();
            first.AddSkippedRule(CreateRule(1, "r-1"), [kIcmpCause]);
            first.AddSkippedRule(CreateRule(2, "r-2"), [kFqdnCause]);
            second.AddSkippedRule(CreateRule(2, "r-2"), [kFqdnCause]);
            second.AddSkippedRule(CreateRule(1, "r-1"), [kIcmpCause]);

            Assert.That(second.BuildAlertDescription(kMgmName), Is.EqualTo(first.BuildAlertDescription(kMgmName)));
        }

        [Test]
        public void BuildSkipCauseInserts_StoresBlockedAndSolelyBlockedRulesPerObject()
        {
            FlowSyncSkipReport report = new();
            report.AddSkippedRule(CreateRule(1, "r-1"), [kIcmpCause, kFqdnCause]);
            report.AddSkippedRule(CreateRule(2, "r-2"), [kIcmpCause]);
            report.AddSkippedRule(CreateRule(3, "r-3"), [kIcmpCause, kIcmpCause]);

            List<FlowSyncSkipCauseInsert> inserts = report.BuildSkipCauseInserts(kMgmId);

            Assert.That(inserts, Has.Count.EqualTo(2));
            FlowSyncSkipCauseInsert icmp = inserts[0];
            Assert.That(icmp.ManagementId, Is.EqualTo(kMgmId));
            Assert.That(icmp.ServiceId, Is.EqualTo(3));
            Assert.That(icmp.NetworkObjectId, Is.Null);
            Assert.That(icmp.TimeObjectId, Is.Null);
            Assert.That(icmp.Reason, Is.EqualTo(nameof(FlowSyncSkipReason.ServiceWithoutPorts)));
            Assert.That(icmp.BlockedRuleCount, Is.EqualTo(3));
            Assert.That(icmp.SoleBlockerRuleCount, Is.EqualTo(2));
            Assert.That(icmp.Rules.Data.Select(rule => rule.RuleId), Is.EqualTo(new long[] { 1, 2, 3 }));
            FlowSyncSkipCauseInsert fqdn = inserts[1];
            Assert.That(fqdn.NetworkObjectId, Is.EqualTo(1));
            Assert.That(fqdn.ServiceId, Is.Null);
            Assert.That(fqdn.BlockedRuleCount, Is.EqualTo(1));
            Assert.That(fqdn.SoleBlockerRuleCount, Is.Zero);
        }

        [TestCase(FlowSyncSkipCauseFinder.kKindServiceGroup, FlowSyncSkipCauseKind.Service)]
        [TestCase(FlowSyncSkipCauseFinder.kKindNetworkGroup, FlowSyncSkipCauseKind.NetworkObject)]
        [TestCase(FlowSyncSkipCauseFinder.kKindTimeObject, FlowSyncSkipCauseKind.TimeObject)]
        public void BuildSkipCauseInserts_SetsTheObjectColumnOfTheKind(string objectKind, FlowSyncSkipCauseKind expectedKind)
        {
            FlowSyncSkipReport report = new();
            report.AddSkippedRule(CreateRule(1, "r-1"), [new FlowSyncSkipCause(FlowSyncSkipReason.GroupWithoutMembers, objectKind, 9, "obj", "uid-9")]);

            FlowSyncSkipCauseInsert insert = report.BuildSkipCauseInserts(kMgmId).Single();

            long? expectedId = 9;
            Assert.That(insert.ServiceId, Is.EqualTo(expectedKind == FlowSyncSkipCauseKind.Service ? expectedId : null));
            Assert.That(insert.NetworkObjectId, Is.EqualTo(expectedKind == FlowSyncSkipCauseKind.NetworkObject ? expectedId : null));
            Assert.That(insert.TimeObjectId, Is.EqualTo(expectedKind == FlowSyncSkipCauseKind.TimeObject ? expectedId : null));
        }

        [Test]
        public void BuildSkipCauseInserts_LeavesOutCausesWithoutObjectOrWithUnknownKind()
        {
            FlowSyncSkipReport report = new();
            report.AddSkippedRule(CreateRule(1, "r-1"), [new FlowSyncSkipCause(FlowSyncSkipReason.RuleFieldEmpty, FlowSyncSkipCauseFinder.kFieldService, 0)]);
            report.AddSkippedRule(CreateRule(2, "r-2"), [new FlowSyncSkipCause(FlowSyncSkipReason.Unknown, "rule", 0)]);
            report.AddSkippedRule(CreateRule(3, "r-3"), [new FlowSyncSkipCause(FlowSyncSkipReason.GroupNotInFlow, "user group", 4, "users", "uid-4")]);

            Assert.That(report.BuildSkipCauseInserts(kMgmId), Is.Empty);
        }

        private static FlowSyncSkipReport CreateReportWithCauses(int causeCount)
        {
            FlowSyncSkipReport report = new();
            for (int id = 1; id <= causeCount; id++)
            {
                FlowSyncSkipCause cause = new(FlowSyncSkipReason.ServiceWithoutProtocol, FlowSyncSkipCauseFinder.kKindService, id, $"svc-{id:D2}", $"uid-{id}");
                report.AddSkippedRule(CreateRule(id, $"r-{id}"), [cause]);
            }
            return report;
        }

        private static Rule CreateRule(long id, string uid)
        {
            return new Rule { Id = id, Uid = uid };
        }
    }
}
