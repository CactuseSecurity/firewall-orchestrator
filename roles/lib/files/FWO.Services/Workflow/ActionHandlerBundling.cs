using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Data;
using FWO.Data.Middleware;
using FWO.Data.Workflow;
using FWO.Logging;
using NetTools;
using RestSharp;

namespace FWO.Services.Workflow
{
    public partial class ActionHandler
    {
        /// <summary>Title of the alert raised when clean-zone bundling runs without a designated zone matrix.</summary>
        public const string kCleanZonesWithoutMatrixAlertTitle = "Clean-zone bundling without designated zone matrix";

        /// <summary>
        /// Resolves the Flow catalog groups the elements of request tasks refer to without an address of their own, e.g.
        /// app roles and network areas that already exist on the firewall. Without it the middleware's registered resolver
        /// is used, outside the middleware the middleware client.
        /// </summary>
        public IFlowGroupResolver? FlowGroupResolver { get; set; }

        /// <summary>
        /// Loads the zones clean-zone bundling compares: the zones of the designated zone matrix, the same matrix the
        /// task lists, rule positioning and path analysis resolve zones with. Without that matrix an alert is raised, as
        /// actions that selected a policy before version 10.0.1 then bundle no tasks any more.
        /// </summary>
        /// <param name="action">The executed bundle action.</param>
        /// <param name="bundleParams">Parameters of the action.</param>
        /// <returns>The zones of the designated zone matrix; empty without clean-zone bundling or without that matrix. With clean
        /// zones on, no zones means no task can be bundled.</returns>
        private async Task<List<NetworkZone>> LoadBundleNetworkZones(WfStateAction action, BundleTasksActionParams bundleParams)
        {
            if (!bundleParams.CleanZones)
            {
                return [];
            }

            int matrixId = wfHandler.userConfig.DesignatedZoneMatrixId;
            if (matrixId <= 0)
            {
                string description = $"Task bundling action '{action.Name}' bundles no tasks: clean zones need a designated zone matrix "
                    + "(Settings > Network Matrix), but none is set. Before version 10.0.1 the action used the matrix of a policy selected in the action.";
                Log.WriteWarning("Bundle Tasks", description);
                await RaiseAlertOnce(kCleanZonesWithoutMatrixAlertTitle, description);
                return [];
            }

            List<NetworkZone> zones = await apiConnection.SendQueryAsync<List<NetworkZone>>(
                NetworkZoneQueries.getNetworkZonesForMatrix, new { criterionId = matrixId }) ?? [];
            if (zones.Count == 0)
            {
                Log.WriteWarning("Bundle Tasks", $"Task bundling action '{action.Name}' bundles no tasks: clean zones need zones, but the designated zone matrix {matrixId} has none.");
            }
            return zones;
        }

        /// <summary>
        /// Raises a workflow alert unless the same alert is still open, so that an action executed for every ticket does not
        /// raise one alert per execution. An acknowledged alert is raised again at the next execution.
        /// </summary>
        /// <param name="title">Title of the alert.</param>
        /// <param name="description">Description of the alert.</param>
        private async Task RaiseAlertOnce(string title, string description)
        {
            try
            {
                List<Alert> openAlerts = await apiConnection.SendQueryAsync<List<Alert>>(MonitorQueries.getOpenAlerts) ?? [];
                if (openAlerts.Any(alert => alert.AlertCode == AlertCode.WorkflowAlert && alert.Title == title && alert.Description == description))
                {
                    return;
                }
                await AlertHelper.SetAlert(apiConnection, title, description, GlobalConst.kWorkflow, AlertCode.WorkflowAlert,
                    new AlertHelper.AdditionalAlertData { CompareTitle = true, CompareDesc = true });
            }
            catch (Exception exception)
            {
                Log.WriteWarning("Bundle Tasks", $"The alert '{title}' could not be raised: {exception.Message}");
            }
        }

        /// <summary>
        /// Resolves the member ranges of the Flow catalog groups the ticket's source and destination elements refer to,
        /// so that clean-zone bundling compares their zones. A failed resolution is logged; the groups then count without
        /// zones and their tasks are not bundled.
        /// </summary>
        /// <param name="actionName">Name of the executed action, for the log.</param>
        /// <param name="ticketTasks">All tasks of the ticket.</param>
        /// <returns>The member ranges per <see cref="RequestElementRanges.CatalogGroupKey"/>.</returns>
        private async Task<Dictionary<string, List<IPAddressRange>>> ResolveBundleCatalogGroups(string actionName, List<WfReqTask> ticketTasks)
        {
            List<WfReqElement> groupElements = RequestElementRanges.CatalogGroupReferences(ticketTasks);
            if (groupElements.Count == 0)
            {
                return [];
            }

            IFlowGroupResolver? resolver = FlowGroupResolver
                ?? (useInMwServer ? ServiceProvider.Services?.GetService(typeof(IFlowGroupResolver)) as IFlowGroupResolver : null);
            if (resolver == null && wfHandler.MiddlewareClient == null)
            {
                Log.WriteWarning("Bundle Tasks", $"Task bundling action '{actionName}' cannot resolve {groupElements.Count} catalog groups: no group resolver is available.");
                return [];
            }

            try
            {
                return await RequestElementRanges.ResolveCatalogGroupsAsync(groupElements, async parameters => resolver != null
                    ? await resolver.ResolveFlowGroupMembersAsync(parameters)
                    : await ResolveFlowGroupsThroughMiddleware(parameters));
            }
            catch (Exception exception)
            {
                Log.WriteWarning("Bundle Tasks", $"Task bundling action '{actionName}' could not resolve {groupElements.Count} catalog groups: {exception.Message}");
                return [];
            }
        }

        private async Task<FlowGroupResolutionResult?> ResolveFlowGroupsThroughMiddleware(FlowGroupResolutionParameters parameters)
        {
            RestResponse<FlowGroupResolutionResult> response = await wfHandler.MiddlewareClient!.ResolveFlowGroupMembers(parameters);
            if (!response.IsSuccessful || response.Data == null)
            {
                throw new InvalidOperationException($"Flow group resolution failed: {(int)response.StatusCode} {response.ErrorMessage}");
            }
            return response.Data;
        }
    }
}
