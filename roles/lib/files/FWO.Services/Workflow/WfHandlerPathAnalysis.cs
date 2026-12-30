using FWO.Data;
using FWO.Data.Middleware;
using FWO.Data.Workflow;
using FWO.Logging;
using FWO.Services.PathAnalysis;

namespace FWO.Services.Workflow
{
    public partial class WfHandler
    {
        private const string kGroupResolutionLogTitle = "Group Resolution";

        /// <summary>
        /// Resolves the Flow catalog groups, see <see cref="ResolveFlowGroupMembers"/>. Without it the middleware's
        /// registered resolver is used, outside the middleware the middleware client.
        /// </summary>
        internal IFlowGroupResolver? PathAnalysisFlowGroupResolver { get; set; }

        /// <summary>
        /// Runs the routing based path analysis on a request task. Groups and referenced objects are resolved to the
        /// addresses they stand for, see <see cref="PathAnalysisRanges"/>.
        /// </summary>
        /// <param name="reqTask">The access task.</param>
        /// <returns>Each device found once; no devices without api connection. With too many paths, or if the analysis of
        /// a path failed, the result is not complete, see <see cref="RoutingPathAnalysisResult.IsComplete"/>.</returns>
        public async Task<RoutingPathAnalysisResult> GetPathAnalysisResult(WfReqTask reqTask)
        {
            if (apiConnection == null)
            {
                return RoutingPathAnalysisResult.Complete([], 0, userConfig.ReqPathAnalysisMaxPaths);
            }
            return await RoutingBasedPathAnalyzer.GetAllDevices(reqTask, PathAnalysisTicketTasks(reqTask), apiConnection, ResolveFlowGroupMembers,
                userConfig.ReqPathAnalysisMaxPaths);
        }

        /// <summary>
        /// Tells the user that the path analysis of a request task is incomplete, so that its devices are not used.
        /// </summary>
        /// <param name="result">The result of the path analysis.</param>
        /// <returns>Whether the result is complete.</returns>
        private bool ReportIncompletePathAnalysis(RoutingPathAnalysisResult result)
        {
            if (!result.IsComplete)
            {
                DisplayMessageInUi(null, userConfig.GetText("path_analysis"), result.IncompleteMessage(userConfig), true);
            }
            return result.IsComplete;
        }

        /// <summary>
        /// Returns the source and destination ranges of a request task, with groups and referenced objects resolved.
        /// </summary>
        /// <param name="reqTask">The access task.</param>
        public async Task<PathAnalysisRanges> GetPathAnalysisRanges(WfReqTask reqTask)
        {
            return await PathAnalysisRanges.Resolve(reqTask, PathAnalysisTicketTasks(reqTask), ResolveFlowGroupMembers);
        }

        /// <summary>
        /// Returns the tasks of the active ticket if the request task belongs to it, otherwise none.
        /// </summary>
        /// <param name="reqTask">The request task.</param>
        public List<WfReqTask> PathAnalysisTicketTasks(WfReqTask reqTask)
        {
            return reqTask.TicketId == ActTicket.Id || ActTicket.Tasks.Contains(reqTask) ? ActTicket.Tasks : [];
        }

        /// <summary>
        /// Resolves one request of Flow catalog groups: by <see cref="PathAnalysisFlowGroupResolver"/> if set, in the
        /// middleware by its registered resolver, otherwise through the middleware client.
        /// </summary>
        /// <param name="parameters">The groups to resolve.</param>
        /// <returns>The resolved groups; null if no resolver is available or the middleware request failed, which is logged.</returns>
        public async Task<FlowGroupResolutionResult?> ResolveFlowGroupMembers(FlowGroupResolutionParameters parameters)
        {
            IFlowGroupResolver? resolver = PathAnalysisFlowGroupResolver
                ?? (usedInMwServer ? ServiceProvider.Services?.GetService(typeof(IFlowGroupResolver)) as IFlowGroupResolver : null);
            if (resolver != null)
            {
                return await resolver.ResolveFlowGroupMembersAsync(parameters);
            }
            if (MiddlewareClient == null)
            {
                Log.WriteWarning(kGroupResolutionLogTitle, "Flow catalog groups cannot be resolved: no group resolver is available.");
                return null;
            }
            return await MiddlewareFlowGroupResolver.ResolveAsync(MiddlewareClient, parameters, kGroupResolutionLogTitle);
        }
    }
}
