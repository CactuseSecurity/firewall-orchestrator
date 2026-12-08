namespace FWO.Data.Workflow
{
    /// <summary>Defines how implementation-phase tickets are presented.</summary>
    public enum ImplementerEditMode
    {
        /// <summary>Uses the existing ticket and implementation task dialogs.</summary>
        Classic,
        /// <summary>Uses the read-only card view of the planning view, with one card per request and implementation task.</summary>
        CardView,
        /// <summary>Uses the read-only list view of the planning view, with one request or implementation task per table row.</summary>
        ListView
    }
}
