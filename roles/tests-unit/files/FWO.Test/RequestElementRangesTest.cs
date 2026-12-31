using FWO.Data.Middleware;
using FWO.Data.Workflow;
using FWO.Services.Workflow;
using NetTools;
using NUnit.Framework;

namespace FWO.Test;

[TestFixture]
internal class RequestElementRangesTest
{
    private static readonly Dictionary<string, List<IPAddressRange>> kNoCatalogGroups = [];

    [Test]
    public void ElementRanges_ReturnsTheElementsOwnRange()
    {
        WfReqElement element = Host(ElemFieldType.source, "10.0.0.5");

        List<IPAddressRange> ranges = RequestElementRanges.ElementRanges(element, [], kNoCatalogGroups);

        Assert.That(Describe(ranges), Is.EqualTo(new List<string> { "10.0.0.5-10.0.0.5" }));
    }

    [Test]
    public void ElementRanges_ResolvesAReferencedObjectTaskToItsRequestedAddress()
    {
        WfReqTask objectTask = new()
        {
            Id = 4,
            TaskType = WfTaskType.object_create.ToString(),
            Elements = [Host(ElemFieldType.source, "10.0.3.1")]
        };
        WfReqElement reference = new() { Field = ElemFieldType.destination.ToString(), ObjectTaskId = 4, Name = "host" };

        List<IPAddressRange> ranges = RequestElementRanges.ElementRanges(reference, [objectTask], kNoCatalogGroups);

        Assert.That(Describe(ranges), Is.EqualTo(new List<string> { "10.0.3.1-10.0.3.1" }));
    }

    [Test]
    public void ElementRanges_ResolvesAGroupOfTheTicketByNameToItsRemainingMembers()
    {
        WfReqTask groupTask = GroupTask(5, "AR-Web", Host(ElemFieldType.source, "10.0.0.1"), Host(ElemFieldType.source, "10.0.0.2"));
        groupTask.Elements[1].RequestAction = RequestAction.delete.ToString();
        WfReqElement groupElement = Group(ElemFieldType.source, "ar-web");

        List<IPAddressRange> ranges = RequestElementRanges.ElementRanges(groupElement, [groupTask], kNoCatalogGroups);

        Assert.Multiple(() =>
        {
            Assert.That(Describe(ranges), Is.EqualTo(new List<string> { "10.0.0.1-10.0.0.1" }));
            Assert.That(RequestElementRanges.IsCatalogGroupReference(groupElement, [groupTask]), Is.False);
        });
    }

    [Test]
    public void ElementRanges_ResolvesAReferencedGroupTaskAndNestedGroupsWithoutLooping()
    {
        WfReqElement nestedReference = new() { Field = ElemFieldType.source.ToString(), ObjectTaskId = 6 };
        WfReqElement backReference = new() { Field = ElemFieldType.source.ToString(), ObjectTaskId = 5 };
        WfReqTask outer = GroupTask(5, "Outer", Host(ElemFieldType.source, "10.0.0.1"), nestedReference);
        WfReqTask inner = GroupTask(6, "Inner", Host(ElemFieldType.source, "10.0.0.2"), backReference);
        WfReqElement reference = new() { Field = ElemFieldType.destination.ToString(), ObjectTaskId = 5 };

        List<IPAddressRange> ranges = RequestElementRanges.ElementRanges(reference, [outer, inner], kNoCatalogGroups);

        Assert.That(Describe(ranges), Is.EquivalentTo(["10.0.0.1-10.0.0.1", "10.0.0.2-10.0.0.2"]));
    }

    [Test]
    public void ElementRanges_ResolvesAnExistingGroupThroughTheCatalogRanges()
    {
        WfReqElement byName = Group(ElemFieldType.destination, "AR-Db");
        WfReqElement byId = new() { Field = ElemFieldType.source.ToString(), FlowNetworkGroupId = 17, Name = "Area" };
        Dictionary<string, List<IPAddressRange>> catalog = new()
        {
            [RequestElementRanges.CatalogGroupKey(Group(ElemFieldType.source, "ar-db"))] = [IPAddressRange.Parse("10.0.1.0/24")],
            [RequestElementRanges.CatalogGroupKey(byId)] = [IPAddressRange.Parse("10.0.2.1")]
        };

        Assert.Multiple(() =>
        {
            Assert.That(Describe(RequestElementRanges.ElementRanges(byName, [], catalog)), Is.EqualTo(new List<string> { "10.0.1.0-10.0.1.255" }));
            Assert.That(Describe(RequestElementRanges.ElementRanges(byId, [], catalog)), Is.EqualTo(new List<string> { "10.0.2.1-10.0.2.1" }));
            Assert.That(RequestElementRanges.ElementRanges(Group(ElemFieldType.source, "unknown"), [], catalog), Is.Empty);
        });
    }

    [Test]
    public void IsCatalogGroupReference_AcceptsOnlyAddressLessNetworkGroupsNotOrderedInTheTicket()
    {
        WfReqElement member = Group(ElemFieldType.source, "AR-Web");
        member.Name = "host-1";
        WfReqElement withNetworkObject = Group(ElemFieldType.source, "AR-Web");
        withNetworkObject.NetworkId = 3;
        WfReqElement withAddress = Group(ElemFieldType.source, "AR-Web");
        withAddress.IpString = "10.0.0.1";
        WfReqElement serviceGroup = Group(ElemFieldType.service, "SG-Web");

        Assert.Multiple(() =>
        {
            Assert.That(RequestElementRanges.IsCatalogGroupReference(Group(ElemFieldType.source, "AR-Web"), []), Is.True);
            Assert.That(RequestElementRanges.IsCatalogGroupReference(Group(ElemFieldType.destination, ""), []), Is.False);
            Assert.That(RequestElementRanges.IsCatalogGroupReference(member, []), Is.False);
            Assert.That(RequestElementRanges.IsCatalogGroupReference(withNetworkObject, []), Is.False);
            Assert.That(RequestElementRanges.IsCatalogGroupReference(withAddress, []), Is.False);
            Assert.That(RequestElementRanges.IsCatalogGroupReference(serviceGroup, []), Is.False);
        });
    }

    [Test]
    public void CatalogGroupReferences_ReturnsEachGroupOfAllTasksOnce()
    {
        WfReqTask first = AccessTask(1, Group(ElemFieldType.source, "AR-Web"), Host(ElemFieldType.destination, "10.0.1.1"));
        WfReqTask second = AccessTask(2, Group(ElemFieldType.source, "ar-web"),
            new WfReqElement { Field = ElemFieldType.destination.ToString(), FlowNetworkGroupId = 9 });

        List<WfReqElement> references = RequestElementRanges.CatalogGroupReferences([first, second]);

        Assert.That(references.Select(RequestElementRanges.CatalogGroupKey), Is.EqualTo(new List<string> { "name:AR-WEB", "id:9" }));
    }

    [Test]
    public async Task ResolveCatalogGroupsAsync_AsksByIdAndNameInChunksAndKeepsUsableMembers()
    {
        List<WfReqElement> groups = [.. Enumerable.Range(0, FlowGroupResolutionParameters.MaxSelectors + 1)
            .Select(index => Group(ElemFieldType.source, $"grp-{index}"))];
        groups.Add(new WfReqElement { Field = ElemFieldType.source.ToString(), FlowNetworkGroupId = 9 });
        List<FlowGroupResolutionParameters> calls = [];

        Dictionary<string, List<IPAddressRange>> ranges = await RequestElementRanges.ResolveCatalogGroupsAsync(groups, parameters =>
        {
            calls.Add(parameters);
            return Task.FromResult<FlowGroupResolutionResult?>(parameters.NetworkGroupIds.Count > 0
                ? Result(new FlowNetworkGroupResolution { Id = 9, Name = "Area", Members = [Member("10.0.2.1", "10.0.2.9")] })
                : parameters.NetworkGroupNames.Contains("grp-0") ? Result(
                    new FlowNetworkGroupResolution { Id = 1, Name = "GRP-0", Members = [Member("10.0.0.1", "10.0.0.1"), Member("bad", "")] },
                    new FlowNetworkGroupResolution { Id = 2, Name = "grp-0", Members = [Member("10.0.0.2", "10.0.0.2")] })
                : null);
        });

        Assert.Multiple(() =>
        {
            Assert.That(calls.Select(call => call.NetworkGroupIds.Count + call.NetworkGroupNames.Count),
                Is.EqualTo(new List<int> { 1, FlowGroupResolutionParameters.MaxSelectors, 1 }));
            Assert.That(Describe(ranges["id:9"]), Is.EqualTo(new List<string> { "10.0.2.1-10.0.2.9" }));
            Assert.That(Describe(ranges["name:GRP-0"]), Is.EqualTo(new List<string> { "10.0.0.1-10.0.0.1", "10.0.0.2-10.0.0.2" }));
            Assert.That(ranges, Has.Count.EqualTo(2));
        });
    }

    [Test]
    public async Task ResolveCatalogGroupMembersAsync_KeepsNameIdAndAddressOfUsableMembers()
    {
        List<WfReqElement> groups = [Group(ElemFieldType.destination, "AR-Db")];

        Dictionary<string, List<WfReqElement>> members = await RequestElementRanges.ResolveCatalogGroupMembersAsync(groups, _ =>
            Task.FromResult<FlowGroupResolutionResult?>(Result(new FlowNetworkGroupResolution
            {
                Id = 3,
                Name = "AR-Db",
                Members = [new() { Id = 31, Name = "db-1", IpStart = "10.0.1.1", IpEnd = "10.0.1.1" }, Member("bad", "")]
            })));

        Assert.Multiple(() =>
        {
            Assert.That(members["name:AR-DB"], Has.Count.EqualTo(1));
            Assert.That(members["name:AR-DB"][0].Name, Is.EqualTo("db-1"));
            Assert.That(members["name:AR-DB"][0].FlowNetworkObjectId, Is.EqualTo(31));
            Assert.That(Describe(RequestElementRanges.CatalogGroupRanges(members)["name:AR-DB"]), Is.EqualTo(new List<string> { "10.0.1.1-10.0.1.1" }));
        });
    }

    [Test]
    public void ElementMembers_ExpandsTicketAndCatalogGroupsAndLeavesOutRemovedMembers()
    {
        WfReqElement removed = Host(ElemFieldType.source, "10.0.0.8");
        removed.RequestAction = RequestAction.delete.ToString();
        WfReqTask groupTask = GroupTask(5, "AR-New", Host(ElemFieldType.source, "10.0.0.7"), removed,
            new WfReqElement { Field = ElemFieldType.source.ToString(), Name = "AR-Old", FlowNetworkGroupId = 77 });
        WfReqElement catalogGroup = Group(ElemFieldType.destination, "AR-Db");
        catalogGroup.RequestAction = RequestAction.create.ToString();
        catalogGroup.TaskId = 1;
        Dictionary<string, List<WfReqElement>> catalog = new()
        {
            ["id:77"] = [new WfReqElement { Field = ElemFieldType.source.ToString(), Name = "old-1", IpString = "10.0.0.9", IpEnd = "10.0.0.9" }],
            ["name:AR-DB"] = [new WfReqElement { Field = ElemFieldType.source.ToString(), Name = "db-1", IpString = "10.0.1.1", IpEnd = "10.0.1.1" }]
        };

        List<WfReqElement> ticketMembers = RequestElementRanges.ElementMembers(Group(ElemFieldType.destination, "AR-New"), [groupTask], catalog);
        List<WfReqElement> catalogMembers = RequestElementRanges.ElementMembers(catalogGroup, [groupTask], catalog);

        Assert.Multiple(() =>
        {
            Assert.That(ticketMembers.Select(member => member.IpString), Is.EqualTo(new List<string?> { "10.0.0.7", "10.0.0.9" }));
            Assert.That(ticketMembers[1].Name, Is.EqualTo("old-1"));
            Assert.That(catalogMembers.Select(member => member.Name), Is.EqualTo(new List<string?> { "db-1" }));
            Assert.That(catalogMembers[0].Field, Is.EqualTo(ElemFieldType.destination.ToString()));
            Assert.That(catalogMembers[0].RequestAction, Is.EqualTo(RequestAction.create.ToString()));
            Assert.That(catalogMembers[0].TaskId, Is.EqualTo(1));
            Assert.That(catalog["name:AR-DB"][0].Field, Is.EqualTo(ElemFieldType.source.ToString()), "the cached member stays unchanged");
            Assert.That(RequestElementRanges.ElementMembers(Group(ElemFieldType.source, "unknown"), [], catalog), Is.Empty);
        });
    }

    [Test]
    public void ElementMembers_KeepUnresolved_KeepsNestedGroupsWithoutResolvedMembersAsTheyAre()
    {
        WfReqElement nestedCatalogGroup = new() { Field = ElemFieldType.source.ToString(), Name = "AR-Old", FlowNetworkGroupId = 77 };
        WfReqTask groupTask = GroupTask(5, "AR-New", Host(ElemFieldType.source, "10.0.0.7"), nestedCatalogGroup);
        WfReqTask emptyGroupTask = GroupTask(6, "AR-Empty");
        emptyGroupTask.Elements = [new WfReqElement { Field = ElemFieldType.source.ToString(), IpString = "10.0.0.5", IpEnd = "10.0.0.5", RequestAction = RequestAction.delete.ToString() }];
        Dictionary<string, List<WfReqElement>> noCatalog = [];

        List<WfReqElement> kept = RequestElementRanges.ElementMembers(Group(ElemFieldType.source, "AR-New"), [groupTask], noCatalog, keepUnresolved: true);
        List<WfReqElement> leftOut = RequestElementRanges.ElementMembers(Group(ElemFieldType.source, "AR-New"), [groupTask], noCatalog);

        Assert.Multiple(() =>
        {
            Assert.That(kept.Select(member => member.Name ?? member.IpString), Is.EqualTo(new List<string?> { "10.0.0.7", "AR-Old" }));
            Assert.That(leftOut.Select(member => member.IpString), Is.EqualTo(new List<string?> { "10.0.0.7" }));
            Assert.That(RequestElementRanges.ElementMembers(Group(ElemFieldType.source, "AR-Empty"), [emptyGroupTask], noCatalog, keepUnresolved: true),
                Is.Empty, "a ticket group without remaining members is resolved, to no members");
        });
    }

    [Test]
    public void TicketGroupTasks_ElementNamingAGroupWithoutGroupNameOrAddress_StandsForTheGroupOrderedUnderThatName()
    {
        WfReqTask groupTask = GroupTask(5, "AR-New", Host(ElemFieldType.source, "10.0.0.7"));
        List<WfReqTask> tasks = [groupTask];
        WfReqElement byName = new() { Field = ElemFieldType.destination.ToString(), Name = " ar-new " };
        WfReqElement hostOfThatName = new() { Field = ElemFieldType.destination.ToString(), Name = "AR-New", IpString = "10.0.1.1", IpEnd = "10.0.1.1" };
        WfReqElement flowObjectOfThatName = new() { Field = ElemFieldType.destination.ToString(), Name = "AR-New", FlowNetworkObjectId = 4 };

        Assert.Multiple(() =>
        {
            Assert.That(RequestElementRanges.TicketGroupTasks(byName, tasks), Is.EqualTo(new List<WfReqTask> { groupTask }));
            Assert.That(Describe(RequestElementRanges.ElementRanges(byName, tasks, new Dictionary<string, List<IPAddressRange>>())),
                Is.EqualTo(new List<string> { "10.0.0.7-10.0.0.7" }));
            Assert.That(RequestElementRanges.IsCatalogGroupReference(byName, tasks), Is.False);
            Assert.That(RequestElementRanges.IsTicketGroupReference(hostOfThatName, tasks), Is.False, "an address is no group");
            Assert.That(RequestElementRanges.IsTicketGroupReference(flowObjectOfThatName, tasks), Is.False, "a Flow object is no group");
            Assert.That(Describe(RequestElementRanges.ElementRanges(hostOfThatName, tasks, new Dictionary<string, List<IPAddressRange>>())),
                Is.EqualTo(new List<string> { "10.0.1.1-10.0.1.1" }));
        });
    }

    [Test]
    public void CatalogGroupNestedInATicketGroupUnderTheTicketGroupsName_IsRequestedAndResolved()
    {
        WfReqElement nestedCatalogGroup = new() { Field = ElemFieldType.source.ToString(), GroupName = "AR-New", Name = "AR-Old", FlowNetworkGroupId = 77 };
        WfReqElement placeholder = new() { Field = ElemFieldType.source.ToString(), GroupName = "AR-New", Name = "AR-New" };
        WfReqTask groupTask = GroupTask(5, "AR-New", Host(ElemFieldType.source, "10.0.0.7"), nestedCatalogGroup, placeholder);
        List<WfReqTask> tasks = [groupTask];
        Dictionary<string, List<IPAddressRange>> catalog = new() { ["id:77"] = [IPAddressRange.Parse("10.0.0.9")] };

        Assert.Multiple(() =>
        {
            Assert.That(RequestElementRanges.CatalogGroupReferences(tasks), Is.EqualTo(new List<WfReqElement> { nestedCatalogGroup }),
                "the placeholder naming the group itself is no catalog group");
            Assert.That(Describe(RequestElementRanges.ElementRanges(Group(ElemFieldType.destination, "AR-New"), tasks, catalog)),
                Is.EqualTo(new List<string> { "10.0.0.7-10.0.0.7", "10.0.0.9-10.0.0.9" }));
        });
    }

    [Test]
    public void SideRanges_CombinesTheRangesOfAllElementsOfOneSide()
    {
        WfReqTask groupTask = GroupTask(5, "AR-New", Host(ElemFieldType.source, "10.0.0.7"));
        WfReqTask task = AccessTask(1, Host(ElemFieldType.source, "10.0.0.1"), Group(ElemFieldType.source, "AR-New"),
            Group(ElemFieldType.source, "AR-Old"), Host(ElemFieldType.destination, "10.0.1.1"));
        Dictionary<string, List<IPAddressRange>> catalog = new() { ["name:AR-OLD"] = [IPAddressRange.Parse("10.0.0.9")] };

        List<IPAddressRange> ranges = RequestElementRanges.SideRanges(task, ElemFieldType.source, [task, groupTask], catalog);

        Assert.That(Describe(ranges), Is.EqualTo(new List<string> { "10.0.0.1-10.0.0.1", "10.0.0.7-10.0.0.7", "10.0.0.9-10.0.0.9" }));
    }

    [Test]
    public void SideRanges_IsIncompleteOnlyIfTheMembersOfACatalogGroupBehindTheSideAreUnknown()
    {
        WfReqElement placeholder = new() { Field = ElemFieldType.source.ToString(), GroupName = "AR-New", Name = "AR-New" };
        WfReqTask knownGroupTask = GroupTask(5, "AR-New", Host(ElemFieldType.source, "10.0.0.7"), placeholder);
        WfReqElement nestedCatalogGroup = new() { Field = ElemFieldType.source.ToString(), Name = "AR-Nested", FlowNetworkGroupId = 77 };
        WfReqTask nestingGroupTask = GroupTask(6, "AR-Nesting", Host(ElemFieldType.source, "10.0.0.6"), nestedCatalogGroup);
        Dictionary<string, List<IPAddressRange>> catalog = new()
        {
            ["name:AR-OLD"] = [IPAddressRange.Parse("10.0.0.9")],
            ["name:AR-EMPTY"] = []
        };

        bool Complete(params WfReqElement[] sources)
        {
            WfReqTask task = AccessTask(1, [.. sources, Host(ElemFieldType.destination, "10.0.1.1")]);
            RequestElementRanges.SideRanges(task, ElemFieldType.source, [task, knownGroupTask, nestingGroupTask], catalog, out bool complete);
            return complete;
        }

        Assert.Multiple(() =>
        {
            Assert.That(Complete(Host(ElemFieldType.source, "10.0.0.1"), Group(ElemFieldType.source, "AR-Old")), Is.True);
            Assert.That(Complete(Group(ElemFieldType.source, "AR-Empty")), Is.True, "a catalog group known to be empty");
            Assert.That(Complete(Group(ElemFieldType.source, "AR-New")), Is.True, "a ticket group naming itself");
            Assert.That(Complete(new WfReqElement { Field = ElemFieldType.source.ToString(), Name = "AR-Ref", GroupName = "AR-Ref", ObjectTaskId = 99 }),
                Is.True, "a reference to a task the ticket does not have is no catalog group");
            Assert.That(Complete(Host(ElemFieldType.source, "10.0.0.1"), Group(ElemFieldType.source, "AR-Missing")), Is.False);
            Assert.That(Complete(Group(ElemFieldType.source, "AR-Nesting")), Is.False, "a missing catalog group nested in a ticket group");
        });
    }

    /// <summary>
    /// A Flow group id selected for an element is authoritative: a group task recording another group id, also one
    /// declared in the ticket, does not stand for it under the same name, so the catalog resolves it; a task recording the
    /// same id does, whatever its name, and then alone: a legacy task recording no id is matched by name only if no task
    /// records the id.
    /// </summary>
    [Test]
    public void TicketGroupTasks_AnElementsFlowGroupIdDecidesOverItsName()
    {
        WfReqElement selected = new() { Field = ElemFieldType.source.ToString(), FlowNetworkGroupId = 42, Name = "AR-Web", GroupName = "AR-Web" };
        WfReqElement idOnly = new() { Field = ElemFieldType.destination.ToString(), FlowNetworkGroupId = 42 };
        WfReqTask otherGroup = ModifyTask(1, "AR-Web", 7, Host(ElemFieldType.source, "192.0.2.7"));
        WfReqTask declaredGroup = ModifyTask(2, "AR-Web", -1, Host(ElemFieldType.source, "192.0.2.9"));
        WfReqTask sameGroupRenamed = ModifyTask(3, "AR-Web-New", 42, Host(ElemFieldType.source, "192.0.2.43"));
        WfReqTask legacy = GroupTask(4, "AR-Web", Host(ElemFieldType.source, "192.0.2.8"));
        Dictionary<string, List<IPAddressRange>> catalog = new()
        {
            [RequestElementRanges.CatalogGroupKey(selected)] = [IPAddressRange.Parse("192.0.2.42")]
        };

        Assert.Multiple(() =>
        {
            Assert.That(Describe(RequestElementRanges.ElementRanges(selected, [otherGroup, declaredGroup], catalog)),
                Is.EqualTo(new List<string> { "192.0.2.42-192.0.2.42" }), "a conflicting id");
            Assert.That(RequestElementRanges.IsCatalogGroupReference(selected, [otherGroup, declaredGroup]), Is.True);
            Assert.That(RequestElementRanges.TicketGroupTasks(selected, [otherGroup, sameGroupRenamed]), Is.EqualTo(new List<WfReqTask> { sameGroupRenamed }));
            Assert.That(Describe(RequestElementRanges.ElementRanges(selected, [otherGroup, sameGroupRenamed], catalog)),
                Is.EqualTo(new List<string> { "192.0.2.43-192.0.2.43" }), "a matching id");
            Assert.That(Describe(RequestElementRanges.ElementRanges(idOnly, [sameGroupRenamed], catalog)),
                Is.EqualTo(new List<string> { "192.0.2.43-192.0.2.43" }), "a matching id without name");
            Assert.That(Describe(RequestElementRanges.ElementRanges(selected, [legacy], catalog)),
                Is.EqualTo(new List<string> { "192.0.2.8-192.0.2.8" }), "a legacy task without id");
            Assert.That(RequestElementRanges.TicketGroupTasks(selected, [legacy, sameGroupRenamed]), Is.EqualTo(new List<WfReqTask> { sameGroupRenamed }));
            Assert.That(Describe(RequestElementRanges.ElementRanges(selected, [legacy, otherGroup, sameGroupRenamed], catalog)),
                Is.EqualTo(new List<string> { "192.0.2.43-192.0.2.43" }), "a legacy task beside a task with the matching id");
            Assert.That(RequestElementRanges.TicketGroupTasks(idOnly, [legacy]), Is.Empty, "no name to fall back on");
        });
    }

    private static WfReqTask ModifyTask(long id, string groupName, long flowGroupId, params WfReqElement[] members)
    {
        WfReqTask task = GroupTask(id, groupName, members);
        task.TaskType = WfTaskType.group_modify.ToString();
        task.SetAddInfo(AdditionalInfoKeys.GroupId, flowGroupId.ToString());
        return task;
    }

    private static WfReqElement Host(ElemFieldType field, string ip)
    {
        return new WfReqElement { Field = field.ToString(), IpString = ip, IpEnd = ip, RequestAction = RequestAction.create.ToString() };
    }

    private static WfReqElement Group(ElemFieldType field, string groupName)
    {
        return new WfReqElement { Field = field.ToString(), Name = groupName, GroupName = groupName };
    }

    private static WfReqTask AccessTask(long id, params WfReqElement[] elements)
    {
        return new WfReqTask { Id = id, TaskType = WfTaskType.access.ToString(), Elements = [.. elements] };
    }

    private static WfReqTask GroupTask(long id, string groupName, params WfReqElement[] members)
    {
        WfReqTask task = new() { Id = id, TaskType = WfTaskType.group_create.ToString(), Elements = [.. members] };
        task.SetAddInfo(AdditionalInfoKeys.GrpName, groupName);
        return task;
    }

    private static FlowGroupResolutionResult Result(params FlowNetworkGroupResolution[] groups) => new() { NetworkGroups = [.. groups] };

    private static FlowNetworkMemberResolution Member(string ipStart, string ipEnd) => new() { IpStart = ipStart, IpEnd = ipEnd };

    private static List<string> Describe(IEnumerable<IPAddressRange> ranges) => [.. ranges.Select(range => $"{range.Begin}-{range.End}")];
}
