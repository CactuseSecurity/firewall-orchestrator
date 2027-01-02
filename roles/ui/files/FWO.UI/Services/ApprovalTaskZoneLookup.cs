using FWO.Data.Middleware;
using FWO.Data.Workflow;
using FWO.Logging;
using FWO.Middleware.Client;
using FWO.Services.Workflow;
using NetTools;
using RestSharp;

namespace FWO.Ui.Services;

/// <summary>
/// Holds the zones of the designated zone matrix of the address ranges of a ticket, as the middleware resolved them.
/// The workflow roles may not read the zone matrix itself, so the zones are resolved per range by the middleware.
/// Elements without an address of their own get the zones of the ranges they stand for (see
/// <see cref="RequestElementRanges"/>); for groups only the Flow catalog knows, their members are resolved as well.
/// The resolved catalog group members are also kept with their names, so that the views can expand such groups
/// (see <see cref="ElementMembers"/>); they are resolved independently of the zones, see
/// <see cref="ResolveCatalogGroupMembersAsync"/>, together with the members of Flow catalog service groups (see
/// <see cref="ServiceMembers"/>).
/// </summary>
public sealed class ApprovalTaskZoneLookup
{
    private readonly Dictionary<string, List<string>> zoneNamesByRange = [];
    private readonly Dictionary<string, List<IPAddressRange>> catalogGroupRanges = [];
    private readonly Dictionary<string, List<WfReqElement>> catalogGroupMembers = [];
    private readonly HashSet<string> requestedCatalogGroups = [];
    private readonly Dictionary<string, List<WfReqElement>> catalogServiceGroupMembers = [];
    private readonly HashSet<string> requestedCatalogServiceGroups = [];

    /// <summary>Number of ranges whose zones are known.</summary>
    public int Count => zoneNamesByRange.Count;

    /// <summary>
    /// Stores the zones of a range, replacing earlier ones.
    /// </summary>
    /// <param name="range">The address range.</param>
    /// <param name="zoneNames">Names of the zones the range lies in; empty if it lies in no zone.</param>
    public void Set(IPAddressRange range, IEnumerable<string> zoneNames)
    {
        zoneNamesByRange[RangeKey(range)] = [.. zoneNames.Where(name => !string.IsNullOrWhiteSpace(name)).Distinct()];
    }

    /// <summary>Whether the zones of a range are known.</summary>
    /// <param name="range">The address range.</param>
    public bool Contains(IPAddressRange range) => zoneNamesByRange.ContainsKey(RangeKey(range));

    /// <summary>
    /// Returns the names of the zones a range lies in; empty if it lies in no zone or was not resolved.
    /// </summary>
    /// <param name="range">The address range.</param>
    public IReadOnlyList<string> ZoneNames(IPAddressRange range)
    {
        return zoneNamesByRange.TryGetValue(RangeKey(range), out List<string>? names) ? names : [];
    }

    /// <summary>
    /// Returns the names of the zones of an element: those of its own range, or those of the ranges of the object or
    /// group it stands for. Empty if none of them lies in a zone or was resolved.
    /// </summary>
    /// <param name="element">A source or destination element.</param>
    /// <param name="ticketTasks">All tasks of the ticket.</param>
    public List<string> ZoneNames(WfReqElement element, IReadOnlyCollection<WfReqTask> ticketTasks)
    {
        return [.. RequestElementRanges.ElementRanges(element, ticketTasks, catalogGroupRanges)
            .SelectMany(ZoneNames)
            .Distinct()];
    }

    /// <summary>
    /// Stores the member ranges of a Flow catalog group, replacing earlier ones.
    /// </summary>
    /// <param name="catalogGroupKey">Key of the group, see <see cref="RequestElementRanges.CatalogGroupKey"/>.</param>
    /// <param name="memberRanges">Address ranges of the group's members.</param>
    public void SetCatalogGroup(string catalogGroupKey, IEnumerable<IPAddressRange> memberRanges)
    {
        requestedCatalogGroups.Add(catalogGroupKey);
        catalogGroupRanges[catalogGroupKey] = [.. memberRanges];
        catalogGroupMembers.Remove(catalogGroupKey);
    }

    /// <summary>
    /// Stores the members of a Flow catalog group with their names and addresses, replacing earlier ones.
    /// </summary>
    /// <param name="catalogGroupKey">Key of the group, see <see cref="RequestElementRanges.CatalogGroupKey"/>.</param>
    /// <param name="members">The members, see <see cref="RequestElementRanges.ResolveCatalogGroupMembersAsync"/>.</param>
    public void SetCatalogGroupMembers(string catalogGroupKey, IEnumerable<WfReqElement> members)
    {
        List<WfReqElement> memberList = [.. members];
        requestedCatalogGroups.Add(catalogGroupKey);
        catalogGroupMembers[catalogGroupKey] = memberList;
        catalogGroupRanges[catalogGroupKey] = [.. memberList.Select(member => member.GetIpRange()).OfType<IPAddressRange>()];
    }

    /// <summary>
    /// Returns the elements behind an element as the path analysis resolves them (see
    /// <see cref="RequestElementRanges.ElementMembers"/>), with the resolved members of Flow catalog groups. An element
    /// that cannot be resolved, e.g. a catalog group whose members are not resolved (yet), is kept as it is.
    /// </summary>
    /// <param name="element">A source or destination element.</param>
    /// <param name="ticketTasks">All tasks of the ticket.</param>
    public List<WfReqElement> ElementMembers(WfReqElement element, IReadOnlyCollection<WfReqTask> ticketTasks)
    {
        return RequestElementRanges.ElementMembers(element, ticketTasks, catalogGroupMembers, keepUnresolved: true);
    }

    /// <summary>
    /// Returns the address ranges of the tasks whose zones are not known yet, each once: those of the elements and
    /// those of the members of resolved catalog groups.
    /// </summary>
    /// <param name="tasks">Tasks of the ticket, including object and group tasks.</param>
    public List<IPAddressRange> MissingRanges(IEnumerable<WfReqTask> tasks)
    {
        IEnumerable<IPAddressRange> elementRanges = tasks
            .SelectMany(task => task.Elements)
            .Select(element => element.GetIpRange())
            .OfType<IPAddressRange>();
        return [.. elementRanges
            .Concat(catalogGroupRanges.Values.SelectMany(ranges => ranges))
            .Where(range => !Contains(range))
            .DistinctBy(RangeKey)];
    }

    /// <summary>
    /// Resolves the zones of all ranges of the tasks not known yet through the middleware, in requests of at most
    /// <see cref="ResolveAddressZonesParameters.kMaxAddresses"/> ranges. A failed request is logged, its ranges stay
    /// unknown and show no zone.
    /// </summary>
    /// <param name="middlewareClient">Client of the middleware.</param>
    /// <param name="tasks">Tasks of the ticket, including object and group tasks.</param>
    /// <returns>True if all missing ranges were resolved.</returns>
    public async Task<bool> ResolveMissingAsync(MiddlewareClient middlewareClient, IEnumerable<WfReqTask> tasks)
    {
        List<WfReqTask> ticketTasks = [.. tasks];
        bool success = await ResolveCatalogGroupsAsync(middlewareClient, ticketTasks);
        foreach (IPAddressRange[] chunk in MissingRanges(ticketTasks).Chunk(ResolveAddressZonesParameters.kMaxAddresses))
        {
            success &= await ResolveChunkAsync(middlewareClient, chunk);
        }
        return success;
    }

    /// <summary>
    /// Resolves the members of the Flow catalog network and service groups the ticket's elements, including those of the
    /// implementation tasks, refer to and that were not asked for yet. A group the catalog does not know, or that is not visible in the request module, is not asked
    /// for again, but its members stay unknown, so that the views show it by its name (see <see cref="ElementMembers"/>);
    /// a group the catalog returns without members has none. A failed request is logged and its groups are asked for
    /// again by the next resolution.
    /// </summary>
    /// <param name="middlewareClient">Client of the middleware.</param>
    /// <param name="tasks">Tasks of the ticket, including object and group tasks.</param>
    /// <returns>True if all groups were resolved.</returns>
    public async Task<bool> ResolveCatalogGroupMembersAsync(MiddlewareClient middlewareClient, IEnumerable<WfReqTask> tasks)
    {
        List<WfReqTask> ticketTasks = [.. tasks];
        bool networkGroupsResolved = await ResolveCatalogGroupsAsync(middlewareClient, ticketTasks);
        bool serviceGroupsResolved = await ResolveCatalogServiceGroupsAsync(middlewareClient, ticketTasks);
        return networkGroupsResolved && serviceGroupsResolved;
    }

    /// <summary>
    /// Stores the members of a Flow catalog service group, replacing earlier ones.
    /// </summary>
    /// <param name="catalogGroupKey">Key of the group, see <see cref="RequestElementServices.CatalogGroupKey"/>.</param>
    /// <param name="members">The members, see <see cref="RequestElementServices.ResolveCatalogGroupMembersAsync"/>.</param>
    public void SetCatalogServiceGroupMembers(string catalogGroupKey, IEnumerable<WfReqElement> members)
    {
        requestedCatalogServiceGroups.Add(catalogGroupKey);
        catalogServiceGroupMembers[catalogGroupKey] = [.. members];
    }

    /// <summary>
    /// Returns the services behind a service element (see <see cref="RequestElementServices.ElementMembers"/>), with the
    /// resolved members of Flow catalog service groups. An element that cannot be resolved, e.g. a catalog group whose
    /// members are not resolved (yet), is kept as it is.
    /// </summary>
    /// <param name="element">A service element.</param>
    /// <param name="ticketTasks">All tasks of the ticket.</param>
    public List<WfReqElement> ServiceMembers(WfReqElement element, IReadOnlyCollection<WfReqTask> ticketTasks)
    {
        return RequestElementServices.ElementMembers(element, ticketTasks, catalogServiceGroupMembers, keepUnresolved: true);
    }

    private async Task<bool> ResolveCatalogServiceGroupsAsync(MiddlewareClient middlewareClient, List<WfReqTask> ticketTasks)
    {
        List<WfReqElement> groupElements = [.. RequestElementServices.CatalogGroupReferences(ticketTasks)
            .Concat(ImplementationElements(ticketTasks).Where(element => RequestElementServices.IsCatalogGroupReference(element, ticketTasks)))
            .DistinctBy(RequestElementServices.CatalogGroupKey)
            .Where(element => !requestedCatalogServiceGroups.Contains(RequestElementServices.CatalogGroupKey(element)))];
        if (groupElements.Count == 0)
        {
            return true;
        }

        CatalogGroupRequests requests = new(middlewareClient);
        Dictionary<string, List<WfReqElement>> resolved = await RequestElementServices.ResolveCatalogGroupMembersAsync(groupElements, requests.ResolveAsync);
        if (requests.AnyFailed)
        {
            // keep the groups unasked, so that the next resolution asks for them again
            return false;
        }

        foreach (WfReqElement element in groupElements)
        {
            string key = RequestElementServices.CatalogGroupKey(element);
            if (resolved.TryGetValue(key, out List<WfReqElement>? members))
            {
                SetCatalogServiceGroupMembers(key, members);
            }
            else
            {
                // asked for, but not returned: the catalog does not know the group, so its members stay unknown and the
                // views show the group by its name instead of expanding it to no member
                requestedCatalogServiceGroups.Add(key);
            }
        }
        return true;
    }

    private async Task<bool> ResolveCatalogGroupsAsync(MiddlewareClient middlewareClient, List<WfReqTask> ticketTasks)
    {
        List<WfReqElement> groupElements = [.. RequestElementRanges.CatalogGroupReferences(ticketTasks)
            .Concat(ImplementationElements(ticketTasks).Where(element => RequestElementRanges.IsCatalogGroupReference(element, ticketTasks)))
            .DistinctBy(RequestElementRanges.CatalogGroupKey)
            .Where(element => !requestedCatalogGroups.Contains(RequestElementRanges.CatalogGroupKey(element)))];
        if (groupElements.Count == 0)
        {
            return true;
        }

        CatalogGroupRequests requests = new(middlewareClient);
        Dictionary<string, List<WfReqElement>> resolved = await RequestElementRanges.ResolveCatalogGroupMembersAsync(groupElements, requests.ResolveAsync);
        if (requests.AnyFailed)
        {
            // keep the groups unasked, so that the next resolution asks for them again
            return false;
        }

        foreach (WfReqElement element in groupElements)
        {
            string key = RequestElementRanges.CatalogGroupKey(element);
            if (resolved.TryGetValue(key, out List<WfReqElement>? members))
            {
                SetCatalogGroupMembers(key, members);
            }
            else
            {
                // asked for, but not returned: the catalog does not know the group, so its members stay unknown and the
                // views show the group by its name instead of expanding it to no member
                requestedCatalogGroups.Add(key);
            }
        }
        return true;
    }

    /// <summary>
    /// The elements of the implementation tasks of the request tasks, as the planning views display them (see
    /// <see cref="PlanningImplTaskDisplayLogic.ToRequestElement"/>): a planner may have changed an implementation task
    /// to a catalog group no request task refers to.
    /// </summary>
    private static IEnumerable<WfReqElement> ImplementationElements(IEnumerable<WfReqTask> ticketTasks)
    {
        return ticketTasks
            .SelectMany(task => task.ImplementationTasks)
            .SelectMany(implementationTask => implementationTask.ImplElements)
            .Select(PlanningImplTaskDisplayLogic.ToRequestElement);
    }

    private async Task<bool> ResolveChunkAsync(MiddlewareClient middlewareClient, IPAddressRange[] ranges)
    {
        List<ResolveAddressZonesAddress> addresses = [.. ranges.Select(range => new ResolveAddressZonesAddress
        {
            IpRange = [range.Begin.ToString(), range.End.ToString()]
        })];
        RestResponse<List<AddressZoneResponse>> response = await middlewareClient.ResolveAddressZones(addresses);
        if (!response.IsSuccessful || response.Data == null)
        {
            Log.WriteWarning("Zone Resolution", $"The zones of {ranges.Length} address ranges could not be resolved. " +
                $"Status: {(int)response.StatusCode} {response.StatusDescription}. {response.ErrorMessage}");
            return false;
        }

        ILookup<int, string> zoneNamesByIndex = response.Data.ToLookup(assignment => assignment.AddressIndex, assignment => assignment.ZoneName);
        for (int index = 0; index < ranges.Length; index++)
        {
            Set(ranges[index], zoneNamesByIndex[index]);
        }
        return true;
    }

    private static string RangeKey(IPAddressRange range) => $"{range.Begin}-{range.End}";

    /// <summary>
    /// Sends the requests of one catalog group resolution to the middleware and remembers whether any of them failed.
    /// </summary>
    private sealed class CatalogGroupRequests(MiddlewareClient middlewareClient)
    {
        /// <summary>Whether at least one request failed; its groups then stay unresolved.</summary>
        public bool AnyFailed { get; private set; }

        /// <summary>
        /// Resolves the members of one request of Flow groups.
        /// </summary>
        /// <param name="parameters">The groups of the request.</param>
        /// <returns>The resolved groups; null if the request failed, which is logged.</returns>
        public async Task<FlowGroupResolutionResult?> ResolveAsync(FlowGroupResolutionParameters parameters)
        {
            FlowGroupResolutionResult? result = await MiddlewareFlowGroupResolver.ResolveAsync(middlewareClient, parameters, "Group Resolution");
            AnyFailed |= result == null;
            return result;
        }
    }
}
