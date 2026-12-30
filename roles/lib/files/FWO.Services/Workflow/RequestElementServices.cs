using FWO.Data.Middleware;
using FWO.Data.Workflow;

namespace FWO.Services.Workflow
{
    /// <summary>
    /// Determines the services behind the service elements of request tasks, in the same way as
    /// <see cref="RequestElementRanges"/> does for addresses: an element without port or protocol of its own is resolved
    /// as the service object task it refers to, as the members of the service group ordered in the ticket under the
    /// referenced task, its group name or (without one) its name, or as the members of the Flow catalog service group of
    /// that id or name. Nested groups are expanded and members removed by a group change are left out.
    /// Rule positioning resolves strictly instead, see CreationRuleServiceResolver.
    /// </summary>
    public static class RequestElementServices
    {
        private const string kIdKeyPrefix = "id:";
        private const string kNameKeyPrefix = "name:";
        private const string kServiceField = nameof(ElemFieldType.service);

        private static readonly RequestElementGroupKind kServiceGroups = new(TicketGroupTasks,
            groupTask => RequestElementGroupWalker.ActiveMembers(groupTask, kServiceField),
            element => element.Field == kServiceField);

        /// <summary>
        /// Whether the element is a service group without port or protocol that is not ordered in the ticket, so that
        /// only the Flow catalog knows its members.
        /// </summary>
        /// <param name="element">A service element.</param>
        /// <param name="ticketTasks">All tasks of the ticket.</param>
        public static bool IsCatalogGroupReference(WfReqElement element, IReadOnlyCollection<WfReqTask> ticketTasks)
        {
            return element.Field == kServiceField
                && element.ObjectTaskId is not > 0
                && !HasServiceData(element)
                && (element.FlowServiceGroupId is > 0 || RequestElementGroupWalker.NamesTheGroupItself(element))
                && TicketGroupTasks(element, ticketTasks).Count == 0;
        }

        /// <summary>
        /// Returns the service elements of all tasks that only the Flow catalog can resolve, see <see cref="IsCatalogGroupReference"/>.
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
        /// Key of a catalog service group element: its Flow group id if known, otherwise its name, compared case-insensitively.
        /// </summary>
        /// <param name="element">A service group element.</param>
        public static string CatalogGroupKey(WfReqElement element)
        {
            return element.FlowServiceGroupId is > 0
                ? $"{kIdKeyPrefix}{element.FlowServiceGroupId}"
                : NameKey(element.GroupName ?? "");
        }

        /// <summary>
        /// Resolves the members of catalog service group elements, in requests of at most
        /// <see cref="FlowGroupResolutionParameters.MaxSelectors"/> selectors. A group the catalog does not know gets no
        /// entry; groups of the same name on several managements are merged.
        /// </summary>
        /// <param name="groupElements">Catalog service group elements, see <see cref="CatalogGroupReferences"/>.</param>
        /// <param name="resolve">Resolves one request of Flow groups.</param>
        /// <returns>The members per <see cref="CatalogGroupKey"/>, as service elements.</returns>
        public static async Task<Dictionary<string, List<WfReqElement>>> ResolveCatalogGroupMembersAsync(
            IEnumerable<WfReqElement> groupElements,
            Func<FlowGroupResolutionParameters, Task<FlowGroupResolutionResult?>> resolve)
        {
            List<WfReqElement> elements = [.. groupElements];
            List<long> ids = [.. elements.Where(element => element.FlowServiceGroupId is > 0)
                .Select(element => element.FlowServiceGroupId!.Value).Distinct()];
            List<string> names = [.. elements.Where(element => element.FlowServiceGroupId is not > 0)
                .Select(element => element.GroupName!.Trim()).Distinct(StringComparer.OrdinalIgnoreCase)];
            Dictionary<string, List<WfReqElement>> membersByKey = [];
            foreach (long[] chunk in ids.Chunk(FlowGroupResolutionParameters.MaxSelectors))
            {
                FlowGroupResolutionResult? result = await resolve(new FlowGroupResolutionParameters { ServiceGroupIds = [.. chunk] });
                AddGroups(membersByKey, result, group => $"{kIdKeyPrefix}{group.Id}");
            }
            foreach (string[] chunk in names.Chunk(FlowGroupResolutionParameters.MaxSelectors))
            {
                FlowGroupResolutionResult? result = await resolve(new FlowGroupResolutionParameters { ServiceGroupNames = [.. chunk] });
                AddGroups(membersByKey, result, group => NameKey(group.Name));
            }
            return membersByKey;
        }

        /// <summary>
        /// Whether the element stands for a service group ordered in the ticket, see <see cref="TicketGroupTasks"/>.
        /// </summary>
        /// <param name="element">A service element, or a member of a group task.</param>
        /// <param name="ticketTasks">All tasks of the ticket.</param>
        public static bool IsTicketGroupReference(WfReqElement element, IReadOnlyCollection<WfReqTask> ticketTasks)
        {
            return TicketGroupTasks(element, ticketTasks).Count > 0;
        }

        /// <summary>
        /// Returns the service group tasks of the ticket an element stands for: the referenced one, those ordering the
        /// Flow service group of the element's id, or (for a task that records no group id, or an element without one)
        /// those ordering a group of the element's group name, see <see cref="RequestElementGroupWalker.StandsForGroupTask"/>.
        /// An element without group name, port, protocol or object id stands for a group ordered under its name.
        /// </summary>
        /// <param name="element">A service element, or a member of a group task.</param>
        /// <param name="ticketTasks">All tasks of the ticket.</param>
        /// <returns>The group tasks; empty if the element stands for no service group ordered in the ticket.</returns>
        public static List<WfReqTask> TicketGroupTasks(WfReqElement element, IReadOnlyCollection<WfReqTask> ticketTasks)
        {
            if (element.Field != kServiceField)
            {
                return [];
            }
            if (element.ObjectTaskId is > 0)
            {
                return [.. ticketTasks.Where(task => task.Id == element.ObjectTaskId && IsServiceGroupTask(task))];
            }
            string groupName = TicketGroupName(element);
            if (groupName.Length == 0 && element.FlowServiceGroupId is not > 0)
            {
                return [];
            }
            return [.. ticketTasks.Where(task => IsServiceGroupTask(task)
                && RequestElementGroupWalker.StandsForGroupTask(task, element.FlowServiceGroupId, groupName, kServiceField)
                && !RequestElementGroupWalker.IsNestedCatalogGroupOf(element, element.FlowServiceGroupId, task))];
        }

        /// <summary>
        /// Returns the concrete services behind one element: the element itself (or the service object it refers to) if
        /// it has a port, protocol or service object, otherwise the members of the ticket group or catalog group it stands
        /// for, nested groups expanded and members removed by a group change left out. Members of a catalog group get the
        /// field, task and request action of the element.
        /// </summary>
        /// <param name="element">A service element.</param>
        /// <param name="ticketTasks">All tasks of the ticket.</param>
        /// <param name="catalogGroupMembers">Members of catalog service groups, see <see cref="ResolveCatalogGroupMembersAsync"/>.</param>
        /// <param name="keepUnresolved">Whether an element that is neither concrete, a ticket group nor a catalog group
        /// with resolved members is kept as it is (e.g. to display it by name), instead of being left out.</param>
        /// <returns>The services; empty if the element cannot be resolved (and is not kept).</returns>
        public static List<WfReqElement> ElementMembers(WfReqElement element, IReadOnlyCollection<WfReqTask> ticketTasks,
            IReadOnlyDictionary<string, List<WfReqElement>> catalogGroupMembers, bool keepUnresolved = false)
        {
            List<WfReqElement> members = [];
            RequestElementGroupWalker.AddLeaves(element, ticketTasks, kServiceGroups, new RequestElementLeafSelectors<WfReqElement>(
                resolved => HasServiceData(resolved) ? resolved : null,
                groupElement => catalogGroupMembers.TryGetValue(CatalogGroupKey(groupElement), out List<WfReqElement>? groupMembers)
                    ? groupMembers.Select(member => RequestElementGroupWalker.AsMemberOf(member, groupElement))
                    : null,
                keepUnresolved ? resolved => resolved : null),
                [], members);
            return members;
        }

        /// <summary>
        /// Whether the element is a concrete service: with port, protocol or a service object. Protocol 0 counts as none,
        /// as a group element built without protocol carries it (see <see cref="NwServiceElement.HasProtocol"/>).
        /// </summary>
        private static bool HasServiceData(WfReqElement element)
        {
            return element.Port.HasValue
                || element.PortEnd.HasValue
                || element.ProtoId is > 0
                || element.ServiceId is > 0
                || element.FlowServiceObjectId is > 0;
        }

        private static string TicketGroupName(WfReqElement element)
        {
            if (!string.IsNullOrWhiteSpace(element.GroupName))
            {
                return element.GroupName.Trim();
            }
            return HasServiceData(element) || element.FlowServiceGroupId is > 0 ? "" : element.Name?.Trim() ?? "";
        }

        private static bool IsServiceGroupTask(WfReqTask task)
        {
            return RequestElementGroupWalker.IsGroupTask(task) && task.Elements.Any(member => member.Field == kServiceField);
        }

        private static void AddGroups(Dictionary<string, List<WfReqElement>> membersByKey, FlowGroupResolutionResult? result,
            Func<FlowServiceGroupResolution, string> keyOf)
        {
            foreach (FlowServiceGroupResolution group in result?.ServiceGroups ?? [])
            {
                string key = keyOf(group);
                if (!membersByKey.TryGetValue(key, out List<WfReqElement>? members))
                {
                    members = [];
                    membersByKey[key] = members;
                }
                members.AddRange(group.Members.Select(member => new WfReqElement
                {
                    Field = kServiceField,
                    Name = member.Name,
                    Port = member.PortStart,
                    PortEnd = member.PortEnd,
                    ProtoId = member.ProtoId,
                    FlowServiceObjectId = member.Id > 0 ? member.Id : null
                }));
            }
        }

        private static string NameKey(string name) => $"{kNameKeyPrefix}{name.Trim().ToUpperInvariant()}";
    }
}
