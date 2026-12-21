using FWO.Data.Flow;

namespace FWO.Services.Flow
{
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
        string Protocol = "")
    {
        /// <summary>
        /// True if the cause names a normalized object that can be stored in flow.sync_skip_cause.
        /// </summary>
        public bool HasObject => Reason != FlowSyncSkipReason.RuleFieldEmpty && Reason != FlowSyncSkipReason.Unknown && ObjectId > 0;
    }
}
