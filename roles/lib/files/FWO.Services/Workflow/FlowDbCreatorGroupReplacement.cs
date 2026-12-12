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
        /// Stands for the id of a new group while it is not stored yet. No stored access uses it, as Flow ids start at 1.
        /// </summary>
        private const long kUnstoredGroupId = 0;

        /// <summary>
        /// Returns the network group with the members of a group payload: the existing group with these members, as
        /// far as <see cref="DecideGroupTakeOver"/> allows, or a new group in state requested. A group_modify is
        /// checked before anything is stored, see <see cref="CanStoreAccessVersions"/>.
        /// </summary>
        /// <returns>The group, or null when the payload is refused.</returns>
        private async Task<FlowNwGroup?> ResolveOrInsertNetworkGroup(FlowCreationPayload payload, string groupName, string hash,
            List<long> memberObjectIds, FlowSyncFlowData context, FlowGroupMaps groupMaps)
        {
            // the group hash is derived from the member hashes, so an existing group holds exactly
            // the members of the payload, no matter whether it was loaded or created in this run
            context.NwGroups.TryGetValue(hash, out FlowNwGroup? existingGroup);
            GroupTakeOver takeOver = existingGroup == null ? GroupTakeOver.Use : DecideGroupTakeOver(payload, groupName, existingGroup);
            GroupReplacement? replacement = PlanGroupReplacement(payload.ReplacedGroupId, existingGroup?.Id, memberObjectIds, ReplacedGroupKind.Network);
            if (takeOver == GroupTakeOver.Refuse || !CanStoreAccessVersions(replacement, groupName, payload, context, groupMaps))
            {
                return null;
            }
            if (existingGroup == null)
            {
                return await InsertNetworkGroup(groupName, hash, memberObjectIds, context);
            }
            if (takeOver == GroupTakeOver.Restore)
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
            List<long> memberObjectIds, FlowSyncFlowData context, FlowGroupMaps groupMaps)
        {
            // the group hash is derived from the member hashes, so an existing group holds exactly
            // the members of the payload, no matter whether it was loaded or created in this run
            context.SvcGroups.TryGetValue(hash, out FlowSvcGroup? existingGroup);
            GroupTakeOver takeOver = existingGroup == null ? GroupTakeOver.Use : DecideGroupTakeOver(payload, groupName, existingGroup);
            GroupReplacement? replacement = PlanGroupReplacement(payload.ReplacedGroupId, existingGroup?.Id, memberObjectIds, ReplacedGroupKind.Service);
            if (takeOver == GroupTakeOver.Refuse || !CanStoreAccessVersions(replacement, groupName, payload, context, groupMaps))
            {
                return null;
            }
            if (existingGroup == null)
            {
                return await InsertServiceGroup(groupName, hash, memberObjectIds, context);
            }
            if (takeOver == GroupTakeOver.Restore)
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
            FlowNwGroup group = (await apiConnection.SendQueryAsync<FlowNwGroupInsertResult>(FlowQueries.insertFlowNwGroups, new { objects = new[] { insert } })).Returning.First();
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
            FlowSvcGroup group = (await apiConnection.SendQueryAsync<FlowSvcGroupInsertResult>(FlowQueries.insertFlowSvcGroups, new { objects = new[] { insert } })).Returning.First();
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
            if (!hasName || !string.Equals(existingGroup.Name.Trim(), groupName.Trim(), StringComparison.OrdinalIgnoreCase))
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
        /// Returns the replacement of the group a group_modify task changes by the group with the members of the change,
        /// or null when the task names no existing group or the member list leads to the same group. A new group that
        /// is not stored yet gets the placeholder id <see cref="kUnstoredGroupId"/>.
        /// </summary>
        private static GroupReplacement? PlanGroupReplacement(long? replacedGroupId, long? newGroupId, List<long> newMemberIds, ReplacedGroupKind kind)
        {
            if (replacedGroupId is not long oldGroupId || oldGroupId == newGroupId)
            {
                return null;
            }
            return new GroupReplacement(oldGroupId, newGroupId ?? kUnstoredGroupId, newMemberIds, kind);
        }

        /// <summary>
        /// Checks, before anything of a group_modify is stored, that every live access using a group replaced in this run
        /// can get its version with the new groups, including the one of this change. The access hash is unique and does
        /// not include groups, state or owner, so a stored access with the hash of a version stands for it only when it
        /// is live, has the same owner and uses the same groups. Otherwise, or when a version cannot be hashed, the change
        /// is refused and reported, so that the old group is not hidden while an access still needs it. The check of the
        /// last accepted change covers the versions <see cref="StoreGroupReplacements"/> stores in the end.
        /// </summary>
        /// <returns>False when the change is refused.</returns>
        private bool CanStoreAccessVersions(GroupReplacement? replacement, string groupName, FlowCreationPayload payload,
            FlowSyncFlowData context, FlowGroupMaps groupMaps)
        {
            if (replacement == null)
            {
                return true;
            }
            List<GroupReplacement> replacements = [.. GetRunReplacements(groupMaps)
                .Where(earlier => earlier.Kind != replacement.Kind || earlier.OldGroupId != replacement.OldGroupId), replacement];
            Dictionary<string, AccessVersion> plannedVersions = [];
            foreach (FlowAccess access in GetLiveAccessesUsing(replacements, context))
            {
                AccessVersion? version = TryBuildAccessVersion(access, replacements, context);
                if (version == null)
                {
                    RefuseAccessVersion(replacement, groupName, payload, $"#{access.Id}", "it has incomplete flow data");
                    return false;
                }
                long? conflictingAccessId = FindConflictingAccess(version, plannedVersions, context);
                if (conflictingAccessId != null)
                {
                    RefuseAccessVersion(replacement, groupName, payload, $"#{access.Id} = #{conflictingAccessId}",
                        $"its hash belongs to Flow access {conflictingAccessId}, which is not live, has another owner or uses other groups");
                    return false;
                }
                plannedVersions.TryAdd(version.Hash, version);
            }
            return true;
        }

        /// <summary>
        /// Records the refusal of a group_modify because the version of an access cannot be stored, and logs it as a warning.
        /// </summary>
        private void RefuseAccessVersion(GroupReplacement replacement, string groupName, FlowCreationPayload payload, string refusedAccess, string logReason)
        {
            Log.WriteWarning(LogMessageTitle, $"Refused the change of Flow group {replacement.OldGroupId} '{groupName}' for requestTaskIds={string.Join(",", payload.OriginRequestTaskIds)}, " +
                $"because the version of Flow access {refusedAccess} with the new group cannot be stored: {logReason}.");
            refusals.Add(new FlowCreationRefusal { ReasonTextKey = kGroupAccessVersionTextKey, RefusedValue = $"{groupName}: {refusedAccess}" });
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
            if (PlanGroupReplacement(replacedGroupId, newGroup.GroupId, newGroup.ObjectIds, ReplacedGroupKind.Network) is GroupReplacement replacement)
            {
                groupMaps.ReplacedNetworkGroups[replacement.OldGroupId] = newGroup;
            }
        }

        /// <summary>
        /// Records that a group_modify task replaces its service group by the new group, see
        /// <see cref="RegisterNetworkGroupReplacement"/>.
        /// </summary>
        private static void RegisterServiceGroupReplacement(long? replacedGroupId, FlowServiceReference newGroup, FlowGroupMaps groupMaps)
        {
            if (PlanGroupReplacement(replacedGroupId, newGroup.GroupId, newGroup.ObjectIds, ReplacedGroupKind.Service) is GroupReplacement replacement)
            {
                groupMaps.ReplacedServiceGroups[replacement.OldGroupId] = newGroup;
            }
        }

        /// <summary>
        /// Returns the replacements the group_modify tasks of this run recorded, with stored new groups.
        /// </summary>
        private static List<GroupReplacement> GetRunReplacements(FlowGroupMaps groupMaps)
        {
            IEnumerable<GroupReplacement> networkReplacements = groupMaps.ReplacedNetworkGroups
                .Select(replaced => new GroupReplacement(replaced.Key, replaced.Value.GroupId ?? kUnstoredGroupId, replaced.Value.ObjectIds, ReplacedGroupKind.Network));
            IEnumerable<GroupReplacement> serviceReplacements = groupMaps.ReplacedServiceGroups
                .Select(replaced => new GroupReplacement(replaced.Key, replaced.Value.GroupId ?? kUnstoredGroupId, replaced.Value.ObjectIds, ReplacedGroupKind.Service));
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

            FlowAccessInsert insert = BuildAccessVersionInsert(access, version.Content, version.Hash);
            FlowAccess inserted = (await apiConnection.SendQueryAsync<FlowAccessInsertResult>(FlowQueries.insertFlowAccesses, new { objects = new[] { insert } })).Returning.First();
            context.Add(inserted);
            return true;
        }

        /// <summary>
        /// Returns the live accesses that use one of the replaced groups.
        /// </summary>
        private static List<FlowAccess> GetLiveAccessesUsing(List<GroupReplacement> replacements, FlowSyncFlowData context)
        {
            return [.. context.Accesses.Values.Where(access => IsLiveAccess(access) && FlowAccessContent.From(access).Uses(replacements))];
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
            return access.RemovedDate == null && access.State != FlowState.Removed && access.State != FlowState.Denied;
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
            public bool Uses(List<GroupReplacement> replacements)
            {
                return replacements.Any(replacement => replacement.Kind == ReplacedGroupKind.Service
                    ? Services.GroupIds.Contains(replacement.OldGroupId)
                    : Sources.GroupIds.Contains(replacement.OldGroupId) || Destinations.GroupIds.Contains(replacement.OldGroupId));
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
