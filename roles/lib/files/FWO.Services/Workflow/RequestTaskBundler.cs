using FWO.Data;
using FWO.Data.Workflow;
using NetTools;

namespace FWO.Services.Workflow
{
    public class RequestTaskBundler
    {
        private const string BundleIdPrefix = "bundle-";
        private static readonly IReadOnlyDictionary<string, List<IPAddressRange>> kNoCatalogGroupRanges = new Dictionary<string, List<IPAddressRange>>();

        /// <summary>What zone keys are computed from: the ticket's tasks, the zones, and the resolved catalog groups.</summary>
        private sealed record ZoneContext(List<WfReqTask> TicketTasks, bool CleanZones, List<NetworkZone> NetworkZones,
            IReadOnlyDictionary<string, List<IPAddressRange>> CatalogGroupRanges);

        /// <summary>
        /// Assigns the request tasks that can be bundled to bundle ids.
        /// </summary>
        /// <param name="requestTasks">All tasks of the ticket, including the object and group tasks access elements refer to.</param>
        /// <param name="bundleType">The bundling rule.</param>
        /// <param name="cleanZones">Whether bundled tasks must have the same source and destination zones.</param>
        /// <param name="networkZones">The zones compared with clean zones.</param>
        /// <param name="catalogGroupRanges">Member ranges of Flow catalog groups the elements refer to without an address of
        /// their own, see <see cref="RequestElementRanges.ResolveCatalogGroupsAsync"/>; null if none were resolved.</param>
        /// <returns>The bundle id per request task id.</returns>
        public Dictionary<long, string> BuildBundleAssignments(IEnumerable<WfReqTask> requestTasks, BundleTaskType bundleType,
            bool cleanZones = false, IEnumerable<NetworkZone>? networkZones = null,
            IReadOnlyDictionary<string, List<IPAddressRange>>? catalogGroupRanges = null)
        {
            ZoneContext zoneContext = new([.. requestTasks], cleanZones, networkZones?.ToList() ?? [], catalogGroupRanges ?? kNoCatalogGroupRanges);
            return bundleType switch
            {
                BundleTaskType.TwoOutOfThree => BuildTwoOutOfThreeAssignments(zoneContext),
                _ => []
            };
        }

        /// <summary>
        /// Returns clean-zone bundling candidate task ids whose source or destination IPs do not resolve to configured zones.
        /// </summary>
        /// <param name="requestTasks">All tasks of the ticket, including the object and group tasks access elements refer to.</param>
        /// <param name="cleanZones">Whether bundled tasks must have the same source and destination zones.</param>
        /// <param name="networkZones">The zones compared with clean zones.</param>
        /// <param name="catalogGroupRanges">Member ranges of Flow catalog groups, see <see cref="BuildBundleAssignments"/>.</param>
        public List<long> FindTasksWithUnresolvedCleanZones(IEnumerable<WfReqTask> requestTasks, bool cleanZones,
            IEnumerable<NetworkZone>? networkZones = null, IReadOnlyDictionary<string, List<IPAddressRange>>? catalogGroupRanges = null)
        {
            ZoneContext zoneContext = new([.. requestTasks], cleanZones, networkZones?.ToList() ?? [], catalogGroupRanges ?? kNoCatalogGroupRanges);
            if (!cleanZones || zoneContext.NetworkZones.Count == 0)
            {
                return [];
            }

            return [.. zoneContext.TicketTasks
                .Select(task => RequestTaskBundleSignature.FromTask(task, zoneContext))
                .Where(signature => signature.HasUnresolvedCleanZones())
                .SelectMany(signature => signature.RequestTaskIds)
                .Distinct()
                .Order()];
        }

        private static Dictionary<long, string> BuildTwoOutOfThreeAssignments(ZoneContext zoneContext)
        {
            Dictionary<long, string> assignments = [];
            foreach (RequestTaskBundleSignature signature in BundleTwoOutOfThree(zoneContext.TicketTasks.Select(task =>
                    RequestTaskBundleSignature.FromTask(task, zoneContext)))
                .Where(signature => signature.RequestTaskIds.Count > 1))
            {
                List<long> taskIds = [.. signature.RequestTaskIds.Distinct().Order()];
                string bundleId = $"{BundleIdPrefix}{string.Join("-", taskIds)}";
                foreach (long taskId in taskIds)
                {
                    assignments[taskId] = bundleId;
                }
            }
            return assignments;
        }

        private static List<RequestTaskBundleSignature> BundleTwoOutOfThree(IEnumerable<RequestTaskBundleSignature> signatures)
        {
            List<RequestTaskBundleSignature> mergedSignatures = [.. signatures];
            bool merged;
            do
            {
                merged = MergeFirstMatchingPair(mergedSignatures);
            }
            while (merged);

            return mergedSignatures;
        }

        private static bool MergeFirstMatchingPair(List<RequestTaskBundleSignature> signatures)
        {
            for (int index = 0; index < signatures.Count; ++index)
            {
                for (int compareIndex = index + 1; compareIndex < signatures.Count; ++compareIndex)
                {
                    if (CanBundle(signatures[index], signatures[compareIndex]))
                    {
                        signatures[index] = RequestTaskBundleSignature.Merge(signatures[index], signatures[compareIndex]);
                        signatures.RemoveAt(compareIndex);
                        return true;
                    }
                }
            }
            return false;
        }

        private static bool CanBundle(RequestTaskBundleSignature first, RequestTaskBundleSignature second)
        {
            return first.IsTwoOutOfThreeCandidate()
                && second.IsTwoOutOfThreeCandidate()
                && first.SameBaseContext(second)
                && first.SameTimeObject(second)
                && first.SameZones(second)
                && first.CountEqualDimensions(second) >= 2;
        }

        private sealed class RequestTaskBundleSignature
        {
            public long? TicketId { get; private set; }
            public int? OwnerId { get; private set; }
            public string TaskType { get; private set; } = "";
            public string TaskAction { get; private set; } = "";
            public int? RuleActionId { get; private set; }
            public int? ManagementId { get; private set; }
            public DateTime? TargetBeginDate { get; private set; }
            public DateTime? TargetEndDate { get; private set; }
            public List<long> RequestTaskIds { get; private set; } = [];
            public HashSet<string> SourceKeys { get; private set; } = [];
            public HashSet<string> DestinationKeys { get; private set; } = [];
            public HashSet<string> ServiceKeys { get; private set; } = [];
            public bool CleanZones { get; private set; }
            public HashSet<string> SourceZoneKeys { get; private set; } = [];
            public HashSet<string> DestinationZoneKeys { get; private set; } = [];

            public static RequestTaskBundleSignature FromTask(WfReqTask task, ZoneContext zoneContext)
            {
                return new RequestTaskBundleSignature
                {
                    TicketId = task.TicketId,
                    OwnerId = task.Owners.FirstOrDefault()?.Owner.Id,
                    TaskType = task.TaskType,
                    TaskAction = task.RequestAction,
                    RuleActionId = task.RuleAction,
                    ManagementId = task.ManagementId,
                    TargetBeginDate = task.TargetBeginDate,
                    TargetEndDate = task.TargetEndDate,
                    RequestTaskIds = task.Id > 0 ? [task.Id] : [],
                    SourceKeys = ElementKeys(task.Elements, ElemFieldType.source),
                    DestinationKeys = ElementKeys(task.Elements, ElemFieldType.destination),
                    ServiceKeys = ElementKeys(task.Elements, ElemFieldType.service),
                    CleanZones = zoneContext.CleanZones,
                    SourceZoneKeys = ZoneKeys(task, ElemFieldType.source, zoneContext),
                    DestinationZoneKeys = ZoneKeys(task, ElemFieldType.destination, zoneContext)
                };
            }

            public static RequestTaskBundleSignature Merge(RequestTaskBundleSignature first, RequestTaskBundleSignature second)
            {
                return new RequestTaskBundleSignature
                {
                    TicketId = first.TicketId,
                    OwnerId = first.OwnerId,
                    TaskType = first.TaskType,
                    TaskAction = first.TaskAction,
                    RuleActionId = first.RuleActionId,
                    ManagementId = first.ManagementId,
                    TargetBeginDate = first.TargetBeginDate,
                    TargetEndDate = first.TargetEndDate,
                    RequestTaskIds = [.. first.RequestTaskIds.Concat(second.RequestTaskIds).Distinct().Order()],
                    SourceKeys = [.. first.SourceKeys.Concat(second.SourceKeys)],
                    DestinationKeys = [.. first.DestinationKeys.Concat(second.DestinationKeys)],
                    ServiceKeys = [.. first.ServiceKeys.Concat(second.ServiceKeys)],
                    CleanZones = first.CleanZones,
                    SourceZoneKeys = [.. first.SourceZoneKeys],
                    DestinationZoneKeys = [.. first.DestinationZoneKeys]
                };
            }

            public bool SameBaseContext(RequestTaskBundleSignature other)
            {
                return TicketId == other.TicketId
                    && OwnerId == other.OwnerId
                    && TaskType == other.TaskType
                    && TaskAction == other.TaskAction
                    && RuleActionId == other.RuleActionId
                    && ManagementId == other.ManagementId;
            }

            public bool SameTimeObject(RequestTaskBundleSignature other)
            {
                return TargetBeginDate == other.TargetBeginDate
                    && TargetEndDate == other.TargetEndDate;
            }

            public bool SameZones(RequestTaskBundleSignature other)
            {
                if (!CleanZones && !other.CleanZones)
                {
                    return true;
                }

                return CleanZones
                    && other.CleanZones
                    && SourceZoneKeys.Count > 0
                    && DestinationZoneKeys.Count > 0
                    && SourceZoneKeys.SetEquals(other.SourceZoneKeys)
                    && DestinationZoneKeys.SetEquals(other.DestinationZoneKeys);
            }

            public bool IsTwoOutOfThreeCandidate()
            {
                return TaskType == WfTaskType.access.ToString()
                    && SourceKeys.Count > 0
                    && DestinationKeys.Count > 0
                    && ServiceKeys.Count > 0;
            }

            /// <summary>
            /// Checks whether the candidate lacks resolved source or destination zones in clean-zone mode.
            /// </summary>
            public bool HasUnresolvedCleanZones()
            {
                return CleanZones
                    && IsTwoOutOfThreeCandidate()
                    && (SourceZoneKeys.Count == 0 || DestinationZoneKeys.Count == 0);
            }

            public int CountEqualDimensions(RequestTaskBundleSignature other)
            {
                int equalDimensions = 0;
                equalDimensions += SourceKeys.SetEquals(other.SourceKeys) ? 1 : 0;
                equalDimensions += DestinationKeys.SetEquals(other.DestinationKeys) ? 1 : 0;
                equalDimensions += ServiceKeys.SetEquals(other.ServiceKeys) ? 1 : 0;
                return equalDimensions;
            }

            private static HashSet<string> ElementKeys(IEnumerable<WfReqElement> elements, ElemFieldType field)
            {
                return [.. elements.Where(element => element.Field == field.ToString() && IsMeaningfulElement(element)).Select(ElementKey)];
            }

            /// <summary>
            /// Returns the zones of one side of a task. Elements without an address of their own (references to object or
            /// group tasks, groups of the ticket, Flow catalog groups) count with the ranges they stand for. If the members
            /// of a catalog group behind the side are not known, e.g. because its lookup failed while others succeeded,
            /// the side has no zones: its task is then not bundled, as the zones of the other elements only would compare.
            /// </summary>
            private static HashSet<string> ZoneKeys(WfReqTask task, ElemFieldType field, ZoneContext zoneContext)
            {
                if (!zoneContext.CleanZones || zoneContext.NetworkZones.Count == 0)
                {
                    return [];
                }

                List<IPAddressRange> ranges = RequestElementRanges.SideRanges(task, field, zoneContext.TicketTasks,
                    zoneContext.CatalogGroupRanges, out bool complete);
                if (!complete || ranges.Count == 0)
                {
                    return [];
                }

                return [.. zoneContext.NetworkZones
                    .Where(zone => zone.OverlapExists(ranges, CloneUnseenRanges(ranges)))
                    .Select(ZoneKey)];
            }

            /// <summary>
            /// Creates a fresh mutable unseen-range structure for one zone overlap check.
            /// </summary>
            private static List<List<IPAddressRange>> CloneUnseenRanges(List<IPAddressRange> ranges)
            {
                return [.. ranges.Select(range => new List<IPAddressRange> { new(range.Begin, range.End) })];
            }

            private static string ZoneKey(NetworkZone zone)
            {
                return zone.Id > 0 ? zone.Id.ToString() : zone.Name;
            }

            private static bool IsMeaningfulElement(WfReqElement element)
            {
                return element.NetworkId.HasValue
                    || element.ServiceId.HasValue
                    || element.FlowNetworkObjectId.HasValue
                    || element.FlowNetworkGroupId.HasValue
                    || element.FlowServiceObjectId.HasValue
                    || element.FlowServiceGroupId.HasValue
                    || !string.IsNullOrWhiteSpace(element.IpString)
                    || !string.IsNullOrWhiteSpace(element.Cidr?.CidrString)
                    || !string.IsNullOrWhiteSpace(element.IpEnd)
                    || !string.IsNullOrWhiteSpace(element.CidrEnd?.CidrString)
                    || element.ProtoId.HasValue
                    || element.Port.HasValue
                    || element.PortEnd.HasValue
                    || !string.IsNullOrWhiteSpace(element.Name)
                    || !string.IsNullOrWhiteSpace(element.GroupName);
            }

            private static string ElementKey(WfReqElement element)
            {
                string? groupKey = GroupKey(element);
                if (groupKey != null)
                {
                    return string.Join("|", element.Field, groupKey);
                }

                return string.Join("|",
                [
                    element.Field,
                    element.NetworkId?.ToString() ?? "",
                    element.ServiceId?.ToString() ?? "",
                    element.FlowNetworkObjectId?.ToString() ?? "",
                    element.FlowNetworkGroupId?.ToString() ?? "",
                    element.FlowServiceObjectId?.ToString() ?? "",
                    element.FlowServiceGroupId?.ToString() ?? "",
                    element.IpString ?? element.Cidr?.CidrString ?? "",
                    element.IpEnd ?? element.CidrEnd?.CidrString ?? "",
                    element.ProtoId?.ToString() ?? "",
                    element.Port?.ToString() ?? "",
                    element.PortEnd?.ToString() ?? "",
                    element.Name ?? "",
                    element.GroupName ?? "",
                    element.RequestAction
                ]);
            }

            private static string? GroupKey(WfReqElement element)
            {
                if (element.Field is nameof(ElemFieldType.source) or nameof(ElemFieldType.destination))
                {
                    if (element.FlowNetworkGroupId.HasValue)
                    {
                        return $"network-group-id:{element.FlowNetworkGroupId.Value}";
                    }

                    if (!string.IsNullOrWhiteSpace(element.GroupName))
                    {
                        return $"network-group-name:{element.GroupName.Trim().ToUpperInvariant()}";
                    }
                }
                else if (element.Field == nameof(ElemFieldType.service))
                {
                    if (element.FlowServiceGroupId.HasValue)
                    {
                        return $"service-group-id:{element.FlowServiceGroupId.Value}";
                    }

                    if (!string.IsNullOrWhiteSpace(element.GroupName))
                    {
                        return $"service-group-name:{element.GroupName.Trim().ToUpperInvariant()}";
                    }
                }

                return null;
            }
        }
    }
}
