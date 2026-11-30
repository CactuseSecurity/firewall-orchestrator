using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Data;
using FWO.Services;
using NUnit.Framework;
using System.Reflection;

namespace FWO.Test
{
    [TestFixture]
    internal class FlowSyncMonitoringLogTest
    {
        private const int kMgmId = 7;
        private const int kOtherMgmId = 8;

        private sealed class LogEntryApiConn : SimulatedApiConnection
        {
            public List<(string Source, int Severity, int? MgmId, string Description)> AddedLogEntries { get; } = [];

            public override Task<T> SendQueryAsync<T>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                if (query != MonitorQueries.addLogEntry)
                {
                    throw new AssertionException($"Unexpected query: {query}");
                }
                AddedLogEntries.Add((GetVariable<string>(variables, "source"), GetVariable<int>(variables, "severity"),
                    GetVariable<int?>(variables, "mgmId"), GetVariable<string>(variables, "description")));
                return Task.FromResult((T)(object)new ReturnIdWrapper { ReturnIds = [new ReturnId { NewIdLong = 1 }] });
            }

            private static TValue GetVariable<TValue>(object? variables, string propertyName)
            {
                PropertyInfo? property = variables?.GetType().GetProperty(propertyName);
                return property != null ? (TValue)property.GetValue(variables)! : default!;
            }
        }

        [Test]
        public async Task UpdateAsync_WritesInfoEntryForSkippedRules()
        {
            LogEntryApiConn apiConn = new();
            FlowSyncSkipReport report = CreateReport("icmp-echo");

            await new FlowSyncMonitoringLog(apiConn).UpdateAsync(kMgmId, report);

            var expectedEntry = (GlobalConst.kFlowSync, 0, (int?)kMgmId, report.BuildMonitoringDescription());
            Assert.That(apiConn.AddedLogEntries, Is.EqualTo(new[] { expectedEntry }));
        }

        [Test]
        public async Task UpdateAsync_WritesNoEntryForUnchangedSituation()
        {
            LogEntryApiConn apiConn = new();
            FlowSyncMonitoringLog monitoringLog = new(apiConn);

            await monitoringLog.UpdateAsync(kMgmId, CreateReport("icmp-echo"));
            await monitoringLog.UpdateAsync(kMgmId, CreateReport("icmp-echo"));

            Assert.That(apiConn.AddedLogEntries, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task UpdateAsync_WritesNewEntryWhenBlockingObjectsChange()
        {
            LogEntryApiConn apiConn = new();
            FlowSyncMonitoringLog monitoringLog = new(apiConn);
            FlowSyncSkipReport changedReport = CreateReport("icmp-unreachable");

            await monitoringLog.UpdateAsync(kMgmId, CreateReport("icmp-echo"));
            await monitoringLog.UpdateAsync(kMgmId, changedReport);

            Assert.That(apiConn.AddedLogEntries, Has.Count.EqualTo(2));
            Assert.That(apiConn.AddedLogEntries[1].Description, Is.EqualTo(changedReport.BuildMonitoringDescription()));
        }

        [Test]
        public async Task UpdateAsync_WritesResolvedEntryOnceWhenNoRuleIsSkippedAnyMore()
        {
            LogEntryApiConn apiConn = new();
            FlowSyncMonitoringLog monitoringLog = new(apiConn);

            await monitoringLog.UpdateAsync(kMgmId, CreateReport("icmp-echo"));
            await monitoringLog.UpdateAsync(kMgmId, new FlowSyncSkipReport());
            await monitoringLog.UpdateAsync(kMgmId, new FlowSyncSkipReport());

            Assert.That(apiConn.AddedLogEntries, Has.Count.EqualTo(2));
            Assert.That(apiConn.AddedLogEntries[1].Description, Is.EqualTo(FlowSyncMonitoringLog.kResolvedDescription));
            Assert.That(apiConn.AddedLogEntries[1].Severity, Is.Zero);
        }

        [Test]
        public async Task UpdateAsync_WritesNothingForManagementWithoutSkippedRules()
        {
            LogEntryApiConn apiConn = new();

            await new FlowSyncMonitoringLog(apiConn).UpdateAsync(kMgmId, new FlowSyncSkipReport());

            Assert.That(apiConn.AddedLogEntries, Is.Empty);
        }

        [Test]
        public async Task UpdateAsync_TracksManagementsSeparately()
        {
            LogEntryApiConn apiConn = new();
            FlowSyncMonitoringLog monitoringLog = new(apiConn);

            await monitoringLog.UpdateAsync(kMgmId, CreateReport("icmp-echo"));
            await monitoringLog.UpdateAsync(kOtherMgmId, CreateReport("icmp-echo"));
            await monitoringLog.UpdateAsync(kOtherMgmId, new FlowSyncSkipReport());
            await monitoringLog.UpdateAsync(kMgmId, CreateReport("icmp-echo"));

            Assert.That(apiConn.AddedLogEntries.Select(entry => entry.MgmId), Is.EqualTo(new int?[] { kMgmId, kOtherMgmId, kOtherMgmId }));
        }

        private static FlowSyncSkipReport CreateReport(string serviceName)
        {
            FlowSyncSkipReport report = new();
            FlowSyncSkipCause cause = new(FlowSyncSkipReason.ServiceWithoutPorts, FlowSyncSkipCauseFinder.kKindService, 3, serviceName, "uid-3", "icmp");
            report.AddSkippedRule(new Rule { Id = 1, Uid = "r-1" }, [cause]);
            return report;
        }
    }
}
