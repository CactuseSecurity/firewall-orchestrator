using FWO.Api.Client.Queries;
using FWO.Data.Flow;
using FWO.Data.Workflow;
using FWO.Logging;

namespace FWO.Services.Workflow
{
    /// <summary>
    /// Replaces an existing Flow group by the group a group_modify task stores.
    /// </summary>
    /// <remarks>
    /// Flow entries are identified by the hash of their content. A changed group is therefore a new group, and every
    /// access that uses the old group needs a new version that uses the new group: it is stored in state requested,
    /// as the change itself, while the old access stays until the import of the firewall shows it removed, as for a
    /// rule changed on the firewall. Request elements of the same run that name the old group by id resolve to the
    /// new group, and the old group is no longer offered in the request module. The versions are stored once all group
    /// payloads of a run are stored, so an access that uses several changed groups gets one version with all new groups.
    /// The group with the members of the change may already exist, because the hash does not include the name. A group
    /// of the same name is used and, if it is no longer offered, offered again: this is the case when a change is
    /// undone. A group of another name is not taken over, so the change is refused instead of moving the accesses to
    /// another group.
    /// The access hash is unique as well and does not include groups, state or owner. Before anything of the change is
    /// stored, each new access version is therefore checked: a stored access with its hash must be live, have the same
    /// owner and use the same groups, otherwise the change is refused, so that the old group is never hidden while a
    /// live access has no version with the new group.
    /// An access stores the objects it uses directly together with the members of its groups, so the new version cannot
    /// tell them apart: an object that the access uses directly and that the change removes from the group is dropped
    /// from the new version, see issue #6005.
    /// </remarks>
    public partial class FlowDbCreator
    {
        private const string kGroupMatchesOtherGroupTextKey = "flow_creation_group_matches_other_group";
        private const string kGroupAccessVersionTextKey = "flow_creation_group_access_version_refused";

        /// <summary>
        /// A separate set of indexes for validating the whole ticket. Each new entry gets a distinct temporary
        /// identity so identical flattened accesses can still be distinguished by their group links.
        /// </summary>
        private sealed class FlowPreview(FlowSyncFlowDataInput input) : FlowSyncFlowData(input)
        {
            private long nextId;
            public Dictionary<string, AccessVersion> Versions { get; } = [];

            /// <summary>Allocates an id outside the positive range of stored Flow entries.</summary>
            public long NextId() => --nextId;
        }

        /// <summary>
        /// Only the original object mappings in the Flow queries are management-specific. Include the mappings
        /// needed by the ticket while planning all changes against one global set of groups and accesses.
        /// </summary>
        private async Task<FlowSyncFlowDataInput> LoadReplacementData(List<FlowCreationPayload> payloads)
        {
            int firstManagement = GetManagementGroupId(payloads[0]);
            FlowSyncFlowDataInput input = await LoadFlowSyncData(firstManagement);
            foreach (IGrouping<int, FlowCreationPayload> management in payloads.GroupBy(GetManagementGroupId))
            {
                if (management.Key == firstManagement)
                {
                    continue;
                }
                var variables = new { mgmId = management.Key };
                if (management.Any(payload => payload.Sources.Concat(payload.Destinations).Any(item => item.OriginalNetworkObjectId.HasValue)))
                {
                    List<FlowNwObject> networks = await apiConnection.SendQueryAsync<List<FlowNwObject>>(FlowQueries.getFlowSyncNwObjects, variables);
                    Dictionary<long, FlowNwObject> byId = input.NwObjects.ToDictionary(item => item.Id);
                    foreach (FlowNwObject network in networks.Where(item => item.Objects?.Count > 0))
                    {
                        (byId[network.Id].Objects ??= []).AddRange(network.Objects!);
                    }
                }
                if (management.Any(payload => payload.Services.Any(item => item.OriginalServiceId.HasValue)))
                {
                    List<FlowSvcObject> services = await apiConnection.SendQueryAsync<List<FlowSvcObject>>(FlowQueries.getFlowSyncSvcObjects, variables);
                    Dictionary<long, FlowSvcObject> byId = input.SvcObjects.ToDictionary(item => item.Id);
                    foreach (FlowSvcObject service in services.Where(item => item.Services?.Count > 0))
                    {
                        (byId[service.Id].Services ??= []).AddRange(service.Services!);
                    }
                }
            }
            return input;
        }

        /// <summary>
        /// Both halves of a split change describe the same final membership. After one half has hidden the
        /// original, the other may only record its own element links to that exact, already applied result.
        /// Resolve members in the preview so a different result cannot create objects or change the catalog.
        /// </summary>
        private async Task<bool> TryLinkCompletedGroupChange(FlowCreationPayload payload, FlowPreview preview)
        {
            long id = payload.ReplacedGroupId!.Value;
            FlowGroup? original = payload.Services.Count > 0
                ? preview.SvcGroupsById.GetValueOrDefault(id)
                : preview.NwGroupsById.GetValueOrDefault(id);
            if (!IsHiddenOriginal(original) || !SameGroupName(original!, payload.GroupName))
            {
                return false;
            }

            List<WfReqTask> siblings = await LoadGroupChangeSiblings(payload);
            FlowGroup? replacement = FindCompletedReplacement(original!, siblings, preview);
            FlowGroupMaps maps = new();
            if (replacement is FlowNwGroup network)
            {
                List<FlowObjectSnapshot> elements = [.. payload.Sources.Concat(payload.Destinations).Where(IsActiveGroupMember)];
                List<FlowNetworkReference> members = await ResolveNetworkReferences(elements, preview, maps, false);
                if (members.Count == elements.Count && MatchesMembers(network, members.Select(member => member.ObjectId)))
                {
                    await UpdateNetworkElementFlowIds(elements, members, network.Id);
                    return true;
                }
            }
            if (replacement is FlowSvcGroup service)
            {
                List<FlowServiceSnapshot> elements = [.. payload.Services.Where(IsActiveGroupMember)];
                List<FlowServiceReference> members = await ResolveServiceReferences(elements, preview, maps, false);
                if (members.Count == elements.Count && MatchesMembers(service, members.Select(member => member.ObjectId)))
                {
                    await UpdateServiceElementFlowIds(elements, members, service.Id);
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// A rule executed separately has no in-memory replacement map. Redirect only its hidden references
        /// with evidence from this ticket. Always preflight the rule if any reference was hidden.
        /// </summary>
        private async Task<bool> ResolvePriorGroupChanges(FlowCreationPayload payload, FlowSyncFlowData context)
        {
            if (payload.TaskType != WfTaskType.access.ToString())
            {
                return false;
            }
            List<WfReqTask>? siblings = null;
            foreach (FlowObjectSnapshot element in payload.Sources.Concat(payload.Destinations))
            {
                if (element.FlowNetworkGroupId is long id && context.NwGroupsById.TryGetValue(id, out FlowNwGroup? group)
                    && IsHiddenOriginal(group))
                {
                    siblings ??= await LoadGroupChangeSiblings(payload);
                    element.FlowNetworkGroupId = FindCompletedReplacement(group, siblings, context)?.Id ?? id;
                }
            }
            foreach (FlowServiceSnapshot element in payload.Services)
            {
                if (element.FlowServiceGroupId is long id && context.SvcGroupsById.TryGetValue(id, out FlowSvcGroup? group)
                    && IsHiddenOriginal(group))
                {
                    siblings ??= await LoadGroupChangeSiblings(payload);
                    element.FlowServiceGroupId = FindCompletedReplacement(group, siblings, context)?.Id ?? id;
                }
            }
            return siblings != null;
        }

        /// <summary>Reload persisted links, including writes made by earlier actions during ticket creation.</summary>
        private async Task<List<WfReqTask>> LoadGroupChangeSiblings(FlowCreationPayload payload)
        {
            if (payload.TicketId is not long id || id <= 0 || payload.OriginRequestTaskIds.Count != 1)
            {
                return [];
            }
            long currentId = payload.OriginRequestTaskIds[0];
            WfTicket? ticket = await apiConnection.SendQueryAsync<WfTicket>(RequestQueries.getTicketById, new { id });
            if (ticket?.Id != id || !ticket.Tasks.Any(task => task.Id == currentId && task.TicketId == id))
            {
                return [];
            }
            return [.. ticket.Tasks.Where(task => task.Id > 0 && task.Id != currentId && task.TicketId == id
                && task.TaskType == WfTaskType.group_modify.ToString())];
        }

        /// <summary>
        /// Only a hidden, otherwise active original can have been superseded. Never revive a retired group.
        /// </summary>
        private static bool IsHiddenOriginal(FlowGroup? group)
        {
            return group is { ShowInRequestModule: false, RemovedDate: null, State: FlowState.Requested or FlowState.Implemented }
                && !string.IsNullOrWhiteSpace(group.Name);
        }

        /// <summary>Use the same name comparison as the initial group change.</summary>
        private static bool SameGroupName(FlowGroup group, string name)
        {
            return string.Equals(group.Name.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Require all verified sibling tasks for the original group to agree on one replacement.
        /// </summary>
        private static FlowGroup? FindCompletedReplacement(FlowGroup original, List<WfReqTask> siblings, FlowSyncFlowData context)
        {
            FlowGroup? result = null;
            foreach (WfReqTask task in siblings.Where(task => GetReplacedGroupId(task) == original.Id
                && SameGroupName(original, task.GetAddInfoValue(AdditionalInfoKeys.GrpName))))
            {
                FlowGroup? group = GetVerifiedSiblingReplacement(original, task, context);
                if (group == null)
                {
                    continue;
                }
                if (result != null && result.Id != group.Id)
                {
                    return null;
                }
                result = group;
            }
            return result;
        }

        /// <summary>
        /// Each active element must link its own object to the same live group of the original kind and name.
        /// The linked objects must cover the entire replacement membership.
        /// </summary>
        private static FlowGroup? GetVerifiedSiblingReplacement(FlowGroup original, WfReqTask task, FlowSyncFlowData context)
        {
            bool service = original is FlowSvcGroup;
            List<WfReqElement> members = [.. task.Elements.Where(element => !element.IsMemberToRemove())];
            if (members.Count == 0 || members.Any(element => (element.Field == ElemFieldType.service.ToString()) != service))
            {
                return null;
            }
            List<long?> groupIds = [.. members.Select(element => service ? element.FlowServiceGroupId : element.FlowNetworkGroupId).Distinct()];
            if (groupIds.Count != 1 || groupIds[0] is not long id)
            {
                return null;
            }
            FlowGroup? group = service ? context.SvcGroupsById.GetValueOrDefault(id) : context.NwGroupsById.GetValueOrDefault(id);
            IEnumerable<long?> objectIds = members.Select(element => service ? element.FlowServiceObjectId : element.FlowNetworkObjectId);
            if (!FlowObjectEligibility.IsLive(group) || !SameGroupName(group!, original.Name) || !MatchesMembers(group!, objectIds))
            {
                return null;
            }
            return group;
        }

        /// <summary>Reject unresolved objects as well as missing or extra members.</summary>
        private static bool MatchesMembers(FlowGroup group, IEnumerable<long?> objectIds)
        {
            HashSet<long?> expected = group is FlowSvcGroup service
                ? [.. service.SvcGroupMembers.Select(member => (long?)member.SvcObjectId)]
                : [.. ((FlowNwGroup)group).NwGroupMembers.Select(member => (long?)member.NwObjectId)];
            return expected.Count > 0 && expected.SetEquals(objectIds);
        }

        /// <summary>
        /// Recheck the stored task's target against the current catalog before resolving any members. The group
        /// can have been withdrawn or renamed since the request was built.
        /// </summary>
        private bool ValidateReplacementTargets(List<FlowCreationPayload> payloads, FlowSyncFlowData context)
        {
            foreach (FlowCreationPayload payload in payloads)
            {
                if (payload.ReplacedGroupId is not long id)
                {
                    continue;
                }
                FlowGroup? target = payload.Services.Count > 0
                    ? context.SvcGroupsById.GetValueOrDefault(id)
                    : context.NwGroupsById.GetValueOrDefault(id);
                if (!FlowObjectEligibility.IsLive(target)
                    || !SameGroupName(target!, payload.GroupName))
                {
                    string reason = DescribeRefusedReplacementTarget(target, payload.GroupName);
                    Log.WriteWarning(LogMessageTitle, $"Refused group change for request tasks {string.Join(",", payload.OriginRequestTaskIds)} because Flow group {id} can no longer be changed: {reason}.");
                    refusals.Add(new FlowCreationRefusal { ReasonTextKey = kIneligibleFlowObjectTextKey, RefusedValue = $"#{id}" });
                    return false;
                }
            }
            return true;
        }

        /// <summary>
        /// Explains why the target of a group change failed the recheck: it is gone, it is no longer live, or it was
        /// renamed since the request was built.
        /// </summary>
        /// <param name="target">The current Flow group, null if it no longer exists.</param>
        /// <param name="requestedName">The group name the request task was built with.</param>
        /// <returns>The reasons for the log.</returns>
        internal static string DescribeRefusedReplacementTarget(FlowGroup? target, string requestedName)
        {
            if (target == null)
            {
                return "it no longer exists";
            }
            if (!FlowObjectEligibility.IsLive(target))
            {
                return FlowObjectEligibility.DescribeWhyNotLive(target);
            }
            return $"its name changed from '{requestedName}' to '{target.Name}'";
        }

        /// <summary>
        /// Returns the network group with the members of a group payload: the existing group with these members, as
        /// far as <see cref="DecideGroupTakeOver"/> allows, or a new group in state requested. A group_modify is
        /// checked before anything is stored, see <see cref="CanStoreAccessVersions"/>.
        /// </summary>
        /// <returns>The group, or null when the payload is refused.</returns>
        private async Task<FlowNwGroup?> ResolveOrInsertNetworkGroup(FlowCreationPayload payload, string groupName, string hash,
            List<long> memberObjectIds, FlowSyncFlowData context)
        {
            // the group hash is derived from the member hashes, so an existing group holds exactly
            // the members of the payload, no matter whether it was loaded or created in this run
            context.NwGroups.TryGetValue(hash, out FlowNwGroup? existingGroup);
            GroupTakeOver takeOver = existingGroup == null ? GroupTakeOver.Use : DecideGroupTakeOver(payload, groupName, existingGroup);
            if (takeOver == GroupTakeOver.Refuse)
            {
                return null;
            }
            if (existingGroup == null)
            {
                return await InsertNetworkGroup(groupName, hash, memberObjectIds, context);
            }
            if (takeOver == GroupTakeOver.Restore && context is not FlowPreview)
            {
                string state = GetRestoredState(existingGroup);
                await apiConnection.SendQueryAsync<FlowNwGroup>(FlowMutations.restoreFlowNwGroup, new { nwgroupId = existingGroup.Id, state });
                MarkRestored(existingGroup, state);
            }
            return existingGroup;
        }

        /// <summary>
        /// Returns the service group with the members of a group payload: the existing group with these members, as
        /// far as <see cref="DecideGroupTakeOver"/> allows, or a new group in state requested. A group_modify is
        /// checked before anything is stored, see <see cref="CanStoreAccessVersions"/>.
        /// </summary>
        /// <returns>The group, or null when the payload is refused.</returns>
        private async Task<FlowSvcGroup?> ResolveOrInsertServiceGroup(FlowCreationPayload payload, string groupName, string hash,
            List<long> memberObjectIds, FlowSyncFlowData context)
        {
            // the group hash is derived from the member hashes, so an existing group holds exactly
            // the members of the payload, no matter whether it was loaded or created in this run
            context.SvcGroups.TryGetValue(hash, out FlowSvcGroup? existingGroup);
            GroupTakeOver takeOver = existingGroup == null ? GroupTakeOver.Use : DecideGroupTakeOver(payload, groupName, existingGroup);
            if (takeOver == GroupTakeOver.Refuse)
            {
                return null;
            }
            if (existingGroup == null)
            {
                return await InsertServiceGroup(groupName, hash, memberObjectIds, context);
            }
            if (takeOver == GroupTakeOver.Restore && context is not FlowPreview)
            {
                string state = GetRestoredState(existingGroup);
                await apiConnection.SendQueryAsync<FlowSvcGroup>(FlowMutations.restoreFlowSvcGroup, new { svcgroupId = existingGroup.Id, state });
                MarkRestored(existingGroup, state);
            }
            return existingGroup;
        }

        /// <summary>
        /// Stores a new network group in state requested and adds it to the loaded flow data.
        /// </summary>
        private async Task<FlowNwGroup> InsertNetworkGroup(string groupName, string hash, List<long> memberObjectIds, FlowSyncFlowData context)
        {
            FlowNwGroupInsert insert = new()
            {
                Name = groupName,
                NwGrpHash = hash,
                State = FlowState.Requested,
                RemovedDate = null,
                ShowInRequestModule = true,
                NwGroupMembers = new FlowNwGroupInsertMembersContainer
                {
                    Data = [.. memberObjectIds.Select(id => new FlowNwGroupMemberInsert { NwObjId = id })]
                }
            };
            FlowNwGroup group = context is FlowPreview preview
                ? new FlowNwGroup { Id = preview.NextId(), ShowInRequestModule = true }
                : (await apiConnection.SendQueryAsync<FlowNwGroupInsertResult>(FlowQueries.insertFlowNwGroups, new { objects = new[] { insert } })).Returning.First();
            group.Name = groupName;
            group.Hash = hash;
            group.NwGroupMembers = BuildNwGroupMembers(group.Id, memberObjectIds, context);
            context.Add(group);
            return group;
        }

        /// <summary>
        /// Stores a new service group in state requested and adds it to the loaded flow data.
        /// </summary>
        private async Task<FlowSvcGroup> InsertServiceGroup(string groupName, string hash, List<long> memberObjectIds, FlowSyncFlowData context)
        {
            FlowSvcGroupInsert insert = new()
            {
                Name = groupName,
                SvcGrpHash = hash,
                State = FlowState.Requested,
                RemovedDate = null,
                ShowInRequestModule = true,
                SvcGroupMembers = new FlowSvcGroupInsertMembersContainer
                {
                    Data = [.. memberObjectIds.Select(id => new FlowSvcGroupMemberInsert { SvcObjId = id })]
                }
            };
            FlowSvcGroup group = context is FlowPreview preview
                ? new FlowSvcGroup { Id = preview.NextId(), ShowInRequestModule = true }
                : (await apiConnection.SendQueryAsync<FlowSvcGroupInsertResult>(FlowQueries.insertFlowSvcGroups, new { objects = new[] { insert } })).Returning.First();
            group.Name = groupName;
            group.Hash = hash;
            group.SvcGroupMembers = BuildSvcGroupMembers(group.Id, memberObjectIds, context);
            context.Add(group);
            return group;
        }

        /// <summary>
        /// Decides how a group payload uses the existing group with its members. Only a group_modify that finds
        /// another group than the one it changes is restricted: to a group of the same name, which is offered again
        /// if needed, while a group of another name is refused and reported.
        /// </summary>
        private GroupTakeOver DecideGroupTakeOver(FlowCreationPayload payload, string groupName, FlowGroup existingGroup)
        {
            if (payload.ReplacedGroupId is not long replacedGroupId || existingGroup.Id == replacedGroupId)
            {
                return GroupTakeOver.Use;
            }
            // Flow groups imported without management names have no name: such a group counts as one of another name.
            bool hasName = !string.IsNullOrWhiteSpace(existingGroup.Name);
            if (!hasName || !SameGroupName(existingGroup, groupName))
            {
                string existingGroupLabel = hasName ? existingGroup.Name : $"#{existingGroup.Id}";
                Log.WriteWarning(LogMessageTitle, $"Refused the change of Flow group {replacedGroupId} '{groupName}' for requestTaskIds={string.Join(",", payload.OriginRequestTaskIds)}, " +
                    $"because Flow group {existingGroup.Id} '{existingGroupLabel}' already has the same members.");
                refusals.Add(new FlowCreationRefusal { ReasonTextKey = kGroupMatchesOtherGroupTextKey, RefusedValue = $"{groupName} = {existingGroupLabel}" });
                return GroupTakeOver.Refuse;
            }
            return FlowObjectEligibility.IsLive(existingGroup) ? GroupTakeOver.Use : GroupTakeOver.Restore;
        }

        /// <summary>
        /// The state of a group that is offered again: implemented while it was not removed, otherwise requested.
        /// </summary>
        private static string GetRestoredState(FlowGroup group)
        {
            return group.RemovedDate == null && group.State == FlowState.Implemented ? FlowState.Implemented : FlowState.Requested;
        }

        /// <summary>
        /// Keeps the loaded group in step with a group that was offered again.
        /// </summary>
        private static void MarkRestored(FlowGroup group, string state)
        {
            group.State = state;
            group.RemovedDate = null;
            group.ShowInRequestModule = true;
            Log.WriteInfo(LogMessageTitle, $"Flow group {group.Id} '{group.Name}' is offered again in state {state}, because a group change brought its members back.");
        }
        /// <summary>
        /// Returns the id of the existing Flow group a group_modify task changes, or null for every other task.
        /// </summary>
        private static long? GetReplacedGroupId(WfReqTask task)
        {
            if (task.TaskType != WfTaskType.group_modify.ToString())
            {
                return null;
            }
            long? groupId = task.GetAddInfoLongValue(AdditionalInfoKeys.GroupId);
            return groupId > 0 ? groupId : null;
        }

        /// <summary>
        /// Validate only the final version of each affected access. An intermediate combination of old and new
        /// groups is never written and can legitimately have the hash of an unrelated historical access.
        /// </summary>
        private bool CanStoreAccessVersions(FlowPreview preview, FlowGroupMaps groupMaps)
        {
            List<GroupReplacement> replacements = GetRunReplacements(groupMaps);
            foreach (FlowAccess access in GetLiveAccessesUsing(replacements, preview))
            {
                AccessVersion? version = TryBuildAccessVersion(access, replacements, preview);
                long? conflict = null;
                if (version != null && TryPlanVersion(version, preview, out conflict))
                {
                    continue;
                }
                FlowAccessContent original = FlowAccessContent.From(access);
                GroupReplacement replacement = replacements.First(original.Uses);
                FlowGroup group = replacement.Kind == ReplacedGroupKind.Network
                    ? preview.NwGroupsById[replacement.OldGroupId]
                    : preview.SvcGroupsById[replacement.OldGroupId];
                string reason = version == null ? $"#{access.Id}" : $"#{access.Id} = #{conflict}";
                return RefuseAccessVersion($"{group.Name}: {reason}");
            }
            return true;
        }

        /// <summary>Reserve each hash for exactly one owner and set of group links in this run.</summary>
        private static bool TryPlanVersion(AccessVersion version, FlowPreview preview, out long? conflict)
        {
            conflict = FindConflictingAccess(version, preview.Versions, preview);
            if (conflict.HasValue)
            {
                return false;
            }
            preview.Versions.TryAdd(version.Hash, version);
            return true;
        }

        /// <summary>Report an unrepresentable access without linking the ticket or changing group visibility.</summary>
        private bool RefuseAccessVersion(string refusedValue)
        {
            Log.WriteWarning(LogMessageTitle, $"Cannot store Flow access version for {refusedValue} because its data is incomplete or its hash conflicts.");
            refusals.Add(new FlowCreationRefusal { ReasonTextKey = kGroupAccessVersionTextKey, RefusedValue = refusedValue });
            return false;
        }

        /// <summary>
        /// Returns the id of the access that holds the hash of a version but cannot stand for it, or null when the version
        /// can be stored or exists already. Versions planned before in the same check count like stored accesses.
        /// </summary>
        private static long? FindConflictingAccess(AccessVersion version, Dictionary<string, AccessVersion> plannedVersions, FlowSyncFlowData context)
        {
            if (plannedVersions.TryGetValue(version.Hash, out AccessVersion? plannedVersion))
            {
                return version.IsSameVersionAs(plannedVersion.Origin.OwnerId, plannedVersion.Content) ? null : plannedVersion.Origin.Id;
            }
            if (!context.Accesses.TryGetValue(version.Hash, out FlowAccess? storedAccess))
            {
                return null;
            }
            bool standsForVersion = IsLiveAccess(storedAccess) && version.IsSameVersionAs(storedAccess.OwnerId, FlowAccessContent.From(storedAccess));
            return standsForVersion ? null : storedAccess.Id;
        }

        /// <summary>
        /// Records that a group_modify task replaces its network group by the new group, so that request elements of the
        /// same run that name the old group use the new one, and <see cref="StoreGroupReplacements"/> replaces it in the
        /// accesses. Nothing is replaced when the task names no existing group or the member list leads to the same group.
        /// </summary>
        private static void RegisterNetworkGroupReplacement(long? replacedGroupId, FlowNetworkReference newGroup, FlowGroupMaps groupMaps)
        {
            if (replacedGroupId is long oldGroupId && oldGroupId != newGroup.GroupId)
            {
                groupMaps.ReplacedNetworkGroups[oldGroupId] = newGroup;
            }
        }

        /// <summary>
        /// Records that a group_modify task replaces its service group by the new group, see
        /// <see cref="RegisterNetworkGroupReplacement"/>.
        /// </summary>
        private static void RegisterServiceGroupReplacement(long? replacedGroupId, FlowServiceReference newGroup, FlowGroupMaps groupMaps)
        {
            if (replacedGroupId is long oldGroupId && oldGroupId != newGroup.GroupId)
            {
                groupMaps.ReplacedServiceGroups[oldGroupId] = newGroup;
            }
        }

        /// <summary>
        /// Returns the replacements the group_modify tasks of this run recorded, with stored new groups.
        /// </summary>
        private static List<GroupReplacement> GetRunReplacements(FlowGroupMaps groupMaps)
        {
            IEnumerable<GroupReplacement> networkReplacements = groupMaps.ReplacedNetworkGroups
                .Select(replaced => new GroupReplacement(replaced.Key, replaced.Value.GroupId!.Value, replaced.Value.ObjectIds, ReplacedGroupKind.Network));
            IEnumerable<GroupReplacement> serviceReplacements = groupMaps.ReplacedServiceGroups
                .Select(replaced => new GroupReplacement(replaced.Key, replaced.Value.GroupId!.Value, replaced.Value.ObjectIds, ReplacedGroupKind.Service));
            return [.. networkReplacements, .. serviceReplacements];
        }

        /// <summary>
        /// Replaces the groups the group_modify tasks of this run changed by their new groups, once all group payloads
        /// are stored, see the remarks of the class: each live access that uses one or more of the old groups gets one
        /// version that uses all new groups, and the old groups are no longer offered.
        /// </summary>
        private async Task StoreGroupReplacements(FlowSyncFlowData context, FlowGroupMaps groupMaps)
        {
            List<GroupReplacement> replacements = GetRunReplacements(groupMaps);
            if (replacements.Count == 0)
            {
                return;
            }
            List<FlowAccess> accesses = GetLiveAccessesUsing(replacements, context);
            int insertedCount = 0;
            foreach (FlowAccess access in accesses)
            {
                if (await InsertAccessVersion(access, replacements, context))
                {
                    insertedCount++;
                }
            }
            foreach (GroupReplacement replacement in replacements)
            {
                await (replacement.Kind == ReplacedGroupKind.Network
                    ? HideNetworkGroup(replacement.OldGroupId, context)
                    : HideServiceGroup(replacement.OldGroupId, context));
            }
            string replacedGroups = string.Join(", ", replacements.Select(replacement => $"{replacement.OldGroupId} by {replacement.NewGroupId}"));
            Log.WriteInfo(LogMessageTitle, $"Replaced Flow groups {replacedGroups}: " +
                $"{accesses.Count} accesses use the old groups, {insertedCount} new access versions stored.");
        }

        /// <summary>
        /// Stores the version of one access that uses the new groups. <see cref="CanStoreAccessVersions"/> has checked it.
        /// </summary>
        /// <returns>True when a new access was stored, false when it already existed or cannot be hashed.</returns>
        private async Task<bool> InsertAccessVersion(FlowAccess access, List<GroupReplacement> replacements, FlowSyncFlowData context)
        {
            AccessVersion? version = TryBuildAccessVersion(access, replacements, context);
            if (version == null)
            {
                Log.WriteWarning(LogMessageTitle, $"Could not store the version of Flow access {access.Id} that uses the new Flow groups, because its members have no complete flow data.");
                return false;
            }
            if (context.Accesses.ContainsKey(version.Hash))
            {
                return false;
            }

            await ResolveAccessId(version, context);
            return true;
        }

        /// <summary>
        /// Returns the live accesses that use one of the replaced groups.
        /// </summary>
        private static List<FlowAccess> GetLiveAccessesUsing(List<GroupReplacement> replacements, FlowSyncFlowData context)
        {
            return [.. context.Accesses.Values.Where(access => IsLiveAccess(access) && replacements.Any(FlowAccessContent.From(access).Uses))];
        }

        /// <summary>
        /// Builds the version of an access that uses the new groups, or returns null when it cannot be hashed.
        /// </summary>
        private static AccessVersion? TryBuildAccessVersion(FlowAccess access, List<GroupReplacement> replacements, FlowSyncFlowData context)
        {
            FlowAccessContent content = FlowAccessContent.From(access).Replace(replacements, context);
            string? hash = TryHashAccessContent(content, access.AllowsTraffic, context);
            return hash == null ? null : new AccessVersion(access, content, hash);
        }

        /// <summary>
        /// Takes the old group out of the request module, so that new requests use the new group.
        /// </summary>
        private async Task HideNetworkGroup(long groupId, FlowSyncFlowData context)
        {
            if (!context.NwGroupsById.TryGetValue(groupId, out FlowNwGroup? group))
            {
                Log.WriteWarning(LogMessageTitle, $"Could not hide the replaced Flow network group {groupId}, because it was not found.");
                return;
            }
            if (group.ShowInRequestModule)
            {
                await apiConnection.SendQueryAsync<FlowNwGroup>(FlowMutations.updateFlowNwGroupVisibility, new { nwgroupId = groupId, showInRequestModule = false });
                group.ShowInRequestModule = false;
            }
        }

        /// <summary>
        /// Takes the old group out of the request module, so that new requests use the new group.
        /// </summary>
        private async Task HideServiceGroup(long groupId, FlowSyncFlowData context)
        {
            if (!context.SvcGroupsById.TryGetValue(groupId, out FlowSvcGroup? group))
            {
                Log.WriteWarning(LogMessageTitle, $"Could not hide the replaced Flow service group {groupId}, because it was not found.");
                return;
            }
            if (group.ShowInRequestModule)
            {
                await apiConnection.SendQueryAsync<FlowSvcGroup>(FlowMutations.updateFlowSvcGroupVisibility, new { svcgroupId = groupId, showInRequestModule = false });
                group.ShowInRequestModule = false;
            }
        }

        /// <summary>
        /// Whether an access is still requested or implemented, so that it needs a version with the new group.
        /// </summary>
        private static bool IsLiveAccess(FlowAccess access)
        {
            return access.RemovedDate == null && access.State is FlowState.Requested or FlowState.Implemented;
        }

        /// <summary>
        /// Calculates the access hash of the content, or returns null when a member has no flow data.
        /// </summary>
        private static string? TryHashAccessContent(FlowAccessContent content, bool allowsTraffic, FlowSyncFlowData context)
        {
            List<string>? sourceHashes = TryGetHashes(content.Sources.ObjectIds, context.NwObjectsById, flowObject => flowObject.Hash);
            List<string>? destinationHashes = TryGetHashes(content.Destinations.ObjectIds, context.NwObjectsById, flowObject => flowObject.Hash);
            List<string>? serviceHashes = TryGetHashes(content.Services.ObjectIds, context.SvcObjectsById, flowObject => flowObject.Hash);
            List<string>? timeObjectHashes = TryGetHashes(content.TimeObjectIds, context.TimeObjectsById, timeObject => timeObject.Hash);
            if (sourceHashes == null || destinationHashes == null || serviceHashes == null || timeObjectHashes == null)
            {
                return null;
            }
            try
            {
                return FlowHashGenerator.GenerateAccessHash(sourceHashes, destinationHashes, serviceHashes, timeObjectHashes, allowsTraffic);
            }
            catch (ArgumentException)
            {
                return null;
            }
        }

        /// <summary>
        /// Returns the distinct hashes of the given flow entries, or null when one of them is not known.
        /// </summary>
        private static List<string>? TryGetHashes<TEntry>(List<long> ids, Dictionary<long, TEntry> entriesById, Func<TEntry, string> getHash)
            where TEntry : class
        {
            List<string> hashes = [];
            foreach (long id in ids)
            {
                if (!entriesById.TryGetValue(id, out TEntry? entry))
                {
                    return null;
                }
                hashes.Add(getHash(entry));
            }
            return [.. hashes.Distinct()];
        }

        /// <summary>
        /// Builds the insert of the access version: the content with the new group, in state requested, for the same
        /// owner and requester and with the same traffic action as the access it replaces.
        /// </summary>
        private static FlowAccessInsert BuildAccessVersionInsert(FlowAccess access, FlowAccessContent content, string hash)
        {
            return new FlowAccessInsert
            {
                AccessHash = hash,
                RequesterId = access.RequesterId,
                OwnerId = access.OwnerId,
                State = FlowState.Requested,
                RemovedDate = null,
                AllowsTraffic = access.AllowsTraffic,
                AccessSources = FlowAccessInsertHelper.BuildMembersContainer(content.Sources.ObjectIds.Select(id => new NwRef { NwObjId = id })),
                AccessSourceGroups = FlowAccessInsertHelper.BuildMembersContainer(content.Sources.GroupIds.Select(id => new NwGroupRef { NwGroupId = id })),
                AccessDestinations = FlowAccessInsertHelper.BuildMembersContainer(content.Destinations.ObjectIds.Select(id => new NwRef { NwObjId = id })),
                AccessDestinationGroups = FlowAccessInsertHelper.BuildMembersContainer(content.Destinations.GroupIds.Select(id => new NwGroupRef { NwGroupId = id })),
                AccessServices = FlowAccessInsertHelper.BuildMembersContainer(content.Services.ObjectIds.Select(id => new SvcRef { SvcObjId = id })),
                AccessServiceGroups = FlowAccessInsertHelper.BuildMembersContainer(content.Services.GroupIds.Select(id => new SvcGroupRef { SvcGroupId = id })),
                AccessTimeObjects = FlowAccessInsertHelper.BuildMembersContainer(content.TimeObjectIds.Select(id => new TimeRef { TimeObjId = id }))
            };
        }

        /// <summary>How a group payload uses the existing group that has exactly its members.</summary>
        private enum GroupTakeOver
        {
            Use,
            Restore,
            Refuse
        }

        /// <summary>The kind of the replaced group, which decides the access sides it can be used in.</summary>
        private enum ReplacedGroupKind
        {
            Network,
            Service
        }

        /// <summary>The old and the new group of one group_modify task, with the member object ids of the new group.</summary>
        private sealed record GroupReplacement(long OldGroupId, long NewGroupId, List<long> NewMemberIds, ReplacedGroupKind Kind);

        /// <summary>The version of an access that uses the new group, with the hash of its content.</summary>
        private sealed record AccessVersion(FlowAccess Origin, FlowAccessContent Content, string Hash)
        {
            /// <summary>
            /// Whether an access with the same hash and the given owner and content is this version: the hash covers the
            /// objects, time objects and traffic action, so only the owner and the groups of each side remain to compare.
            /// </summary>
            public bool IsSameVersionAs(int? ownerId, FlowAccessContent content)
            {
                return Origin.OwnerId == ownerId && Content.UsesSameGroupsAs(content);
            }
        }

        /// <summary>
        /// One side of an access: the flattened member objects, which define its hash, and the groups it uses.
        /// </summary>
        private sealed record AccessSide(List<long> ObjectIds, List<long> GroupIds)
        {
            /// <summary>
            /// Swaps the old groups for the new ones. The objects the stored groups of the side bring along are taken
            /// out and the members of the groups after the swap are added, so objects used directly stay.
            /// </summary>
            public AccessSide Replace(Dictionary<long, GroupReplacement> replacementsByOldId, Func<long, IEnumerable<long>> getStoredGroupMemberIds)
            {
                if (!GroupIds.Any(replacementsByOldId.ContainsKey))
                {
                    return this;
                }
                HashSet<long> groupMemberIds = [.. GroupIds.SelectMany(getStoredGroupMemberIds)];
                List<long> directObjectIds = [.. ObjectIds.Where(id => !groupMemberIds.Contains(id))];
                List<long> groupIds = [];
                List<long> objectIds = [.. directObjectIds];
                foreach (long groupId in GroupIds)
                {
                    bool replaced = replacementsByOldId.TryGetValue(groupId, out GroupReplacement? replacement);
                    groupIds.Add(replaced ? replacement!.NewGroupId : groupId);
                    objectIds.AddRange(replaced ? replacement!.NewMemberIds : getStoredGroupMemberIds(groupId));
                }
                return new AccessSide([.. objectIds.Distinct()], [.. groupIds.Distinct()]);
            }
        }

        /// <summary>
        /// The content of an access as ids, which is what a new access version is built from.
        /// </summary>
        private sealed record FlowAccessContent(AccessSide Sources, AccessSide Destinations, AccessSide Services, List<long> TimeObjectIds)
        {
            /// <summary>Builds a ticket rule from the same distinct object and group ids for planning and insertion.</summary>
            public static FlowAccessContent FromRule(List<FlowNetworkReference> sources, List<FlowNetworkReference> destinations,
                List<FlowServiceReference> services, FlowTimeObject? timeObject)
            {
                AccessSide source = new([.. sources.SelectMany(item => item.ObjectIds).Distinct()],
                    [.. sources.Select(item => item.GroupId).OfType<long>().Distinct()]);
                AccessSide destination = new([.. destinations.SelectMany(item => item.ObjectIds).Distinct()],
                    [.. destinations.Select(item => item.GroupId).OfType<long>().Distinct()]);
                AccessSide service = new([.. services.SelectMany(item => item.ObjectIds).Distinct()],
                    [.. services.Select(item => item.GroupId).OfType<long>().Distinct()]);
                return new FlowAccessContent(source, destination, service, timeObject == null ? [] : [timeObject.Id]);
            }

            /// <summary>Reads the content of a stored access.</summary>
            public static FlowAccessContent From(FlowAccess access)
            {
                return new FlowAccessContent(
                    new AccessSide([.. (access.Sources ?? []).Select(source => source.NwObjectId)],
                        [.. (access.SourceGroups ?? []).Select(group => group.NwGroupId)]),
                    new AccessSide([.. (access.Destinations ?? []).Select(destination => destination.NwObjectId)],
                        [.. (access.DestinationGroups ?? []).Select(group => group.NwGroupId)]),
                    new AccessSide([.. (access.Services ?? []).Select(service => service.SvcObjectId)],
                        [.. (access.ServiceGroups ?? []).Select(group => group.SvcGroupId)]),
                    [.. (access.TimeObjects ?? []).Select(timeObject => timeObject.TimeObjectId)]);
            }

            /// <summary>Whether a side of the kind of a replaced group uses it.</summary>
            public bool Uses(GroupReplacement replacement)
            {
                return replacement.Kind == ReplacedGroupKind.Service
                    ? Services.GroupIds.Contains(replacement.OldGroupId)
                    : Sources.GroupIds.Contains(replacement.OldGroupId) || Destinations.GroupIds.Contains(replacement.OldGroupId);
            }

            /// <summary>
            /// Returns the content with the old groups swapped for the new ones. The members of a new group come from
            /// its replacement, because the new group may not be stored yet.
            /// </summary>
            public FlowAccessContent Replace(List<GroupReplacement> replacements, FlowSyncFlowData context)
            {
                Dictionary<long, GroupReplacement> networkReplacements = replacements
                    .Where(replacement => replacement.Kind == ReplacedGroupKind.Network).ToDictionary(replacement => replacement.OldGroupId);
                Dictionary<long, GroupReplacement> serviceReplacements = replacements
                    .Where(replacement => replacement.Kind == ReplacedGroupKind.Service).ToDictionary(replacement => replacement.OldGroupId);
                return this with
                {
                    Sources = Sources.Replace(networkReplacements, groupId => NetworkGroupMemberIds(groupId, context)),
                    Destinations = Destinations.Replace(networkReplacements, groupId => NetworkGroupMemberIds(groupId, context)),
                    Services = Services.Replace(serviceReplacements, groupId => ServiceGroupMemberIds(groupId, context))
                };
            }

            /// <summary>Whether each side uses the same groups as the given content.</summary>
            public bool UsesSameGroupsAs(FlowAccessContent other)
            {
                return Sources.GroupIds.ToHashSet().SetEquals(other.Sources.GroupIds)
                    && Destinations.GroupIds.ToHashSet().SetEquals(other.Destinations.GroupIds)
                    && Services.GroupIds.ToHashSet().SetEquals(other.Services.GroupIds);
            }

            /// <summary>The member object ids of a network group, none for an unknown group.</summary>
            private static IEnumerable<long> NetworkGroupMemberIds(long groupId, FlowSyncFlowData context)
            {
                return context.NwGroupsById.TryGetValue(groupId, out FlowNwGroup? group)
                    ? group.NwGroupMembers.Select(member => member.NwObjectId)
                    : [];
            }

            /// <summary>The member object ids of a service group, none for an unknown group.</summary>
            private static IEnumerable<long> ServiceGroupMemberIds(long groupId, FlowSyncFlowData context)
            {
                return context.SvcGroupsById.TryGetValue(groupId, out FlowSvcGroup? group)
                    ? group.SvcGroupMembers.Select(member => member.SvcObjectId)
                    : [];
            }
        }
    }
}
