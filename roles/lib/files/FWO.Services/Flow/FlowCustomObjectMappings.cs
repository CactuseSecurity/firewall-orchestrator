using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Data;
using FWO.Data.Flow;
using FWO.Logging;

namespace FWO.Services.Flow
{
    /// <summary>
    /// Changes the mappings of normalized objects to flow objects in Settings > Flow: maps an object, makes it the
    /// leading one of its management, or removes its mapping. Per management at most one mapped object of a flow object
    /// is leading (flow_active, unique per management), so the previous leading object is reset first. Groups can only
    /// change their leading object: the flow sync maps them by their members.
    /// </summary>
    public static class FlowCustomObjectMappings
    {
        /// <summary>Title of the audit log entries of mapping changes.</summary>
        public const string kAuditTitle = "Flow Object Mapping Settings";

        /// <summary>
        /// Maps the normalized object to the flow object.
        /// </summary>
        /// <param name="apiConnection">GraphQL API connection.</param>
        /// <param name="kind">Kind of the mapping.</param>
        /// <param name="objectId">Id of the network object, service or time object (also of a group).</param>
        /// <param name="flowObjectId">Id of the flow object.</param>
        /// <param name="leading">True if the object becomes the leading one of its management.</param>
        public static async Task SetMappingAsync(ApiConnection apiConnection, FlowObjectMappingKind kind, long objectId, long flowObjectId, bool leading)
        {
            (string mutation, object variables) = kind switch
            {
                FlowObjectMappingKind.Service => (FlowMutations.upsertFlowSvcObjectMapping,
                    (object)new { svcId = objectId, flowSvcobjId = flowObjectId, activeOnMgm = leading }),
                FlowObjectMappingKind.ServiceGroup => (FlowMutations.upsertFlowSvcGroupMapping,
                    new { svcId = objectId, flowSvcgrpId = flowObjectId, activeOnMgm = leading }),
                FlowObjectMappingKind.TimeObject => (FlowMutations.upsertFlowTimeObjectMapping,
                    new { timeObjId = objectId, flowTimeobjId = flowObjectId, activeOnMgm = leading }),
                FlowObjectMappingKind.NetworkGroup => (FlowMutations.upsertFlowNwGroupMapping,
                    new { objId = objectId, flowNwgrpId = flowObjectId, activeOnMgm = leading }),
                FlowObjectMappingKind.NetworkObject => (FlowMutations.upsertFlowNwObjectMapping,
                    new { objId = objectId, flowNwobjId = flowObjectId, activeOnMgm = leading }),
                _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown mapping kind.")
            };
            await apiConnection.SendQueryAsync<object>(mutation, variables);
        }

        /// <summary>
        /// Removes the mapping of the normalized object, so that its rules are kept out of the flow data again. The same
        /// mutation resets the flow access of the rules that use the object, directly or through a group, and the flow
        /// group of the groups that contain it: the flow sync only evaluates unmapped rules and groups, so they would
        /// otherwise keep the flow object of the removed mapping. Only objects can be unmapped; the flow sync would map a
        /// group again by its members.
        /// </summary>
        public static async Task RemoveMappingAsync(ApiConnection apiConnection, FlowObjectMappingKind kind, long objectId)
        {
            RemoveOperations operations = GetRemoveOperations(kind, objectId);
            await apiConnection.SendQueryAsync<object>(operations.Mutation, operations.Variables);
        }

        /// <summary>
        /// Returns the managements whose rules or groups lose their flow data when the mapping of the object is removed,
        /// each with its leading groups among them (services or network objects). A global object can be used by the
        /// rules of other managements than its own.
        /// </summary>
        public static async Task<List<Management>> GetDependentsAsync(ApiConnection apiConnection, FlowObjectMappingKind kind, long objectId)
        {
            RemoveOperations operations = GetRemoveOperations(kind, objectId);
            return await apiConnection.SendQueryAsync<List<Management>>(operations.DependentsQuery, operations.Variables) ?? [];
        }

        private sealed record RemoveOperations(string Mutation, string DependentsQuery, object Variables);

        private static RemoveOperations GetRemoveOperations(FlowObjectMappingKind kind, long objectId)
        {
            return kind switch
            {
                FlowObjectMappingKind.Service => new(FlowMutations.removeFlowSvcObjectMapping,
                    FlowQueries.getFlowSvcObjectMappingDependents, new { svcId = objectId }),
                FlowObjectMappingKind.TimeObject => new(FlowMutations.removeFlowTimeObjectMapping,
                    FlowQueries.getFlowTimeObjectMappingDependents, new { timeObjId = objectId }),
                FlowObjectMappingKind.NetworkObject => new(FlowMutations.removeFlowNwObjectMapping,
                    FlowQueries.getFlowNwObjectMappingDependents, new { objId = objectId }),
                _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Only object mappings can be removed.")
            };
        }

        /// <summary>
        /// Maps the normalized object to the flow object of the row. It becomes the leading one of its management unless
        /// that management already has a leading object for the flow object; then it is mapped as additional object.
        /// </summary>
        /// <param name="apiConnection">GraphQL API connection.</param>
        /// <param name="kind">Kind of the mapping.</param>
        /// <param name="objectId">Id of the network object, service or time object.</param>
        /// <param name="managementId">Management the normalized object belongs to.</param>
        /// <param name="row">The flow object to map to.</param>
        /// <param name="actingUser">User who maps the object, named in the audit log.</param>
        public static async Task AssignAsync(ApiConnection apiConnection, FlowObjectMappingKind kind, long objectId, int managementId, FlowCustomObjectRow row,
            UiUser? actingUser = null)
        {
            bool hasOtherLeading = await HasOtherLeadingAsync(apiConnection, kind, managementId, row.FlowObjectId, objectId);
            await SetMappingAsync(apiConnection, kind, objectId, row.FlowObjectId, !hasOtherLeading);
            WriteAudit($"Mapped {kind} id={objectId} of management id={managementId} to flow object {row.Name} " +
                $"(id={row.FlowObjectId}){(hasOtherLeading ? " as additional object" : " as leading object")}", actingUser);
        }

        /// <summary>
        /// True if another object of the management is currently the leading one of the flow object. Reads the database,
        /// not the state a page loaded earlier, which may be outdated by another tab or admin.
        /// </summary>
        /// <param name="apiConnection">GraphQL API connection.</param>
        /// <param name="kind">Kind of the mapping.</param>
        /// <param name="managementId">Management the normalized object belongs to.</param>
        /// <param name="flowObjectId">Id of the flow object.</param>
        /// <param name="objectId">Id of the normalized object to map, which does not count as other leading object.</param>
        public static async Task<bool> HasOtherLeadingAsync(ApiConnection apiConnection, FlowObjectMappingKind kind, int managementId, long flowObjectId, long objectId)
        {
            List<CurrentMapping> current = await GetCurrentMappingsAsync(apiConnection, kind, managementId, flowObjectId);
            return current.Exists(mapping => mapping.IsLeading && mapping.ObjectId != objectId);
        }

        /// <summary>
        /// Makes the mapped object the leading one of its management for the flow object. The previous leading object is
        /// reset in the same transaction. Nothing changes if the object is no longer mapped to the flow object.
        /// </summary>
        /// <param name="apiConnection">GraphQL API connection.</param>
        /// <param name="kind">Kind of the mapping.</param>
        /// <param name="row">The flow object.</param>
        /// <param name="mapping">The mapped object that becomes leading.</param>
        /// <param name="actingUser">User who makes the change, named in the audit log.</param>
        public static async Task MakeLeadingAsync(ApiConnection apiConnection, FlowObjectMappingKind kind, FlowCustomObjectRow row, FlowObjectMappingRow mapping,
            UiUser? actingUser = null)
        {
            List<CurrentMapping> current = await GetCurrentMappingsAsync(apiConnection, kind, mapping.ManagementId, row.FlowObjectId);
            if (current.Exists(currentMapping => currentMapping.ObjectId == mapping.ObjectId))
            {
                await SetLeadingAsync(apiConnection, kind, mapping.ManagementId, mapping.ObjectId, row.FlowObjectId);
                WriteAudit($"Made {kind} {mapping.ObjectName} (id={mapping.ObjectId}) of management id={mapping.ManagementId} " +
                    $"the leading object of flow object {row.Name} (id={row.FlowObjectId})", actingUser);
            }
        }

        /// <summary>
        /// Removes the mapping of the object together with the flow data of the rules and groups that use it. If it was
        /// the leading one, the next mapped object of the same management becomes leading. The current mappings are read
        /// from the database first; nothing changes if the object is no longer mapped to the flow object.
        /// </summary>
        /// <returns>The managements to synchronize again: the one of the object and those of the affected rules and groups.</returns>
        /// <param name="apiConnection">GraphQL API connection.</param>
        /// <param name="kind">Kind of the mapping.</param>
        /// <param name="row">The flow object.</param>
        /// <param name="mapping">The mapping to remove.</param>
        /// <param name="actingUser">User who removes the mapping, named in the audit log.</param>
        public static async Task<List<int>> RemoveAsync(ApiConnection apiConnection, FlowObjectMappingKind kind, FlowCustomObjectRow row, FlowObjectMappingRow mapping,
            UiUser? actingUser = null)
        {
            List<CurrentMapping> current = await GetCurrentMappingsAsync(apiConnection, kind, mapping.ManagementId, row.FlowObjectId);
            CurrentMapping? removed = current.Find(currentMapping => currentMapping.ObjectId == mapping.ObjectId);
            if (removed == null)
            {
                return [];
            }
            // read before the removal: afterwards the reset rules and groups cannot be told apart from other unmapped ones
            List<Management> dependents = await GetDependentsAsync(apiConnection, kind, mapping.ObjectId);
            await RemoveMappingAsync(apiConnection, kind, mapping.ObjectId);
            WriteAudit($"Removed mapping of {kind} {mapping.ObjectName} (id={mapping.ObjectId}) of management id={mapping.ManagementId} " +
                $"to flow object {row.Name} (id={row.FlowObjectId})", actingUser);
            CurrentMapping? successor = removed.IsLeading ? current.Find(currentMapping => currentMapping.ObjectId != mapping.ObjectId) : null;
            if (successor != null)
            {
                await SetLeadingAsync(apiConnection, kind, mapping.ManagementId, successor.ObjectId, row.FlowObjectId);
            }
            await PromoteSoleRemainingGroupsAsync(apiConnection, kind, dependents);
            return dependents.Select(management => management.Id).Prepend(mapping.ManagementId).Distinct().ToList();
        }

        /// <summary>
        /// Writes a mapping change to the audit log, naming the acting user with login name and DN if known.
        /// </summary>
        private static void WriteAudit(string text, UiUser? actingUser)
        {
            Log.WriteAudit(kAuditTitle, text, actingUser?.Name ?? "", actingUser?.Dn ?? "");
        }

        /// <summary>
        /// A normalized object of one management that is currently mapped to a flow object.
        /// </summary>
        private sealed record CurrentMapping(long ObjectId, bool IsLeading);

        /// <summary>
        /// Reads the objects of the management that are currently mapped to the flow object, in ascending id order.
        /// </summary>
        private static async Task<List<CurrentMapping>> GetCurrentMappingsAsync(ApiConnection apiConnection, FlowObjectMappingKind kind, int managementId, long flowObjectId)
        {
            string query = kind switch
            {
                FlowObjectMappingKind.Service => FlowQueries.getFlowSvcObjectMappingsOfManagement,
                FlowObjectMappingKind.ServiceGroup => FlowQueries.getFlowSvcGroupMappingsOfManagement,
                FlowObjectMappingKind.TimeObject => FlowQueries.getFlowTimeObjectMappingsOfManagement,
                FlowObjectMappingKind.NetworkGroup => FlowQueries.getFlowNwGroupMappingsOfManagement,
                FlowObjectMappingKind.NetworkObject => FlowQueries.getFlowNwObjectMappingsOfManagement,
                _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown mapping kind.")
            };
            List<Management> managements = await apiConnection.SendQueryAsync<List<Management>>(query, new { mgmId = managementId, flowObjectId }) ?? [];
            return [.. managements.SelectMany(management => GetMappings(management, kind))];
        }

        private static IEnumerable<CurrentMapping> GetMappings(Management management, FlowObjectMappingKind kind)
        {
            return kind switch
            {
                FlowObjectMappingKind.Service or FlowObjectMappingKind.ServiceGroup =>
                    management.Services.Select(service => new CurrentMapping(service.Id, service.FlowActive)),
                FlowObjectMappingKind.TimeObject =>
                    management.TimeObjects.Select(timeObject => new CurrentMapping(timeObject.Id, timeObject.FlowActive)),
                _ => management.Objects.Select(nwObject => new CurrentMapping(nwObject.Id, nwObject.FlowActive))
            };
        }

        /// <summary>
        /// Makes the object the leading one of its management for the flow object in one transaction: the previous
        /// leading object is reset, and the object only becomes leading if it is still mapped to the flow object.
        /// </summary>
        private static async Task SetLeadingAsync(ApiConnection apiConnection, FlowObjectMappingKind kind, int managementId, long objectId, long flowObjectId)
        {
            string mutation = kind switch
            {
                FlowObjectMappingKind.Service => FlowMutations.setFlowSvcObjectLeading,
                FlowObjectMappingKind.ServiceGroup => FlowMutations.setFlowSvcGroupLeading,
                FlowObjectMappingKind.TimeObject => FlowMutations.setFlowTimeObjectLeading,
                FlowObjectMappingKind.NetworkGroup => FlowMutations.setFlowNwGroupLeading,
                FlowObjectMappingKind.NetworkObject => FlowMutations.setFlowNwObjectLeading,
                _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown mapping kind.")
            };
            await apiConnection.SendQueryAsync<object>(mutation, new { mgmId = managementId, objectId, flowObjectId });
        }

        /// <summary>
        /// Per flow group and management there is either exactly one leading group or a duplicate to resolve. When the
        /// removal reset the leading group and exactly one other group of that management stays mapped to the flow group,
        /// that one becomes leading; several remaining groups are listed as duplicate.
        /// </summary>
        private static async Task PromoteSoleRemainingGroupsAsync(ApiConnection apiConnection, FlowObjectMappingKind kind, List<Management> dependents)
        {
            if (kind == FlowObjectMappingKind.TimeObject)
            {
                return;
            }
            bool isService = kind == FlowObjectMappingKind.Service;
            FlowObjectMappingKind groupKind = isService ? FlowObjectMappingKind.ServiceGroup : FlowObjectMappingKind.NetworkGroup;
            foreach (Management management in dependents)
            {
                foreach (long flowGroupId in GetMappedFlowGroupIds(management, isService))
                {
                    List<CurrentMapping> remainingGroups = await GetCurrentMappingsAsync(apiConnection, groupKind, management.Id, flowGroupId);
                    if (remainingGroups.Count == 1)
                    {
                        await SetLeadingAsync(apiConnection, groupKind, management.Id, remainingGroups[0].ObjectId, flowGroupId);
                    }
                }
            }
        }

        private static IEnumerable<long> GetMappedFlowGroupIds(Management management, bool isService)
        {
            IEnumerable<long?> flowGroupIds = isService
                ? management.Services.Select(service => service.FlowServiceGroupId)
                : management.Objects.Select(nwObject => nwObject.FlowNetworkGroupId);
            return flowGroupIds.OfType<long>().Distinct();
        }
    }
}
