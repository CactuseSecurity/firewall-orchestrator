namespace FWO.Data
{
    /// <summary>Selects the gateways offered as targets: clusters and stand-alone gateways, not the members of a cluster.</summary>
    public static class DeviceClusterFilter
    {
        /// <summary>Returns the gateways without the members of a cluster, in their order.</summary>
        /// <param name="gateways">Gateways to filter.</param>
        /// <param name="keptIds">Gateways kept even if they are cluster members, e.g. the one already selected in an open task.</param>
        public static List<Device> WithoutClusterMembers(IEnumerable<Device> gateways, IEnumerable<int>? keptIds = null)
        {
            HashSet<int> kept = [.. keptIds ?? []];
            return [.. gateways.Where(gateway => !gateway.IsClusterMember || kept.Contains(gateway.Id))];
        }

        /// <summary>
        /// Returns the gateways that may be selected as the cluster of a gateway: the other gateways of its management
        /// that are no cluster members themselves, so that clusters are not nested.
        /// </summary>
        /// <param name="gateway">The gateway whose cluster is selected.</param>
        /// <param name="gateways">All gateways.</param>
        public static List<Device> PossibleClusters(Device gateway, IEnumerable<Device> gateways)
        {
            return [.. gateways.Where(candidate => candidate.Id != gateway.Id
                && candidate.Management.Id == gateway.Management.Id
                && !candidate.IsClusterMember)];
        }

        /// <summary>Returns whether the gateway has cluster members, so that it may not become a member itself.</summary>
        /// <param name="gateway">The gateway.</param>
        /// <param name="gateways">All gateways.</param>
        public static bool HasMembers(Device gateway, IEnumerable<Device> gateways)
        {
            return gateway.Id > 0 && gateways.Any(candidate => candidate.ClusterDeviceId == gateway.Id);
        }

        /// <summary>
        /// Returns whether the gateway has cluster members on another management than its own, e.g. after it was moved to
        /// another management; a cluster and its members have to stay on the same management.
        /// </summary>
        /// <param name="gateway">The gateway with its (changed) management.</param>
        /// <param name="gateways">All gateways.</param>
        public static bool HasMembersOnOtherManagement(Device gateway, IEnumerable<Device> gateways)
        {
            return gateway.Id > 0 && gateways.Any(candidate => candidate.ClusterDeviceId == gateway.Id
                && candidate.Id != gateway.Id && candidate.Management?.Id != gateway.Management?.Id);
        }
    }
}
