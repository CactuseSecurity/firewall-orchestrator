using FWO.Api.Client.Queries;
using FWO.Middleware.Server.Jobs;
using NUnit.Framework;


namespace FWO.Test
{
    [TestFixture]
    internal class ComplianceJobTest
    {
        [Test]
        public async Task Execute_WithCanceledTokenStopsWithoutQuerying()
        {
            EmptyListJobApiConnection apiConnection = new();
            ComplianceJob job = new(apiConnection, new SimulatedGlobalConfig());
            using CancellationTokenSource cancellationTokenSource = new();
            await cancellationTokenSource.CancelAsync();

            await job.Execute(null!, cancellationTokenSource.Token);

            Assert.That(apiConnection.Queries, Is.Empty);
        }

        [Test]
        public async Task Execute_HandlesFailuresWithoutThrowing()
        {
            ThrowingJobApiConnection apiConnection = new();
            ComplianceJob job = new(apiConnection, new SimulatedGlobalConfig());

            await job.Execute(null!);

            Assert.That(apiConnection.Queries, Has.Count.EqualTo(3));
            Assert.That(apiConnection.Queries[0], Is.EqualTo(ConfigQueries.getConfigItemsByUser));
            Assert.That(apiConnection.Queries[1], Is.EqualTo(MonitorQueries.addLogEntry));
            Assert.That(apiConnection.Queries[2], Is.EqualTo(MonitorQueries.getOpenAlerts));
        }

        [Test]
        public async Task Execute_WithNoViolationsCompletesCheckAndPersistence()
        {
            EmptyListJobApiConnection apiConnection = new();
            ComplianceJob job = new(apiConnection, new SimulatedGlobalConfig());

            await job.Execute(null!);

            Assert.That(apiConnection.Queries, Does.Contain(ConfigQueries.getConfigItemsByUser));
            Assert.That(apiConnection.Queries, Does.Not.Contain(MonitorQueries.addLogEntry));
        }
    }
}
