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
/// </summary>
public sealed class ApprovalTaskZoneLookup
{
    private readonly Dictionary<string, List<string>> zoneNamesByRange = [];
    private readonly Dictionary<string, List<IPAddressRange>> catalogGroupRanges = [];
    private readonly HashSet<string> requestedCatalogGroups = [];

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
    /// Resolves the members of the Flow catalog groups the ticket's elements refer to and that were not asked for yet.
    /// A group the catalog does not know, or that is not visible in the request module, keeps no ranges.
    /// </summary>
    private async Task<bool> ResolveCatalogGroupsAsync(MiddlewareClient middlewareClient, List<WfReqTask> ticketTasks)
    {
        List<WfReqElement> groupElements = [.. RequestElementRanges.CatalogGroupReferences(ticketTasks)
            .Where(element => !requestedCatalogGroups.Contains(RequestElementRanges.CatalogGroupKey(element)))];
        if (groupElements.Count == 0)
        {
            return true;
        }

        CatalogGroupRequests requests = new(middlewareClient);
        Dictionary<string, List<IPAddressRange>> resolved = await RequestElementRanges.ResolveCatalogGroupsAsync(groupElements, requests.ResolveAsync);
        if (requests.AnyFailed)
        {
            // keep the groups unasked, so that the next resolution asks for them again
            return false;
        }

        foreach (WfReqElement element in groupElements)
        {
            string key = RequestElementRanges.CatalogGroupKey(element);
            SetCatalogGroup(key, resolved.TryGetValue(key, out List<IPAddressRange>? ranges) ? ranges : []);
        }
        return true;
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
            RestResponse<FlowGroupResolutionResult> response = await middlewareClient.ResolveFlowGroupMembers(parameters);
            if (response.IsSuccessful && response.Data != null)
            {
                return response.Data;
            }
            Log.WriteWarning("Zone Resolution", $"The members of {parameters.NetworkGroupIds.Count + parameters.NetworkGroupNames.Count} " +
                $"catalog groups could not be resolved. Status: {(int)response.StatusCode} {response.StatusDescription}. {response.ErrorMessage}");
            AnyFailed = true;
            return null;
        }
    }
}
