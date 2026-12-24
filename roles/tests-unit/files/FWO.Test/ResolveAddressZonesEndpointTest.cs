using FWO.Basics;
using FWO.Compliance.RulePositioning;
using FWO.Data;
using FWO.Data.Middleware;
using FWO.Middleware.Server;
using FWO.Middleware.Server.Controllers;
using FWO.Middleware.Server.Requests;
using FWO.Middleware.Server.Responses;
using FWO.Middleware.Server.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using NetTools;
using NUnit.Framework;
using System.Reflection;
using DesignatedZoneMatrixReadResult = FWO.Data.RulePositioning.PositioningResult<
    FWO.Compliance.RulePositioning.DesignatedZoneMatrixReadValue,
    FWO.Compliance.RulePositioning.DesignatedZoneMatrixReadFailureCategory>;

namespace FWO.Test;

/// <summary>
/// Tests the endpoint resolving address blocks to the zones of the designated zone matrix, controller and service.
/// </summary>
[TestFixture]
internal class ResolveAddressZonesEndpointTest
{
    private const string kHasMoreHeader = "X-Has-More";

    [Test]
    public void Endpoint_IsOpenToAdminAuditorAndTheWorkflowRolesExceptTheRequesterAndRateLimited()
    {
        MethodInfo endpoint = typeof(ComplianceZoneController).GetMethod(nameof(ComplianceZoneController.ResolveAddressZones))!;
        List<string> roles = [.. endpoint.GetCustomAttribute<AuthorizeAttribute>()!.Roles!
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)];

        Assert.Multiple(() =>
        {
            Assert.That(roles, Is.EquivalentTo(
            [
                Roles.Admin, Roles.Auditor, Roles.Approver, Roles.Planner, Roles.Implementer, Roles.Reviewer
            ]));
            Assert.That(roles, Has.No.Member(Roles.Requester));
            Assert.That(endpoint.GetCustomAttribute<HttpPostAttribute>()!.Template, Is.EqualTo("designatedZoneMatrix/resolveAddressZones"));
            Assert.That(endpoint.GetCustomAttribute<AggregatedValidationErrorsAttribute>(), Is.Not.Null);
            Assert.That(endpoint.GetCustomAttribute<EnableRateLimitingAttribute>()!.PolicyName, Is.EqualTo(ApiRateLimiting.kExpensivePolicy));
            Assert.That(endpoint.GetCustomAttribute<RequestSizeLimitAttribute>(), Is.Not.Null);
        });
    }

    [Test]
    public async Task ResolveAddressZones_ReturnsZoneNamesPerAddressWithoutRanges()
    {
        ComplianceZoneController controller = CreateController(CreateZones(), new SimulatedGlobalConfig { DesignatedZoneMatrixId = 12 });
        ResolveAddressZonesRequest request = Request(Host("10.0.0.5"), Network("10.0.0.0/23"), Range("192.168.0.1", "192.168.0.2"));

        ActionResult<List<AddressZoneResponse>> result = await controller.ResolveAddressZones(request);

        List<AddressZoneResponse> assignments = Assignments(result);
        Assert.Multiple(() =>
        {
            Assert.That(assignments.Select(Describe), Is.EqualTo(new List<string> { "0:20:Backend", "1:20:Backend", "1:10:dmz" }));
            Assert.That(controller.HttpContext.Response.Headers[kHasMoreHeader].ToString(), Is.EqualTo("false"));
        });
    }

    [Test]
    public async Task ResolveAddressZones_PagesTheAssignments()
    {
        ComplianceZoneController firstController = CreateController(CreateZones(), new SimulatedGlobalConfig { DesignatedZoneMatrixId = 12 });
        ComplianceZoneController lastController = CreateController(CreateZones(), new SimulatedGlobalConfig { DesignatedZoneMatrixId = 12 });
        ResolveAddressZonesRequest firstRequest = Request(Network("10.0.0.0/23"));
        firstRequest.Options = new() { Limit = 1 };
        ResolveAddressZonesRequest lastRequest = Request(Network("10.0.0.0/23"));
        lastRequest.Options = new() { Limit = 1, Offset = 1 };

        List<AddressZoneResponse> firstPage = Assignments(await firstController.ResolveAddressZones(firstRequest));
        List<AddressZoneResponse> lastPage = Assignments(await lastController.ResolveAddressZones(lastRequest));

        Assert.Multiple(() =>
        {
            Assert.That(firstPage.Select(Describe), Is.EqualTo(new List<string> { "0:20:Backend" }));
            Assert.That(firstController.HttpContext.Response.Headers[kHasMoreHeader].ToString(), Is.EqualTo("true"));
            Assert.That(lastPage.Select(Describe), Is.EqualTo(new List<string> { "0:10:dmz" }));
            Assert.That(lastController.HttpContext.Response.Headers[kHasMoreHeader].ToString(), Is.EqualTo("false"));
        });
    }

    [Test]
    public async Task ResolveAddressZones_AppliesEveryFilterKey()
    {
        ResolveAddressZonesRequest request = Request(Network("10.0.0.0/23"), Host("10.0.1.7"));
        request.Options = new() { Filter = new() { AddressIndex = 1, ZoneId = 10, ZoneName = "DMZ" } };
        ComplianceZoneController controller = CreateController(CreateZones(), new SimulatedGlobalConfig { DesignatedZoneMatrixId = 12 });

        List<AddressZoneResponse> assignments = Assignments(await controller.ResolveAddressZones(request));

        Assert.That(assignments.Select(Describe), Is.EqualTo(new List<string> { "1:10:dmz" }));
    }

    [Test]
    public async Task ResolveAddressZones_RejectsAnInvalidRequestBeforeResolving()
    {
        CountingZoneMatrixReader reader = new(Success(CreateZones()));
        ComplianceZoneController controller = CreateController(reader, new SimulatedGlobalConfig { DesignatedZoneMatrixId = 12 });
        ResolveAddressZonesRequest request = Request(Host("not-an-ip"));
        request.Options = new() { Limit = 0 };

        ActionResult<List<AddressZoneResponse>> result = await controller.ResolveAddressZones(request);

        RequestValidationErrorResponse errors = (RequestValidationErrorResponse)((BadRequestObjectResult)result.Result!).Value!;
        Assert.Multiple(() =>
        {
            Assert.That(errors.Errors.Select(error => error.Path), Is.EquivalentTo(
            [
                "addresses[0]", ResolveAddressZonesValidationSchema.kLimitPath
            ]));
            Assert.That(reader.ReadCount, Is.Zero);
        });
    }

    [Test]
    public async Task ResolveAddressZones_ReturnsServerErrorWhenTheMatrixCannotBeRead()
    {
        ComplianceZoneController controller = CreateController(
            new CountingZoneMatrixReader(DesignatedZoneMatrixReadResult.Failure(DesignatedZoneMatrixReadFailureCategory.QueryFailed)),
            new SimulatedGlobalConfig { DesignatedZoneMatrixId = 12 });

        ActionResult<List<AddressZoneResponse>> result = await controller.ResolveAddressZones(Request(Host("10.0.0.5")));

        Assert.That(((StatusCodeResult)result.Result!).StatusCode, Is.EqualTo(StatusCodes.Status500InternalServerError));
    }

    /// <summary>
    /// The designated zone matrix is read on every call: a matrix designated while the middleware runs is used by the
    /// next call without a restart.
    /// </summary>
    [Test]
    public async Task ResolveAddressZonesAsync_ReadsTheMatrixDesignatedNow()
    {
        CountingZoneMatrixReader reader = new(Success(CreateZones()));
        StoredConfigApiConnection apiConnection = new(new SimulatedGlobalConfig { DesignatedZoneMatrixId = 12 });
        DesignatedZoneMatrixService service = CreateService(reader, apiConnection);

        await service.ResolveAddressZonesAsync(Request(Host("10.0.0.5")));
        apiConnection.StoredSettings = new SimulatedGlobalConfig { DesignatedZoneMatrixId = 13 };
        await service.ResolveAddressZonesAsync(Request(Host("10.0.0.5")));

        Assert.That(reader.ReadMatrixIds, Is.EqualTo(new List<int> { 12, 13 }));
    }

    [Test]
    public async Task ResolveAddressZonesAsync_WithoutDesignatedMatrix_ReturnsNoAssignments()
    {
        CountingZoneMatrixReader reader = new(DesignatedZoneMatrixReadResult.Failure(DesignatedZoneMatrixReadFailureCategory.ConfigurationInvalid));
        DesignatedZoneMatrixService service = CreateService(reader, new SimulatedGlobalConfig());

        List<AddressZoneResponse> assignments = await service.ResolveAddressZonesAsync(Request(Host("10.0.0.5")));

        Assert.That(assignments, Is.Empty);
    }

    [Test]
    public async Task ResolveAddressZonesAsync_DoesNotReturnTheSyntheticInternetFallbackZone()
    {
        DesignatedZoneMatrixService service = CreateService(new CountingZoneMatrixReader(Success(CreateZones())),
            new SimulatedGlobalConfig { DesignatedZoneMatrixId = 12, AutoCalculateInternetZone = false });

        List<AddressZoneResponse> assignments = await service.ResolveAddressZonesAsync(Request(Host("203.0.113.10"), Host("10.0.0.5")));

        Assert.That(assignments.Select(Describe), Is.EqualTo(new List<string> { "1:20:Backend" }));
    }

    [Test]
    public async Task ResolveAddressZonesAsync_ReturnsTheAutoCalculatedInternetZone()
    {
        List<NetworkZone> zones = CreateZones();
        zones.Add(new NetworkZone
        {
            Id = 30,
            Name = "Internet",
            IsAutoCalculatedInternetZone = true,
            IPRanges = [IPAddressRange.Parse("203.0.113.0/24")]
        });
        DesignatedZoneMatrixService service = CreateService(new CountingZoneMatrixReader(Success(zones)),
            new SimulatedGlobalConfig { DesignatedZoneMatrixId = 12, AutoCalculateInternetZone = true });

        List<AddressZoneResponse> assignments = await service.ResolveAddressZonesAsync(Request(Host("203.0.113.10")));

        Assert.That(assignments.Select(Describe), Is.EqualTo(new List<string> { "0:30:Internet" }));
    }

    private static ComplianceZoneController CreateController(List<NetworkZone> zones, SimulatedGlobalConfig globalConfig)
    {
        return CreateController(new CountingZoneMatrixReader(Success(zones)), globalConfig);
    }

    private static ComplianceZoneController CreateController(IDesignatedZoneMatrixReader reader, SimulatedGlobalConfig storedSettings)
    {
        return new ComplianceZoneController(CreateService(reader, storedSettings), storedSettings)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
    }

    /// <summary>
    /// Creates the service as the middleware does, with the config loaded at its start, which here holds only defaults,
    /// while the database holds <paramref name="storedSettings"/>.
    /// </summary>
    private static DesignatedZoneMatrixService CreateService(IDesignatedZoneMatrixReader reader, SimulatedGlobalConfig storedSettings)
    {
        return CreateService(reader, new StoredConfigApiConnection(storedSettings));
    }

    private static DesignatedZoneMatrixService CreateService(IDesignatedZoneMatrixReader reader, StoredConfigApiConnection apiConnection)
    {
        return new DesignatedZoneMatrixService(reader, new SimulatedGlobalConfig(), apiConnection);
    }

    private static List<NetworkZone> CreateZones()
    {
        return
        [
            new NetworkZone { Id = 10, Name = "dmz", IPRanges = [IPAddressRange.Parse("10.0.1.0/24")] },
            new NetworkZone { Id = 20, Name = "Backend", IPRanges = [IPAddressRange.Parse("10.0.0.0/24")] }
        ];
    }

    private static DesignatedZoneMatrixReadResult Success(List<NetworkZone> zones)
    {
        return DesignatedZoneMatrixReadResult.Success(new DesignatedZoneMatrixReadValue(zones));
    }

    private static ResolveAddressZonesRequest Request(params AddressInputRequest[] addresses)
    {
        return new ResolveAddressZonesRequest { Addresses = [.. addresses] };
    }

    private static AddressInputRequest Host(string ip) => new() { IpHost = ip };

    private static AddressInputRequest Network(string cidr) => new() { IpNetwork = cidr };

    private static AddressInputRequest Range(string first, string last) => new() { IpRange = [first, last] };

    private static List<AddressZoneResponse> Assignments(ActionResult<List<AddressZoneResponse>> result)
    {
        return (List<AddressZoneResponse>)((OkObjectResult)result.Result!).Value!;
    }

    private static string Describe(AddressZoneResponse assignment) => $"{assignment.AddressIndex}:{assignment.ZoneId}:{assignment.ZoneName}";

    private sealed class CountingZoneMatrixReader(DesignatedZoneMatrixReadResult result) : IDesignatedZoneMatrixReader
    {
        public int ReadCount { get; private set; }
        public List<int> ReadMatrixIds { get; } = [];

        public Task<DesignatedZoneMatrixReadResult> ReadAsync(int criterionId, CancellationToken cancellationToken)
        {
            ReadCount++;
            ReadMatrixIds.Add(criterionId);
            return Task.FromResult(result);
        }
    }
}
