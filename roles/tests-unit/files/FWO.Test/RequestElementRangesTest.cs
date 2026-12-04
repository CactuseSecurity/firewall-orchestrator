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
    public void SideRanges_CombinesTheRangesOfAllElementsOfOneSide()
    {
        WfReqTask groupTask = GroupTask(5, "AR-New", Host(ElemFieldType.source, "10.0.0.7"));
        WfReqTask task = AccessTask(1, Host(ElemFieldType.source, "10.0.0.1"), Group(ElemFieldType.source, "AR-New"),
            Group(ElemFieldType.source, "AR-Old"), Host(ElemFieldType.destination, "10.0.1.1"));
        Dictionary<string, List<IPAddressRange>> catalog = new() { ["name:AR-OLD"] = [IPAddressRange.Parse("10.0.0.9")] };

        List<IPAddressRange> ranges = RequestElementRanges.SideRanges(task, ElemFieldType.source, [task, groupTask], catalog);

        Assert.That(Describe(ranges), Is.EqualTo(new List<string> { "10.0.0.1-10.0.0.1", "10.0.0.7-10.0.0.7", "10.0.0.9-10.0.0.9" }));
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
