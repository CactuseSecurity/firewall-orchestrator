using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Config.Api;
using FWO.Config.Api.Data;
using GraphQL.Client.Http;
using NUnit.Framework;
using System.Net;
using System.Reflection;

namespace FWO.Test
{
    [TestFixture]
    [NonParallelizable]
    internal class GlobalConfigTest
    {
        private object? originalConfigFileData;

        [SetUp]
        public void SetUp()
        {
            originalConfigFileData = GetConfigFileDataProperty().GetValue(null);
        }

        [TearDown]
        public void TearDown()
        {
            GetConfigFileDataProperty().SetValue(null, originalConfigFileData);
        }

        [Test]
        public async Task ConstructAsync_WhenLanguageQueryFailsAndExitIsDisabled_Rethrows()
        {
            SetApiServerUri("http://unit-test");
            using FailingConfigApiConnection apiConnection = new();

            await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await GlobalConfig.ConstructAsync(apiConnection, exitOnFailure: false));
            Assert.That(apiConnection.Queries, Does.Contain(ConfigQueries.getLanguages));
        }

        [Test]
        public async Task ConstructAsync_WhenLanguageDictionaryQueryFailsAndExitIsDisabled_Rethrows()
        {
            SetApiServerUri("http://unit-test");
            using FailingConfigApiConnection apiConnection = new() { ReturnLanguage = true };

            await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await GlobalConfig.ConstructAsync(apiConnection, exitOnFailure: false));
            Assert.That(apiConnection.Queries, Is.EqualTo(new[] { ConfigQueries.getLanguages, ConfigQueries.getTextsPerLanguage }));
        }

        [Test]
        public async Task ConstructAsync_WithJwt_RethrowsWhenLanguageQueryFails()
        {
            using AuthorizationCaptureServer server = AuthorizationCaptureServer.ForBody(_ =>
                (HttpStatusCode.InternalServerError, "{}"));
            SetApiServerUri(server.BaseUrl);

            await Assert.ThrowsAsync<GraphQLHttpRequestException>(async () =>
                await GlobalConfig.ConstructAsync("test-jwt", exitOnFailure: false));
        }

        private static PropertyInfo GetConfigFileDataProperty()
        {
            return typeof(FWO.Config.File.ConfigFile).GetProperty("Data", BindingFlags.Static | BindingFlags.NonPublic)
                ?? throw new MissingMemberException(typeof(FWO.Config.File.ConfigFile).FullName, "Data");
        }

        private static void SetApiServerUri(string apiServerUri)
        {
            Type configFileType = typeof(FWO.Config.File.ConfigFile);
            Type configFileDataType = configFileType.GetNestedType("ConfigFileData", BindingFlags.NonPublic)
                ?? throw new MissingMemberException(configFileType.FullName, "ConfigFileData");
            object configData = Activator.CreateInstance(configFileDataType)
                ?? throw new InvalidOperationException("Could not create config file data.");
            configFileDataType.GetProperty("ApiServerUriSetting", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
                .SetValue(configData, apiServerUri);
            configFileDataType.GetProperty("ProductVersionSetting", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
                .SetValue(configData, "test-version");
            GetConfigFileDataProperty().SetValue(null, configData);
        }

        private sealed class FailingConfigApiConnection : SimulatedApiConnection
        {
            public bool ReturnLanguage { get; init; }
            public List<string> Queries { get; } = [];

            public override Task<T> SendQueryAsync<T>(string query, object? variables = null, string? operationName = null,
                QueryChunkingOptions? chunkingOptions = null)
            {
                Queries.Add(query);
                if (query == ConfigQueries.getLanguages && ReturnLanguage)
                {
                    return Task.FromResult((T)(object)new[] { new Language { Name = "English" } });
                }

                throw new InvalidOperationException("Simulated config query failure.");
            }
        }
    }
}
