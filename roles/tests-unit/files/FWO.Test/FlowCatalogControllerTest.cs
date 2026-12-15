using FWO.Basics;
using FWO.Config.Api;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Data;
using FWO.Data.Flow;
using FWO.Middleware.Server.Controllers;
using FWO.Middleware.Server.OpenApi;
using FWO.Middleware.Server.Requests;
using FWO.Middleware.Server.Responses;
using FWO.Middleware.Server.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NUnit.Framework;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FWO.Test
{
    [TestFixture]
    internal class FlowCatalogControllerTest
    {
        private const int kMaxLimit = GlobalConst.kDefaultMaxRestResponseObjectLimit;
        private static readonly List<long> kAmbiguousCandidateIds = [61, 62];
        private static readonly List<string> kDetailedAddressIpRange = ["10.0.0.1", "10.0.0.2"];
        private static readonly List<string> kCompactMemberPropertyNames = ["id", "name"];

        [Test]
        public async Task FlowCatalogController_ReturnsMappedResultsForCatalogAndLookupEndpoints()
        {
            RecordingApiConnection apiConnection = new();
            using FlowCatalogService service = new(apiConnection, new GlobalConfig());
            FlowCatalogController controller = new(service, new SimulatedGlobalConfig());

            ActionResult<List<AddressObjectResponse>> addressObjectsResult = await controller.GetAddressObjects(new GetAddressObjectsRequest
            {
                Filter = new VisibleInRequestFilter { VisibleInRequest = true }
            });
            ActionResult addressGroupsResult = await controller.GetAddressGroups(new GetAddressGroupsRequest());
            ActionResult<List<ServiceObjectResponse>> serviceObjectsResult = await controller.GetServiceObjects(new GetServiceObjectsRequest());
            ActionResult<List<ServiceGroupResponse>> serviceGroupsResult = await controller.GetServiceGroups(new GetServiceGroupsRequest());
            ActionResult<List<TimeObjectResponse>> timeObjectsResult = await controller.GetTimeObjects(new GetTimeObjectsRequest());
            ActionResult<ServiceObjectIdResponse> serviceObjectIdResult = await controller.GetServiceObjectId(new GetServiceObjectIdRequest
            {
                PortStart = 80,
                PortEnd = 80,
                Protocol = "TCP",
                Filter = new VisibleInRequestFilter { VisibleInRequest = false }
            });
            ActionResult<ServiceObjectIdResponse> numericServiceObjectIdResult = await controller.GetServiceObjectId(new GetServiceObjectIdRequest
            {
                PortStart = 53,
                PortEnd = 53,
                Protocol = "6"
            });
            ActionResult<AddressObjectIdResponse> addressObjectIdResult = await controller.GetAddressObjectId(new GetAddressObjectIdRequest
            {
                IpRange = ["10.0.0.1", "10.0.0.2"]
            });
            GetAddressObjectIdRequest ipv6AddressObjectIdRequest = new()
            {
                IpRange = ["2001:db8::", "2001:db8::3"]
            };
            ActionResult<AddressObjectIdResponse> ipv6AddressObjectIdResult = await controller.GetAddressObjectId(ipv6AddressObjectIdRequest);
            GetAddressObjectIdRequest networkAddressObjectIdRequest = new()
            {
                IpNetwork = "192.0.2.0/24"
            };
            ActionResult<AddressObjectIdResponse> networkAddressObjectIdResult = await controller.GetAddressObjectId(networkAddressObjectIdRequest);
            GetAddressObjectIdRequest bareAddressObjectIdRequest = new()
            {
                IpHost = "2001:db8::10"
            };
            ActionResult<AddressObjectIdResponse> bareAddressObjectIdResult = await controller.GetAddressObjectId(bareAddressObjectIdRequest);

            Assert.Multiple(() =>
            {
                Assert.That(addressObjectsResult.Result, Is.TypeOf<OkObjectResult>());
                Assert.That(ExtractValue<List<AddressObjectResponse>>(addressObjectsResult), Has.Count.EqualTo(1));
                Assert.That(ExtractValue<List<AddressObjectResponse>>(addressObjectsResult)[0].Name, Is.EqualTo("Host"));
                Assert.That(ExtractValue<List<AddressObjectResponse>>(addressObjectsResult)[0].ShowInRequest, Is.True);

                Assert.That(addressGroupsResult, Is.TypeOf<OkObjectResult>());
                Assert.That(ExtractOkValue<List<AddressGroupResponse>>(addressGroupsResult)[0].Members[0].Name, Is.EqualTo("Host"));

                Assert.That(serviceObjectsResult.Result, Is.TypeOf<OkObjectResult>());
                Assert.That(ExtractValue<List<ServiceObjectResponse>>(serviceObjectsResult)[0].Protocol, Is.EqualTo("TCP"));

                Assert.That(serviceGroupsResult.Result, Is.TypeOf<OkObjectResult>());
                Assert.That(ExtractValue<List<ServiceGroupResponse>>(serviceGroupsResult)[0].Members[0].Name, Is.EqualTo("Web"));

                Assert.That(timeObjectsResult.Result, Is.TypeOf<OkObjectResult>());
                Assert.That(ExtractValue<List<TimeObjectResponse>>(timeObjectsResult)[0].StartTime, Does.StartWith("2026-07-20T10:00:00"));

                Assert.That(serviceObjectIdResult.Result, Is.TypeOf<OkObjectResult>());
                Assert.That(ExtractValue<ServiceObjectIdResponse>(serviceObjectIdResult).Name, Is.EqualTo("Dns"));

                Assert.That(numericServiceObjectIdResult.Result, Is.TypeOf<OkObjectResult>());
                Assert.That(ExtractValue<ServiceObjectIdResponse>(numericServiceObjectIdResult).Id, Is.EqualTo(22));

                Assert.That(addressObjectIdResult.Result, Is.TypeOf<OkObjectResult>());
                Assert.That(ExtractValue<AddressObjectIdResponse>(addressObjectIdResult).Name, Is.EqualTo("Host"));

                Assert.That(ipv6AddressObjectIdResult.Result, Is.TypeOf<OkObjectResult>());
                Assert.That(networkAddressObjectIdResult.Result, Is.TypeOf<OkObjectResult>());
                Assert.That(networkAddressObjectIdRequest.NormalizedIpStart, Is.EqualTo("192.0.2.0"));
                Assert.That(networkAddressObjectIdRequest.NormalizedIpEnd, Is.EqualTo("192.0.2.255"));
                Assert.That(bareAddressObjectIdResult.Result, Is.TypeOf<OkObjectResult>());
                Assert.That(bareAddressObjectIdRequest.NormalizedIpStart, Is.EqualTo("2001:db8::10"));
                Assert.That(bareAddressObjectIdRequest.NormalizedIpEnd, Is.EqualTo("2001:db8::10"));
            });

            Assert.That(apiConnection.Queries, Does.Contain(FlowQueries.getFlowAddressObjects));
            Assert.That(apiConnection.Queries, Does.Contain(FlowQueries.getFlowServiceObjects));
            Assert.That(apiConnection.Queries, Does.Contain(StmQueries.getIpProtocols));
            Assert.That(apiConnection.Queries, Does.Contain(FlowQueries.getFlowServiceObjectId));
            Assert.That(apiConnection.Queries, Does.Contain(FlowQueries.getFlowAddressObjectId));
        }

        [Test]
        public async Task GetAddressObjectId_RejectsLeadingZeroIpv4Octets()
        {
            using FlowCatalogService service = new(new RecordingApiConnection(), new GlobalConfig());
            FlowCatalogController controller = new(service, new SimulatedGlobalConfig());

            ActionResult<AddressObjectIdResponse> result = await controller.GetAddressObjectId(new GetAddressObjectIdRequest
            {
                IpRange = ["010.0.0.1", "010.0.0.2"]
            });

            Assert.That(result.Result, Is.TypeOf<BadRequestObjectResult>());
        }

        [Test]
        public async Task FlowCatalogController_GetAddressGroups_WithSeparateZoneGroups_SplitsZoneGroups()
        {
            GlobalConfig globalConfig = new()
            {
                FlowZoneGroupNamePatterns = "[{\"matchType\":\"Suffix\",\"caseSensitive\":false,\"value\":\" Group\"}]"
            };
            using FlowCatalogService service = new(new RecordingApiConnection(), globalConfig);
            FlowCatalogController controller = new(service, new SimulatedGlobalConfig());

            ActionResult result = await controller.GetAddressGroups(new GetAddressGroupsRequest
            {
                Option = new AddressGroupsOption { SeparateZoneGroups = true }
            });

            SeparatedAddressGroupsResponse separatedGroups = ExtractOkValue<SeparatedAddressGroupsResponse>(result);
            Assert.That(separatedGroups.StandardGroups, Is.Empty);
            Assert.That(separatedGroups.ZoneGroups, Has.Count.EqualTo(1));
            Assert.That(separatedGroups.ZoneGroups[0].Name, Is.EqualTo("Address Group"));
        }

        [Test]
        public async Task GetAddressGroups_WithTechnicalDetailsAndSeparatedZones_ReturnsDetailedMembers()
        {
            GlobalConfig globalConfig = new()
            {
                FlowZoneGroupNamePatterns = "[{\"matchType\":\"Exact\",\"caseSensitive\":true,\"value\":\"Address Group\"}]"
            };
            using FlowCatalogService service = new(new RecordingApiConnection(), globalConfig);
            DefaultHttpContext httpContext = new();
            FlowCatalogController controller = new(service, new SimulatedGlobalConfig())
            {
                ControllerContext = new ControllerContext { HttpContext = httpContext }
            };

            ActionResult result = await controller.GetAddressGroups(new GetAddressGroupsRequest
            {
                Filter = new FlowCatalogGroupFilter { IncludeTechnicalDetails = true },
                Option = new AddressGroupsOption { SeparateZoneGroups = true }
            });

            SeparatedAddressGroupsResponse response = ExtractOkValue<SeparatedAddressGroupsResponse>(result);
            AddressGroupResponse.AddressGroupMemberResponse member = response.ZoneGroups.Single().Members.Single();
            Assert.Multiple(() =>
            {
                Assert.That(response.StandardGroups, Is.Empty);
                Assert.That(member.IncludeTechnicalDetails, Is.True);
                Assert.That(member.Type, Is.EqualTo("range"));
                Assert.That(member.IpRange, Is.EqualTo(kDetailedAddressIpRange));
                Assert.That(member.State, Is.EqualTo(FlowState.Implemented));
                Assert.That(member.ShowInRequest, Is.True);
                Assert.That(httpContext.Response.Headers[ListPaging.kHasMoreHeader].ToString(), Is.EqualTo("false"));
            });
        }

        [Test]
        public async Task GetServiceGroups_WithTechnicalDetails_ReturnsDetailedMembers()
        {
            using FlowCatalogService service = new(new RecordingApiConnection(), new GlobalConfig());
            FlowCatalogController controller = new(service, new SimulatedGlobalConfig());

            ActionResult<List<ServiceGroupResponse>> result = await controller.GetServiceGroups(new GetServiceGroupsRequest
            {
                Filter = new FlowCatalogGroupFilter { IncludeTechnicalDetails = true }
            });

            ServiceGroupResponse.ServiceGroupMemberResponse member = ExtractValue(result).Single().Members.Single();
            Assert.Multiple(() =>
            {
                Assert.That(member.IncludeTechnicalDetails, Is.True);
                Assert.That(member.PortStart, Is.EqualTo(80));
                Assert.That(member.PortEnd, Is.EqualTo(80));
                Assert.That(member.Protocol, Is.EqualTo("TCP"));
                Assert.That(member.State, Is.EqualTo(FlowState.Implemented));
                Assert.That(member.ShowInRequest, Is.True);
            });
        }

        [Test]
        public async Task GroupEndpoints_OmittedNullAndFalseDetailFlagsReturnIdenticalCompactMembers()
        {
            using FlowCatalogService service = new(new RecordingApiConnection(), new GlobalConfig());
            FlowCatalogController controller = new(service, new SimulatedGlobalConfig());

            ActionResult omittedResult = await controller.GetAddressGroups(new GetAddressGroupsRequest());
            ActionResult nullResult = await controller.GetAddressGroups(new GetAddressGroupsRequest
            {
                Filter = new FlowCatalogGroupFilter { IncludeTechnicalDetails = null }
            });
            ActionResult falseResult = await controller.GetAddressGroups(new GetAddressGroupsRequest
            {
                Filter = new FlowCatalogGroupFilter { IncludeTechnicalDetails = false }
            });
            JsonSerializerOptions options = ApiDocumentationJsonOptions.CreateSerializerOptions();
            string omittedJson = JsonSerializer.Serialize(
                ExtractOkValue<List<AddressGroupResponse>>(omittedResult).Single().Members.Single(), options);
            string nullJson = JsonSerializer.Serialize(
                ExtractOkValue<List<AddressGroupResponse>>(nullResult).Single().Members.Single(), options);
            string falseJson = JsonSerializer.Serialize(
                ExtractOkValue<List<AddressGroupResponse>>(falseResult).Single().Members.Single(), options);
            JsonObject compactMember = JsonNode.Parse(omittedJson)!.AsObject();

            ActionResult<List<ServiceGroupResponse>> omittedServiceResult = await controller.GetServiceGroups(new GetServiceGroupsRequest());
            ActionResult<List<ServiceGroupResponse>> nullServiceResult = await controller.GetServiceGroups(new GetServiceGroupsRequest
            {
                Filter = new FlowCatalogGroupFilter { IncludeTechnicalDetails = null }
            });
            ActionResult<List<ServiceGroupResponse>> falseServiceResult = await controller.GetServiceGroups(new GetServiceGroupsRequest
            {
                Filter = new FlowCatalogGroupFilter { IncludeTechnicalDetails = false }
            });
            string omittedServiceJson = JsonSerializer.Serialize(
                ExtractValue(omittedServiceResult).Single().Members.Single(), options);
            string nullServiceJson = JsonSerializer.Serialize(
                ExtractValue(nullServiceResult).Single().Members.Single(), options);
            string falseServiceJson = JsonSerializer.Serialize(
                ExtractValue(falseServiceResult).Single().Members.Single(), options);
            JsonObject compactServiceMember = JsonNode.Parse(omittedServiceJson)!.AsObject();

            Assert.Multiple(() =>
            {
                Assert.That(nullJson, Is.EqualTo(omittedJson));
                Assert.That(falseJson, Is.EqualTo(omittedJson));
                Assert.That(compactMember.Select(property => property.Key), Is.EquivalentTo(kCompactMemberPropertyNames));
                Assert.That(nullServiceJson, Is.EqualTo(omittedServiceJson));
                Assert.That(falseServiceJson, Is.EqualTo(omittedServiceJson));
                Assert.That(compactServiceMember.Select(property => property.Key), Is.EquivalentTo(kCompactMemberPropertyNames));
            });
        }

        [Test]
        public async Task FlowCatalogController_GetAddressGroups_WithDisabledSeparation_ReturnsFlatList()
        {
            using FlowCatalogService service = new(new RecordingApiConnection(), new GlobalConfig());
            FlowCatalogController controller = new(service, new SimulatedGlobalConfig());

            ActionResult result = await controller.GetAddressGroups(new GetAddressGroupsRequest
            {
                Option = new AddressGroupsOption { SeparateZoneGroups = false }
            });

            Assert.That(ExtractOkValue<List<AddressGroupResponse>>(result), Has.Count.EqualTo(1));
        }

        [Test]
        public async Task FlowCatalogController_GetAddressGroups_WithUnknownOptionKey_ReturnsBadRequest()
        {
            using FlowCatalogService service = new(new RecordingApiConnection(), new GlobalConfig());
            FlowCatalogController controller = new(service, new SimulatedGlobalConfig());
            GetAddressGroupsRequest request = JsonSerializer.Deserialize<GetAddressGroupsRequest>(
                "{\"option\":{\"separateZoneGroups\":true,\"unknown\":1}}")!;

            ActionResult result = await controller.GetAddressGroups(request);

            Assert.That(result, Is.TypeOf<BadRequestObjectResult>());
            Assert.That(((BadRequestObjectResult)result).Value?.ToString(), Does.Contain("separateZoneGroups"));
        }

        [Test]
        public async Task FlowCatalogController_ReturnsValidationErrorsForInvalidLookupRequests()
        {
            using FlowCatalogService service = new(new RecordingApiConnection(), new GlobalConfig());
            FlowCatalogController controller = new(service, new SimulatedGlobalConfig());

            ActionResult<ServiceObjectIdResponse> missingProtocol = await controller.GetServiceObjectId(new GetServiceObjectIdRequest
            {
                PortStart = 80,
                PortEnd = 80,
                Protocol = string.Empty
            });

            ActionResult<AddressObjectIdResponse> missingIpBounds = await controller.GetAddressObjectId(new GetAddressObjectIdRequest
            {
                IpRange = ["10.0.0.2"]
            });

            Assert.Multiple(() =>
            {
                Assert.That(missingProtocol.Result, Is.TypeOf<BadRequestObjectResult>());
                Assert.That(missingIpBounds.Result, Is.TypeOf<BadRequestObjectResult>());
            });
        }

        [Test]
        public async Task FlowCatalogController_ListEndpointsRejectInvalidPaging()
        {
            using FlowCatalogService service = new(new RecordingApiConnection(), new GlobalConfig());
            FlowCatalogController controller = new(service, new SimulatedGlobalConfig());

            ActionResult<List<AddressObjectResponse>> addressObjects = await controller.GetAddressObjects(new GetAddressObjectsRequest { Limit = 0, Offset = -1 });
            ActionResult addressGroups = await controller.GetAddressGroups(new GetAddressGroupsRequest { Limit = kMaxLimit + 1 });
            ActionResult<List<ServiceObjectResponse>> serviceObjects = await controller.GetServiceObjects(new GetServiceObjectsRequest { Offset = -1 });
            ActionResult<List<ServiceGroupResponse>> serviceGroups = await controller.GetServiceGroups(new GetServiceGroupsRequest { Limit = 0 });
            ActionResult<List<TimeObjectResponse>> timeObjects = await controller.GetTimeObjects(new GetTimeObjectsRequest { Limit = kMaxLimit + 1 });

            Assert.Multiple(() =>
            {
                Assert.That(addressObjects.Result, Is.TypeOf<BadRequestObjectResult>());
                Assert.That(((BadRequestObjectResult)addressObjects.Result!).Value?.ToString(), Does.Contain("'limit'").And.Contain("'offset'"));
                Assert.That(addressGroups, Is.TypeOf<BadRequestObjectResult>());
                Assert.That(serviceObjects.Result, Is.TypeOf<BadRequestObjectResult>());
                Assert.That(serviceGroups.Result, Is.TypeOf<BadRequestObjectResult>());
                Assert.That(timeObjects.Result, Is.TypeOf<BadRequestObjectResult>());
            });
        }

        [Test]
        public async Task FlowCatalogController_ListEndpointsSetTheHasMoreHeader()
        {
            using FlowCatalogService service = new(new RecordingApiConnection(), new GlobalConfig());
            DefaultHttpContext httpContext = new();
            FlowCatalogController controller = new(service, new SimulatedGlobalConfig())
            {
                ControllerContext = new ControllerContext { HttpContext = httpContext }
            };

            await controller.GetTimeObjects(new GetTimeObjectsRequest());
            string timeObjectsHeader = httpContext.Response.Headers[ListPaging.kHasMoreHeader].ToString();
            httpContext.Response.Headers.Remove(ListPaging.kHasMoreHeader);
            await controller.GetAddressGroups(new GetAddressGroupsRequest { Option = new AddressGroupsOption { SeparateZoneGroups = true } });

            Assert.Multiple(() =>
            {
                Assert.That(timeObjectsHeader, Is.EqualTo("false"));
                Assert.That(httpContext.Response.Headers[ListPaging.kHasMoreHeader].ToString(), Is.EqualTo("false"));
            });
        }

        /// <summary>
        /// SEC-27: an ambiguous portless lookup must return 409 with the candidates, never an id.
        /// </summary>
        [Test]
        public async Task FlowCatalogController_GetServiceObjectId_ReturnsConflictForAmbiguousPortlessServices()
        {
            RecordingApiConnection apiConnection = new()
            {
                ServiceObjectIdMatches = [new() { Id = 61, Name = "ping" }, new() { Id = 62, Name = "icmp-echo" }]
            };
            using FlowCatalogService service = new(apiConnection, new GlobalConfig());
            FlowCatalogController controller = new(service, new SimulatedGlobalConfig());

            ActionResult<ServiceObjectIdResponse> result = await controller.GetServiceObjectId(new GetServiceObjectIdRequest { Protocol = "TCP" });

            Assert.That(result.Result, Is.TypeOf<ConflictObjectResult>());
            AmbiguousServiceObjectIdResponse conflict = (AmbiguousServiceObjectIdResponse)((ConflictObjectResult)result.Result!).Value!;
            Assert.Multiple(() =>
            {
                Assert.That(conflict.Candidates.Select(candidate => candidate.Id), Is.EqualTo(kAmbiguousCandidateIds));
                Assert.That(conflict.Message, Is.Not.Empty);
            });
        }

        [Test]
        public async Task FlowCatalogController_GetServiceObjectId_ReturnsEmptyResponseWithoutMatch()
        {
            using FlowCatalogService service = new(new RecordingApiConnection { ServiceObjectIdMatches = [] }, new GlobalConfig());
            FlowCatalogController controller = new(service, new SimulatedGlobalConfig());

            ActionResult<ServiceObjectIdResponse> result = await controller.GetServiceObjectId(new GetServiceObjectIdRequest { Protocol = "TCP" });

            Assert.That(ExtractValue(result).Id, Is.Zero);
        }

        private static T ExtractOkValue<T>(ActionResult result)
        {
            Assert.That(result, Is.TypeOf<OkObjectResult>());
            return (T)((OkObjectResult)result).Value!;
        }

        private static T ExtractValue<T>(ActionResult<T> result)
        {
            Assert.That(result.Result, Is.TypeOf<OkObjectResult>());
            return (T)((OkObjectResult)result.Result!).Value!;
        }

        private sealed class RecordingApiConnection : ApiConnection
        {
            public List<string> Queries { get; } = [];
            public List<FlowSvcObject> ServiceObjectIdMatches { get; init; } = [new() { Id = 22, Name = "Dns" }];

            public override void SetAuthHeader(string jwt) { }
            public override void SetRole(string role) { }
            public override void SetBestRole(System.Security.Claims.ClaimsPrincipal user, List<string> targetRoleList) { }
            public override void SwitchBack() { }
            protected override void DisposeResources(bool disposing) { }
            public override void DisposeSubscriptions<T>() { }
            public override Task ReconnectSubscriptionsAsync(string jwt, CancellationToken ct) => Task.CompletedTask;
            public override GraphQlApiSubscription<SubscriptionResponseType> GetSubscription<SubscriptionResponseType>(Action<Exception> exceptionHandler, GraphQlApiSubscription<SubscriptionResponseType>.SubscriptionUpdate subscriptionUpdateHandler, string subscription, object? variables = null, string? operationName = null)
            {
                throw new NotImplementedException();
            }

            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                Queries.Add(query);

                if (typeof(QueryResponseType) == typeof(List<FlowNwObject>) && query == FlowQueries.getFlowAddressObjects)
                {
                    return Task.FromResult((QueryResponseType)(object)new List<FlowNwObject>
                    {
                        new()
                        {
                            Id = 11,
                            Name = "Host",
                            IpStart = "10.0.0.1",
                            IpEnd = "10.0.0.2",
                            ShowInRequestModule = true
                        }
                    });
                }

                if (typeof(QueryResponseType) == typeof(List<FlowNwGroup>) && query == FlowQueries.getFlowAddressGroups)
                {
                    return Task.FromResult((QueryResponseType)(object)new List<FlowNwGroup>
                    {
                        new()
                        {
                            Id = 12,
                            Name = "Address Group",
                            ShowInRequestModule = false,
                            NwGroupMembers =
                            [
                                new FlowNwGroupMember
                                {
                                    NwObjectId = 11,
                                    NwObject = new FlowNwObject
                                    {
                                        Id = 11,
                                        Name = "Host",
                                        IpStart = "10.0.0.1",
                                        IpEnd = "10.0.0.2",
                                        State = FlowState.Implemented,
                                        ShowInRequestModule = true
                                    }
                                }
                            ]
                        }
                    });
                }

                if (typeof(QueryResponseType) == typeof(List<FlowSvcObject>) && query == FlowQueries.getFlowServiceObjects)
                {
                    return Task.FromResult((QueryResponseType)(object)new List<FlowSvcObject>
                    {
                        new()
                        {
                            Id = 21,
                            Name = "Web",
                            PortStart = 80,
                            PortEnd = 80,
                            ProtoId = 6,
                            ShowInRequestModule = true
                        }
                    });
                }

                if (typeof(QueryResponseType) == typeof(List<FlowSvcGroup>) && query == FlowQueries.getFlowServiceGroups)
                {
                    return Task.FromResult((QueryResponseType)(object)new List<FlowSvcGroup>
                    {
                        new()
                        {
                            Id = 22,
                            Name = "Service Group",
                            ShowInRequestModule = false,
                            SvcGroupMembers =
                            [
                                new FlowSvcGroupMember
                                {
                                    SvcObjectId = 21,
                                    SvcObject = new FlowSvcObject
                                    {
                                        Id = 21,
                                        Name = "Web",
                                        PortStart = 80,
                                        PortEnd = 80,
                                        ProtoId = 6,
                                        State = FlowState.Implemented,
                                        ShowInRequestModule = true
                                    }
                                }
                            ]
                        }
                    });
                }

                if (typeof(QueryResponseType) == typeof(List<FlowTimeObject>) && query == FlowQueries.getFlowTimeObjects)
                {
                    return Task.FromResult((QueryResponseType)(object)new List<FlowTimeObject>
                    {
                        new()
                        {
                            Id = 31,
                            Name = "Business Hours",
                            StartTime = DateTime.Parse("2026-07-20T08:00:00Z"),
                            EndTime = DateTime.Parse("2026-07-20T18:00:00Z"),
                            ShowInRequestModule = false
                        }
                    });
                }

                if (typeof(QueryResponseType) == typeof(List<IpProtocol>) && query == StmQueries.getIpProtocols)
                {
                    return Task.FromResult((QueryResponseType)(object)new List<IpProtocol>
                    {
                        new() { Id = 6, Name = "TCP" }
                    });
                }

                if (typeof(QueryResponseType) == typeof(List<FlowSvcObject>) && query == FlowQueries.getFlowServiceObjectId)
                {
                    return Task.FromResult((QueryResponseType)(object)ServiceObjectIdMatches);
                }

                if (typeof(QueryResponseType) == typeof(List<FlowNwObject>) && query == FlowQueries.getFlowAddressObjectId)
                {
                    return Task.FromResult((QueryResponseType)(object)new List<FlowNwObject>
                    {
                        new() { Id = 11, Name = "Host" }
                    });
                }

                throw new NotSupportedException($"Unexpected query {query} for {typeof(QueryResponseType).Name}.");
            }

            public override Task<ApiResponse<QueryResponseType>> SendQuerySafeAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null)
            {
                throw new NotSupportedException($"Unexpected safe query {query} for {typeof(QueryResponseType).Name}.");
            }
        }
    }
}
