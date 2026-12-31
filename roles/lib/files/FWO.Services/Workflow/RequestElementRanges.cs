using FWO.Basics;
using FWO.Data.Middleware;
using FWO.Data.Workflow;
using NetTools;

namespace FWO.Services.Workflow
{
    /// <summary>
    /// Determines the addresses behind the source and destination elements of request tasks, for the path analysis, the
    /// zone display, the expanded group views and clean-zone bundling. An element without an address of its own is
    /// resolved as follows: a reference to an object or group task of the ticket gives the requested object or the group
    /// members, a group ordered in the ticket under the element's group name (or, without one, its name) gives its
    /// members, and any other group (e.g. an app role or network area that already exists on the firewall) gives the
    /// members of the Flow catalog group of that id or name. Nested groups are expanded and members superseded or removed
    /// by a group change are left out, as in rule positioning (see <see cref="RequestGroupMembership"/>); what cannot be
    /// resolved gives nothing.
    /// Rule positioning resolves strictly instead (see CreationRuleNetworkInputResolver): it fails rather than leave out
    /// what it cannot resolve, and it applies a group change to the catalog's current members.
    /// </summary>
    public static class RequestElementRanges
    {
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
                && TicketGroupTasks(element, ticketTasks).Count == 0;
        }

        /// <summary>
        /// Whether the element stands for a network group ordered in the ticket, see <see cref="TicketGroupTasks"/>.
        /// </summary>
        /// <param name="element">A source or destination element, or a member of a group task.</param>
        /// <param name="ticketTasks">All tasks of the ticket.</param>
        public static bool IsTicketGroupReference(WfReqElement element, IReadOnlyCollection<WfReqTask> ticketTasks)
        {
            return TicketGroupTasks(element, ticketTasks).Count > 0;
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
            return CatalogGroupRanges(await ResolveCatalogGroupMembersAsync(groupElements, resolve));
        }

        /// <summary>
        /// Resolves the members of catalog group elements like <see cref="ResolveCatalogGroupsAsync"/>, keeping the name
        /// and Flow object id of each member with a usable address, so that they can be displayed.
        /// </summary>
        /// <param name="groupElements">Catalog group elements, see <see cref="CatalogGroupReferences"/>.</param>
        /// <param name="resolve">Resolves one request of Flow groups.</param>
        /// <returns>The members per <see cref="CatalogGroupKey"/>, as source elements with their address.</returns>
        public static async Task<Dictionary<string, List<WfReqElement>>> ResolveCatalogGroupMembersAsync(
            IEnumerable<WfReqElement> groupElements,
            Func<FlowGroupResolutionParameters, Task<FlowGroupResolutionResult?>> resolve)
        {
            List<WfReqElement> elements = [.. groupElements];
            List<long> ids = [.. elements.Where(element => element.FlowNetworkGroupId is > 0)
                .Select(element => element.FlowNetworkGroupId!.Value).Distinct()];
            List<string> names = [.. elements.Where(element => element.FlowNetworkGroupId is not > 0)
                .Select(element => element.GroupName!.Trim()).Distinct(StringComparer.OrdinalIgnoreCase)];
            Dictionary<string, List<WfReqElement>> membersByKey = [];
            foreach (long[] chunk in ids.Chunk(FlowGroupResolutionParameters.MaxSelectors))
            {
                FlowGroupResolutionResult? result = await resolve(new FlowGroupResolutionParameters { NetworkGroupIds = [.. chunk] });
                AddGroups(membersByKey, result, group => $"{kIdKeyPrefix}{group.Id}");
            }
            foreach (string[] chunk in names.Chunk(FlowGroupResolutionParameters.MaxSelectors))
            {
                FlowGroupResolutionResult? result = await resolve(new FlowGroupResolutionParameters { NetworkGroupNames = [.. chunk] });
                AddGroups(membersByKey, result, group => NameKey(group.Name));
            }
            return membersByKey;
        }

        /// <summary>
        /// Returns the address ranges of resolved catalog group members, see <see cref="ResolveCatalogGroupMembersAsync"/>.
        /// </summary>
        /// <param name="catalogGroupMembers">The members per <see cref="CatalogGroupKey"/>.</param>
        /// <returns>The member ranges per <see cref="CatalogGroupKey"/>.</returns>
        public static Dictionary<string, List<IPAddressRange>> CatalogGroupRanges(
            IReadOnlyDictionary<string, List<WfReqElement>> catalogGroupMembers)
        {
            return catalogGroupMembers.ToDictionary(group => group.Key,
                group => group.Value.Select(member => member.GetIpRange()).OfType<IPAddressRange>().ToList());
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
            return SideRanges(task, field, ticketTasks, catalogGroupRanges, out _);
        }

        /// <summary>
        /// Returns the address ranges of the elements of one side of a request task like
        /// <see cref="SideRanges(WfReqTask, ElemFieldType, IReadOnlyCollection{WfReqTask}, IReadOnlyDictionary{string, List{IPAddressRange}})"/>,
        /// and whether they are complete: a catalog group behind an element, also nested in a group of the ticket, whose
        /// members are not in <paramref name="catalogGroupRanges"/> (e.g. because its request failed or the catalog does
        /// not know it) makes them incomplete. A catalog group known to have no members does not.
        /// </summary>
        /// <param name="task">The request task.</param>
        /// <param name="field">Source or destination.</param>
        /// <param name="ticketTasks">All tasks of the ticket.</param>
        /// <param name="catalogGroupRanges">Member ranges of catalog groups, see <see cref="ResolveCatalogGroupsAsync"/>.</param>
        /// <param name="complete">Whether the members of every catalog group behind the side are known.</param>
        public static List<IPAddressRange> SideRanges(WfReqTask task, ElemFieldType field, IReadOnlyCollection<WfReqTask> ticketTasks,
            IReadOnlyDictionary<string, List<IPAddressRange>> catalogGroupRanges, out bool complete)
        {
            bool allCatalogGroupsKnown = true;
            List<IPAddressRange> ranges = [.. task.Elements
                .Where(element => element.Field == field.ToString())
                .SelectMany(element => ElementRanges(element, ticketTasks, catalogGroupRanges, () => allCatalogGroupsKnown = false))];
            complete = allCatalogGroupsKnown;
            return ranges;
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
            return ElementRanges(element, ticketTasks, catalogGroupRanges, () => { });
        }

        /// <summary>
        /// Returns the address ranges behind one element like <see cref="ElementRanges(WfReqElement, IReadOnlyCollection{WfReqTask}, IReadOnlyDictionary{string, List{IPAddressRange}})"/>,
        /// and whether they are complete: a catalog group behind the element, also nested in a group of the ticket, whose
        /// members are not in <paramref name="catalogGroupRanges"/> (e.g. because its request failed or the catalog does
        /// not know it) makes them incomplete. A catalog group known to have no members does not.
        /// </summary>
        /// <param name="element">A source or destination element.</param>
        /// <param name="ticketTasks">All tasks of the ticket.</param>
        /// <param name="catalogGroupRanges">Member ranges of catalog groups, see <see cref="ResolveCatalogGroupsAsync"/>.</param>
        /// <param name="complete">Whether the members of every catalog group behind the element are known.</param>
        public static List<IPAddressRange> ElementRanges(WfReqElement element, IReadOnlyCollection<WfReqTask> ticketTasks,
            IReadOnlyDictionary<string, List<IPAddressRange>> catalogGroupRanges, out bool complete)
        {
            bool allCatalogGroupsKnown = true;
            List<IPAddressRange> ranges = ElementRanges(element, ticketTasks, catalogGroupRanges, () => allCatalogGroupsKnown = false);
            complete = allCatalogGroupsKnown;
            return ranges;
        }

        /// <summary>
        /// Returns the address ranges behind one element like <see cref="ElementRanges(WfReqElement, IReadOnlyCollection{WfReqTask}, IReadOnlyDictionary{string, List{IPAddressRange}})"/>,
        /// reporting each catalog group whose members are not known.
        /// </summary>
        /// <param name="element">A source or destination element.</param>
        /// <param name="ticketTasks">All tasks of the ticket.</param>
        /// <param name="catalogGroupRanges">Member ranges of catalog groups.</param>
        /// <param name="catalogGroupUnknown">Called for a catalog group whose members are not in catalogGroupRanges.</param>
        private static List<IPAddressRange> ElementRanges(WfReqElement element, IReadOnlyCollection<WfReqTask> ticketTasks,
            IReadOnlyDictionary<string, List<IPAddressRange>> catalogGroupRanges, Action catalogGroupUnknown)
        {
            List<IPAddressRange> ranges = [];
            RequestElementGroupWalker.AddLeaves(element, ticketTasks, kNetworkGroups, new RequestElementLeafSelectors<IPAddressRange>(
                resolved => resolved.GetIpRange(),
                groupElement =>
                {
                    if (catalogGroupRanges.TryGetValue(CatalogGroupKey(groupElement), out List<IPAddressRange>? memberRanges))
                    {
                        return memberRanges;
                    }
                    if (IsCatalogGroupSelector(groupElement))
                    {
                        catalogGroupUnknown();
                    }
                    return null;
                }),
                [], ranges);
            return ranges;
        }

        /// <summary>
        /// Returns the elements with an address behind one element, resolved in the same way as
        /// <see cref="ElementRanges"/>: the element itself (or the object it refers to) if it has an address, otherwise
        /// the members of the ticket group or catalog group it stands for, nested groups expanded and members removed by a
        /// group change left out. Members of a catalog group get the field, task and request action of the element.
        /// </summary>
        /// <param name="element">A source or destination element.</param>
        /// <param name="ticketTasks">All tasks of the ticket.</param>
        /// <param name="catalogGroupMembers">Members of catalog groups, see <see cref="ResolveCatalogGroupMembersAsync"/>.</param>
        /// <param name="keepUnresolved">Whether an element without address that is neither a ticket group nor a catalog
        /// group with resolved members is kept as it is (e.g. to display it by name), instead of being left out.</param>
        /// <returns>The elements; empty if the element cannot be resolved (and is not kept).</returns>
        public static List<WfReqElement> ElementMembers(WfReqElement element, IReadOnlyCollection<WfReqTask> ticketTasks,
            IReadOnlyDictionary<string, List<WfReqElement>> catalogGroupMembers, bool keepUnresolved = false)
        {
            List<WfReqElement> members = [];
            RequestElementGroupWalker.AddLeaves(element, ticketTasks, kNetworkGroups, new RequestElementLeafSelectors<WfReqElement>(
                resolved => resolved.GetIpRange() != null ? resolved : null,
                groupElement => catalogGroupMembers.TryGetValue(CatalogGroupKey(groupElement), out List<WfReqElement>? groupMembers)
                    ? groupMembers.Select(member => RequestElementGroupWalker.AsMemberOf(member, groupElement))
                    : null,
                keepUnresolved ? resolved => resolved : null),
                [], members);
            return members;
        }

        private static readonly RequestElementGroupKind kNetworkGroups = new(TicketGroupTasks, GroupMembers,
            element => IsNetworkField(element.Field));

        /// <summary>
        /// Returns the network group tasks of the ticket an element stands for: the referenced one, those ordering the
        /// Flow group of the element's id, or (only if there is none, among the tasks that record no group id) those
        /// ordering a group of the element's group name, see <see cref="RequestElementGroupWalker.SelectGroupTasks"/>.
        /// An element without group name, address or object id stands for a group ordered under its name.
        /// </summary>
        /// <param name="element">A source or destination element, or a member of a group task.</param>
        /// <param name="ticketTasks">All tasks of the ticket.</param>
        /// <returns>The group tasks; empty if the element stands for no group ordered in the ticket.</returns>
        public static List<WfReqTask> TicketGroupTasks(WfReqElement element, IReadOnlyCollection<WfReqTask> ticketTasks)
        {
            if (!IsNetworkField(element.Field))
            {
                return [];
            }
            if (element.ObjectTaskId is > 0)
            {
                return [.. ticketTasks.Where(task => task.Id == element.ObjectTaskId && IsNetworkGroupTask(task))];
            }
            string groupName = TicketGroupName(element);
            if (groupName.Length == 0 && element.FlowNetworkGroupId is not > 0)
            {
                return [];
            }
            return RequestElementGroupWalker.SelectGroupTasks(ticketTasks.Where(task => IsNetworkGroupTask(task)
                && !RequestElementGroupWalker.IsNestedCatalogGroupOf(element, element.FlowNetworkGroupId, task)),
                element.FlowNetworkGroupId, groupName, kMemberField);
        }

        private static string TicketGroupName(WfReqElement element)
        {
            if (!string.IsNullOrWhiteSpace(element.GroupName))
            {
                return element.GroupName.Trim();
            }
            bool isConcreteObject = element.GetIpRange() != null
                || element.NetworkId is > 0
                || element.FlowNetworkObjectId is > 0
                || element.FlowNetworkGroupId is > 0;
            return isConcreteObject ? "" : element.Name?.Trim() ?? "";
        }

        /// <summary>Group tasks store their network members in the source field, whatever side the group is used on.</summary>
        private const string kMemberField = nameof(ElemFieldType.source);

        /// <summary>
        /// The members of a group task in effect after its change, as rule positioning folds them (see
        /// <see cref="RequestGroupMembership"/>): a superseded or removed member is left out.
        /// </summary>
        private static List<WfReqElement> GroupMembers(WfReqTask groupTask)
        {
            return RequestGroupMembership.EffectiveMembers(groupTask.Elements.Where(member => member.Field == kMemberField));
        }

        private static bool IsNetworkGroupTask(WfReqTask task)
        {
            return RequestElementGroupWalker.IsGroupTask(task) && task.Elements.Any(member => member.Field == kMemberField);
        }

        private static bool IsNetworkField(string field)
        {
            return field == ElemFieldType.source.ToString() || field == ElemFieldType.destination.ToString();
        }

        /// <summary>
        /// Whether a group element the walker reaches selects a catalog group, i.e. its members are asked for, see
        /// <see cref="IsCatalogGroupReference"/>.
        /// </summary>
        private static bool IsCatalogGroupSelector(WfReqElement element)
        {
            return element.ObjectTaskId is not > 0 && (element.FlowNetworkGroupId is > 0 || IsNamedCatalogGroup(element));
        }

        /// <summary>A group name is used as catalog selector only for elements that stand for the group itself.</summary>
        private static bool IsNamedCatalogGroup(WfReqElement element)
        {
            return element.FlowNetworkObjectId is not > 0
                && element.NetworkId is not > 0
                && RequestElementGroupWalker.NamesTheGroupItself(element);
        }

        private static void AddGroups(Dictionary<string, List<WfReqElement>> membersByKey, FlowGroupResolutionResult? result,
            Func<FlowNetworkGroupResolution, string> keyOf)
        {
            foreach (FlowNetworkGroupResolution group in result?.NetworkGroups ?? [])
            {
                string key = keyOf(group);
                if (!membersByKey.TryGetValue(key, out List<WfReqElement>? members))
                {
                    members = [];
                    membersByKey[key] = members;
                }
                foreach (FlowNetworkMemberResolution member in group.Members)
                {
                    if (IpOperations.TryParseIPRange(member.IpStart, member.IpEnd, out IPAddressRange? range) && range != null)
                    {
                        members.Add(new WfReqElement
                        {
                            Field = ElemFieldType.source.ToString(),
                            Name = member.Name,
                            IpString = member.IpStart,
                            IpEnd = member.IpEnd,
                            FlowNetworkObjectId = member.Id > 0 ? member.Id : null
                        });
                    }
                }
            }
        }

        private static string NameKey(string name) => $"{kNameKeyPrefix}{name.Trim().ToUpperInvariant()}";
    }
}
