using FWO.Api.Client.Queries;
using FWO.Middleware.Server.Jobs;
using NUnit.Framework;


namespace FWO.Test
{
    [TestFixture]
    internal class ImportChangeNotifyJobTest
    {
        [Test]
        public async Task Execute_WithCanceledTokenStopsWithoutQuerying()
        {
            EmptyListJobApiConnection apiConnection = new();
            ImportChangeNotifyJob job = new(apiConnection, new SimulatedGlobalConfig());
            using CancellationTokenSource cancellationTokenSource = new();
            await cancellationTokenSource.CancelAsync();

            await job.Execute(null!, cancellationTokenSource.Token);

            Assert.That(apiConnection.Queries, Is.Empty);
        }

        [Test]
        public async Task Execute_ReturnsWhenNoNotificationsConfigured()
        {
            EmptyListJobApiConnection apiConnection = new();
            SimulatedGlobalConfig globalConfig = new()
            {
                ImpChangeIncludeObjectChanges = false
            };
            ImportChangeNotifyJob job = new(apiConnection, globalConfig);

            await job.Execute(null!);

            Assert.That(apiConnection.Queries, Has.Count.GreaterThanOrEqualTo(3));
            Assert.That(apiConnection.Queries, Does.Contain(ConfigQueries.getConfigItemsByUser));
            Assert.That(apiConnection.Queries, Does.Contain(NotificationQueries.getNotifications));
            Assert.That(apiConnection.Queries, Does.Not.Contain(ReportQueries.getImportsToNotifyForRuleChanges), "imports are only queried if notifications are configured");
        }

        [Test]
        public async Task Execute_HandlesFailuresWithoutThrowing()
        {
            ThrowingJobApiConnection apiConnection = new();
            ImportChangeNotifyJob job = new(apiConnection, new SimulatedGlobalConfig());

            await job.Execute(null!);

            Assert.That(apiConnection.Queries, Has.Count.GreaterThanOrEqualTo(3));
            Assert.That(apiConnection.Queries, Does.Contain(MonitorQueries.addLogEntry));
            Assert.That(apiConnection.Queries, Does.Contain(MonitorQueries.getOpenAlerts));
        }
    }
}
