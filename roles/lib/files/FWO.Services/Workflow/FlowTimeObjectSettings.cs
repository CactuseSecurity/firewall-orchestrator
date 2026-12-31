using FWO.Data.Workflow;

namespace FWO.Services.Workflow
{
    /// <summary>
    /// The configured handling of time objects during Flow creation. The precision only shapes generated names: the
    /// requested bounds are instants that the editor already aligned to the precision in the zone they were entered in,
    /// so Flow creation keeps them unchanged.
    /// </summary>
    public sealed record FlowTimeObjectSettings
    {
        /// <summary>The precision of generated time-object names (see <see cref="FlowIntegrationTimePrecisionOptions"/>).</summary>
        public string Precision { get; init; } = FlowIntegrationTimePrecisionOptions.Seconds;

        /// <summary>The serialized origin-to-suffix configuration of time-object names.</summary>
        public string OriginSuffixes { get; init; } = "";

        /// <summary>True when Flow time objects are defined by their end date only.</summary>
        public bool EndOnly { get; init; }

        /// <summary>
        /// The zone whose clock generated names show. A generated name is persisted and read by several people, so
        /// callers pass the installation zone.
        /// </summary>
        public TimeZoneInfo NameZone { get; init; } = TimeZoneInfo.Utc;

        /// <summary>
        /// Returns the settings with a supported precision, falling back to seconds for unknown values.
        /// </summary>
        public FlowTimeObjectSettings Normalized()
        {
            return FlowIntegrationTimePrecisionOptions.All.Contains(Precision)
                ? this
                : this with { Precision = FlowIntegrationTimePrecisionOptions.Seconds };
        }
    }
}
