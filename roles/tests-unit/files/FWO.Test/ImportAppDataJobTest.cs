using FWO.Api.Client.Queries;
using FWO.Middleware.Server.Jobs;
using NUnit.Framework;


namespace FWO.Test
{
    [TestFixture]
    internal class ImportAppDataJobTest
    {
        [Test]
        public async Task Execute_WithCanceledTokenStopsWithoutQuerying()
        {
            EmptyListJobApiConnection apiConnection = new();
            ImportAppDataJob job = new(apiConnection, new SimulatedGlobalConfig());
            using CancellationTokenSource cancellationTokenSource = new();
            await cancellationTokenSource.CancelAsync();

            await job.Execute(null!, cancellationTokenSource.Token);

            Assert.That(apiConnection.Queries, Is.Empty);
        }

        [Test]
        public async Task Execute_WithEmptyPathInitializesAndReturns()
        {
            AppDataImportNoOpApiConnection apiConnection = new();
            SimulatedGlobalConfig globalConfig = new()
            {
                ImportAppDataPath = "[]",
                ModNamingConvention = "{}",
                DnsLookup = false
            };
            ImportAppDataJob job = new(apiConnection, globalConfig);

            await job.Execute(null!);

            Assert.That(apiConnection.Queries, Has.Count.GreaterThanOrEqualTo(4));
            Assert.That(apiConnection.Queries, Does.Contain(AuthQueries.getLdapConnections));
            Assert.That(apiConnection.Queries, Does.Contain(OwnerQueries.getOwnerResponsibleTypes));
            Assert.That(apiConnection.Queries, Does.Contain(OwnerQueries.getOwnerLifeCycleStates));
            Assert.That(apiConnection.Queries, Does.Contain(NotificationQueries.getNotifications));
        }

        [Test]
        public async Task Execute_WithMalformedImportPathDoesNotThrow()
        {
            ThrowingJobApiConnection apiConnection = new();
            SimulatedGlobalConfig globalConfig = new()
            {
                ImportAppDataPath = "{",
                ModNamingConvention = "{}",
                DnsLookup = false
            };
            ImportAppDataJob job = new(apiConnection, globalConfig);

            await job.Execute(null!);

            Assert.That(apiConnection.Queries, Has.Count.GreaterThanOrEqualTo(1));
            Assert.That(apiConnection.Queries, Does.Contain(MonitorQueries.addLogEntry));
        }

        [Test]
        public async Task Execute_FailedImportRaisesAlertAndStillAdjustsNames()
        {
            AppDataImportNoOpApiConnection apiConnection = new();
            SimulatedGlobalConfig globalConfig = new() { DnsLookup = true, ModNamingConvention = "{}" };
            ScriptedImportAppDataJob job = new(apiConnection, globalConfig, ["missing.json"]);

            await job.Execute(null!);

            Assert.That(apiConnection.Queries, Does.Contain(MonitorQueries.addLogEntry));
            Assert.That(apiConnection.Queries, Does.Contain(ModellingQueries.getAllAppServers));
        }

        [Test]
        public async Task Execute_NameAdjustmentFailureRaisesAlert()
        {
            FailingAdjustmentApiConnection apiConnection = new();
            SimulatedGlobalConfig globalConfig = new() { DnsLookup = true, ModNamingConvention = "{}" };
            ScriptedImportAppDataJob job = new(apiConnection, globalConfig, []);

            await job.Execute(null!);

            Assert.That(apiConnection.Queries, Does.Contain(ModellingQueries.getAllAppServers));
            Assert.That(apiConnection.Queries, Does.Contain(MonitorQueries.addLogEntry));
        }

        [Test]
        public async Task Execute_CancellationDuringNameAdjustmentStopsWithoutAlert()
        {
            using CancellationTokenSource cancellationTokenSource = new();
            FailingAdjustmentApiConnection apiConnection = new(cancellationTokenSource);
            SimulatedGlobalConfig globalConfig = new() { DnsLookup = true, ModNamingConvention = "{}" };
            ScriptedImportAppDataJob job = new(apiConnection, globalConfig, []);

            await job.Execute(null!, cancellationTokenSource.Token);

            Assert.That(apiConnection.Queries, Does.Contain(ModellingQueries.getAllAppServers));
            Assert.That(apiConnection.Queries, Does.Not.Contain(MonitorQueries.addLogEntry));
        }

        private sealed class ScriptedImportAppDataJob(FWO.Api.Client.ApiConnection apiConnection,
            SimulatedGlobalConfig config, List<string> failures) : ImportAppDataJob(apiConnection, config)
        {
            protected override Task<List<string>> RunConfiguredImport(CancellationToken cancellationToken) =>
                Task.FromResult(failures);
        }

        private sealed class FailingAdjustmentApiConnection(CancellationTokenSource? cancellationTokenSource = null)
            : JobTestApiConnectionBase
        {
            protected override Task<QueryResponseType> HandleQueryAsync<QueryResponseType>(string query, object? variables,
                string? operationName, FWO.Api.Client.QueryChunkingOptions? chunkingOptions)
            {
                if (query == ModellingQueries.getAllAppServers)
                {
                    cancellationTokenSource?.Cancel();
                    throw cancellationTokenSource == null
                        ? new InvalidOperationException("name adjustment failed")
                        : new OperationCanceledException(cancellationTokenSource.Token);
                }
                return ReturnEmptyOrDefault<QueryResponseType>();
            }
        }
    }
}
