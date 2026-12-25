using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api.Data;
using FWO.Data;
using FWO.Data.Flow;
using FWO.Middleware.Server.Controllers;
using FWO.Middleware.Server.Requests;
using FWO.Middleware.Server.Responses;
using FWO.Middleware.Server.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace FWO.Test;

/// <summary>
/// Covers the getFlowsByFilter endpoint: the request contract, the query built for every selector, paging, the minimum
/// prefix length and the mapping of flows and their rules.
/// </summary>
[TestFixture]
[Parallelizable]
internal class FlowAccessControllerTest
{
    private const int kMaxLimit = 200;
    private const string kActiveRule = "\"removed\":{\"_is_null\":true},\"rule_disabled\":{\"_eq\":false}";
    private static readonly JsonSerializerOptions kWebJsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly DateTime kFirstCreated = new(2026, 1, 10, 8, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime kSecondCreated = new(2026, 3, 1, 8, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime kFirstHit = new(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime kSecondHit = new(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);
    private static readonly List<string> kAllErrorPaths =
    [
        GetFlowsByFilterValidationSchema.kUserNamePath,
        GetFlowsByFilterValidationSchema.kUserIdPath,
        GetFlowsByFilterValidationSchema.kQueryPath,
        GetFlowsByFilterValidationSchema.kOwnerIdPath,
        GetFlowsByFilterValidationSchema.kIpAddressPath,
        GetFlowsByFilterValidationSchema.kRuleUidPath,
        GetFlowsByFilterValidationSchema.kMinPrefixLengthPath,
        GetFlowsByFilterValidationSchema.kInFieldPath,
        GetFlowsByFilterValidationSchema.kActionPath,
        GetFlowsByFilterValidationSchema.kLimitPath,
        GetFlowsByFilterValidationSchema.kOffsetPath,
        "rootKey",
        "query.queryKey",
        "query.filter.filterKey",
        "options.filter"
    ];

    [Test]
    public void Endpoint_IsAPostBelowTheFlowPrefix()
    {
        MethodInfo endpoint = typeof(FlowAccessController).GetMethod(nameof(FlowAccessController.GetFlowsByFilter))!;

        Assert.Multiple(() =>
        {
            Assert.That(typeof(FlowAccessController).GetCustomAttribute<RouteAttribute>()?.Template, Is.EqualTo("api/flow"));
            Assert.That(endpoint.GetCustomAttribute<HttpPostAttribute>()?.Template, Is.EqualTo("getFlowsByFilter"));
        });
    }

    [Test]
    public void Request_NullObjectsFallBackToTheDefaults()
    {
        GetFlowsByFilterRequest request = Deserialize("{\"requestContext\":null,\"query\":null,\"options\":null}");
        FlowIpFilter filter = Deserialize("{\"query\":{\"filter\":{}}}").Query.Filter!;

        Assert.Multiple(() =>
        {
            Assert.That(request.RequestContext.UserName, Is.Empty);
            Assert.That(request.Query.OwnerId, Is.Null);
            Assert.That(request.Options.Limit, Is.Null);
            Assert.That(request.Options.Offset, Is.Null);
            Assert.That(filter.MinPrefixLength, Is.Null);
            Assert.That(filter.InField, Is.EqualTo(FlowIpFilter.kBoth));
            Assert.That(filter.Action, Is.EqualTo(RuleActions.Any));
        });
    }

    [Test]
    public async Task InvalidRequest_ReportsEveryErrorAndSendsNoQuery()
    {
        string longText = new('x', GetFlowsByFilterQuery.kMaxTextLength + 1);
        string json = $$"""
            {
              "requestContext": { "userName": "{{longText}}", "userID": "{{longText}}" },
              "query": {
                "ownerId": 0, "ipAddress": "2001:db8::1", "ruleUid": "{{longText}}", "queryKey": 1,
                "filter": { "minPrefixLength": 33, "inField": "Source", "action": "drop", "filterKey": 1 }
              },
              "options": { "limit": {{kMaxLimit + 1}}, "offset": -1, "filter": {} },
              "rootKey": 1
            }
            """;
        FlowApiConnection api = new();

        ActionResult<GetFlowsByFilterResponse> result = await CreateController(api).GetFlowsByFilter(Deserialize(json));

        RequestValidationErrorResponse errors = (RequestValidationErrorResponse)((BadRequestObjectResult)result.Result!).Value!;
        Assert.Multiple(() =>
        {
            Assert.That(errors.Errors.Select(error => error.Path), Is.EquivalentTo(kAllErrorPaths));
            Assert.That(api.Calls, Is.Empty);
        });
    }

    [TestCase("{}")]
    [TestCase("{\"ipAddress\":\" \",\"ruleUid\":\"\"}")]
    [TestCase("{\"ownerId\":1,\"ruleUid\":\"uid\"}")]
    [TestCase("{\"ipAddress\":\"10.0.0.1\",\"ruleUid\":\"uid\"}")]
    public void Validation_RequiresExactlyOneSelector(string query)
    {
        RequestValidationErrorResponse errors = GetFlowsByFilterRequestValidator.Validate(Deserialize($"{{\"query\":{query}}}"), kMaxLimit);

        Assert.That(errors.Errors.Select(error => error.Path), Is.EqualTo(new List<string> { GetFlowsByFilterValidationSchema.kQueryPath }));
    }

    [TestCase(1, 0)]
    [TestCase(kMaxLimit, 5)]
    [TestCase(null, null)]
    public void Validation_AcceptsTheBounds(int? limit, int? offset)
    {
        GetFlowsByFilterRequest request = new()
        {
            Query = new GetFlowsByFilterQuery { RuleUid = new string('x', GetFlowsByFilterQuery.kMaxTextLength) },
            Options = new GetFlowsByFilterOptions { Limit = limit, Offset = offset }
        };

        Assert.That(GetFlowsByFilterRequestValidator.Validate(request, kMaxLimit).Errors, Is.Empty);
    }

    [Test]
    public async Task OwnerSelector_FiltersByCustomFieldMappingOfActiveRules()
    {
        FlowApiConnection api = new();

        await GetFlows(api, "{\"query\":{\"ownerId\":42}}");

        Assert.That(api.Where(FlowQueries.getFlowAccessesByFilter), Is.EqualTo(
            $"{{\"rules\":{{{kActiveRule},\"rule_owners\":{{\"owner_mapping_source_id\":{{\"_eq\":2}},\"owner_id\":{{\"_eq\":42}},\"removed\":{{\"_is_null\":true}}}}}}}}"));
    }

    [Test]
    public async Task RuleUidSelector_IgnoresTheIpFilter()
    {
        FlowApiConnection api = new();

        await GetFlows(api, "{\"query\":{\"ruleUid\":\"uid-1\",\"filter\":{\"minPrefixLength\":24,\"action\":\"deny\"}}}");

        Assert.That(api.Where(FlowQueries.getFlowAccessesByFilter), Is.EqualTo($"{{\"rules\":{{{kActiveRule},\"rule_uid\":{{\"_eq\":\"uid-1\"}}}}}}"));
    }

    [TestCase("", true, true, null)]
    [TestCase(",\"filter\":{\"inField\":\"source\",\"action\":\"accept\"}", true, false, true)]
    [TestCase(",\"filter\":{\"inField\":\"destination\",\"action\":\"deny\"}", false, true, false)]
    [TestCase(",\"filter\":{\"inField\":\"both\",\"action\":\"any\",\"minPrefixLength\":0}", true, true, null)]
    public async Task IpSelector_SearchesTheSelectedSides(string filter, bool searchesSource, bool searchesDestination, bool? allowsTraffic)
    {
        const string kContains = "{\"nwobject\":{\"ip_start\":{\"_lte\":\"10.1.2.3/32\"},\"ip_end\":{\"_gte\":\"10.1.2.3/32\"}}}";
        FlowApiConnection api = new();

        await GetFlows(api, $"{{\"query\":{{\"ipAddress\":\"10.1.2.3\"{filter}}}}}");

        List<string> sides = [];
        if (searchesSource)
        {
            sides.Add($"{{\"access_sources\":{kContains}}}");
        }
        if (searchesDestination)
        {
            sides.Add($"{{\"access_destinations\":{kContains}}}");
        }
        string action = allowsTraffic == null ? "" : $",\"allows_traffic\":{{\"_eq\":{(allowsTraffic.Value ? "true" : "false")}}}";
        Assert.That(api.Where(FlowQueries.getFlowAccessesByFilter),
            Is.EqualTo($"{{\"rules\":{{{kActiveRule}}},\"_or\":[{string.Join(",", sides)}]{action}}}"));
    }

    [Test]
    public void BuildFlowWhere_RefusesAQueryWithoutSelector()
    {
        Assert.That(() => FlowLookupService.BuildFlowWhere(new GetFlowsByFilterQuery()), Throws.ArgumentException);
    }

    [Test]
    public async Task Paging_IsPushedIntoTheQueryAndSignalsFurtherFlows()
    {
        FlowApiConnection api = new() { Flows = [BuildFlow(1), BuildFlow(2), BuildFlow(3)] };
        FlowAccessController controller = CreateController(api);

        GetFlowsByFilterResponse response = Extract(await controller.GetFlowsByFilter(
            Deserialize("{\"query\":{\"ownerId\":42},\"options\":{\"limit\":2,\"offset\":4}}"), "req-1"));

        JObject variables = api.Variables(FlowQueries.getFlowAccessesByFilter);
        Assert.Multiple(() =>
        {
            Assert.That(variables["limit"]!.Value<int>(), Is.EqualTo(3));
            Assert.That(variables["offset"]!.Value<int>(), Is.EqualTo(4));
            Assert.That(response.RequestId, Is.EqualTo("req-1"));
            Assert.That(response.Result.Count, Is.EqualTo(2));
            Assert.That(response.Result.Flows.Select(flow => flow.FlowId), Is.EqualTo(new List<long> { 1, 2 }));
            Assert.That(HasMore(controller), Is.EqualTo("true"));
            Assert.That(api.Variables(FlowQueries.getActiveRulesOfFlowAccesses)["flowAccessIds"]!.Values<long>(), Is.EqualTo(new List<long> { 1, 2 }));
        });
    }

    [Test]
    public async Task EmptyResult_SkipsTheDetailQueries()
    {
        FlowApiConnection api = new();
        FlowAccessController controller = CreateController(api);

        GetFlowsByFilterResponse response = Extract(await controller.GetFlowsByFilter(Deserialize("{\"query\":{\"ownerId\":42}}")));

        Assert.Multiple(() =>
        {
            Assert.That(response.RequestId, Is.Not.Empty);
            Assert.That(response.Result.Count, Is.Zero);
            Assert.That(HasMore(controller), Is.EqualTo("false"));
            Assert.That(api.Variables(FlowQueries.getFlowAccessesByFilter)["limit"]!.Value<int>(), Is.EqualTo(kMaxLimit + 1));
            Assert.That(api.Calls.Select(call => call.Query), Does.Not.Contain(FlowQueries.getActiveRulesOfFlowAccesses));
        });
    }

    [Test]
    public async Task MinPrefixLength_LeavesOutFlowsWithABroadObjectOnEitherSide()
    {
        FlowApiConnection api = new()
        {
            Candidates =
            [
                BuildFlow(1),
                BuildFlow(2, destination: BuildObject(9, "any", "0.0.0.0/32", "255.255.255.255/32")),
                BuildFlow(3, source: BuildObject(8, "net16", "10.1.0.0/32", "10.1.255.255/32")),
                BuildFlow(4, destination: BuildObject(7, "fqdn", null, null)),
                BuildFlow(5)
            ],
            Flows = [BuildFlow(4)]
        };
        FlowAccessController controller = CreateController(api);

        GetFlowsByFilterResponse response = Extract(await controller.GetFlowsByFilter(Deserialize(
            "{\"query\":{\"ipAddress\":\"10.1.2.3\",\"filter\":{\"minPrefixLength\":24}},\"options\":{\"limit\":1,\"offset\":1}}")));

        Assert.Multiple(() =>
        {
            Assert.That(api.Where(FlowQueries.getFlowAccessAddressRanges), Does.Contain("\"_lte\":\"10.1.2.3/32\""));
            Assert.That(api.Where(FlowQueries.getFlowAccessesByFilter), Is.EqualTo("{\"access_id\":{\"_in\":[4]}}"));
            Assert.That(response.Result.Flows.Single().FlowId, Is.EqualTo(4));
            Assert.That(HasMore(controller), Is.EqualTo("true"));
        });
    }

    [Test]
    public async Task MinPrefixLength_WithoutMatchReturnsAnEmptyPage()
    {
        FlowApiConnection api = new() { Candidates = [BuildFlow(1, source: BuildObject(9, "any", "0.0.0.0/32", "255.255.255.255/32"))] };

        GetFlowsByFilterResponse response = await GetFlows(api, "{\"query\":{\"ipAddress\":\"10.1.2.3\",\"filter\":{\"minPrefixLength\":1}}}");

        Assert.Multiple(() =>
        {
            Assert.That(response.Result.Flows, Is.Empty);
            Assert.That(api.Calls.Select(call => call.Query), Does.Not.Contain(FlowQueries.getFlowAccessesByFilter));
        });
    }

    [Test]
    public async Task Flow_IsReturnedResolvedAndUnresolved()
    {
        FlowApiConnection api = new() { Flows = [BuildGroupedFlow()] };

        FlowDetail flow = (await GetFlows(api, "{\"query\":{\"ownerId\":42}}")).Result.Flows.Single();

        Assert.Multiple(() =>
        {
            Assert.That(flow.Source.Select(source => $"{source.Name}|{source.Ip}|{source.Type}"),
                Is.EqualTo(new List<string> { "host1|10.1.2.3|host", "net1|10.1.3.0/24|network", "|10.1.4.1-10.1.4.5|ip_range", "fqdn1||" }));
            Assert.That(flow.SourceShort.Split(Environment.NewLine), Is.EqualTo(new List<string> { "grp1", "10.1.4.1-10.1.4.5", "fqdn1" }));
            Assert.That(flow.DestinationShort, Is.EqualTo("dst (10.9.9.9)"));
            Assert.That(flow.Service.Select(service => $"{service.Name}|{service.Protocol}|{service.Port}|{service.PortEnd}"),
                Is.EqualTo(new List<string> { "https|tcp|443|", "high|tcp|1000|2000", "gre|47|-1|", "ANY||-1|" }));
            Assert.That(flow.ServiceShort.Split(Environment.NewLine), Is.EqualTo(new List<string> { "svcgrp1", "high (1000-2000/tcp)", "gre (47)", "ANY" }));
            Assert.That(flow.Action, Is.EqualTo("accept"));
            Assert.That(flow.Time.Single().Name, Is.EqualTo("until"));
            Assert.That(flow.Time.Single().StartTime, Is.Null);
            Assert.That(flow.Time.Single().EndTime, Is.EqualTo("2026-06-01T12:00:00.0000000Z"));
        });
    }

    [Test]
    public async Task Rules_KeepTheirOwnFieldsAndGiveTheFlowItsDates()
    {
        FlowApiConnection api = new()
        {
            Flows = [BuildFlow(1), BuildFlow(2, allowsTraffic: false)],
            Rules =
            [
                BuildRule(11, 1, kSecondCreated, kFirstHit),
                BuildRule(12, 1, kFirstCreated, kSecondHit),
                new Rule { Id = 13, Uid = "bare", MgmtId = 6, FlowAccessId = 2, Name = null, Comment = "" }
            ]
        };

        List<FlowDetail> flows = (await GetFlows(api, "{\"query\":{\"ruleUid\":\"uid-11\"}}")).Result.Flows;

        FlowRuleDetail rule = flows[0].Rules[0];
        FlowRuleDetail bareRule = flows[1].Rules.Single();
        Assert.Multiple(() =>
        {
            Assert.That(flows[0].Rules.Select(flowRule => flowRule.Uid), Is.EqualTo(new List<string> { "uid-11", "uid-12" }));
            Assert.That(flows[0].CreationDate, Is.EqualTo(FwoTime.Iso(kFirstCreated)));
            Assert.That(flows[0].LastHitDate, Is.EqualTo(FwoTime.Iso(kSecondHit)));
            Assert.That(flows[0].RulesTruncated, Is.False);
            Assert.That(rule.Manager, Is.EqualTo("5"));
            Assert.That(rule.Name, Is.EqualTo("rule 11"));
            Assert.That(rule.Comment, Is.EqualTo("comment 11"));
            Assert.That(rule.CreationDate, Is.EqualTo(FwoTime.Iso(kSecondCreated)));
            Assert.That(rule.LastHitDate, Is.EqualTo(FwoTime.Iso(kFirstHit)));
            Assert.That(rule.OwnerInformation.ExtAppId, Is.EqualTo("APP-1"));
            Assert.That(rule.OwnerInformation.OwnerIds, Is.EqualTo(new List<int> { 42 }));
            Assert.That(rule.AdditionalInformation.ChangeId, Is.EqualTo("chg-1"));
            Assert.That(flows[1].Action, Is.EqualTo("deny"));
            Assert.That(flows[1].CreationDate, Is.Null);
            Assert.That(flows[1].LastHitDate, Is.Null);
            Assert.That(bareRule.Name, Is.Null);
            Assert.That(bareRule.Comment, Is.Null);
        });
    }

    [Test]
    public async Task Rules_AreCappedPerFlowButAllCountForTheDates()
    {
        List<Rule> rules = [.. Enumerable.Range(1, FlowDetail.kMaxRulesPerFlow).Select(id => BuildRule(id, 1, kSecondCreated, null))];
        rules.Add(BuildRule(FlowDetail.kMaxRulesPerFlow + 1, 1, kFirstCreated, kSecondHit));
        FlowApiConnection api = new() { Flows = [BuildFlow(1)], Rules = rules };

        FlowDetail flow = (await GetFlows(api, "{\"query\":{\"ownerId\":42}}")).Result.Flows.Single();

        Assert.Multiple(() =>
        {
            Assert.That(flow.Rules, Has.Count.EqualTo(FlowDetail.kMaxRulesPerFlow));
            Assert.That(flow.RulesTruncated, Is.True);
            Assert.That(flow.CreationDate, Is.EqualTo(FwoTime.Iso(kFirstCreated)));
            Assert.That(flow.LastHitDate, Is.EqualTo(FwoTime.Iso(kSecondHit)));
        });
    }

    [Test]
    public async Task FailingQuery_AnswersWithAnInternalServerError()
    {
        ActionResult<GetFlowsByFilterResponse> result = await CreateController(new FlowApiConnection { Fails = true })
            .GetFlowsByFilter(Deserialize("{\"query\":{\"ownerId\":42}}"));

        Assert.That((result.Result as ObjectResult)?.StatusCode, Is.EqualTo(StatusCodes.Status500InternalServerError));
    }

    [Test]
    public void SiemEntry_NamesCallerEndpointAndSelector()
    {
        List<Claim> claims = [new Claim("unique_name", "portal-svc"), new Claim("x-hasura-user-id", "17")];
        GetFlowsByFilterRequest request = Deserialize(
            "{\"requestContext\":{\"userName\":\"ali\\\"ce\",\"userID\":\"7\"},\"query\":{\"ownerId\":3,\"ipAddress\":\"10.1.2.3\",\"filter\":{\"minPrefixLength\":24}}}");

        string entry = FlowAccessController.BuildSiemEntry(request, "req", new ClaimsPrincipal(new ClaimsIdentity(claims, "test")), "ok", DateTime.UnixEpoch);

        Assert.That(entry, Is.EqualTo("DateTime: 1970-01-01T00:00:00.0000000Z, RequestId: \"req\", CallerName: \"portal-svc\", CallerId: 17, "
            + "UserID: \"7\", UserName: \"ali\\\"ce\", Endpoint: getFlowsByFilter, OwnerId: 3, IpAddress: \"10.1.2.3\", "
            + "Filter: {MinPrefixLength: 24, InField: \"both\", Action: \"any\"}, Result: ok"));
    }

    [Test]
    public void SiemEntry_CutsOversizedTexts()
    {
        string longText = new('x', 5000);
        GetFlowsByFilterRequest request = new()
        {
            RequestContext = new RequestContext { UserName = longText, UserID = longText },
            Query = new GetFlowsByFilterQuery
            {
                IpAddress = longText,
                RuleUid = longText,
                Filter = new FlowIpFilter { InField = longText, Action = longText }
            }
        };

        string entry = FlowAccessController.BuildSiemEntry(request, "req", null, "rejected", DateTime.UnixEpoch);

        Assert.Multiple(() =>
        {
            Assert.That(entry, Has.Length.LessThan(longText.Length));
            Assert.That(entry, Does.Contain("RuleUidLength: 5000"));
            Assert.That(entry, Does.EndWith("Result: rejected"));
        });
    }

    private static GetFlowsByFilterRequest Deserialize(string json)
    {
        return JsonSerializer.Deserialize<GetFlowsByFilterRequest>(json, kWebJsonOptions)!;
    }

    private static FlowAccessController CreateController(ApiConnection api)
    {
        return new FlowAccessController(api, new SimulatedGlobalConfig { MaxRestResponseObjectLimit = kMaxLimit })
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
    }

    private static async Task<GetFlowsByFilterResponse> GetFlows(ApiConnection api, string json)
    {
        return Extract(await CreateController(api).GetFlowsByFilter(Deserialize(json)));
    }

    private static GetFlowsByFilterResponse Extract(ActionResult<GetFlowsByFilterResponse> result)
    {
        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        return (GetFlowsByFilterResponse)((OkObjectResult)result.Result!).Value!;
    }

    private static string HasMore(ControllerBase controller)
    {
        return controller.Response.Headers[ListPaging.kHasMoreHeader].ToString();
    }

    private static FlowNwObject BuildObject(long id, string? name, string? ipStart, string? ipEnd)
    {
        return new FlowNwObject { Id = id, Name = name, IpStart = ipStart, IpEnd = ipEnd };
    }

    private static FlowAccess BuildFlow(long id, FlowNwObject? source = null, FlowNwObject? destination = null, bool allowsTraffic = true)
    {
        return new FlowAccess
        {
            Id = id,
            AllowsTraffic = allowsTraffic,
            Sources = [new FlowAccessSource { NwObject = source ?? BuildObject(1, "src", "10.1.2.3/32", "10.1.2.3/32") }],
            Destinations = [new FlowAccessDestination { NwObject = destination ?? BuildObject(2, "dst", "10.9.9.9/32", "10.9.9.9/32") }]
        };
    }

    private static FlowAccess BuildGroupedFlow()
    {
        FlowAccess flow = BuildFlow(1);
        List<FlowNwObject> sources =
        [
            BuildObject(1, "host1", "10.1.2.3/32", "10.1.2.3/32"),
            BuildObject(3, "net1", "10.1.3.0/32", "10.1.3.255/32"),
            BuildObject(4, null, "10.1.4.1/32", "10.1.4.5/32"),
            BuildObject(5, "fqdn1", null, null)
        ];
        List<FlowSvcObject> services =
        [
            new FlowSvcObject { Id = 1, Name = "https", ProtoId = 6, PortStart = 443, PortEnd = 443 },
            new FlowSvcObject { Id = 2, Name = "high", ProtoId = 6, PortStart = 1000, PortEnd = 2000 },
            new FlowSvcObject { Id = 3, Name = "gre", ProtoId = 47 },
            new FlowSvcObject { Id = 4, Name = "ANY", ProtoId = -1 }
        ];
        flow.Sources = [.. sources.Select(source => new FlowAccessSource { NwObject = source })];
        flow.SourceGroups =
        [
            new FlowAccessSourceGroup
            {
                NwGroup = new FlowNwGroup { Id = 1, Name = "grp1", NwGroupMembers = [new FlowNwGroupMember { NwObjectId = 1 }, new FlowNwGroupMember { NwObjectId = 3 }] }
            }
        ];
        flow.Services = [.. services.Select(service => new FlowAccessService { SvcObject = service })];
        flow.ServiceGroups =
        [
            new FlowAccessServiceGroup { SvcGroup = new FlowSvcGroup { Id = 1, Name = "svcgrp1", SvcGroupMembers = [new FlowSvcGroupMember { SvcObjectId = 1 }] } }
        ];
        flow.TimeObjects = [new FlowAccessTimeObject { TimeObject = new FlowTimeObject { Id = 1, Name = "until", EndTime = kSecondHit } }];
        return flow;
    }

    private static Rule BuildRule(long id, long flowId, DateTime created, DateTime? lastHit)
    {
        return new Rule
        {
            Id = id,
            Uid = $"uid-{id}",
            MgmtId = 5,
            FlowAccessId = flowId,
            Name = $"rule {id}",
            Comment = $"comment {id}",
            CustomFields = "{'owner_key':'APP-1','change_key':'chg-1'}",
            CreatedImport = new ImportControl { StartTime = created },
            Metadata = new RuleMetadata { LastHit = lastHit },
            RuleOwner = [new RuleOwner { OwnerId = 42, OwnerMappingSourceId = (int)OwnerMappingSourceStm.CustomField }]
        };
    }

    /// <summary>
    /// Answers the queries of the endpoint and records their variables.
    /// </summary>
    private sealed class FlowApiConnection : SimulatedApiConnection
    {
        public List<FlowAccess> Flows { get; init; } = [];
        public List<FlowAccess> Candidates { get; init; } = [];
        public List<Rule> Rules { get; init; } = [];
        public bool Fails { get; init; }
        public List<(string Query, JObject Variables)> Calls { get; } = [];

        public JObject Variables(string query)
        {
            return Calls.Single(call => call.Query == query).Variables;
        }

        public string Where(string query)
        {
            return Variables(query)["where"]!.ToString(Newtonsoft.Json.Formatting.None);
        }

        public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null,
            string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
        {
            if (Fails)
            {
                throw new InvalidOperationException("API not available");
            }

            Calls.Add((query, JObject.FromObject(variables ?? new object())));
            return Task.FromResult((QueryResponseType)Answer(query));
        }

        private object Answer(string query)
        {
            if (query == ConfigQueries.getConfigItemsByUser)
            {
                return new[]
                {
                    new ConfigItem { Key = "CustomFieldOwnerKey", Value = @"[""owner_key""]", User = 0 },
                    new ConfigItem { Key = "CustomFieldChangeIdKey", Value = @"[""change_key""]", User = 0 }
                };
            }
            if (query == ConfigQueries.getLanguages)
            {
                return new[] { new Language { Name = "English", CultureInfo = "en-US" } };
            }
            if (query == ConfigQueries.getTextsPerLanguage || query == ConfigQueries.getCustomTextsPerLanguage)
            {
                return new List<UiText>();
            }
            if (query == FlowQueries.getFlowAccessesByFilter)
            {
                return Flows;
            }
            if (query == FlowQueries.getFlowAccessAddressRanges)
            {
                return Candidates;
            }
            if (query == FlowQueries.getActiveRulesOfFlowAccesses)
            {
                return Rules;
            }
            if (query == StmQueries.getIpProtocols)
            {
                return new List<IpProtocol> { new() { Id = 6, Name = "tcp" } };
            }

            throw new AssertionException($"Unexpected query: {query}");
        }
    }
}
