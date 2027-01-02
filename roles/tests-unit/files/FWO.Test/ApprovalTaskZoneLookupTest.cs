using Bunit;
using FWO.Api.Client;
using FWO.Basics;
using FWO.Data.Middleware;
using FWO.Data.Workflow;
using FWO.Middleware.Client;
using FWO.Services.Workflow;
using FWO.Ui.Pages.Request;
using FWO.Ui.Services;
using Microsoft.Extensions.DependencyInjection;
using NetTools;
using NUnit.Framework;
using RestSharp;
using System.Net;
using System.Security.Claims;

namespace FWO.Test;

[TestFixture]
internal class ApprovalTaskZoneLookupTest
{
    private static readonly IPAddressRange kHost = IPAddressRange.Parse("10.0.0.5");
    private static readonly IPAddressRange kNetwork = IPAddressRange.Parse("10.0.1.0/24");

    [Test]
    public void ZoneNames_ReturnsStoredDistinctNamesAndNothingForUnknownRanges()
    {
        ApprovalTaskZoneLookup lookup = new();

        lookup.Set(kHost, ["dmz", "", "dmz", "backend"]);
        lookup.Set(kNetwork, []);

        Assert.Multiple(() =>
        {
            Assert.That(lookup.ZoneNames(IPAddressRange.Parse("10.0.0.5")), Is.EqualTo(new List<string> { "dmz", "backend" }));
            Assert.That(lookup.Contains(kNetwork), Is.True);
            Assert.That(lookup.ZoneNames(kNetwork), Is.Empty);
            Assert.That(lookup.Contains(IPAddressRange.Parse("10.0.0.6")), Is.False);
            Assert.That(lookup.ZoneNames(IPAddressRange.Parse("10.0.0.6")), Is.Empty);
            Assert.That(lookup.Count, Is.EqualTo(2));
        });
    }

    [Test]
    public void MissingRanges_ReturnsEachUnknownRangeOfAllTasksOnce()
    {
        ApprovalTaskZoneLookup lookup = new();
        lookup.Set(kNetwork, ["dmz"]);
        List<WfReqTask> tasks =
        [
            Task(Element("10.0.0.5"), Element("10.0.1.0/24"), new WfReqElement { Field = ElemFieldType.service.ToString(), Port = 443 }),
            Task(Element("10.0.0.5"), Element("10.0.2.1", "10.0.2.9"), new WfReqElement { Field = ElemFieldType.source.ToString(), GroupName = "grp" })
        ];

        List<IPAddressRange> missing = lookup.MissingRanges(tasks);

        Assert.That(missing.Select(range => $"{range.Begin}-{range.End}"),
            Is.EqualTo(new List<string> { "10.0.0.5-10.0.0.5", "10.0.2.1-10.0.2.9" }));
    }

    [Test]
    public async Task ResolveMissingAsync_StoresTheZonesPerRangeAndAsksOnlyOnce()
    {
        FakeMiddlewareClient client = new((addresses, _) => Success(
        [
            new AddressZoneResponse { AddressIndex = 0, ZoneId = 20, ZoneName = "backend" },
            new AddressZoneResponse { AddressIndex = 0, ZoneId = 10, ZoneName = "dmz" }
        ]));
        ApprovalTaskZoneLookup lookup = new();
        List<WfReqTask> tasks = [Task(Element("10.0.0.5"), Element("10.9.9.9"))];

        bool firstResult = await lookup.ResolveMissingAsync(client, tasks);
        bool secondResult = await lookup.ResolveMissingAsync(client, tasks);

        Assert.Multiple(() =>
        {
            Assert.That(firstResult && secondResult, Is.True);
            Assert.That(client.Calls, Has.Count.EqualTo(1));
            Assert.That(client.Calls[0].Select(address => string.Join("-", address.IpRange)),
                Is.EqualTo(new List<string> { "10.0.0.5-10.0.0.5", "10.9.9.9-10.9.9.9" }));
            Assert.That(lookup.ZoneNames(kHost), Is.EqualTo(new List<string> { "backend", "dmz" }));
            Assert.That(lookup.Contains(IPAddressRange.Parse("10.9.9.9")), Is.True);
            Assert.That(lookup.ZoneNames(IPAddressRange.Parse("10.9.9.9")), Is.Empty);
        });
    }

    [Test]
    public async Task ResolveMissingAsync_SplitsLargeTicketsIntoRequestsOfTheMaximumSize()
    {
        FakeMiddlewareClient client = new((addresses, _) => Success(
            [new AddressZoneResponse { AddressIndex = addresses.Count - 1, ZoneId = 1, ZoneName = "last" }]));
        int rangeCount = ResolveAddressZonesParameters.kMaxAddresses + 2;
        List<WfReqElement> elements = [.. Enumerable.Range(0, rangeCount).Select(index => Element($"10.1.{index / 256}.{index % 256}"))];
        ApprovalTaskZoneLookup lookup = new();

        await lookup.ResolveMissingAsync(client, [Task([.. elements])]);

        Assert.Multiple(() =>
        {
            Assert.That(client.Calls.Select(call => call.Count), Is.EqualTo(new List<int> { ResolveAddressZonesParameters.kMaxAddresses, 2 }));
            Assert.That(lookup.Count, Is.EqualTo(rangeCount));
            Assert.That(lookup.ZoneNames(elements[rangeCount - 1].GetIpRange()!), Is.EqualTo(new List<string> { "last" }));
        });
    }

    [Test]
    public async Task ResolveMissingAsync_LeavesTheRangesUnknownWhenTheMiddlewareFails()
    {
        FakeMiddlewareClient client = new((_, request) => new RestResponse<List<AddressZoneResponse>>(request)
        {
            StatusCode = HttpStatusCode.Forbidden,
            ResponseStatus = ResponseStatus.Completed
        });
        ApprovalTaskZoneLookup lookup = new();

        bool result = await lookup.ResolveMissingAsync(client, [Task(Element("10.0.0.5"))]);

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.False);
            Assert.That(lookup.Contains(kHost), Is.False);
        });
    }

    [Test]
    public async Task ResolveMissingAsync_ResolvesExistingGroupsThroughTheCatalogAndShowsTheZonesOfTheirMembers()
    {
        FakeMiddlewareClient client = new((addresses, _) => Success(
            [.. addresses.Select((address, index) => new AddressZoneResponse
            {
                AddressIndex = index,
                ZoneId = address.IpRange[0].StartsWith("10.0.1.") ? 10 : 20,
                ZoneName = address.IpRange[0].StartsWith("10.0.1.") ? "dmz" : "backend"
            })]))
        {
            RespondToGroups = parameters => GroupSuccess(parameters.NetworkGroupNames.Contains("AR-Db")
                ? [new FlowNetworkGroupResolution { Id = 3, Name = "AR-Db", Members = [new() { IpStart = "10.0.1.1", IpEnd = "10.0.1.9" }] }]
                : [])
        };
        WfReqElement appRole = new() { Field = ElemFieldType.destination.ToString(), Name = "AR-Db", GroupName = "AR-Db" };
        WfReqElement unknownGroup = new() { Field = ElemFieldType.destination.ToString(), Name = "AR-Gone", GroupName = "AR-Gone" };
        List<WfReqTask> tasks = [Task(Element("10.0.0.5"), appRole, unknownGroup)];
        ApprovalTaskZoneLookup lookup = new();

        bool firstResult = await lookup.ResolveMissingAsync(client, tasks);
        bool secondResult = await lookup.ResolveMissingAsync(client, tasks);

        Assert.Multiple(() =>
        {
            Assert.That(firstResult && secondResult, Is.True);
            Assert.That(client.GroupCalls, Has.Count.EqualTo(1));
            Assert.That(client.GroupCalls[0].NetworkGroupNames, Is.EquivalentTo(["AR-Db", "AR-Gone"]));
            Assert.That(client.Calls, Has.Count.EqualTo(1));
            Assert.That(lookup.ZoneNames(appRole, tasks), Is.EqualTo(new List<string> { "dmz" }));
            Assert.That(lookup.ZoneNames(unknownGroup, tasks), Is.Empty);
            Assert.That(lookup.ZoneNames(tasks[0].Elements[0], tasks), Is.EqualTo(new List<string> { "backend" }));
        });
    }

    [Test]
    public async Task ResolveMissingAsync_AsksForTheCatalogGroupsAgainAfterAFailure()
    {
        FakeMiddlewareClient client = new((_, _) => Success([]))
        {
            RespondToGroups = _ => new RestResponse<FlowGroupResolutionResult>(new RestRequest())
            {
                StatusCode = HttpStatusCode.Forbidden,
                ResponseStatus = ResponseStatus.Completed
            }
        };
        WfReqElement appRole = new() { Field = ElemFieldType.source.ToString(), Name = "AR-Web", GroupName = "AR-Web" };
        List<WfReqTask> tasks = [Task(appRole)];
        ApprovalTaskZoneLookup lookup = new();

        bool firstResult = await lookup.ResolveMissingAsync(client, tasks);
        bool secondResult = await lookup.ResolveMissingAsync(client, tasks);

        Assert.Multiple(() =>
        {
            Assert.That(firstResult || secondResult, Is.False);
            Assert.That(client.GroupCalls, Has.Count.EqualTo(2));
            Assert.That(lookup.ZoneNames(appRole, tasks), Is.Empty);
        });
    }

    [Test]
    public async Task ElementMembers_ExpandsResolvedCatalogGroupsAndKeepsWhatIsNotResolved()
    {
        FakeMiddlewareClient client = new((_, _) => Success([]))
        {
            RespondToGroups = _ => GroupSuccess([new FlowNetworkGroupResolution
            {
                Id = 3,
                Name = "AR-Db",
                Members = [new() { Id = 31, Name = "db-1", IpStart = "10.0.1.1", IpEnd = "10.0.1.1" }]
            }])
        };
        WfReqElement appRole = new() { Field = ElemFieldType.destination.ToString(), Name = "AR-Db", GroupName = "AR-Db" };
        WfReqElement unknownGroup = new() { Field = ElemFieldType.destination.ToString(), Name = "AR-Gone", GroupName = "AR-Gone" };
        WfReqElement notAsked = new() { Field = ElemFieldType.destination.ToString(), Name = "AR-Later", GroupName = "AR-Later" };
        List<WfReqTask> tasks = [Task(Element("10.0.0.5"), appRole, unknownGroup)];
        ApprovalTaskZoneLookup lookup = new();

        bool result = await lookup.ResolveCatalogGroupMembersAsync(client, tasks);
        List<WfReqElement> members = lookup.ElementMembers(appRole, tasks);

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.True);
            Assert.That(client.Calls, Is.Empty, "the zones are not resolved");
            Assert.That(members.Select(member => member.Name), Is.EqualTo(new List<string?> { "db-1" }));
            Assert.That(members[0].Field, Is.EqualTo(ElemFieldType.destination.ToString()));
            Assert.That(lookup.ElementMembers(unknownGroup, tasks), Is.EqualTo(new List<WfReqElement> { unknownGroup }),
                "not returned by the catalog: kept by its name");
            Assert.That(lookup.ElementMembers(notAsked, tasks), Is.EqualTo(new List<WfReqElement> { notAsked }), "not resolved yet");
            Assert.That(lookup.ElementMembers(tasks[0].Elements[0], tasks), Is.EqualTo(new List<WfReqElement> { tasks[0].Elements[0] }));
        });
    }

    [Test]
    public async Task ServiceMembers_ExpandsResolvedCatalogServiceGroupsAskedForOnlyOnce()
    {
        FakeMiddlewareClient client = new((_, _) => Success([]))
        {
            RespondToGroups = parameters => new RestResponse<FlowGroupResolutionResult>(new RestRequest())
            {
                StatusCode = HttpStatusCode.OK,
                ResponseStatus = ResponseStatus.Completed,
                IsSuccessStatusCode = true,
                Data = new FlowGroupResolutionResult
                {
                    ServiceGroups = parameters.ServiceGroupIds.Contains(5)
                        ? [new FlowServiceGroupResolution { Id = 5, Name = "Web", Members = [new() { Id = 51, Name = "https", PortStart = 443, PortEnd = 443, ProtoId = 6 }] }]
                        : []
                }
            }
        };
        WfReqElement serviceGroup = new() { Field = ElemFieldType.service.ToString(), Name = "Web", GroupName = "Web", FlowServiceGroupId = 5 };
        WfReqElement unknownGroup = new() { Field = ElemFieldType.service.ToString(), Name = "Gone", GroupName = "Gone" };
        WfReqElement concrete = new() { Field = ElemFieldType.service.ToString(), Name = "ssh", Port = 22, ProtoId = 6 };
        List<WfReqTask> tasks = [Task(concrete, serviceGroup, unknownGroup)];
        ApprovalTaskZoneLookup lookup = new();

        bool firstResult = await lookup.ResolveCatalogGroupMembersAsync(client, tasks);
        bool secondResult = await lookup.ResolveCatalogGroupMembersAsync(client, tasks);
        List<WfReqElement> members = lookup.ServiceMembers(serviceGroup, tasks);

        Assert.Multiple(() =>
        {
            Assert.That(firstResult && secondResult, Is.True);
            Assert.That(client.GroupCalls.Select(call => $"{string.Join(",", call.ServiceGroupIds)}|{string.Join(",", call.ServiceGroupNames)}"),
                Is.EqualTo(new List<string> { "5|", "|Gone" }), "each group once, the network groups not at all");
            Assert.That(members.Select(member => $"{member.Name} {member.Port}/{member.ProtoId} {member.FlowServiceObjectId}"),
                Is.EqualTo(new List<string> { "https 443/6 51" }));
            Assert.That(lookup.ServiceMembers(unknownGroup, tasks), Is.EqualTo(new List<WfReqElement> { unknownGroup }),
                "not returned by the catalog: kept by its name");
            Assert.That(lookup.ServiceMembers(concrete, tasks), Is.EqualTo(new List<WfReqElement> { concrete }));
        });
    }

    [Test]
    public async Task ResolveCatalogGroupMembersAsync_AsksForTheCatalogServiceGroupsAgainAfterAFailure()
    {
        FakeMiddlewareClient client = new((_, _) => Success([]))
        {
            RespondToGroups = _ => new RestResponse<FlowGroupResolutionResult>(new RestRequest())
            {
                StatusCode = HttpStatusCode.Forbidden,
                ResponseStatus = ResponseStatus.Completed
            }
        };
        WfReqElement serviceGroup = new() { Field = ElemFieldType.service.ToString(), Name = "Web", GroupName = "Web" };
        List<WfReqTask> tasks = [Task(serviceGroup)];
        ApprovalTaskZoneLookup lookup = new();

        bool firstResult = await lookup.ResolveCatalogGroupMembersAsync(client, tasks);
        bool secondResult = await lookup.ResolveCatalogGroupMembersAsync(client, tasks);

        Assert.Multiple(() =>
        {
            Assert.That(firstResult || secondResult, Is.False);
            Assert.That(client.GroupCalls, Has.Count.EqualTo(2));
            Assert.That(lookup.ServiceMembers(serviceGroup, tasks), Is.EqualTo(new List<WfReqElement> { serviceGroup }), "kept as it is");
        });
    }

    [Test]
    public async Task EditorService_InitializeAsync_WithoutDesignatedMatrix_ResolvesTheCatalogGroupsOnly()
    {
        FakeMiddlewareClient client = new((_, _) => Success([]));
        ApprovalTaskDetailsEditorService service = CreateEditorService(client, designatedMatrixId: 0, Roles.Requester);
        WfReqElement appRole = new() { Field = ElemFieldType.source.ToString(), Name = "AR-Web", GroupName = "AR-Web" };
        service.WfHandler.ActTicket = new WfTicket { Tasks = [Task(appRole)] };

        await service.InitializeAsync(new SimulatedApiConnection());

        Assert.Multiple(() =>
        {
            Assert.That(client.GroupCalls, Has.Count.EqualTo(1));
            Assert.That(client.Calls, Is.Empty);
        });
    }

    [Test]
    public async Task EditorService_InitializeAsync_ResolvesACatalogGroupUsedOnlyByAnImplementationTask()
    {
        FakeMiddlewareClient client = new((_, _) => Success([]))
        {
            RespondToGroups = parameters => new RestResponse<FlowGroupResolutionResult>(new RestRequest())
            {
                StatusCode = HttpStatusCode.OK,
                ResponseStatus = ResponseStatus.Completed,
                IsSuccessStatusCode = true,
                Data = new FlowGroupResolutionResult
                {
                    NetworkGroups = parameters.NetworkGroupNames.Contains("AR-Impl")
                        ? [new FlowNetworkGroupResolution { Id = 6, Name = "AR-Impl", Members = [new() { Id = 61, Name = "impl-1", IpStart = "10.0.2.1", IpEnd = "10.0.2.1" }] }]
                        : [],
                    ServiceGroups = parameters.ServiceGroupNames.Contains("Web-Impl")
                        ? [new FlowServiceGroupResolution { Id = 7, Name = "Web-Impl", Members = [new() { Id = 71, Name = "https", PortStart = 443, PortEnd = 443, ProtoId = 6 }] }]
                        : []
                }
            }
        };
        ApprovalTaskDetailsEditorService service = CreateEditorService(client, designatedMatrixId: 0, Roles.Planner);
        WfImplTask implementationTask = new()
        {
            TaskType = WfTaskType.access.ToString(),
            ImplElements =
            [
                new WfImplElement { Field = ElemFieldType.source.ToString(), Name = "AR-Impl", GroupName = "AR-Impl" },
                new WfImplElement { Field = ElemFieldType.service.ToString(), Name = "Web-Impl", GroupName = "Web-Impl" }
            ]
        };
        WfReqTask requestTask = Task(Element("10.0.0.5"));
        requestTask.ImplementationTasks = [implementationTask];
        service.WfHandler.ActTicket = new WfTicket { Tasks = [requestTask] };

        await service.InitializeAsync(new SimulatedApiConnection());

        PlanningImplTaskDisplayLogic displayLogic = new(service.WfHandler, service.WfHandler.userConfig, [], [], [],
            ApprovalTaskElementDisplayMode.Resolved, service.zoneLookup);
        Assert.Multiple(() =>
        {
            Assert.That(client.GroupCalls.SelectMany(call => call.NetworkGroupNames), Is.EqualTo(new List<string> { "AR-Impl" }));
            Assert.That(client.GroupCalls.SelectMany(call => call.ServiceGroupNames), Is.EqualTo(new List<string> { "Web-Impl" }));
            Assert.That(displayLogic.NetworkDisplayRows(implementationTask, ElemFieldType.source).Select(row => $"{row.Name}|{row.Content}"),
                Is.EqualTo(new List<string> { "impl-1|10.0.2.1" }));
            Assert.That(displayLogic.ServiceDisplayRows(implementationTask).Select(row => row.Name), Is.EqualTo(new List<string> { "https" }));
        });
    }

    [Test]
    public async Task EditorService_InitializeAsync_ResolvesTheZonesThroughTheMiddleware()
    {
        FakeMiddlewareClient client = new((_, _) => Success([new AddressZoneResponse { AddressIndex = 0, ZoneId = 10, ZoneName = "dmz" }]));
        ApprovalTaskDetailsEditorService service = CreateEditorService(client, designatedMatrixId: 12);

        await service.InitializeAsync(new SimulatedApiConnection());

        Assert.Multiple(() =>
        {
            Assert.That(client.Calls, Has.Count.EqualTo(1));
            Assert.That(service.zoneLookup.ZoneNames(kHost), Is.EqualTo(new List<string> { "dmz" }));
        });
    }

    [Test]
    public async Task EditorService_InitializeAsync_WithoutDesignatedMatrix_DoesNotAskTheMiddleware()
    {
        FakeMiddlewareClient client = new((_, _) => Success([]));
        ApprovalTaskDetailsEditorService service = CreateEditorService(client, designatedMatrixId: 0);

        await service.InitializeAsync(new SimulatedApiConnection());

        Assert.Multiple(() =>
        {
            Assert.That(client.Calls, Is.Empty);
            Assert.That(service.zoneLookup.Count, Is.Zero);
        });
    }

    [TestCase(Roles.Requester, false)]
    [TestCase(Roles.Modeller, false)]
    [TestCase(Roles.Approver, true)]
    [TestCase(Roles.Planner, true)]
    [TestCase(Roles.Implementer, true)]
    [TestCase(Roles.Reviewer, true)]
    [TestCase(Roles.Auditor, true)]
    [TestCase(Roles.Admin, true)]
    public async Task EditorService_InitializeAsync_AsksTheMiddlewareOnlyForRolesThatMayResolveZones(string role, bool expectedCall)
    {
        FakeMiddlewareClient client = new((_, _) => Success([new AddressZoneResponse { AddressIndex = 0, ZoneId = 10, ZoneName = "dmz" }]));
        ApprovalTaskDetailsEditorService service = CreateEditorService(client, designatedMatrixId: 12, role);
        await service.InitializeAsync(new SimulatedApiConnection());
        Assert.Multiple(() =>
        {
            Assert.That(client.Calls, Has.Count.EqualTo(expectedCall ? 1 : 0));
            Assert.That(service.zoneLookup.ZoneNames(kHost), expectedCall ? Is.EqualTo(new List<string> { "dmz" }) : Is.Empty);
        });
    }

    [Test]
    public async Task EditorService_InitializeAsync_AsksTheMiddlewareForARequesterWhoAlsoApproves()
    {
        FakeMiddlewareClient client = new((_, _) => Success([]));
        ApprovalTaskDetailsEditorService service = CreateEditorService(client, designatedMatrixId: 12, Roles.Requester, Roles.Approver);
        await service.InitializeAsync(new SimulatedApiConnection());
        Assert.That(client.Calls, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task ApprovalTaskDetailsView_ShownAgain_ResolvesOnlyTheRangesAddedWhileItWasHidden()
    {
        FakeMiddlewareClient client = new((_, _) => Success([]));
        WfHandler handler = CreateEditorHandler(client);
        await using BunitContext context = CreateViewContext(handler);
        IRenderedComponent<ApprovalTaskDetailsView> rendered = context.Render<ApprovalTaskDetailsView>(parameters => parameters
            .Add(parameter => parameter.Display, true)
            .Add(parameter => parameter.WfHandler, handler));

        rendered.Render(parameters => parameters.Add(parameter => parameter.Display, false));
        handler.ActTicket.Tasks[0].Elements.Add(Element("10.0.0.6"));
        rendered.Render(parameters => parameters.Add(parameter => parameter.Display, true));

        Assert.That(client.Calls.Select(call => string.Join(", ", call.Select(address => address.IpRange[0]))),
            Is.EqualTo(new List<string> { "10.0.0.5", "10.0.0.6" }));
    }

    [Test]
    public async Task PlanningDetailsView_ShownAgain_ResolvesOnlyTheRangesAddedWhileItWasHidden()
    {
        FakeMiddlewareClient client = new((_, _) => Success([]));
        WfHandler handler = CreateEditorHandler(client);
        await using BunitContext context = CreateViewContext(handler);
        IRenderedComponent<PlanningDetailsView> rendered = context.Render<PlanningDetailsView>(parameters => parameters
            .Add(parameter => parameter.Display, true)
            .Add(parameter => parameter.WfHandler, handler));

        rendered.Render(parameters => parameters.Add(parameter => parameter.Display, false));
        handler.ActTicket.Tasks[0].Elements.Add(Element("10.0.0.6"));
        rendered.Render(parameters => parameters.Add(parameter => parameter.Display, true));

        Assert.That(client.Calls.Select(call => string.Join(", ", call.Select(address => address.IpRange[0]))),
            Is.EqualTo(new List<string> { "10.0.0.5", "10.0.0.6" }));
    }

    [Test]
    public async Task ApprovalTaskDetailsView_StaysShown_DoesNotRepeatAFailedResolutionOnEveryRender()
    {
        FakeMiddlewareClient client = new((_, request) => Failure(request));
        WfHandler handler = CreateEditorHandler(client);
        await using BunitContext context = CreateViewContext(handler);
        IRenderedComponent<ApprovalTaskDetailsView> rendered = context.Render<ApprovalTaskDetailsView>(parameters => parameters
            .Add(parameter => parameter.Display, true)
            .Add(parameter => parameter.WfHandler, handler));

        rendered.Render(parameters => parameters.Add(parameter => parameter.Display, true));
        rendered.Render(parameters => parameters.Add(parameter => parameter.Display, true));
        int callsWhileShown = client.Calls.Count;
        rendered.Render(parameters => parameters.Add(parameter => parameter.Display, false));
        rendered.Render(parameters => parameters.Add(parameter => parameter.Display, true));

        Assert.Multiple(() =>
        {
            Assert.That(callsWhileShown, Is.EqualTo(1));
            Assert.That(client.Calls, Has.Count.EqualTo(2));
        });
    }

    [Test]
    public async Task PlanningDetailsView_StaysShown_DoesNotRepeatAFailedResolutionOnEveryRender()
    {
        FakeMiddlewareClient client = new((_, request) => Failure(request));
        WfHandler handler = CreateEditorHandler(client);
        await using BunitContext context = CreateViewContext(handler);
        IRenderedComponent<PlanningDetailsView> rendered = context.Render<PlanningDetailsView>(parameters => parameters
            .Add(parameter => parameter.Display, true)
            .Add(parameter => parameter.WfHandler, handler));

        rendered.Render(parameters => parameters.Add(parameter => parameter.Display, true));
        rendered.Render(parameters => parameters.Add(parameter => parameter.Display, true));
        int callsWhileShown = client.Calls.Count;
        rendered.Render(parameters => parameters.Add(parameter => parameter.Display, false));
        rendered.Render(parameters => parameters.Add(parameter => parameter.Display, true));

        Assert.Multiple(() =>
        {
            Assert.That(callsWhileShown, Is.EqualTo(1));
            Assert.That(client.Calls, Has.Count.EqualTo(2));
        });
    }

    [Test]
    public async Task EditorService_ResolveMissingZonesOnDisplayAsync_AsksAgainOnlyWhenShownAgainOrForAnotherTicket()
    {
        FakeMiddlewareClient client = new((_, request) => Failure(request));
        ApprovalTaskDetailsEditorService service = CreateEditorService(client, designatedMatrixId: 12);
        await service.InitializeAsync(new SimulatedApiConnection());

        await service.ResolveMissingZonesOnDisplayAsync(true);
        int callsAfterFirstDisplay = client.Calls.Count;
        await service.ResolveMissingZonesOnDisplayAsync(false);
        await service.ResolveMissingZonesOnDisplayAsync(false);
        int callsWhileHidden = client.Calls.Count;
        await service.ResolveMissingZonesOnDisplayAsync(true);
        int callsAfterShownAgain = client.Calls.Count;
        service.WfHandler.ActTicket = new WfTicket { Id = 2, Tasks = [Task(Element("10.0.0.7"))] };
        await service.ResolveMissingZonesOnDisplayAsync(true);
        await service.ResolveMissingZonesOnDisplayAsync(true);

        Assert.Multiple(() =>
        {
            Assert.That(callsAfterFirstDisplay, Is.EqualTo(1));
            Assert.That(callsWhileHidden, Is.EqualTo(1));
            Assert.That(callsAfterShownAgain, Is.EqualTo(2));
            Assert.That(client.Calls, Has.Count.EqualTo(3));
            Assert.That(client.Calls[2].Select(address => address.IpRange[0]), Is.EqualTo(new List<string> { "10.0.0.7" }));
        });
    }

    [Test]
    public async Task EditorService_InitializeAsync_KeepsTheTicketUsableWhenTheMiddlewareThrows()
    {
        FakeMiddlewareClient client = new((_, _) => throw new HttpRequestException("unreachable"));
        ApprovalTaskDetailsEditorService service = CreateEditorService(client, designatedMatrixId: 12);

        await Assert.DoesNotThrowAsync(async () => await service.InitializeAsync(new SimulatedApiConnection()));
        Assert.That(service.zoneLookup.Count, Is.Zero);
    }

    [Test]
    public async Task ApprovalTaskDetailsView_ShowsANestedGroupTheCatalogOmitsByNameAndANestedEmptyGroupWithoutMembers()
    {
        FakeMiddlewareClient client = new((_, _) => Success([]))
        {
            RespondToGroups = _ => GroupSuccess([new FlowNetworkGroupResolution { Id = 4, Name = "AR-Empty", Members = [] }])
        };
        WfHandler handler = CreateEditorHandler(client);
        string source = ElemFieldType.source.ToString();
        WfReqTask groupTask = new()
        {
            Id = 20,
            TaskType = WfTaskType.group_create.ToString(),
            Elements =
            [
                new WfReqElement { Field = source, GroupName = "AR-Web", Name = "web-1", IpString = "10.0.0.5", IpEnd = "10.0.0.5" },
                new WfReqElement { Field = source, GroupName = "AR-Web", Name = "AR-Gone", FlowNetworkGroupId = 3 },
                new WfReqElement { Field = source, GroupName = "AR-Web", Name = "AR-Empty", FlowNetworkGroupId = 4 }
            ]
        };
        groupTask.SetAddInfo(AdditionalInfoKeys.GrpName, "AR-Web");
        WfReqTask accessTask = new()
        {
            Id = 21,
            TaskType = WfTaskType.access.ToString(),
            Elements =
            [
                new WfReqElement { TaskId = 21, Field = source, Name = "AR-Web", GroupName = "AR-Web" },
                new WfReqElement { TaskId = 21, Field = ElemFieldType.destination.ToString(), IpString = "10.0.1.1", IpEnd = "10.0.1.1" }
            ]
        };
        handler.ActTicket = new WfTicket { Id = 1, Tasks = [groupTask, accessTask] };
        await using BunitContext context = CreateViewContext(handler);

        IRenderedComponent<ApprovalTaskDetailsView> rendered = context.Render<ApprovalTaskDetailsView>(parameters => parameters
            .Add(parameter => parameter.Display, true)
            .Add(parameter => parameter.WfHandler, handler));

        List<string> Rows(int table) => [.. rendered.FindAll("table.approval-task-network-table")[table].QuerySelectorAll("tbody tr")
            .Select(row => string.Join("|", row.QuerySelectorAll("td").Take(2).Select(cell => cell.TextContent.Trim())))];
        Assert.Multiple(() =>
        {
            Assert.That(client.GroupCalls.Select(call => string.Join(",", call.NetworkGroupIds)), Is.EqualTo(new List<string> { "3,4" }));
            Assert.That(Rows(0), Is.EqualTo(new List<string> { "web-1|10.0.0.5", "AR-Gone|-" }),
                "the host, the nested group the catalog does not return by its name, and nothing for the empty group");
        });
    }

    private static WfHandler CreateEditorHandler(MiddlewareClient client)
    {
        SimulatedUserConfig userConfig = new() { DesignatedZoneMatrixId = 12 };
        userConfig.User.Roles = [Roles.Approver];
        return new WfHandler((_, _, _, _) => { }, userConfig, new ClaimsPrincipal(), new SimulatedApiConnection(), client, WorkflowPhases.approval)
        {
            ActTicket = new WfTicket { Id = 1, Tasks = [Task(Element("10.0.0.5"))] }
        };
    }

    private static BunitContext CreateViewContext(WfHandler handler)
    {
        BunitContext context = new();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddSingleton(handler.userConfig);
        context.Services.AddSingleton<DomEventService>();
        context.Services.AddSingleton<ApiConnection>(new UiRequestWorkflowTest.RequestWorkflowApiConn());
        return context;
    }

    private static ApprovalTaskDetailsEditorService CreateEditorService(MiddlewareClient client, int designatedMatrixId, params string[] roles)
    {
        SimulatedUserConfig userConfig = new() { DesignatedZoneMatrixId = designatedMatrixId };
        userConfig.User.Roles = roles.Length > 0 ? [.. roles] : [Roles.Approver];
        WfHandler handler = new((_, _, _, _) => { }, userConfig, new ClaimsPrincipal(), new SimulatedApiConnection(), client, WorkflowPhases.approval)
        {
            ActTicket = new WfTicket { Tasks = [Task(Element("10.0.0.5"))] }
        };
        ApprovalTaskDetailsEditorService service = new();
        service.Configure(handler, userConfig, () => System.Threading.Tasks.Task.CompletedTask);
        return service;
    }

    private static WfReqTask Task(params WfReqElement[] elements)
    {
        return new WfReqTask { TaskType = WfTaskType.access.ToString(), Elements = [.. elements] };
    }

    private static WfReqElement Element(string ip, string? ipEnd = null)
    {
        return new WfReqElement { Field = ElemFieldType.source.ToString(), IpString = ip, IpEnd = ipEnd };
    }

    private static RestResponse<List<AddressZoneResponse>> Failure(RestRequest request)
    {
        return new RestResponse<List<AddressZoneResponse>>(request)
        {
            StatusCode = HttpStatusCode.InternalServerError,
            ResponseStatus = ResponseStatus.Completed
        };
    }

    private static RestResponse<List<AddressZoneResponse>> Success(List<AddressZoneResponse> assignments)
    {
        return new RestResponse<List<AddressZoneResponse>>(new RestRequest())
        {
            StatusCode = HttpStatusCode.OK,
            ResponseStatus = ResponseStatus.Completed,
            IsSuccessStatusCode = true,
            Data = assignments
        };
    }

    private static RestResponse<FlowGroupResolutionResult> GroupSuccess(List<FlowNetworkGroupResolution> groups)
    {
        return new RestResponse<FlowGroupResolutionResult>(new RestRequest())
        {
            StatusCode = HttpStatusCode.OK,
            ResponseStatus = ResponseStatus.Completed,
            IsSuccessStatusCode = true,
            Data = new FlowGroupResolutionResult { NetworkGroups = groups }
        };
    }

    private sealed class FakeMiddlewareClient(
        Func<List<ResolveAddressZonesAddress>, RestRequest, RestResponse<List<AddressZoneResponse>>> respond)
        : MiddlewareClient("http://localhost/")
    {
        public List<List<ResolveAddressZonesAddress>> Calls { get; } = [];

        public List<FlowGroupResolutionParameters> GroupCalls { get; } = [];

        public Func<FlowGroupResolutionParameters, RestResponse<FlowGroupResolutionResult>> RespondToGroups { get; init; } =
            _ => GroupSuccess([]);

        public override Task<RestResponse<FlowGroupResolutionResult>> ResolveFlowGroupMembers(FlowGroupResolutionParameters parameters)
        {
            GroupCalls.Add(parameters);
            return System.Threading.Tasks.Task.FromResult(RespondToGroups(parameters));
        }

        public override Task<RestResponse<List<AddressZoneResponse>>> ResolveAddressZones(List<ResolveAddressZonesAddress> addresses)
        {
            Calls.Add([.. addresses]);
            return System.Threading.Tasks.Task.FromResult(respond(addresses, new RestRequest()));
        }
    }
}
