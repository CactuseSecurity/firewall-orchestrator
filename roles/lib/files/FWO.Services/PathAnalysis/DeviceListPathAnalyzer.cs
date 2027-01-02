using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Data;
using FWO.NetworkTopology;

namespace FWO.Services.PathAnalysis
{
    /// <summary>
    /// Selects devices without analysing the path: every known gateway (for each device), or only the first one
    /// (first device (if available)), of the requested managements if the request names any. Sources and destinations
    /// of the request are ignored.
    /// </summary>
    public sealed class DeviceListPathAnalyzer(ApiConnection apiConnection, bool onlyFirstDevice) : IPathAnalyzer
    {
        /// <summary>The devices are selected without a path, so the addresses are not needed.</summary>
        public bool UsesAddresses => false;

        /// <summary>
        /// Returns every gateway of the requested managements, or of all managements, in the order of the device query,
        /// or only the first one. Empty when no such gateway exists.
        /// </summary>
        public async Task<PathAnalysisResult> AnalyzeAsync(PathAnalysisRequest request)
        {
            List<Device> devices = await apiConnection.SendQueryAsync<List<Device>>(DeviceQueries.getDeviceDetails) ?? [];
            IReadOnlySet<int>? managementIds = request.ManagementIds;
            List<Device> candidates = managementIds == null
                ? devices
                : [.. devices.Where(device => managementIds.Contains(device.Management.Id))];
            IEnumerable<Device> selectedDevices = onlyFirstDevice ? candidates.Take(1) : candidates;
            return new PathAnalysisResult
            {
                AlgorithmId = onlyFirstDevice ? GlobalConst.kPathAnalysisAlgorithmFirstDevice : GlobalConst.kPathAnalysisAlgorithmForEachDevice,
                Devices = [.. selectedDevices.Select(device => new PathDevice { Id = device.Id, Name = device.Name ?? "" })]
            };
        }
    }
}
