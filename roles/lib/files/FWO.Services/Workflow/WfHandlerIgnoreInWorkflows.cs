using System.Globalization;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Data;
using FWO.Data.Workflow;
using FWO.Logging;

namespace FWO.Services.Workflow
{
    /// <summary>
    /// Applies the device specific setting ignoreInWorkflows: ignored managements and gateways are offered in no selection
    /// of a request task, dropped from the gateways found by the path analysis and get no new implementation task. Tasks of
    /// open tickets stay as they are.
    /// </summary>
    public partial class WfHandler
    {
        private const string kIgnoreInWorkflowsLogTitle = "Ignore in workflows";

        /// <summary>Text key of the request task comment listing the gateways left out because they are ignored in workflows.</summary>
        public const string kIgnoredGatewaysCommentTextKey = "U8007";

        private const string kNameSeparator = ", ";

        /// <summary>
        /// The managements and gateways left out of all workflows, loaded with the devices at initialization; nothing is
        /// ignored before, or when the settings cannot be read.
        /// </summary>
        public WorkflowIgnoreList IgnoredInWorkflows { get; internal set; } = WorkflowIgnoreList.None;

        /// <summary>
        /// The gateways offered for selection in a request task: all gateways not ignored in workflows, without the members
        /// of a cluster, whose cluster is offered instead.
        /// </summary>
        public List<Device> WorkflowDevices => SelectableGateways(Devices);

        /// <summary>
        /// Returns the gateways offered for selection: those not ignored in workflows and no cluster members. The gateways
        /// already stored in a task stay selectable, so that editing an open task does not drop them.
        /// </summary>
        /// <param name="gateways">Gateways to choose from.</param>
        /// <param name="keptIds">Gateways kept even if ignored or cluster members, e.g. the one already selected in an open task.</param>
        public List<Device> SelectableGateways(IEnumerable<Device> gateways, IEnumerable<int>? keptIds = null)
        {
            List<int> kept = [.. keptIds ?? []];
            return DeviceClusterFilter.WithoutClusterMembers(IgnoredInWorkflows.WithoutIgnoredGateways(gateways, kept), kept);
        }

        /// <summary>Returns the managements offered for selection in a request task: those not ignored in workflows.</summary>
        /// <param name="managements">Managements to choose from.</param>
        public List<Management> WorkflowManagements(IEnumerable<Management> managements)
        {
            return IgnoredInWorkflows.WithoutIgnoredManagements(managements);
        }

        /// <summary>
        /// Checks the effective target of a new manual task. A gateway uses its own effective setting, including an
        /// override of its management; a task without gateway uses its management or the request management.
        /// </summary>
        private bool IsNewImplTaskTargetIgnored(WfReqTask reqTask, WfImplTask implTask)
        {
            return implTask.DeviceId is > 0
                ? IgnoredInWorkflows.IsGatewayIgnored(implTask.DeviceId)
                : IgnoredInWorkflows.IsManagementIgnored(implTask.ManagementId ?? reqTask.ManagementId);
        }

        /// <summary>
        /// Loads the managements and gateways ignored in workflows for the loaded devices and managements. The middleware
        /// server does not load the managements at initialization, so they are loaded here for the check only.
        /// </summary>
        private async Task LoadIgnoredInWorkflows(ApiConnection activeApiConnection)
        {
            List<Management> managements = Managements;
            if (managements.Count == 0)
            {
                try
                {
                    managements = await activeApiConnection.SendQueryAsync<List<Management>>(DeviceQueries.getManagementHierarchy) ?? [];
                }
                catch (Exception exception)
                {
                    Log.WriteWarning(kIgnoreInWorkflowsLogTitle, $"Could not load the managements, only gateways are checked: {exception.Message}");
                }
            }
            IgnoredInWorkflows = await WorkflowIgnoreList.Load(activeApiConnection, Devices, managements);
        }

        /// <summary>
        /// Drops the gateways ignored in workflows from the gateways found or entered for a request task. If any is
        /// dropped, a comment on the request task names them, so that the requester sees why they get no implementation
        /// task. A null entry (one task without gateway) is kept.
        /// </summary>
        /// <param name="reqTask">Request task the gateways belong to.</param>
        /// <param name="gatewayIds">Gateways found or entered.</param>
        /// <returns>The gateways not ignored, in their order.</returns>
        internal async Task<List<int?>> DropIgnoredGateways(WfReqTask reqTask, List<int?> gatewayIds)
        {
            List<int> ignoredIds = [.. gatewayIds.OfType<int>().Where(gatewayId => IgnoredInWorkflows.IsGatewayIgnored(gatewayId)).Distinct()];
            if (ignoredIds.Count == 0)
            {
                return gatewayIds;
            }
            string gatewayNames = string.Join(kNameSeparator, ignoredIds.Select(GatewayName));
            Log.WriteInfo(kIgnoreInWorkflowsLogTitle, $"Request task {reqTask.Id}: gateways ignored in workflows left out: {gatewayNames}.");
            await AddCommentToReqTask(reqTask, string.Format(CultureInfo.InvariantCulture, userConfig.GetText(kIgnoredGatewaysCommentTextKey), gatewayNames));
            return [.. gatewayIds.Where(gatewayId => !IgnoredInWorkflows.IsGatewayIgnored(gatewayId))];
        }

        /// <summary>
        /// Drops the gateways ignored in workflows from the gateways found by a path analysis, see
        /// <see cref="DropIgnoredGateways(WfReqTask, List{int?})"/>.
        /// </summary>
        internal async Task<List<Device>> DropIgnoredGateways(WfReqTask reqTask, List<Device> gateways)
        {
            List<int?> keptIds = await DropIgnoredGateways(reqTask, [.. gateways.Select(gateway => (int?)gateway.Id)]);
            return [.. gateways.Where(gateway => keptIds.Contains(gateway.Id))];
        }

        private string GatewayName(int gatewayId)
        {
            return Devices.FirstOrDefault(device => device.Id == gatewayId)?.Name ?? gatewayId.ToString(CultureInfo.InvariantCulture);
        }
    }
}
