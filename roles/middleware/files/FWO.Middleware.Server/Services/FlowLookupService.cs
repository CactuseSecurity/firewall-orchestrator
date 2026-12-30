using System.Globalization;
using System.Net;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Data;
using FWO.Data.Flow;
using FWO.Data.Networking;
using FWO.Middleware.Server.Controllers;
using FWO.Middleware.Server.Requests;
using FWO.Middleware.Server.Responses;

namespace FWO.Middleware.Server.Services;

/// <summary>
/// Reads the flows implemented on the firewalls for the REST API.
/// </summary>
/// <remarks>
/// Runs with the shared internal API connection as middleware-server. Only active flows are returned, which are those
/// with at least one current, enabled rule: the flow sync takes the link to the flow from every other rule, so nothing
/// else is known about the remaining flows. Whether the period of a flow is over does not matter.
/// </remarks>
/// <param name="apiConnection">Shared internal API connection, which runs as middleware-server.</param>
/// <param name="ownerKeys">Normalized custom field keys of the external owner id.</param>
/// <param name="changeIdKeys">Normalized custom field keys of the change id.</param>
public sealed class FlowLookupService(ApiConnection apiConnection, IReadOnlyList<string> ownerKeys, IReadOnlyList<string> changeIdKeys)
{
    private const string kSingleAddressSuffix = "/32";

    /// <summary>
    /// Returns one page of the active flows matching the query, ordered by flow id.
    /// </summary>
    /// <param name="query">Selection of the flows, already validated.</param>
    /// <param name="pageSize">Page size.</param>
    /// <param name="offset">Number of flows skipped before the page; null skips none.</param>
    public async Task<ListPage<FlowDetail>> GetFlowsAsync(GetFlowsByFilterQuery query, int pageSize, int? offset)
    {
        ListPage<FlowAccess> page = await LoadFlowPageAsync(query, pageSize, offset);
        if (page.Items.Count == 0)
        {
            return new ListPage<FlowDetail>([], page.HasMore);
        }

        ILookup<long, Rule> rulesByFlow = await LoadRulesAsync(page.Items);
        Dictionary<int, string> protocolNames = await LoadProtocolNamesAsync();
        List<FlowDetail> flows = [.. page.Items.Select(flow => ToFlowDetail(flow, [.. rulesByFlow[flow.Id]], protocolNames))];
        return new ListPage<FlowDetail>(flows, page.HasMore);
    }

    /// <summary>
    /// Builds the Hasura boolean expression on the flow table for a query. The minimum prefix length is not part of it,
    /// see <see cref="MeetsMinimumPrefix"/>.
    /// </summary>
    /// <param name="query">Selection of the flows, already validated.</param>
    public static Dictionary<string, object> BuildFlowWhere(GetFlowsByFilterQuery query)
    {
        Dictionary<string, object> ruleWhere = new()
        {
            ["removed"] = IsNull(),
            ["rule_disabled"] = Compare("_eq", false)
        };
        Dictionary<string, object> flowWhere = new() { ["rules"] = ruleWhere };

        if (query.OwnerId != null)
        {
            ruleWhere["rule_owners"] = new Dictionary<string, object>
            {
                ["owner_mapping_source_id"] = Compare("_eq", (int)OwnerMappingSourceStm.CustomField),
                ["owner_id"] = Compare("_eq", query.OwnerId.Value),
                ["removed"] = IsNull()
            };
        }
        else if (!string.IsNullOrWhiteSpace(query.RuleUid))
        {
            ruleWhere["rule_uid"] = Compare("_eq", query.RuleUid);
        }
        else
        {
            AddIpConditions(flowWhere, query);
        }

        return flowWhere;
    }

    private static void AddIpConditions(Dictionary<string, object> flowWhere, GetFlowsByFilterQuery query)
    {
        if (!GetFlowsByFilterRequestValidator.TryParseIpAddress(query.IpAddress, out IPAddress? ipAddress))
        {
            throw new ArgumentException("The query contains no valid selector.", nameof(query));
        }

        FlowIpFilter filter = query.Filter ?? new FlowIpFilter();
        string singleAddress = ipAddress + kSingleAddressSuffix;
        List<Dictionary<string, object>> matchingSides = [];
        if (filter.InField != FlowIpFilter.kDestination)
        {
            matchingSides.Add(BuildSideContains("access_sources", singleAddress));
        }
        if (filter.InField != FlowIpFilter.kSource)
        {
            matchingSides.Add(BuildSideContains("access_destinations", singleAddress));
        }
        flowWhere["_or"] = matchingSides;

        if (filter.Action != RuleActions.Any)
        {
            flowWhere["allows_traffic"] = Compare("_eq", filter.Action == RuleActions.Accept);
        }
    }

    /// <summary>
    /// Builds the condition that one object of a side contains the address. The members of groups are stored on the side
    /// like single objects.
    /// </summary>
    private static Dictionary<string, object> BuildSideContains(string side, string singleAddress)
    {
        Dictionary<string, object> objectWhere = new()
        {
            ["ip_start"] = Compare("_lte", singleAddress),
            ["ip_end"] = Compare("_gte", singleAddress)
        };
        return new Dictionary<string, object>
        {
            [side] = new Dictionary<string, object> { ["nwobject"] = objectWhere }
        };
    }

    private static Dictionary<string, object> Compare(string comparison, object value)
    {
        return new Dictionary<string, object> { [comparison] = value };
    }

    private static Dictionary<string, object> IsNull()
    {
        return Compare("_is_null", true);
    }

    private async Task<ListPage<FlowAccess>> LoadFlowPageAsync(GetFlowsByFilterQuery query, int pageSize, int? offset)
    {
        Dictionary<string, object> where = BuildFlowWhere(query);
        int minPrefixLength = string.IsNullOrWhiteSpace(query.IpAddress) ? 0 : query.Filter?.MinPrefixLength ?? 0;
        if (minPrefixLength == 0)
        {
            Dictionary<string, object> pagingVariables = new() { ["where"] = where };
            ListPaging.AddLookaheadPagingVariables(pagingVariables, pageSize, offset);
            return ListPage<FlowAccess>.FromLookahead(await LoadFlowsAsync(FlowQueries.getFlowAccessesByFilter, pagingVariables), pageSize);
        }

        // the database cannot compare prefix lengths of ranges, so the page is cut from the ids of the matching flows
        List<FlowAccess> candidates = await LoadFlowsAsync(FlowQueries.getFlowAccessAddressRanges, new() { ["where"] = where });
        NetworkObjectRangeAnalyzer rangeAnalyzer = new();
        IEnumerable<long> matchingFlowIds = candidates.Where(flow => MeetsMinimumPrefix(flow, minPrefixLength, rangeAnalyzer)).Select(flow => flow.Id);
        ListPage<long> idPage = ListPage<long>.FromOrderedItems(matchingFlowIds, pageSize, offset);
        if (idPage.Items.Count == 0)
        {
            return new ListPage<FlowAccess>([], idPage.HasMore);
        }

        Dictionary<string, object> idWhere = new() { ["access_id"] = Compare("_in", idPage.Items) };
        return new ListPage<FlowAccess>(await LoadFlowsAsync(FlowQueries.getFlowAccessesByFilter, new() { ["where"] = idWhere }), idPage.HasMore);
    }

    /// <summary>
    /// Tells whether every IPv4 object in source and destination has at least the prefix length.
    /// </summary>
    private static bool MeetsMinimumPrefix(FlowAccess flow, int minPrefixLength, NetworkObjectRangeAnalyzer rangeAnalyzer)
    {
        IEnumerable<FlowNwObject> flowObjects = (flow.Sources ?? []).Select(source => source.NwObject)
            .Concat((flow.Destinations ?? []).Select(destination => destination.NwObject));
        return rangeAnalyzer.MeetsMinimumPrefix(minPrefixLength, flowObjects.Select(ToNetworkObject));
    }

    private async Task<List<FlowAccess>> LoadFlowsAsync(string query, Dictionary<string, object> variables)
    {
        return await apiConnection.SendQueryAsync<List<FlowAccess>>(query, variables) ?? [];
    }

    /// <summary>
    /// Loads the rules of the flows with one query, as the rule table has no index on the flow id a nested query needs.
    /// </summary>
    private async Task<ILookup<long, Rule>> LoadRulesAsync(List<FlowAccess> flows)
    {
        List<long> flowAccessIds = [.. flows.Select(flow => flow.Id)];
        List<Rule> rules = await apiConnection.SendQueryAsync<List<Rule>>(FlowQueries.getActiveRulesOfFlowAccesses, new { flowAccessIds }) ?? [];
        return rules.Where(rule => rule.FlowAccessId != null).ToLookup(rule => rule.FlowAccessId.GetValueOrDefault());
    }

    private async Task<Dictionary<int, string>> LoadProtocolNamesAsync()
    {
        List<IpProtocol> protocols = await apiConnection.SendQueryAsync<List<IpProtocol>>(StmQueries.getIpProtocols) ?? [];
        return protocols.ToDictionary(protocol => protocol.Id, protocol => protocol.Name);
    }

    private FlowDetail ToFlowDetail(FlowAccess flow, List<Rule> rules, Dictionary<int, string> protocolNames)
    {
        List<NetworkObject> sources = [.. (flow.Sources ?? []).Select(source => ToNetworkObject(source.NwObject))];
        List<NetworkObject> destinations = [.. (flow.Destinations ?? []).Select(destination => ToNetworkObject(destination.NwObject))];
        List<NetworkService> services = [.. (flow.Services ?? []).Select(service => ToNetworkService(service.SvcObject, protocolNames))];
        List<FlowSvcGroup> serviceGroups = [.. (flow.ServiceGroups ?? []).Select(group => group.SvcGroup)];
        HashSet<long> groupedServiceIds = [.. serviceGroups.SelectMany(group => group.SvcGroupMembers).Select(member => member.SvcObjectId)];

        return new FlowDetail
        {
            FlowId = flow.Id,
            Source = [.. sources.Select(ToNetworkObjectCopy)],
            SourceShort = DisplayNetworkSide((flow.SourceGroups ?? []).Select(group => group.NwGroup), sources),
            Destination = [.. destinations.Select(ToNetworkObjectCopy)],
            DestinationShort = DisplayNetworkSide((flow.DestinationGroups ?? []).Select(group => group.NwGroup), destinations),
            Service = [.. services.Select(ToServiceObject)],
            ServiceShort = JoinLines(serviceGroups.Select(group => group.Name), services
                .Where(service => !groupedServiceIds.Contains(service.Id))
                .Select(service => DisplayBase.DisplayService(service, false).ToString())),
            Time = [.. (flow.TimeObjects ?? []).Select(timeObject => ToFlowPeriod(timeObject.TimeObject))],
            Action = flow.AllowsTraffic ? RuleActions.Accept : RuleActions.Deny,
            CreationDate = ToIso(rules.Min(rule => rule.CreatedImport?.StartTime)),
            LastHitDate = ToIso(rules.Max(rule => rule.Metadata.LastHit)),
            Rules = [.. rules.Take(FlowDetail.kMaxRulesPerFlow).Select(ToFlowRuleDetail)],
            RulesTruncated = rules.Count > FlowDetail.kMaxRulesPerFlow
        };
    }

    private FlowRuleDetail ToFlowRuleDetail(Rule rule)
    {
        return new FlowRuleDetail
        {
            Uid = rule.Uid,
            Manager = rule.MgmtId.ToString(CultureInfo.InvariantCulture),
            Name = NullIfEmpty(rule.Name),
            Comment = NullIfEmpty(rule.Comment),
            CreationDate = ToIso(rule.CreatedImport?.StartTime),
            LastHitDate = ToIso(rule.Metadata.LastHit),
            OwnerInformation = RuleFieldSourceResolver.ResolveOwnerInformation(rule, ownerKeys),
            AdditionalInformation = RuleFieldSourceResolver.ResolveAdditionalInformation(rule, changeIdKeys)
        };
    }

    /// <summary>
    /// Converts a flow object to the network object the display helpers and the range analysis work with. An object
    /// without address, e.g. an FQDN, has no type, as the flow data does not tell what it is.
    /// </summary>
    private static NetworkObject ToNetworkObject(FlowNwObject flowObject)
    {
        string ipStart = flowObject.IpStart ?? string.Empty;
        string ipEnd = flowObject.IpEnd ?? string.Empty;
        string type = ipStart.Length == 0 ? string.Empty : IpOperations.GetObjectType(ipStart, ipEnd);
        return new NetworkObject
        {
            Id = flowObject.Id,
            Name = flowObject.Name ?? string.Empty,
            IP = ipStart,
            IpEnd = ipEnd,
            Type = new NetworkObjectType { Name = type }
        };
    }

    private static NetworkObjectCopy ToNetworkObjectCopy(NetworkObject networkObject)
    {
        return new NetworkObjectCopy
        {
            Name = networkObject.Name,
            Type = NullIfEmpty(networkObject.Type.Name),
            Ip = DisplayBase.DisplayIp(networkObject.IP ?? string.Empty, networkObject.IpEnd ?? string.Empty)
        };
    }

    /// <summary>
    /// Converts a flow service to the service the display helpers work with. The canonical ANY service has no protocol.
    /// </summary>
    private static NetworkService ToNetworkService(FlowSvcObject flowService, Dictionary<int, string> protocolNames)
    {
        string? protocolName = protocolNames.GetValueOrDefault(flowService.ProtoId)
            ?? (flowService.ProtoId > 0 ? flowService.ProtoId.ToString(CultureInfo.InvariantCulture) : null);
        return new NetworkService
        {
            Id = flowService.Id,
            Name = flowService.Name,
            DestinationPort = flowService.PortStart,
            DestinationPortEnd = flowService.PortEnd,
            Protocol = protocolName == null ? null : new NetworkProtocol { Id = flowService.ProtoId, Name = protocolName }
        };
    }

    private static ServiceObject ToServiceObject(NetworkService service)
    {
        return new ServiceObject
        {
            Name = service.Name,
            Protocol = service.Protocol?.Name ?? string.Empty,
            Port = service.DestinationPort ?? RuleController.kNoPort,
            PortEnd = RuleController.NormalizePortEnd(service.DestinationPort, service.DestinationPortEnd)
        };
    }

    private static FlowPeriod ToFlowPeriod(FlowTimeObject timeObject)
    {
        return new FlowPeriod { Name = timeObject.Name, StartTime = ToIso(timeObject.StartTime), EndTime = ToIso(timeObject.EndTime) };
    }

    /// <summary>
    /// Returns the groups of a side and the objects that are in none of them. The flow data stores the members of a group
    /// like single objects, so an object used both ways is only shown as part of its group.
    /// </summary>
    private static string DisplayNetworkSide(IEnumerable<FlowNwGroup> groups, List<NetworkObject> networkObjects)
    {
        List<FlowNwGroup> sideGroups = [.. groups];
        HashSet<long> groupedObjectIds = [.. sideGroups.SelectMany(group => group.NwGroupMembers).Select(member => member.NwObjectId)];
        IEnumerable<string> singleObjects = networkObjects
            .Where(networkObject => !groupedObjectIds.Contains(networkObject.Id))
            .Select(DisplayBase.DisplayIpWithName);
        return JoinLines(sideGroups.Select(group => group.Name), singleObjects);
    }

    private static string JoinLines(IEnumerable<string> groupNames, IEnumerable<string> singleObjects)
    {
        return string.Join(Environment.NewLine, groupNames.Concat(singleObjects));
    }

    private static string? ToIso(DateTime? instant)
    {
        return instant is DateTime value ? FwoTime.Iso(value) : null;
    }

    private static string? NullIfEmpty(string? value)
    {
        return string.IsNullOrEmpty(value) ? null : value;
    }
}
