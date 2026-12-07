namespace FWO.Data.Flow
{
    /// <summary>
    /// A normalized object of a management that is mapped to a custom flow object. Per management one mapped object is
    /// leading (flow_active): it gives the flow object its name if names are taken from managements. All mapped objects
    /// bring their rules into the flow data.
    /// </summary>
    public class FlowObjectMappingRow
    {
        /// <summary>The flow object the normalized object is mapped to.</summary>
        public long FlowObjectId { get; init; }

        /// <summary>Management of the normalized object.</summary>
        public int ManagementId { get; init; }

        /// <summary>Name of the management.</summary>
        public string ManagementName { get; init; } = "";

        /// <summary>Id of the normalized object.</summary>
        public long ObjectId { get; init; }

        /// <summary>Name of the normalized object.</summary>
        public string ObjectName { get; init; } = "";

        /// <summary>Uid of the normalized object.</summary>
        public string ObjectUid { get; init; } = "";

        /// <summary>True if the object is the leading one of its management (flow_active).</summary>
        public bool IsLeading { get; init; }

        /// <summary>
        /// Creates the mapping of a normalized object of the management to the flow object.
        /// </summary>
        /// <param name="management">Management of the normalized object.</param>
        /// <param name="flowObjectId">The flow object the normalized object is mapped to.</param>
        /// <param name="objectId">Id of the normalized object.</param>
        /// <param name="objectName">Name of the normalized object.</param>
        /// <param name="objectUid">Uid of the normalized object.</param>
        /// <param name="isLeading">True if the object is the leading one of its management (flow_active).</param>
        public static FlowObjectMappingRow Create(Management management, long flowObjectId, long objectId, string? objectName, string? objectUid, bool isLeading)
        {
            return new FlowObjectMappingRow
            {
                FlowObjectId = flowObjectId,
                ManagementId = management.Id,
                ManagementName = management.Name,
                ObjectId = objectId,
                ObjectName = objectName ?? "",
                ObjectUid = objectUid ?? "",
                IsLeading = isLeading
            };
        }
    }

    /// <summary>
    /// A custom flow object, i.e. one without technical data that normalized objects are mapped to manually, with its
    /// mapped objects.
    /// </summary>
    public class FlowCustomObjectRow
    {
        /// <summary>Id of the flow object.</summary>
        public long FlowObjectId { get; init; }

        /// <summary>Name of the flow object.</summary>
        public string Name { get; init; } = "";

        /// <summary>Technical details, e.g. the protocol of a service.</summary>
        public string Details { get; init; } = "";

        /// <summary>True if the flow object is offered in the request module.</summary>
        public bool ShowInRequestModule { get; init; }

        /// <summary>Mapped normalized objects, by management, the leading one first.</summary>
        public List<FlowObjectMappingRow> Mappings { get; set; } = [];

        /// <summary>Text for searching: name, id and the names of the mapped objects and their managements.</summary>
        public string SearchText => string.Join(' ', [FlowObjectId.ToString(), Name, Details,
            .. Mappings.Select(mapping => $"{mapping.ManagementName} {mapping.ObjectName} {mapping.ObjectUid}")]);

        /// <summary>
        /// Lists the mapped objects per management, e.g. "mgm A: icmp-a (leading), icmp-b; mgm B: icmp".
        /// </summary>
        /// <param name="leadingLabel">Localized marker of the leading object.</param>
        /// <param name="noneText">Localized text if nothing is mapped.</param>
        public string FormatMappingSummary(string leadingLabel, string noneText)
        {
            if (Mappings.Count == 0)
            {
                return noneText;
            }
            IEnumerable<string> managementSummaries = Mappings
                .GroupBy(mapping => mapping.ManagementName)
                .Select(group => FormatManagementSummary(group.Key, [.. group], leadingLabel));
            return string.Join("; ", managementSummaries);
        }

        private static string FormatManagementSummary(string managementName, List<FlowObjectMappingRow> mappings, string leadingLabel)
        {
            bool markLeading = mappings.Count > 1;
            IEnumerable<string> objectNames = mappings.Select(mapping =>
                markLeading && mapping.IsLeading ? $"{mapping.ObjectName} ({leadingLabel})" : mapping.ObjectName);
            return $"{managementName}: {string.Join(", ", objectNames)}";
        }

        /// <summary>
        /// Returns the leading mapped object of the management, if any.
        /// </summary>
        public FlowObjectMappingRow? GetLeading(int managementId)
        {
            return Mappings.FirstOrDefault(mapping => mapping.ManagementId == managementId && mapping.IsLeading);
        }
    }

    /// <summary>
    /// Builds the rows of the custom flow object lists in Settings > Flow.
    /// </summary>
    public static class FlowCustomObjectRows
    {
        /// <summary>
        /// Attaches the mapped objects to their custom flow objects, ordered by management, the leading object first.
        /// Mappings to other flow objects are ignored.
        /// </summary>
        /// <param name="customObjects">The custom flow objects, without mappings.</param>
        /// <param name="mappings">Mapped normalized objects of all managements.</param>
        public static List<FlowCustomObjectRow> Build(IEnumerable<FlowCustomObjectRow> customObjects, IEnumerable<FlowObjectMappingRow> mappings)
        {
            List<FlowCustomObjectRow> rows = [.. customObjects.OrderBy(row => row.Name, StringComparer.OrdinalIgnoreCase).ThenBy(row => row.FlowObjectId)];
            HashSet<long> flowObjectIds = [.. rows.Select(row => row.FlowObjectId)];
            Dictionary<long, List<FlowObjectMappingRow>> mappingsByFlowObject = mappings
                .Where(mapping => flowObjectIds.Contains(mapping.FlowObjectId))
                .GroupBy(mapping => mapping.FlowObjectId)
                .ToDictionary(group => group.Key, group => group
                    .OrderBy(mapping => mapping.ManagementName, StringComparer.OrdinalIgnoreCase)
                    .ThenByDescending(mapping => mapping.IsLeading)
                    .ThenBy(mapping => mapping.ObjectName, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(mapping => mapping.ObjectId)
                    .ToList());
            foreach (FlowCustomObjectRow row in rows)
            {
                row.Mappings = mappingsByFlowObject.GetValueOrDefault(row.FlowObjectId, []);
            }
            return rows;
        }

        /// <summary>
        /// Returns the object that becomes leading in its management when the given leading object loses its mapping:
        /// the next mapped object of the same management, if any.
        /// </summary>
        public static FlowObjectMappingRow? GetSuccessor(FlowCustomObjectRow row, FlowObjectMappingRow removedMapping)
        {
            if (!removedMapping.IsLeading)
            {
                return null;
            }
            return row.Mappings.FirstOrDefault(mapping => mapping.ManagementId == removedMapping.ManagementId && mapping.ObjectId != removedMapping.ObjectId);
        }
    }
}
