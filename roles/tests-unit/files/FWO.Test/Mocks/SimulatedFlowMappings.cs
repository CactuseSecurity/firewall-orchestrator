using FWO.Api.Client.Queries;
using FWO.Data;

namespace FWO.Test.Mocks
{
    /// <summary>
    /// Answers the queries and mutations that <c>FlowCustomObjectMappings</c> sends to read and set the leading mapping,
    /// from the managements a simulated API connection holds.
    /// </summary>
    internal static class SimulatedFlowMappings
    {
        /// <summary>
        /// Returns the objects of the management that are mapped to the flow object, if the query reads the current
        /// mappings of a management; otherwise null.
        /// </summary>
        public static List<Management>? GetCurrentMappings(string query, object? variables, IEnumerable<Management> managements)
        {
            Func<Management, Management>? filter = GetFilter(query, GetProperty<long>(variables, "flowObjectId"));
            if (filter == null)
            {
                return null;
            }
            int managementId = GetProperty<int>(variables, "mgmId");
            return [.. managements.Where(management => management.Id == managementId).Select(filter)];
        }

        /// <summary>
        /// Returns the object and flow object of a mutation that makes an object leading; otherwise null.
        /// </summary>
        public static (long ObjectId, long FlowObjectId)? GetLeadingCall(string query, object? variables)
        {
            bool isLeadingMutation = query == FlowMutations.setFlowSvcObjectLeading || query == FlowMutations.setFlowSvcGroupLeading
                || query == FlowMutations.setFlowNwObjectLeading || query == FlowMutations.setFlowNwGroupLeading
                || query == FlowMutations.setFlowTimeObjectLeading;
            return isLeadingMutation
                ? (GetProperty<long>(variables, "objectId"), GetProperty<long>(variables, "flowObjectId"))
                : null;
        }

        private static Func<Management, Management>? GetFilter(string query, long flowObjectId)
        {
            if (query == FlowQueries.getFlowSvcObjectMappingsOfManagement)
            {
                return management => new() { Id = management.Id, Services = [.. management.Services.Where(service => service.FlowServiceObjectId == flowObjectId)] };
            }
            if (query == FlowQueries.getFlowSvcGroupMappingsOfManagement)
            {
                return management => new() { Id = management.Id, Services = [.. management.Services.Where(service => service.FlowServiceGroupId == flowObjectId)] };
            }
            if (query == FlowQueries.getFlowNwObjectMappingsOfManagement)
            {
                return management => new() { Id = management.Id, Objects = [.. management.Objects.Where(nwObject => nwObject.FlowNetworkObjectId == flowObjectId)] };
            }
            if (query == FlowQueries.getFlowNwGroupMappingsOfManagement)
            {
                return management => new() { Id = management.Id, Objects = [.. management.Objects.Where(nwObject => nwObject.FlowNetworkGroupId == flowObjectId)] };
            }
            if (query == FlowQueries.getFlowTimeObjectMappingsOfManagement)
            {
                return management => new() { Id = management.Id, TimeObjects = [.. management.TimeObjects.Where(timeObject => timeObject.FlowTimeObjectId == flowObjectId)] };
            }
            return null;
        }

        private static T GetProperty<T>(object? variables, string propertyName)
        {
            object? value = variables?.GetType().GetProperty(propertyName)?.GetValue(variables);
            return value is T typedValue ? typedValue : default!;
        }
    }
}
