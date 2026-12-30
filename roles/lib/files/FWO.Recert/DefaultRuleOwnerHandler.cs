using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Config.Api;
using FWO.Data;
using FWO.Logging;

namespace FWO.Recert
{
    /// <summary>
    /// Reads and changes the default owner of the firewall rules without owner (owner.is_default). The recertification
    /// functions of the database assign these rules to it in addition to its own rules.
    /// </summary>
    /// <param name="apiConnection">API connection used for all queries.</param>
    /// <param name="userConfig">Configuration of the acting user, named in the audit log.</param>
    public class DefaultRuleOwnerHandler(ApiConnection apiConnection, UserConfig userConfig)
    {
        private const string kLogMessageTitle = "Default owner of firewall rules";

        /// <summary>
        /// Loads the owners that can be the default owner: all active ones and the current default owner, even if it was
        /// deactivated in the meantime.
        /// </summary>
        /// <returns>The selectable owners, sorted by name.</returns>
        public async Task<List<FwoOwner>> LoadSelectableOwners()
        {
            List<FwoOwner> owners = await apiConnection.SendQueryAsync<List<FwoOwner>>(OwnerQueries.getOwnerReferences);
            return [.. owners.Where(owner => owner.Active || owner.IsDefault)];
        }

        /// <summary>
        /// Makes an owner the default owner. The open recertifications change with their next recalculation.
        /// </summary>
        /// <param name="newDefault">The new default owner.</param>
        /// <param name="previousDefault">The current default owner, null if there is none.</param>
        /// <exception cref="InvalidOperationException">The owner does not exist any more. The previous default owner is kept.</exception>
        public async Task SetDefaultOwner(FwoOwner newDefault, FwoOwner? previousDefault)
        {
            if (!await StoreDefaultOwner(newDefault.Id))
            {
                if (previousDefault != null)
                {
                    await StoreDefaultOwner(previousDefault.Id);
                }
                throw new InvalidOperationException($"Owner {newDefault.Name} (id={newDefault.Id}) does not exist any more.");
            }
            string previousName = previousDefault == null ? "none" : $"{previousDefault.Name} (id={previousDefault.Id})";
            Log.WriteAudit(kLogMessageTitle, $"Changed from {previousName} to {newDefault.Name} (id={newDefault.Id})",
                userConfig.User.Name, userConfig.User.Dn);
        }

        private async Task<bool> StoreDefaultOwner(int ownerId)
        {
            List<ReturnId> results = await apiConnection.SendQueryAsync<List<ReturnId>>(OwnerQueries.setDefaultOwner, new { id = ownerId });
            // the first update resets the previous default owner, the second one sets the new one
            return results.LastOrDefault()?.AffectedRows > 0;
        }
    }
}
