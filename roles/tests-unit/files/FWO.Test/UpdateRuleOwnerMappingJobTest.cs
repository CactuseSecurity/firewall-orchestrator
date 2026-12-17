using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Middleware.Server.Jobs;
using NUnit.Framework;


namespace FWO.Test
{
    [TestFixture]
    internal class UpdateRuleOwnerMappingJobTest
    {
        [Test]
        public async Task Execute_WithCanceledTokenStopsWithoutQuerying()
        {
            EmptyListJobApiConnection apiConnection = new();
            UpdateRuleOwnerMappingJob job = new(apiConnection, new SimulatedGlobalConfig
            {
                OwnerSoruceMappingID = (int)OwnerMappingSourceStm.NameField
            });
            using CancellationTokenSource cancellationTokenSource = new();
            await cancellationTokenSource.CancelAsync();

            await job.Execute(null!, cancellationTokenSource.Token);

            Assert.That(apiConnection.Queries, Is.Empty);
        }

        [Test]
        public async Task Execute_ReturnsWhenNoOwnerMappingSourceIsConfigured()
        {
            EmptyListJobApiConnection apiConnection = new();
            UpdateRuleOwnerMappingJob job = new(apiConnection, new SimulatedGlobalConfig());

            await job.Execute(null!);

            Assert.That(apiConnection.Queries, Is.Empty);
        }

        [Test]
        public async Task Execute_HandlesFailuresWithoutThrowing()
        {
            ThrowingJobApiConnection apiConnection = new();
            UpdateRuleOwnerMappingJob job = new(apiConnection, new SimulatedGlobalConfig
            {
                OwnerSoruceMappingID = (int)OwnerMappingSourceStm.NameField
            });

            await job.Execute(null!);

            Assert.That(apiConnection.Queries, Has.Count.EqualTo(3));
            Assert.That(apiConnection.Queries[0], Is.EqualTo(ImportQueries.getPendingRuleOwnerImports));
            Assert.That(apiConnection.Queries[1], Is.EqualTo(MonitorQueries.addLogEntry));
            Assert.That(apiConnection.Queries[2], Is.EqualTo(MonitorQueries.getOpenAlerts));
        }
    }
}
