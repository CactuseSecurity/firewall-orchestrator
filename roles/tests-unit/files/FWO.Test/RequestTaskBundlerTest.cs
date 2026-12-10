using FWO.Data;
using FWO.Data.Workflow;
using FWO.Services.Workflow;
using NetTools;
using NUnit.Framework;

namespace FWO.Test
{
    internal class RequestTaskBundlerTest
    {
        private static readonly long[] kCommonTaskIds = [1, 2, 3];

        [Test]
        public void BuildBundleAssignments_AssignsCommonIdForTwoOutOfThreeMatches()
        {
            WfReqTask first = CreateTask(1, "10.0.0.1", "10.0.1.1", 443);
            WfReqTask second = CreateTask(2, "10.0.0.1", "10.0.1.2", 443);
            WfReqTask third = CreateTask(3, "10.0.0.2", "10.0.1.3", 8443);

            Dictionary<long, string> assignments = new RequestTaskBundler().BuildBundleAssignments([first, second, third], BundleTaskType.TwoOutOfThree);

            Assert.That(assignments.Keys, Is.EquivalentTo(new long[] { 1, 2 }));
            Assert.That(assignments[1], Is.EqualTo(assignments[2]));
        }

        [TestCase("true", "false", false)]
        [TestCase("false", "true", false)]
        [TestCase(null, "false", true)]
        [TestCase("false", null, true)]
        [TestCase("unparseable", "false", true)]
        [TestCase("unparseable", "true", false)]
        public void BuildBundleAssignments_UsesEffectiveCommonServiceMarker(string? firstMarker, string? secondMarker, bool shouldBundle)
        {
            WfReqTask first = CreateTask(1, "10.0.0.1", "10.0.1.1", 443);
            WfReqTask second = CreateTask(2, "10.0.0.1", "10.0.1.2", 443);
            if (firstMarker != null)
            {
                first.SetAddInfo(AdditionalInfoKeys.IsCommonServiceRule, firstMarker);
            }
            if (secondMarker != null)
            {
                second.SetAddInfo(AdditionalInfoKeys.IsCommonServiceRule, secondMarker);
            }

            Dictionary<long, string> assignments = new RequestTaskBundler().BuildBundleAssignments([first, second], BundleTaskType.TwoOutOfThree);

            Assert.That(assignments.Count, Is.EqualTo(shouldBundle ? 2 : 0));
            if (shouldBundle)
            {
                Assert.That(assignments[1], Is.EqualTo(assignments[2]));
            }
        }

        [Test]
        public void BuildBundleAssignments_PreservesTrueMarkerWhenGrowingBundle()
        {
            List<WfReqTask> tasks = [.. Enumerable.Range(1, 4)
                .Select(id => CreateTask(id, "10.0.0.1", $"10.0.1.{id}", 443))];
            foreach (WfReqTask task in tasks.Take(3))
            {
                task.SetAddInfo(AdditionalInfoKeys.IsCommonServiceRule, bool.TrueString);
            }

            Dictionary<long, string> assignments = new RequestTaskBundler().BuildBundleAssignments(tasks, BundleTaskType.TwoOutOfThree);

            Assert.That(assignments.Keys, Is.EquivalentTo(kCommonTaskIds));
            Assert.That(assignments.Values.Distinct().Count(), Is.EqualTo(1));
            WfReqTask merged = WfHandler.CreateMergedBundleRequestTask([.. tasks.Where(task => assignments.ContainsKey(task.Id))]);
            Assert.That(merged.GetAddInfoBoolValue(AdditionalInfoKeys.IsCommonServiceRule), Is.True);
        }

        [Test]
        public void BuildBundleAssignments_TreatsMalformedLegacyMetadataAsOrdinary()
        {
            WfReqTask first = CreateTask(1, "10.0.0.1", "10.0.1.1", 443);
            first.AdditionalInfo = "{";
            WfReqTask second = CreateTask(2, "10.0.0.1", "10.0.1.2", 443);
            second.SetAddInfo(AdditionalInfoKeys.IsCommonServiceRule, bool.FalseString);

            Dictionary<long, string> assignments = new RequestTaskBundler().BuildBundleAssignments([first, second], BundleTaskType.TwoOutOfThree);

            Assert.That(assignments[1], Is.EqualTo(assignments[2]));
        }

        [Test]
        public void BuildBundleAssignments_KeepsTasksSeparateWhenOnlyOneDimensionMatches()
        {
            WfReqTask first = CreateTask(1, "10.0.0.1", "10.0.1.1", 443);
            WfReqTask second = CreateTask(2, "10.0.0.1", "10.0.1.2", 8443);

            Dictionary<long, string> assignments = new RequestTaskBundler().BuildBundleAssignments([first, second], BundleTaskType.TwoOutOfThree);

            Assert.That(assignments, Is.Empty);
        }

        [Test]
        public void BuildBundleAssignments_KeepsTasksSeparateForDifferentOwners()
        {
            WfReqTask first = CreateTask(1, "10.0.0.1", "10.0.1.1", 443, ownerId: 5);
            WfReqTask second = CreateTask(2, "10.0.0.1", "10.0.1.2", 443, ownerId: 6);

            Dictionary<long, string> assignments = new RequestTaskBundler().BuildBundleAssignments([first, second], BundleTaskType.TwoOutOfThree);

            Assert.That(assignments, Is.Empty);
        }

        [Test]
        public void BuildBundleAssignments_KeepsTasksSeparateForDifferentTimeObjects()
        {
            WfReqTask first = CreateTask(1, "10.0.0.1", "10.0.1.1", 443);
            WfReqTask second = CreateTask(2, "10.0.0.1", "10.0.1.2", 443);
            first.TargetBeginDate = new DateTime(2026, 06, 15, 08, 00, 00);
            first.TargetEndDate = new DateTime(2026, 06, 15, 18, 00, 00);
            second.TargetBeginDate = new DateTime(2026, 06, 16, 08, 00, 00);
            second.TargetEndDate = new DateTime(2026, 06, 16, 18, 00, 00);

            Dictionary<long, string> assignments = new RequestTaskBundler().BuildBundleAssignments([first, second], BundleTaskType.TwoOutOfThree);

            Assert.That(assignments, Is.Empty);
        }

        [Test]
        public void BuildBundleAssignments_AssignsCommonIdForIdenticalTimeObjects()
        {
            WfReqTask first = CreateTask(1, "10.0.0.1", "10.0.1.1", 443);
            WfReqTask second = CreateTask(2, "10.0.0.1", "10.0.1.2", 443);
            DateTime targetBeginDate = new(2026, 06, 15, 08, 00, 00);
            DateTime targetEndDate = new(2026, 06, 15, 18, 00, 00);
            first.TargetBeginDate = targetBeginDate;
            first.TargetEndDate = targetEndDate;
            second.TargetBeginDate = targetBeginDate;
            second.TargetEndDate = targetEndDate;

            Dictionary<long, string> assignments = new RequestTaskBundler().BuildBundleAssignments([first, second], BundleTaskType.TwoOutOfThree);

            Assert.That(assignments.Keys, Is.EquivalentTo(new long[] { 1, 2 }));
            Assert.That(assignments[1], Is.EqualTo(assignments[2]));
        }

        [Test]
        public void BuildBundleAssignments_AssignsCommonIdWhenCleanZonesMatch()
        {
            WfReqTask first = CreateTask(1, "10.0.0.1", "10.0.1.1", 443);
            WfReqTask second = CreateTask(2, "10.0.0.1", "10.0.1.2", 443);

            Dictionary<long, string> assignments = new RequestTaskBundler().BuildBundleAssignments([first, second],
                BundleTaskType.TwoOutOfThree, cleanZones: true, CreateComplianceZones());

            Assert.That(assignments.Keys, Is.EquivalentTo(new long[] { 1, 2 }));
            Assert.That(assignments[1], Is.EqualTo(assignments[2]));
        }

        [Test]
        public void BuildBundleAssignments_KeepsTasksSeparateWhenCleanZonesDiffer()
        {
            WfReqTask first = CreateTask(1, "10.0.0.1", "10.0.1.1", 443);
            WfReqTask second = CreateTask(2, "10.0.0.1", "10.0.2.1", 443);

            Dictionary<long, string> assignments = new RequestTaskBundler().BuildBundleAssignments([first, second],
                BundleTaskType.TwoOutOfThree, cleanZones: true, CreateComplianceZones());

            Assert.That(assignments, Is.Empty);
        }

        [Test]
        public void BuildBundleAssignments_KeepsTasksSeparateWhenCleanZonesHaveNoMatrixZones()
        {
            WfReqTask first = CreateTask(1, "10.0.0.1", "10.0.1.1", 443);
            WfReqTask second = CreateTask(2, "10.0.0.1", "10.0.1.2", 443);

            Dictionary<long, string> assignments = new RequestTaskBundler().BuildBundleAssignments([first, second],
                BundleTaskType.TwoOutOfThree, cleanZones: true);

            Assert.That(assignments, Is.Empty);
        }

        [Test]
        public void BuildBundleAssignments_AssignsCommonIdWhenCleanZonesOverlapMultipleZones()
        {
            WfReqTask first = CreateTask(1, "10.0.0.1", "10.0.1.1", 443);
            WfReqTask second = CreateTask(2, "10.0.0.1", "10.0.1.2", 443);

            Dictionary<long, string> assignments = new RequestTaskBundler().BuildBundleAssignments([first, second],
                BundleTaskType.TwoOutOfThree, cleanZones: true, CreateOverlappingComplianceZones());

            Assert.That(assignments.Keys, Is.EquivalentTo(new long[] { 1, 2 }));
            Assert.That(assignments[1], Is.EqualTo(assignments[2]));
        }

        [Test]
        public void BuildBundleAssignments_KeepsTasksSeparateWhenCleanZoneIpsDoNotResolve()
        {
            WfReqTask first = CreateTask(1, "10.0.9.1", "10.0.8.1", 443);
            WfReqTask second = CreateTask(2, "10.0.9.1", "10.0.8.2", 443);

            Dictionary<long, string> assignments = new RequestTaskBundler().BuildBundleAssignments([first, second],
                BundleTaskType.TwoOutOfThree, cleanZones: true, CreateComplianceZones());

            Assert.That(assignments, Is.Empty);
        }

        [Test]
        public void FindTasksWithUnresolvedCleanZones_ReturnsCleanZoneCandidatesWithoutZoneMatches()
        {
            WfReqTask unresolved = CreateTask(1, "10.0.9.1", "10.0.8.1", 443);
            WfReqTask resolved = CreateTask(2, "10.0.0.1", "10.0.1.1", 443);

            List<long> unresolvedTaskIds = new RequestTaskBundler().FindTasksWithUnresolvedCleanZones([unresolved, resolved],
                cleanZones: true, CreateComplianceZones());

            Assert.That(unresolvedTaskIds, Is.EqualTo(new long[] { 1 }));
        }

        [Test]
        public void BuildBundleAssignments_IgnoresNonAccessTasks()
        {
            WfReqTask first = CreateGroupTask(1, "AR-First", "10.0.0.1");
            WfReqTask second = CreateGroupTask(2, "AR-Second", "10.0.0.2");

            Dictionary<long, string> assignments = new RequestTaskBundler().BuildBundleAssignments([first, second], BundleTaskType.TwoOutOfThree);

            Assert.That(assignments, Is.Empty);
        }

        [Test]
        public void BuildBundleAssignments_IgnoresAccessTasksWithMissingDimensions()
        {
            WfReqTask first = CreateTask(1, "10.0.0.1", "10.0.1.1", 443);
            WfReqTask second = CreateTask(2, "10.0.0.1", "10.0.1.2", 443);
            first.Elements.RemoveAll(element => element.Field == ElemFieldType.service.ToString());

            Dictionary<long, string> assignments = new RequestTaskBundler().BuildBundleAssignments([first, second], BundleTaskType.TwoOutOfThree);

            Assert.That(assignments, Is.Empty);
        }

        [TestCase(ElemFieldType.source)]
        [TestCase(ElemFieldType.destination)]
        [TestCase(ElemFieldType.service)]
        public void BuildBundleAssignments_RecognizesMatchingGroupDimensions(ElemFieldType groupField)
        {
            WfReqTask first = CreateTask(1, "10.0.0.1", "10.0.1.1", 443);
            WfReqTask second = CreateTask(2, "10.0.0.1", "10.0.1.2", 443);
            WfReqElement firstGroup = CreateGroupElement(groupField, "shared-group");
            WfReqElement secondGroup = CreateGroupElement(groupField, "SHARED-GROUP");
            ReplaceElement(first, groupField, firstGroup);
            ReplaceElement(second, groupField, secondGroup);

            List<WfReqTask> requestTasks = [first, second];
            Dictionary<long, string> assignments = new RequestTaskBundler().BuildBundleAssignments(requestTasks, BundleTaskType.TwoOutOfThree);

            Assert.That(assignments.Keys, Is.EquivalentTo(new long[] { 1, 2 }));
            Assert.That(assignments[1], Is.EqualTo(assignments[2]));
        }

        [Test]
        public void BuildBundleAssignments_WithCleanZones_UsesTheMembersOfGroupsWithoutAddress()
        {
            WfReqTask existingGroupTask = CreateTask(1, "10.0.0.1", "10.0.1.1", 443);
            WfReqTask newGroupTask = CreateTask(2, "10.0.0.1", "10.0.1.1", 443);
            WfReqTask groupWithoutZone = CreateTask(3, "10.0.0.1", "10.0.1.1", 443);
            ReplaceElement(existingGroupTask, ElemFieldType.source, CreateGroupElement(ElemFieldType.source, "AR-Existing"));
            ReplaceElement(newGroupTask, ElemFieldType.source, CreateGroupElement(ElemFieldType.source, "AR-New"));
            ReplaceElement(groupWithoutZone, ElemFieldType.source, CreateGroupElement(ElemFieldType.source, "AR-Unknown"));
            WfReqTask groupCreation = CreateGroupTask(4, "AR-New", "10.0.0.7");
            Dictionary<string, List<IPAddressRange>> catalogGroupRanges = new() { ["name:AR-EXISTING"] = [IPAddressRange.Parse("10.0.0.8")] };
            List<WfReqTask> ticketTasks = [existingGroupTask, newGroupTask, groupWithoutZone, groupCreation];
            RequestTaskBundler bundler = new();

            Dictionary<long, string> assignments = bundler.BuildBundleAssignments(ticketTasks, BundleTaskType.TwoOutOfThree,
                cleanZones: true, CreateComplianceZones(), catalogGroupRanges);
            List<long> unresolved = bundler.FindTasksWithUnresolvedCleanZones(ticketTasks, cleanZones: true, CreateComplianceZones(), catalogGroupRanges);

            Assert.Multiple(() =>
            {
                Assert.That(assignments.Keys, Is.EquivalentTo(new long[] { 1, 2 }));
                Assert.That(assignments[1], Is.EqualTo(assignments[2]));
                Assert.That(unresolved, Is.EqualTo(new long[] { 3 }));
            });
        }

        private static WfReqTask CreateTask(long taskId, string sourceIp, string destinationIp, int port, int ownerId = 5)
        {
            return new()
            {
                Id = taskId,
                TicketId = 7,
                TaskType = WfTaskType.access.ToString(),
                RequestAction = RequestAction.create.ToString(),
                RuleAction = 1,
                ManagementId = 2,
                Owners = [new FwoOwnerDataHelper { Owner = new FwoOwner { Id = ownerId } }],
                Elements =
                [
                    CreateNetworkElement(taskId, ElemFieldType.source, sourceIp),
                    CreateNetworkElement(taskId, ElemFieldType.destination, destinationIp),
                    new()
                    {
                        TaskId = taskId,
                        Field = ElemFieldType.service.ToString(),
                        ProtoId = 6,
                        Port = port,
                        PortEnd = port,
                        RequestAction = RequestAction.create.ToString()
                    }
                ]
            };
        }

        private static WfReqTask CreateGroupTask(long taskId, string groupName, string memberIp)
        {
            WfReqTask task = new()
            {
                Id = taskId,
                TicketId = 7,
                TaskType = WfTaskType.group_create.ToString(),
                RequestAction = RequestAction.create.ToString(),
                RuleAction = 1,
                ManagementId = 2,
                Owners = [new FwoOwnerDataHelper { Owner = new FwoOwner { Id = 5 } }],
                Elements =
                [
                    CreateNetworkElement(taskId, ElemFieldType.source, memberIp)
                ]
            };
            task.Elements[0].GroupName = groupName;
            task.SetAddInfo(AdditionalInfoKeys.GrpName, groupName);
            return task;
        }

        private static WfReqElement CreateGroupElement(ElemFieldType field, string groupName)
        {
            return new()
            {
                Field = field.ToString(),
                Name = groupName,
                GroupName = groupName,
                RequestAction = RequestAction.create.ToString()
            };
        }

        private static void ReplaceElement(WfReqTask task, ElemFieldType field, WfReqElement replacement)
        {
            int elementIndex = task.Elements.FindIndex(element => element.Field == field.ToString());
            task.Elements[elementIndex] = replacement;
        }

        private static WfReqElement CreateNetworkElement(long taskId, ElemFieldType field, string ip)
        {
            return new()
            {
                TaskId = taskId,
                Field = field.ToString(),
                Cidr = new(ip),
                CidrEnd = new(ip),
                IpString = ip,
                IpEnd = ip,
                RequestAction = RequestAction.create.ToString()
            };
        }

        private static List<NetworkZone> CreateComplianceZones()
        {
            return
            [
                new()
                {
                    Id = 1,
                    Name = "Source Zone",
                    IPRanges = [IPAddressRange.Parse("10.0.0.0/24")]
                },
                new()
                {
                    Id = 2,
                    Name = "Destination Zone",
                    IPRanges = [IPAddressRange.Parse("10.0.1.0/24")]
                },
                new()
                {
                    Id = 3,
                    Name = "Other Destination Zone",
                    IPRanges = [IPAddressRange.Parse("10.0.2.0/24")]
                }
            ];
        }

        private static List<NetworkZone> CreateOverlappingComplianceZones()
        {
            return
            [
                new()
                {
                    Id = 1,
                    Name = "Broad Source Zone",
                    IPRanges = [IPAddressRange.Parse("10.0.0.0/24")]
                },
                new()
                {
                    Id = 2,
                    Name = "Narrow Source Zone",
                    IPRanges = [IPAddressRange.Parse("10.0.0.1/32")]
                },
                new()
                {
                    Id = 3,
                    Name = "Destination Zone",
                    IPRanges = [IPAddressRange.Parse("10.0.1.0/24")]
                }
            ];
        }
    }
}
