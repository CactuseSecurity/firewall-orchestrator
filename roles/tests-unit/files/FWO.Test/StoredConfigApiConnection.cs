using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Config.Api.Data;

namespace FWO.Test
{
    /// <summary>
    /// Connection that only answers the config query, with the global rows the database holds for
    /// <see cref="StoredSettings"/>, for code that reads the settings as they are stored now.
    /// </summary>
    internal sealed class StoredConfigApiConnection(ConfigData storedSettings) : SimulatedApiConnection
    {
        /// <summary>Settings the database holds now; a test may change them between two calls.</summary>
        public ConfigData StoredSettings { get; set; } = storedSettings;

        public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null,
            string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
        {
            if (query == ConfigQueries.getConfigItemsByUser)
            {
                return Task.FromResult((QueryResponseType)(object)StoredConfigRows.Of(StoredSettings));
            }
            throw new NotSupportedException($"Unexpected query: {query}");
        }
    }
}
