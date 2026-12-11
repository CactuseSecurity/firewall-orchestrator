using System.Globalization;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Workflow;
using FWO.Logging;

namespace FWO.Services.Workflow
{
    /// <summary>
    /// Passes the device specific setting provisionNewRulesDisabled on to those who implement a new rule themselves: an
    /// access task whose rule is implemented by hand (implementation mode manual) or handed to an external ticket system on
    /// a target where new rules are provisioned disabled gets a comment that names these targets, so that the rule is
    /// created disabled there as well. The rule data of the task carries no such marker.
    /// </summary>
    public partial class WfHandler
    {
        private const string kNewRulesDisabledLogTitle = "Provision new rules disabled";

        /// <summary>Text key of the request task comment naming the targets where the new rule is to be created disabled.</summary>
        public const string kNewRulesDisabledCommentTextKey = "U8008";

        /// <summary>
        /// Comments on an access task that the gateways among the given targets whose implementation mode for new rules is
        /// manual and whose new rules are provisioned disabled need the rule created disabled. One task without gateway (a
        /// null entry) is left out, as it names no target. Called before the auto plan filter, so that the hint is also
        /// given when the rules of a gateway are not auto planned and a planner creates its implementation tasks by hand.
        /// </summary>
        /// <param name="reqTask">Rule task the gateways were determined for.</param>
        /// <param name="targets">Gateways determined for the rule task.</param>
        private async Task AddNewRulesDisabledHintForManualGateways(WfReqTask reqTask, List<int?> targets)
        {
            if (!IsNewRuleTaskType(reqTask.TaskType))
            {
                return;
            }
            List<string> gatewayNames = [.. targets.OfType<int>()
                .Select(gatewayId => (Id: gatewayId, Settings: GetResolvedSettings(DeviceSpecificScopeType.Gateway, gatewayId)))
                .Where(gateway => gateway.Settings.ProvisionNewRulesDisabled && gateway.Settings.GetRuleImplementationMode(true) == ProvisioningImplementationMode.Manual)
                .Select(gateway => GatewayName(gateway.Id))];
            await AddNewRulesDisabledHint(reqTask, gatewayNames);
        }

        /// <summary>
        /// Comments on an access task handed to an external ticket system where the rule is to be created disabled: the
        /// management, if new rules are provisioned disabled there, otherwise those of its gateways for which the setting is
        /// on at gateway level, as the request task does not say which of them the rule is for. Gateways ignored in
        /// workflows are left out.
        /// </summary>
        /// <param name="reqTask">Request task handed to the external ticket system.</param>
        /// <param name="settings">Effective settings of the management of the request task.</param>
        /// <param name="managementId">Management of the request task.</param>
        private async Task AddNewRulesDisabledHintForExternalTicketSystem(WfReqTask reqTask, GlobalDeviceSpecificSettings settings, int managementId)
        {
            if (!IsNewRuleTaskType(reqTask.TaskType))
            {
                return;
            }
            if (settings.ProvisionNewRulesDisabled)
            {
                await AddNewRulesDisabledHint(reqTask, [ManagementName(managementId)]);
                return;
            }
            await AddNewRulesDisabledHint(reqTask, await GatewayNamesWithNewRulesDisabled(managementId));
        }

        /// <summary>
        /// The names of the gateways of a management, not ignored in workflows, whose new rules are provisioned disabled.
        /// </summary>
        /// <param name="managementId">Management whose gateways are checked.</param>
        private async Task<List<string>> GatewayNamesWithNewRulesDisabled(int managementId)
        {
            await EnsureDevicesLoaded();
            List<int> gatewayIds = [.. Devices
                .Where(device => device.Management.Id == managementId && !IgnoredInWorkflows.IsGatewayIgnored(device.Id))
                .Select(device => device.Id)];
            if (gatewayIds.Count == 0)
            {
                return [];
            }
            await EnsureAutoPlanSettings(gatewayIds, kNoIds);
            return [.. gatewayIds
                .Where(gatewayId => GetResolvedSettings(DeviceSpecificScopeType.Gateway, gatewayId).ProvisionNewRulesDisabled)
                .Select(GatewayName)];
        }

        /// <summary>
        /// Adds the comment naming the targets, unless there are none or the request task already has the same comment,
        /// e.g. from an earlier run of the action.
        /// </summary>
        private async Task AddNewRulesDisabledHint(WfReqTask reqTask, List<string> targetNames)
        {
            if (targetNames.Count == 0)
            {
                return;
            }
            string targets = string.Join(kNameSeparator, targetNames.Distinct());
            string commentText = string.Format(CultureInfo.InvariantCulture, userConfig.GetText(kNewRulesDisabledCommentTextKey), targets);
            if (reqTask.Comments.Exists(comment => comment.Comment.CommentText == commentText))
            {
                return;
            }
            Log.WriteInfo(kNewRulesDisabledLogTitle, $"Request task {reqTask.Id}: the new rule is to be created disabled on {targets}.");
            await AddCommentToReqTask(reqTask, commentText);
        }

        private string ManagementName(int managementId)
        {
            return Devices.FirstOrDefault(device => device.Management.Id == managementId)?.Management.Name
                ?? Managements.FirstOrDefault(management => management.Id == managementId)?.Name
                ?? managementId.ToString(CultureInfo.InvariantCulture);
        }
    }
}
