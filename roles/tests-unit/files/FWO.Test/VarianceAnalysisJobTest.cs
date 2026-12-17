using FWO.Api.Client.Queries;
using FWO.Data.Modelling;
using FWO.Middleware.Server.Jobs;
using FWO.Services.Modelling;
using NUnit.Framework;


namespace FWO.Test
{
    [TestFixture]
    internal class VarianceAnalysisJobTest
    {
        [Test]
        public async Task Execute_WithCanceledTokenStopsWithoutQuerying()
        {
            EmptyListJobApiConnection apiConnection = new();
            VarianceAnalysisJob job = new(apiConnection, new SimulatedGlobalConfig());
            using CancellationTokenSource cancellationTokenSource = new();
            await cancellationTokenSource.CancelAsync();

            await job.Execute(null!, cancellationTokenSource.Token);

            Assert.That(apiConnection.Queries, Is.Empty);
        }

        [Test]
        public async Task Execute_ReturnsWhenNoOwnersAreAvailable()
        {
            EmptyListJobApiConnection apiConnection = new();
            VarianceAnalysisJob job = new(apiConnection, new SimulatedGlobalConfig());

            await job.Execute(null!);

            Assert.That(apiConnection.Queries, Does.Contain(OwnerQueries.getOwners));
        }

        [Test]
        public async Task Execute_SyncsStateAndUsesTheSharedConnectionSelection()
        {
            ModellingConnection withDeletedAppServer = SimulatedVarianceConnections.WithDeletedAppServer();
            withDeletedAppServer.AddProperty(ConState.VarianceChecked.ToString());
            withDeletedAppServer.AddProperty(ConState.VarianceFound.ToString());
            SimulatedVarianceApiConnection apiConnection = new()
            {
                Owners = [SimulatedVarianceConnections.Owner],
                DummyAppRoleId = SimulatedVarianceConnections.kDummyAppRoleId,
                OwnerConnections = [withDeletedAppServer, SimulatedVarianceConnections.WithEmptyDummyAppRole()]
            };
            VarianceAnalysisJob job = new(apiConnection, new SimulatedGlobalConfig());

            await job.Execute(null!);

            IEnumerable<string> excludedFlags = WrittenFlags(apiConnection, SimulatedVarianceConnections.kDeletedAppServerConnId);
            IEnumerable<string> analysedFlags = WrittenFlags(apiConnection, SimulatedVarianceConnections.kDummyAppRoleConnId);
            Assert.Multiple(() =>
            {
                Assert.That(excludedFlags, Does.Contain(ConState.DeletedObjects.ToString()), "the job syncs the modelling state before selecting");
                Assert.That(excludedFlags, Does.Not.Contain(ConState.VarianceChecked.ToString()), "an excluded connection is not analysed");
                Assert.That(excludedFlags, Does.Not.Contain(ConState.VarianceFound.ToString()), "stale variance flags are removed");

                Assert.That(analysedFlags, Does.Contain(ConState.VarianceChecked.ToString()), "the dummy app role does not exclude the connection");
                Assert.That(analysedFlags, Does.Contain(ConState.NotImplemented.ToString()));
                Assert.That(analysedFlags, Does.Not.Contain(ConState.EmptyAppRoles.ToString()));
            });
        }

        [Test]
        public async Task Execute_LogsAnalysisFailureWithoutCrashing()
        {
            SimulatedVarianceApiConnection apiConnection = new()
            {
                Owners = [SimulatedVarianceConnections.Owner],
                DummyAppRoleId = SimulatedVarianceConnections.kDummyAppRoleId,
                OwnerConnections = [SimulatedVarianceConnections.WithEmptyDummyAppRole()]
            };
            VarianceAnalysisJob job = new FailingAnalysisJob(apiConnection);

            await job.Execute(null!);

            Assert.That(apiConnection.Queries, Does.Contain(OwnerQueries.getOwners));
        }

        private sealed class FailingAnalysisJob(SimulatedVarianceApiConnection apiConnection)
            : VarianceAnalysisJob(apiConnection, new SimulatedGlobalConfig())
        {
            protected override Task<bool> AnalyseConnections(ModellingVarianceAnalysis analysis,
                List<ModellingConnection> connections, long dummyAppRoleId, CancellationToken cancellationToken) =>
                Task.FromResult(false);
        }

        [Test]
        public async Task Execute_ReportsUnexpectedQueryFailure()
        {
            ThrowingJobApiConnection apiConnection = new();
            VarianceAnalysisJob job = new(apiConnection, new SimulatedGlobalConfig());

            await job.Execute(null!);

            Assert.That(apiConnection.Queries, Does.Contain(MonitorQueries.addLogEntry));
            Assert.That(apiConnection.Queries, Does.Contain(MonitorQueries.getOpenAlerts));
        }

        private static IEnumerable<string> WrittenFlags(SimulatedVarianceApiConnection apiConnection, int connectionId)
        {
            Assert.That(apiConnection.WrittenConnectionProperties, Does.ContainKey(connectionId), $"the job writes the state of connection {connectionId}");
            Dictionary<string, string>? flags = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(apiConnection.WrittenConnectionProperties[connectionId]);
            return flags?.Keys ?? Enumerable.Empty<string>();
        }
    }
}
