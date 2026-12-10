using FWO.Data;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Workflow;
using FWO.ExternalSystems.FirewallWrite;
using NUnit.Framework;
using System.Text.Json.Nodes;
using static FWO.Test.FirewallWriteTestSupport;

namespace FWO.Test
{
    [TestFixture]
    [Parallelizable]
    internal class ImplTaskStepPlannerTest
    {
        private const int kTcp = 6;
        private const int kUdp = 17;
        private static readonly List<FirewallWriteOperation> kObjectOperations =
        [
            FirewallWriteOperation.HostCreate, FirewallWriteOperation.NetworkCreate, FirewallWriteOperation.AddressRangeCreate,
            FirewallWriteOperation.ServiceCreate
        ];
        private static readonly List<FirewallWriteOperation> kGroupCreateOperations = [FirewallWriteOperation.HostCreate, FirewallWriteOperation.GroupCreate];
        private static readonly List<FirewallWriteOperation> kGroupModifyOperations =
            [FirewallWriteOperation.HostCreate, FirewallWriteOperation.GroupAddMembers, FirewallWriteOperation.GroupRemoveMembers];
        private static readonly List<FirewallWriteOperation> kRuleDeleteOperations = [FirewallWriteOperation.RuleDelete, FirewallWriteOperation.RuleDelete];
        private static readonly List<string> kNewAndExisting = ["new_host", "existing"];
        private static readonly List<string> kNewHost = ["new_host"];
        private static readonly List<string> kOldHost = ["old"];
        private static readonly List<string> kMergedMembers = ["b", "c"];

        private const int kIcmp = 1;
        private static readonly List<FirewallWriteOperation> kIpv6ModifyAndDelete =
            [FirewallWriteOperation.Ipv6HostModify, FirewallWriteOperation.Ipv6AddressRangeDelete];
        private static readonly List<FirewallWriteOperation> kFortiOsMemberOperations =
            [FirewallWriteOperation.GroupAddMembers, FirewallWriteOperation.GroupAddMembers, FirewallWriteOperation.GroupRemoveMembers];
        private static readonly List<string> kFortiOsMemberNames = ["m1", "m2", "old"];
        private static readonly List<FirewallWriteOperation> kOpnSenseMemberOperations =
            [FirewallWriteOperation.GroupAddMembers, FirewallWriteOperation.GroupAddMembers, FirewallWriteOperation.GroupRemoveMembers];
        private static readonly List<string> kOpnSenseMemberEntries = ["10.0.0.1", "10.0.0.2/31", "10.0.1.0/24"];

        private static string Value(FirewallWriteStep step, string placeholder) => step.Values[placeholder].Value;

        private static string? Missing(FirewallWriteStep step, string placeholder) => step.Values[placeholder].MissingReason;

        private static void AssertKind(FirewallWriteErrorKind kind, TestDelegate planning)
        {
            FirewallWriteException? exception = Assert.Throws<FirewallWriteException>(planning);
            Assert.That(exception?.Error.Kind, Is.EqualTo(kind));
        }

        private static List<FirewallWriteStep> Plan(WfImplTask task, int deviceTypeId = FirewallVendors.kCheckPointR8x, FirewallRulePlacement? placement = null) =>
            ImplTaskStepPlanner.Plan(task, Context(deviceTypeId), placement);

        [Test]
        public void ObjectCreate_PlansOneStepPerElementByObjectType()
        {
            WfImplTask task = Task(WfTaskType.object_create,
                Network("h1", "10.0.0.1/32"),
                Network("n1", "10.1.0.0/24"),
                Network("r1", "10.2.0.1/32", "10.2.0.10/32"),
                Service("svc", kTcp, 80, 90));

            List<FirewallWriteStep> steps = Plan(task);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(steps.Select(step => step.Operation), Is.EqualTo(kObjectOperations));
                Assert.That(Value(steps[0], FirewallWritePlaceholders.Ip), Is.EqualTo("10.0.0.1"));
                Assert.That(Value(steps[0], FirewallWritePlaceholders.Netmask), Is.EqualTo("255.255.255.255"));
                Assert.That(Value(steps[1], FirewallWritePlaceholders.Subnet), Is.EqualTo("10.1.0.0"));
                Assert.That(Value(steps[1], FirewallWritePlaceholders.MaskLength), Is.EqualTo("24"));
                Assert.That(Value(steps[1], FirewallWritePlaceholders.Netmask), Is.EqualTo("255.255.255.0"));
                Assert.That(Value(steps[1], FirewallWritePlaceholders.IpCidr), Is.EqualTo("10.1.0.0/24"));
                Assert.That(Value(steps[2], FirewallWritePlaceholders.IpEnd), Is.EqualTo("10.2.0.10"));
                Assert.That(Value(steps[2], FirewallWritePlaceholders.ObjectAddresses), Is.EqualTo("[\"10.2.0.1-10.2.0.10\"]"));
                Assert.That(Value(steps[3], FirewallWritePlaceholders.Protocol), Is.EqualTo("tcp"));
                Assert.That(Value(steps[3], FirewallWritePlaceholders.PortRange), Is.EqualTo("80-90"));
                Assert.That(Value(steps[3], FirewallWritePlaceholders.Comment), Is.EqualTo("comment"));
                Assert.That(Value(steps[0], FirewallWritePlaceholders.ManagementName), Is.EqualTo("mgmt"));
                Assert.That(Value(steps[0], FirewallWritePlaceholders.TaskId), Is.EqualTo("7"));
            }
        }

        [Test]
        public void ObjectModify_UsesElementActionsAndSkipsUnchanged()
        {
            WfImplTask task = Task(WfTaskType.object_modify,
                Network("h1", "10.0.0.1", action: RequestAction.modify),
                Network("gone", null, action: RequestAction.delete),
                Network("same", "10.0.0.3", action: RequestAction.unchanged),
                Service(null, kUdp, 53, action: RequestAction.delete));

            List<FirewallWriteStep> steps = Plan(task);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(steps, Has.Count.EqualTo(3));
                Assert.That(steps[0].Operation, Is.EqualTo(FirewallWriteOperation.HostModify));
                Assert.That(steps[1].Operation, Is.EqualTo(FirewallWriteOperation.HostDelete));
                Assert.That(steps[2].Operation, Is.EqualTo(FirewallWriteOperation.ServiceDelete));
                Assert.That(Value(steps[2], FirewallWritePlaceholders.ServiceName), Is.EqualTo("udp_53"));
            }
        }

        [Test]
        public void ObjectCreate_FailsForObjectWithoutAddress()
        {
            AssertKind(FirewallWriteErrorKind.InvalidTaskData, () => Plan(Task(WfTaskType.object_create, Network("h1", null))));
        }

        [Test]
        public void CheckPointNames_ReplaceSlash()
        {
            List<FirewallWriteStep> steps = Plan(Task(WfTaskType.object_create, Network("net/24", "10.1.0.0/24")));
            Assert.That(Value(steps[0], FirewallWritePlaceholders.ObjectName), Is.EqualTo("net_24"));
        }

        [Test]
        public void GroupCreate_CreatesNewMembersFirst()
        {
            WfImplElement newHost = Network("new_host", "10.0.0.1");
            newHost.GroupName = "grp";
            WfImplElement existing = Network("existing", null, action: RequestAction.unchanged);
            existing.NetworkId = 5;

            List<FirewallWriteStep> steps = Plan(Task(WfTaskType.group_create, newHost, existing));

            using (Assert.EnterMultipleScope())
            {
                Assert.That(steps.Select(step => step.Operation), Is.EqualTo(kGroupCreateOperations));
                Assert.That(Value(steps[1], FirewallWritePlaceholders.GroupName), Is.EqualTo("grp"));
                Assert.That(Value(steps[1], FirewallWritePlaceholders.Members), Is.EqualTo("[\"new_host\",\"existing\"]"));
                Assert.That(Value(steps[1], FirewallWritePlaceholders.MembersNameObjects), Is.EqualTo("[{\"name\":\"new_host\"},{\"name\":\"existing\"}]"));
                Assert.That(Value(steps[1], FirewallWritePlaceholders.MembersLines), Is.EqualTo("new_host\nexisting"));
                Assert.That(steps[1].MembersToAdd, Is.EqualTo(kNewAndExisting));
            }
        }

        [Test]
        public void GroupModify_AddsAndRemovesMembers()
        {
            WfImplElement add = Network("new_host", "10.0.0.1");
            WfImplElement remove = Network("old", null, action: RequestAction.delete);
            WfImplElement keep = Network("kept", null, action: RequestAction.unchanged);
            WfImplTask task = Task(WfTaskType.group_modify, add, remove, keep);
            task.Title = "group-title";

            List<FirewallWriteStep> steps = Plan(task);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(steps.Select(step => step.Operation), Is.EqualTo(kGroupModifyOperations));
                Assert.That(Value(steps[1], FirewallWritePlaceholders.GroupName), Is.EqualTo("group-title"));
                Assert.That(Value(steps[1], FirewallWritePlaceholders.MembersToAdd), Is.EqualTo("[\"new_host\"]"));
                Assert.That(Value(steps[2], FirewallWritePlaceholders.MembersToRemove), Is.EqualTo("[\"old\"]"));
                Assert.That(steps[1].MembersToAdd, Is.EqualTo(kNewHost));
                Assert.That(steps[2].MembersToRemove, Is.EqualTo(kOldHost));
            }
        }

        [Test]
        public void GroupDelete_PlansOneStep()
        {
            WfImplTask task = Task(WfTaskType.group_delete);
            List<FirewallWriteStep> steps = Plan(task);
            Assert.That(steps.Single().Operation, Is.EqualTo(FirewallWriteOperation.GroupDelete));
        }

        [Test]
        public void Groups_RejectServiceMembersAndMissingNames()
        {
            WfImplTask withService = Task(WfTaskType.group_create, Service("svc", kTcp, 80));
            WfImplTask withoutName = Task(WfTaskType.group_create, Network(null, "10.0.0.1"));
            withoutName.Title = "";
            WfImplTask unnamedMember = Task(WfTaskType.group_create, Network(null, null, action: RequestAction.unchanged));
            using (Assert.EnterMultipleScope())
            {
                AssertKind(FirewallWriteErrorKind.Unsupported, () => Plan(withService));
                AssertKind(FirewallWriteErrorKind.InvalidTaskData, () => Plan(withoutName));
                AssertKind(FirewallWriteErrorKind.InvalidTaskData, () => Plan(unnamedMember));
            }
        }

        [Test]
        public void Access_RendersRuleValuesAndPosition()
        {
            WfImplElement source = Network("src", null, action: RequestAction.unchanged);
            source.NetworkId = 1;
            WfImplTask task = Task(WfTaskType.access, source, Network("dst", "10.9.9.9", field: ElemFieldType.destination), Service("https", kTcp, 443));
            task.RuleAction = 2;
            task.Tracking = 2;

            List<FirewallWriteStep> steps = Plan(task, placement: new FirewallRulePlacement(FirewallRuleAnchor.Above, "uid-9", "layer-uid"));
            FirewallWriteStep rule = steps[^1];

            using (Assert.EnterMultipleScope())
            {
                Assert.That(steps[0].Operation, Is.EqualTo(FirewallWriteOperation.HostCreate));
                Assert.That(rule.Operation, Is.EqualTo(FirewallWriteOperation.RuleCreate));
                Assert.That(Value(rule, FirewallWritePlaceholders.RuleSources), Is.EqualTo("[\"src\"]"));
                Assert.That(Value(rule, FirewallWritePlaceholders.RuleDestinations), Is.EqualTo("[\"dst\"]"));
                Assert.That(Value(rule, FirewallWritePlaceholders.RuleServices), Is.EqualTo("[\"https\"]"));
                Assert.That(Value(rule, FirewallWritePlaceholders.RuleAction), Is.EqualTo("Drop"));
                Assert.That(Value(rule, FirewallWritePlaceholders.RuleTracking), Is.EqualTo("None"));
                Assert.That(Value(rule, FirewallWritePlaceholders.RulePosition), Is.EqualTo("{\"above\":\"uid-9\"}"));
                Assert.That(Value(rule, FirewallWritePlaceholders.LayerName), Is.EqualTo("layer-uid"));
                Assert.That(Value(rule, FirewallWritePlaceholders.RuleProtocol), Is.EqualTo("TCP"));
            }
        }

        /// <summary>Missing rule elements and action are not widened to any and accept: their placeholders have no value.</summary>
        [Test]
        public void Access_WithoutElementsOrActionLeavesThePlaceholdersWithoutValue()
        {
            FirewallWriteStep rule = Plan(Task(WfTaskType.access), FirewallVendors.kFortiOsGateway).Single();
            using (Assert.EnterMultipleScope())
            {
                Assert.That(Missing(rule, FirewallWritePlaceholders.RuleSourcesNameObjects), Does.Contain("no source element"));
                Assert.That(Missing(rule, FirewallWritePlaceholders.RuleDestinations), Does.Contain("no destination element"));
                Assert.That(Missing(rule, FirewallWritePlaceholders.RuleServices), Does.Contain("no service element"));
                Assert.That(Missing(rule, FirewallWritePlaceholders.RuleServicesCsv), Does.Contain("no service element"));
                Assert.That(Missing(rule, FirewallWritePlaceholders.RuleProtocol), Does.Contain("no service element"));
                Assert.That(Missing(rule, FirewallWritePlaceholders.RuleAction), Is.EqualTo("the task has no rule action"));
                Assert.That(Missing(rule, FirewallWritePlaceholders.RuleUid), Does.Contain("no uid"));
                Assert.That(Value(rule, FirewallWritePlaceholders.RuleSourcesToAdd), Is.EqualTo("[]"));
                Assert.That(Value(rule, FirewallWritePlaceholders.RuleTracking), Is.EqualTo("all"));
                Assert.That(Value(rule, FirewallWritePlaceholders.RulePosition), Is.EqualTo("\"bottom\""));
                Assert.That(Value(rule, FirewallWritePlaceholders.LayerName), Is.EqualTo("Network"));
            }
        }

        [TestCase(kTcp, kUdp, "TCP/UDP")]
        [TestCase(kTcp, kTcp, "TCP")]
        public void RuleProtocol_IsOneProtocolOrTcpAndUdp(int firstProtocol, int secondProtocol, string expected)
        {
            WfImplTask task = Task(WfTaskType.access, Service("a", firstProtocol, 1), Service("b", secondProtocol, 2));
            Assert.That(Value(Plan(task, FirewallVendors.kOpnSense).Single(), FirewallWritePlaceholders.RuleProtocol), Is.EqualTo(expected));
        }

        [Test]
        public void RuleProtocol_OtherMixesHaveNoValue()
        {
            WfImplTask task = Task(WfTaskType.access, Service("a", kTcp, 1), Service("ping", kIcmp, 0));
            Assert.That(Missing(Plan(task, FirewallVendors.kOpnSense).Single(), FirewallWritePlaceholders.RuleProtocol), Does.Contain("several protocols"));
        }

        [Test]
        public void FortiOs_ChangesGroupMembersOneByOne()
        {
            WfImplElement first = Network("m1", null);
            first.GroupName = "grp";
            WfImplElement second = Network("m2", null);
            second.GroupName = "grp";
            List<FirewallWriteStep> steps = Plan(Task(WfTaskType.group_modify, first, second, Network("old", null, action: RequestAction.delete)),
                FirewallVendors.kFortiOsGateway);
            using (Assert.EnterMultipleScope())
            {
                Assert.That(steps.Select(step => step.Operation), Is.EqualTo(kFortiOsMemberOperations));
                Assert.That(steps.Select(step => Value(step, FirewallWritePlaceholders.MemberName)), Is.EqualTo(kFortiOsMemberNames));
                Assert.That(Missing(Plan(Task(WfTaskType.group_modify, first, second)).Single(), FirewallWritePlaceholders.MemberName),
                    Does.Contain("exactly one member"));
            }
        }

        [TestCase("10.0.0.2", null, "10.0.0.2/32")]
        [TestCase("10.0.0.2/32", null, "10.0.0.2/32")]
        [TestCase("10.0.1.7/24", null, "10.0.1.0/24")]
        [TestCase("10.0.0.1/32", "10.0.0.6/32", "10.0.0.1/32\n10.0.0.2/31\n10.0.0.4/31\n10.0.0.6/32")]
        [TestCase("10.0.0.0", "10.0.0.255", "10.0.0.0/24")]
        [TestCase("0.0.0.0", "255.255.255.255", "0.0.0.0/0")]
        [TestCase("255.255.255.254", "255.255.255.255", "255.255.255.254/31")]
        [TestCase("2001:DB8::1", null, "2001:db8::1/128")]
        [TestCase("2001:db8::", "2001:db8::ff", "2001:db8::/120")]
        [TestCase("2001:db8::ff", "2001:db8::100", "2001:db8::ff/128\n2001:db8::100/128")]
        public void OpnSense_GroupCreateWritesCidrEntriesWithoutMemberAliases(string ip, string? ipEnd, string expectedLines)
        {
            WfImplElement member = Network("srv", ip, ipEnd);
            member.GroupName = "grp";
            WfImplElement duplicate = Network("srv-again", ip, ipEnd);
            List<FirewallWriteStep> steps = Plan(Task(WfTaskType.group_create, member, duplicate), FirewallVendors.kOpnSense);
            using (Assert.EnterMultipleScope())
            {
                Assert.That(steps.Single().Operation, Is.EqualTo(FirewallWriteOperation.GroupCreate));
                Assert.That(Value(steps[0], FirewallWritePlaceholders.MembersLines), Is.EqualTo(expectedLines));
            }
        }

        [Test]
        public void OpnSense_GroupModifyChangesOneCidrEntryPerCall()
        {
            WfImplElement range = Network("range", "10.0.0.1/32", "10.0.0.3/32");
            range.GroupName = "grp";
            WfImplElement old = Network("old", "10.0.1.0/24", action: RequestAction.delete);
            List<FirewallWriteStep> steps = Plan(Task(WfTaskType.group_modify, range, old), FirewallVendors.kOpnSense);
            using (Assert.EnterMultipleScope())
            {
                Assert.That(steps.Select(step => step.Operation), Is.EqualTo(kOpnSenseMemberOperations));
                Assert.That(steps.Select(step => Value(step, FirewallWritePlaceholders.MemberName)), Is.EqualTo(kOpnSenseMemberEntries));
                Assert.That(steps.Select(step => step.TargetName).Distinct().Single(), Is.EqualTo("grp"));
            }
        }

        [TestCase("10.0.0.2/32", "10.0.0.2")]
        [TestCase("2001:db8::1/128", "2001:db8::1")]
        [TestCase("::1/128", "::1/128")]
        [TestCase("::ffff:10.0.0.1/128", "::ffff:10.0.0.1/128")]
        [TestCase("10.0.0.2/31", "10.0.0.2/31")]
        [TestCase("2001:db8::/120", "2001:db8::/120")]
        [TestCase("0.0.0.0/0", "0.0.0.0/0")]
        [TestCase("not-an-entry", "not-an-entry")]
        public void OpnSense_AddressUtilityEntryDropsOnlyFullLengthPrefix(string groupEntry, string expected)
        {
            Assert.That(FirewallElementValues.AddressUtilityEntry(groupEntry), Is.EqualTo(expected));
        }

        [TestCase(null, null, FirewallWriteErrorKind.Unsupported)]
        [TestCase("fe80::1%eth0", null, FirewallWriteErrorKind.InvalidTaskData)]
        [TestCase("10.0.0.1/33", null, FirewallWriteErrorKind.InvalidTaskData)]
        [TestCase("2001:db8::/129", null, FirewallWriteErrorKind.InvalidTaskData)]
        [TestCase("10.0.0.9", "10.0.0.1", FirewallWriteErrorKind.InvalidTaskData)]
        [TestCase("10.0.0.1", "2001:db8::1", FirewallWriteErrorKind.InvalidTaskData)]
        [TestCase("not-an-address", null, FirewallWriteErrorKind.InvalidTaskData)]
        public void OpnSense_RefusesMembersWithoutValidAddress(string? ip, string? ipEnd, FirewallWriteErrorKind kind)
        {
            WfImplElement member = Network("member", ip, ipEnd);
            member.GroupName = "grp";
            AssertKind(kind, () => Plan(Task(WfTaskType.group_modify, member), FirewallVendors.kOpnSense));
            AssertKind(kind, () => Plan(Task(WfTaskType.group_create, member), FirewallVendors.kOpnSense));
        }

        [Test]
        public void FortiManager_EscapesSlashOnlyInUrlNames()
        {
            WfImplElement member = Network("net/24", "10.0.0.0/24");
            member.GroupName = "grp/a";
            List<FirewallWriteStep> fortiManager = Plan(Task(WfTaskType.group_create, member), FirewallVendors.kFortiManager5ff);
            List<FirewallWriteStep> fortiOs = Plan(Task(WfTaskType.group_create, member), FirewallVendors.kFortiOsGateway);
            using (Assert.EnterMultipleScope())
            {
                Assert.That(Value(fortiManager[0], FirewallWritePlaceholders.ObjectName), Is.EqualTo("net/24"));
                Assert.That(Value(fortiManager[0], FirewallWritePlaceholders.ObjectNameInUrl), Is.EqualTo("net\\/24"));
                Assert.That(Value(fortiManager[1], FirewallWritePlaceholders.GroupNameInUrl), Is.EqualTo("grp\\/a"));
                Assert.That(Value(fortiOs[1], FirewallWritePlaceholders.GroupNameInUrl), Is.EqualTo("grp/a"));
            }
        }

        [Test]
        public void Ipv6Objects_UseTheIpv6OperationsAndHaveNoDottedNetmask()
        {
            List<FirewallWriteStep> steps = Plan(Task(WfTaskType.object_create, Network("n6", "2001:db8::/64"), Network("n4", "10.1.0.0/24")));
            List<FirewallWriteStep> others = Plan(Task(WfTaskType.object_modify, Network("h6", "2001:db8::1", action: RequestAction.modify),
                Network("r6", "2001:db8::1", "2001:db8::9", action: RequestAction.delete)));
            using (Assert.EnterMultipleScope())
            {
                Assert.That(steps[0].Operation, Is.EqualTo(FirewallWriteOperation.Ipv6NetworkCreate));
                Assert.That(steps[1].Operation, Is.EqualTo(FirewallWriteOperation.NetworkCreate));
                Assert.That(others.Select(step => step.Operation), Is.EqualTo(kIpv6ModifyAndDelete));
                Assert.That(steps[0].IsIpv6, Is.True);
                Assert.That(Value(steps[0], FirewallWritePlaceholders.IpCidr), Is.EqualTo("2001:db8::/64"));
                Assert.That(Missing(steps[0], FirewallWritePlaceholders.Netmask), Does.Contain("IPv6"));
                Assert.That(steps[1].IsIpv6, Is.False);
                Assert.That(Value(steps[1], FirewallWritePlaceholders.Netmask), Is.EqualTo("255.255.255.0"));
            }
        }

        [Test]
        public void Azure_WritesIntoItsOwnRuleCollectionGroup()
        {
            FirewallWriteStep rule = Plan(Task(WfTaskType.access), FirewallVendors.kAzureFirewall).Single();
            FirewallWriteStep positioned = Plan(Task(WfTaskType.access), FirewallVendors.kAzureFirewall,
                new FirewallRulePlacement(FirewallRuleAnchor.Bottom, null, "rcg-1")).Single();
            using (Assert.EnterMultipleScope())
            {
                Assert.That(Value(rule, FirewallWritePlaceholders.LayerName), Is.EqualTo("FWO"));
                Assert.That(Value(rule, FirewallWritePlaceholders.PolicyName), Is.EqualTo("Standard"));
                Assert.That(Value(positioned, FirewallWritePlaceholders.LayerName), Is.EqualTo("rcg-1"));
            }
        }

        [Test]
        public void Access_FailsForRuleElementWithoutName()
        {
            AssertKind(FirewallWriteErrorKind.InvalidTaskData, () => Plan(Task(WfTaskType.access, Network(null, "10.0.0.1", action: RequestAction.unchanged))));
        }

        /// <summary>
        /// Modelling requests name app roles and network areas only by their group name: the rule references the group,
        /// and no object is created for it.
        /// </summary>
        [Test]
        public void Access_ReferencesModelledGroupsByTheirGroupName()
        {
            WfImplElement appRole = Network(null, null);
            appRole.GroupName = "AR5005630-001";
            WfImplElement networkArea = Network(null, null, field: ElemFieldType.destination);
            networkArea.GroupName = " NA50 ";
            WfImplTask task = Task(WfTaskType.access, appRole, networkArea, Service("https", kTcp, 443));

            List<FirewallWriteStep> steps = Plan(task);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(steps.Single().Operation, Is.EqualTo(FirewallWriteOperation.RuleCreate));
                Assert.That(Value(steps[0], FirewallWritePlaceholders.RuleSources), Is.EqualTo("[\"AR5005630-001\"]"));
                Assert.That(Value(steps[0], FirewallWritePlaceholders.RuleDestinations), Is.EqualTo("[\"NA50\"]"));
            }
        }

        /// <summary>
        /// An existing object named by the substitution of a modelling placeholder, e.g. an access role, is referenced by its
        /// own name: the slash replacement for objects FWO creates does not apply.
        /// </summary>
        [Test]
        public void Access_ReferencesExistingObjectsByTheirVerbatimName()
        {
            WfImplElement accessRole = Network(null, null);
            accessRole.GroupName = "Office365/Users";
            accessRole.KeepNameVerbatim = true;
            WfImplElement areaGroup = Network(null, null, field: ElemFieldType.destination);
            areaGroup.GroupName = "NA/50";
            WfImplTask task = Task(WfTaskType.access, accessRole, areaGroup, Service("https", kTcp, 443));

            List<FirewallWriteStep> steps = Plan(task);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(Value(steps[0], FirewallWritePlaceholders.RuleSources), Is.EqualTo("[\"Office365/Users\"]"));
                Assert.That(Value(steps[0], FirewallWritePlaceholders.RuleDestinations), Is.EqualTo("[\"NA_50\"]"));
            }
        }

        [Test]
        public void Azure_ObjectWithoutAddressNamedVerbatim_IsUnsupported()
        {
            WfImplElement accessRole = Network(null, null);
            accessRole.GroupName = "a_testUser";
            accessRole.KeepNameVerbatim = true;
            WfImplTask task = Task(WfTaskType.access, accessRole, Network("d", "10.0.1.1", field: ElemFieldType.destination), Service(null, kTcp, 443));
            task.RuleAction = 1;

            AssertKind(FirewallWriteErrorKind.Unsupported, () => Plan(task, FirewallVendors.kAzureFirewall));
        }

        [Test]
        public void Azure_UsesAddressesAndCreatesNoObjects()
        {
            WfImplTask task = Task(WfTaskType.access, Network(null, "10.0.0.0/24"), Network("d", "10.0.1.1", field: ElemFieldType.destination),
                Service(null, kTcp, 443));

            task.RuleAction = 1;
            List<FirewallWriteStep> steps = Plan(task, FirewallVendors.kAzureFirewall);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(steps.Single().Operation, Is.EqualTo(FirewallWriteOperation.RuleCreate));
                Assert.That(Value(steps[0], FirewallWritePlaceholders.RuleSourceAddresses), Is.EqualTo("[\"10.0.0.0/24\"]"));
                Assert.That(Value(steps[0], FirewallWritePlaceholders.RuleDestinationAddresses), Is.EqualTo("[\"10.0.1.1/32\"]"));
                Assert.That(Value(steps[0], FirewallWritePlaceholders.RuleServicePorts), Is.EqualTo("[\"443\"]"));
                Assert.That(Value(steps[0], FirewallWritePlaceholders.RuleAction), Is.EqualTo("Allow"));
            }
        }

        [Test]
        public void AzureGroup_UsesMemberAddresses()
        {
            WfImplElement member = Network(null, "10.0.0.5");
            member.GroupName = "ipg";
            FirewallWriteStep group = Plan(Task(WfTaskType.group_create, member), FirewallVendors.kAzure).Single();
            using (Assert.EnterMultipleScope())
            {
                Assert.That(Value(group, FirewallWritePlaceholders.MemberAddresses), Is.EqualTo("[\"10.0.0.5/32\"]"));
                Assert.That(group.MembersToAdd.Single(), Is.EqualTo("10.0.0.5/32"));
            }
        }

        [Test]
        public void RuleModify_SplitsAddedAndRemovedElements()
        {
            WfImplTask task = Task(WfTaskType.rule_modify, Rule("uid-1"), Network("add", null), Network("drop", null, action: RequestAction.delete),
                Network("keep", null, field: ElemFieldType.destination, action: RequestAction.unchanged), Service("https", kTcp, 443, action: RequestAction.unchanged));

            FirewallWriteStep rule = Plan(task).Single();

            using (Assert.EnterMultipleScope())
            {
                Assert.That(rule.Operation, Is.EqualTo(FirewallWriteOperation.RuleModify));
                Assert.That(Value(rule, FirewallWritePlaceholders.RuleUid), Is.EqualTo("uid-1"));
                Assert.That(Value(rule, FirewallWritePlaceholders.RuleSources), Is.EqualTo("[\"add\"]"));
                Assert.That(Value(rule, FirewallWritePlaceholders.RuleSourcesToAdd), Is.EqualTo("[\"add\"]"));
                Assert.That(Value(rule, FirewallWritePlaceholders.RuleSourcesToRemove), Is.EqualTo("[\"drop\"]"));
                Assert.That(Value(rule, FirewallWritePlaceholders.RuleDestinationsToAdd), Is.EqualTo("[]"));
                Assert.That(Value(rule, FirewallWritePlaceholders.RuleSourcesCsv), Is.EqualTo("add"));
            }
        }

        /// <summary>
        /// Check Point sets the sources, destinations and services of a rule to modify as whole lists, like every other
        /// vendor: set-access-rule allows only one action per field and call, so add and remove together are refused.
        /// </summary>
        [Test]
        public void RuleModify_CheckPointSetsTheCompleteTargetState()
        {
            WfImplTask task = Task(WfTaskType.rule_modify, Rule("uid-1"), Network("keep", null, action: RequestAction.unchanged),
                Network("drop", null, action: RequestAction.delete), Network("dst", null, field: ElemFieldType.destination, action: RequestAction.unchanged),
                Service("https", kTcp, 443, action: RequestAction.unchanged), Service("ssh", kTcp, 22));

            FirewallWriteStep rule = Plan(task).Single();
            string? template = FirewallWriteDefaults.GetTemplate(FirewallVendors.kCheckPointR8x, FirewallWriteOperation.RuleModify);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(Value(rule, FirewallWritePlaceholders.RuleSources), Is.EqualTo("[\"keep\"]"));
                Assert.That(Value(rule, FirewallWritePlaceholders.RuleServices), Is.EqualTo("[\"https\",\"ssh\"]"));
                Assert.That(template, Does.Contain("\"source\":@@RULE_SOURCES@@"));
                Assert.That(template, Does.Not.Contain("\"add\""));
                Assert.That(template, Does.Not.Contain("\"remove\""));
            }
        }

        [TestCase(ElemFieldType.source)]
        [TestCase(ElemFieldType.destination)]
        public void RuleModify_WithoutACurrentElementOnASide_IsRefused(ElemFieldType emptySide)
        {
            ElemFieldType otherSide = emptySide == ElemFieldType.source ? ElemFieldType.destination : ElemFieldType.source;
            WfImplTask onlyRemoved = Task(WfTaskType.rule_modify, Rule("uid-1"), Network("gone", null, field: emptySide, action: RequestAction.delete),
                Network("other", null, field: otherSide, action: RequestAction.unchanged), Service("https", kTcp, 443, action: RequestAction.unchanged));

            FirewallWriteException? exception = Assert.Throws<FirewallWriteException>(() => Plan(onlyRemoved));

            using (Assert.EnterMultipleScope())
            {
                Assert.That(exception?.Error.Kind, Is.EqualTo(FirewallWriteErrorKind.InvalidTaskData));
                Assert.That(exception?.Message, Does.Contain($"no current {emptySide}"));
            }
        }

        [Test]
        public void RuleModify_WithoutServices_IsRefusedForEveryVendor()
        {
            WfImplTask withoutServices = Task(WfTaskType.rule_modify, Rule("uid-1"), Network("src", null, action: RequestAction.unchanged),
                Network("dst", null, field: ElemFieldType.destination, action: RequestAction.unchanged));

            using (Assert.EnterMultipleScope())
            {
                AssertKind(FirewallWriteErrorKind.InvalidTaskData, () => Plan(withoutServices));
                AssertKind(FirewallWriteErrorKind.InvalidTaskData, () => Plan(withoutServices, FirewallVendors.kFortiOsGateway));
            }
        }

        [Test]
        public void RuleTasks_NeedRuleUids()
        {
            using (Assert.EnterMultipleScope())
            {
                AssertKind(FirewallWriteErrorKind.InvalidTaskData, () => Plan(Task(WfTaskType.rule_modify)));
                AssertKind(FirewallWriteErrorKind.InvalidTaskData, () => Plan(Task(WfTaskType.rule_delete)));
            }
        }

        [Test]
        public void RuleDelete_PlansOneStepPerRule()
        {
            List<FirewallWriteStep> steps = Plan(Task(WfTaskType.rule_delete, Rule("a"), Rule("b"), Rule("a")));
            using (Assert.EnterMultipleScope())
            {
                Assert.That(steps.Select(step => step.Operation), Is.EqualTo(kRuleDeleteOperations));
                Assert.That(Value(steps[1], FirewallWritePlaceholders.RuleUid), Is.EqualTo("b"));
            }
        }

        [Test]
        public void UnsupportedTaskType_Fails()
        {
            AssertKind(FirewallWriteErrorKind.Unsupported, () => Plan(Task(WfTaskType.generic)));
        }

        [Test]
        public void FortiManagerContext_SplitsDeviceAndVdom()
        {
            FirewallWriteStep step = Plan(Task(WfTaskType.group_delete), FirewallVendors.kFortiAdom5ff).Single();
            using (Assert.EnterMultipleScope())
            {
                Assert.That(Value(step, FirewallWritePlaceholders.DeviceName), Is.EqualTo("gw1"));
                Assert.That(Value(step, FirewallWritePlaceholders.VdomName), Is.EqualTo("vd1"));
                Assert.That(Value(step, FirewallWritePlaceholders.PolicyName), Is.EqualTo("Standard"));
            }
        }

        [TestCase("gw", "gw", "root")]
        [TestCase("gw_", "gw_", "root")]
        [TestCase("a_b_c", "a_b", "c")]
        public void SplitDeviceAndVdom(string gatewayName, string device, string vdom)
        {
            Assert.That(FirewallVendorProfile.SplitDeviceAndVdom(gatewayName), Is.EqualTo((device, vdom)));
        }

        [Test]
        public void Placement_RendersAllAnchors()
        {
            using (Assert.EnterMultipleScope())
            {
                Assert.That(new FirewallRulePlacement(FirewallRuleAnchor.Top).ToJson(), Is.EqualTo("\"top\""));
                Assert.That(new FirewallRulePlacement(FirewallRuleAnchor.Below, "u").ToJson(), Is.EqualTo("{\"below\":\"u\"}"));
                Assert.That(new FirewallRulePlacement(FirewallRuleAnchor.Bottom, SectionUid: "s").ToJson(), Is.EqualTo("{\"bottom\":\"s\"}"));
                Assert.That(new FirewallRulePlacement(FirewallRuleAnchor.Below, "u", SectionUid: "s").ToJson(), Is.EqualTo("{\"below\":\"u\"}"),
                    "a rule anchor is more precise than its section");
                Assert.Throws<InvalidOperationException>(() => new FirewallRulePlacement(FirewallRuleAnchor.Above).ToJson());
                Assert.That(new EndOfRulebasePlacementProvider().GetPlacement(new WfImplTask()), Is.Null);
            }
        }

        private static FirewallPlaceholderValue InstallOn(FirewallWriteContext context) =>
            ImplTaskStepPlanner.ContextValues(Task(WfTaskType.access), context, null)[FirewallWritePlaceholders.InstallOn];

        private static GatewayDeviceSpecificSettings InstallOnSetting(ProvisioningInstallOn installOn) => new() { InstallOn = installOn };

        [TestCase(ProvisioningInstallOn.Any)]
        [TestCase(ProvisioningInstallOn.Undefined)]
        public void InstallOn_AnyUsesPolicyTargetsOnCheckPoint(ProvisioningInstallOn installOn)
        {
            FirewallWriteContext context = Context(FirewallVendors.kCheckPointR8x, InstallOnSetting(installOn));
            Assert.That(InstallOn(context).Value, Is.EqualTo("[\"Policy Targets\"]"));
        }

        [Test]
        public void InstallOn_GatewaysInPathUsesGatewayUidElseName()
        {
            FirewallWriteContext withUid = Context(FirewallVendors.kCheckPointR8x, InstallOnSetting(ProvisioningInstallOn.GatewaysInPath));
            withUid.Gateway!.Uid = "gw-uid";
            FirewallWriteContext withoutUid = Context(FirewallVendors.kCheckPointR8x, InstallOnSetting(ProvisioningInstallOn.GatewaysInPath));
            using (Assert.EnterMultipleScope())
            {
                Assert.That(InstallOn(withUid).Value, Is.EqualTo("[\"gw-uid\"]"));
                Assert.That(InstallOn(withoutUid).Value, Is.EqualTo("[\"gw1_vd1\"]"));
            }
        }

        [Test]
        public void InstallOn_GatewaysInPathUsesAllInstallOnGateways()
        {
            FirewallWriteContext single = Context(FirewallVendors.kCheckPointR8x, InstallOnSetting(ProvisioningInstallOn.GatewaysInPath));
            Device first = new() { Id = 1, Uid = "uid-b", Name = "gw-b" };
            Device second = new() { Id = 2, Uid = "uid-c", Name = "gw-c" };
            Device sameAsFirst = new() { Id = 3, Uid = "uid-b", Name = "gw-b-again" };
            List<Device> installOnGateways = [first, second, sameAsFirst];
            FirewallWriteContext group = single with { InstallOnGateways = installOnGateways };
            Assert.That(InstallOn(group).Value, Is.EqualTo("[\"uid-b\",\"uid-c\"]"));
        }

        private const int kSecondGatewayId = 300;
        private static readonly List<int> kSharedRuleGatewayIds = [kGatewayId, kSecondGatewayId];
        private static readonly List<int> kForeignGatewayIds = [999];
        private static readonly List<int> kNoGatewayIds = [];

        [TestCase(ProvisioningInstallOn.Any, true, """["uid-b","uid-c"]""")]
        [TestCase(ProvisioningInstallOn.Undefined, true, """["uid-b","uid-c"]""")]
        [TestCase(ProvisioningInstallOn.Any, false, """["Policy Targets"]""")]
        [TestCase(ProvisioningInstallOn.Undefined, false, """["Policy Targets"]""")]
        [TestCase(ProvisioningInstallOn.GatewaysInPath, false, """["uid-b","uid-c"]""")]
        public async Task InstallOn_WriterRendersTargetsForThePlacement(ProvisioningInstallOn setting, bool forceInstallOnGateways, string expected)
        {
            FirewallWriteContext context = Context(FirewallVendors.kCheckPointR8x, InstallOnSetting(setting));
            context.Gateway!.Uid = "uid-b";
            context.Management.Devices = [.. context.Management.Devices, new Device { Id = kSecondGatewayId, Uid = "uid-c" }];
            FirewallSimulation simulation = new() { Handler = request => Ok(request.Resource == "login" ? """{"sid":"sid-1"}""" : "{}") };
            FirewallWriter writer = new(new FixedFirewallWriteDataSource(context), new SimulatedFirewallWriteClientFactory(simulation));
            WfImplTask task = Task(WfTaskType.access, Network("src", null), Network("dst", null, field: ElemFieldType.destination), Service("https", 6, 443));
            task.RuleAction = 1;

            ModifyFirewallResult result = await writer.ModifyFirewall(task, kSharedRuleGatewayIds, forceInstallOnGateways);

            Assert.That(result.Success, Is.True, result.Message);
            RecordedFirewallRequest rule = simulation.Requests.Single(request => request.Resource == "add-access-rule");
            Assert.That(JsonNode.Parse(rule.Body!)!["install-on"]?.ToJsonString(), Is.EqualTo(expected));
        }

        [Test]
        public void InstallOn_SharedRuleIsInstalledOnTheGatewaysOfAllItsTasks()
        {
            FirewallWriteContext context = Context(FirewallVendors.kCheckPointR8x, InstallOnSetting(ProvisioningInstallOn.GatewaysInPath));
            Device secondGateway = new() { Id = kSecondGatewayId, Uid = "uid-c", Name = "gw-c" };
            context.Management.Devices = [.. context.Management.Devices, secondGateway];
            context.Gateway!.Uid = "uid-b";
            FirewallWriteContext shared = context.WithInstallOnGateways(kSharedRuleGatewayIds);
            using (Assert.EnterMultipleScope())
            {
                Assert.That(InstallOn(shared).Value, Is.EqualTo("[\"uid-b\",\"uid-c\"]"));
                Assert.That(shared.Gateway, Is.SameAs(context.Gateway));
                Assert.That(context.WithInstallOnGateways(kNoGatewayIds), Is.SameAs(context));
                Assert.That(context.WithInstallOnGateways(null), Is.SameAs(context));
                Assert.Throws<FirewallWriteException>(() => context.WithInstallOnGateways(kForeignGatewayIds));
            }
        }

        [Test]
        public void InstallOn_GatewaysInPathWithoutGatewayHasNoValue()
        {
            FirewallWriteContext withGateway = Context(FirewallVendors.kCheckPointR8x, InstallOnSetting(ProvisioningInstallOn.GatewaysInPath));
            FirewallWriteContext withoutGateway = new() { Management = withGateway.Management, Settings = withGateway.Settings };
            using (Assert.EnterMultipleScope())
            {
                Assert.That(InstallOn(withoutGateway).MissingReason, Does.Contain("no gateway"));
                Assert.That(withoutGateway.EffectiveInstallOnGateways, Is.Empty);
            }
        }

        [Test]
        public void InstallOn_VendorWithoutAllTargetsValueUsesGateways()
        {
            FirewallWriteContext context = Context(FirewallVendors.kOpnSense, InstallOnSetting(ProvisioningInstallOn.Any));
            Assert.That(InstallOn(context).Value, Is.EqualTo("[\"gw1_vd1\"]"));
        }

        [Test]
        public void InstallOn_CheckPointRuleCreateTemplateUsesPlaceholder()
        {
            string? ruleCreate = FirewallWriteDefaults.GetTemplate(FirewallVendors.kCheckPointR8x, FirewallWriteOperation.RuleCreate);
            string? ruleModify = FirewallWriteDefaults.GetTemplate(FirewallVendors.kCheckPointR8x, FirewallWriteOperation.RuleModify);
            using (Assert.EnterMultipleScope())
            {
                Assert.That(ruleCreate, Does.Contain("\"install-on\":" + FirewallWritePlaceholders.InstallOn));
                Assert.That(ruleModify, Does.Not.Contain(FirewallWritePlaceholders.InstallOn));
            }
        }

        private static readonly Dictionary<string, string> kNoRuleLayers = [];

        private static FirewallWriteContext WithRuleLayers(int deviceTypeId, Dictionary<string, string> ruleLayerUids)
        {
            return Context(deviceTypeId) with { RuleLayerUids = ruleLayerUids };
        }

        [Test]
        public void ExistingRules_AreAddressedInTheirImportedLayer()
        {
            Dictionary<string, string> ruleLayerUids = new() { { "a", "layer-a" }, { "b", "layer-b" } };
            FirewallWriteContext context = WithRuleLayers(FirewallVendors.kCheckPointR8x, ruleLayerUids);
            List<FirewallWriteStep> deleteSteps = ImplTaskStepPlanner.Plan(Task(WfTaskType.rule_delete, Rule("a"), Rule("b")), context, null);
            WfImplTask modifyTask = Task(WfTaskType.rule_modify, Rule("b"), Network("src", null, action: RequestAction.unchanged),
                Network("dst", null, field: ElemFieldType.destination, action: RequestAction.unchanged), Service("https", kTcp, 443, action: RequestAction.unchanged));
            FirewallWriteStep modifyStep = ImplTaskStepPlanner.Plan(modifyTask, context, null).Single();
            using (Assert.EnterMultipleScope())
            {
                Assert.That(Value(deleteSteps[0], FirewallWritePlaceholders.LayerName), Is.EqualTo("layer-a"));
                Assert.That(Value(deleteSteps[1], FirewallWritePlaceholders.LayerName), Is.EqualTo("layer-b"));
                Assert.That(Value(modifyStep, FirewallWritePlaceholders.LayerName), Is.EqualTo("layer-b"));
            }
        }

        [Test]
        public void ExistingRule_MissingInTheImportIsNotWritten()
        {
            Dictionary<string, string> ruleLayerUids = new() { { "a", "layer-a" } };
            FirewallWriteContext context = WithRuleLayers(FirewallVendors.kCheckPointR8x, ruleLayerUids);
            FirewallWriteStep step = ImplTaskStepPlanner.Plan(Task(WfTaskType.rule_delete, Rule("gone")), context, null).Single();
            using (Assert.EnterMultipleScope())
            {
                Assert.That(Missing(step, FirewallWritePlaceholders.LayerName), Does.Contain("'gone' is not found in the imported configuration"));
                Assert.That(step.Values[FirewallWritePlaceholders.LayerName].MissingKind, Is.EqualTo(FirewallWriteErrorKind.Configuration));
            }
        }

        [Test]
        public void ExistingRule_OfVendorWithoutImportedLayerKeepsTheContextLayer()
        {
            FirewallWriteContext context = WithRuleLayers(FirewallVendors.kOpnSense, kNoRuleLayers);
            FirewallWriteStep step = ImplTaskStepPlanner.Plan(Task(WfTaskType.rule_delete, Rule("a")), context, null).Single();
            Assert.That(Value(step, FirewallWritePlaceholders.LayerName), Is.EqualTo("Network"));
        }

        [Test]
        public void MemberMerge_KeepsOrderAndIgnoresCase()
        {
            FirewallWriteStep step = new(FirewallWriteOperation.GroupAddMembers);
            step.MembersToAdd.Add("B");
            step.MembersToAdd.Add("c");
            step.MembersToRemove.Add("A");
            List<string> current = ["a", "b"];
            Assert.That(FirewallMemberMerge.Merge(current, step), Is.EqualTo(kMergedMembers));
        }
    }
}
