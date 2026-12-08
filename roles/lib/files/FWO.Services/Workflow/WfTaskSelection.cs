namespace FWO.Services.Workflow
{
    /// <summary>
    /// Filters selecting the tickets and implementation tasks of the implementation and review pages. All set filters apply.
    /// </summary>
    public sealed class WfTaskSelection
    {
        /// <summary>The owners the request tasks must belong to; null for no owner filter, e.g. if the workflow is not owner based.</summary>
        public IReadOnlyCollection<int>? OwnerIds { get; init; }

        /// <summary>
        /// Whether the request tasks belonging to no owner at all are selected as well, for users who see all tickets; only
        /// used with <see cref="OwnerIds"/>.
        /// </summary>
        public bool WithoutOwner { get; init; }

        /// <summary>The gateway of the implementation tasks; null for all gateways.</summary>
        public int? DeviceId { get; init; }

        /// <summary>Whether only the tickets and tasks assigned to the user are selected.</summary>
        public bool AssignedToMe { get; init; }
    }
}
