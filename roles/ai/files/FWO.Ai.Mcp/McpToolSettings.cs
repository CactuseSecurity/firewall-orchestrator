using FWO.Api.Client;
using FWO.Config.File;

namespace FWO.Ai.Mcp;

/// <summary>
/// Settings of the MCP tools: how they connect to the FWO API with the JWT of the calling user, and the address of the
/// middleware server, which some help pages name.
/// </summary>
/// <param name="ConnectToApi">Creates a connection to the FWO API sending the given JWT</param>
/// <param name="MiddlewareServerUri">Address of the middleware server</param>
internal sealed record McpToolSettings(Func<string, ApiConnection> ConnectToApi, string MiddlewareServerUri)
{
    /// <summary>
    /// Returns the settings of the FWO config file: the API and the middleware server it names.
    /// </summary>
    internal static McpToolSettings FromConfigFile()
    {
        return new McpToolSettings(accessToken => new GraphQlApiConnection(ConfigFile.ApiServerUri, accessToken), ConfigFile.MiddlewareServerUri);
    }
}
