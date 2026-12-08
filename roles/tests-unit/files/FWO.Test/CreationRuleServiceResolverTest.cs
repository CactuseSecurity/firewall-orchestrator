using FWO.Compliance.RulePositioning;
using FWO.Data;
using FWO.Data.Middleware;
using FWO.Data.RulePositioning;
using FWO.Data.Workflow;
using FWO.Services.Workflow;
using NUnit.Framework;
using CreationRuleServiceResolutionResult = FWO.Data.RulePositioning.PositioningResult<
    System.Collections.Generic.IReadOnlyList<FWO.Data.NetworkService>,
    FWO.Compliance.RulePositioning.CreationRuleServiceResolutionFailureCategory>;

namespace FWO.Test;

[TestFixture]
public class CreationRuleServiceResolverTest
{
    private static readonly int?[] TcpAndUdpProtocols = [6, 17];
    private static readonly long[] GroupIdSeven = [7];
    private static readonly string[] NamedGroupSelector = ["named-group"];

    [Test]
    public async Task DirectServices_ReturnActiveValidatedSemanticLeaves()
    {
        WfReqTask access = Access(
            Service(6, 443, null, RequestAction.create, serviceId: 7, name: "HTTPS"),
            Service(17, 53, 53, RequestAction.addAfterCreation, flowServiceId: 8, name: "DNS"),
            Service(6, 22, 22, RequestAction.delete));

        IReadOnlyList<NetworkService> result = AssertSuccess(
            await Resolver().ResolveAsync(access, [access], CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(result, Has.Count.EqualTo(2));
            Assert.That(result.Select(service => (service.ProtoId, service.DestinationPort, service.DestinationPortEnd)),
                Is.EqualTo(new[] { (6, (int?)443, (int?)null), (17, (int?)53, (int?)53) }));
            Assert.That(result[0].Id, Is.EqualTo(7));
            Assert.That(result[1].FlowServiceObjectId, Is.EqualTo(8));
            Assert.That(result, Is.Not.InstanceOf<List<NetworkService>>());
        });
    }

    [Test]
    public async Task DuplicateSemanticServices_ArePreserved()
    {
        WfReqTask access = Access(
            Service(6, 443, null, serviceId: 7, name: "first"),
            Service(6, 443, 443, serviceId: 8, name: "second"));

        IReadOnlyList<NetworkService> result = AssertSuccess(
            await Resolver().ResolveAsync(access, [access], CancellationToken.None));

        Assert.That(result, Has.Count.EqualTo(2));
    }

    [TestCase(6, null, null)]
    [TestCase(6, 0, 0)]
    [TestCase(-2, null, null)]
    public async Task InvalidDirectService_ReturnsInvalidInput(int protocol, int? port, int? portEnd)
    {
        WfReqTask access = Access(Service(protocol, port, portEnd));

        CreationRuleServiceResolutionFailureCategory failure = AssertFailure(
            await Resolver().ResolveAsync(access, [access], CancellationToken.None));

        Assert.That(failure, Is.EqualTo(CreationRuleServiceResolutionFailureCategory.InvalidInput));
    }

    [Test]
    public async Task NoActiveService_ReturnsInvalidInput()
    {
        WfReqTask access = Access(Service(6, 443, 443, RequestAction.delete));

        CreationRuleServiceResolutionFailureCategory failure = AssertFailure(
            await Resolver().ResolveAsync(access, [access], CancellationToken.None));

        Assert.That(failure, Is.EqualTo(CreationRuleServiceResolutionFailureCategory.InvalidInput));
    }

    [Test]
    public async Task CatalogGroups_ResolveByIdAndCaseInsensitiveName()
    {
        WfReqTask access = Access(
            GroupReference(flowGroupId: 7),
            GroupReference(name: "named-group"));
        FakeFlowGroupResolver groups = new(parameters => new FlowGroupResolutionResult
        {
            ServiceGroups =
            [
                .. parameters.ServiceGroupIds.Select(id => CatalogGroup(id, "ID-group", Member(1, 6, 443, 443))),
                .. parameters.ServiceGroupNames.Select(name => CatalogGroup(8, "NAMED-GROUP", Member(2, 17, 53, 53)))
            ]
        });

        IReadOnlyList<NetworkService> result = AssertSuccess(
            await Resolver(groups).ResolveAsync(access, [access], CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(result.Select(service => service.ProtoId), Is.EquivalentTo(TcpAndUdpProtocols));
            Assert.That(groups.CallCount, Is.EqualTo(2));
            Assert.That(groups.AllParameters.SelectMany(item => item.ServiceGroupIds), Is.EqualTo(GroupIdSeven));
            Assert.That(groups.AllParameters.SelectMany(item => item.ServiceGroupNames), Is.EqualTo(NamedGroupSelector));
        });
    }

    [Test]
    public async Task CatalogGroup_WithNormalizedServiceIdResolvesByNameWithoutFlowIdLookup()
    {
        WfReqElement reference = GroupReference(name: "named-group");
        reference.ServiceId = 7000;
        WfReqTask access = Access(reference);
        FakeFlowGroupResolver groups = new(parameters => new FlowGroupResolutionResult
        {
            ServiceGroups = [.. parameters.ServiceGroupNames.Select(_ =>
                CatalogGroup(8, "NAMED-GROUP", Member(2, 17, 53, 53)))]
        });

        IReadOnlyList<NetworkService> result = AssertSuccess(
            await Resolver(groups).ResolveAsync(access, [access], CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(result.Single().DestinationPort, Is.EqualTo(53));
            Assert.That(groups.AllParameters.SelectMany(item => item.ServiceGroupIds), Is.Empty);
            Assert.That(groups.AllParameters.SelectMany(item => item.ServiceGroupNames),
                Is.EqualTo(NamedGroupSelector));
        });
    }

    [Test]
    public async Task EmptyCatalogGroup_IsResolvedButCannotBeTheOnlyRequestedService()
    {
        WfReqTask access = Access(GroupReference(flowGroupId: 7));
        FakeFlowGroupResolver groups = new(new FlowGroupResolutionResult
        {
            ServiceGroups = [CatalogGroup(7, "empty")]
        });

        CreationRuleServiceResolutionFailureCategory failure = AssertFailure(
            await Resolver(groups).ResolveAsync(access, [access], CancellationToken.None));

        Assert.That(failure, Is.EqualTo(CreationRuleServiceResolutionFailureCategory.InvalidInput));
    }

    [Test]
    public async Task MissingCatalogGroup_ReturnsGroupUnresolvedWithSafeDiagnostic()
    {
        WfReqTask access = Access(GroupReference(flowGroupId: 99));

        CreationRuleServiceResolutionFailureCategory failure = AssertFailure(
            await Resolver(new FakeFlowGroupResolver(new FlowGroupResolutionResult()))
                .ResolveAsync(access, [access], CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(failure, Is.EqualTo(CreationRuleServiceResolutionFailureCategory.GroupUnresolved));
            Assert.That(failure.GetDiagnostic(), Does.Contain("service group").IgnoreCase);
            Assert.That(failure.GetDiagnostic(), Does.Not.Contain("99"));
        });
    }

    [Test]
    public async Task CatalogGroups_AreLoadedInBoundedChunks()
    {
        WfReqTask access = Access([.. Enumerable.Range(1, 101).Select(id => GroupReference(flowGroupId: id))]);
        FakeFlowGroupResolver groups = new(parameters => new FlowGroupResolutionResult
        {
            ServiceGroups = [.. parameters.ServiceGroupIds.Select(id =>
                CatalogGroup(id, $"group-{id}", Member(id, 6, (int)id, (int)id)))]
        });

        IReadOnlyList<NetworkService> result = AssertSuccess(
            await Resolver(groups).ResolveAsync(access, [access], CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(result, Has.Count.EqualTo(101));
            Assert.That(groups.CallCount, Is.EqualTo(2));
        });
    }

    [Test]
    public async Task ReferencedServiceObject_UsesRequestedTicketLocalState()
    {
        WfReqTask objectTask = ObjectTask(10, 1, Service(6, 8443, 8443, RequestAction.create));
        WfReqTask access = Access(ServiceReference(objectTask.Id));

        IReadOnlyList<NetworkService> result = AssertSuccess(
            await Resolver().ResolveAsync(access, [objectTask, access], CancellationToken.None));

        Assert.That(result.Single().DestinationPort, Is.EqualTo(8443));
    }

    [Test]
    public async Task NestedTicketGroups_ResolveAllLeafServices()
    {
        WfReqTask inner = GroupTask(10, 1, Service(17, 53, 53));
        WfReqTask outer = GroupTask(11, 2,
            Service(6, 443, 443),
            ServiceReference(inner.Id));
        WfReqTask access = Access(ServiceReference(outer.Id));

        IReadOnlyList<NetworkService> result = AssertSuccess(
            await Resolver().ResolveAsync(access, [inner, outer, access], CancellationToken.None));

        Assert.That(result.Select(service => service.ProtoId), Is.EquivalentTo(TcpAndUdpProtocols));
    }

    [Test]
    public async Task ModifiedTicketGroup_UsesEffectiveTicketMembersWithoutQueryingNormalizedGroupId()
    {
        WfReqElement deleted = Service(6, 80, 80, RequestAction.delete, flowServiceId: 1);
        WfReqElement added = Service(6, 443, 443, RequestAction.addAfterCreation, flowServiceId: 2);
        WfReqTask groupTask = GroupTask(10, 1, deleted, added);
        groupTask.TaskType = WfTaskType.group_modify.ToString();
        groupTask.SetAddInfo(AdditionalInfoKeys.SvcGrpId, "7000");
        groupTask.ServiceGroupId = 8000;
        WfReqTask access = Access(ServiceReference(groupTask.Id));
        FakeFlowGroupResolver groups = new(new FlowGroupResolutionResult());

        IReadOnlyList<NetworkService> result = AssertSuccess(
            await Resolver(groups).ResolveAsync(access, [groupTask, access], CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(result.Single().DestinationPort, Is.EqualTo(443));
            Assert.That(groups.CallCount, Is.Zero);
        });
    }

    [Test]
    public async Task CreatedTicketGroup_ExactMemberReferenceResolvesOnlyThatMember()
    {
        WfReqTask groupTask = GroupTask(10, 1,
            Service(6, 80, 80, serviceId: 1, name: "HTTP"),
            Service(6, 443, 443, serviceId: 2, name: "HTTPS"));
        WfReqElement reference = ServiceReference(groupTask.Id);
        reference.ServiceId = 2;
        reference.Name = "HTTPS";
        reference.ProtoId = 6;
        reference.Port = 443;
        reference.PortEnd = 443;
        WfReqTask access = Access(reference);

        IReadOnlyList<NetworkService> result = AssertSuccess(
            await Resolver().ResolveAsync(access, [groupTask, access], CancellationToken.None));

        Assert.That(result.Single().DestinationPort, Is.EqualTo(443));
    }

    [Test]
    public async Task ModifiedTicketGroup_ExactMemberReferenceUsesEffectiveState()
    {
        WfReqTask groupTask = GroupTask(10, 1,
            Service(6, 80, 80, RequestAction.delete, serviceId: 1, name: "HTTP"),
            Service(6, 443, 443, RequestAction.addAfterCreation, serviceId: 2, name: "HTTPS"));
        groupTask.TaskType = WfTaskType.group_modify.ToString();
        WfReqElement reference = ServiceReference(groupTask.Id);
        reference.ServiceId = 2;
        WfReqTask access = Access(reference);

        IReadOnlyList<NetworkService> result = AssertSuccess(
            await Resolver().ResolveAsync(access, [groupTask, access], CancellationToken.None));

        Assert.That(result.Single().DestinationPort, Is.EqualTo(443));
    }

    [Test]
    public async Task TicketGroupCycle_ReturnsGroupUnresolved()
    {
        WfReqTask first = GroupTask(10, 1, ServiceReference(11));
        WfReqTask second = GroupTask(11, 2, ServiceReference(10));
        WfReqTask access = Access(ServiceReference(first.Id));

        CreationRuleServiceResolutionFailureCategory failure = AssertFailure(
            await Resolver().ResolveAsync(access, [first, second, access], CancellationToken.None));

        Assert.That(failure, Is.EqualTo(CreationRuleServiceResolutionFailureCategory.GroupUnresolved));
    }

    [Test]
    public async Task ForwardTicketReference_ReturnsProtocolOrderInvalid()
    {
        WfReqTask access = Access(ServiceReference(10));
        WfReqTask objectTask = ObjectTask(10, 11, Service(6, 443, 443));

        CreationRuleServiceResolutionFailureCategory failure = AssertFailure(
            await Resolver().ResolveAsync(access, [access, objectTask], CancellationToken.None));

        Assert.That(failure, Is.EqualTo(CreationRuleServiceResolutionFailureCategory.ProtocolOrderInvalid));
    }

    [Test]
    public void Cancellation_IsPropagated()
    {
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        WfReqTask access = Access(Service(6, 443, 443));

        Assert.That(async () => await Resolver().ResolveAsync(access, [access], cancellation.Token),
            Throws.InstanceOf<OperationCanceledException>());
    }

    private static CreationRuleServiceResolver Resolver(IFlowGroupResolver? groups = null) =>
        new(groups ?? new FakeFlowGroupResolver(new FlowGroupResolutionResult()));

    private static IReadOnlyList<NetworkService> AssertSuccess(CreationRuleServiceResolutionResult result)
    {
        Assert.That(result.TryGetValue(out IReadOnlyList<NetworkService>? services), Is.True);
        return services!;
    }

    private static CreationRuleServiceResolutionFailureCategory AssertFailure(
        CreationRuleServiceResolutionResult result)
    {
        Assert.That(result.TryGetFailure(out CreationRuleServiceResolutionFailureCategory failure), Is.True);
        return failure;
    }

    private static WfReqTask Access(params WfReqElement[] services) => Access((IEnumerable<WfReqElement>)services);

    private static WfReqTask Access(IEnumerable<WfReqElement> services) => new()
    {
        Id = 100,
        TicketId = 5,
        TaskNumber = 10,
        TaskType = WfTaskType.access.ToString(),
        RequestAction = RequestAction.create.ToString(),
        Elements = [.. services]
    };

    private static WfReqTask ObjectTask(long id, int taskNumber, WfReqElement service) => new()
    {
        Id = id,
        TicketId = 5,
        TaskNumber = taskNumber,
        TaskType = WfTaskType.object_create.ToString(),
        Elements = [service]
    };

    private static WfReqTask GroupTask(long id, int taskNumber, params WfReqElement[] members) => new()
    {
        Id = id,
        TicketId = 5,
        TaskNumber = taskNumber,
        TaskType = WfTaskType.group_create.ToString(),
        Elements = [.. members]
    };

    private static WfReqElement Service(
        int protocol,
        int? port,
        int? portEnd,
        RequestAction action = RequestAction.create,
        long? serviceId = null,
        long? flowServiceId = null,
        string? name = null) => new()
        {
            Field = ElemFieldType.service.ToString(),
            ProtoId = protocol,
            Port = port,
            PortEnd = portEnd,
            ServiceId = serviceId,
            FlowServiceObjectId = flowServiceId,
            Name = name,
            RequestAction = action.ToString()
        };

    private static WfReqElement GroupReference(long? flowGroupId = null, string? name = null) => new()
    {
        Field = ElemFieldType.service.ToString(),
        FlowServiceGroupId = flowGroupId,
        GroupName = name,
        RequestAction = RequestAction.create.ToString()
    };

    private static WfReqElement ServiceReference(long objectTaskId) => new()
    {
        Field = ElemFieldType.service.ToString(),
        ObjectTaskId = objectTaskId,
        RequestAction = RequestAction.create.ToString()
    };

    private static FlowServiceMemberResolution Member(
        long id,
        int protocol,
        int? port,
        int? portEnd) => new()
        {
            Id = id,
            Name = $"service-{id}",
            ProtoId = protocol,
            PortStart = port,
            PortEnd = portEnd
        };

    private static FlowServiceGroupResolution CatalogGroup(
        long id,
        string name,
        params FlowServiceMemberResolution[] members) => new()
        {
            Id = id,
            Name = name,
            Members = [.. members]
        };

    private sealed class FakeFlowGroupResolver : IFlowGroupResolver
    {
        private readonly Func<FlowGroupResolutionParameters, FlowGroupResolutionResult> response;

        public int CallCount { get; private set; }
        public List<FlowGroupResolutionParameters> AllParameters { get; } = [];

        public FakeFlowGroupResolver(FlowGroupResolutionResult response)
            : this(_ => response)
        { }

        public FakeFlowGroupResolver(Func<FlowGroupResolutionParameters, FlowGroupResolutionResult> response)
        {
            this.response = response;
        }

        public Task<FlowGroupResolutionResult> ResolveFlowGroupMembersAsync(
            FlowGroupResolutionParameters parameters,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CallCount++;
            AllParameters.Add(parameters);
            return Task.FromResult(response(parameters));
        }
    }
}
