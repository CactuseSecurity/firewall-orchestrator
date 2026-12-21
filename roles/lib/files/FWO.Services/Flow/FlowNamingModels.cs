namespace FWO.Services.Flow
{
    /// <summary>
    /// The kinds of flow objects that get their names from their mapped objects.
    /// </summary>
    public enum FlowNamingKind
    {
        NetworkObject,
        NetworkGroup,
        ServiceObject,
        ServiceGroup,
        TimeObject
    }

    /// <summary>
    /// Which flow objects a naming pass renames.
    /// </summary>
    public enum FlowRenameMode
    {
        /// <summary>Only flow objects without a name (null or blank). Used by the flow sync.</summary>
        FillMissing,

        /// <summary>Also flow objects whose name equals the name of one of their mapped objects, i.e. a name taken
        /// from a management. Names chosen by hand stay.</summary>
        Soft,

        /// <summary>All flow objects, also those with a name chosen by hand.</summary>
        Hard
    }

    /// <summary>
    /// Why a flow object gets a new name, which decides the rename modes that include the change.
    /// </summary>
    public enum FlowRenameReason
    {
        /// <summary>The flow object has no name (null or blank).</summary>
        MissingName,

        /// <summary>The current name equals the name of one of the mapped objects.</summary>
        FromMappedObject,

        /// <summary>The current name differs from all mapped objects, so it was chosen by hand.</summary>
        ChosenByHand
    }

    /// <summary>
    /// A new name for a flow object.
    /// </summary>
    /// <param name="Kind">Kind of the flow object.</param>
    /// <param name="Id">Id of the flow object.</param>
    /// <param name="OldName">Current name, null or blank if it has none.</param>
    /// <param name="NewName">Name of the leading object of the highest-ranked management.</param>
    /// <param name="Reason">Why the name changes.</param>
    /// <param name="SourceManagementId">Highest-ranked management among the mappings, which gives the new name.</param>
    public sealed record FlowRenameChange(FlowNamingKind Kind, long Id, string? OldName, string NewName, FlowRenameReason Reason, int SourceManagementId)
    {
        /// <summary>
        /// True if a pass in the mode writes this change.
        /// </summary>
        public bool IsIncludedIn(FlowRenameMode mode)
        {
            return mode switch
            {
                FlowRenameMode.FillMissing => Reason == FlowRenameReason.MissingName,
                FlowRenameMode.Soft => Reason != FlowRenameReason.ChosenByHand,
                _ => true
            };
        }
    }

    /// <summary>
    /// Who renames flow objects and why, for the audit log line per rename.
    /// </summary>
    /// <param name="Trigger">What started the rename, e.g. "soft rename in Settings > Flow > General".</param>
    /// <param name="UserName">Name of the user, empty for the flow sync.</param>
    /// <param name="UserDn">Distinguished name of the user, empty for the flow sync.</param>
    public sealed record FlowRenameAudit(string Trigger, string UserName = "", string UserDn = "");

    /// <summary>
    /// The names a naming pass would change, computed without writing anything.
    /// </summary>
    public sealed class FlowRenamePlan
    {
        /// <summary>All name changes; each mode writes those included in it.</summary>
        public List<FlowRenameChange> Changes { get; } = [];

        /// <summary>Flow objects with a blank name, which counts as no name.</summary>
        public List<(FlowNamingKind Kind, long Id)> BlankNames { get; } = [];

        /// <summary>
        /// Flow objects without a name that cannot be named, because no leading object of their highest-ranked
        /// management has a usable name, or they have no mapped object. Flow objects waiting for a duplicate to be
        /// resolved are not listed.
        /// </summary>
        public List<(FlowNamingKind Kind, long Id)> Unnameable { get; } = [];

        /// <summary>
        /// Returns the changes a pass in the mode writes.
        /// </summary>
        public List<FlowRenameChange> ChangesFor(FlowRenameMode mode)
        {
            return [.. Changes.Where(change => change.IsIncludedIn(mode))];
        }
    }

    /// <summary>
    /// Outcome of a naming pass over the flow objects.
    /// </summary>
    public sealed class FlowNamingResult
    {
        /// <summary>Number of flow objects whose name was written.</summary>
        public int UpdatedCount { get; internal set; }

        /// <summary>Number of flow objects found with a blank name, which counts as no name.</summary>
        public int BlankNameCount { get; internal set; }

        /// <summary>
        /// Number of flow objects without a name that could not be named, because no mapped object of their highest-ranked
        /// management has a usable name. Flow objects waiting for a duplicate to be resolved are not counted.
        /// </summary>
        public int UnnameableCount { get; internal set; }
    }

    /// <summary>
    /// What happened to the name of a flow object after the leading object of a management changed.
    /// </summary>
    public enum FlowLeadingRenameOutcome
    {
        /// <summary>The name stays: it is already right, the management does not give the name, or the flow object
        /// cannot be named yet.</summary>
        Unchanged,

        /// <summary>The name was written: it was missing or taken from a mapped object.</summary>
        Renamed,

        /// <summary>The name was chosen by hand; the user decides whether it follows the new leading object.</summary>
        NeedsConfirmation
    }

    /// <summary>
    /// Result of <see cref="FlowNaming.RenameAfterLeadingChangeAsync"/>.
    /// </summary>
    /// <param name="Outcome">What happened.</param>
    /// <param name="Change">The written or proposed change, null if the name stays.</param>
    public sealed record FlowLeadingRenameResult(FlowLeadingRenameOutcome Outcome, FlowRenameChange? Change);
}
