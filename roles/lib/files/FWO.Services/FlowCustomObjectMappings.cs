using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Data;
using FWO.Data.Flow;

namespace FWO.Services
{
    /// <summary>
    /// Changes the mappings of normalized objects to flow objects in Settings > Flow: maps an object, makes it the
    /// leading one of its management, or removes its mapping. Per management at most one mapped object of a flow object
    /// is leading (flow_active, unique per management), so the previous leading object is reset first. Groups can only
    /// change their leading object: the flow sync maps them by their members.
    /// </summary>
    public static class FlowCustomObjectMappings
    {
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
        /// <param name="row">The flow object with its current mappings.</param>
        public static async Task AssignAsync(ApiConnection apiConnection, FlowObjectMappingKind kind, long objectId, int managementId, FlowCustomObjectRow row)
        {
            await SetMappingAsync(apiConnection, kind, objectId, row.FlowObjectId, row.GetLeading(managementId) == null);
        }

        /// <summary>
        /// Makes the mapped object the leading one of its management for the flow object.
        /// </summary>
        public static async Task MakeLeadingAsync(ApiConnection apiConnection, FlowObjectMappingKind kind, FlowCustomObjectRow row, FlowObjectMappingRow mapping)
        {
            FlowObjectMappingRow? currentLeading = row.GetLeading(mapping.ManagementId);
            if (currentLeading != null && currentLeading.ObjectId != mapping.ObjectId)
            {
                await SetMappingAsync(apiConnection, kind, currentLeading.ObjectId, row.FlowObjectId, false);
            }
            await SetMappingAsync(apiConnection, kind, mapping.ObjectId, row.FlowObjectId, true);
        }

        /// <summary>
        /// Removes the mapping of the object together with the flow data of the rules and groups that use it. If it was
        /// the leading one, the next mapped object of the same management becomes leading.
        /// </summary>
        /// <returns>The managements to synchronize again: the one of the object and those of the affected rules and groups.</returns>
        public static async Task<List<int>> RemoveAsync(ApiConnection apiConnection, FlowObjectMappingKind kind, FlowCustomObjectRow row, FlowObjectMappingRow mapping)
        {
            // read before the removal: afterwards the reset rules and groups cannot be told apart from other unmapped ones
            List<Management> dependents = await GetDependentsAsync(apiConnection, kind, mapping.ObjectId);
            await RemoveMappingAsync(apiConnection, kind, mapping.ObjectId);
            FlowObjectMappingRow? successor = FlowCustomObjectRows.GetSuccessor(row, mapping);
            if (successor != null)
            {
                await SetMappingAsync(apiConnection, kind, successor.ObjectId, row.FlowObjectId, true);
            }
            await PromoteSoleRemainingGroupsAsync(apiConnection, kind, dependents);
            return dependents.Select(management => management.Id).Prepend(mapping.ManagementId).Distinct().ToList();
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
            string groupMappingsQuery = isService ? FlowQueries.getFlowSvcGroupMappingsOfManagement : FlowQueries.getFlowNwGroupMappingsOfManagement;
            foreach (Management management in dependents)
            {
                foreach (long flowGroupId in GetMappedFlowGroupIds(management, isService))
                {
                    List<Management> current = await apiConnection.SendQueryAsync<List<Management>>(groupMappingsQuery,
                        new { mgmId = management.Id, flowGroupId }) ?? [];
                    List<long> remainingGroupIds = [.. current.SelectMany(currentManagement => GetGroupIds(currentManagement, isService))];
                    if (remainingGroupIds.Count == 1)
                    {
                        await SetMappingAsync(apiConnection, groupKind, remainingGroupIds[0], flowGroupId, true);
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

        private static IEnumerable<long> GetGroupIds(Management management, bool isService)
        {
            return isService ? management.Services.Select(service => service.Id) : management.Objects.Select(nwObject => nwObject.Id);
        }
    }
}
