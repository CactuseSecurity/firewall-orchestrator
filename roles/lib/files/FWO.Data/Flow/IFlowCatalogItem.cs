namespace FWO.Data.Flow
{
    /// <summary>
    /// A flow object or flow group as listed in the catalogs of Settings > Flow.
    /// </summary>
    public interface IFlowCatalogItem
    {
        /// <summary>
        /// Database id of the flow object or flow group.
        /// </summary>
        long Id { get; }

        /// <summary>
        /// Number of managements with an object mapped to it. Set by the catalog from
        /// <see cref="FlowManagementCoverage"/> so that the table can sort by it; never stored or sent to the API.
        /// </summary>
        int MappedManagementCount { get; set; }
    }
}
