using FWO.Data;
using Newtonsoft.Json;
using System.Text.Json.Serialization;

namespace FWO.Data.Flow
{
    public class SuperMgmToMgmsMapping
    {
        [JsonProperty("mgm_id"), JsonPropertyName("mgm_id")]
        public int SuperMgmId { get; set; }

        [JsonProperty("sub_mgms"), JsonPropertyName("sub_mgms")]
        public List<SubMgmId> SubMgmIds { get; set; } = [];
    }

    public class SubMgmId
    {
        [JsonProperty("mgm_id"), JsonPropertyName("mgm_id")]
        public int MgmId { get; set; }
    }

    public class FlowSyncManagementData
    {
        [JsonProperty("mgm_id"), JsonPropertyName("mgm_id")]
        public int Id { get; set; }

        [JsonProperty("mgm_name"), JsonPropertyName("mgm_name")]
        public string Name { get; set; } = "";

        [JsonProperty("objects"), JsonPropertyName("objects")]
        public List<NetworkObject> NetworkObjects { get; set; } = [];

        [JsonProperty("services"), JsonPropertyName("services")]
        public List<NetworkService> ServiceObjects { get; set; } = [];

        [JsonProperty("time_objects"), JsonPropertyName("time_objects")]
        public List<TimeObject> TimeObjects { get; set; } = [];

        [JsonProperty("rules"), JsonPropertyName("rules")]
        public List<Rule> Rules { get; set; } = [];
    }

    // Insert DTOs used when creating missing flow entries via GraphQL mutations.

    public class FlowSvcObjectInsert
    {
        [JsonProperty("name"), JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonProperty("port_start"), JsonPropertyName("port_start")]
        public int? PortStart { get; set; }

        [JsonProperty("port_end"), JsonPropertyName("port_end")]
        public int? PortEnd { get; set; }

        [JsonProperty("ip_proto_id"), JsonPropertyName("ip_proto_id")]
        public int IpProtoId { get; set; }

        [JsonProperty("svcobj_hash"), JsonPropertyName("svcobj_hash")]
        public string? SvcObjHash { get; set; }

        [JsonProperty("state"), JsonPropertyName("state")]
        public string? State { get; set; }

        [JsonProperty("removed_date"), JsonPropertyName("removed_date")]
        public DateTime? RemovedDate { get; set; }

        [JsonProperty("show_in_request_module"), JsonPropertyName("show_in_request_module")]
        public bool ShowInRequestModule { get; set; }
    }

    public class FlowTimeObjectInsert
    {
        [JsonProperty("name"), JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonProperty("start_time"), JsonPropertyName("start_time")]
        public DateTime? StartTime { get; set; }

        [JsonProperty("end_time"), JsonPropertyName("end_time")]
        public DateTime? EndTime { get; set; }

        [JsonProperty("timeobj_hash"), JsonPropertyName("timeobj_hash")]
        public string? TimeObjHash { get; set; }

        [JsonProperty("state"), JsonPropertyName("state")]
        public string? State { get; set; }

        [JsonProperty("removed_date"), JsonPropertyName("removed_date")]
        public DateTime? RemovedDate { get; set; }

        [JsonProperty("show_in_request_module"), JsonPropertyName("show_in_request_module")]
        public bool ShowInRequestModule { get; set; }
    }

    public class FlowNwGroupMemberInsert
    {
        [JsonProperty("nwobj_id"), JsonPropertyName("nwobj_id")]
        public long NwObjId { get; set; }
    }

    public class FlowNwGroupInsert
    {
        [JsonProperty("name"), JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonProperty("nwgrp_hash"), JsonPropertyName("nwgrp_hash")]
        public string? NwGrpHash { get; set; }

        [JsonProperty("state"), JsonPropertyName("state")]
        public string? State { get; set; }

        [JsonProperty("removed_date"), JsonPropertyName("removed_date")]
        public DateTime? RemovedDate { get; set; }

        [JsonProperty("show_in_request_module"), JsonPropertyName("show_in_request_module")]
        public bool ShowInRequestModule { get; set; }

        [JsonProperty("nwgroup_members"), JsonPropertyName("nwgroup_members")]
        public FlowNwGroupInsertMembersContainer? NwGroupMembers { get; set; }
    }

    public class FlowNwGroupInsertMembersContainer
    {
        [JsonProperty("data"), JsonPropertyName("data")]
        public List<FlowNwGroupMemberInsert> Data { get; set; } = [];
    }

    public class FlowSvcGroupMemberInsert
    {
        [JsonProperty("svcobj_id"), JsonPropertyName("svcobj_id")]
        public long SvcObjId { get; set; }
    }

    public class FlowSvcGroupInsert
    {
        [JsonProperty("name"), JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonProperty("svcgrp_hash"), JsonPropertyName("svcgrp_hash")]
        public string? SvcGrpHash { get; set; }

        [JsonProperty("state"), JsonPropertyName("state")]
        public string? State { get; set; }

        [JsonProperty("removed_date"), JsonPropertyName("removed_date")]
        public DateTime? RemovedDate { get; set; }

        [JsonProperty("show_in_request_module"), JsonPropertyName("show_in_request_module")]
        public bool ShowInRequestModule { get; set; }

        [JsonProperty("svcgroup_members"), JsonPropertyName("svcgroup_members")]
        public FlowSvcGroupInsertMembersContainer? SvcGroupMembers { get; set; }
    }

    public class FlowSvcGroupInsertMembersContainer
    {
        [JsonProperty("data"), JsonPropertyName("data")]
        public List<FlowSvcGroupMemberInsert> Data { get; set; } = [];
    }

    public class FlowAccessInsert
    {
        [JsonProperty("access_hash"), JsonPropertyName("access_hash")]
        public string? AccessHash { get; set; }

        [JsonProperty("requester_id"), JsonPropertyName("requester_id")]
        public int? RequesterId { get; set; }

        [JsonProperty("owner_id"), JsonPropertyName("owner_id")]
        public int? OwnerId { get; set; }

        [JsonProperty("state"), JsonPropertyName("state")]
        public string? State { get; set; }

        [JsonProperty("removed_date"), JsonPropertyName("removed_date")]
        public DateTime? RemovedDate { get; set; }

        [JsonProperty("allows_traffic"), JsonPropertyName("allows_traffic")]
        public bool AllowsTraffic { get; set; } = true;

        [JsonProperty("access_sources"), JsonPropertyName("access_sources")]
        public FlowAccessInsertMembersContainer? AccessSources { get; set; }

        [JsonProperty("access_source_grps"), JsonPropertyName("access_source_grps")]
        public FlowAccessInsertMembersContainer? AccessSourceGroups { get; set; }

        [JsonProperty("access_destinations"), JsonPropertyName("access_destinations")]
        public FlowAccessInsertMembersContainer? AccessDestinations { get; set; }

        [JsonProperty("access_destination_grps"), JsonPropertyName("access_destination_grps")]
        public FlowAccessInsertMembersContainer? AccessDestinationGroups { get; set; }

        [JsonProperty("access_services"), JsonPropertyName("access_services")]
        public FlowAccessInsertMembersContainer? AccessServices { get; set; }

        [JsonProperty("access_service_grps"), JsonPropertyName("access_service_grps")]
        public FlowAccessInsertMembersContainer? AccessServiceGroups { get; set; }

        [JsonProperty("access_timeobjects"), JsonPropertyName("access_timeobjects")]
        public FlowAccessInsertMembersContainer? AccessTimeObjects { get; set; }
    }

    public class FlowAccessInsertMembersContainer
    {
        [JsonProperty("data"), JsonPropertyName("data")]
        public List<object> Data { get; set; } = [];
    }

    public class FlowMappingUpdate
    {
        public long Id { get; set; }
        public long? FlowId { get; set; }
        public bool FlowActive { get; set; }

        /// <summary>
        /// Flow group a mapped group was mapped to before its members changed, null for an unmapped object.
        /// </summary>
        public long? PreviousFlowId { get; set; }

        /// <summary>
        /// Name of the object, for log messages.
        /// </summary>
        public string? Name { get; set; }
    }

    public class FlowRuleMappingUpdate
    {
        public long Id { get; set; }
        public long? FlowId { get; set; }
    }

    public class MutationResult
    {
        [JsonProperty("affected_rows"), JsonPropertyName("affected_rows")]
        public int AffectedRows { get; set; }
    }

    // Small reference DTOs used in access member lists
    public class NwRef
    {
        [JsonProperty("nwobj_id"), JsonPropertyName("nwobj_id")]
        public long NwObjId { get; set; }
    }

    public class NwGroupRef
    {
        [JsonProperty("nwgrp_id"), JsonPropertyName("nwgrp_id")]
        public long NwGroupId { get; set; }
    }

    public class SvcRef
    {
        [JsonProperty("svcobj_id"), JsonPropertyName("svcobj_id")]
        public long SvcObjId { get; set; }
    }

    public class SvcGroupRef
    {
        [JsonProperty("svcgrp_id"), JsonPropertyName("svcgrp_id")]
        public long SvcGroupId { get; set; }
    }

    public class TimeRef
    {
        [JsonProperty("timeobj_id"), JsonPropertyName("timeobj_id")]
        public long TimeObjId { get; set; }
    }

    /// <summary>
    /// A flow entry whose stored hash does not match the hash calculated from its current state.
    /// </summary>
    public class FlowHashInconsistency
    {
        private const int kMaxDescribedInconsistencies = 20;

        public string EntryType { get; init; } = "";
        public long Id { get; init; }
        public string StoredHash { get; init; } = "";

        /// <summary>
        /// The hash calculated from the current state, or null when no hash can be calculated for the entry.
        /// </summary>
        public string? RecalculatedHash { get; init; }

        /// <inheritdoc />
        public override string ToString()
        {
            return $"{EntryType} id {Id} (stored {StoredHash}, recalculated {RecalculatedHash ?? "none"})";
        }

        /// <summary>
        /// Describes the given inconsistencies for a log message. The number of described entries is capped so
        /// that a flow database with many inconsistent entries does not produce an unreadable log line.
        /// </summary>
        public static string Describe(IReadOnlyList<FlowHashInconsistency> inconsistencies)
        {
            string description = string.Join("; ", inconsistencies.Take(kMaxDescribedInconsistencies));
            return inconsistencies.Count > kMaxDescribedInconsistencies
                ? $"{description}; and {inconsistencies.Count - kMaxDescribedInconsistencies} more"
                : description;
        }
    }

    public class FlowSyncFlowDataInput
    {
        public List<FlowNwObject> NwObjects { get; init; } = [];
        public List<FlowNwGroup> NwGroups { get; init; } = [];
        public List<FlowSvcObject> SvcObjects { get; init; } = [];
        public List<FlowSvcGroup> SvcGroups { get; init; } = [];
        public List<FlowTimeObject> TimeObjects { get; init; } = [];
        public List<FlowAccess> Accesses { get; init; } = [];
        public List<IpProtocol>? IpProtocols { get; init; }
        public List<RuleAction>? RuleActions { get; init; }
    }

    public class FlowSyncFlowData
    {
        public readonly Dictionary<string, FlowNwObject> NwObjects = [];
        public readonly Dictionary<string, FlowNwGroup> NwGroups = [];
        public readonly Dictionary<string, FlowSvcObject> SvcObjects = [];
        public readonly Dictionary<string, FlowSvcGroup> SvcGroups = [];
        public readonly Dictionary<string, FlowTimeObject> TimeObjects = [];
        public readonly Dictionary<string, FlowAccess> Accesses = [];
        public readonly Dictionary<long, FlowNwObject> NwObjectsById = [];
        public readonly Dictionary<long, FlowNwGroup> NwGroupsById = [];
        public readonly Dictionary<long, FlowSvcObject> SvcObjectsById = [];
        public readonly Dictionary<long, FlowSvcGroup> SvcGroupsById = [];
        public readonly Dictionary<int, string> ProtocolNamesById = [];
        public readonly Dictionary<long, FlowTimeObject> TimeObjectsById = [];
        public readonly Dictionary<int, RuleAction> RuleActionsById = [];

        public Dictionary<long, string> NwObjectHashes { get; private set; } = [];
        public Dictionary<long, string> SvcObjectHashes { get; private set; } = [];
        public Dictionary<long, string> TimeObjectHashes { get; private set; } = [];
        public Dictionary<long, string> AccessHashes { get; private set; } = [];

        public FlowSyncFlowData(FlowSyncFlowDataInput input)
        {
            List<FlowNwObject> nwObjects = input.NwObjects;
            List<FlowNwGroup> nwGroups = input.NwGroups;
            List<FlowSvcObject> svcObjects = input.SvcObjects;
            List<FlowSvcGroup> svcGroups = input.SvcGroups;
            List<FlowTimeObject> timeObjects = input.TimeObjects;
            List<FlowAccess> accesses = input.Accesses;

            NwObjects = nwObjects.ToDictionary(fo => fo.Hash, fo => fo);
            NwGroups = nwGroups.ToDictionary(fg => fg.Hash, fg => fg);
            SvcObjects = svcObjects.ToDictionary(fs => fs.Hash, fs => fs);
            SvcGroups = svcGroups.ToDictionary(fsg => fsg.Hash, fsg => fsg);
            TimeObjects = timeObjects.ToDictionary(fto => fto.Hash, fto => fto);
            Accesses = accesses.ToDictionary(fa => fa.Hash, fa => fa);
            NwObjectsById = nwObjects.ToDictionary(flowObject => flowObject.Id);
            NwGroupsById = nwGroups.ToDictionary(group => group.Id);
            SvcObjectsById = svcObjects.ToDictionary(flowObject => flowObject.Id);
            SvcGroupsById = svcGroups.ToDictionary(group => group.Id);
            ProtocolNamesById = (input.IpProtocols ?? []).Where(protocol => !string.IsNullOrWhiteSpace(protocol.Name)).ToDictionary(protocol => protocol.Id, protocol => protocol.Name);
            TimeObjectsById = timeObjects.ToDictionary(timeObject => timeObject.Id);
            RuleActionsById = (input.RuleActions ?? []).ToDictionary(action => action.Id);

            NwObjectHashes = nwObjects.SelectMany(fo => (fo.Objects ?? Enumerable.Empty<NetworkObject>())
                    .Select(o => new { o.Id, ParentHash = fo.Hash }))
                .ToDictionary(x => x.Id, x => x.ParentHash);
            SvcObjectHashes = svcObjects.SelectMany(fs => (fs.Services ?? Enumerable.Empty<NetworkService>())
                    .Select(s => new { s.Id, ParentHash = fs.Hash }))
                .ToDictionary(x => x.Id, x => x.ParentHash);
            TimeObjectHashes = timeObjects.SelectMany(fto => (fto.TimeObjects ?? Enumerable.Empty<TimeObject>())
                    .Select(to => new { to.Id, ParentHash = fto.Hash }))
                .ToDictionary(x => x.Id, x => x.ParentHash);
            AccessHashes = accesses.SelectMany(fa => (fa.Rules ?? Enumerable.Empty<Rule>())
                    .Select(r => new { r.Id, ParentHash = fa.Hash }))
                .ToDictionary(x => x.Id, x => x.ParentHash);

            // link group members to actual detailed objects from corresponding object lists
            nwGroups.ForEach(g => g.NwGroupMembers.ForEach(m => m.NwObject = NwObjectsById[m.NwObjectId]));
            svcGroups.ForEach(g => g.SvcGroupMembers.ForEach(m => m.SvcObject = SvcObjectsById[m.SvcObjectId]));
            accesses.ForEach(a =>
            {
                a.Sources?.ForEach(s => s.NwObject = NwObjectsById[s.NwObjectId]);
                a.SourceGroups?.ForEach(sg => sg.NwGroup = NwGroupsById[sg.NwGroupId]);
                a.Destinations?.ForEach(d => d.NwObject = NwObjectsById[d.NwObjectId]);
                a.DestinationGroups?.ForEach(dg => dg.NwGroup = NwGroupsById[dg.NwGroupId]);
                a.Services?.ForEach(s => s.SvcObject = SvcObjectsById[s.SvcObjectId]);
                a.ServiceGroups?.ForEach(sg => sg.SvcGroup = SvcGroupsById[sg.SvcGroupId]);
                a.TimeObjects?.ForEach(to => to.TimeObject = TimeObjectsById[to.TimeObjectId]);
            });
        }

        public void Add(FlowNwObject flowObject)
        {
            NwObjectsById[flowObject.Id] = flowObject;
            NwObjects[flowObject.Hash] = flowObject;
        }

        public void Add(FlowNwGroup group)
        {
            NwGroupsById[group.Id] = group;
            NwGroups[group.Hash] = group;
        }

        public void Add(FlowSvcObject flowObject)
        {
            SvcObjectsById[flowObject.Id] = flowObject;
            SvcObjects[flowObject.Hash] = flowObject;
        }

        public void Add(FlowSvcGroup group)
        {
            SvcGroupsById[group.Id] = group;
            SvcGroups[group.Hash] = group;
        }

        public void Add(FlowTimeObject timeObject)
        {
            TimeObjectsById[timeObject.Id] = timeObject;
            TimeObjects[timeObject.Hash] = timeObject;
        }

        public void Add(FlowAccess access)
        {
            Accesses[access.Hash] = access;
        }

        /// <summary>
        /// Collects the entries whose stored hash differs from the hash calculated from their current state with
        /// the current hash calculation logic.
        /// Network objects, service objects and time objects where the hash cannot be calculated automatically
        /// (manually created flow objects) are excluded from this check. For groups and accesses, all base
        /// objects contained within the group/access are expected to have valid hashes, so a hash that cannot be
        /// calculated any more is reported as well.
        /// </summary>
        /// <returns>The inconsistent entries with their stored and recalculated hash, empty if there are none.</returns>
        public List<FlowHashInconsistency> GetHashInconsistencies()
        {
            return
            [
                .. CollectInconsistencies(FlowEntryType.kNwObject, NwObjects.Values.Select(entry => (entry.Id, entry.Hash, entry.TryCalculateHash())), false),
                .. CollectInconsistencies(FlowEntryType.kSvcObject, SvcObjects.Values.Select(entry => (entry.Id, entry.Hash, entry.TryCalculateHash())), false),
                .. CollectInconsistencies(FlowEntryType.kTimeObject, TimeObjects.Values.Select(entry => (entry.Id, entry.Hash, entry.TryCalculateHash())), false),
                .. CollectInconsistencies(FlowEntryType.kNwGroup, NwGroups.Values.Select(entry => (entry.Id, entry.Hash, entry.TryCalculateHash())), true),
                .. CollectInconsistencies(FlowEntryType.kSvcGroup, SvcGroups.Values.Select(entry => (entry.Id, entry.Hash, entry.TryCalculateHash())), true),
                .. CollectInconsistencies(FlowEntryType.kAccess, Accesses.Values.Select(entry => (entry.Id, entry.Hash, entry.TryCalculateHash())), true)
            ];
        }

        /// <summary>
        /// Selects the entries of one flow entry type whose stored hash no longer matches their recalculated hash.
        /// Entries without a recalculated hash are only reported when the entry type is expected to always have one.
        /// </summary>
        private static IEnumerable<FlowHashInconsistency> CollectInconsistencies(string entryType,
            IEnumerable<(long Id, string StoredHash, string? RecalculatedHash)> entries, bool reportEntriesWithoutRecalculatedHash)
        {
            return entries
                .Where(entry => (entry.RecalculatedHash != null || reportEntriesWithoutRecalculatedHash)
                    && entry.RecalculatedHash != entry.StoredHash)
                .Select(entry => new FlowHashInconsistency
                {
                    EntryType = entryType,
                    Id = entry.Id,
                    StoredHash = entry.StoredHash,
                    RecalculatedHash = entry.RecalculatedHash
                });
        }
    }
}
