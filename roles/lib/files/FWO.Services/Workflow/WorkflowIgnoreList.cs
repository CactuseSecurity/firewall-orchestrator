using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.DeviceSpecificSettings;
using FWO.Logging;

namespace FWO.Services.Workflow
{
    /// <summary>
    /// The managements and gateways left out of all workflows by the device specific setting ignoreInWorkflows: the one
    /// shared check of the request task selection, the path analysis, the implementation task creation and the modelling.
    /// </summary>
    /// <remarks>
    /// A management is ignored by its own effective value, a gateway by the effective value at gateway level, which it
    /// inherits from its management unless it is overridden there. The values are read with the rights of the caller:
    /// the workflow and variance analysis roles may read this setting, the middleware server reads all settings.
    /// </remarks>
    public sealed class WorkflowIgnoreList
    {
        private const string kLogTitle = "Ignore in workflows";

        private readonly HashSet<int> ignoredManagementIds;
        private readonly HashSet<int> ignoredGatewayIds;

        /// <summary>A list that ignores nothing; also the result when the settings cannot be read.</summary>
        public static WorkflowIgnoreList None { get; } = new([], []);

        /// <summary>Creates a list of ignored managements and gateways.</summary>
        /// <param name="ignoredManagementIds">Ids of the managements left out of all workflows.</param>
        /// <param name="ignoredGatewayIds">Ids of the gateways left out of all workflows.</param>
        public WorkflowIgnoreList(IEnumerable<int> ignoredManagementIds, IEnumerable<int> ignoredGatewayIds)
        {
            this.ignoredManagementIds = [.. ignoredManagementIds];
            this.ignoredGatewayIds = [.. ignoredGatewayIds];
        }

        /// <summary>Ids of the managements left out of all workflows.</summary>
        public IReadOnlySet<int> IgnoredManagementIds => ignoredManagementIds;

        /// <summary>Ids of the gateways left out of all workflows.</summary>
        public IReadOnlySet<int> IgnoredGatewayIds => ignoredGatewayIds;

        /// <summary>Whether a management is left out of all workflows; false without management.</summary>
        public bool IsManagementIgnored(int? managementId)
        {
            return managementId is int id && ignoredManagementIds.Contains(id);
        }

        /// <summary>Whether a gateway is left out of all workflows; false without gateway.</summary>
        public bool IsGatewayIgnored(int? gatewayId)
        {
            return gatewayId is int id && ignoredGatewayIds.Contains(id);
        }

        /// <summary>Returns the gateways that take part in workflows, in their order.</summary>
        /// <param name="gateways">Gateways to filter.</param>
        /// <param name="keptIds">Gateways kept even if ignored, e.g. those already selected in an open task.</param>
        public List<Device> WithoutIgnoredGateways(IEnumerable<Device> gateways, IEnumerable<int>? keptIds = null)
        {
            HashSet<int> kept = [.. keptIds ?? []];
            return [.. gateways.Where(gateway => !IsGatewayIgnored(gateway.Id) || kept.Contains(gateway.Id))];
        }

        /// <summary>Returns the managements that take part in workflows, in their order.</summary>
        /// <param name="managements">Managements to filter.</param>
        /// <param name="keptIds">Managements kept even if ignored, e.g. the one already selected in an open task.</param>
        public List<Management> WithoutIgnoredManagements(IEnumerable<Management> managements, IEnumerable<int>? keptIds = null)
        {
            HashSet<int> kept = [.. keptIds ?? []];
            return [.. managements.Where(management => !IsManagementIgnored(management.Id) || kept.Contains(management.Id))];
        }

        /// <summary>Whether the setting leaves a level out of all workflows.</summary>
        /// <param name="settings">Effective settings of a management or gateway.</param>
        public static bool IsIgnored(GlobalDeviceSpecificSettings settings)
        {
            ArgumentNullException.ThrowIfNull(settings);
            return settings.IgnoreInWorkflows;
        }

        /// <summary>
        /// Resolves the setting of all managements and gateways the caller may see, with one query for the devices, one
        /// for the managements and one for the settings.
        /// </summary>
        /// <param name="apiConnection">Connection with the rights of the caller.</param>
        /// <returns>The ignored managements and gateways; <see cref="None"/> if they cannot be read.</returns>
        public static async Task<WorkflowIgnoreList> LoadAll(ApiConnection apiConnection)
        {
            try
            {
                List<Device> gateways = await apiConnection.SendQueryAsync<List<Device>>(DeviceQueries.getDeviceDetails) ?? [];
                List<Management> managements = await apiConnection.SendQueryAsync<List<Management>>(DeviceQueries.getManagementHierarchy) ?? [];
                return await Load(apiConnection, gateways, managements);
            }
            catch (Exception exception)
            {
                Log.WriteWarning(kLogTitle, $"The managements and gateways ignored in workflows could not be loaded, none is ignored: {exception.Message}");
                return None;
            }
        }

        /// <summary>
        /// Resolves the setting of the given gateways and managements with one settings query. The managements of the
        /// gateways are resolved as well, even if they are not given.
        /// </summary>
        /// <param name="apiConnection">Connection with the rights of the caller.</param>
        /// <param name="gateways">Gateways with their management and its device type, as loaded with the device details.</param>
        /// <param name="managements">Managements with their device type.</param>
        /// <returns>The ignored managements and gateways; <see cref="None"/> if they cannot be read.</returns>
        public static async Task<WorkflowIgnoreList> Load(ApiConnection apiConnection, IReadOnlyCollection<Device> gateways,
            IReadOnlyCollection<Management> managements)
        {
            try
            {
                List<Device> placedGateways = [.. gateways.Where(gateway => gateway.Management.Id > 0).DistinctBy(gateway => gateway.Id)];
                List<Management> allManagements = [.. managements.Concat(placedGateways.Select(gateway => gateway.Management))
                    .Where(management => management.Id > 0)
                    .DistinctBy(management => management.Id)];
                if (placedGateways.Count == 0 && allManagements.Count == 0)
                {
                    return None;
                }
                List<DeviceSpecificScopePath> paths = [.. allManagements.Select(DeviceSpecificScopePath.ForManagement),
                    .. placedGateways.Select(gateway => DeviceSpecificScopePath.ForGateway(gateway.Management, gateway))];
                List<GlobalDeviceSpecificSettings> settings = await new DeviceSpecificSettingsManager(apiConnection).LoadEffectiveSettingsAsync(paths);
                return FromSettings(allManagements, placedGateways, settings);
            }
            catch (Exception exception)
            {
                Log.WriteWarning(kLogTitle, $"The managements and gateways ignored in workflows could not be loaded, none is ignored: {exception.Message}");
                return None;
            }
        }

        /// <summary>
        /// Builds the list from settings resolved in the order of the managements, followed by the gateways.
        /// </summary>
        private static WorkflowIgnoreList FromSettings(List<Management> managements, List<Device> gateways, List<GlobalDeviceSpecificSettings> settings)
        {
            List<int> managementIds = [];
            List<int> gatewayIds = [];
            for (int index = 0; index < settings.Count; index++)
            {
                if (!IsIgnored(settings[index]))
                {
                    continue;
                }
                if (index < managements.Count)
                {
                    managementIds.Add(managements[index].Id);
                }
                else if (index - managements.Count < gateways.Count)
                {
                    gatewayIds.Add(gateways[index - managements.Count].Id);
                }
            }
            return new(managementIds, gatewayIds);
        }
    }
}
