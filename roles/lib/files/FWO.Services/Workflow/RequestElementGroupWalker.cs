using FWO.Data.Workflow;

namespace FWO.Services.Workflow
{
    /// <summary>
    /// How groups of one kind (network or service) are found: the group tasks of the ticket an element stands for, the
    /// members of such a task, and whether an element may stand for a Flow catalog group.
    /// </summary>
    internal sealed record RequestElementGroupKind(
        Func<WfReqElement, IReadOnlyCollection<WfReqTask>, List<WfReqTask>> TicketGroupTasks,
        Func<WfReqTask, IEnumerable<WfReqElement>> GroupMembers,
        Func<WfReqElement, bool> MayBeCatalogGroup);

    /// <summary>
    /// Selects the leaves of <see cref="RequestElementGroupWalker.AddLeaves"/>: the own leaf of a concrete element, the
    /// leaves the catalog knows for a group (null if it knows none), and optionally a leaf for an element that is not
    /// resolved.
    /// </summary>
    internal sealed record RequestElementLeafSelectors<T>(Func<WfReqElement, T?> OwnLeaf, Func<WfReqElement, IEnumerable<T>?> CatalogLeaves,
        Func<WfReqElement, T?>? UnresolvedLeaf = null) where T : class;

    /// <summary>
    /// Walks the groups behind request elements, see <see cref="RequestElementRanges"/> and <see cref="RequestElementServices"/>.
    /// </summary>
    internal static class RequestElementGroupWalker
    {
        private const int kMaxGroupDepth = 100;

        /// <summary>
        /// Adds the leaves behind an element: its own leaf, those of the members of the ticket groups it stands for
        /// (nested groups expanded, each at most once per path), or those the catalog knows for it.
        /// </summary>
        internal static void AddLeaves<T>(WfReqElement element, IReadOnlyCollection<WfReqTask> ticketTasks, RequestElementGroupKind kind,
            RequestElementLeafSelectors<T> selectors, HashSet<long> groupPath, List<T> leaves)
            where T : class
        {
            WfReqElement resolved = WfObjectTaskHelper.ResolveReferencedElement(element, ticketTasks);
            T? own = selectors.OwnLeaf(resolved);
            if (own != null)
            {
                leaves.Add(own);
                return;
            }

            List<WfReqTask> groupTasks = kind.TicketGroupTasks(element, ticketTasks);
            if (groupTasks.Count > 0)
            {
                foreach (WfReqTask groupTask in groupTasks.Where(task => groupPath.Count < kMaxGroupDepth && !groupPath.Contains(task.Id)))
                {
                    groupPath.Add(groupTask.Id);
                    foreach (WfReqElement member in kind.GroupMembers(groupTask))
                    {
                        AddLeaves(member, ticketTasks, kind, selectors, groupPath, leaves);
                    }
                    groupPath.Remove(groupTask.Id);
                }
            }
            else if (kind.MayBeCatalogGroup(element) && selectors.CatalogLeaves(element) is IEnumerable<T> catalogMembers)
            {
                leaves.AddRange(catalogMembers);
            }
            else if (selectors.UnresolvedLeaf?.Invoke(resolved) is T unresolved)
            {
                leaves.Add(unresolved);
            }
        }

        /// <summary>A copy of a catalog group member with the field, task and request action of the group element.</summary>
        internal static WfReqElement AsMemberOf(WfReqElement member, WfReqElement groupElement)
        {
            return new(member)
            {
                Field = groupElement.Field,
                TaskId = groupElement.TaskId,
                RequestAction = groupElement.RequestAction
            };
        }

        /// <summary>The members of a group task in a field, members removed by the task left out.</summary>
        internal static IEnumerable<WfReqElement> ActiveMembers(WfReqTask groupTask, string field)
        {
            return groupTask.Elements.Where(member => member.Field == field && member.RequestAction != RequestAction.delete.ToString());
        }

        /// <summary>
        /// Selects the group tasks that order the group an element stands for. A Flow group id selected for the element is
        /// authoritative: the tasks recording that group (<see cref="AdditionalInfoKeys.GroupId"/>) are taken, whatever
        /// their names. Only if there is none, the group name decides (see <see cref="OrdersGroup"/>), among the tasks
        /// that record no group id, e.g. legacy tasks; a task recording another group id, negative for a group declared in
        /// the ticket, never stands for the element's group. For an element without Flow group id the name decides alone.
        /// </summary>
        /// <param name="groupTasks">The group tasks of the ticket of the group kind.</param>
        /// <param name="flowGroupId">The Flow group id of the element; null or 0 if it has none.</param>
        /// <param name="groupName">The group name the element stands for; empty if it has none.</param>
        /// <param name="memberField">The field of the members of the group kind.</param>
        internal static List<WfReqTask> SelectGroupTasks(IEnumerable<WfReqTask> groupTasks, long? flowGroupId, string groupName, string memberField)
        {
            List<WfReqTask> candidates = [.. groupTasks];
            if (flowGroupId is > 0)
            {
                List<WfReqTask> sameId = [.. candidates.Where(task => RecordedGroupId(task) == flowGroupId)];
                if (sameId.Count > 0)
                {
                    return sameId;
                }
                candidates = [.. candidates.Where(task => RecordedGroupId(task) == null)];
            }
            return groupName.Length == 0 ? [] : [.. candidates.Where(task => OrdersGroup(task, groupName, memberField))];
        }

        /// <summary>The Flow group id a group task records; null if it records none.</summary>
        private static long? RecordedGroupId(WfReqTask groupTask)
        {
            return groupTask.GetAddInfoLongValue(AdditionalInfoKeys.GroupId) is long id && id != 0 ? id : null;
        }

        /// <summary>Whether the task orders a group: the group name it orders, or that of one of its members, matches.</summary>
        internal static bool OrdersGroup(WfReqTask groupTask, string groupName, string memberField)
        {
            return string.Equals(groupTask.GetAddInfoValue(AdditionalInfoKeys.GrpName).Trim(), groupName, StringComparison.OrdinalIgnoreCase)
                || ActiveMembers(groupTask, memberField).Any(member => string.Equals(member.GroupName?.Trim(), groupName, StringComparison.OrdinalIgnoreCase));
        }

        internal static bool IsGroupTask(WfReqTask task)
        {
            return task.TaskType == WfTaskType.group_create.ToString() || task.TaskType == WfTaskType.group_modify.ToString();
        }

        /// <summary>
        /// Whether the element is a Flow catalog group nested in the group task: as a member it carries the name of the
        /// group it belongs to, not its own, so it does not stand for that group.
        /// </summary>
        internal static bool IsNestedCatalogGroupOf(WfReqElement element, long? catalogGroupId, WfReqTask groupTask)
        {
            return catalogGroupId is > 0 && groupTask.Elements.Any(member => ReferenceEquals(member, element));
        }

        /// <summary>
        /// Whether a group name may select a catalog group: only for elements that stand for the group itself, i.e.
        /// without a name of their own or with the group's name.
        /// </summary>
        internal static bool NamesTheGroupItself(WfReqElement element)
        {
            return !string.IsNullOrWhiteSpace(element.GroupName)
                && (string.IsNullOrWhiteSpace(element.Name)
                    || string.Equals(element.Name.Trim(), element.GroupName.Trim(), StringComparison.OrdinalIgnoreCase));
        }
    }
}
