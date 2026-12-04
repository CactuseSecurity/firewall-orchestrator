using FWO.Data.Middleware;
using FWO.Data.Workflow;
using FWO.Logging;
using NetTools;
using RestSharp;

namespace FWO.Services.Workflow
{
    public partial class ActionHandler
    {
        /// <summary>
        /// Resolves the Flow catalog groups the elements of request tasks refer to without an address of their own, e.g.
        /// app roles and network areas that already exist on the firewall. Without it the middleware's registered resolver
        /// is used, outside the middleware the middleware client.
        /// </summary>
        public IFlowGroupResolver? FlowGroupResolver { get; set; }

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
