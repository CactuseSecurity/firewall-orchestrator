using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Data;
using FWO.Data.Flow;
using FWO.Logging;

namespace FWO.Services.Workflow
{
    /// <summary>
    /// Resolves workflow object snapshots to Flow DB network and service references,
    /// creating the referenced Flow objects when they do not exist yet.
    /// </summary>
    public partial class FlowDbCreator
    {
        private const string kMixedAddressFamiliesTextKey = "flow_creation_mixed_address_families";
        private const string kUnreadableAddressTextKey = "flow_creation_unreadable_address";
        private const string kIneligibleFlowObjectTextKey = "flow_creation_ineligible_flow_object";
        private const string kTimeObjectEndRequiredTextKey = "flow_creation_time_object_end_required";
        private static readonly List<string> kReusableFlowStates = [FlowState.Requested, FlowState.Implemented];

        /// <summary>
        /// Returns whether an existing Flow object may be bound to a new request. Denied and removed
        /// objects are left alone so that a new request does not silently inherit an earlier rejection.
        /// </summary>
        private static bool IsReusableFlowObject(string state, DateTime? removedDate)
        {
            return removedDate == null && kReusableFlowStates.Contains(state);
        }

        private async Task<List<FlowNetworkReference>> ResolveNetworkReferences(IEnumerable<FlowObjectSnapshot> snapshots, FlowSyncFlowData context,
            FlowGroupMaps groupMaps, bool allowGroupNameReference)
        {
            List<FlowNetworkReference> references = [];
            foreach (FlowObjectSnapshot snapshot in snapshots)
            {
                FlowNetworkReference? reference = await ResolveNetworkReference(snapshot, context, groupMaps, allowGroupNameReference);
                if (reference != null)
                {
                    references.Add(reference);
                }
            }
            return references;
        }

        private async Task<FlowNetworkReference?> ResolveNetworkReference(FlowObjectSnapshot snapshot, FlowSyncFlowData context,
            FlowGroupMaps groupMaps, bool allowGroupNameReference)
        {
            if (snapshot.FlowNetworkObjectId.HasValue)
            {
                return TryResolveNetworkObjectId(snapshot, context);
            }
            if (snapshot.FlowNetworkGroupId.HasValue)
            {
                return TryResolveNetworkGroupId(snapshot, context, groupMaps);
            }
            return TryResolveOriginalNetworkObject(snapshot, context)
                ?? TryResolveNetworkGroupName(snapshot, groupMaps, allowGroupNameReference)
                ?? await ResolveOrCreateNetworkObject(snapshot, context);
        }

        /// <summary>
        /// Resolves the Flow network object a request element names by id. The id is written into
        /// request.reqelement by whoever edits the element, so an id which does not name an object that is
        /// still offered and live is refused here rather than followed: it is the only point at which an
        /// element that was pointed at a hidden or retired object can still be kept out of a flow.
        /// </summary>
        private FlowNetworkReference? TryResolveNetworkObjectId(FlowObjectSnapshot snapshot, FlowSyncFlowData context)
        {
            if (!snapshot.FlowNetworkObjectId.HasValue)
            {
                return null;
            }
            if (!context.NwObjectsById.TryGetValue(snapshot.FlowNetworkObjectId.Value, out FlowNwObject? flowObject))
            {
                Log.WriteWarning(LogMessageTitle, $"Could not resolve Flow network object id {snapshot.FlowNetworkObjectId.Value} for workflow element {snapshot.WorkflowElementId}.");
                return null;
            }
            if (!FlowObjectEligibility.IsLive(flowObject))
            {
                RefuseFlowObject(snapshot.WorkflowElementId, GetRefusedLabel(flowObject!.Name, flowObject.Id),
                    $"Flow network object id {flowObject.Id} is not offered in the request module: {FlowObjectEligibility.DescribeWhyNotLive(flowObject)}");
                return null;
            }
            return FlowNetworkReference.FromObject(flowObject!);
        }

        /// <summary>
        /// Resolves the Flow network group a request element names by id, refusing a group that is no
        /// longer offered or live for the same reason as an ineligible object. A group that a group_modify task of
        /// this run replaced resolves to its new group, before the check, as the replaced group is no longer offered.
        /// </summary>
        private FlowNetworkReference? TryResolveNetworkGroupId(FlowObjectSnapshot snapshot, FlowSyncFlowData context, FlowGroupMaps groupMaps)
        {
            if (!snapshot.FlowNetworkGroupId.HasValue)
            {
                return null;
            }
            if (groupMaps.ReplacedNetworkGroups.TryGetValue(snapshot.FlowNetworkGroupId.Value, out FlowNetworkReference? newGroup))
            {
                return newGroup;
            }
            if (context.NwGroupsById.TryGetValue(snapshot.FlowNetworkGroupId.Value, out FlowNwGroup? namedGroup)
                && !FlowObjectEligibility.IsLive(namedGroup))
            {
                RefuseFlowObject(snapshot.WorkflowElementId, GetRefusedLabel(namedGroup!.Name, namedGroup.Id),
                    $"Flow network group id {namedGroup.Id} is not offered in the request module: {FlowObjectEligibility.DescribeWhyNotLive(namedGroup)}");
                return null;
            }
            FlowNetworkReference? groupReference = TryBuildNetworkGroupReference(snapshot.FlowNetworkGroupId.Value, context);
            if (groupReference == null)
            {
                Log.WriteWarning(LogMessageTitle, $"Could not resolve Flow network group id {snapshot.FlowNetworkGroupId.Value} for workflow element {snapshot.WorkflowElementId}.");
            }
            return groupReference;
        }

        private static FlowNetworkReference? TryResolveOriginalNetworkObject(FlowObjectSnapshot snapshot, FlowSyncFlowData context)
        {
            if (!snapshot.OriginalNetworkObjectId.HasValue)
            {
                return null;
            }
            if (context.NwObjectHashes.TryGetValue(snapshot.OriginalNetworkObjectId.Value, out string? originalObjectHash)
                && context.NwObjects.TryGetValue(originalObjectHash, out FlowNwObject? originalFlowObject))
            {
                return FlowNetworkReference.FromObject(originalFlowObject!);
            }
            return null;
        }

        private static FlowNetworkReference? TryResolveNetworkGroupName(FlowObjectSnapshot snapshot, FlowGroupMaps groupMaps, bool allowGroupNameReference)
        {
            if (!allowGroupNameReference || !IsNetworkGroupReference(snapshot))
            {
                return null;
            }
            if (groupMaps.NetworkGroups.TryGetValue(snapshot.GroupName!, out FlowNetworkReference? mappedGroup))
            {
                return mappedGroup;
            }
            Log.WriteWarning(LogMessageTitle, $"Could not resolve Flow network group '{snapshot.GroupName}' for workflow element {snapshot.WorkflowElementId}.");
            return null;
        }

        private async Task<FlowNetworkReference?> ResolveOrCreateNetworkObject(FlowObjectSnapshot snapshot, FlowSyncFlowData context)
        {
            if (!CanCreateNetworkObject(snapshot))
            {
                return null;
            }

            if (!TryGetHostAddress(snapshot.Ip, false, snapshot.WorkflowElementId, out string? ipStart)
                || !TryGetHostAddress(string.IsNullOrWhiteSpace(snapshot.IpEnd) ? snapshot.Ip : snapshot.IpEnd, true, snapshot.WorkflowElementId, out string? ipEnd))
            {
                return null;
            }
            if (!SharesAddressFamily(ipStart, ipEnd))
            {
                RefuseNetworkObject(snapshot.WorkflowElementId, kMixedAddressFamiliesTextKey, $"{ipStart} - {ipEnd}",
                    $"its range starts at '{ipStart}' and ends at '{ipEnd}', which belong to different address families");
                return null;
            }
            string name = BuildNetworkObjectName(snapshot);
            bool isTechnical = !string.IsNullOrWhiteSpace(ipStart);
            string hash = isTechnical
                ? FlowHashGenerator.GenerateNwObjectHash(ipStart, ipEnd)
                : FlowHashGenerator.GenerateRandomHash();
            FlowNwObject? existingObject = isTechnical
                ? FindNetworkObjectByHash(hash, context) ?? FindNetworkObjectByRange(ipStart, ipEnd, context)
                : FindReusableNetworkObject(name, context);
            if (existingObject != null)
            {
                return FlowNetworkReference.FromObject(existingObject);
            }

            return FlowNetworkReference.FromObject(await InsertNetworkObject(name, ipStart, ipEnd, hash, context));
        }

        /// <summary>
        /// Reduces a range endpoint to the single host address flow.nwobject accepts, in the CIDR notation the
        /// column returns: a network is replaced by its first address when it opens the range and by its last
        /// address when it closes it, and a host address gets its /32 or /128 mask. Request elements carry
        /// whatever notation the requester supplied, while the deterministic hash of a flow object is only
        /// stable when every writer spells the same address the same way. FlowNwObject.TryCalculateHash and the
        /// flow sync both read the endpoints back from the cidr columns, so that notation is the one to write:
        /// a host stored without its mask hashes differently from the identical imported object and is inserted
        /// a second time, which leaves the flow sync with two rows recalculating to one hash.
        /// An endpoint which cannot be read as an address at all is refused rather than forwarded: the column no
        /// longer accepts it, so passing it on would only turn a request the requester can still correct into a
        /// failed mutation.
        /// </summary>
        /// <param name="ip">The endpoint as requested, in any notation.</param>
        /// <param name="isRangeEnd">Whether the endpoint closes the range instead of opening it.</param>
        /// <param name="workflowElementId">Id of the workflow element the endpoint belongs to, for logging.</param>
        /// <param name="hostAddress">The host address to store, or the endpoint itself when it is not set at all.</param>
        /// <returns>Whether the endpoint could be read; false for a value which is set but is no address.</returns>
        private bool TryGetHostAddress(string? ip, bool isRangeEnd, long workflowElementId, out string? hostAddress)
        {
            hostAddress = ip;
            if (string.IsNullOrWhiteSpace(ip))
            {
                return true;
            }
            if (!ip.TryParseIPStringToRange(out (string start, string end) range))
            {
                RefuseNetworkObject(workflowElementId, kUnreadableAddressTextKey, ip,
                    $"its endpoint '{ip}' cannot be read as an IP address or range");
                hostAddress = null;
                return false;
            }
            hostAddress = (isRangeEnd ? range.end : range.start).IpAsCidr();
            return true;
        }

        /// <summary>
        /// Logs why a network object was not created and keeps the reason for the caller that reports the flow
        /// creation, so that a requester who can correct the value learns which value it was.
        /// </summary>
        /// <param name="workflowElementId">Id of the refused workflow element.</param>
        /// <param name="reasonTextKey">Key of the localized text naming the reason.</param>
        /// <param name="refusedValue">The value the element was refused for, as the requester wrote it.</param>
        /// <param name="logDetail">The same reason spelled out for the log.</param>
        private void RefuseNetworkObject(long workflowElementId, string reasonTextKey, string refusedValue, string logDetail)
        {
            Log.WriteWarning(LogMessageTitle, $"Could not create a Flow network object for workflow element {workflowElementId}: {logDetail}.");
            refusals.Add(new FlowCreationRefusal { ReasonTextKey = reasonTextKey, RefusedValue = refusedValue });
        }

        /// <summary>
        /// Logs and reports that a request element named a Flow entry by id which may no longer be used.
        /// The element is left out of the flow instead of being followed, so that an entry an
        /// administrator hid or retired cannot re-enter a flow through an id that was stored earlier.
        /// </summary>
        /// <param name="workflowElementId">Id of the refused workflow element.</param>
        /// <param name="refusedValue">Name of the Flow entry the element pointed at, or its id if it has no name.</param>
        /// <param name="logDetail">The same reason spelled out for the log.</param>
        private void RefuseFlowObject(long workflowElementId, string refusedValue, string logDetail)
        {
            Log.WriteWarning(LogMessageTitle, $"Refused workflow element {workflowElementId}: {logDetail}.");
            refusals.Add(new FlowCreationRefusal { ReasonTextKey = kIneligibleFlowObjectTextKey, RefusedValue = refusedValue });
        }

        /// <summary>
        /// Returns the label of a refused Flow entry shown to the user: its name, or its id for an entry without
        /// a name, such as a Flow group synchronized without management names.
        /// </summary>
        /// <param name="name">The name of the Flow entry.</param>
        /// <param name="id">The id of the Flow entry.</param>
        /// <returns>The name, or "#" followed by the id.</returns>
        private static string GetRefusedLabel(string? name, long id)
        {
            return string.IsNullOrWhiteSpace(name) ? $"#{id}" : name;
        }

        /// <summary>
        /// Returns whether both endpoints of a range belong to the same address family. A range from an IPv4 to an
        /// IPv6 address passes every single-endpoint rule but describes nothing, so it is refused instead of stored.
        /// An endpoint which is not set at all is not compared, the paired-null rule of the table covers that case.
        /// </summary>
        /// <param name="ipStart">The address opening the range.</param>
        /// <param name="ipEnd">The address closing the range.</param>
        private static bool SharesAddressFamily(string? ipStart, string? ipEnd)
        {
            return string.IsNullOrWhiteSpace(ipStart) || string.IsNullOrWhiteSpace(ipEnd)
                || ipStart.IsV6Address() == ipEnd.IsV6Address();
        }

        /// <summary>
        /// Returns the Flow network object carrying the given deterministic hash, if it already exists.
        /// </summary>
        private static FlowNwObject? FindNetworkObjectByHash(string hash, FlowSyncFlowData context)
        {
            return context.NwObjects.TryGetValue(hash, out FlowNwObject? existingObject) ? existingObject : null;
        }

        /// <summary>
        /// Finds the Flow network object covering exactly this range, for the case where its stored hash is not
        /// the one its endpoints produce today. That happens between an upgrade which rewrote the endpoints of an
        /// object and the flow sync which repairs its hash afterwards. Without this fallback the range would be
        /// inserted a second time, and the repair would then find two objects recalculating to one hash and refuse
        /// to resolve them. The state of the object is deliberately not considered, so that the fallback selects
        /// exactly what the hash lookup it stands in for would have selected.
        /// </summary>
        /// <param name="ipStart">The address opening the range, in the notation it is stored in.</param>
        /// <param name="ipEnd">The address closing the range, in the notation it is stored in.</param>
        /// <param name="context">Flow data of the management the object belongs to.</param>
        private static FlowNwObject? FindNetworkObjectByRange(string? ipStart, string? ipEnd, FlowSyncFlowData context)
        {
            return context.NwObjects.Values
                .Where(flowObject => string.Equals(flowObject.IpStart, ipStart, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(flowObject.IpEnd, ipEnd, StringComparison.OrdinalIgnoreCase))
                .OrderBy(flowObject => flowObject.Id)
                .FirstOrDefault();
        }

        /// <summary>
        /// Finds an existing name-only Flow network object that can be reused instead of creating a duplicate.
        /// Objects without an IP get a random hash, so the name is the only stable criterion to match them on.
        /// </summary>
        private static FlowNwObject? FindReusableNetworkObject(string name, FlowSyncFlowData context)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return null;
            }
            return context.NwObjects.Values
                .Where(flowObject => IsReusableFlowObject(flowObject.State, flowObject.RemovedDate)
                    && string.IsNullOrWhiteSpace(flowObject.IpStart)
                    && string.Equals(flowObject.Name, name, StringComparison.OrdinalIgnoreCase))
                .OrderBy(flowObject => flowObject.Id)
                .FirstOrDefault();
        }

        /// <summary>
        /// Inserts a new Flow network object and keeps the local context in sync with the persisted values.
        /// </summary>
        private async Task<FlowNwObject> InsertNetworkObject(string name, string? ipStart, string? ipEnd, string hash, FlowSyncFlowData context)
        {
            FlowNwObjectInsert insert = new()
            {
                Name = name,
                IpStart = ipStart,
                IpEnd = ipEnd,
                NwObjHash = hash,
                State = FlowState.Requested,
                RemovedDate = null,
                ShowInRequestModule = true
            };
            List<FlowNwObjectInsert> objects = [insert];
            FlowNwObject inserted = context is FlowPreview preview
                ? new FlowNwObject { Id = preview.NextId() }
                : (await apiConnection.SendQueryAsync<FlowNwObjectInsertResult>(FlowQueries.insertFlowNwObjects, new { objects })).Returning.First();
            inserted.Name = name;
            inserted.IpStart = ipStart;
            inserted.IpEnd = ipEnd;
            inserted.Hash = hash;
            inserted.State = FlowState.Requested;
            inserted.ShowInRequestModule = true;
            context.Add(inserted);
            return inserted;
        }

        private static bool CanCreateNetworkObject(FlowObjectSnapshot snapshot)
        {
            if (!string.IsNullOrWhiteSpace(snapshot.Ip) || !string.IsNullOrWhiteSpace(snapshot.Name))
            {
                return true;
            }
            string originalObjectMessage = snapshot.OriginalNetworkObjectId.HasValue ? $" selected network object id {snapshot.OriginalNetworkObjectId.Value}," : "";
            Log.WriteWarning(LogMessageTitle, $"Could not resolve network element {snapshot.WorkflowElementId}:{originalObjectMessage} no matching Flow object/group and no IP or name for creating a Flow object.");
            return false;
        }

        private static FlowNetworkReference? TryBuildNetworkGroupReference(long groupId, FlowSyncFlowData context)
        {
            if (!context.NwGroupsById.TryGetValue(groupId, out FlowNwGroup? group))
            {
                return null;
            }

            List<long> memberObjectIds = [];
            List<string> memberHashes = [];
            foreach (FlowNwGroupMember member in group.NwGroupMembers)
            {
                if (context.NwObjectsById.TryGetValue(member.NwObjectId, out FlowNwObject? memberObject))
                {
                    memberObjectIds.Add(member.NwObjectId);
                    memberHashes.Add(memberObject!.Hash);
                }
            }

            return memberHashes.Count == 0 ? null : FlowNetworkReference.FromGroup(group!, memberObjectIds, memberHashes);
        }

        private async Task<List<FlowServiceReference>> ResolveServiceReferences(IEnumerable<FlowServiceSnapshot> snapshots, FlowSyncFlowData context,
            FlowGroupMaps groupMaps, bool allowGroupNameReference)
        {
            List<FlowServiceReference> references = [];
            foreach (FlowServiceSnapshot snapshot in snapshots)
            {
                FlowServiceReference? reference = await ResolveServiceReference(snapshot, context, groupMaps, allowGroupNameReference);
                if (reference != null)
                {
                    references.Add(reference);
                }
            }
            return references;
        }

        private async Task<FlowServiceReference?> ResolveServiceReference(FlowServiceSnapshot snapshot, FlowSyncFlowData context,
            FlowGroupMaps groupMaps, bool allowGroupNameReference)
        {
            if (snapshot.FlowServiceObjectId.HasValue)
            {
                return TryResolveServiceObjectId(snapshot, context);
            }
            if (snapshot.FlowServiceGroupId.HasValue)
            {
                return TryResolveServiceGroupId(snapshot, context, groupMaps);
            }
            return TryResolveOriginalServiceObject(snapshot, context)
                ?? TryResolveServiceGroupName(snapshot, groupMaps, allowGroupNameReference)
                ?? await ResolveOrCreateServiceObject(snapshot, context);
        }

        /// <summary>
        /// Resolves the Flow service object a request element names by id, refusing an object that is no
        /// longer offered or live. The canonical ANY service is accepted: the flow creation attaches it
        /// itself for a protocol-agnostic request, and a user role is kept away from it by the Hasura
        /// permissions on request.reqelement instead.
        /// </summary>
        private FlowServiceReference? TryResolveServiceObjectId(FlowServiceSnapshot snapshot, FlowSyncFlowData context)
        {
            if (!snapshot.FlowServiceObjectId.HasValue)
            {
                return null;
            }
            if (!context.SvcObjectsById.TryGetValue(snapshot.FlowServiceObjectId.Value, out FlowSvcObject? flowObject))
            {
                Log.WriteWarning(LogMessageTitle, $"Could not resolve Flow service object id {snapshot.FlowServiceObjectId.Value} for workflow element {snapshot.WorkflowElementId}.");
                return null;
            }
            if (!FlowObjectEligibility.IsLive(flowObject))
            {
                RefuseFlowObject(snapshot.WorkflowElementId, GetRefusedLabel(flowObject!.Name, flowObject.Id),
                    $"Flow service object id {flowObject.Id} is not offered in the request module: {FlowObjectEligibility.DescribeWhyNotLive(flowObject)}");
                return null;
            }
            return FlowServiceReference.FromObject(flowObject!);
        }

        /// <summary>
        /// Resolves the Flow service group a request element names by id, refusing a group that is no
        /// longer offered or live for the same reason as an ineligible object. A group that a group_modify task of
        /// this run replaced resolves to its new group, before the check, as the replaced group is no longer offered.
        /// </summary>
        private FlowServiceReference? TryResolveServiceGroupId(FlowServiceSnapshot snapshot, FlowSyncFlowData context, FlowGroupMaps groupMaps)
        {
            if (!snapshot.FlowServiceGroupId.HasValue)
            {
                return null;
            }
            if (groupMaps.ReplacedServiceGroups.TryGetValue(snapshot.FlowServiceGroupId.Value, out FlowServiceReference? newGroup))
            {
                return newGroup;
            }
            if (context.SvcGroupsById.TryGetValue(snapshot.FlowServiceGroupId.Value, out FlowSvcGroup? namedGroup)
                && !FlowObjectEligibility.IsLive(namedGroup))
            {
                RefuseFlowObject(snapshot.WorkflowElementId, GetRefusedLabel(namedGroup!.Name, namedGroup.Id),
                    $"Flow service group id {namedGroup.Id} is not offered in the request module: {FlowObjectEligibility.DescribeWhyNotLive(namedGroup)}");
                return null;
            }
            FlowServiceReference? groupReference = TryBuildServiceGroupReference(snapshot.FlowServiceGroupId.Value, context);
            if (groupReference == null)
            {
                Log.WriteWarning(LogMessageTitle, $"Could not resolve Flow service group id {snapshot.FlowServiceGroupId.Value} for workflow element {snapshot.WorkflowElementId}.");
            }
            return groupReference;
        }

        private static FlowServiceReference? TryResolveOriginalServiceObject(FlowServiceSnapshot snapshot, FlowSyncFlowData context)
        {
            if (!snapshot.OriginalServiceId.HasValue)
            {
                return null;
            }
            if (context.SvcObjectHashes.TryGetValue(snapshot.OriginalServiceId.Value, out string? originalServiceHash)
                && context.SvcObjects.TryGetValue(originalServiceHash, out FlowSvcObject? originalFlowObject))
            {
                return FlowServiceReference.FromObject(originalFlowObject!);
            }
            return null;
        }

        private static FlowServiceReference? TryResolveServiceGroupName(FlowServiceSnapshot snapshot, FlowGroupMaps groupMaps, bool allowGroupNameReference)
        {
            if (!allowGroupNameReference || !IsServiceGroupReference(snapshot))
            {
                return null;
            }
            if (groupMaps.ServiceGroups.TryGetValue(snapshot.GroupName!, out FlowServiceReference? mappedGroup))
            {
                return mappedGroup;
            }
            Log.WriteWarning(LogMessageTitle, $"Could not resolve Flow service group '{snapshot.GroupName}' for workflow element {snapshot.WorkflowElementId}.");
            return null;
        }

        private async Task<FlowServiceReference?> ResolveOrCreateServiceObject(FlowServiceSnapshot snapshot, FlowSyncFlowData context)
        {
            if (!CanCreateServiceObject(snapshot))
            {
                return null;
            }

            int protoId = snapshot.ProtoId!.Value;
            int? portEnd = snapshot.PortEnd ?? snapshot.Port;
            string name = BuildServiceObjectName(snapshot, context);
            FlowSvcObject newFlowSvcObject = new()
            {
                ProtoId = protoId,
                PortStart = snapshot.Port,
                PortEnd = portEnd
            };
            string? deterministicHash = newFlowSvcObject.TryCalculateHash();
            string hash = deterministicHash ?? FlowHashGenerator.GenerateRandomHash();
            FlowSvcObject? existingObject = deterministicHash != null
                ? FindServiceObjectByHash(deterministicHash, context)
                : FindReusableServiceObject(name, protoId, context);
            if (existingObject != null)
            {
                return FlowServiceReference.FromObject(existingObject);
            }

            return FlowServiceReference.FromObject(await InsertServiceObject(name, protoId, snapshot.Port, portEnd, hash, context));
        }

        /// <summary>
        /// Returns the Flow service object carrying the given deterministic hash, if it already exists.
        /// </summary>
        private static FlowSvcObject? FindServiceObjectByHash(string hash, FlowSyncFlowData context)
        {
            return context.SvcObjects.TryGetValue(hash, out FlowSvcObject? existingObject) ? existingObject : null;
        }

        /// <summary>
        /// Finds an existing port-less Flow service object that can be reused instead of creating a duplicate.
        /// Services without ports get a random hash, so protocol and name are the only stable criteria to match them on.
        /// </summary>
        private static FlowSvcObject? FindReusableServiceObject(string name, int protoId, FlowSyncFlowData context)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return null;
            }
            return context.SvcObjects.Values
                .Where(flowObject => IsReusableFlowObject(flowObject.State, flowObject.RemovedDate)
                    && flowObject.ProtoId == protoId
                    && !flowObject.PortStart.HasValue
                    && string.Equals(flowObject.Name, name, StringComparison.OrdinalIgnoreCase))
                .OrderBy(flowObject => flowObject.Id)
                .FirstOrDefault();
        }

        /// <summary>
        /// Inserts a new Flow service object and keeps the local context in sync with the persisted values.
        /// </summary>
        private async Task<FlowSvcObject> InsertServiceObject(string name, int protoId, int? portStart, int? portEnd, string hash, FlowSyncFlowData context)
        {
            // we expect the canonical ANY service object to generally exist already, but as fallback, we need to create it as implemented (the any object may not be set to anything else)
            string state = IsCanonicalAnyServiceObject(protoId, portStart, portEnd) ? FlowState.Implemented : FlowState.Requested;
            FlowSvcObjectInsert insert = new()
            {
                Name = name,
                PortStart = portStart,
                PortEnd = portEnd,
                IpProtoId = protoId,
                SvcObjHash = hash,
                State = state,
                RemovedDate = null,
                ShowInRequestModule = true
            };
            List<FlowSvcObjectInsert> objects = [insert];
            FlowSvcObject inserted = context is FlowPreview preview
                ? new FlowSvcObject { Id = preview.NextId() }
                : (await apiConnection.SendQueryAsync<FlowSvcObjectInsertResult>(FlowQueries.insertFlowSvcObjects, new { objects })).Returning.First();
            inserted.Name = name;
            inserted.PortStart = portStart;
            inserted.PortEnd = portEnd;
            inserted.ProtoId = protoId;
            inserted.Hash = hash;
            inserted.State = state;
            inserted.ShowInRequestModule = true;
            context.Add(inserted);
            return inserted;
        }

        private static bool IsCanonicalAnyServiceObject(int protoId, int? portStart, int? portEnd)
        {
            return protoId == GlobalConst.kAnyIpProtocolId && !portStart.HasValue && !portEnd.HasValue;
        }

        private static bool CanCreateServiceObject(FlowServiceSnapshot snapshot)
        {
            if (snapshot.ProtoId.HasValue)
            {
                return true;
            }
            string originalServiceMessage = snapshot.OriginalServiceId.HasValue ? $" selected service id {snapshot.OriginalServiceId.Value}," : "";
            Log.WriteWarning(LogMessageTitle, $"Could not resolve service element {snapshot.WorkflowElementId}:{originalServiceMessage} no matching Flow service object/group and no protocol for creating a Flow service object.");
            return false;
        }

        private static FlowServiceReference? TryBuildServiceGroupReference(long groupId, FlowSyncFlowData context)
        {
            if (!context.SvcGroupsById.TryGetValue(groupId, out FlowSvcGroup? group))
            {
                return null;
            }

            List<long> memberObjectIds = [];
            List<string> memberHashes = [];
            foreach (FlowSvcGroupMember member in group.SvcGroupMembers)
            {
                if (context.SvcObjectsById.TryGetValue(member.SvcObjectId, out FlowSvcObject? memberObject))
                {
                    memberObjectIds.Add(member.SvcObjectId);
                    memberHashes.Add(memberObject!.Hash);
                }
            }

            return memberHashes.Count == 0 ? null : FlowServiceReference.FromGroup(group!, memberObjectIds, memberHashes);
        }
    }
}
