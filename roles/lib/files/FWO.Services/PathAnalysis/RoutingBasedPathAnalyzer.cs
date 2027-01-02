using FWO.Data;
using FWO.Data.Middleware;
using FWO.Data.Workflow;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Logging;
using NetTools;


namespace FWO.Services.PathAnalysis
{
    /// <summary>
    /// Finds the devices on the path between a source and a destination from the imported routing and interface
    /// data, using the <c>devices_in_path</c> database function.
    /// </summary>
    /// <remarks>
    /// Only the first address of each source and destination block is analyzed, with one query per distinct pair. A
    /// request task with more such pairs than configured (setting reqPathAnalysisMaxPaths), e.g. between two large
    /// groups, is not analyzed: its result says so instead of listing the devices of only some paths. A path whose query
    /// fails is logged and makes the result incomplete (<see cref="RoutingPathAnalysisOutcome.PathsFailed"/>) instead of
    /// throwing an exception. If the members of a Flow catalog group behind a source or destination cannot be read, no
    /// path is analyzed (<see cref="RoutingPathAnalysisOutcome.GroupsUnresolved"/>). The algorithm has no database id and is not created by
    /// <see cref="PathAnalyzerFactory"/>.
    /// </remarks>
    public static class RoutingBasedPathAnalyzer
    {
        /// <summary>
        /// Analyzes one path and returns the names of the devices on it.
        /// </summary>
        /// <param name="source">Source address, network or range; only its first address is analyzed.</param>
        /// <param name="destination">Destination address, network or range; only its first address is analyzed.</param>
        /// <param name="apiConnection">Connection used to run the path analysis query.</param>
        /// <returns>The device names separated by ", "; empty when no device was found or the analysis failed.</returns>
        public static async Task<string> GetDeviceNamesForSinglePath(string source, string destination, ApiConnection apiConnection)
        {
            List<Device> deviceList = await AnalyzeSinglePath(source, destination, apiConnection) ?? [];

            List<string> devNames = [];
            foreach (Device dev in deviceList)
            {
                devNames.Add(dev.Name ?? "");
            }
            return string.Join(", ", devNames);
        }

        /// <summary>
        /// Analyzes the path from every source to every destination element of a request task and returns the
        /// devices found on any of these paths.
        /// </summary>
        /// <param name="elements">Elements of the request task; only source and destination elements with an IP address
        /// are used, groups are not resolved. Use the overload with the request task to resolve them.</param>
        /// <param name="apiConnection">Connection used to run the path analysis queries.</param>
        /// <param name="maxPathCount">The most distinct pairs of a source and a destination address analyzed, see the
        /// setting reqPathAnalysisMaxPaths; at least 1.</param>
        /// <returns>Each device once, in the order it was first found; incomplete when there are too many paths or the
        /// analysis of a path failed, see <see cref="RoutingPathAnalysisResult.Outcome"/>.</returns>
        public static async Task<RoutingPathAnalysisResult> GetAllDevices(List<WfReqElement> elements, ApiConnection apiConnection,
            int maxPathCount)
        {
            List<string> sources = [];
            List<string> destinations = [];
            foreach (var elem in elements)
            {
                if (elem.Field == ElemFieldType.source.ToString() && elem.Cidr?.Valid == true)
                {
                    sources.Add(elem.Cidr.CidrString);
                }
                else if (elem.Field == ElemFieldType.destination.ToString() && elem.Cidr?.Valid == true)
                {
                    destinations.Add(elem.Cidr.CidrString);
                }
            }
            return await GetAllDevices(sources, destinations, apiConnection, maxPathCount);
        }

        /// <summary>
        /// Analyzes the path from every source to every destination of a request task and returns the devices found on
        /// any of these paths. Elements without an address of their own, e.g. groups, contribute the addresses of the
        /// objects and members they stand for, see <see cref="PathAnalysisRanges"/>.
        /// </summary>
        /// <param name="reqTask">The access task.</param>
        /// <param name="ticketTasks">The tasks of the ticket of the request task.</param>
        /// <param name="apiConnection">Connection used to run the path analysis queries.</param>
        /// <param name="resolveCatalogGroups">Resolves one request of Flow catalog groups; null if no catalog is available.</param>
        /// <param name="maxPathCount">The most distinct pairs of a source and a destination address analyzed, see the
        /// setting reqPathAnalysisMaxPaths; at least 1.</param>
        /// <returns>Each device once, in the order it was first found; incomplete when the members of a catalog group
        /// could not be read, there are too many paths or the analysis of a path failed, see
        /// <see cref="RoutingPathAnalysisResult.Outcome"/>.</returns>
        public static async Task<RoutingPathAnalysisResult> GetAllDevices(WfReqTask reqTask, IEnumerable<WfReqTask> ticketTasks, ApiConnection apiConnection,
            Func<FlowGroupResolutionParameters, Task<FlowGroupResolutionResult?>>? resolveCatalogGroups, int maxPathCount)
        {
            PathAnalysisRanges ranges = await PathAnalysisRanges.Resolve(reqTask, ticketTasks, resolveCatalogGroups);
            return await GetAllDevices(ranges, apiConnection, maxPathCount);
        }

        /// <summary>
        /// Analyzes the path from every source to every destination range and returns the devices found on any of these paths.
        /// </summary>
        /// <param name="ranges">The source and destination ranges; only the first address of each range is analyzed. If
        /// they are not <see cref="PathAnalysisRanges.Complete"/>, no path is analyzed.</param>
        /// <param name="apiConnection">Connection used to run the path analysis queries.</param>
        /// <param name="maxPathCount">The most distinct pairs of a source and a destination address analyzed, see the
        /// setting reqPathAnalysisMaxPaths; at least 1.</param>
        /// <returns>Each device once, in the order it was first found; incomplete when the members of a catalog group
        /// could not be read, there are too many paths or the analysis of a path failed, see
        /// <see cref="RoutingPathAnalysisResult.Outcome"/>.</returns>
        public static async Task<RoutingPathAnalysisResult> GetAllDevices(PathAnalysisRanges ranges, ApiConnection apiConnection,
            int maxPathCount)
        {
            if (!ranges.Complete)
            {
                Log.WriteWarning("Path Analysis", "No path is analyzed: the members of a catalog group could not be read.");
                return RoutingPathAnalysisResult.GroupsUnresolved(Math.Max(1, maxPathCount));
            }
            return await GetAllDevices([.. ranges.Sources.Select(range => range.Begin.ToString())],
                [.. ranges.Destinations.Select(range => range.Begin.ToString())], apiConnection, maxPathCount);
        }

        /// <summary>
        /// Analyzes the path of every pair of a source and a destination, each distinct pair once; none if there are more
        /// than maxPathCount pairs (at least 1). The pairs are counted before any is built or analyzed. A pair whose
        /// analysis fails counts as failed, see <see cref="RoutingPathAnalysisOutcome.PathsFailed"/>.
        /// </summary>
        private static async Task<RoutingPathAnalysisResult> GetAllDevices(List<string> sources, List<string> destinations,
            ApiConnection apiConnection, int maxPathCount)
        {
            int limit = Math.Max(1, maxPathCount);
            List<string> distinctSources = [.. sources.Distinct()];
            List<string> distinctDestinations = [.. destinations.Distinct()];
            long pathCount = (long)distinctSources.Count * distinctDestinations.Count;
            if (pathCount > limit)
            {
                Log.WriteWarning("Path Analysis", $"{pathCount} paths are not analyzed: at most {limit} are configured " +
                    $"({distinctSources.Count} sources, {distinctDestinations.Count} destinations).");
                return RoutingPathAnalysisResult.TooManyPaths(pathCount, limit);
            }

            List<Device> DevList = [];
            long analyzedPathCount = 0;
            try
            {
                foreach ((string source, string destination) in PairAddresses(distinctSources, distinctDestinations))
                {
                    List<Device>? actDevList = await AnalyzeSinglePath(source, destination, apiConnection);
                    if (actDevList == null)
                    {
                        continue;
                    }
                    analyzedPathCount++;
                    foreach (var dev in actDevList)
                    {
                        if (DevList.FirstOrDefault(x => x.Id == dev.Id) == null)
                        {
                            DevList.Add(dev);
                        }
                    }
                }
            }
            catch (Exception e)
            {
                Log.WriteError("Path Analysis", $"error while analysing paths", e);
            }
            long failedPathCount = pathCount - analyzedPathCount;
            return failedPathCount > 0
                ? RoutingPathAnalysisResult.PathsFailed(DevList, pathCount, failedPathCount, limit)
                : RoutingPathAnalysisResult.Complete(DevList, pathCount, limit);
        }

        /// <summary>
        /// Pairs every source with every destination, one pair at a time; the addresses are distinct, so that group
        /// members shared by several groups are paired once.
        /// </summary>
        private static IEnumerable<(string Source, string Destination)> PairAddresses(List<string> sources, List<string> destinations)
        {
            foreach (string source in sources)
            {
                foreach (string destination in destinations)
                {
                    yield return (source, destination);
                }
            }
        }

        /// <summary>
        /// Runs the path analysis query for the first address of the source and of the destination.
        /// </summary>
        /// <returns>The devices on the path; null when an address cannot be parsed or the query fails, so that the path
        /// does not count as analyzed.</returns>
        private static async Task<List<Device>?> AnalyzeSinglePath(string source, string destination, ApiConnection apiConnection)
        {
            List<Device>? DevList = null;
            try
            {
                IPAddressRange routingSource = IPAddressRange.Parse(source);
                IPAddressRange routingDestination = IPAddressRange.Parse(destination);
                // we only want cidr
                try
                {
                    var Variables = new { src = routingSource.Begin.ToString(), dst = routingDestination.Begin.ToString() };
                    DevList = await apiConnection.SendQueryAsync<List<Device>>(PathAnalysisQueries.pathAnalysis, Variables);
                }
                catch (Exception exeption)
                {
                    Log.WriteError("Path Analysis", $"error while analysing path", exeption);
                }
            }
            catch (Exception e)
            {
                Log.WriteError("Path Analysis", $"no valid ip address", e);
            }
            return DevList;
        }
    }
}
