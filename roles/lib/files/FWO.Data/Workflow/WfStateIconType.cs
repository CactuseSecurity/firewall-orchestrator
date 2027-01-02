namespace FWO.Data.Workflow
{
    /// <summary>
    /// Kind of icon shown next to the name of a workflow state. The names are stored in request.state.icon_type.
    /// </summary>
    public enum WfStateIconType
    {
        /// <summary>No icon chosen: it is derived from the external states and the state matrix.</summary>
        Automatic = 0,
        Draft = 1,
        Waiting = 2,
        InProgress = 3,
        /// <summary>A phase before the last one is completed. Only chosen, never derived: such a state waits for the next phase.</summary>
        PhaseDone = 4,
        Rework = 5,
        Trouble = 6,
        Done = 7,
        Rejected = 8,
        Discarded = 9
    }
}
