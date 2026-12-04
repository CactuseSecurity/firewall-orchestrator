using FWO.Data;
using FWO.Data.Middleware;
using FWO.Data.Workflow;
using FWO.Middleware.Client;
using FWO.Services.Workflow;
using FWO.Ui.Services;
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

    [Test]
    public void EditorService_InitializeAsync_KeepsTheTicketUsableWhenTheMiddlewareThrows()
    {
        FakeMiddlewareClient client = new((_, _) => throw new HttpRequestException("unreachable"));
        ApprovalTaskDetailsEditorService service = CreateEditorService(client, designatedMatrixId: 12);

        Assert.DoesNotThrowAsync(async () => await service.InitializeAsync(new SimulatedApiConnection()));
        Assert.That(service.zoneLookup.Count, Is.Zero);
    }

    private static ApprovalTaskDetailsEditorService CreateEditorService(MiddlewareClient client, int designatedMatrixId)
    {
        SimulatedUserConfig userConfig = new() { DesignatedZoneMatrixId = designatedMatrixId };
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
