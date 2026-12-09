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
