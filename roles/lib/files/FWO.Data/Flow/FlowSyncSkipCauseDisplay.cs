using FWO.Basics;

namespace FWO.Data.Flow
{
    /// <summary>
    /// Display and mapping helpers for the objects that keep rules out of the flow data, as listed in Settings > Flow.
    /// </summary>
    public static class FlowSyncSkipCauseDisplay
    {
        /// <summary>Text key of the status of an object that is not mapped yet.</summary>
        public const string kStatusOpen = "flow_sync_status_open";
        /// <summary>Text key of the status of an object mapped since the last flow sync of its management.</summary>
        public const string kStatusMapped = "flow_sync_status_mapped";
        /// <summary>Text key of the status of an object that cannot be mapped.</summary>
        public const string kStatusNotMappable = "flow_sync_status_not_mappable";

        /// <summary>
        /// Returns the text key that explains the reason.
        /// </summary>
        public static string GetReasonTextKey(FlowSyncSkipReason reason)
        {
            return reason switch
            {
                FlowSyncSkipReason.ServiceWithoutProtocol => "flow_skip_reason_service_without_protocol",
                FlowSyncSkipReason.ServiceWithoutPorts => "flow_skip_reason_service_without_ports",
                FlowSyncSkipReason.NetworkObjectWithoutIp => "flow_skip_reason_network_object_without_ip",
                FlowSyncSkipReason.TimeObjectWithoutTimes => "flow_skip_reason_time_object_without_times",
                FlowSyncSkipReason.GroupWithoutMembers => "flow_skip_reason_group_without_members",
                FlowSyncSkipReason.GroupNotInFlow => "flow_skip_reason_group_not_in_flow",
                _ => "flow_skip_reason_unknown"
            };
        }

        /// <summary>
        /// Returns the text key of the title of the list of objects without flow object of the given kind.
        /// </summary>
        public static string GetListTitleKey(FlowSyncSkipCauseKind kind)
        {
            return kind switch
            {
                FlowSyncSkipCauseKind.Service => "service_objects_without_flow",
                FlowSyncSkipCauseKind.TimeObject => "time_objects_without_flow",
                _ => "network_objects_without_flow"
            };
        }

        /// <summary>
        /// Returns the text key of the column with the technical data of <see cref="FormatTechnicalDetails"/>: the
        /// protocol of a service, the type of a network object. Null for time objects, which have none to show.
        /// </summary>
        public static string? GetTechnicalDetailsTitleKey(FlowSyncSkipCauseKind kind)
        {
            return kind switch
            {
                FlowSyncSkipCauseKind.Service => "protocol",
                FlowSyncSkipCauseKind.NetworkObject => "type",
                _ => null
            };
        }

        /// <summary>
        /// Returns the text key of the status of the object.
        /// </summary>
        public static string GetStatusTextKey(FlowSyncSkipCauseEntry entry)
        {
            if (!entry.IsMappable)
            {
                return kStatusNotMappable;
            }
            return entry.IsMappedSinceSync ? kStatusMapped : kStatusOpen;
        }

        /// <summary>
        /// True if the object can be mapped now: its reason allows a manual mapping, and it is not mapped yet.
        /// </summary>
        public static bool CanMap(FlowSyncSkipCauseEntry entry)
        {
            return entry.IsMappable && !entry.IsMappedSinceSync;
        }

        /// <summary>
        /// Describes the technical data that matters for the mapping: protocol of a service, type of a network object.
        /// Time objects that block rules have no times, so there is nothing to show.
        /// </summary>
        public static string FormatTechnicalDetails(FlowSyncSkipCauseEntry entry)
        {
            string details = entry.Kind switch
            {
                FlowSyncSkipCauseKind.Service => entry.Service?.Protocol?.Name ?? entry.Service?.ProtoId?.ToString() ?? "",
                FlowSyncSkipCauseKind.NetworkObject => entry.NetworkObject?.Type.Name ?? "",
                _ => ""
            };
            string groupType = entry.Kind == FlowSyncSkipCauseKind.Service ? entry.Service?.Type.Name ?? "" : "";
            if (string.Equals(groupType, ServiceType.Group, StringComparison.OrdinalIgnoreCase))
            {
                details = groupType;
            }
            return string.IsNullOrWhiteSpace(details) ? "-" : details;
        }

        /// <summary>
        /// Finds the object of another management that most likely is the same as the mapped one: the only candidate
        /// with the same name (ignoring case and surrounding blanks) and compatible technical data.
        /// </summary>
        /// <typeparam name="T">Type of the candidate objects.</typeparam>
        /// <param name="candidates">Mapping candidates of the other management.</param>
        /// <param name="name">Name of the mapped object.</param>
        /// <param name="getName">Returns the name of a candidate.</param>
        /// <param name="isCompatible">Returns true if the technical data of a candidate fits the mapped object.</param>
        /// <returns>The suggested candidate, or null if there is none or more than one.</returns>
        public static T? FindSuggestion<T>(IEnumerable<T> candidates, string name, Func<T, string?> getName, Func<T, bool> isCompatible) where T : class
        {
            string normalizedName = name.Trim();
            if (normalizedName.Length == 0)
            {
                return null;
            }
            List<T> matches = [.. candidates.Where(candidate =>
                string.Equals((getName(candidate) ?? "").Trim(), normalizedName, StringComparison.OrdinalIgnoreCase) && isCompatible(candidate))];
            return matches.Count == 1 ? matches[0] : null;
        }

        /// <summary>
        /// Returns the candidates with the selected one first, so that a paged table shows the selection on its first
        /// page. The order of the other candidates stays as it is.
        /// </summary>
        /// <typeparam name="T">Type of the candidate objects.</typeparam>
        /// <param name="candidates">Mapping candidates of one management.</param>
        /// <param name="selected">The selected candidate, or null.</param>
        /// <returns>The reordered candidates, or the given list if nothing is selected.</returns>
        public static List<T> WithSelectedFirst<T>(List<T> candidates, T? selected) where T : class
        {
            if (selected == null)
            {
                return candidates;
            }
            return [selected, .. candidates.Where(candidate => !ReferenceEquals(candidate, selected))];
        }
    }
}
