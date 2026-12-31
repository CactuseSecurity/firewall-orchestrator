using FWO.Data.Flow;

namespace FWO.Services.Flow
{
    /// <summary>
    /// Log messages for mapped groups that the flow sync mapped again because their members changed, and that now share
    /// their flow group with other groups of the same management.
    /// </summary>
    public static class FlowGroupRemapLog
    {
        /// <summary>
        /// Builds one message per mapped group that was mapped to another flow group and is not leading there, because
        /// other groups of the management are mapped to that flow group as well. The leading group then has to be checked
        /// under the duplicate groups of the management.
        /// </summary>
        /// <param name="mgmId">Id of the management.</param>
        /// <param name="groupType">Kind of group in the message, e.g. "network group".</param>
        /// <param name="mappingUpdates">Mapping updates of the run, with the flow ids of newly inserted flow groups set.</param>
        /// <returns>The messages, empty if no remapped group became a duplicate.</returns>
        public static List<string> BuildDuplicateMessages(int mgmId, string groupType, IEnumerable<FlowMappingUpdate> mappingUpdates)
        {
            return [.. mappingUpdates
                .Where(update => update.PreviousFlowId != null && !update.FlowActive)
                .Select(update => $"The {groupType} {update.Name} ({update.Id}) of management {mgmId} changed its members " +
                    $"and was mapped from flow group {update.PreviousFlowId} to flow group {update.FlowId}, to which other " +
                    $"{groupType}s of this management are mapped as well. It is not leading there: check the leading " +
                    $"{groupType} under the duplicate {groupType}s of the management.")];
        }
    }
}
