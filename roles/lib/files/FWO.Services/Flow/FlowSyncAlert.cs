using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Data;
using FWO.Logging;

namespace FWO.Services.Flow
{
    /// <summary>
    /// Keeps one alert per management (code <see cref="AlertCode.FlowSyncSkippedRules"/>) that says how many rules
    /// cannot be added to the flow data and which objects block the most of them.
    /// <para>
    /// The flow sync runs after every import, so an alert is only written when its text changes. The text is compared
    /// with the last flow sync alert of the management in the database, so a middleware restart does not repeat it.
    /// Writing an alert acknowledges the previous open one of the management (<see cref="AlertHelper.SetAlert"/>), so
    /// each management has at most one open flow sync alert. When no rule is blocked any more, the open alert is
    /// acknowledged and no new alert is written.
    /// </para>
    /// </summary>
    internal sealed class FlowSyncAlert(ApiConnection apiConnection)
    {
        internal const string kAlertTitle = "Rules missing in flow data";
        private const string kLogTitle = "Flow sync";

        /// <summary>
        /// Writes, replaces or acknowledges the flow sync alert of the management according to the skip report.
        /// Failures are logged and do not interrupt the flow sync.
        /// </summary>
        /// <param name="mgmId">Management whose rules were synchronized.</param>
        /// <param name="managementName">Name of the management, used in the description.</param>
        /// <param name="report">Skip report of the rules of this management.</param>
        /// <param name="hadBlockingCausesBefore">Whether the management had stored objects blocking rules before this sync
        /// (<see cref="FlowSyncSkipStore.ReplaceAsync"/>); null if unknown. If it had none, the situation is new, and an
        /// alert with the same text as an acknowledged earlier one is written again.</param>
        public async Task UpdateAsync(int mgmId, string managementName, FlowSyncSkipReport report, bool? hadBlockingCausesBefore)
        {
            try
            {
                string description = report.BuildAlertDescription(managementName);
                Alert? latestAlert = await GetLatestAlertAsync(mgmId);
                bool latestIsOpen = latestAlert != null && latestAlert.AckTimestamp == null;

                if (description.Length == 0)
                {
                    if (latestIsOpen)
                    {
                        await AlertHelper.AcknowledgeAlert(apiConnection, latestAlert!.Id);
                    }
                    return;
                }

                bool sameText = latestAlert?.Description == description;
                bool situationIsNew = hadBlockingCausesBefore == false;
                if (sameText && (latestIsOpen || !situationIsNew))
                {
                    return;
                }

                await AlertHelper.SetAlert(apiConnection, kAlertTitle, description, GlobalConst.kFlowSync, AlertCode.FlowSyncSkippedRules,
                    new AlertHelper.AdditionalAlertData { MgmtId = mgmId });
            }
            catch (Exception exception)
            {
                Log.WriteError(kLogTitle, $"Could not update the flow sync alert of management {mgmId}.", exception);
            }
        }

        /// <summary>
        /// Returns the latest flow sync alert of the management, acknowledged or not.
        /// </summary>
        private async Task<Alert?> GetLatestAlertAsync(int mgmId)
        {
            List<Alert> alerts = await apiConnection.SendQueryAsync<List<Alert>>(MonitorQueries.getLatestAlertByManagement,
                new { mgmId, alertCode = (int)AlertCode.FlowSyncSkippedRules }) ?? [];
            return alerts.FirstOrDefault();
        }
    }
}
