using FWO.Api.Client.Queries;
using FWO.Middleware.Server.Jobs;
using NUnit.Framework;


namespace FWO.Test
{
    [TestFixture]
    internal class ImportIpDataJobTest
    {
        [Test]
        public async Task Execute_WithCanceledTokenStopsWithoutQuerying()
        {
            EmptyListJobApiConnection apiConnection = new();
            ImportIpDataJob job = new(apiConnection, new SimulatedGlobalConfig());
            using CancellationTokenSource cancellationTokenSource = new();
            await cancellationTokenSource.CancelAsync();

            await job.Execute(null!, cancellationTokenSource.Token);

            Assert.That(apiConnection.Queries, Is.Empty);
        }

        [Test]
        public async Task Execute_ReturnsWhenNoImportPathsAreConfigured()
        {
            EmptyListJobApiConnection apiConnection = new();
            ImportIpDataJob job = new(apiConnection, new SimulatedGlobalConfig
            {
                ImportSubnetDataPath = "[]"
            });

            await job.Execute(null!);

            Assert.That(apiConnection.Queries, Has.Count.EqualTo(1));
            Assert.That(apiConnection.Queries[0], Is.EqualTo(MonitorQueries.addDataImportLogEntry));
        }

        [Test]
        public async Task Execute_WithMalformedImportPathDoesNotThrow()
        {
            ThrowingJobApiConnection apiConnection = new();
            ImportIpDataJob job = new(apiConnection, new SimulatedGlobalConfig
            {
                ImportSubnetDataPath = "{"
            });

            await job.Execute(null!);

            Assert.That(apiConnection.Queries, Has.Count.GreaterThanOrEqualTo(1));
            Assert.That(apiConnection.Queries, Does.Contain(MonitorQueries.addLogEntry));
            Assert.That(apiConnection.Queries, Does.Contain(MonitorQueries.getOpenAlerts));
        }
    }
}
