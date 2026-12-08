using FWO.Basics;
using FWO.Data.Middleware;
using FWO.Data.Workflow;
using NetTools;

namespace FWO.Services.Workflow
{
    /// <summary>
    /// Determines the address ranges behind the source and destination elements of request tasks, as the zone display
    /// and clean-zone bundling need them. An element without an address of its own is resolved like rule positioning
    /// does: a reference to an object or group task of the ticket gives the requested object or the group members, a
    /// group requested by name in the ticket gives its members, and any other group (e.g. an app role or network area
    /// that already exists on the firewall) gives the members of the Flow catalog group of that id or name.
    /// </summary>
    public static class RequestElementRanges
    {
        private const int kMaxGroupDepth = 100;
        private const string kIdKeyPrefix = "id:";
        private const string kNameKeyPrefix = "name:";

        /// <summary>
        /// Whether the element is a network group without address that is not ordered in the ticket, so that only the
        /// Flow catalog knows its members.
        /// </summary>
        /// <param name="element">A source or destination element.</param>
        /// <param name="ticketTasks">All tasks of the ticket.</param>
        public static bool IsCatalogGroupReference(WfReqElement element, IReadOnlyCollection<WfReqTask> ticketTasks)
        {
            return IsNetworkField(element.Field)
                && element.ObjectTaskId is not > 0
                && element.GetIpRange() == null
                && (element.FlowNetworkGroupId is > 0 || IsNamedCatalogGroup(element))
                && FindTicketGroupTasks(element, ticketTasks).Count == 0;
        }

        /// <summary>
        /// Returns the elements of all tasks that only the Flow catalog can resolve, see <see cref="IsCatalogGroupReference"/>.
        /// </summary>
        /// <param name="ticketTasks">All tasks of the ticket.</param>
        public static List<WfReqElement> CatalogGroupReferences(IReadOnlyCollection<WfReqTask> ticketTasks)
        {
            return [.. ticketTasks
                .SelectMany(task => task.Elements)
                .Where(element => IsCatalogGroupReference(element, ticketTasks))
                .DistinctBy(CatalogGroupKey)];
        }

        /// <summary>
        /// Key of a catalog group element: its Flow group id if known, otherwise its name, compared case-insensitively.
        /// </summary>
        /// <param name="element">A group element.</param>
        public static string CatalogGroupKey(WfReqElement element)
        {
            return element.FlowNetworkGroupId is > 0
                ? $"{kIdKeyPrefix}{element.FlowNetworkGroupId}"
                : NameKey(element.GroupName ?? "");
        }

        /// <summary>
        /// Resolves the member ranges of catalog group elements, in requests of at most
        /// <see cref="FlowGroupResolutionParameters.MaxSelectors"/> selectors. A group the catalog does not know gets no
        /// entry; groups of the same name on several managements are merged.
        /// </summary>
        /// <param name="groupElements">Catalog group elements, see <see cref="CatalogGroupReferences"/>.</param>
        /// <param name="resolve">Resolves one request of Flow groups.</param>
        /// <returns>The member ranges per <see cref="CatalogGroupKey"/>.</returns>
        public static async Task<Dictionary<string, List<IPAddressRange>>> ResolveCatalogGroupsAsync(
            IEnumerable<WfReqElement> groupElements,
            Func<FlowGroupResolutionParameters, Task<FlowGroupResolutionResult?>> resolve)
        {
            List<WfReqElement> elements = [.. groupElements];
            List<long> ids = [.. elements.Where(element => element.FlowNetworkGroupId is > 0)
                .Select(element => element.FlowNetworkGroupId!.Value).Distinct()];
            List<string> names = [.. elements.Where(element => element.FlowNetworkGroupId is not > 0)
                .Select(element => element.GroupName!.Trim()).Distinct(StringComparer.OrdinalIgnoreCase)];
            Dictionary<string, List<IPAddressRange>> rangesByKey = [];
            foreach (long[] chunk in ids.Chunk(FlowGroupResolutionParameters.MaxSelectors))
            {
                FlowGroupResolutionResult? result = await resolve(new FlowGroupResolutionParameters { NetworkGroupIds = [.. chunk] });
                AddGroups(rangesByKey, result, group => $"{kIdKeyPrefix}{group.Id}");
            }
            foreach (string[] chunk in names.Chunk(FlowGroupResolutionParameters.MaxSelectors))
            {
                FlowGroupResolutionResult? result = await resolve(new FlowGroupResolutionParameters { NetworkGroupNames = [.. chunk] });
                AddGroups(rangesByKey, result, group => NameKey(group.Name));
            }
            return rangesByKey;
        }

        /// <summary>
        /// Returns the address ranges of the elements of one side of a request task.
        /// </summary>
        /// <param name="task">The request task.</param>
        /// <param name="field">Source or destination.</param>
        /// <param name="ticketTasks">All tasks of the ticket.</param>
        /// <param name="catalogGroupRanges">Member ranges of catalog groups, see <see cref="ResolveCatalogGroupsAsync"/>.</param>
        public static List<IPAddressRange> SideRanges(WfReqTask task, ElemFieldType field, IReadOnlyCollection<WfReqTask> ticketTasks,
            IReadOnlyDictionary<string, List<IPAddressRange>> catalogGroupRanges)
        {
            return [.. task.Elements
                .Where(element => element.Field == field.ToString())
                .SelectMany(element => ElementRanges(element, ticketTasks, catalogGroupRanges))];
        }

        /// <summary>
        /// Returns the address ranges behind one element: its own address, or the ranges of the object or group it stands for.
        /// </summary>
        /// <param name="element">A source or destination element.</param>
        /// <param name="ticketTasks">All tasks of the ticket.</param>
        /// <param name="catalogGroupRanges">Member ranges of catalog groups, see <see cref="ResolveCatalogGroupsAsync"/>.</param>
        /// <returns>The ranges; empty if the element cannot be resolved.</returns>
        public static List<IPAddressRange> ElementRanges(WfReqElement element, IReadOnlyCollection<WfReqTask> ticketTasks,
            IReadOnlyDictionary<string, List<IPAddressRange>> catalogGroupRanges)
        {
            List<IPAddressRange> ranges = [];
            AddElementRanges(element, ticketTasks, catalogGroupRanges, [], ranges);
            return ranges;
        }

        private static void AddElementRanges(WfReqElement element, IReadOnlyCollection<WfReqTask> ticketTasks,
            IReadOnlyDictionary<string, List<IPAddressRange>> catalogGroupRanges, HashSet<long> groupPath, List<IPAddressRange> ranges)
        {
            WfReqElement resolved = WfObjectTaskHelper.ResolveReferencedElement(element, ticketTasks);
            IPAddressRange? ownRange = resolved.GetIpRange();
            if (ownRange != null)
            {
                ranges.Add(ownRange);
                return;
            }

            List<WfReqTask> groupTasks = FindTicketGroupTasks(element, ticketTasks);
            if (groupTasks.Count > 0)
            {
                AddGroupMemberRanges(groupTasks, ticketTasks, catalogGroupRanges, groupPath, ranges);
            }
            else if (IsNetworkField(element.Field)
                && catalogGroupRanges.TryGetValue(CatalogGroupKey(element), out List<IPAddressRange>? memberRanges))
            {
                ranges.AddRange(memberRanges);
            }
        }

        private static void AddGroupMemberRanges(List<WfReqTask> groupTasks, IReadOnlyCollection<WfReqTask> ticketTasks,
            IReadOnlyDictionary<string, List<IPAddressRange>> catalogGroupRanges, HashSet<long> groupPath, List<IPAddressRange> ranges)
        {
            foreach (WfReqTask groupTask in groupTasks.Where(task => groupPath.Count < kMaxGroupDepth && !groupPath.Contains(task.Id)))
            {
                groupPath.Add(groupTask.Id);
                foreach (WfReqElement member in GroupMembers(groupTask))
                {
                    AddElementRanges(member, ticketTasks, catalogGroupRanges, groupPath, ranges);
                }
                groupPath.Remove(groupTask.Id);
            }
        }

        /// <summary>
        /// Finds the group tasks of the ticket an element stands for: the referenced one, or those ordering a group of the
        /// element's group name.
        /// </summary>
        private static List<WfReqTask> FindTicketGroupTasks(WfReqElement element, IReadOnlyCollection<WfReqTask> ticketTasks)
        {
            if (!IsNetworkField(element.Field))
            {
                return [];
            }
            if (element.ObjectTaskId is > 0)
            {
                return [.. ticketTasks.Where(task => task.Id == element.ObjectTaskId && IsNetworkGroupTask(task))];
            }
            string groupName = element.GroupName?.Trim() ?? "";
            if (groupName.Length == 0)
            {
                return [];
            }
            return [.. ticketTasks.Where(task => IsNetworkGroupTask(task) && OrdersGroup(task, groupName))];
        }

        private static bool OrdersGroup(WfReqTask groupTask, string groupName)
        {
            return string.Equals(groupTask.GetAddInfoValue(AdditionalInfoKeys.GrpName).Trim(), groupName, StringComparison.OrdinalIgnoreCase)
                || GroupMembers(groupTask).Any(member => string.Equals(member.GroupName?.Trim(), groupName, StringComparison.OrdinalIgnoreCase));
        }

        private static IEnumerable<WfReqElement> GroupMembers(WfReqTask groupTask)
        {
            return groupTask.Elements.Where(member => member.Field == ElemFieldType.source.ToString()
                && member.RequestAction != RequestAction.delete.ToString());
        }

        private static bool IsNetworkGroupTask(WfReqTask task)
        {
            return (task.TaskType == WfTaskType.group_create.ToString() || task.TaskType == WfTaskType.group_modify.ToString())
                && task.Elements.Any(member => member.Field == ElemFieldType.source.ToString());
        }

        private static bool IsNetworkField(string field)
        {
            return field == ElemFieldType.source.ToString() || field == ElemFieldType.destination.ToString();
        }

        /// <summary>A group name is used as catalog selector only for elements that stand for the group itself.</summary>
        private static bool IsNamedCatalogGroup(WfReqElement element)
        {
            return element.FlowNetworkObjectId is not > 0
                && element.NetworkId is not > 0
                && !string.IsNullOrWhiteSpace(element.GroupName)
                && (string.IsNullOrWhiteSpace(element.Name)
                    || string.Equals(element.Name.Trim(), element.GroupName.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        private static void AddGroups(Dictionary<string, List<IPAddressRange>> rangesByKey, FlowGroupResolutionResult? result,
            Func<FlowNetworkGroupResolution, string> keyOf)
        {
            foreach (FlowNetworkGroupResolution group in result?.NetworkGroups ?? [])
            {
                string key = keyOf(group);
                if (!rangesByKey.TryGetValue(key, out List<IPAddressRange>? ranges))
                {
                    ranges = [];
                    rangesByKey[key] = ranges;
                }
                foreach (FlowNetworkMemberResolution member in group.Members)
                {
                    if (IpOperations.TryParseIPRange(member.IpStart, member.IpEnd, out IPAddressRange? range) && range != null)
                    {
                        ranges.Add(range);
                    }
                }
            }
        }

        private static string NameKey(string name) => $"{kNameKeyPrefix}{name.Trim().ToUpperInvariant()}";
    }
}
