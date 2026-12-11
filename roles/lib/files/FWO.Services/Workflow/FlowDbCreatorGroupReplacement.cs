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
    /// new group, and the old group is no longer offered in the request module.
    /// The group with the members of the change may already exist, because the hash does not include the name. A group
    /// of the same name is used and, if it is no longer offered, offered again: this is the case when a change is
    /// undone. A group of another name is not taken over, so the change is refused instead of moving the accesses to
    /// another group.
    /// An access stores the objects it uses directly together with the members of its groups, so the new version cannot
    /// tell them apart: an object that the access uses directly and that the change removes from the group is dropped
    /// from the new version, see issue #6005.
    /// </remarks>
    public partial class FlowDbCreator
    {
        private const string kGroupMatchesOtherGroupTextKey = "flow_creation_group_matches_other_group";

        /// <summary>
        /// Checks whether a group payload may use the existing network group that has exactly its members, and offers
        /// a group of the same name again that a group_modify brings back, see the remarks of the class.
        /// </summary>
        /// <returns>False when the payload is refused.</returns>
        private async Task<bool> TryTakeOverNetworkGroup(FlowCreationPayload payload, string groupName, FlowNwGroup existingGroup)
        {
            GroupTakeOver takeOver = DecideGroupTakeOver(payload, groupName, existingGroup);
            if (takeOver == GroupTakeOver.Restore)
            {
                string state = GetRestoredState(existingGroup);
                await apiConnection.SendQueryAsync<FlowNwGroup>(FlowMutations.restoreFlowNwGroup, new { nwgroupId = existingGroup.Id, state });
                MarkRestored(existingGroup, state);
            }
            return takeOver != GroupTakeOver.Refuse;
        }

        /// <summary>
        /// Checks whether a group payload may use the existing service group that has exactly its members, and offers
        /// a group of the same name again that a group_modify brings back, see the remarks of the class.
        /// </summary>
        /// <returns>False when the payload is refused.</returns>
        private async Task<bool> TryTakeOverServiceGroup(FlowCreationPayload payload, string groupName, FlowSvcGroup existingGroup)
        {
            GroupTakeOver takeOver = DecideGroupTakeOver(payload, groupName, existingGroup);
            if (takeOver == GroupTakeOver.Restore)
            {
                string state = GetRestoredState(existingGroup);
                await apiConnection.SendQueryAsync<FlowSvcGroup>(FlowMutations.restoreFlowSvcGroup, new { svcgroupId = existingGroup.Id, state });
                MarkRestored(existingGroup, state);
            }
            return takeOver != GroupTakeOver.Refuse;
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
        /// Replaces the network group a group_modify task changed by its new group, see the remarks of the class.
        /// Nothing is replaced when the task names no existing group or the member list leads to the same group.
        /// </summary>
        private async Task ReplaceNetworkGroup(long? replacedGroupId, FlowNetworkReference newGroup, FlowSyncFlowData context, FlowGroupMaps groupMaps)
        {
            if (replacedGroupId is not long oldGroupId || newGroup.GroupId is not long newGroupId || oldGroupId == newGroupId)
            {
                return;
            }
            groupMaps.ReplacedNetworkGroups[oldGroupId] = newGroup;
            await InsertAccessVersions(new GroupReplacement(oldGroupId, newGroupId, ReplacedGroupKind.Network), context);
            await HideNetworkGroup(oldGroupId, context);
        }

        /// <summary>
        /// Replaces the service group a group_modify task changed by its new group, see the remarks of the class.
        /// Nothing is replaced when the task names no existing group or the member list leads to the same group.
        /// </summary>
        private async Task ReplaceServiceGroup(long? replacedGroupId, FlowServiceReference newGroup, FlowSyncFlowData context, FlowGroupMaps groupMaps)
        {
            if (replacedGroupId is not long oldGroupId || newGroup.GroupId is not long newGroupId || oldGroupId == newGroupId)
            {
                return;
            }
            groupMaps.ReplacedServiceGroups[oldGroupId] = newGroup;
            await InsertAccessVersions(new GroupReplacement(oldGroupId, newGroupId, ReplacedGroupKind.Service), context);
            await HideServiceGroup(oldGroupId, context);
        }

        /// <summary>
        /// Stores, for each live access that uses the replaced group, the version of the access that uses the new
        /// group instead, unless that version already exists.
        /// </summary>
        private async Task InsertAccessVersions(GroupReplacement replacement, FlowSyncFlowData context)
        {
            List<FlowAccess> accesses = [.. context.Accesses.Values
                .Where(access => IsLiveAccess(access) && FlowAccessContent.From(access).Uses(replacement))];
            int insertedCount = 0;
            foreach (FlowAccess access in accesses)
            {
                if (await InsertAccessVersion(access, replacement, context))
                {
                    insertedCount++;
                }
            }
            Log.WriteInfo(LogMessageTitle, $"Replaced Flow group {replacement.OldGroupId} by {replacement.NewGroupId}: " +
                $"{accesses.Count} accesses use the old group, {insertedCount} new access versions stored.");
        }

        /// <summary>
        /// Stores the version of one access that uses the new group.
        /// </summary>
        /// <returns>True when a new access was stored, false when it already existed or cannot be hashed.</returns>
        private async Task<bool> InsertAccessVersion(FlowAccess access, GroupReplacement replacement, FlowSyncFlowData context)
        {
            FlowAccessContent content = FlowAccessContent.From(access).Replace(replacement, context);
            string? hash = TryHashAccessContent(content, access.AllowsTraffic, context);
            if (hash == null)
            {
                Log.WriteWarning(LogMessageTitle, $"Could not store the version of Flow access {access.Id} that uses Flow group {replacement.NewGroupId}, because its members have no complete flow data.");
                return false;
            }
            if (context.Accesses.ContainsKey(hash))
            {
                return false;
            }

            FlowAccessInsert insert = BuildAccessVersionInsert(access, content, hash);
            FlowAccess inserted = (await apiConnection.SendQueryAsync<FlowAccessInsertResult>(FlowQueries.insertFlowAccesses, new { objects = new[] { insert } })).Returning.First();
            context.Add(inserted);
            return true;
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

        /// <summary>The old and the new group of one group_modify task.</summary>
        private sealed record GroupReplacement(long OldGroupId, long NewGroupId, ReplacedGroupKind Kind);

        /// <summary>
        /// One side of an access: the flattened member objects, which define its hash, and the groups it uses.
        /// </summary>
        private sealed record AccessSide(List<long> ObjectIds, List<long> GroupIds)
        {
            /// <summary>
            /// Swaps the old group for the new one. The objects the groups of the side bring along are taken
            /// out and the members of the groups after the swap are added, so objects used directly stay.
            /// </summary>
            public AccessSide Replace(GroupReplacement replacement, Func<long, IEnumerable<long>> getGroupMemberIds)
            {
                if (!GroupIds.Contains(replacement.OldGroupId))
                {
                    return this;
                }
                HashSet<long> groupMemberIds = [.. GroupIds.SelectMany(getGroupMemberIds)];
                List<long> groupIds = [.. GroupIds.Select(id => id == replacement.OldGroupId ? replacement.NewGroupId : id).Distinct()];
                List<long> directObjectIds = [.. ObjectIds.Where(id => !groupMemberIds.Contains(id))];
                List<long> objectIds = [.. directObjectIds.Concat(groupIds.SelectMany(getGroupMemberIds)).Distinct()];
                return new AccessSide(objectIds, groupIds);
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

            /// <summary>Whether a side of the kind of the replaced group uses it.</summary>
            public bool Uses(GroupReplacement replacement)
            {
                return replacement.Kind == ReplacedGroupKind.Service
                    ? Services.GroupIds.Contains(replacement.OldGroupId)
                    : Sources.GroupIds.Contains(replacement.OldGroupId) || Destinations.GroupIds.Contains(replacement.OldGroupId);
            }

            /// <summary>Returns the content with the old group swapped for the new one.</summary>
            public FlowAccessContent Replace(GroupReplacement replacement, FlowSyncFlowData context)
            {
                if (replacement.Kind == ReplacedGroupKind.Service)
                {
                    return this with { Services = Services.Replace(replacement, groupId => ServiceGroupMemberIds(groupId, context)) };
                }
                return this with
                {
                    Sources = Sources.Replace(replacement, groupId => NetworkGroupMemberIds(groupId, context)),
                    Destinations = Destinations.Replace(replacement, groupId => NetworkGroupMemberIds(groupId, context))
                };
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
