using FWO.Config.Api;
using FWO.Data.Flow;
using FWO.Data.Modelling;
using FWO.Data.Workflow;
using FWO.Middleware.Server.Requests;
using FWO.Middleware.Server.Responses;
using FWO.Middleware.Server.Services;
using FWO.Services.Workflow;
using NUnit.Framework;

namespace FWO.Test;

/// <summary>
/// Covers createTicket group entries with the predicate <c>modify</c>, which turn the members to add and to remove
/// into a <c>group_modify</c> request task of an existing Flow group.
/// </summary>
[TestFixture]
internal class WorkflowTicketGroupModifyBuilderTest
{
    private const int kTicketStateId = 3;
    private const int kRequesterId = 77;
    private const int kTcpProtocolId = 6;
    private const int kUdpProtocolId = 17;
    private const long kNetworkGroupId = 500;
    private const long kServiceGroupId = 600;

    [Test]
    public void ModifyNetworkGroup_MarksKeptAddedAndRemovedMembers()
    {
        CreateTicketRequest request = CreateRequest();
        request.AddressObjects =
        [
            new CreateTicketRequest.CreateAddressObjectRequest { Id = -1, Name = "new-host", IpHost = "192.0.2.30" }
        ];
        request.AddressGroups =
        [
            new CreateTicketRequest.CreateAddressGroupRequest
            {
                Predicate = "modify",
                Id = kNetworkGroupId,
                AddMemberIds = [13, -1],
                RemoveMemberIds = [11]
            }
        ];

        WfTicket ticket = Build(request);

        WfReqTask groupTask = ticket.Tasks.Single(task => task.TaskType == WfTaskType.group_modify.ToString());
        Assert.Multiple(() =>
        {
            Assert.That(groupTask.RequestAction, Is.EqualTo(RequestAction.modify.ToString()));
            Assert.That(groupTask.Title, Is.EqualTo("app-servers"));
            Assert.That(groupTask.WorkflowEntityId, Is.Null);
            Assert.That(groupTask.GetAddInfoValue(AdditionalInfoKeys.GrpName), Is.EqualTo("app-servers"));
            Assert.That(groupTask.GetAddInfoLongValue(AdditionalInfoKeys.GroupId), Is.EqualTo(kNetworkGroupId));
            Assert.That(groupTask.Approvals.Single().StateId, Is.EqualTo(kTicketStateId));
            Assert.That(groupTask.Elements, Has.Count.EqualTo(4));
            Assert.That(groupTask.Elements.All(element => element.Field == ElemFieldType.source.ToString()), Is.True);
            Assert.That(ActionOfFlowObject(groupTask, 12), Is.EqualTo(RequestAction.unchanged.ToString()));
            Assert.That(groupTask.Elements.Single(element => element.FlowNetworkObjectId == 12).IpString, Is.EqualTo("192.0.2.12"));
            Assert.That(ActionOfFlowObject(groupTask, 13), Is.EqualTo(RequestAction.create.ToString()));
            Assert.That(ActionOfFlowObject(groupTask, 11), Is.EqualTo(RequestAction.delete.ToString()));
            Assert.That(groupTask.Elements.Single(element => element.FlowNetworkObjectId == 11).IpString, Is.EqualTo("192.0.2.11"));
            Assert.That(groupTask.Elements.Single(element => element.ObjectTaskEntityId == -1).RequestAction,
                Is.EqualTo(RequestAction.create.ToString()));
            Assert.That(ticket.Tasks.Count(task => task.TaskType == WfTaskType.object_create.ToString()), Is.EqualTo(1));
        });
    }

    [Test]
    public void ModifyServiceGroup_MarksKeptAddedAndRemovedMembers()
    {
        CreateTicketRequest request = CreateRequest();
        request.ServiceObjects =
        [
            new CreateTicketRequest.CreateServiceObjectRequest { Id = -2, Name = "esp", Protocol = "50" }
        ];
        request.ServiceGroups =
        [
            new CreateTicketRequest.CreateServiceGroupRequest
            {
                Predicate = " Modify ",
                Id = kServiceGroupId,
                Name = "WEB-SERVICES",
                AddMemberIds = [-2],
                RemoveMemberIds = [21]
            }
        ];

        WfTicket ticket = Build(request);

        WfReqTask groupTask = ticket.Tasks.Single(task => task.TaskType == WfTaskType.group_modify.ToString());
        WfReqElement removed = groupTask.Elements.Single(element => element.FlowServiceObjectId == 21);
        WfReqElement kept = groupTask.Elements.Single(element => element.FlowServiceObjectId == 22);
        Assert.Multiple(() =>
        {
            Assert.That(groupTask.GetAddInfoValue(AdditionalInfoKeys.GrpName), Is.EqualTo("web-services"));
            Assert.That(groupTask.GetAddInfoLongValue(AdditionalInfoKeys.GroupId), Is.EqualTo(kServiceGroupId));
            Assert.That(groupTask.Elements, Has.Count.EqualTo(3));
            Assert.That(groupTask.Elements.All(element => element.Field == ElemFieldType.service.ToString()), Is.True);
            Assert.That(kept.RequestAction, Is.EqualTo(RequestAction.unchanged.ToString()));
            Assert.That(kept.Port, Is.EqualTo(443));
            Assert.That(groupTask.Elements.Single(element => element.ObjectTaskEntityId == -2).RequestAction,
                Is.EqualTo(RequestAction.create.ToString()));
            Assert.That(removed.RequestAction, Is.EqualTo(RequestAction.delete.ToString()));
            Assert.That(removed.Port, Is.EqualTo(80));
            Assert.That(removed.ProtoId, Is.EqualTo(kTcpProtocolId));
        });
    }

    [Test]
    public void ModifyGroup_OnlyAddingKeepsAllCurrentMembers()
    {
        CreateTicketRequest request = CreateRequest();
        request.AddressGroups =
        [
            new CreateTicketRequest.CreateAddressGroupRequest { Predicate = "modify", Id = kNetworkGroupId, AddMemberIds = [13] }
        ];

        WfTicket ticket = Build(request);

        WfReqTask groupTask = ticket.Tasks.Single();
        Assert.Multiple(() =>
        {
            Assert.That(ActionOfFlowObject(groupTask, 11), Is.EqualTo(RequestAction.unchanged.ToString()));
            Assert.That(ActionOfFlowObject(groupTask, 12), Is.EqualTo(RequestAction.unchanged.ToString()));
            Assert.That(ActionOfFlowObject(groupTask, 13), Is.EqualTo(RequestAction.create.ToString()));
        });
    }

    [Test]
    public void ModifyGroup_CanReplaceAllMembers()
    {
        CreateTicketRequest request = CreateRequest();
        request.AddressGroups =
        [
            new CreateTicketRequest.CreateAddressGroupRequest
            {
                Predicate = "modify",
                Id = kNetworkGroupId,
                AddMemberIds = [13],
                RemoveMemberIds = [11, 12]
            }
        ];

        WfTicket ticket = Build(request);

        WfReqTask groupTask = ticket.Tasks.Single();
        Assert.Multiple(() =>
        {
            Assert.That(ActionOfFlowObject(groupTask, 11), Is.EqualTo(RequestAction.delete.ToString()));
            Assert.That(ActionOfFlowObject(groupTask, 12), Is.EqualTo(RequestAction.delete.ToString()));
            Assert.That(ActionOfFlowObject(groupTask, 13), Is.EqualTo(RequestAction.create.ToString()));
        });
    }

    [Test]
    public void ModifyGroup_SplitTasksBothListTheCompleteTargetMembers()
    {
        CreateTicketRequest request = CreateRequest();
        request.Options.SortTasks = true;
        request.AddressGroups =
        [
            new CreateTicketRequest.CreateAddressGroupRequest
            {
                Predicate = "modify",
                Id = kNetworkGroupId,
                AddMemberIds = [13],
                RemoveMemberIds = [11]
            }
        ];

        WfTicket ticket = Build(request);

        List<WfReqTask> groupTasks = [.. ticket.Tasks.Where(task => task.TaskType == WfTaskType.group_modify.ToString())];
        Assert.Multiple(() =>
        {
            Assert.That(groupTasks, Has.Count.EqualTo(2));
            foreach (WfReqTask groupTask in groupTasks)
            {
                List<long?> activeMembers = [.. groupTask.Elements
                    .Where(element => element.RequestAction != RequestAction.delete.ToString())
                    .Select(element => element.FlowNetworkObjectId)];
                Assert.That(activeMembers, Is.EquivalentTo(new long?[] { 12, 13 }));
            }
            Assert.That(groupTasks[0].Elements.Any(element => element.RequestAction == RequestAction.create.ToString()), Is.True);
            Assert.That(groupTasks[1].Elements.Single(element => element.RequestAction == RequestAction.delete.ToString()).FlowNetworkObjectId,
                Is.EqualTo(11));
        });
    }

    [Test]
    public void ModifyGroup_RuleCanReferenceModifiedGroupByFlowId()
    {
        CreateTicketRequest request = CreateRequest();
        request.AddressGroups =
        [
            new CreateTicketRequest.CreateAddressGroupRequest { Predicate = "modify", Id = kNetworkGroupId, AddMemberIds = [13] }
        ];
        request.Rules = [new CreateTicketRequest.CreateTicketRuleRequest { Action = "accept", DestinationGroups = [kNetworkGroupId] }];

        WfTicket ticket = Build(request);

        WfReqTask accessTask = ticket.Tasks.Single(task => task.TaskType == WfTaskType.access.ToString());
        Assert.That(accessTask.Elements.Single().FlowNetworkGroupId, Is.EqualTo(kNetworkGroupId));
    }

    [Test]
    public void ModifyGroup_IgnoresNoOpsAndRepeatedIds()
    {
        CreateTicketRequest request = CreateRequest();
        request.AddressGroups =
        [
            new CreateTicketRequest.CreateAddressGroupRequest
            {
                Predicate = "modify",
                Id = kNetworkGroupId,
                AddMemberIds = [11, 13, 13],
                RemoveMemberIds = [99]
            }
        ];

        WfTicket ticket = Build(request);

        WfReqTask groupTask = ticket.Tasks.Single();
        Assert.Multiple(() =>
        {
            Assert.That(groupTask.Elements, Has.Count.EqualTo(3));
            Assert.That(ActionOfFlowObject(groupTask, 11), Is.EqualTo(RequestAction.unchanged.ToString()));
            Assert.That(groupTask.Elements.Count(element => element.RequestAction == RequestAction.create.ToString()), Is.EqualTo(1));
            Assert.That(groupTask.Elements.Any(element => element.RequestAction == RequestAction.delete.ToString()), Is.False);
        });
    }

    [Test]
    public void ModifyGroup_RejectsChangesThatChangeNothing()
    {
        CreateTicketRequest request = CreateRequest();
        request.AddressGroups =
        [
            new CreateTicketRequest.CreateAddressGroupRequest
            {
                Predicate = "modify",
                Id = kNetworkGroupId,
                AddMemberIds = [12],
                RemoveMemberIds = [13]
            }
        ];
        request.ServiceGroups =
        [
            new CreateTicketRequest.CreateServiceGroupRequest { Predicate = "modify", Id = kServiceGroupId }
        ];

        List<RequestValidationError> errors = BuildErrors(request);

        Assert.Multiple(() =>
        {
            Assert.That(errors.Select(error => error.Path), Is.EquivalentTo(["addressGroups[0]", "serviceGroups[0]"]));
            Assert.That(MessageAt(errors, "addressGroups[0]"), Does.Contain("does not change group 'app-servers'"));
            Assert.That(MessageAt(errors, "serviceGroups[0]"), Does.Contain("does not change group 'web-services'"));
        });
    }

    [Test]
    public void ModifyGroup_RejectsRemovingAllMembers()
    {
        CreateTicketRequest request = CreateRequest();
        request.ServiceGroups =
        [
            new CreateTicketRequest.CreateServiceGroupRequest
            {
                Predicate = "modify",
                Id = kServiceGroupId,
                AddMemberIds = [22],
                RemoveMemberIds = [21, 22]
            }
        ];

        List<RequestValidationError> errors = BuildErrors(request);

        Assert.Multiple(() =>
        {
            Assert.That(errors.Single().Path, Is.EqualTo("serviceGroups[0].removeMemberIds"));
            Assert.That(errors.Single().Message, Does.Contain("at least one member"));
        });
    }

    [Test]
    public void ModifyGroup_ReportsAllEntryErrorsTogether()
    {
        CreateTicketRequest request = CreateRequest();
        request.ServiceObjects = [new CreateTicketRequest.CreateServiceObjectRequest { Id = -2, Name = "dns", Protocol = "udp", PortStart = 53, PortEnd = 53 }];
        request.AddressGroups =
        [
            new CreateTicketRequest.CreateAddressGroupRequest { Predicate = "modify", Id = 999, AddMemberIds = [11] },
            new CreateTicketRequest.CreateAddressGroupRequest { Predicate = "modify", Id = kNetworkGroupId, Name = "other-name" },
            new CreateTicketRequest.CreateAddressGroupRequest { Predicate = "modify", Id = -5, AddMemberIds = [11] },
            new CreateTicketRequest.CreateAddressGroupRequest { Predicate = "delete", Id = -6, MemberIds = [11] },
            new CreateTicketRequest.CreateAddressGroupRequest { Predicate = "rename", Id = -7, MemberIds = [11] }
        ];
        request.ServiceGroups =
        [
            new CreateTicketRequest.CreateServiceGroupRequest { Predicate = "modify", Id = kServiceGroupId, AddMemberIds = [23, 98, -2, -1] },
            new CreateTicketRequest.CreateServiceGroupRequest { Predicate = "modify", Id = kServiceGroupId, AddMemberIds = [23] }
        ];

        List<RequestValidationError> errors = BuildErrors(request);

        Assert.Multiple(() =>
        {
            Assert.That(errors.Select(error => error.Path), Is.EquivalentTo(
            [
                "addressGroups[0].id",
                "addressGroups[1].name",
                "addressGroups[1]",
                "addressGroups[2].id",
                "addressGroups[3].predicate",
                "addressGroups[4].predicate",
                "serviceGroups[0].addMemberIds[1]",
                "serviceGroups[0].addMemberIds[3]",
                "serviceGroups[1].id"
            ]));
            Assert.That(MessageAt(errors, "addressGroups[0].id"), Does.Contain("Unknown Flow network group id 999"));
            Assert.That(MessageAt(errors, "addressGroups[1].name"), Does.Contain("renaming a group is not supported"));
            Assert.That(MessageAt(errors, "addressGroups[1]"), Does.Contain("does not change group"));
            Assert.That(MessageAt(errors, "addressGroups[2].id"), Does.Contain("positive id of an existing Flow group"));
            Assert.That(MessageAt(errors, "addressGroups[3].predicate"), Is.EqualTo("not implemented yet"));
            Assert.That(MessageAt(errors, "addressGroups[4].predicate"), Does.Contain("Unknown predicate"));
            Assert.That(MessageAt(errors, "serviceGroups[0].addMemberIds[1]"), Does.Contain("Unknown Flow service object id 98"));
            Assert.That(MessageAt(errors, "serviceGroups[0].addMemberIds[3]"), Does.Contain("Unknown request object id -1"));
            Assert.That(MessageAt(errors, "serviceGroups[1].id"), Does.Contain("more than once"));
        });
    }

    [Test]
    public void ModifyGroup_RejectsGroupsThatAreNotOffered()
    {
        FlowReferenceCatalog flowReferences = CreateFlowReferences();
        flowReferences.NetworkGroups[kNetworkGroupId].ShowInRequestModule = false;
        flowReferences.ServiceGroups[kServiceGroupId].RemovedDate = DateTime.UtcNow;
        CreateTicketRequest request = CreateRequest();
        request.AddressGroups =
        [
            new CreateTicketRequest.CreateAddressGroupRequest { Predicate = "modify", Id = kNetworkGroupId, AddMemberIds = [13] }
        ];
        request.ServiceGroups =
        [
            new CreateTicketRequest.CreateServiceGroupRequest { Predicate = "modify", Id = kServiceGroupId, AddMemberIds = [23] }
        ];

        List<RequestValidationError> errors = BuildErrors(request, flowReferences);

        Assert.Multiple(() =>
        {
            Assert.That(errors.Select(error => error.Path), Is.EquivalentTo(["addressGroups[0].id", "serviceGroups[0].id"]));
            Assert.That(MessageAt(errors, "addressGroups[0].id"),
                Is.EqualTo("Flow network group id 500 is not offered in the request module, so it cannot be modified: it is hidden from the request module."));
            Assert.That(MessageAt(errors, "serviceGroups[0].id"),
                Is.EqualTo("Flow service group id 600 is not offered in the request module, so it cannot be modified: it was removed."));
        });
    }

    [Test]
    public void ModifyGroup_NamesMissingNameAsReason()
    {
        FlowReferenceCatalog flowReferences = CreateFlowReferences();
        flowReferences.NetworkGroups[kNetworkGroupId].Name = "";
        flowReferences.NetworkGroups[kNetworkGroupId].State = FlowState.Implemented;
        CreateTicketRequest request = CreateRequest();
        request.AddressGroups =
        [
            new CreateTicketRequest.CreateAddressGroupRequest { Predicate = "modify", Id = kNetworkGroupId, AddMemberIds = [13] }
        ];

        List<RequestValidationError> errors = BuildErrors(request, flowReferences);

        Assert.That(MessageAt(errors, "addressGroups[0].id"),
            Is.EqualTo("Flow network group id 500 is not offered in the request module, so it cannot be modified: it has no name."));
    }

    [Test]
    [TestCase(FlowState.Denied, "its state is 'denied'")]
    [TestCase(FlowState.Removed, "it was removed")]
    public void ModifyGroup_NamesDeadStateAsReason(string state, string expectedReason)
    {
        FlowReferenceCatalog flowReferences = CreateFlowReferences();
        flowReferences.ServiceGroups[kServiceGroupId].State = state;
        CreateTicketRequest request = CreateRequest();
        request.ServiceGroups =
        [
            new CreateTicketRequest.CreateServiceGroupRequest { Predicate = "modify", Id = kServiceGroupId, AddMemberIds = [23] }
        ];

        List<RequestValidationError> errors = BuildErrors(request, flowReferences);

        Assert.That(MessageAt(errors, "serviceGroups[0].id"), Does.EndWith($"cannot be modified: {expectedReason}."));
    }

    [Test]
    public void ModifyGroup_NamesAllReasonsOfAGroup()
    {
        FlowReferenceCatalog flowReferences = CreateFlowReferences();
        FlowNwGroup networkGroup = flowReferences.NetworkGroups[kNetworkGroupId];
        networkGroup.Name = " ";
        networkGroup.ShowInRequestModule = false;
        networkGroup.RemovedDate = DateTime.UtcNow;
        CreateTicketRequest request = CreateRequest();
        request.AddressGroups =
        [
            new CreateTicketRequest.CreateAddressGroupRequest { Predicate = "modify", Id = kNetworkGroupId, AddMemberIds = [13] }
        ];

        List<RequestValidationError> errors = BuildErrors(request, flowReferences);

        Assert.That(MessageAt(errors, "addressGroups[0].id"),
            Does.EndWith("cannot be modified: it has no name; it is hidden from the request module; it was removed."));
    }

    [Test]
    public void ModifyGroup_RejectsMemberOfWrongKind()
    {
        CreateTicketRequest request = CreateRequest();
        request.ServiceObjects = [new CreateTicketRequest.CreateServiceObjectRequest { Id = -2, Name = "dns", Protocol = "udp", PortStart = 53, PortEnd = 53 }];
        request.AddressGroups =
        [
            new CreateTicketRequest.CreateAddressGroupRequest { Predicate = "modify", Id = kNetworkGroupId, AddMemberIds = [13, -2] }
        ];

        List<RequestValidationError> errors = BuildErrors(request);

        Assert.Multiple(() =>
        {
            Assert.That(errors.Single().Path, Is.EqualTo("addressGroups[0].addMemberIds[1]"));
            Assert.That(errors.Single().Message, Does.Contain("addressobject"));
        });
    }

    [Test]
    public void CreateGroup_StillUsesNegativeIdAndGroupCreateTask()
    {
        CreateTicketRequest request = CreateRequest();
        request.AddressGroups =
        [
            new CreateTicketRequest.CreateAddressGroupRequest { Predicate = "CREATE", Id = -3, Name = "new-group", MemberIds = [11] }
        ];

        WfTicket ticket = Build(request);

        WfReqTask groupTask = ticket.Tasks.Single();
        Assert.Multiple(() =>
        {
            Assert.That(groupTask.TaskType, Is.EqualTo(WfTaskType.group_create.ToString()));
            Assert.That(groupTask.WorkflowEntityId, Is.EqualTo(-3));
            Assert.That(groupTask.Elements.Single().RequestAction, Is.EqualTo(RequestAction.create.ToString()));
        });
    }

    private static string? ActionOfFlowObject(WfReqTask task, long flowObjectId)
    {
        return task.Elements.Single(element => element.FlowNetworkObjectId == flowObjectId).RequestAction;
    }

    private static string MessageAt(List<RequestValidationError> errors, string path)
    {
        return errors.Single(error => error.Path == path).Message;
    }

    private static CreateTicketRequest CreateRequest()
    {
        return new CreateTicketRequest
        {
            RequestorName = "Alice Example",
            RequestorId = "alice",
            RuleContactName = "Bob Approver",
            RuleContactId = "bob",
            Title = "Change group members",
            Rules = []
        };
    }

    /// <summary>The builder for a request without time objects, whose names are resolved without asking the API.</summary>
    private static WorkflowTicketBuilder CreateBuilder(CreateTicketRequest request)
    {
        TimeObjectNameService nameService = new(new SimulatedApiConnection(), new ModellingNamingConvention(),
            new Dictionary<string, string>(), TimeZoneInfo.Utc, int.MaxValue, int.MaxValue);
        return new WorkflowTicketBuilder(new GlobalConfig(),
            WorkflowTicketTimeObjectNames.ResolveAsync(request, nameService, TimeZoneInfo.Utc, DateTime.UtcNow).GetAwaiter().GetResult());
    }

    private static WfTicket Build(CreateTicketRequest request)
    {
        WorkflowTicketBuilder builder = CreateBuilder(request);
        return builder.Build(request, kTicketStateId, kRequesterId, CreateLookups(), CreateProtocolIds(), CreateFlowReferences());
    }

    private static List<RequestValidationError> BuildErrors(CreateTicketRequest request, FlowReferenceCatalog? flowReferences = null)
    {
        WorkflowTicketBuilder builder = CreateBuilder(request);
        CreateTicketValidationException exception = Assert.Throws<CreateTicketValidationException>(() =>
            builder.Build(request, kTicketStateId, kRequesterId, CreateLookups(), CreateProtocolIds(), flowReferences ?? CreateFlowReferences()))!;
        return exception.Errors.Errors;
    }

    private static RuleTaskLookups CreateLookups()
    {
        return new RuleTaskLookups([], new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { ["accept"] = 1 },
            new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { ["log"] = 1 });
    }

    private static Dictionary<string, int> CreateProtocolIds()
    {
        return new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["tcp"] = kTcpProtocolId,
            ["udp"] = kUdpProtocolId,
            ["50"] = 50
        };
    }

    private static FlowReferenceCatalog CreateFlowReferences()
    {
        List<FlowNwObject> networkObjects =
        [
            new FlowNwObject { Id = 11, Name = "host-11", IpStart = "192.0.2.11", IpEnd = "192.0.2.11" },
            new FlowNwObject { Id = 12, Name = "host-12", IpStart = "192.0.2.12", IpEnd = "192.0.2.12" },
            new FlowNwObject { Id = 13, Name = "net-13", IpStart = "198.51.100.0", IpEnd = "198.51.100.255" }
        ];
        List<FlowSvcObject> serviceObjects =
        [
            new FlowSvcObject { Id = 21, Name = "http", ProtoId = kTcpProtocolId, PortStart = 80, PortEnd = 80 },
            new FlowSvcObject { Id = 22, Name = "https", ProtoId = kTcpProtocolId, PortStart = 443, PortEnd = 443 },
            new FlowSvcObject { Id = 23, Name = "dns", ProtoId = kUdpProtocolId, PortStart = 53, PortEnd = 53 }
        ];
        FlowNwGroup networkGroup = new()
        {
            Id = kNetworkGroupId,
            Name = "app-servers",
            ShowInRequestModule = true,
            NwGroupMembers =
            [
                new FlowNwGroupMember { NwGroupId = kNetworkGroupId, NwObjectId = 11, NwObject = networkObjects[0] },
                new FlowNwGroupMember { NwGroupId = kNetworkGroupId, NwObjectId = 12, NwObject = networkObjects[1] }
            ]
        };
        FlowSvcGroup serviceGroup = new()
        {
            Id = kServiceGroupId,
            Name = "web-services",
            ShowInRequestModule = true,
            SvcGroupMembers =
            [
                new FlowSvcGroupMember { SvcGroupId = kServiceGroupId, SvcObjectId = 21, SvcObject = serviceObjects[0] },
                new FlowSvcGroupMember { SvcGroupId = kServiceGroupId, SvcObjectId = 22, SvcObject = serviceObjects[1] }
            ]
        };
        return new FlowReferenceCatalog(networkObjects, [networkGroup], serviceObjects, [serviceGroup], []);
    }
}
