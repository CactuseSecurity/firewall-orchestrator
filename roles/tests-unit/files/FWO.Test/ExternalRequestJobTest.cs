using FWO.Api.Client.Queries;
using FWO.Middleware.Server.Jobs;
using NUnit.Framework;
using Quartz;


namespace FWO.Test
{
    [TestFixture]
    internal class ExternalRequestJobTest
    {
        [Test]
        public async Task Execute_WithCanceledTokenStopsWithoutQuerying()
        {
            EmptyListJobApiConnection apiConnection = new();
            ExternalRequestJob job = new(apiConnection, new SimulatedGlobalConfig());
            using CancellationTokenSource cancellationTokenSource = new();
            await cancellationTokenSource.CancelAsync();

            await job.Execute(null!, cancellationTokenSource.Token);

            Assert.That(apiConnection.Queries, Is.Empty);
        }

        [Test]
        public async Task Execute_ReturnsWhenNoOpenRequestsExist()
        {
            ExternalRequestNoOpApiConnection apiConnection = new();
            ExternalRequestJob job = new(apiConnection, new SimulatedGlobalConfig());

            await job.Execute(null!);

            Assert.That(apiConnection.Queries, Has.Count.EqualTo(3));
            Assert.That(apiConnection.Queries[0], Is.EqualTo(ConfigQueries.getConfigItemsByUser));
            Assert.That(apiConnection.Queries[1], Is.EqualTo(ConfigQueries.getCustomTextsPerLanguage));
            Assert.That(apiConnection.Queries[2], Is.EqualTo(ExtRequestQueries.getAndLockOpenRequests));
        }

        [Test]
        public async Task Execute_ThrowsJobExecutionExceptionWhenRequestHandlingFails()
        {
            ThrowingJobApiConnection apiConnection = new();
            ExternalRequestJob job = new(apiConnection, new SimulatedGlobalConfig());

            JobExecutionException? exception = await Assert.ThrowsAsync<JobExecutionException>(async () => await job.Execute(null!));
            Assert.That(exception, Is.Not.Null);
            Assert.That(apiConnection.Queries, Has.Count.GreaterThanOrEqualTo(1));
        }
    }
}
