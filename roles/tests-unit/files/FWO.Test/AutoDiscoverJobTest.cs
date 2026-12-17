using FWO.Api.Client.Queries;
using FWO.Config.Api;
using FWO.Data;
using FWO.DeviceAutoDiscovery;
using FWO.Middleware.Server.Jobs;
using MailKit.Security;
using NUnit.Framework;


namespace FWO.Test
{
    [TestFixture]
    internal class AutoDiscoverJobTest
    {
        [Test]
        public async Task Execute_WithCanceledTokenStopsWithoutQuerying()
        {
            EmptyListJobApiConnection apiConnection = new();
            AutoDiscoverJob job = new(apiConnection, new SimulatedGlobalConfig());
            using CancellationTokenSource cancellationTokenSource = new();
            await cancellationTokenSource.CancelAsync();

            await job.Execute(null!, cancellationTokenSource.Token);

            Assert.That(apiConnection.Queries, Is.Empty);
        }

        [Test]
        public async Task Execute_ReturnsWhenNoManagementsAreAvailable()
        {
            EmptyListJobApiConnection apiConnection = new();
            AutoDiscoverJob job = new(apiConnection, new SimulatedGlobalConfig());

            await job.Execute(null!);

            Assert.That(apiConnection.Queries, Has.Count.EqualTo(1));
            Assert.That(apiConnection.Queries[0], Is.EqualTo(DeviceQueries.getManagementsDetails));
        }

        [Test]
        public async Task Execute_LogsErrorWhenManagementQueryFails()
        {
            ThrowingJobApiConnection apiConnection = new();
            AutoDiscoverJob job = new(apiConnection, new SimulatedGlobalConfig());

            await job.Execute(null!);

            Assert.That(apiConnection.Queries, Has.Count.EqualTo(3));
            Assert.That(apiConnection.Queries[0], Is.EqualTo(DeviceQueries.getManagementsDetails));
            Assert.That(apiConnection.Queries[1], Is.EqualTo(MonitorQueries.addLogEntry));
            Assert.That(apiConnection.Queries[2], Is.EqualTo(MonitorQueries.getOpenAlerts));
        }

        [Test]
        public async Task Execute_LogsWhenDiscoveryFindsNoChanges()
        {
            ScriptedDiscoveryApiConnection apiConnection = new();
            ScriptedAutoDiscoverJob job = new(apiConnection, []);

            await job.Execute(null!);

            Assert.That(apiConnection.Queries, Does.Contain(MonitorQueries.addLogEntry));
            Assert.That(apiConnection.Queries, Does.Not.Contain(MonitorQueries.addAlert));
        }

        [Test]
        public async Task Execute_CanceledWhileCalculatingDeltas_RaisesNoAlertsForDetectedChanges()
        {
            ScriptedDiscoveryApiConnection apiConnection = new();
            List<Management> changes =
            [
                new()
                {
                    Name = "domain-a", ConfigPath = "domain-a", DeviceType = new DeviceType { Id = 9 },
                    Devices = [new Device { DeviceType = new DeviceType(), Management = new Management() }]
                }
            ];
            using CancellationTokenSource cancellationTokenSource = new();
            ScriptedAutoDiscoverJob job = new(apiConnection, changes, cancellationTokenSource: cancellationTokenSource);

            await job.Execute(null!, cancellationTokenSource.Token);

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.Queries, Does.Not.Contain(MonitorQueries.addAlert));
                Assert.That(apiConnection.Queries, Does.Not.Contain(MonitorQueries.addLogEntry));
            });
        }

        [Test]
        public async Task Execute_AlertsForNewManagementAndGateway()
        {
            ScriptedDiscoveryApiConnection apiConnection = new();
            List<Management> changes =
            [
                new()
                {
                    Name = "domain-a", ConfigPath = "domain-a", DeviceType = new DeviceType { Id = 9 },
                    Devices = [new Device { DeviceType = new DeviceType(), Management = new Management() }]
                }
            ];
            ScriptedAutoDiscoverJob job = new(apiConnection, changes);

            await job.Execute(null!);

            Assert.That(apiConnection.Queries.Count(query => query == MonitorQueries.addAlert), Is.EqualTo(2));
            Assert.That(apiConnection.Queries, Does.Contain(MonitorQueries.addLogEntry));
        }

        [Test]
        public async Task Execute_AlertsWhenOneManagementDiscoveryFails()
        {
            ScriptedDiscoveryApiConnection apiConnection = new();
            ScriptedAutoDiscoverJob job = new(apiConnection, [], new InvalidOperationException("discovery failed"));

            await job.Execute(null!);

            Assert.That(apiConnection.Queries, Does.Contain(MonitorQueries.addAlert));
            Assert.That(apiConnection.Queries, Does.Contain(MonitorQueries.addLogEntry));
            Assert.That(apiConnection.AlertDescriptions, Does.Contain(ActionCode.DiscoveryQueryFailed.ToString()));
        }

        [Test]
        public async Task Execute_AuthenticationFailureKeepsLoginFailureAction()
        {
            ScriptedDiscoveryApiConnection apiConnection = new();
            ScriptedAutoDiscoverJob job = new(apiConnection, [], new AuthenticationException("login rejected"));

            await job.Execute(null!);

            Assert.That(apiConnection.AlertDescriptions, Does.Contain(ActionCode.WaitForTempLoginFailureToPass.ToString()));
        }

        [Test]
        public async Task Execute_AlertWriteFailureDoesNotSkipFollowingManagement()
        {
            ScriptedDiscoveryApiConnection apiConnection = new() { ManagementCount = 2 };
            FailingAlertAutoDiscoverJob job = new(apiConnection);

            await job.Execute(null!);

            Assert.Multiple(() =>
            {
                Assert.That(job.DiscoveredManagementIds, Is.EqualTo(new List<int> { 1, 2 }));
                Assert.That(apiConnection.Queries, Does.Contain(MonitorQueries.addLogEntry));
            });
        }

        [Test]
        public async Task Execute_ActionAlertFailureIsReportedAsProcessingFailure()
        {
            ScriptedDiscoveryApiConnection apiConnection = new();
            ProcessingFailureAutoDiscoverJob job = new(apiConnection);

            await job.Execute(null!);

            Assert.That(job.FailureActionType, Is.EqualTo(nameof(ActionCode.DiscoveryProcessingFailed)));
        }

        [Test]
        public async Task Execute_FailedActionInsertThroughAlertHelperReportsFailureAndContinues()
        {
            ScriptedDiscoveryApiConnection apiConnection = new() { ManagementCount = 2, FailFirstManagementActionInsert = true };
            FailedInsertAutoDiscoverJob job = new(apiConnection);

            await job.Execute(null!);

            Assert.Multiple(() =>
            {
                Assert.That(job.DiscoveredManagementIds, Is.EqualTo(new List<int> { 1, 2 }));
                Assert.That(apiConnection.AlertDescriptions, Does.Contain(nameof(ActionCode.DiscoveryProcessingFailed)));
                Assert.That(apiConnection.Queries.Count(query => query == MonitorQueries.addAlert), Is.EqualTo(2));
            });
        }

        [Test]
        public async Task Execute_DeltaFailureIsReportedAsProcessingFailure()
        {
            ScriptedDiscoveryApiConnection apiConnection = new();
            ScriptedAutoDiscoverJob job = new(apiConnection, [],
                new DiscoveryProcessingException("Could not calculate autodiscovery changes.", new InvalidOperationException("lookup failed")));

            await job.Execute(null!);

            Assert.That(apiConnection.AlertDescriptions, Does.Contain(nameof(ActionCode.DiscoveryProcessingFailed)));
        }

        [Test]
        public async Task Execute_CancellationDuringFailureAlertStopsBeforeNextManagement()
        {
            ScriptedDiscoveryApiConnection apiConnection = new() { ManagementCount = 2 };
            using CancellationTokenSource cancellation = new();
            FailureReportingAutoDiscoverJob job = new(apiConnection, new SimulatedGlobalConfig(), cancellation);

            await job.Execute(null!, cancellation.Token);

            Assert.That(job.DiscoveredManagementIds, Is.EqualTo(new List<int> { 1 }));
            Assert.That(apiConnection.Queries, Does.Not.Contain(MonitorQueries.addLogEntry));
        }

        [Test]
        public async Task Execute_LogPreparationFailureDoesNotSkipNextManagement()
        {
            ScriptedDiscoveryApiConnection apiConnection = new() { ManagementCount = 2 };
            FailureTextGlobalConfig config = new();
            FailureReportingAutoDiscoverJob job = new(apiConnection, config);

            await job.Execute(null!);

            Assert.That(job.DiscoveredManagementIds, Is.EqualTo(new List<int> { 1, 2 }));
            Assert.That(config.FailureCount, Is.EqualTo(1));
        }

        [Test]
        public async Task Execute_CancellationDuringFailureLogStopsBeforeNextManagement()
        {
            ScriptedDiscoveryApiConnection apiConnection = new() { ManagementCount = 2 };
            using CancellationTokenSource cancellation = new();
            FailureTextGlobalConfig config = new(cancellation);
            FailureReportingAutoDiscoverJob job = new(apiConnection, config);

            await job.Execute(null!, cancellation.Token);

            Assert.That(job.DiscoveredManagementIds, Is.EqualTo(new List<int> { 1 }));
        }

        [Test]
        public async Task SetAlert_UnknownActionReturnsStoredAlertIdWithoutPromptLog()
        {
            ScriptedDiscoveryApiConnection apiConnection = new();
            FailureReportingAutoDiscoverJob job = new(apiConnection, new SimulatedGlobalConfig());

            long? alertId = await job.SaveAction(new ActionItem
            {
                ActionType = "UnknownAction",
                ManagementId = 1,
                Supermanager = "mds-1"
            });

            Assert.That(alertId, Is.EqualTo(42));
            Assert.That(apiConnection.Queries, Does.Contain(MonitorQueries.addAlert));
        }

        private sealed class FailureTextGlobalConfig(CancellationTokenSource? cancellation = null) : SimulatedGlobalConfig
        {
            public int FailureCount { get; private set; }

            public override string GetText(string key)
            {
                if (key == "scheduled_autodiscovery" && FailureCount == 0)
                {
                    FailureCount++;
                    if (cancellation != null)
                    {
                        cancellation.Cancel();
                        throw new OperationCanceledException(cancellation.Token);
                    }
                    throw new InvalidOperationException("translation unavailable");
                }
                return base.GetText(key);
            }
        }

        private sealed class FailureReportingAutoDiscoverJob(
            ScriptedDiscoveryApiConnection apiConnection, GlobalConfig globalConfig, CancellationTokenSource? alertCancellation = null)
            : AutoDiscoverJob(apiConnection, globalConfig)
        {
            public List<int> DiscoveredManagementIds { get; } = [];

            public Task<long?> SaveAction(ActionItem action) => SetAlert(action);

            protected override AutoDiscoveryBase CreateDiscovery(Management management)
            {
                DiscoveredManagementIds.Add(management.Id);
                return new ScriptedDiscovery(management, apiConnection, [], new InvalidOperationException("discovery failed"), null);
            }

            protected override Task<long?> SetAlert(ActionItem action)
            {
                if (alertCancellation != null)
                {
                    alertCancellation.Cancel();
                    throw new OperationCanceledException(alertCancellation.Token);
                }
                return base.SetAlert(action);
            }
        }

        private sealed class ProcessingFailureAutoDiscoverJob(ScriptedDiscoveryApiConnection apiConnection)
            : AutoDiscoverJob(apiConnection, new SimulatedGlobalConfig())
        {
            public string? FailureActionType { get; private set; }

            protected override AutoDiscoveryBase CreateDiscovery(Management management) =>
                new ScriptedDiscovery(management, apiConnection,
                    [new Management { Name = "new-domain", DeviceType = new DeviceType { Id = 9 }, Devices = [] }], null, null);

            protected override Task<long?> SetAlert(ActionItem action)
            {
                if (action.ActionType == nameof(ActionCode.AddManagement))
                {
                    throw new InvalidOperationException("alert write failed");
                }
                FailureActionType = action.ActionType;
                return Task.FromResult<long?>(null);
            }
        }

        private sealed class FailedInsertAutoDiscoverJob(ScriptedDiscoveryApiConnection apiConnection)
            : AutoDiscoverJob(apiConnection, new SimulatedGlobalConfig())
        {
            public List<int> DiscoveredManagementIds { get; } = [];

            protected override AutoDiscoveryBase CreateDiscovery(Management management)
            {
                DiscoveredManagementIds.Add(management.Id);
                List<Management> changes = management.Id == 1
                    ? [new Management { Name = "new-domain", DeviceType = new DeviceType { Id = 9 }, Devices = [] }]
                    : [];
                return new ScriptedDiscovery(management, apiConnection, changes, null, null);
            }
        }

        private sealed class FailingAlertAutoDiscoverJob(ScriptedDiscoveryApiConnection apiConnection)
            : AutoDiscoverJob(apiConnection, new SimulatedGlobalConfig())
        {
            public List<int> DiscoveredManagementIds { get; } = [];

            protected override AutoDiscoveryBase CreateDiscovery(Management management)
            {
                DiscoveredManagementIds.Add(management.Id);
                Exception? failure = management.Id == 1 ? new InvalidOperationException("discovery failed") : null;
                return new ScriptedDiscovery(management, apiConnection, [], failure, null);
            }

            protected override Task<long?> SetAlert(ActionItem action)
            {
                throw new InvalidOperationException("alert write failed");
            }
        }

        private sealed class ScriptedAutoDiscoverJob(ScriptedDiscoveryApiConnection apiConnection,
            List<Management> changes, Exception? failure = null, CancellationTokenSource? cancellationTokenSource = null)
            : AutoDiscoverJob(apiConnection, new SimulatedGlobalConfig())
        {
            protected override AutoDiscoveryBase CreateDiscovery(Management management) =>
                new ScriptedDiscovery(management, apiConnection, changes, failure, cancellationTokenSource);
        }

        private sealed class ScriptedDiscovery(Management management, ScriptedDiscoveryApiConnection apiConnection,
            List<Management> changes, Exception? failure, CancellationTokenSource? cancellationTokenSource)
            : AutoDiscoveryBase(management, apiConnection, true)
        {
            public override Task<List<Management>> Run(CancellationToken cancellationToken = default) =>
                RunScriptedDiscovery();

            private Task<List<Management>> RunScriptedDiscovery()
            {
                if (failure != null)
                {
                    return Task.FromException<List<Management>>(failure);
                }
                cancellationTokenSource?.Cancel();
                return Task.FromResult(changes);
            }
        }

        private sealed class ScriptedDiscoveryApiConnection : JobTestApiConnectionBase
        {
            public int ManagementCount { get; init; } = 1;
            public bool FailFirstManagementActionInsert { get; init; }
            public List<string> AlertDescriptions { get; } = [];

            protected override Task<QueryResponseType> HandleQueryAsync<QueryResponseType>(string query, object? variables,
                string? operationName, FWO.Api.Client.QueryChunkingOptions? chunkingOptions)
            {
                if (query == DeviceQueries.getManagementsDetails)
                {
                    List<Management> managements = [.. Enumerable.Range(1, ManagementCount).Select(id => new Management
                    {
                        Id = id, Name = $"mds-{id}", Hostname = "mds.example.test",
                        DeviceType = new DeviceType { Id = 13, Name = "CheckPoint" }
                    })];
                    return Task.FromResult((QueryResponseType)(object)managements);
                }
                if (query == MonitorQueries.addAlert)
                {
                    object? description = variables?.GetType().GetProperty("description")?.GetValue(variables);
                    if (FailFirstManagementActionInsert && description?.ToString() == nameof(ActionCode.AddManagement))
                    {
                        throw new InvalidOperationException("alert insert failed");
                    }
                    AlertDescriptions.Add(description?.ToString() ?? "");
                    return Task.FromResult((QueryResponseType)(object)new ReturnIdWrapper
                    {
                        ReturnIds = [new ReturnId { NewIdLong = 42 }]
                    });
                }
                return ReturnEmptyOrDefault<QueryResponseType>();
            }
        }

    }
}
