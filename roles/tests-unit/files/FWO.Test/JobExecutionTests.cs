using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Modelling;
using FWO.DeviceAutoDiscovery;
using FWO.Middleware.Server;
using FWO.Middleware.Server.Jobs;
using FWO.Services;
using FWO.Services.Modelling;
using NUnit.Framework;
using Quartz;

namespace FWO.Test
{
    [TestFixture]
    internal class AutoDiscoverJobTest
    {
        private static readonly List<string> kExpectedQueriesForUnsupportedCheckPointAlias = [DeviceQueries.getManagementsDetails, MonitorQueries.addLogEntry];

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
        public async Task Execute_UnsupportedCheckPointAliasDoesNotReportStoredSubmanagementAsDeleted()
        {
            AutoDiscoveryDeltaApiConnection apiConnection = new();
            AutoDiscoverJob job = new(apiConnection, new SimulatedGlobalConfig());

            await job.Execute(null!);

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.Queries, Is.EqualTo(kExpectedQueriesForUnsupportedCheckPointAlias));
                Assert.That(apiConnection.Queries, Does.Not.Contain(MonitorQueries.addAlert));
            });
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
        }

        private sealed class ScriptedAutoDiscoverJob(ScriptedDiscoveryApiConnection apiConnection,
            List<Management> changes, Exception? failure = null)
            : AutoDiscoverJob(apiConnection, new SimulatedGlobalConfig())
        {
            protected override AutoDiscoveryBase CreateDiscovery(Management management) =>
                new ScriptedDiscovery(management, apiConnection, changes, failure);
        }

        private sealed class ScriptedDiscovery(Management management, ScriptedDiscoveryApiConnection apiConnection,
            List<Management> changes, Exception? failure)
            : AutoDiscoveryBase(management, apiConnection, true)
        {
            public override Task<List<Management>> Run(CancellationToken cancellationToken = default) =>
                failure == null ? Task.FromResult(changes) : Task.FromException<List<Management>>(failure);
        }

        private sealed class ScriptedDiscoveryApiConnection : JobTestApiConnectionBase
        {
            protected override Task<QueryResponseType> HandleQueryAsync<QueryResponseType>(string query, object? variables,
                string? operationName, FWO.Api.Client.QueryChunkingOptions? chunkingOptions)
            {
                if (query == DeviceQueries.getManagementsDetails)
                {
                    List<Management> managements =
                    [
                        new() { Id = 1, Name = "mds", Hostname = "mds.example.test",
                            DeviceType = new DeviceType { Id = 13, Name = "CheckPoint" } }
                    ];
                    return Task.FromResult((QueryResponseType)(object)managements);
                }
                if (query == MonitorQueries.addAlert)
                {
                    return Task.FromResult((QueryResponseType)(object)new ReturnIdWrapper
                    {
                        ReturnIds = [new ReturnId { NewIdLong = 42 }]
                    });
                }
                return ReturnEmptyOrDefault<QueryResponseType>();
            }
        }

        /// <summary>
        /// Returns a super management whose only sub management is missing from the discovery,
        /// so the delta calculation reports it as deleted.
        /// </summary>
        private sealed class AutoDiscoveryDeltaApiConnection : JobTestApiConnectionBase
        {
            protected override Task<QueryResponseType> HandleQueryAsync<QueryResponseType>(string query, object? variables, string? operationName, FWO.Api.Client.QueryChunkingOptions? chunkingOptions)
            {
                if (query == DeviceQueries.getManagementsDetails)
                {
                    List<Management> managements =
                    [
                        new() { Id = 1, Name = "mds", Hostname = "mds.example.test", DeviceType = new DeviceType { Id = 13, Name = "CheckPoint" } },
                        new() { Id = 2, Name = "domain-a", Hostname = "mds.example.test", ConfigPath = "domain-a", SuperManagerId = 1, DeviceType = new DeviceType { Id = 9 } }
                    ];
                    return Task.FromResult((QueryResponseType)(object)managements);
                }
                return ReturnEmptyOrDefault<QueryResponseType>();
            }
        }
    }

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
        public void Execute_ThrowsJobExecutionExceptionWhenRequestHandlingFails()
        {
            ThrowingJobApiConnection apiConnection = new();
            ExternalRequestJob job = new(apiConnection, new SimulatedGlobalConfig());

            JobExecutionException? exception = Assert.ThrowsAsync<JobExecutionException>(async () => await job.Execute(null!));
            Assert.That(exception, Is.Not.Null);
            Assert.That(apiConnection.Queries, Has.Count.GreaterThanOrEqualTo(1));
        }
    }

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
