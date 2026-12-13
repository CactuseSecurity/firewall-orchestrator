using FWO.Config.Api;
using FWO.Api.Client;
using FWO.Data.Flow;
using FWO.Data.Middleware;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using FWO.Middleware.Server.Controllers;
using FWO.Middleware.Server.Requests;
using FWO.Middleware.Server.Responses;
using FWO.Middleware.Server.Services;
using NUnit.Framework;

namespace FWO.Test;

[TestFixture]
internal class FlowControllerValidationTest
{
    [TestCaseSource(nameof(RequestCases))]
    public void FlowControllerValidation_AllowsEmptyRootObject(RequestCase requestCase)
    {
        object request = requestCase.Deserialize("{}");

        Assert.Multiple(() =>
        {
            Assert.That(RequestRootValidator.TryValidate((IRequestWithRootAdditionalData)request, requestCase.RootSchema, out var rootError), Is.True);
            Assert.That(rootError, Is.Null);
            Assert.That(VisibleInRequestFilterValidator.TryValidate((IVisibleInRequestFilterRequest)request, requestCase.FilterSchema, out var filterError), Is.True);
            Assert.That(filterError, Is.Null);
        });
    }

    [TestCaseSource(nameof(RequestCases))]
    public void FlowControllerValidation_AllowsEmptyFilterObject(RequestCase requestCase)
    {
        object request = requestCase.Deserialize("""{"filter":{}}""");

        Assert.Multiple(() =>
        {
            Assert.That(RequestRootValidator.TryValidate((IRequestWithRootAdditionalData)request, requestCase.RootSchema, out var rootError), Is.True);
            Assert.That(rootError, Is.Null);
            Assert.That(VisibleInRequestFilterValidator.TryValidate((IVisibleInRequestFilterRequest)request, requestCase.FilterSchema, out var filterError), Is.True);
            Assert.That(filterError, Is.Null);
        });
    }

    [TestCaseSource(nameof(RequestCases))]
    public void FlowControllerValidation_AllowsVisibleInRequestTrueAndFalse(RequestCase requestCase)
    {
        object trueRequest = requestCase.Deserialize("""{"filter":{"visibleInRequest":true}}""");
        object falseRequest = requestCase.Deserialize("""{"filter":{"visibleInRequest":false}}""");

        Assert.Multiple(() =>
        {
            Assert.That(RequestRootValidator.TryValidate((IRequestWithRootAdditionalData)trueRequest, requestCase.RootSchema, out var trueRootError), Is.True);
            Assert.That(trueRootError, Is.Null);
            Assert.That(VisibleInRequestFilterValidator.TryValidate((IVisibleInRequestFilterRequest)trueRequest, requestCase.FilterSchema, out var trueFilterError), Is.True);
            Assert.That(trueFilterError, Is.Null);

            Assert.That(RequestRootValidator.TryValidate((IRequestWithRootAdditionalData)falseRequest, requestCase.RootSchema, out var falseRootError), Is.True);
            Assert.That(falseRootError, Is.Null);
            Assert.That(VisibleInRequestFilterValidator.TryValidate((IVisibleInRequestFilterRequest)falseRequest, requestCase.FilterSchema, out var falseFilterError), Is.True);
            Assert.That(falseFilterError, Is.Null);
        });
    }

    [TestCaseSource(nameof(RequestCases))]
    public void FlowControllerValidation_RejectsUnknownRootKeys(RequestCase requestCase)
    {
        object request = requestCase.Deserialize("""{"filter":{"visibleInRequest":true},"typo":1}""");

        bool valid = RequestRootValidator.TryValidate((IRequestWithRootAdditionalData)request, requestCase.RootSchema, out var error);

        Assert.Multiple(() =>
        {
            Assert.That(valid, Is.False);
            Assert.That(error, Is.TypeOf<BadRequestObjectResult>());
            Assert.That(((BadRequestObjectResult)error!).Value?.ToString(), Does.Contain(requestCase.EndpointName));
            Assert.That(((BadRequestObjectResult)error!).Value?.ToString(), Does.Contain("'filter'"));
        });
    }

    [TestCaseSource(nameof(RequestCases))]
    public void FlowControllerValidation_RejectsUnknownFilterKeys(RequestCase requestCase)
    {
        object request = requestCase.Deserialize("""{"filter":{"visibleInRequest":true,"typo":1}}""");

        bool valid = VisibleInRequestFilterValidator.TryValidate((IVisibleInRequestFilterRequest)request, requestCase.FilterSchema, out var error);

        Assert.Multiple(() =>
        {
            Assert.That(valid, Is.False);
            Assert.That(error, Is.TypeOf<BadRequestObjectResult>());
            Assert.That(((BadRequestObjectResult)error!).Value?.ToString(), Does.Contain(requestCase.EndpointName));
            Assert.That(((BadRequestObjectResult)error!).Value?.ToString(), Does.Contain("'visibleInRequest'"));
        });
    }

    [TestCaseSource(nameof(GroupRequestCases))]
    public void FlowCatalogGroupFilterValidation_AllowsExistingRequestShapes(GroupRequestCase requestCase)
    {
        object emptyRoot = requestCase.Deserialize("{}");
        object emptyFilter = requestCase.Deserialize("""{"filter":{}}""");
        object visible = requestCase.Deserialize("""{"filter":{"visibleInRequest":true}}""");
        object hidden = requestCase.Deserialize("""{"filter":{"visibleInRequest":false}}""");

        Assert.Multiple(() =>
        {
            AssertGroupRequestValid(emptyRoot, requestCase);
            AssertGroupRequestValid(emptyFilter, requestCase);
            AssertGroupRequestValid(visible, requestCase);
            AssertGroupRequestValid(hidden, requestCase);
        });
    }

    [Test]
    public void FlowCatalogGroupFilterValidation_AllowsSupportedValues()
    {
        GetAddressGroupsRequest enabled = JsonSerializer.Deserialize<GetAddressGroupsRequest>(
            """{"filter":{"visibleInRequest":true,"includeTechnicalDetails":true}}""")!;
        GetServiceGroupsRequest disabled = JsonSerializer.Deserialize<GetServiceGroupsRequest>(
            """{"filter":{"includeTechnicalDetails":false}}""")!;
        GetServiceGroupsRequest unspecified = JsonSerializer.Deserialize<GetServiceGroupsRequest>(
            """{"filter":{"includeTechnicalDetails":null}}""")!;
        RequestFilterValidationSchema schema = RequestFilterValidationSchema.ForFlowCatalogGroups("GetAddressGroups");

        Assert.Multiple(() =>
        {
            Assert.That(enabled.Filter!.IncludeTechnicalDetails, Is.True);
            Assert.That(disabled.Filter!.IncludeTechnicalDetails, Is.False);
            Assert.That(unspecified.Filter!.IncludeTechnicalDetails, Is.Null);
            Assert.That(FlowCatalogGroupFilterValidator.TryValidate(enabled, schema, out ActionResult? enabledError), Is.True);
            Assert.That(enabledError, Is.Null);
            Assert.That(FlowCatalogGroupFilterValidator.TryValidate(disabled, schema, out ActionResult? disabledError), Is.True);
            Assert.That(disabledError, Is.Null);
            Assert.That(FlowCatalogGroupFilterValidator.TryValidate(unspecified, schema, out ActionResult? unspecifiedError), Is.True);
            Assert.That(unspecifiedError, Is.Null);
        });
    }

    [TestCaseSource(nameof(GroupRequestCases))]
    public void FlowCatalogGroupFilterValidation_RejectsUnknownKeys(GroupRequestCase requestCase)
    {
        object request = requestCase.Deserialize(
            """{"filter":{"visibleInRequest":true,"includeTechnicalDetails":true,"typo":1}}""");

        bool valid = FlowCatalogGroupFilterValidator.TryValidate(
            (IFlowCatalogGroupFilterRequest)request, requestCase.FilterSchema, out ActionResult? error);

        Assert.Multiple(() =>
        {
            Assert.That(valid, Is.False);
            Assert.That(error, Is.TypeOf<BadRequestObjectResult>());
            Assert.That(((BadRequestObjectResult)error!).Value?.ToString(), Does.Contain(requestCase.EndpointName));
            Assert.That(((BadRequestObjectResult)error!).Value?.ToString(), Does.Contain("'visibleInRequest'"));
            Assert.That(((BadRequestObjectResult)error!).Value?.ToString(), Does.Contain("'includeTechnicalDetails'"));
            Assert.That(((BadRequestObjectResult)error!).Value?.ToString(),
                Does.Contain("Valid filter keys may be used independently or together."));
        });
    }

    [TestCaseSource(nameof(GroupRequestCases))]
    public void FlowCatalogGroupFilterValidation_RejectsUnknownRootKeys(GroupRequestCase requestCase)
    {
        object request = requestCase.Deserialize("""{"filter":{"visibleInRequest":true},"typo":1}""");

        bool valid = RequestRootValidator.TryValidate(
            (IRequestWithRootAdditionalData)request, requestCase.RootSchema, out ActionResult? error);

        Assert.Multiple(() =>
        {
            Assert.That(valid, Is.False);
            Assert.That(error, Is.TypeOf<BadRequestObjectResult>());
            Assert.That(((BadRequestObjectResult)error!).Value?.ToString(), Does.Contain(requestCase.EndpointName));
            Assert.That(((BadRequestObjectResult)error!).Value?.ToString(), Does.Contain("'filter'"));
        });
    }

    [TestCase(typeof(GetAddressObjectsRequest), "{\"filter\":{\"includeTechnicalDetails\":true}}")]
    [TestCase(typeof(GetTimeObjectsRequest), "{\"filter\":{\"includeTechnicalDetails\":true}}")]
    [TestCase(
        typeof(GetServiceObjectIdRequest),
        "{\"filter\":{\"includeTechnicalDetails\":true},\"portStart\":null,\"portEnd\":null,\"protocol\":\"ICMP\"}")]
    public void VisibleInRequestFilterValidation_RejectsGroupOnlyKey(Type requestType, string json)
    {
        object request = JsonSerializer.Deserialize(json, requestType)!;

        bool valid = VisibleInRequestFilterValidator.TryValidate(
            (IVisibleInRequestFilterRequest)request,
            RequestFilterValidationSchema.ForVisibleInRequest(requestType.Name),
            out ActionResult? error);

        Assert.Multiple(() =>
        {
            Assert.That(valid, Is.False);
            Assert.That(error, Is.TypeOf<BadRequestObjectResult>());
            Assert.That(((BadRequestObjectResult)error!).Value?.ToString(), Does.Contain("'visibleInRequest'"));
        });
    }

    [TestCaseSource(nameof(LookupRequestCases))]
    public void FlowControllerValidation_AllowsLookupRequestShapes(LookupRequestCase requestCase)
    {
        object request = requestCase.Deserialize(requestCase.ValidJson);

        Assert.Multiple(() =>
        {
            Assert.That(RequestRootValidator.TryValidate((IRequestWithRootAdditionalData)request, requestCase.RootSchema, out var rootError), Is.True);
            Assert.That(rootError, Is.Null);
            Assert.That(VisibleInRequestFilterValidator.TryValidate((IVisibleInRequestFilterRequest)request, requestCase.FilterSchema, out var filterError), Is.True);
            Assert.That(filterError, Is.Null);
        });
    }

    [TestCaseSource(nameof(LookupRequestCases))]
    public void FlowControllerValidation_RejectsUnknownLookupRootKeys(LookupRequestCase requestCase)
    {
        object request = requestCase.Deserialize(requestCase.InvalidRootJson);

        bool valid = RequestRootValidator.TryValidate((IRequestWithRootAdditionalData)request, requestCase.RootSchema, out var error);

        Assert.Multiple(() =>
        {
            Assert.That(valid, Is.False);
            Assert.That(error, Is.TypeOf<BadRequestObjectResult>());
            Assert.That(((BadRequestObjectResult)error!).Value?.ToString(), Does.Contain(requestCase.EndpointName));
            Assert.That(((BadRequestObjectResult)error!).Value?.ToString(), Does.Contain(requestCase.ExpectedRootKey));
        });
    }

    [Test]
    public async Task FlowControllerValidation_GetServiceObjectId_RejectsMissingProtocol()
    {
        using FlowCatalogService service = new(new ValidationApiConnection(), new GlobalConfig());
        FlowCatalogController controller = new(service, new SimulatedGlobalConfig());

        ActionResult<ServiceObjectIdResponse> result = await controller.GetServiceObjectId(new GetServiceObjectIdRequest
        {
            PortStart = 443,
            PortEnd = 443,
            Protocol = string.Empty
        });

        Assert.That(result.Result, Is.TypeOf<BadRequestObjectResult>());
        Assert.That(((BadRequestObjectResult)result.Result!).Value?.ToString(), Does.Contain("'protocol'"));
    }

    [TestCase("ipStart")]
    [TestCase("ipEnd")]
    public async Task GetAddressObjectId_RejectsRemovedLegacyAddressFields(string legacyField)
    {
        GetAddressObjectIdRequest request = JsonSerializer.Deserialize<GetAddressObjectIdRequest>(
            $$"""{"{{legacyField}}":"10.0.0.1"}""")!;
        using FlowCatalogService service = new(new ValidationApiConnection(), new GlobalConfig());
        FlowCatalogController controller = new(service, new SimulatedGlobalConfig());

        ActionResult<AddressObjectIdResponse> result = await controller.GetAddressObjectId(request);

        Assert.Multiple(() =>
        {
            Assert.That(result.Result, Is.TypeOf<BadRequestObjectResult>());
            Assert.That(((BadRequestObjectResult)result.Result!).Value?.ToString(), Does.Contain("ipHost"));
        });
    }

    [Test]
    public async Task FlowController_ResolveGroupMembers_AllowsEmptyRequest()
    {
        using FlowCatalogService service = new(new ValidationApiConnection(), new GlobalConfig());
        FlowCatalogController controller = new(service, new SimulatedGlobalConfig());

        ActionResult<FlowGroupResolutionResult> result = await controller.ResolveGroupMembers(null);

        Assert.That(result.Result, Is.TypeOf<OkObjectResult>());
        FlowGroupResolutionResult response = (FlowGroupResolutionResult)((OkObjectResult)result.Result!).Value!;
        Assert.That(response.NetworkGroups, Is.Empty);
        Assert.That(response.ServiceGroups, Is.Empty);
    }

    [Test]
    public async Task FlowController_ResolveGroupMembers_AllowsKnownSelectors()
    {
        using FlowCatalogService service = new(new ValidationApiConnection(), new GlobalConfig());
        FlowCatalogController controller = new(service, new SimulatedGlobalConfig());

        ActionResult<FlowGroupResolutionResult> result = await controller.ResolveGroupMembers(new ResolveFlowGroupsRequest
        {
            NetworkGroupIds = [10],
            NetworkGroupNames = ["network-group"],
            ServiceGroupIds = [20],
            ServiceGroupNames = ["service-group"]
        });

        Assert.That(result.Result, Is.TypeOf<OkObjectResult>());
    }

    [Test]
    public async Task FlowController_ResolveGroupMembers_RejectsBlankGroupNames()
    {
        using FlowCatalogService service = new(new ValidationApiConnection(), new GlobalConfig());
        FlowCatalogController controller = new(service, new SimulatedGlobalConfig());

        ActionResult<FlowGroupResolutionResult> result = await controller.ResolveGroupMembers(new ResolveFlowGroupsRequest
        {
            NetworkGroupNames = [" "]
        });

        Assert.That(result.Result, Is.TypeOf<BadRequestObjectResult>());
        Assert.That(((BadRequestObjectResult)result.Result!).Value?.ToString(), Does.Contain("must not be empty"));
    }

    [Test]
    public async Task FlowController_ResolveGroupMembers_RejectsOverlongGroupNames()
    {
        using FlowCatalogService service = new(new ValidationApiConnection(), new GlobalConfig());
        FlowCatalogController controller = new(service, new SimulatedGlobalConfig());

        ActionResult<FlowGroupResolutionResult> result = await controller.ResolveGroupMembers(new ResolveFlowGroupsRequest
        {
            ServiceGroupNames = [new string('g', FlowGroupResolutionParameters.MaxNameLength + 1)]
        });

        Assert.That(result.Result, Is.TypeOf<BadRequestObjectResult>());
        Assert.That(((BadRequestObjectResult)result.Result!).Value?.ToString(), Does.Contain("must not be longer"));
    }

    [Test]
    public async Task FlowController_ResolveGroupMembers_RejectsUnknownFields()
    {
        using FlowCatalogService service = new(new ValidationApiConnection(), new GlobalConfig());
        FlowCatalogController controller = new(service, new SimulatedGlobalConfig());
        ResolveFlowGroupsRequest request = new()
        {
            AdditionalData = new Dictionary<string, JsonElement>
            {
                ["unexpected"] = JsonDocument.Parse("1").RootElement
            }
        };

        ActionResult<FlowGroupResolutionResult> result = await controller.ResolveGroupMembers(request);

        Assert.That(result.Result, Is.TypeOf<BadRequestObjectResult>());
    }

    [Test]
    public async Task FlowController_ResolveGroupMembers_RejectsTooManySelectors()
    {
        using FlowCatalogService service = new(new ValidationApiConnection(), new GlobalConfig());
        FlowCatalogController controller = new(service, new SimulatedGlobalConfig());
        ResolveFlowGroupsRequest request = new()
        {
            NetworkGroupIds = Enumerable.Range(1, 101).Select(id => (long)id).ToList()
        };

        ActionResult<FlowGroupResolutionResult> result = await controller.ResolveGroupMembers(request);

        Assert.That(result.Result, Is.TypeOf<BadRequestObjectResult>());
    }

    [Test]
    public async Task FlowControllerValidation_GetServiceObjectId_RejectsInvalidPortRange()
    {
        using FlowCatalogService service = new(new ValidationApiConnection(), new GlobalConfig());
        FlowCatalogController controller = new(service, new SimulatedGlobalConfig());

        ActionResult<ServiceObjectIdResponse> result = await controller.GetServiceObjectId(new GetServiceObjectIdRequest
        {
            PortStart = 1024,
            PortEnd = 443,
            Protocol = "tcp"
        });

        Assert.That(result.Result, Is.TypeOf<BadRequestObjectResult>());
        Assert.That(((BadRequestObjectResult)result.Result!).Value?.ToString(), Does.Contain("'portStart' <= 'portEnd'"));
    }

    [Test]
    public async Task FlowControllerValidation_GetAddressObjectId_RejectsMissingAddressRepresentation()
    {
        using FlowCatalogService service = new(new ValidationApiConnection(), new GlobalConfig());
        FlowCatalogController controller = new(service, new SimulatedGlobalConfig());

        ActionResult<AddressObjectIdResponse> result = await controller.GetAddressObjectId(new GetAddressObjectIdRequest());

        Assert.That(result.Result, Is.TypeOf<BadRequestObjectResult>());
        Assert.That(((BadRequestObjectResult)result.Result!).Value?.ToString(), Does.Contain("exactly one"));
    }

    [Test]
    public async Task FlowControllerValidation_GetAddressObjectId_RejectsInvalidIpRange()
    {
        using FlowCatalogService service = new(new ValidationApiConnection(), new GlobalConfig());
        FlowCatalogController controller = new(service, new SimulatedGlobalConfig());

        ActionResult<AddressObjectIdResponse> result = await controller.GetAddressObjectId(new GetAddressObjectIdRequest
        {
            IpRange = ["banana", "10.0.0.2"]
        });

        Assert.That(result.Result, Is.TypeOf<BadRequestObjectResult>());
        Assert.That(((BadRequestObjectResult)result.Result!).Value?.ToString(), Does.Contain("invalid 'ipRange[0]'"));
    }

    [Test]
    public async Task FlowControllerValidation_GetAddressObjectId_RejectsBroaderMaskedIpRange()
    {
        using FlowCatalogService service = new(new ValidationApiConnection(), new GlobalConfig());
        FlowCatalogController controller = new(service, new SimulatedGlobalConfig());

        ActionResult<AddressObjectIdResponse> result = await controller.GetAddressObjectId(new GetAddressObjectIdRequest
        {
            IpRange = ["10.0.0.1/24", "10.0.0.2"]
        });

        Assert.That(result.Result, Is.TypeOf<BadRequestObjectResult>());
        Assert.That(((BadRequestObjectResult)result.Result!).Value?.ToString(), Does.Contain("invalid 'ipRange[0]'"));
    }

    [Test]
    public async Task FlowControllerValidation_GetAddressObjectId_RejectsNetworkTogetherWithRangeBound()
    {
        using FlowCatalogService service = new(new ValidationApiConnection(), new GlobalConfig());
        FlowCatalogController controller = new(service, new SimulatedGlobalConfig());

        ActionResult<AddressObjectIdResponse> result = await controller.GetAddressObjectId(new GetAddressObjectIdRequest
        {
            IpNetwork = "10.0.0.0/24",
            IpHost = "10.0.0.1"
        });

        Assert.That(result.Result, Is.TypeOf<BadRequestObjectResult>());
        Assert.That(((BadRequestObjectResult)result.Result!).Value?.ToString(), Does.Contain("exactly one"));
    }

    [TestCase("not-an-ip")]
    public async Task FlowControllerValidation_GetAddressObjectId_RejectsInvalidNetwork(string ipNetwork)
    {
        using FlowCatalogService service = new(new ValidationApiConnection(), new GlobalConfig());
        FlowCatalogController controller = new(service, new SimulatedGlobalConfig());

        ActionResult<AddressObjectIdResponse> result = await controller.GetAddressObjectId(new GetAddressObjectIdRequest
        {
            IpNetwork = ipNetwork
        });

        Assert.That(result.Result, Is.TypeOf<BadRequestObjectResult>());
    }

    [TestCase("host", "192.0.2.10", "", "192.0.2.10", "192.0.2.10")]
    [TestCase("network", "192.0.2.10/24", "", "192.0.2.0", "192.0.2.255")]
    [TestCase("network", "2001:db8::/126", "", "2001:db8::", "2001:db8::3")]
    [TestCase("range", "192.0.2.10", "192.0.2.20", "192.0.2.10", "192.0.2.20")]
    public async Task GetAddressObjectId_QueriesNormalizedBoundsAndReturnsIdentifier(
        string representation, string firstValue, string secondValue, string expectedStart, string expectedEnd)
    {
        AddressObjectLookupApiConnection api = new();
        using FlowCatalogService service = new(api, new GlobalConfig());
        FlowCatalogController controller = new(service, new SimulatedGlobalConfig());
        GetAddressObjectIdRequest request = representation switch
        {
            "host" => new() { IpHost = firstValue },
            "network" => new() { IpNetwork = firstValue },
            _ => new() { IpRange = [firstValue, secondValue] }
        };

        for (int pass = 0; pass < 2; pass++)
        {
            ActionResult<AddressObjectIdResponse> result = await controller.GetAddressObjectId(request);
            Assert.That(result.Result, Is.TypeOf<OkObjectResult>());
            AddressObjectIdResponse response = (AddressObjectIdResponse)((OkObjectResult)result.Result!).Value!;
            JsonElement where = api.Variables.GetProperty("where");
            Assert.Multiple(() =>
            {
                Assert.That(where.GetProperty("ip_start").GetProperty("_eq").GetString(), Is.EqualTo(expectedStart));
                Assert.That(where.GetProperty("ip_end").GetProperty("_eq").GetString(), Is.EqualTo(expectedEnd));
                Assert.That(response.Id, Is.EqualTo(42));
                Assert.That(response.Name, Is.EqualTo("address-object"));
                Assert.That(request.NormalizedIpStart, Is.EqualTo(expectedStart));
                Assert.That(request.NormalizedIpEnd, Is.EqualTo(expectedEnd));
            });
        }
    }

    [Test]
    public async Task FlowControllerValidation_GetTimeObjectId_RejectsInvalidTimeRange()
    {
        using FlowCatalogService service = new(new ValidationApiConnection(), new GlobalConfig());
        FlowCatalogController controller = new(service, new SimulatedGlobalConfig());

        ActionResult<TimeObjectIdResponse> result = await controller.GetTimeObjectId(new GetTimeObjectIdRequest
        {
            StartTime = new DateTimeOffset(2026, 6, 1, 17, 30, 0, TimeSpan.Zero),
            EndTime = new DateTimeOffset(2026, 6, 1, 8, 0, 0, TimeSpan.Zero)
        });

        Assert.That(result.Result, Is.TypeOf<BadRequestObjectResult>());
        Assert.That(((BadRequestObjectResult)result.Result!).Value?.ToString(), Does.Contain("'startTime' must be <= 'endTime'"));
    }

    [Test]
    [TestCase(false)]
    [TestCase(true)]
    public async Task FlowControllerValidation_GetTimeObjectId_RejectsMissingBounds(bool includeFilter)
    {
        using FlowCatalogService service = new(new ValidationApiConnection(), new GlobalConfig());
        FlowCatalogController controller = new(service, new SimulatedGlobalConfig());

        GetTimeObjectIdRequest request = new();
        if (includeFilter)
        {
            request.Filter = new VisibleInRequestFilter
            {
                VisibleInRequest = true
            };
        }

        ActionResult<TimeObjectIdResponse> result = await controller.GetTimeObjectId(request);

        Assert.That(result.Result, Is.TypeOf<BadRequestObjectResult>());
        Assert.That(((BadRequestObjectResult)result.Result!).Value?.ToString(), Does.Contain("At least one of 'startTime' or 'endTime' is required."));
    }

    [Test]
    public async Task FlowControllerValidation_GetTimeObjectId_AllowsMissingEndTime()
    {
        using FlowCatalogService service = new(new TimeObjectLookupApiConnection
        {
            TimeObjects =
            [
                new FlowTimeObject
                {
                    Id = 31,
                    Name = "BusinessHours"
                }
            ]
        }, new GlobalConfig());
        FlowCatalogController controller = new(service, new SimulatedGlobalConfig());

        ActionResult<TimeObjectIdResponse> result = await controller.GetTimeObjectId(new GetTimeObjectIdRequest
        {
            StartTime = new DateTimeOffset(2026, 6, 1, 8, 0, 0, TimeSpan.Zero),
            Filter = new VisibleInRequestFilter
            {
                VisibleInRequest = true
            }
        });

        Assert.That(result.Result, Is.TypeOf<OkObjectResult>());
        TimeObjectIdResponse response = (TimeObjectIdResponse)((OkObjectResult)result.Result!).Value!;
        Assert.That(response.Id, Is.EqualTo(31));
        Assert.That(response.Name, Is.EqualTo("BusinessHours"));
    }

    [Test]
    public async Task FlowControllerValidation_GetTimeObjectId_AllowsMissingStartTime()
    {
        using FlowCatalogService service = new(new TimeObjectLookupApiConnection
        {
            TimeObjects =
            [
                new FlowTimeObject
                {
                    Id = 32,
                    Name = "DeadlineOnly"
                }
            ]
        }, new GlobalConfig());
        FlowCatalogController controller = new(service, new SimulatedGlobalConfig());

        ActionResult<TimeObjectIdResponse> result = await controller.GetTimeObjectId(new GetTimeObjectIdRequest
        {
            EndTime = new DateTimeOffset(2026, 6, 1, 17, 30, 0, TimeSpan.Zero),
            Filter = new VisibleInRequestFilter
            {
                VisibleInRequest = false
            }
        });

        Assert.That(result.Result, Is.TypeOf<OkObjectResult>());
        TimeObjectIdResponse response = (TimeObjectIdResponse)((OkObjectResult)result.Result!).Value!;
        Assert.That(response.Id, Is.EqualTo(32));
        Assert.That(response.Name, Is.EqualTo("DeadlineOnly"));
    }

    [Test]
    public async Task FlowControllerValidation_GetTimeObjectId_ReturnsMatchingResponse()
    {
        using FlowCatalogService service = new(new TimeObjectLookupApiConnection
        {
            TimeObjects =
            [
                new FlowTimeObject
                {
                    Id = 31,
                    Name = "BusinessHours"
                }
            ]
        }, new GlobalConfig());
        FlowCatalogController controller = new(service, new SimulatedGlobalConfig());

        ActionResult<TimeObjectIdResponse> result = await controller.GetTimeObjectId(new GetTimeObjectIdRequest
        {
            StartTime = new DateTimeOffset(2026, 6, 1, 8, 0, 0, TimeSpan.Zero),
            EndTime = new DateTimeOffset(2026, 6, 1, 17, 30, 0, TimeSpan.Zero),
            Filter = new VisibleInRequestFilter
            {
                VisibleInRequest = true
            }
        });

        Assert.That(result.Result, Is.TypeOf<OkObjectResult>());
        TimeObjectIdResponse response = (TimeObjectIdResponse)((OkObjectResult)result.Result!).Value!;
        Assert.That(response.Id, Is.EqualTo(31));
        Assert.That(response.Name, Is.EqualTo("BusinessHours"));
    }

    [Test]
    public void FlowControllerValidation_RejectsUnknownLookupFilterKeys()
    {
        object request = JsonSerializer.Deserialize<GetTimeObjectIdRequest>(
            """{"filter":{"visibleInRequest":true,"typo":1},"startTime":"2026-06-01T08:00:00Z","endTime":"2026-06-01T17:30:00Z"}""")!;

        bool valid = VisibleInRequestFilterValidator.TryValidate(
            (IVisibleInRequestFilterRequest)request,
            RequestFilterValidationSchema.ForVisibleInRequest("GetTimeObjectId"),
            out var error);

        Assert.Multiple(() =>
        {
            Assert.That(valid, Is.False);
            Assert.That(error, Is.TypeOf<BadRequestObjectResult>());
            Assert.That(((BadRequestObjectResult)error!).Value?.ToString(), Does.Contain("GetTimeObjectId"));
            Assert.That(((BadRequestObjectResult)error!).Value?.ToString(), Does.Contain("'visibleInRequest'"));
        });
    }

    [Test]
    public void FlowControllerValidation_GetAddressGroups_AcceptsOptionContainer()
    {
        GetAddressGroupsRequest request = JsonSerializer.Deserialize<GetAddressGroupsRequest>(
            """{"filter":{"visibleInRequest":true},"option":{"separateZoneGroups":true}}""")!;
        RequestRootValidationSchema rootSchema = new(
            "GetAddressGroups",
            [
                new RequestKeyDefinition("filter", "Optional filter container for request-visible settings."),
                new RequestKeyDefinition("option", "Optional option container controlling the response shape.")
            ]);

        Assert.Multiple(() =>
        {
            Assert.That(RequestRootValidator.TryValidate(request, rootSchema, out var rootError), Is.True);
            Assert.That(rootError, Is.Null);
            Assert.That(AddressGroupsOptionValidator.TryValidate(request.Option, out var optionError), Is.True);
            Assert.That(optionError, Is.Null);
            Assert.That(request.Option!.SeparateZoneGroups, Is.True);
        });
    }

    [Test]
    public void FlowControllerValidation_GetAddressGroups_RejectsUnknownOptionKeys()
    {
        GetAddressGroupsRequest request = JsonSerializer.Deserialize<GetAddressGroupsRequest>(
            """{"option":{"separateZoneGroups":true,"typo":1}}""")!;

        bool valid = AddressGroupsOptionValidator.TryValidate(request.Option, out var error);

        Assert.Multiple(() =>
        {
            Assert.That(valid, Is.False);
            Assert.That(error, Is.TypeOf<BadRequestObjectResult>());
            Assert.That(((BadRequestObjectResult)error!).Value?.ToString(), Does.Contain("'option'"));
            Assert.That(((BadRequestObjectResult)error!).Value?.ToString(), Does.Contain("separateZoneGroups"));
        });
    }

    [Test]
    public void FlowControllerValidation_GetAddressGroups_AcceptsMissingOptionContainer()
    {
        GetAddressGroupsRequest request = JsonSerializer.Deserialize<GetAddressGroupsRequest>("{}")!;

        Assert.Multiple(() =>
        {
            Assert.That(AddressGroupsOptionValidator.TryValidate(request.Option, out var error), Is.True);
            Assert.That(error, Is.Null);
            Assert.That(AddressGroupsOptionValidator.AllowedKeys, Has.Count.EqualTo(1));
        });
    }

    private static IEnumerable<TestCaseData> RequestCases()
    {
        yield return new TestCaseData(new RequestCase(
            "GetAddressObjects",
            json => JsonSerializer.Deserialize<GetAddressObjectsRequest>(json)!,
            RequestRootValidationSchema.ForVisibleInRequest("GetAddressObjects"),
            RequestFilterValidationSchema.ForVisibleInRequest("GetAddressObjects")));

        yield return new TestCaseData(new RequestCase(
            "GetServiceObjects",
            json => JsonSerializer.Deserialize<GetServiceObjectsRequest>(json)!,
            RequestRootValidationSchema.ForVisibleInRequest("GetServiceObjects"),
            RequestFilterValidationSchema.ForVisibleInRequest("GetServiceObjects")));

        yield return new TestCaseData(new RequestCase(
            "GetTimeObjects",
            json => JsonSerializer.Deserialize<GetTimeObjectsRequest>(json)!,
            RequestRootValidationSchema.ForVisibleInRequest("GetTimeObjects"),
            RequestFilterValidationSchema.ForVisibleInRequest("GetTimeObjects")));
    }

    private static IEnumerable<TestCaseData> GroupRequestCases()
    {
        yield return new TestCaseData(new GroupRequestCase(
            "GetAddressGroups",
            json => JsonSerializer.Deserialize<GetAddressGroupsRequest>(json)!,
            RequestRootValidationSchema.ForVisibleInRequest("GetAddressGroups"),
            RequestFilterValidationSchema.ForFlowCatalogGroups("GetAddressGroups")));

        yield return new TestCaseData(new GroupRequestCase(
            "GetServiceGroups",
            json => JsonSerializer.Deserialize<GetServiceGroupsRequest>(json)!,
            RequestRootValidationSchema.ForVisibleInRequest("GetServiceGroups"),
            RequestFilterValidationSchema.ForFlowCatalogGroups("GetServiceGroups")));
    }

    private static void AssertGroupRequestValid(object request, GroupRequestCase requestCase)
    {
        Assert.That(RequestRootValidator.TryValidate(
            (IRequestWithRootAdditionalData)request, requestCase.RootSchema, out ActionResult? rootError), Is.True);
        Assert.That(rootError, Is.Null);
        Assert.That(FlowCatalogGroupFilterValidator.TryValidate(
            (IFlowCatalogGroupFilterRequest)request, requestCase.FilterSchema, out ActionResult? filterError), Is.True);
        Assert.That(filterError, Is.Null);
    }

    private static IEnumerable<TestCaseData> LookupRequestCases()
    {
        yield return new TestCaseData(new LookupRequestCase(
            "GetServiceObjectId",
            json => JsonSerializer.Deserialize<GetServiceObjectIdRequest>(json)!,
            new RequestRootValidationSchema(
                "GetServiceObjectId",
                [
                    new RequestKeyDefinition("filter", "Optional filter container for request-visible settings."),
                    new RequestKeyDefinition("portStart", "Start port for the service object lookup."),
                    new RequestKeyDefinition("portEnd", "End port for the service object lookup."),
                    new RequestKeyDefinition("protocol", "Protocol name or protocol id for the service object lookup.")
                ]),
            RequestFilterValidationSchema.ForVisibleInRequest("GetServiceObjectId"),
            """{"filter":{"visibleInRequest":true},"portStart":443,"portEnd":443,"protocol":"TCP"}""",
            """{"filter":{"visibleInRequest":true},"portStart":443,"portEnd":443,"protocol":"TCP","typo":1}""",
            "portStart"));

        yield return new TestCaseData(new LookupRequestCase(
            "GetAddressObjectId",
            json => JsonSerializer.Deserialize<GetAddressObjectIdRequest>(json)!,
            new RequestRootValidationSchema(
                "GetAddressObjectId",
                [
                    new RequestKeyDefinition("filter", "Optional filter container for request-visible settings."),
                    new RequestKeyDefinition("ipHost", "One maskless IPv4 or IPv6 address."),
                    new RequestKeyDefinition("ipNetwork", "One canonical IPv4 or IPv6 CIDR network."),
                    new RequestKeyDefinition("ipRange", "Two maskless addresses defining an inclusive range.")
                ]),
            RequestFilterValidationSchema.ForVisibleInRequest("GetAddressObjectId"),
            """{"filter":{"visibleInRequest":false},"ipRange":["10.0.0.1","10.0.0.2"]}""",
            """{"filter":{"visibleInRequest":false},"ipRange":["10.0.0.1","10.0.0.2"],"typo":1}""",
            "ipRange"));

        yield return new TestCaseData(new LookupRequestCase(
            "GetTimeObjectId",
            json => JsonSerializer.Deserialize<GetTimeObjectIdRequest>(json)!,
            new RequestRootValidationSchema(
                "GetTimeObjectId",
                [
                    new RequestKeyDefinition("filter", "Optional filter container for request-visible settings."),
                    new RequestKeyDefinition("startTime", "Start time for the time object lookup."),
                    new RequestKeyDefinition("endTime", "End time for the time object lookup.")
                ]),
            RequestFilterValidationSchema.ForVisibleInRequest("GetTimeObjectId"),
            """{"filter":{"visibleInRequest":true},"startTime":"2026-06-01T08:00:00Z","endTime":"2026-06-01T17:30:00Z"}""",
            """{"filter":{"visibleInRequest":true},"startTime":"2026-06-01T08:00:00Z","endTime":"2026-06-01T17:30:00Z","typo":1}""",
            "startTime"));
    }

    internal sealed record RequestCase(
        string EndpointName,
        Func<string, object> Deserialize,
        RequestRootValidationSchema RootSchema,
        RequestFilterValidationSchema FilterSchema);

    internal sealed record GroupRequestCase(
        string EndpointName,
        Func<string, object> Deserialize,
        RequestRootValidationSchema RootSchema,
        RequestFilterValidationSchema FilterSchema);

    internal sealed record LookupRequestCase(
        string EndpointName,
        Func<string, object> Deserialize,
        RequestRootValidationSchema RootSchema,
        RequestFilterValidationSchema FilterSchema,
        string ValidJson,
        string InvalidRootJson,
        string ExpectedRootKey);

    private sealed class ValidationApiConnection : SimulatedApiConnection
    {
        public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
        {
            if (typeof(QueryResponseType) == typeof(List<FlowNwGroup>))
            {
                return Task.FromResult((QueryResponseType)(object)new List<FlowNwGroup>());
            }
            if (typeof(QueryResponseType) == typeof(List<FlowSvcGroup>))
            {
                return Task.FromResult((QueryResponseType)(object)new List<FlowSvcGroup>());
            }

            throw new InvalidOperationException("Validation should return before the API is queried.");
        }

        public override GraphQlApiSubscription<SubscriptionResponseType> GetSubscription<SubscriptionResponseType>(Action<Exception> exceptionHandler, GraphQlApiSubscription<SubscriptionResponseType>.SubscriptionUpdate subscriptionUpdateHandler, string subscription, object? variables = null, string? operationName = null)
        {
            throw new NotImplementedException();
        }

        public override void SetAuthHeader(string jwt)
        {
        }

        public override void SetRole(string role)
        {
        }

        public override void SetBestRole(System.Security.Claims.ClaimsPrincipal user, List<string> targetRoleList)
        {
        }

        public override void SwitchBack()
        {
        }

        protected override void DisposeResources(bool disposing)
        {
        }

        public override void DisposeSubscriptions<T>()
        {
        }

        public override Task ReconnectSubscriptionsAsync(string jwt, CancellationToken ct)
        {
            return Task.CompletedTask;
        }
    }

    private sealed class AddressObjectLookupApiConnection : SimulatedApiConnection
    {
        public JsonElement Variables { get; private set; }

        public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
        {
            Variables = JsonSerializer.SerializeToElement(variables);
            if (typeof(QueryResponseType) == typeof(List<FlowNwObject>))
            {
                return Task.FromResult((QueryResponseType)(object)new List<FlowNwObject>
                {
                    new() { Id = 42, Name = "address-object" }
                });
            }

            throw new NotImplementedException($"Unsupported response type {typeof(QueryResponseType).Name}");
        }
    }

    private sealed class TimeObjectLookupApiConnection : SimulatedApiConnection
    {
        public List<FlowTimeObject> TimeObjects { get; set; } = [];

        public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
        {
            if (typeof(QueryResponseType) == typeof(List<FlowTimeObject>))
            {
                return Task.FromResult((QueryResponseType)(object)TimeObjects);
            }

            throw new NotImplementedException($"Unsupported response type {typeof(QueryResponseType).Name}");
        }

        public override GraphQlApiSubscription<SubscriptionResponseType> GetSubscription<SubscriptionResponseType>(Action<Exception> exceptionHandler, GraphQlApiSubscription<SubscriptionResponseType>.SubscriptionUpdate subscriptionUpdateHandler, string subscription, object? variables = null, string? operationName = null)
        {
            throw new NotImplementedException();
        }

        public override void SetAuthHeader(string jwt)
        {
        }

        public override void SetRole(string role)
        {
        }

        public override void SetBestRole(System.Security.Claims.ClaimsPrincipal user, List<string> targetRoleList)
        {
        }

        public override void SwitchBack()
        {
        }

        protected override void DisposeResources(bool disposing)
        {
        }

        public override void DisposeSubscriptions<T>()
        {
        }

        public override Task ReconnectSubscriptionsAsync(string jwt, CancellationToken ct)
        {
            return Task.CompletedTask;
        }
    }
}
