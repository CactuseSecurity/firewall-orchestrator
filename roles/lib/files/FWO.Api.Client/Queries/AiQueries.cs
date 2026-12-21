using FWO.Logging;

namespace FWO.Api.Client.Queries
{
    /// <summary>
    /// Queries of the AI harness (FWO.Ai.Harness), sent with the JWT of its technical user (role ai-harness), and of
    /// the AI MCP server (FWO.Ai.Mcp), sent with the JWT of the user calling its tools.
    /// </summary>
    public class AiQueries : Queries
    {
        /// <summary>Reads the global config items with the given keys, see FWO.Data.Ai.AiSettings.kKeys.</summary>
        public static readonly string getAiSettings;

        /// <summary>Reads the credential the AI settings reference (view v_ai_provider_credential), including its secret.</summary>
        public static readonly string getAiProviderCredential;

        /// <summary>Reads configured MCP servers for the AI settings page.</summary>
        public static readonly string getExternalMcpServers;

        /// <summary>Reads active MCP servers and their referenced credentials for the harness.</summary>
        public static readonly string getActiveExternalMcpServers;

        /// <summary>Creates an external MCP server.</summary>
        public static readonly string insertExternalMcpServer;

        /// <summary>Updates an external MCP server if the edited revision is still current.</summary>
        public static readonly string updateExternalMcpServer;

        /// <summary>Deletes an external MCP server if the selected revision is still current.</summary>
        public static readonly string deleteExternalMcpServer;

        /// <summary>Reads the texts with the given keys in the given languages (table txt), for the help pages of the MCP server.</summary>
        public static readonly string getHelpTexts;

        /// <summary>Reads the customized texts with the given keys in the given language (table customtxt), for the help
        /// pages of the MCP server.</summary>
        public static readonly string getHelpCustomTexts;

        static AiQueries()
        {
            try
            {
                getAiSettings = GetQueryText("ai/getAiSettings.graphql");
                getAiProviderCredential = GetQueryText("ai/getAiProviderCredential.graphql");
                getExternalMcpServers = GetQueryText("ai/getExternalMcpServers.graphql");
                getActiveExternalMcpServers = GetQueryText("ai/getActiveExternalMcpServers.graphql");
                insertExternalMcpServer = GetQueryText("ai/insertExternalMcpServer.graphql");
                updateExternalMcpServer = GetQueryText("ai/updateExternalMcpServer.graphql");
                deleteExternalMcpServer = GetQueryText("ai/deleteExternalMcpServer.graphql");
                getHelpTexts = GetQueryText("ai/getHelpTexts.graphql");
                getHelpCustomTexts = GetQueryText("ai/getHelpCustomTexts.graphql");
            }
            catch (Exception exception)
            {
                Log.WriteError("Initialize AiQueries", "Api AiQueries could not be loaded.", exception);
#if RELEASE
                Environment.Exit(-1);
#else
                throw;
#endif
            }
        }
    }
}
