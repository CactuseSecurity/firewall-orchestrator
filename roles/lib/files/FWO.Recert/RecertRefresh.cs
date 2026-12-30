using System.Diagnostics;
using FWO.Data;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Logging;

namespace FWO.Recert
{
    public static class RecertRefresh
    {
        /// <summary>
        /// Recalculates the open recertifications of all owners.
        /// </summary>
        /// <param name="apiConnection">API connection used for all queries.</param>
        /// <param name="cancellationToken">Only checked before the open recertifications are cleared, so a started refresh always completes for all owners.</param>
        /// <returns>True if the refresh failed.</returns>
        public static async Task<bool> RecalcRecerts(ApiConnection apiConnection, CancellationToken cancellationToken = default)
        {
            Stopwatch watch = new();

            try
            {
                watch.Start();
                cancellationToken.ThrowIfCancellationRequested();
                List<FwoOwner> owners = await apiConnection.SendQueryAsync<List<FwoOwner>>(OwnerQueries.getOwners);
                WarnAboutDefaultOwner(owners);
                List<Management> managements = await apiConnection.SendQueryAsync<List<Management>>(DeviceQueries.getManagementDetailsWithoutSecrets);
                // last checkpoint: after clearing, the open recertifications of every owner have to be rebuilt
                cancellationToken.ThrowIfCancellationRequested();
                ReturnId[]? returnIds = (await apiConnection.SendQueryAsync<ReturnIdWrapper>(RecertQueries.clearOpenRecerts)).ReturnIds;
                Log.WriteDebug("Delete open recerts", $"deleted Ids: {(returnIds != null ? string.Join(",", Array.ConvertAll(returnIds, Id => Id.DeletedIdLong)) : "")}");
                OwnerRefresh? refreshResult = (await apiConnection.SendQueryAsync<List<OwnerRefresh>>(RecertQueries.refreshViewRuleWithOwner)).FirstOrDefault();
                if (refreshResult == null || refreshResult.GetStatus() != "Materialized view refreshed successfully")
                {
                    string status = refreshResult?.GetStatus() ?? "No refresh result returned";
                    Log.WriteError("Refresh materialized view view_rule_with_owner", $"refresh failed: {status}");
                    return true;
                }
                watch.Stop();
                Log.WriteDebug("Refresh materialized view view_rule_with_owner", $"refresh took {(watch.ElapsedMilliseconds / 1000.0).ToString("0.00")} seconds");

                foreach (FwoOwner owner in owners)
                {
                    await RecalcRecertsOfOwner(owner, managements, apiConnection);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                Log.WriteError("Refresh recertification data", "Recertification refresh failed unexpectedly.", exception);
                return true;
            }
            return false;
        }

        /// <summary>
        /// Nobody is notified if the rules without owner cannot be recertified, so at least the log says so.
        /// </summary>
        private static void WarnAboutDefaultOwner(List<FwoOwner> owners)
        {
            FwoOwner? defaultOwner = owners.Find(owner => owner.IsDefault);
            if (defaultOwner == null)
            {
                Log.WriteWarning("Refresh Recertification", "There is no default owner, so the rules without owner get no recertification.");
            }
            else if (!defaultOwner.Active)
            {
                Log.WriteWarning("Refresh Recertification", $"The default owner {defaultOwner.Name} (id={defaultOwner.Id}) of the rules without owner is inactive.");
            }
        }

        private static async Task RecalcRecertsOfOwner(FwoOwner owner, List<Management> managements, ApiConnection apiConnection)
        {
            Stopwatch watch = new();
            watch.Start();

            foreach (Management mgm in managements)
            {
                List<RecertificationBase> currentRecerts =
                    await apiConnection.SendQueryAsync<List<RecertificationBase>>(RecertQueries.getOpenRecertsForOwners, new { ownerId = owner.Id, mgmId = mgm.Id });

                if (currentRecerts.Count > 0)
                {
                    await apiConnection.SendQueryAsync<ReturnIdWrapper>(RecertQueries.addRecertEntries, new { recerts = currentRecerts });
                }
            }

            watch.Stop();
            Log.WriteDebug("Refresh Recertification", $"refresh for owner {owner.Name} took {(watch.ElapsedMilliseconds / 1000.0).ToString("0.00")} seconds");
        }
    }
}
