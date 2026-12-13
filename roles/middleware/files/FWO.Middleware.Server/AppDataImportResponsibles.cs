using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Data;
using FWO.Data.Modelling;
using FWO.Logging;

namespace FWO.Middleware.Server
{
    /// <summary>
    /// Responsible mapping and role synchronization for app data import.
    /// </summary>
    public partial class AppDataImport
    {
        /// <summary>Builds the normalized responsible list for an imported application.</summary>
        /// <param name="incomingApp">Application data received from the import source.</param>
        /// <returns>Distinct responsibles mapped to active responsible types.</returns>
        private List<OwnerResponsible> BuildOwnerResponsibles(ModellingImportAppData incomingApp)
        {
            List<OwnerResponsible> responsibles = [];
            HashSet<string> seenTypeDn = new(StringComparer.Ordinal);

            if (incomingApp.Responsibles != null && incomingApp.Responsibles.Count > 0)
            {
                if (!AreResponsibleKeysNumeric(incomingApp.Responsibles))
                {
                    Log.WriteWarning(LogMessageTitle,
                        $"Skipping responsibles import for app \"{incomingApp.Name}\" ({incomingApp.ExtAppId}) because at least one responsible key is non-numeric.");
                }
                else
                {
                    Dictionary<string, int> responsibleTypeIdByKey = BuildResponsibleTypeIdByIncomingKey(incomingApp.Responsibles);
                    foreach ((string rawTypeKey, List<string> dns) in incomingApp.Responsibles)
                    {
                        string typeKey = string.IsNullOrWhiteSpace(rawTypeKey) ? "" : rawTypeKey.Trim();
                        if (!responsibleTypeIdByKey.TryGetValue(typeKey, out int responsibleTypeId))
                        {
                            Log.WriteWarning(LogMessageTitle,
                                $"Unknown owner responsible key \"{typeKey}\" (key \"{rawTypeKey}\") for app \"{incomingApp.Name}\" ({incomingApp.ExtAppId}). Skipping responsibles of this type.");
                            continue;
                        }
                        foreach (string dn in dns.Where(dn => !string.IsNullOrWhiteSpace(dn)))
                        {
                            TryAddResponsible(responsibles, seenTypeDn, dn, responsibleTypeId);
                        }
                    }
                }
            }
            if (IsResponsibleTypeActive(GlobalConst.kOwnerResponsibleTypeMain))
            {
                TryAddResponsible(responsibles, seenTypeDn, incomingApp.MainUser ?? "", GlobalConst.kOwnerResponsibleTypeMain);
            }
            return responsibles;
        }

        /// <summary>Adds a responsible unless its type and normalized distinguished name are already present.</summary>
        /// <param name="responsibles">Destination responsible list.</param>
        /// <param name="seenTypeDn">Keys already added to the destination.</param>
        /// <param name="dn">Distinguished name to add.</param>
        /// <param name="responsibleTypeId">Responsible type identifier.</param>
        private static void TryAddResponsible(List<OwnerResponsible> responsibles, HashSet<string> seenTypeDn, string dn, int responsibleTypeId)
        {
            if (string.IsNullOrWhiteSpace(dn))
            {
                return;
            }
            string normalizedDn = dn.Trim();
            string dedupKey = $"{responsibleTypeId}|{DistName.NormalizeDnForComparison(normalizedDn)}";
            if (seenTypeDn.Add(dedupKey))
            {
                responsibles.Add(new OwnerResponsible
                {
                    Dn = normalizedDn,
                    ResponsibleTypeId = responsibleTypeId
                });
            }
        }

        /// <summary>Checks whether all imported responsible keys are numeric.</summary>
        /// <param name="incomingResponsibles">Responsible values grouped by imported key.</param>
        /// <returns><see langword="true"/> when every key can be parsed as an integer.</returns>
        private static bool AreResponsibleKeysNumeric(Dictionary<string, List<string>> incomingResponsibles)
        {
            return incomingResponsibles.Keys
                .Select(rawKey => string.IsNullOrWhiteSpace(rawKey) ? "" : rawKey.Trim())
                .All(key => int.TryParse(key, out _));
        }

        /// <summary>Maps imported numeric keys to active responsible types in sort order.</summary>
        /// <param name="incomingResponsibles">Responsible values grouped by imported key.</param>
        /// <returns>Mapping from normalized imported key to responsible type identifier.</returns>
        private Dictionary<string, int> BuildResponsibleTypeIdByIncomingKey(Dictionary<string, List<string>> incomingResponsibles)
        {
            Dictionary<string, int> result = [];
            List<int> typeIdsBySortOrder = [.. ownerResponsibleTypeById.Values
                .Where(type => type.Active)
                .OrderBy(type => type.SortOrder).ThenBy(type => type.Id).Select(type => type.Id)];
            List<(string key, int keyNumber)> numericKeys = [.. incomingResponsibles.Keys
                .Select(rawKey => string.IsNullOrWhiteSpace(rawKey) ? "" : rawKey.Trim())
                .Select(key => (key, int.Parse(key)))
                .OrderBy(entry => entry.Item2)
                .ThenBy(entry => entry.Item1, StringComparer.Ordinal)];

            for (int i = 0; i < numericKeys.Count && i < typeIdsBySortOrder.Count; ++i)
            {
                result[numericKeys[i].key] = typeIdsBySortOrder[i];
            }
            return result;
        }

        /// <summary>Determines whether a responsible type is configured and active.</summary>
        /// <param name="typeId">Responsible type identifier.</param>
        /// <returns><see langword="true"/> when the type exists and is active.</returns>
        private bool IsResponsibleTypeActive(int typeId)
        {
            return ownerResponsibleTypeById.TryGetValue(typeId, out OwnerResponsibleType? type) && type.Active;
        }

        /// <summary>Synchronizes imported responsibles with the existing owner records.</summary>
        /// <param name="ownerId">Owner identifier.</param>
        /// <param name="responsibles">Responsibles from the import.</param>
        /// <param name="existingResponsibles">Responsibles currently stored for the owner.</param>
        private async Task UpdateOwnerResponsibles(int ownerId, List<OwnerResponsible> responsibles, List<OwnerResponsible> existingResponsibles)
        {
            (List<OwnerResponsible> responsiblesToInsert, List<OwnerResponsible> responsiblesToDelete) =
                CheckResponsibles(existingResponsibles, responsibles);

            if (responsiblesToDelete.Count > 0)
            {
                var deletionObjects = responsiblesToDelete.ConvertAll(responsible => new
                {
                    dn = new { _eq = responsible.Dn },
                    responsible_type = new { _eq = responsible.ResponsibleTypeId }
                });
                await apiConnection.SendQueryAsync<object>(OwnerQueries.deleteSpecificOwnerResponsibles, new { ownerId, objects = deletionObjects });
                await RemoveRolesFromResponsibles(responsiblesToDelete, rolesToSetByType);
            }

            if (responsiblesToInsert.Count == 0)
            {
                return;
            }

            var objects = responsiblesToInsert.ConvertAll(responsible => new
            {
                owner_id = ownerId,
                dn = responsible.Dn,
                responsible_type = responsible.ResponsibleTypeId
            });
            await apiConnection.SendQueryAsync<object>(OwnerQueries.newOwnerResponsibles, new { responsibles = objects });
        }

        /// <summary>Calculates responsible records to insert and delete.</summary>
        /// <param name="existingResponsibles">Responsibles currently stored.</param>
        /// <param name="incomingResponsibles">Responsibles supplied by the import.</param>
        /// <returns>Records that should be inserted and deleted.</returns>
        private (List<OwnerResponsible> toInsert, List<OwnerResponsible> toDelete) CheckResponsibles(List<OwnerResponsible> existingResponsibles, List<OwnerResponsible> incomingResponsibles)
        {
            Dictionary<string, OwnerResponsible> existingByKey = BuildResponsiblesByKey(existingResponsibles);
            Dictionary<string, OwnerResponsible> incomingByKey = BuildResponsiblesByKey(incomingResponsibles);

            List<OwnerResponsible> responsiblesToInsert = incomingByKey
                .Where(entry => !existingByKey.ContainsKey(entry.Key))
                .Select(entry => new OwnerResponsible(entry.Value)).ToList();

            List<OwnerResponsible> responsiblesToDelete = existingByKey
                .Where(entry => !incomingByKey.ContainsKey(entry.Key) && globalConfig.OwnerDataImportSyncUsers)
                .Select(entry => new OwnerResponsible(entry.Value)).ToList();

            return (responsiblesToInsert, responsiblesToDelete);
        }

        /// <summary>Indexes responsibles by type and normalized distinguished name.</summary>
        /// <param name="responsibles">Responsibles to index.</param>
        /// <returns>Distinct responsible records keyed for comparison.</returns>
        private static Dictionary<string, OwnerResponsible> BuildResponsiblesByKey(List<OwnerResponsible> responsibles)
        {
            Dictionary<string, OwnerResponsible> responsiblesByKey = new(StringComparer.Ordinal);
            foreach (OwnerResponsible responsible in responsibles)
            {
                if (string.IsNullOrWhiteSpace(responsible.Dn))
                {
                    continue;
                }

                string key = BuildResponsibleKey(responsible);
                if (!responsiblesByKey.ContainsKey(key))
                {
                    responsiblesByKey[key] = responsible;
                }
            }
            return responsiblesByKey;
        }

        /// <summary>Builds the comparison key for a responsible.</summary>
        /// <param name="responsible">Responsible to key.</param>
        /// <returns>A key containing type and normalized distinguished name.</returns>
        private static string BuildResponsibleKey(OwnerResponsible responsible)
        {
            return $"{responsible.ResponsibleTypeId}|{NormalizeDn(responsible.Dn)}";
        }

        /// <summary>Normalizes a distinguished name for comparison.</summary>
        /// <param name="dn">Distinguished name to normalize.</param>
        /// <returns>Canonical comparison form of the distinguished name.</returns>
        private static string NormalizeDn(string dn)
        {
            return DistName.NormalizeDnForComparison(dn);
        }

        /// <summary>Applies configured roles to imported responsibles.</summary>
        /// <param name="responsibles">Responsibles receiving roles.</param>
        /// <param name="rolesByType">Roles configured for each responsible type.</param>
        private async Task ApplyRolesToResponsibles(List<OwnerResponsible> responsibles, Dictionary<int, List<string>> rolesByType)
        {
            await ForEachResponsibleRoleAssignment(responsibles, rolesByType, UpdateRoles);
        }

        /// <summary>Removes configured roles from deleted responsibles.</summary>
        /// <param name="responsibles">Responsibles losing roles.</param>
        /// <param name="rolesByType">Roles configured for each responsible type.</param>
        private async Task RemoveRolesFromResponsibles(List<OwnerResponsible> responsibles, Dictionary<int, List<string>> rolesByType)
        {
            await ForEachResponsibleRoleAssignment(responsibles, rolesByType, RemoveRoles);
        }

        /// <summary>Runs a role operation for each responsible after applying type permissions.</summary>
        /// <param name="responsibles">Responsibles to process.</param>
        /// <param name="rolesByType">Roles configured for each responsible type.</param>
        /// <param name="roleHandler">Operation to run for each filtered role assignment.</param>
        private async Task ForEachResponsibleRoleAssignment(
            List<OwnerResponsible> responsibles,
            Dictionary<int, List<string>> rolesByType,
            Func<string, List<string>, Task> roleHandler)
        {
            foreach (OwnerResponsible responsible in responsibles)
            {
                if (!rolesByType.TryGetValue(responsible.ResponsibleTypeId, out List<string>? roles) || roles.Count == 0)
                {
                    continue;
                }
                bool allowModelling = ownerResponsibleTypeById.TryGetValue(responsible.ResponsibleTypeId, out OwnerResponsibleType? type) && type.AllowModelling;
                bool allowRecertification = ownerResponsibleTypeById.TryGetValue(responsible.ResponsibleTypeId, out type) && type.AllowRecertification;
                List<string> filteredRoles = OwnerResponsibleRoleHelper.FilterRoles(roles, allowModelling, allowRecertification);
                if (filteredRoles.Count == 0)
                {
                    continue;
                }
                await roleHandler(responsible.Dn, filteredRoles);
            }
        }
    }
}
