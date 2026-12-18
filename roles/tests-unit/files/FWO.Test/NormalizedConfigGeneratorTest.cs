using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Data;
using FWO.Report;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class NormalizedConfigGeneratorTest
    {
        private sealed class ManagementApiConnection : SimulatedApiConnection
        {
            public object? ManagementVariables { get; private set; }

            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                if (query == ReportQueries.getManagementForLatestNormalizedConfig)
                {
                    ManagementVariables = variables;
                    return Task.FromResult((QueryResponseType)(object)new List<Management>());
                }
                throw new NotImplementedException(query);
            }
        }

        [Test]
        public void OnlyTheRequestedManagementIsQueried()
        {
            ManagementApiConnection apiConnection = new();

            Assert.ThrowsAsync<ArgumentException>(() => NormalizedConfigGenerator.Generate(5, null, apiConnection));

            Dictionary<string, object> variables = (Dictionary<string, object>)apiConnection.ManagementVariables!;
            Assert.That(variables["mgm_ids"], Is.EqualTo((List<int>)[5]));
        }
    }
}
