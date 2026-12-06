using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Services.Workflow;

namespace FWO.Ui.Services
{
    /// <summary>What the implementation and review pages display.</summary>
    public enum ImplTaskPageView
    {
        /// <summary>The tickets.</summary>
        Tickets,

        /// <summary>The implementation tasks.</summary>
        ImplementationTasks
    }

    /// <summary>The filters selected on the implementation and review pages, applied together to both views.</summary>
    public sealed class ImplTaskFilter
    {
        /// <summary>The owner, or <see cref="ImplTaskViewOptions.kAllMyOwners"/>; only used if the workflow is owner based.</summary>
        public int Owner { get; set; } = ImplTaskViewOptions.kAllMyOwners;

        /// <summary>The gateway, or <see cref="ImplTaskViewOptions.kAllGateways"/>.</summary>
        public int Gateway { get; set; } = ImplTaskViewOptions.kAllGateways;

        /// <summary>Whether only the tickets and tasks assigned to the user are shown.</summary>
        public bool AssignedToMe { get; set; }

        /// <summary>Returns the selection of the workflow handler for the filters.</summary>
        /// <param name="userConfig">The configuration of the user, deciding whether the workflow is owner based.</param>
        /// <param name="owners">The owners of the user.</param>
        public WfTaskSelection ToSelection(UserConfig userConfig, IEnumerable<FwoOwner> owners)
        {
            List<int>? ownerIds = null;
            bool withoutOwner = false;
            if (userConfig.ReqOwnerBased)
            {
                ownerIds = Owner switch
                {
                    ImplTaskViewOptions.kAllMyOwners => [.. owners.Select(owner => owner.Id)],
                    ImplTaskViewOptions.kWithoutOwner => [],
                    _ => [Owner]
                };
                // all owners take in the tickets without owner as well, as the single options together are all
                withoutOwner = ImplTaskViewOptions.OffersWithoutOwner(userConfig)
                    && Owner is ImplTaskViewOptions.kAllMyOwners or ImplTaskViewOptions.kWithoutOwner;
            }
            return new WfTaskSelection
            {
                OwnerIds = ownerIds,
                WithoutOwner = withoutOwner,
                DeviceId = Gateway == ImplTaskViewOptions.kAllGateways ? null : Gateway,
                AssignedToMe = AssignedToMe
            };
        }
    }

    /// <summary>
    /// The options of the implementation and review pages: the view (tickets or implementation tasks) and the filters by owner,
    /// gateway and assignment to the user.
    /// </summary>
    public static class ImplTaskViewOptions
    {
        /// <summary>Owner filter option of all owners of the user.</summary>
        public const int kAllMyOwners = -1;

        /// <summary>Owner filter option of the tickets and tasks belonging to no owner, see <see cref="OffersWithoutOwner"/>.</summary>
        public const int kWithoutOwner = -2;

        /// <summary>
        /// Returns whether the owner filter offers the tickets and tasks belonging to no owner: to users who see all tickets
        /// (admins and auditors), whose ticket list is not filtered by owner. Other users only get tickets of their owners.
        /// </summary>
        /// <param name="userConfig">The roles of the user.</param>
        public static bool OffersWithoutOwner(UserConfig userConfig) => userConfig.CanUseAnyRole(Roles.Admin, Roles.Auditor);

        /// <summary>Gateway filter option of all gateways.</summary>
        public const int kAllGateways = 0;

        /// <summary>
        /// Returns the views offered, the first one being the initial view. The implementation tasks are only offered if the
        /// phase promotes tasks; otherwise only the tickets are, which promote the tasks with the ticket or by action buttons.
        /// The tickets are not offered in the reduced view, except for admins, unless they are the only view.
        /// </summary>
        /// <param name="userConfig">The configuration and roles of the user.</param>
        /// <param name="wfHandler">The workflow handler providing the promotion mode of the phase.</param>
        public static IReadOnlyList<ImplTaskPageView> OfferedViews(UserConfig userConfig, WfHandler wfHandler)
        {
            if (!wfHandler.CanPromoteTaskInCurrentPhase())
            {
                return [ImplTaskPageView.Tickets];
            }
            if (userConfig.ReqReducedView && !userConfig.CanUseAnyRole(Roles.Admin))
            {
                return [ImplTaskPageView.ImplementationTasks];
            }
            return [ImplTaskPageView.Tickets, ImplTaskPageView.ImplementationTasks];
        }

        /// <summary>Selects the tickets and implementation tasks matching the filters.</summary>
        /// <param name="wfHandler">The workflow handler holding the selected tickets and tasks.</param>
        /// <param name="userConfig">The configuration of the user, deciding whether the workflow is owner based.</param>
        /// <param name="filter">The filters.</param>
        /// <param name="owners">The owners of the user.</param>
        public static void Select(WfHandler wfHandler, UserConfig userConfig, ImplTaskFilter filter, IEnumerable<FwoOwner> owners)
        {
            wfHandler.SelectTasks(filter.ToSelection(userConfig, owners));
        }

        /// <summary>Returns the text key of a view.</summary>
        /// <param name="view">The view.</param>
        public static string TextKey(ImplTaskPageView view)
        {
            return view == ImplTaskPageView.Tickets ? "tickets" : "implementation_tasks";
        }

        /// <summary>Returns the text key of an option of the assignment filter.</summary>
        /// <param name="assignedToMe">Whether only the tickets and tasks assigned to the user are shown.</param>
        public static string AssignmentTextKey(bool assignedToMe)
        {
            return assignedToMe ? "assigned_to_me" : "all";
        }
    }
}
