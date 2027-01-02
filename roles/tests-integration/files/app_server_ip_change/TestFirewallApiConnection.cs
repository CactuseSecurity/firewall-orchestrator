using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Config.Api.Data;
using FWO.Data;

namespace FWO.Test.AppServerIpChange
{
    /// <summary>
    /// Connection for the variance analysis that makes the test independent of the installation it runs on: only the test
    /// firewall is analysed, and only with the default device specific settings. Otherwise the test firewall would inherit
    /// the settings stored for all managements or for its device type, which may leave it (ignoreInWorkflows) or its app
    /// roles (provisioningExcludedObjectTypes) out of the analysis. The answers are only changed in memory, the stored
    /// managements and settings stay as they are; every other call is passed on unchanged.
    /// </summary>
    internal sealed class TestFirewallApiConnection(string apiServerUri, string jwt, int testManagementId)
        : GraphQlApiConnection(apiServerUri, jwt)
    {
        /// <summary>
        /// Sends the query and removes the other managements and the stored device specific settings from its answer.
        /// </summary>
        public override async Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null,
            string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
        {
            QueryResponseType response = await base.SendQueryAsync<QueryResponseType>(query, variables, operationName, chunkingOptions);
            if (query == DeviceQueries.getManagementNames && response is List<Management> managements)
            {
                managements.RemoveAll(management => management.Id != testManagementId);
            }
            else if (query == DeviceSpecificSettingsQueries.getNodesByNaturalKeys && response is List<DeviceSpecificConfigNodeData> settingsNodes)
            {
                // a level without a stored node contributes no values, so the defaults apply
                settingsNodes.Clear();
            }
            return response;
        }
    }
}
