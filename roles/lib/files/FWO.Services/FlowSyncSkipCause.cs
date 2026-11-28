namespace FWO.Services
{
    /// <summary>
    /// Why an object keeps a rule out of the flow data.
    /// </summary>
    internal enum FlowSyncSkipReason
    {
        /// <summary>The service has no IP protocol, so no flow service object can represent it.</summary>
        ServiceWithoutProtocol,
        /// <summary>The service has a protocol but no ports and is not mapped manually.</summary>
        ServiceWithoutPorts,
        /// <summary>The network object has no IP address and is not mapped manually.</summary>
        NetworkObjectWithoutIp,
        /// <summary>The time object has neither start nor end time and is not mapped manually.</summary>
        TimeObjectWithoutTimes,
        /// <summary>The group has no member that is not a group itself.</summary>
        GroupWithoutMembers,
        /// <summary>All members of the group resolve, but the group has no flow group.</summary>
        GroupNotInFlow,
        /// <summary>The rule has no object in one of its fields.</summary>
        RuleFieldEmpty,
        /// <summary>The rule was skipped, but no single object could be named as the cause.</summary>
        Unknown
    }

    /// <summary>
    /// An object that keeps a rule out of the flow data, with the reason.
    /// For <see cref="FlowSyncSkipReason.RuleFieldEmpty"/> and <see cref="FlowSyncSkipReason.Unknown"/> the
    /// object kind names the rule field and the object id is 0, so that all rules with this cause are counted together.
    /// </summary>
    internal sealed record FlowSyncSkipCause(
        FlowSyncSkipReason Reason,
        string ObjectKind,
        long ObjectId,
        string ObjectName = "",
        string ObjectUid = "",
        string Protocol = "");
}
