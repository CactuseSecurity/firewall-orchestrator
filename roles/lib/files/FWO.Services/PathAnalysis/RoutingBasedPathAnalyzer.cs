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
    /// Only the first address of each source and destination block is analyzed. Errors are logged and yield an
    /// empty result instead of an exception. The algorithm has no database id and is not created by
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
            List<Device> deviceList = await AnalyzeSinglePath(source, destination, apiConnection);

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
        /// <returns>Each device once, in the order it was first found; empty when the analysis failed.</returns>
        public static async Task<List<Device>> GetAllDevices(List<WfReqElement> elements, ApiConnection apiConnection)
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
            return await GetAllDevices(sources, destinations, apiConnection);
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
        /// <returns>Each device once, in the order it was first found; empty when the analysis failed.</returns>
        public static async Task<List<Device>> GetAllDevices(WfReqTask reqTask, IEnumerable<WfReqTask> ticketTasks, ApiConnection apiConnection,
            Func<FlowGroupResolutionParameters, Task<FlowGroupResolutionResult?>>? resolveCatalogGroups)
        {
            PathAnalysisRanges ranges = await PathAnalysisRanges.Resolve(reqTask, ticketTasks, resolveCatalogGroups);
            return await GetAllDevices(ranges, apiConnection);
        }

        /// <summary>
        /// Analyzes the path from every source to every destination range and returns the devices found on any of these paths.
        /// </summary>
        /// <param name="ranges">The source and destination ranges; only the first address of each range is analyzed.</param>
        /// <param name="apiConnection">Connection used to run the path analysis queries.</param>
        /// <returns>Each device once, in the order it was first found; empty when the analysis failed.</returns>
        public static async Task<List<Device>> GetAllDevices(PathAnalysisRanges ranges, ApiConnection apiConnection)
        {
            return await GetAllDevices([.. ranges.Sources.Select(range => range.Begin.ToString())],
                [.. ranges.Destinations.Select(range => range.Begin.ToString())], apiConnection);
        }

        /// <summary>
        /// Analyzes the path of every pair of a source and a destination, each distinct pair once.
        /// </summary>
        private static async Task<List<Device>> GetAllDevices(List<string> sources, List<string> destinations, ApiConnection apiConnection)
        {
            List<Device> DevList = [];

            try
            {
                foreach (var elemPair in PairAddresses(sources, destinations))
                {
                    List<Device> actDevList = await AnalyzeSinglePath(elemPair.Key, elemPair.Value, apiConnection);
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
            return DevList;
        }

        /// <summary>
        /// Pairs every source with every destination; group members shared by several groups are paired once.
        /// </summary>
        private static List<KeyValuePair<string, string>> PairAddresses(List<string> sources, List<string> destinations)
        {
            List<KeyValuePair<string, string>> elementPairs = [];
            foreach (var src in sources.Distinct())
            {
                foreach (var dst in destinations.Distinct())
                {
                    elementPairs.Add(new KeyValuePair<string, string>(src, dst));
                }
            }
            return elementPairs;
        }

        /// <summary>
        /// Runs the path analysis query for the first address of the source and of the destination.
        /// </summary>
        /// <returns>The devices on the path; empty when an address cannot be parsed or the query fails.</returns>
        private static async Task<List<Device>> AnalyzeSinglePath(string source, string destination, ApiConnection apiConnection)
        {
            List<Device> DevList = [];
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
