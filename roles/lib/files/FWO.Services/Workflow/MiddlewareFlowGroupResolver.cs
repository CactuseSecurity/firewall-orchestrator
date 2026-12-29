using FWO.Data.Middleware;
using FWO.Logging;
using FWO.Middleware.Client;
using RestSharp;

namespace FWO.Services.Workflow
{
    /// <summary>
    /// Resolves Flow catalog groups outside the middleware, through its group resolution endpoint.
    /// </summary>
    public static class MiddlewareFlowGroupResolver
    {
        /// <summary>
        /// Resolves one request of Flow groups through the middleware.
        /// </summary>
        /// <param name="middlewareClient">Client of the middleware.</param>
        /// <param name="parameters">The groups to resolve.</param>
        /// <param name="logTitle">Title under which a failed request is logged.</param>
        /// <returns>The resolved groups; null if the request failed, which is logged.</returns>
        public static async Task<FlowGroupResolutionResult?> ResolveAsync(MiddlewareClient middlewareClient,
            FlowGroupResolutionParameters parameters, string logTitle)
        {
            RestResponse<FlowGroupResolutionResult> response = await middlewareClient.ResolveFlowGroupMembers(parameters);
            if (response.IsSuccessful && response.Data != null)
            {
                return response.Data;
            }
            int groupCount = parameters.NetworkGroupIds.Count + parameters.NetworkGroupNames.Count
                + parameters.ServiceGroupIds.Count + parameters.ServiceGroupNames.Count;
            Log.WriteWarning(logTitle, $"The members of {groupCount} catalog groups could not be resolved. " +
                $"Status: {(int)response.StatusCode} {response.StatusDescription}. {response.ErrorMessage}");
            return null;
        }
    }
}
