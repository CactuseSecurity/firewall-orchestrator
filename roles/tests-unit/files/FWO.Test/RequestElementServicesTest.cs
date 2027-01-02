using FWO.Data.Middleware;
using FWO.Data.Workflow;
using FWO.Services.Workflow;
using NUnit.Framework;

namespace FWO.Test;

[TestFixture]
internal class RequestElementServicesTest
{
    private static readonly Dictionary<string, List<WfReqElement>> kNoCatalogGroups = [];
    private const int kTcp = 6;
    private const int kUdp = 17;

    [Test]
    public void ElementMembers_ReturnsAConcreteServiceItself()
    {
        WfReqElement element = Service("https", 443, kTcp);

        List<WfReqElement> members = RequestElementServices.ElementMembers(element, [], kNoCatalogGroups);

        Assert.Multiple(() =>
        {
            Assert.That(members, Is.EqualTo(new List<WfReqElement> { element }));
            Assert.That(RequestElementServices.IsTicketGroupReference(element, []), Is.False);
            Assert.That(RequestElementServices.IsCatalogGroupReference(element, []), Is.False);
        });
    }

    [Test]
    public void ElementMembers_ResolvesAReferencedServiceObjectTaskToItsRequestedService()
    {
        WfReqTask objectTask = new()
        {
            Id = 4,
            TaskType = WfTaskType.object_create.ToString(),
            Elements = [Service("ssh", 22, kTcp)]
        };
        WfReqElement reference = new() { Field = ElemFieldType.service.ToString(), ObjectTaskId = 4, Name = "ssh" };

        List<WfReqElement> members = RequestElementServices.ElementMembers(reference, [objectTask], kNoCatalogGroups);

        Assert.That(Describe(members), Is.EqualTo(new List<string> { "ssh 22/6" }));
    }

    [Test]
    public void ElementMembers_ResolvesAGroupOfTheTicketByNameToItsRemainingMembers()
    {
        WfReqElement removed = Service("dns", 53, kUdp);
        removed.RequestAction = RequestAction.delete.ToString();
        WfReqTask groupTask = GroupTask(5, "Web services", Placeholder("Web services"), Service("https", 443, kTcp), removed);
        WfReqElement groupElement = Group("web SERVICES");

        List<WfReqElement> members = RequestElementServices.ElementMembers(groupElement, [groupTask], kNoCatalogGroups);

        Assert.Multiple(() =>
        {
            Assert.That(Describe(members), Is.EqualTo(new List<string> { "https 443/6" }));
            Assert.That(RequestElementServices.IsTicketGroupReference(groupElement, [groupTask]), Is.True);
            Assert.That(RequestElementServices.IsCatalogGroupReference(groupElement, [groupTask]), Is.False);
        });
    }

    [Test]
    public void ElementMembers_ExpandsNestedTicketGroupsWithoutLooping()
    {
        WfReqElement nestedReference = new() { Field = ElemFieldType.service.ToString(), ObjectTaskId = 6 };
        WfReqElement backReference = new() { Field = ElemFieldType.service.ToString(), ObjectTaskId = 5 };
        WfReqTask outer = GroupTask(5, "Outer", Service("https", 443, kTcp), nestedReference);
        WfReqTask inner = GroupTask(6, "Inner", Service("ntp", 123, kUdp), backReference);
        WfReqElement reference = new() { Field = ElemFieldType.service.ToString(), ObjectTaskId = 5 };

        List<WfReqElement> members = RequestElementServices.ElementMembers(reference, [outer, inner], kNoCatalogGroups);

        Assert.That(Describe(members), Is.EquivalentTo(["https 443/6", "ntp 123/17"]));
    }

    [Test]
    public void TicketGroupTasks_ElementNamingAGroupWithoutGroupNameOrService_StandsForTheGroupOrderedUnderThatName()
    {
        WfReqTask groupTask = GroupTask(5, "Mail", Service("smtp", 25, kTcp));
        WfReqTask networkGroupTask = new()
        {
            Id = 6,
            TaskType = WfTaskType.group_create.ToString(),
            Elements = [new() { Field = ElemFieldType.source.ToString(), Name = "Mail", GroupName = "Mail", IpString = "10.0.0.1", IpEnd = "10.0.0.1" }]
        };
        networkGroupTask.SetAddInfo(AdditionalInfoKeys.GrpName, "Mail");
        WfReqElement nameOnly = new() { Field = ElemFieldType.service.ToString(), Name = "mail" };
        WfReqElement concrete = Service("mail", 25, kTcp);
        WfReqElement networkElement = new() { Field = ElemFieldType.source.ToString(), Name = "Mail", GroupName = "Mail" };

        Assert.Multiple(() =>
        {
            Assert.That(RequestElementServices.TicketGroupTasks(nameOnly, [groupTask, networkGroupTask]), Is.EqualTo(new List<WfReqTask> { groupTask }));
            Assert.That(RequestElementServices.TicketGroupTasks(concrete, [groupTask]), Is.Empty);
            Assert.That(RequestElementServices.TicketGroupTasks(networkElement, [groupTask]), Is.Empty);
        });
    }

    [Test]
    public void GroupElementBuiltWithoutProtocol_IsNoConcreteService()
    {
        WfReqTask groupTask = GroupTask(5, "Local service group", Service("Local service member", 8443, kTcp));
        WfReqElement groupElement = new NwServiceElement { GroupName = "Local service group", Name = "Local service group" }.ToReqElement();

        List<WfReqElement> members = RequestElementServices.ElementMembers(groupElement, [groupTask], kNoCatalogGroups);

        Assert.That(Describe(members), Is.EqualTo(new List<string> { "Local service member 8443/6" }));
    }

    [Test]
    public void CatalogServiceGroupNestedInATicketGroup_IsExpandedByItsCatalogMembers()
    {
        WfReqElement nestedCatalogGroup = new() { Field = ElemFieldType.service.ToString(), Name = "Catalog", GroupName = "Outer", FlowServiceGroupId = 77 };
        WfReqTask groupTask = GroupTask(5, "Outer", Service("https", 443, kTcp), nestedCatalogGroup);
        Dictionary<string, List<WfReqElement>> catalog = new()
        {
            [RequestElementServices.CatalogGroupKey(nestedCatalogGroup)] = [Service("ldaps", 636, kTcp)]
        };

        List<WfReqElement> members = RequestElementServices.ElementMembers(Group("Outer"), [groupTask], catalog);

        Assert.Multiple(() =>
        {
            Assert.That(Describe(members), Is.EquivalentTo(["https 443/6", "ldaps 636/6"]));
            Assert.That(RequestElementServices.IsTicketGroupReference(nestedCatalogGroup, [groupTask]), Is.False);
        });
    }

    [Test]
    public void ElementMembers_KeepUnresolved_KeepsGroupsWithoutResolvedMembersAsTheyAre()
    {
        WfReqElement unknownCatalogGroup = new() { Field = ElemFieldType.service.ToString(), Name = "Unknown", GroupName = "Outer", FlowServiceGroupId = 78 };
        WfReqTask groupTask = GroupTask(5, "Outer", Service("https", 443, kTcp), unknownCatalogGroup);

        List<WfReqElement> kept = RequestElementServices.ElementMembers(Group("Outer"), [groupTask], kNoCatalogGroups, keepUnresolved: true);
        List<WfReqElement> leftOut = RequestElementServices.ElementMembers(Group("Outer"), [groupTask], kNoCatalogGroups);

        Assert.Multiple(() =>
        {
            Assert.That(Describe(kept), Is.EquivalentTo(["https 443/6", "Unknown"]));
            Assert.That(Describe(leftOut), Is.EqualTo(new List<string> { "https 443/6" }));
        });
    }

    [Test]
    public void CatalogGroupReferences_ListEachGroupOnlyTheCatalogKnowsOnce()
    {
        WfReqElement byId = new() { Field = ElemFieldType.service.ToString(), Name = "Infra", FlowServiceGroupId = 17 };
        WfReqElement byName = Group("DB services");
        WfReqElement sameName = Group("db services");
        WfReqElement ticketGroup = Group("Ticket group");
        WfReqElement memberOfAnotherGroup = new() { Field = ElemFieldType.service.ToString(), Name = "member", GroupName = "DB services" };
        WfReqTask accessTask = new()
        {
            Id = 1,
            TaskType = WfTaskType.access.ToString(),
            Elements = [byId, byName, sameName, ticketGroup, memberOfAnotherGroup, Service("https", 443, kTcp)]
        };
        WfReqTask groupTask = GroupTask(5, "Ticket group", Service("ssh", 22, kTcp));

        List<WfReqElement> references = RequestElementServices.CatalogGroupReferences([accessTask, groupTask]);

        Assert.Multiple(() =>
        {
            Assert.That(references, Is.EqualTo(new List<WfReqElement> { byId, byName }));
            Assert.That(RequestElementServices.CatalogGroupKey(byId), Is.EqualTo("id:17"));
            Assert.That(RequestElementServices.CatalogGroupKey(sameName), Is.EqualTo(RequestElementServices.CatalogGroupKey(byName)));
        });
    }

    [Test]
    public async Task ResolveCatalogGroupMembersAsync_RequestsIdsAndNamesInChunksAndMergesGroupsOfTheSameName()
    {
        List<WfReqElement> groups = [.. Enumerable.Range(1, FlowGroupResolutionParameters.MaxSelectors + 1)
            .Select(id => new WfReqElement { Field = ElemFieldType.service.ToString(), FlowServiceGroupId = id })];
        groups.Add(Group("Shared"));
        List<FlowGroupResolutionParameters> requests = [];

        Dictionary<string, List<WfReqElement>> members = await RequestElementServices.ResolveCatalogGroupMembersAsync(groups, parameters =>
        {
            requests.Add(parameters);
            FlowGroupResolutionResult result = new();
            if (parameters.ServiceGroupIds.Contains(1))
            {
                result.ServiceGroups.Add(new() { Id = 1, Name = "One", Members = [new() { Id = 9, Name = "https", PortStart = 443, PortEnd = 443, ProtoId = kTcp }] });
            }
            if (parameters.ServiceGroupNames.Count > 0)
            {
                result.ServiceGroups.Add(new() { Id = 30, Name = "shared", Members = [new() { Name = "dns", PortStart = 53, ProtoId = kUdp }] });
                result.ServiceGroups.Add(new() { Id = 31, Name = "SHARED", Members = [new() { Name = "ntp", PortStart = 123, ProtoId = kUdp }] });
            }
            return Task.FromResult<FlowGroupResolutionResult?>(result);
        });

        Assert.Multiple(() =>
        {
            Assert.That(requests.Select(request => request.ServiceGroupIds.Count + request.ServiceGroupNames.Count),
                Is.EqualTo(new List<int> { FlowGroupResolutionParameters.MaxSelectors, 1, 1 }));
            Assert.That(requests.All(request => request.NetworkGroupIds.Count == 0 && request.NetworkGroupNames.Count == 0), Is.True);
            Assert.That(members.Keys, Is.EquivalentTo(["id:1", "name:SHARED"]));
            Assert.That(Describe(members["id:1"]), Is.EqualTo(new List<string> { "https 443-443/6" }));
            Assert.That(members["id:1"].Single().FlowServiceObjectId, Is.EqualTo(9));
            Assert.That(Describe(members["name:SHARED"]), Is.EqualTo(new List<string> { "dns 53/17", "ntp 123/17" }));
            Assert.That(members["name:SHARED"].All(member => member.FlowServiceObjectId == null), Is.True);
        });
    }

    [Test]
    public async Task ResolveCatalogGroupMembersAsync_LeavesOutGroupsWhoseResolutionFailed()
    {
        Dictionary<string, List<WfReqElement>> members = await RequestElementServices.ResolveCatalogGroupMembersAsync(
            [Group("Missing")], _ => Task.FromResult<FlowGroupResolutionResult?>(null));

        Assert.That(members, Is.Empty);
    }

    /// <summary>
    /// A Flow service group id selected for an element is authoritative: a group task recording another group id does
    /// not stand for it under the same name, so the catalog resolves it; a task recording the same id does, whatever its
    /// name, and then alone: a legacy task recording no id is matched by name only if no task records the id.
    /// </summary>
    [Test]
    public void TicketGroupTasks_AnElementsFlowServiceGroupIdDecidesOverItsName()
    {
        WfReqElement selected = new() { Field = ElemFieldType.service.ToString(), FlowServiceGroupId = 42, Name = "Web", GroupName = "Web" };
        WfReqTask otherGroup = ModifyTask(1, "Web", 7, Service("http", 80, kTcp));
        WfReqTask sameGroupRenamed = ModifyTask(2, "Web-New", 42, Service("https", 443, kTcp));
        WfReqTask legacy = GroupTask(3, "Web", Service("dns", 53, kUdp));
        Dictionary<string, List<WfReqElement>> catalog = new()
        {
            [RequestElementServices.CatalogGroupKey(selected)] = [Service("ssh", 22, kTcp)]
        };

        Assert.Multiple(() =>
        {
            Assert.That(Describe(RequestElementServices.ElementMembers(selected, [otherGroup], catalog)),
                Is.EqualTo(new List<string> { "ssh 22/6" }), "a conflicting id");
            Assert.That(RequestElementServices.IsCatalogGroupReference(selected, [otherGroup]), Is.True);
            Assert.That(Describe(RequestElementServices.ElementMembers(selected, [otherGroup, sameGroupRenamed], catalog)),
                Is.EqualTo(new List<string> { "https 443/6" }), "a matching id");
            Assert.That(Describe(RequestElementServices.ElementMembers(selected, [legacy], catalog)),
                Is.EqualTo(new List<string> { "dns 53/17" }), "a legacy task without id");
            Assert.That(Describe(RequestElementServices.ElementMembers(selected, [legacy, otherGroup, sameGroupRenamed], catalog)),
                Is.EqualTo(new List<string> { "https 443/6" }), "a legacy task beside a task with the matching id");
        });
    }

    private static WfReqTask ModifyTask(long id, string groupName, long flowGroupId, params WfReqElement[] members)
    {
        WfReqTask task = GroupTask(id, groupName, members);
        task.TaskType = WfTaskType.group_modify.ToString();
        task.SetAddInfo(AdditionalInfoKeys.GroupId, flowGroupId.ToString());
        return task;
    }

    private static WfReqElement Service(string name, int port, int protoId)
    {
        return new WfReqElement { Field = ElemFieldType.service.ToString(), Name = name, Port = port, ProtoId = protoId, RequestAction = RequestAction.create.ToString() };
    }

    private static WfReqElement Group(string groupName)
    {
        return new WfReqElement { Field = ElemFieldType.service.ToString(), Name = groupName, GroupName = groupName };
    }

    private static WfReqElement Placeholder(string groupName) => Group(groupName);

    private static WfReqTask GroupTask(long id, string groupName, params WfReqElement[] members)
    {
        WfReqTask task = new() { Id = id, TaskType = WfTaskType.group_create.ToString(), Elements = [.. members] };
        foreach (WfReqElement member in members.Where(member => string.IsNullOrWhiteSpace(member.GroupName)))
        {
            member.GroupName = groupName;
        }
        task.SetAddInfo(AdditionalInfoKeys.GrpName, groupName);
        return task;
    }

    private static List<string> Describe(IEnumerable<WfReqElement> members)
    {
        return [.. members.Select(member => member.Port.HasValue
            ? $"{member.Name} {member.Port}{(member.PortEnd.HasValue ? $"-{member.PortEnd}" : "")}/{member.ProtoId}"
            : member.Name ?? "")];
    }
}
