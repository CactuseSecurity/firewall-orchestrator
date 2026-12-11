using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Data;
using FWO.Services.PathAnalysis;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Tests the device list path analyzers (for each device, first device (if available)).
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class DeviceListPathAnalyzerTest
    {
        private static readonly List<int> kAllDeviceIds = [3, 5, 7];
        private static readonly List<int> kFirstDeviceId = [3];
        private static readonly List<Device> kNoDevices = [];
        private const int kFirstManagementId = 1;
        private const int kSecondManagementId = 2;
        private const int kManagementWithoutGatewaysId = 4;
        private static readonly HashSet<int> kSecondManagement = [kSecondManagementId];
        private static readonly HashSet<int> kManagementWithoutGateways = [kManagementWithoutGatewaysId];
        private static readonly List<int> kSecondManagementDeviceIds = [5, 7];
        private static readonly List<int> kFirstOfSecondManagementDeviceId = [5];

        [Test]
        public async Task ForEachDevice_ReturnsEveryGatewayInQueryOrder()
        {
            PathAnalysisResult result = await new DeviceListPathAnalyzer(new DeviceApiConnection(CreateDevices()), false)
                .AnalyzeAsync(new PathAnalysisRequest());

            Assert.Multiple(() =>
            {
                Assert.That(result.Devices.Select(device => device.Id), Is.EqualTo(kAllDeviceIds));
                Assert.That(result.Devices[0].Name, Is.EqualTo("fw-3"));
                Assert.That(result.AlgorithmId, Is.EqualTo(GlobalConst.kPathAnalysisAlgorithmForEachDevice));
            });
        }

        [Test]
        public async Task FirstDevice_ReturnsOnlyTheFirstGateway()
        {
            PathAnalysisResult result = await new DeviceListPathAnalyzer(new DeviceApiConnection(CreateDevices()), true)
                .AnalyzeAsync(new PathAnalysisRequest());

            Assert.Multiple(() =>
            {
                Assert.That(result.Devices.Select(device => device.Id), Is.EqualTo(kFirstDeviceId));
                Assert.That(result.AlgorithmId, Is.EqualTo(GlobalConst.kPathAnalysisAlgorithmFirstDevice));
            });
        }

        [Test]
        public async Task FirstDevice_WithoutGateways_ReturnsNoDevice()
        {
            PathAnalysisResult result = await new DeviceListPathAnalyzer(new DeviceApiConnection(kNoDevices), true)
                .AnalyzeAsync(new PathAnalysisRequest());

            Assert.That(result.Devices, Is.Empty);
        }

        [Test]
        public async Task ForEachDevice_WithManagements_ReturnsOnlyTheirGateways()
        {
            PathAnalysisResult result = await new DeviceListPathAnalyzer(new DeviceApiConnection(CreateDevicesOfTwoManagements()), false)
                .AnalyzeAsync(new PathAnalysisRequest { ManagementIds = kSecondManagement });

            Assert.That(result.Devices.Select(device => device.Id), Is.EqualTo(kSecondManagementDeviceIds));
        }

        /// <summary>
        /// The first gateway of another management, e.g. a Guardicore dummy gateway, is not taken for a request task of
        /// a Check Point management: the first gateway of the requested managements is.
        /// </summary>
        [Test]
        public async Task FirstDevice_WithManagements_ReturnsTheFirstGatewayOfThem()
        {
            PathAnalysisResult result = await new DeviceListPathAnalyzer(new DeviceApiConnection(CreateDevicesOfTwoManagements()), true)
                .AnalyzeAsync(new PathAnalysisRequest { ManagementIds = kSecondManagement });

            Assert.That(result.Devices.Select(device => device.Id), Is.EqualTo(kFirstOfSecondManagementDeviceId));
        }

        [Test]
        public async Task FirstDevice_WithManagementsWithoutGateways_ReturnsNoDevice()
        {
            PathAnalysisResult result = await new DeviceListPathAnalyzer(new DeviceApiConnection(CreateDevicesOfTwoManagements()), true)
                .AnalyzeAsync(new PathAnalysisRequest { ManagementIds = kManagementWithoutGateways });

            Assert.That(result.Devices, Is.Empty);
        }

        private static List<Device> CreateDevices()
        {
            return [.. kAllDeviceIds.Select(id => new Device { Id = id, Name = $"fw-{id}" })];
        }

        /// <summary>Gateway 3 of the first management, gateways 5 and 7 of the second one.</summary>
        private static List<Device> CreateDevicesOfTwoManagements()
        {
            List<Device> devices = CreateDevices();
            foreach (Device device in devices)
            {
                device.Management = new Management { Id = device.Id == kAllDeviceIds[0] ? kFirstManagementId : kSecondManagementId };
            }
            return devices;
        }

        private sealed class DeviceApiConnection(List<Device> devices) : SimulatedApiConnection
        {
            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null,
                string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                if (query == DeviceQueries.getDeviceDetails)
                {
                    return Task.FromResult((QueryResponseType)(object)devices);
                }
                throw new NotImplementedException();
            }
        }
    }
}
