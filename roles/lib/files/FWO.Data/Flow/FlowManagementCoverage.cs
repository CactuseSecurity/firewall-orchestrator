namespace FWO.Data.Flow
{
    /// <summary>
    /// In which managements each flow object has a mapped object. Shown in the catalogs of Settings > Flow, so that an
    /// admin sees flow objects that exist on one firewall but not on another one that should be alike, e.g. two
    /// custom objects created for the same ICMP service of two firewalls.
    /// </summary>
    public sealed class FlowManagementCoverage
    {
        private readonly Dictionary<long, List<string>> managementNamesByFlowObject;

        /// <summary>
        /// Number of managements whose objects were looked at.
        /// </summary>
        public int TotalManagements { get; }

        private FlowManagementCoverage(Dictionary<long, List<string>> managementNamesByFlowObject, int totalManagements)
        {
            this.managementNamesByFlowObject = managementNamesByFlowObject;
            TotalManagements = totalManagements;
        }

        /// <summary>
        /// Coverage without any management, e.g. before the page loaded its data.
        /// </summary>
        public static FlowManagementCoverage Empty { get; } = new([], 0);

        /// <summary>
        /// Collects, per flow object, the managements with at least one object mapped to it.
        /// </summary>
        /// <param name="managements">The managements with their objects.</param>
        /// <param name="getFlowObjectIds">Returns the flow object ids the objects of a management are mapped to, null
        /// for unmapped objects.</param>
        public static FlowManagementCoverage Build(IEnumerable<Management> managements, Func<Management, IEnumerable<long?>> getFlowObjectIds)
        {
            List<Management> managementList = [.. managements];
            Dictionary<long, List<string>> namesByFlowObject = managementList
                .SelectMany(management => getFlowObjectIds(management).OfType<long>().Distinct().Select(flowObjectId => (flowObjectId, management.Name)))
                .GroupBy(pair => pair.flowObjectId)
                .ToDictionary(group => group.Key, group => group.Select(pair => pair.Name).Distinct().Order(StringComparer.OrdinalIgnoreCase).ToList());
            return new FlowManagementCoverage(namesByFlowObject, managementList.Count);
        }

        /// <summary>
        /// Number of managements with an object mapped to the flow object.
        /// </summary>
        public int Count(long flowObjectId)
        {
            return managementNamesByFlowObject.TryGetValue(flowObjectId, out List<string>? names) ? names.Count : 0;
        }

        /// <summary>
        /// True if the flow object misses a mapped object in at least one of the managements.
        /// </summary>
        public bool HasGap(long flowObjectId)
        {
            return Count(flowObjectId) < TotalManagements;
        }

        /// <summary>
        /// The managements with an object mapped to the flow object, comma separated.
        /// </summary>
        public string FormatNames(long flowObjectId)
        {
            return managementNamesByFlowObject.TryGetValue(flowObjectId, out List<string>? names) ? string.Join(", ", names) : "";
        }

        /// <summary>
        /// Sets <see cref="IFlowCatalogItem.MappedManagementCount"/> of the catalog items, so that a table can sort by it.
        /// </summary>
        public void ApplyTo(IEnumerable<IFlowCatalogItem> items)
        {
            foreach (IFlowCatalogItem item in items)
            {
                item.MappedManagementCount = Count(item.Id);
            }
        }

        /// <summary>
        /// Number of managements with a mapped object out of all, e.g. "1 / 2".
        /// </summary>
        public string FormatCount(long flowObjectId)
        {
            return $"{Count(flowObjectId)} / {TotalManagements}";
        }
    }
}
