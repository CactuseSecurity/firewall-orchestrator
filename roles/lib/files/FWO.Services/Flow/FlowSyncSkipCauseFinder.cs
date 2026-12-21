using FWO.Basics;
using FWO.Data;
using FWO.Data.Flow;

namespace FWO.Services.Flow
{
    /// <summary>
    /// Names the objects that have no flow object: those that keep a rule out of the flow data, and those of a
    /// management that rules do not use yet. The flow sync stops at the first object it cannot resolve; this finder
    /// looks at all objects of a skipped rule, so that one sync run lists everything an admin has to map. It follows
    /// the same resolution rules as <see cref="FlowSync"/>.
    /// </summary>
    internal static class FlowSyncSkipCauseFinder
    {
        internal const string kKindService = "service";
        internal const string kKindServiceGroup = "service group";
        internal const string kKindNetworkObject = "network object";
        internal const string kKindNetworkGroup = "network group";
        internal const string kKindTimeObject = "time object";
        internal const string kFieldSource = "source";
        internal const string kFieldDestination = "destination";
        internal const string kFieldService = "service";

        /// <summary>
        /// Returns every distinct object of the rule that has no flow object, with the reason. Returns a single
        /// <see cref="FlowSyncSkipReason.Unknown"/> cause if no object can be named, so that the rule is still counted.
        /// </summary>
        internal static List<FlowSyncSkipCause> FindCauses(Rule rule, FlowSyncFlowData flowData)
        {
            List<FlowSyncSkipCause> causes = [];
            AddNetworkFieldCauses(rule.Froms, kFieldSource, flowData, causes);
            AddNetworkFieldCauses(rule.Tos, kFieldDestination, flowData, causes);
            AddServiceFieldCauses(rule.Services, flowData, causes);
            AddTimeCauses(rule.RuleTimes, flowData, causes);

            List<FlowSyncSkipCause> distinctCauses = [.. causes.Distinct()];
            if (distinctCauses.Count == 0)
            {
                distinctCauses.Add(new FlowSyncSkipCause(FlowSyncSkipReason.Unknown, "rule", 0));
            }
            return distinctCauses;
        }

        /// <summary>
        /// Returns the objects of the management that still have no flow object after the sync, whether rules use them
        /// or not: leaf objects without a deterministic hash, the members of groups that keep the group out of the flow
        /// data, and groups without usable members. The sync data only holds objects that were unmapped before the sync,
        /// and the mapped groups; those mapped by the sync, or still matching their flow group, have a hash in the
        /// refreshed flow data and are left out.
        /// </summary>
        internal static List<FlowSyncSkipCause> FindUnmappedObjectCauses(FlowSyncManagementData managementData, FlowSyncFlowData flowData)
        {
            List<FlowSyncSkipCause> causes = [];
            foreach (NetworkObject obj in managementData.NetworkObjects)
            {
                AddNetworkObjectCauses(obj, flowData, causes);
            }
            foreach (NetworkService svc in managementData.ServiceObjects)
            {
                AddServiceCauses(svc, flowData, causes);
            }
            foreach (TimeObject timeObj in managementData.TimeObjects)
            {
                AddTimeObjectCause(timeObj, flowData, causes);
            }
            return [.. causes.Distinct()];
        }

        /// <summary>
        /// Adds the causes of one network field (source or destination) of a rule.
        /// </summary>
        private static void AddNetworkFieldCauses(NetworkLocation[] locations, string field, FlowSyncFlowData flowData, List<FlowSyncSkipCause> causes)
        {
            if (locations.Length == 0)
            {
                causes.Add(new FlowSyncSkipCause(FlowSyncSkipReason.RuleFieldEmpty, field, 0));
                return;
            }
            foreach (var location in locations)
            {
                AddNetworkObjectCauses(location.Object, flowData, causes);
            }
        }

        /// <summary>
        /// Adds the causes of a network object or of the flat members of a network group.
        /// </summary>
        private static void AddNetworkObjectCauses(NetworkObject obj, FlowSyncFlowData flowData, List<FlowSyncSkipCause> causes)
        {
            if (obj.Type.Name != ObjectType.Group)
            {
                AddNetworkLeafCause(obj, flowData, causes);
                return;
            }

            int causeCountBefore = causes.Count;
            HashSet<string> memberHashes = [];
            foreach (var member in obj.ObjectGroupFlats ?? [])
            {
                if (member.Object == null || member.Object.Type.Name == ObjectType.Group)
                {
                    continue;
                }
                if (FlowSync.TryGetFlowNwObjectHash(member.Object, flowData, out var memberHash))
                {
                    memberHashes.Add(memberHash);
                }
                else
                {
                    AddNetworkLeafCause(member.Object, flowData, causes);
                }
            }
            AddGroupCause(causeCountBefore, causes, memberHashes, flowData.NwGroups.ContainsKey, new(kKindNetworkGroup, obj.Id, obj.Name, obj.Uid));
        }

        /// <summary>
        /// Adds a cause for a single network object that has no hash.
        /// </summary>
        private static void AddNetworkLeafCause(NetworkObject obj, FlowSyncFlowData flowData, List<FlowSyncSkipCause> causes)
        {
            if (!FlowSync.TryGetFlowNwObjectHash(obj, flowData, out _))
            {
                causes.Add(new FlowSyncSkipCause(FlowSyncSkipReason.NetworkObjectWithoutIp, kKindNetworkObject, obj.Id, obj.Name, obj.Uid));
            }
        }

        /// <summary>
        /// Adds the causes of the service field of a rule.
        /// </summary>
        private static void AddServiceFieldCauses(ServiceWrapper[] services, FlowSyncFlowData flowData, List<FlowSyncSkipCause> causes)
        {
            if (services.Length == 0)
            {
                causes.Add(new FlowSyncSkipCause(FlowSyncSkipReason.RuleFieldEmpty, kFieldService, 0));
                return;
            }
            foreach (var wrapper in services)
            {
                AddServiceCauses(wrapper.Content, flowData, causes);
            }
        }

        /// <summary>
        /// Adds the causes of a service or of the flat members of a service group.
        /// </summary>
        private static void AddServiceCauses(NetworkService svc, FlowSyncFlowData flowData, List<FlowSyncSkipCause> causes)
        {
            if (svc.Type.Name != ServiceType.Group)
            {
                AddServiceLeafCause(svc, flowData, causes);
                return;
            }

            int causeCountBefore = causes.Count;
            HashSet<string> memberHashes = [];
            foreach (var member in svc.ServiceGroupFlats ?? [])
            {
                if (member.Object == null || member.Object.Type.Name == ServiceType.Group)
                {
                    continue;
                }
                if (FlowSync.TryGetFlowSvcObjectHash(member.Object, flowData, out var memberHash))
                {
                    memberHashes.Add(memberHash);
                }
                else
                {
                    AddServiceLeafCause(member.Object, flowData, causes);
                }
            }
            bool allMembersHaveFlowObjects = memberHashes.All(flowData.SvcObjects.ContainsKey);
            bool HasFlowGroup(string groupHash) => allMembersHaveFlowObjects && flowData.SvcGroups.ContainsKey(groupHash);
            AddGroupCause(causeCountBefore, causes, memberHashes, HasFlowGroup, new(kKindServiceGroup, svc.Id, svc.Name, svc.Uid));
        }

        /// <summary>
        /// Adds a cause for a single service that has no hash.
        /// </summary>
        private static void AddServiceLeafCause(NetworkService svc, FlowSyncFlowData flowData, List<FlowSyncSkipCause> causes)
        {
            if (!svc.ProtoId.HasValue)
            {
                causes.Add(new FlowSyncSkipCause(FlowSyncSkipReason.ServiceWithoutProtocol, kKindService, svc.Id, svc.Name, svc.Uid));
            }
            else if (!FlowSync.TryGetFlowSvcObjectHash(svc, flowData, out _))
            {
                string protocol = string.IsNullOrWhiteSpace(svc.Protocol?.Name) ? svc.ProtoId.Value.ToString() : svc.Protocol.Name;
                causes.Add(new FlowSyncSkipCause(FlowSyncSkipReason.ServiceWithoutPorts, kKindService, svc.Id, svc.Name, svc.Uid, protocol));
            }
        }

        /// <summary>
        /// Adds a cause for the group itself when none of its members was named as a cause: either because it has
        /// no usable member at all, or because its members resolve but the group has no flow group.
        /// </summary>
        private static void AddGroupCause(int causeCountBefore, List<FlowSyncSkipCause> causes, HashSet<string> memberHashes,
            Func<string, bool> hasFlowGroup, GroupIdentity group)
        {
            if (causes.Count > causeCountBefore)
            {
                return;
            }
            if (memberHashes.Count == 0)
            {
                causes.Add(new FlowSyncSkipCause(FlowSyncSkipReason.GroupWithoutMembers, group.Kind, group.Id, group.Name, group.Uid));
            }
            else if (!hasFlowGroup(FlowHashGenerator.GenerateGroupHash(memberHashes)))
            {
                causes.Add(new FlowSyncSkipCause(FlowSyncSkipReason.GroupNotInFlow, group.Kind, group.Id, group.Name, group.Uid));
            }
        }

        /// <summary>
        /// Adds the causes of the time objects of a rule.
        /// </summary>
        private static void AddTimeCauses(List<RuleTime> ruleTimes, FlowSyncFlowData flowData, List<FlowSyncSkipCause> causes)
        {
            foreach (var timeObj in ruleTimes.Select(ruleTime => ruleTime.TimeObj).OfType<TimeObject>())
            {
                AddTimeObjectCause(timeObj, flowData, causes);
            }
        }

        /// <summary>
        /// Adds a cause for a time object that has no hash.
        /// </summary>
        private static void AddTimeObjectCause(TimeObject timeObj, FlowSyncFlowData flowData, List<FlowSyncSkipCause> causes)
        {
            if (!FlowSync.TryGetFlowTimeObjectHash(timeObj, flowData, out _))
            {
                causes.Add(new FlowSyncSkipCause(FlowSyncSkipReason.TimeObjectWithoutTimes, kKindTimeObject, timeObj.Id, timeObj.Name, timeObj.Uid));
            }
        }

        /// <summary>
        /// Identifies a group for its skip cause.
        /// </summary>
        private sealed record GroupIdentity(string Kind, long Id, string Name, string Uid);
    }
}
