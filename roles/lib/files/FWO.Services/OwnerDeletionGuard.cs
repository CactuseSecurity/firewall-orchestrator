using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Config.Api;
using FWO.Data;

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
        /// <summary>
        /// Reads from the database why an owner cannot be deleted.
        /// </summary>
        /// <param name="owner">The owner to delete.</param>
        /// <returns>The localized reason, null if the owner may be deleted.</returns>
        public async Task<string?> GetBlockingReason(FwoOwner owner)
        {
            List<string> deviceTypes = await new DeviceSpecificSettingsManager(apiConnection).GetLevelsUsingDefaultOwnerAsync(owner.Id);
            if (deviceTypes.Count > 0)
            {
                return $"{userConfig.GetText("E5135")} ({owner.Name}: {string.Join(", ", deviceTypes)})";
            }
            List<FwoOwner> owners = await apiConnection.SendQueryAsync<List<FwoOwner>>(OwnerQueries.getOwnerReferences);
            bool isDefaultRuleOwner = owners.Exists(current => current.Id == owner.Id && current.IsDefault);
            return isDefaultRuleOwner ? $"{userConfig.GetText("E5136")} ({owner.Name})" : null;
        }
    }
}
