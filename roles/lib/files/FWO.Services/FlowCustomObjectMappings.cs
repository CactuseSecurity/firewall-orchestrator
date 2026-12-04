using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Data.Flow;

namespace FWO.Services
{
    /// <summary>
    /// Changes the mappings of normalized objects to custom flow objects in Settings > Flow: maps an object, makes it
    /// the leading one of its management, or removes its mapping. Per management at most one mapped object of a flow
    /// object is leading (flow_active, unique per management), so the previous leading object is reset first.
    /// </summary>
    public static class FlowCustomObjectMappings
    {
        /// <summary>
        /// Maps the normalized object to the flow object.
        /// </summary>
        /// <param name="apiConnection">GraphQL API connection.</param>
        /// <param name="kind">Kind of the normalized object.</param>
        /// <param name="objectId">Id of the network object, service or time object.</param>
        /// <param name="flowObjectId">Id of the flow object.</param>
        /// <param name="leading">True if the object becomes the leading one of its management.</param>
        public static async Task SetMappingAsync(ApiConnection apiConnection, FlowSyncSkipCauseKind kind, long objectId, long flowObjectId, bool leading)
        {
            (string mutation, object variables) = kind switch
            {
                FlowSyncSkipCauseKind.Service => (FlowMutations.upsertFlowSvcObjectMapping,
                    (object)new { svcId = objectId, flowSvcobjId = flowObjectId, activeOnMgm = leading }),
                FlowSyncSkipCauseKind.TimeObject => (FlowMutations.upsertFlowTimeObjectMapping,
                    new { timeObjId = objectId, flowTimeobjId = flowObjectId, activeOnMgm = leading }),
                _ => (FlowMutations.upsertFlowNwObjectMapping,
                    new { objId = objectId, flowNwobjId = flowObjectId, activeOnMgm = leading })
            };
            await apiConnection.SendQueryAsync<object>(mutation, variables);
        }

        /// <summary>
        /// Removes the mapping of the normalized object, so that its rules are kept out of the flow data again.
        /// </summary>
        public static async Task RemoveMappingAsync(ApiConnection apiConnection, FlowSyncSkipCauseKind kind, long objectId)
        {
            (string mutation, object variables) = kind switch
            {
                FlowSyncSkipCauseKind.Service => (FlowMutations.removeFlowSvcObjectMapping, (object)new { svcId = objectId }),
                FlowSyncSkipCauseKind.TimeObject => (FlowMutations.removeFlowTimeObjectMapping, new { timeObjId = objectId }),
                _ => (FlowMutations.removeFlowNwObjectMapping, new { objId = objectId })
            };
            await apiConnection.SendQueryAsync<object>(mutation, variables);
        }

        /// <summary>
        /// Makes the mapped object the leading one of its management for the custom flow object.
        /// </summary>
        public static async Task MakeLeadingAsync(ApiConnection apiConnection, FlowSyncSkipCauseKind kind, FlowCustomObjectRow row, FlowObjectMappingRow mapping)
        {
            FlowObjectMappingRow? currentLeading = row.GetLeading(mapping.ManagementId);
            if (currentLeading != null && currentLeading.ObjectId != mapping.ObjectId)
            {
                await SetMappingAsync(apiConnection, kind, currentLeading.ObjectId, row.FlowObjectId, false);
            }
            await SetMappingAsync(apiConnection, kind, mapping.ObjectId, row.FlowObjectId, true);
        }

        /// <summary>
        /// Removes the mapping of the object. If it was the leading one, the next mapped object of the same management
        /// becomes leading.
        /// </summary>
        public static async Task RemoveAsync(ApiConnection apiConnection, FlowSyncSkipCauseKind kind, FlowCustomObjectRow row, FlowObjectMappingRow mapping)
        {
            await RemoveMappingAsync(apiConnection, kind, mapping.ObjectId);
            FlowObjectMappingRow? successor = FlowCustomObjectRows.GetSuccessor(row, mapping);
            if (successor != null)
            {
                await SetMappingAsync(apiConnection, kind, successor.ObjectId, row.FlowObjectId, true);
            }
        }
    }
}
