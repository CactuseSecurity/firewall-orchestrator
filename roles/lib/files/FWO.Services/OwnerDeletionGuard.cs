using System.Globalization;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Config.Api;
using FWO.Config.Api.Data;
using FWO.Data;
using FWO.Logging;

namespace FWO.Services
{
    /// <summary>
    /// Decides whether an owner may be deleted. The rules and config items without owner would lose their default owner, which
    /// the database cannot prevent.
    /// </summary>
    /// <param name="apiConnection">API connection used for all queries.</param>
    /// <param name="userConfig">Configuration of the acting user, used for the texts.</param>
    public class OwnerDeletionGuard(ApiConnection apiConnection, UserConfig userConfig)
    {
        private const string kAuditTitle = "Owner Deletion";

        /// <summary>
        /// Reads from the database why an owner cannot be deleted. If nothing prevents it, the owner is removed as default
        /// owner of device types without managements: the settings page does not show these device types, so nobody could
        /// select another owner there.
        /// </summary>
        /// <param name="owner">The owner to delete.</param>
        /// <returns>The localized reason, null if the owner may be deleted.</returns>
        public async Task<string?> PrepareDeletion(FwoOwner owner)
        {
            DeviceSpecificSettingsManager settingsManager = new(apiConnection);
            List<DeviceSpecificConfigNodeData> deviceTypes = await settingsManager.GetNodesUsingDefaultOwnerAsync(owner.Id);
            List<string> usedDeviceTypes = await GetNamesOfUsedDeviceTypes(deviceTypes);
            if (usedDeviceTypes.Count > 0)
            {
                return $"{userConfig.GetText("E5135")} ({owner.Name}: {string.Join(", ", usedDeviceTypes)})";
            }

            List<FwoOwner> owners = await apiConnection.SendQueryAsync<List<FwoOwner>>(OwnerQueries.getOwnerReferences);
            if (owners.Exists(current => current.Id == owner.Id && current.IsDefault))
            {
                return $"{userConfig.GetText("E5136")} ({owner.Name})";
            }

            foreach (DeviceSpecificConfigNodeData deviceType in deviceTypes)
            {
                await settingsManager.ClearDefaultOwnerAsync(deviceType.Id);
                Log.WriteAudit(kAuditTitle, $"Removed {owner.Name} (id={owner.Id}) as default owner of the unused device type {deviceType.DisplayName}",
                    userConfig.User.Name, userConfig.User.Dn);
            }
            return null;
        }

        /// <summary>
        /// Names those of the device types that have at least one management.
        /// </summary>
        /// <param name="deviceTypes">Settings nodes of the device types.</param>
        private async Task<List<string>> GetNamesOfUsedDeviceTypes(List<DeviceSpecificConfigNodeData> deviceTypes)
        {
            if (deviceTypes.Count == 0)
            {
                return [];
            }
            List<Management> managements = await apiConnection.SendQueryAsync<List<Management>>(DeviceQueries.getAllManagementNames);
            HashSet<string> usedDeviceTypeIds = [.. managements.Select(management => management.DeviceType.Id.ToString(CultureInfo.InvariantCulture))];
            return [.. deviceTypes.Where(deviceType => usedDeviceTypeIds.Contains(deviceType.ObjectKey)).Select(deviceType => deviceType.DisplayName)];
        }
    }
}
