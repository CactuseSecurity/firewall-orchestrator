using FWO.Api.Client;
using FWO.Basics;

namespace FWO.Services
{
    /// <summary>
    /// Writes an info entry to the monitoring log (source <see cref="GlobalConst.kFlowSync"/>) when the objects that
    /// keep rules of a management out of the flow data change, so that admins can see them in the UI and not only in
    /// the middleware log.
    /// <para>
    /// Rules left out of the flow data are expected on most installations, so this is deliberately no alert: an open
    /// alert marks the monitoring menu for every admin until it is acknowledged. The flow sync runs after every import,
    /// so an entry is only written when the situation of a management changes. The last written description per
    /// management is kept in memory; after a middleware restart the first sync of each management writes one entry again.
    /// </para>
    /// </summary>
    internal sealed class FlowSyncMonitoringLog(ApiConnection apiConnection)
    {
        internal const string kLogTitle = "Flow sync";
        internal const string kResolvedDescription = "All rules of this management that the flow sync considers are in the flow data again.";
        private const int kInfoSeverity = 0;

        private readonly Dictionary<int, string> lastDescriptionByManagement = [];

        /// <summary>
        /// Writes a monitoring log entry if the skip report of a management differs from the last entry written for it.
        /// A management that had skipped rules and has none any more gets one entry saying so.
        /// </summary>
        /// <param name="mgmId">Management whose rules were synchronized.</param>
        /// <param name="report">Skip report of the rules of this management.</param>
        public async Task UpdateAsync(int mgmId, FlowSyncSkipReport report)
        {
            string description = report.BuildMonitoringDescription();
            bool hadEntry = lastDescriptionByManagement.TryGetValue(mgmId, out string? lastDescription);
            if (description == (lastDescription ?? ""))
            {
                return;
            }

            if (description.Length == 0)
            {
                if (hadEntry)
                {
                    await WriteEntryAsync(mgmId, kResolvedDescription);
                }
                lastDescriptionByManagement.Remove(mgmId);
                return;
            }

            await WriteEntryAsync(mgmId, description);
            lastDescriptionByManagement[mgmId] = description;
        }

        /// <summary>
        /// Writes one info entry to the monitoring log. <see cref="AlertHelper.AddLogEntry"/> logs its own errors and
        /// does not throw, so a failed write never interrupts the flow sync.
        /// </summary>
        private Task WriteEntryAsync(int mgmId, string description)
        {
            return AlertHelper.AddLogEntry(apiConnection, kInfoSeverity, kLogTitle, description, GlobalConst.kFlowSync, mgmId);
        }
    }
}
