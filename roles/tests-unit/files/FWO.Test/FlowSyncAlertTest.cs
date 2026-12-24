using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Data;
using FWO.Data.Flow;
using FWO.Services;
using FWO.Services.Flow;
using NUnit.Framework;
using System.Reflection;

namespace FWO.Test
{
    [TestFixture]
    internal class FlowSyncAlertTest
    {
        private const int kMgmId = 7;
        private const string kMgmName = "Branch-HAM";

        private sealed class AlertApiConn : SimulatedApiConnection
        {
            public List<Alert> Alerts { get; } = [];
            public bool FailQueries { get; set; }

            public override Task<T> SendQueryAsync<T>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                if (FailQueries)
                {
                    throw new InvalidOperationException("API not reachable");
                }
                if (query == MonitorQueries.getLatestAlertByManagement)
                {
                    int mgmId = GetVariable<int>(variables, "mgmId");
                    return Task.FromResult((T)(object)Alerts.Where(alert => alert.ManagementId == mgmId).OrderByDescending(alert => alert.Id).Take(1).ToList());
                }
                if (query == MonitorQueries.getOpenAlerts)
                {
                    return Task.FromResult((T)(object)Alerts.Where(alert => alert.AckTimestamp == null).ToList());
                }
                if (query == MonitorQueries.addAlert)
                {
                    Alerts.Add(new Alert
                    {
                        Id = Alerts.Count + 1,
                        Source = GetVariable<string>(variables, "source"),
                        Title = GetVariable<string>(variables, "title"),
                        Description = GetVariable<string>(variables, "description"),
                        ManagementId = GetVariable<int?>(variables, "mgmId"),
                        AlertCode = (AlertCode)GetVariable<int>(variables, "alertCode")
                    });
                    return Task.FromResult((T)(object)new ReturnIdWrapper { ReturnIds = [new ReturnId { NewIdLong = Alerts.Count }] });
                }
                if (query == MonitorQueries.acknowledgeAlert)
                {
                    long alertId = GetVariable<long>(variables, "id");
                    Alerts.Single(alert => alert.Id == alertId).AckTimestamp = DateTime.Now;
                    return Task.FromResult((T)(object)new ReturnId { AffectedRows = 1 });
                }
                throw new AssertionException($"Unexpected query: {query}");
            }

            private static TValue GetVariable<TValue>(object? variables, string propertyName)
            {
                PropertyInfo? property = variables?.GetType().GetProperty(propertyName);
                return property != null ? (TValue)property.GetValue(variables)! : default!;
            }
        }

        [Test]
        public async Task UpdateAsync_WritesAlertForSkippedRules()
        {
            AlertApiConn apiConn = new();
            FlowSyncSkipReport report = CreateReport("icmp-echo");

            await new FlowSyncAlert(apiConn).UpdateAsync(kMgmId, kMgmName, report, false);

            Alert alert = apiConn.Alerts.Single();
            Assert.That(alert.Source, Is.EqualTo(GlobalConst.kFlowSync));
            Assert.That(alert.Title, Is.EqualTo(FlowSyncAlert.kAlertTitle));
            Assert.That(alert.AlertCode, Is.EqualTo(AlertCode.FlowSyncSkippedRules));
            Assert.That(alert.ManagementId, Is.EqualTo(kMgmId));
            Assert.That(alert.Description, Is.EqualTo(report.BuildAlertDescription(kMgmName)));
        }

        [Test]
        public async Task UpdateAsync_WritesNoAlertForUnchangedSituation()
        {
            AlertApiConn apiConn = new();
            FlowSyncAlert flowSyncAlert = new(apiConn);

            await flowSyncAlert.UpdateAsync(kMgmId, kMgmName, CreateReport("icmp-echo"), false);
            await flowSyncAlert.UpdateAsync(kMgmId, kMgmName, CreateReport("icmp-echo"), true);

            Assert.That(apiConn.Alerts, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task UpdateAsync_DoesNotRepeatAnAcknowledgedAlertOfAnOngoingSituation()
        {
            AlertApiConn apiConn = new();
            FlowSyncAlert flowSyncAlert = new(apiConn);

            await flowSyncAlert.UpdateAsync(kMgmId, kMgmName, CreateReport("icmp-echo"), false);
            apiConn.Alerts[0].AckTimestamp = DateTime.Now;
            await flowSyncAlert.UpdateAsync(kMgmId, kMgmName, CreateReport("icmp-echo"), true);

            Assert.That(apiConn.Alerts, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task UpdateAsync_ReplacesOpenAlertWhenBlockingObjectsChange()
        {
            AlertApiConn apiConn = new();
            FlowSyncAlert flowSyncAlert = new(apiConn);
            FlowSyncSkipReport changedReport = CreateReport("icmp-unreachable");

            await flowSyncAlert.UpdateAsync(kMgmId, kMgmName, CreateReport("icmp-echo"), false);
            await flowSyncAlert.UpdateAsync(kMgmId, kMgmName, changedReport, true);

            Assert.That(apiConn.Alerts, Has.Count.EqualTo(2));
            Assert.That(apiConn.Alerts[0].AckTimestamp, Is.Not.Null);
            Assert.That(apiConn.Alerts[1].AckTimestamp, Is.Null);
            Assert.That(apiConn.Alerts[1].Description, Is.EqualTo(changedReport.BuildAlertDescription(kMgmName)));
        }

        [Test]
        public async Task UpdateAsync_AcknowledgesOpenAlertWhenNoRuleIsSkippedAnyMore()
        {
            AlertApiConn apiConn = new();
            FlowSyncAlert flowSyncAlert = new(apiConn);

            await flowSyncAlert.UpdateAsync(kMgmId, kMgmName, CreateReport("icmp-echo"), false);
            await flowSyncAlert.UpdateAsync(kMgmId, kMgmName, new FlowSyncSkipReport(), true);
            await flowSyncAlert.UpdateAsync(kMgmId, kMgmName, new FlowSyncSkipReport(), false);

            Assert.That(apiConn.Alerts, Has.Count.EqualTo(1));
            Assert.That(apiConn.Alerts[0].AckTimestamp, Is.Not.Null);
        }

        [Test]
        public async Task UpdateAsync_WritesAlertAgainWhenAResolvedSituationReturns()
        {
            AlertApiConn apiConn = new();
            FlowSyncAlert flowSyncAlert = new(apiConn);

            await flowSyncAlert.UpdateAsync(kMgmId, kMgmName, CreateReport("icmp-echo"), false);
            await flowSyncAlert.UpdateAsync(kMgmId, kMgmName, new FlowSyncSkipReport(), true);
            await flowSyncAlert.UpdateAsync(kMgmId, kMgmName, CreateReport("icmp-echo"), false);

            Assert.That(apiConn.Alerts, Has.Count.EqualTo(2));
            Assert.That(apiConn.Alerts[1].AckTimestamp, Is.Null);
        }

        [Test]
        public async Task UpdateAsync_DoesNotRepeatAnOpenAlertAfterRestart()
        {
            AlertApiConn apiConn = new();

            await new FlowSyncAlert(apiConn).UpdateAsync(kMgmId, kMgmName, CreateReport("icmp-echo"), false);
            await new FlowSyncAlert(apiConn).UpdateAsync(kMgmId, kMgmName, CreateReport("icmp-echo"), null);

            Assert.That(apiConn.Alerts, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task UpdateAsync_WritesNothingForManagementWithoutSkippedRules()
        {
            AlertApiConn apiConn = new();

            await new FlowSyncAlert(apiConn).UpdateAsync(kMgmId, kMgmName, new FlowSyncSkipReport(), false);

            Assert.That(apiConn.Alerts, Is.Empty);
        }

        [Test]
        public async Task UpdateAsync_DoesNotThrowWhenTheApiFails()
        {
            AlertApiConn apiConn = new() { FailQueries = true };

            await Assert.DoesNotThrowAsync(() => new FlowSyncAlert(apiConn).UpdateAsync(kMgmId, kMgmName, CreateReport("icmp-echo"), false));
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
