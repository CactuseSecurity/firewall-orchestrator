using System.Linq;
using System.Reflection;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Config.Api.Data;
using FWO.Data;
using FWO.Data.Report;
using FWO.Middleware.Server;
using FWO.Report;
using FWO.Report.Filter;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    [Parallelizable]
    internal class ImportChangeNotifierTest
    {
        private static readonly int[] kExpectedImportedManagements = [3, 5];
        private static readonly int[] kExpectedExpandedManagementIds = [10, 11, 2];
        private static readonly object?[] kMissingReportArgument = [null];
        private static readonly string[] kExpectedNotificationClients = [nameof(NotificationClient.ImportChange), nameof(NotificationClient.ImportNatChange)];
        private const int kReportManagementId = 1;
        private const string kReportManagementName = "mgmt-a";
        private const long kImportBeforePeriod = 10L;
        private const long kImportInPeriod = 11L;
        private const int kRuleNotificationId = 1;
        private const int kNatNotificationId = 2;

        [Test]
        public async Task Run_ReturnsWithoutSendingWhenNoNewImportsFound()
        {
            SimulatedGlobalConfig globalConfig = new();
            ImportChangeNotifierTestApiConn apiConnection = new()
            {
                ImportsToNotify = [],
                Notifications = [new FwoNotification { Id = 1, Layout = NotificationLayout.SimpleText }]
            };
            ImportChangeNotifier notifier = new(apiConnection, globalConfig);

            await notifier.Run();

            Assert.That(GetPrivateField<bool>(notifier, "WorkInProgress"), Is.False);
            Assert.That(apiConnection.LastQuery, Is.EqualTo(ReportQueries.getImportsToNotifyForRuleChanges));
            Assert.That(apiConnection.SetImportsNotifiedCalls, Is.EqualTo(0));
        }

        [Test]
        public async Task Run_WithoutNotificationsConfigured_DoesNotQueryImports()
        {
            ImportChangeNotifierTestApiConn apiConnection = new()
            {
                ImportsToNotify = [CreateImport(11L, 1, "mgmt-a", new DateTime(2026, 7, 14, 8, 0, 0, DateTimeKind.Utc), 3)]
            };
            ImportChangeNotifier notifier = new(apiConnection, new SimulatedGlobalConfig());

            await notifier.Run();

            Assert.That(apiConnection.ImportQueryCalls, Is.EqualTo(0));
            Assert.That(apiConnection.SetImportsNotifiedCalls, Is.EqualTo(0));
        }

        /// <summary>
        /// Imports with object changes only are found when NAT rule change notifications are configured. Without object change
        /// notification they must not trigger the rule change notifications, but are marked as notified.
        /// </summary>
        [Test]
        public async Task Run_ObjectChangesOnly_SendsNoRuleChangeNotification()
        {
            ImportChangeNotifierTestApiConn apiConnection = new()
            {
                ImportsToNotify = [CreateImport(11L, 1, "mgmt-a", new DateTime(2026, 7, 14, 8, 0, 0, DateTimeKind.Utc), 0)],
                Notifications = [new FwoNotification { Id = 1, Layout = NotificationLayout.HtmlInBody }]
            };
            ImportChangeNotifier notifier = new(apiConnection, new SimulatedGlobalConfig { ImpChangeIncludeObjectChanges = false });

            await notifier.Run();

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.DevicesQueryCalls, Is.EqualTo(0), "no change report is generated");
                Assert.That(apiConnection.UpdateNotificationsLastSentCalls, Is.EqualTo(0), "no notification is sent");
                Assert.That(apiConnection.SetImportsNotifiedCalls, Is.EqualTo(1));
            });
        }

        /// <summary>
        /// Rule change notifications have to be based on the security-relevant change counter:
        /// policy_changes_found also covers documentation-only rule changes (e.g. comment or name),
        /// which do not show up in the attached change report.
        /// </summary>
        [Test]
        public void RuleChangeNotificationQuery_FiltersOnSecurityRelevantChanges()
        {
            Assert.That(ReportQueries.getImportsToNotifyForRuleChanges, Does.Contain("security_relevant_changes_counter: {_gt: 0}"));
            Assert.That(ReportQueries.getImportsToNotifyForRuleChanges, Does.Not.Contain("policy_changes_found"));
        }

        [Test]
        public async Task Run_ReturnsWithoutNotificationsConfigured_WhenImportsExist()
        {
            SimulatedGlobalConfig globalConfig = new();
            ImportChangeNotifierTestApiConn apiConnection = new()
            {
                ImportsToNotify = [CreateImport(11L, 1, "mgmt-a", new DateTime(2026, 7, 14, 8, 0, 0, DateTimeKind.Utc), 3)],
                Notifications = []
            };
            ImportChangeNotifier notifier = new(apiConnection, globalConfig);

            await notifier.Run();

            Assert.That(GetPrivateField<bool>(notifier, "WorkInProgress"), Is.False);
            Assert.That(apiConnection.NotificationQueryCalls, Is.EqualTo(2), "rule change and NAT rule change notifications are loaded");
            Assert.That(apiConnection.LdapQueryCalls, Is.EqualTo(0));
            Assert.That(apiConnection.SetImportsNotifiedCalls, Is.EqualTo(0));
        }

        [Test]
        public async Task Run_ResetsWorkInProgress_OnImportQueryException()
        {
            SimulatedGlobalConfig globalConfig = new();
            ImportChangeNotifierTestApiConn apiConnection = new()
            {
                ThrowOnImportQuery = true,
                Notifications = [new FwoNotification { Id = 1, Layout = NotificationLayout.SimpleText }]
            };
            ImportChangeNotifier notifier = new(apiConnection, globalConfig);

            await Assert.ThrowsAsync<InvalidOperationException>(async () => await notifier.Run());

            Assert.That(GetPrivateField<bool>(notifier, "WorkInProgress"), Is.False);
        }

        [Test]
        public async Task Run_CanceledBeforeSending_KeepsImportsUnnotified()
        {
            using CancellationTokenSource cancellationTokenSource = new();
            ImportChangeNotifierTestApiConn apiConnection = new()
            {
                ImportsToNotify = [CreateImport(11L, 1, "mgmt-a", new DateTime(2026, 7, 14, 8, 0, 0, DateTimeKind.Utc), 3)],
                Notifications = [new FwoNotification { Id = 1, Layout = NotificationLayout.SimpleText }],
                OnNotificationQuery = cancellationTokenSource.Cancel
            };
            ImportChangeNotifier notifier = new(apiConnection, new SimulatedGlobalConfig());

            await Assert.ThrowsAsync<OperationCanceledException>(async () => await notifier.Run(cancellationTokenSource.Token));

            Assert.That(apiConnection.SetImportsNotifiedCalls, Is.EqualTo(0));
            Assert.That(GetPrivateField<bool>(notifier, "WorkInProgress"), Is.False);
        }

        [Test]
        public async Task Run_CanceledWhileGeneratingChangeReport_RethrowsAndKeepsImportsUnnotified()
        {
            using CancellationTokenSource cancellationTokenSource = new();
            ImportChangeNotifierTestApiConn apiConnection = new()
            {
                ImportsToNotify = [CreateImport(11L, 1, "mgmt-a", new DateTime(2026, 7, 14, 8, 0, 0, DateTimeKind.Utc), 3)],
                Notifications = [new FwoNotification { Id = 1, Layout = NotificationLayout.HtmlInBody }],
                OnDevicesQuery = () =>
                {
                    cancellationTokenSource.Cancel();
                    cancellationTokenSource.Token.ThrowIfCancellationRequested();
                }
            };
            ImportChangeNotifier notifier = new(apiConnection, new SimulatedGlobalConfig());

            await Assert.ThrowsAsync<OperationCanceledException>(async () => await notifier.Run(cancellationTokenSource.Token));

            Assert.That(apiConnection.SetImportsNotifiedCalls, Is.EqualTo(0));
            Assert.That(GetPrivateField<bool>(notifier, "WorkInProgress"), Is.False);
        }

        [Test]
        public async Task Run_WhileWorkInProgress_ReturnsWithoutQuerying()
        {
            ImportChangeNotifierTestApiConn apiConnection = new();
            ImportChangeNotifier notifier = new(apiConnection, new SimulatedGlobalConfig());
            SetPrivateField(notifier, "WorkInProgress", true);

            await notifier.Run();

            Assert.That(apiConnection.LastQuery, Is.Not.EqualTo(ReportQueries.getImportsToNotifyForRuleChanges));
            Assert.That(GetPrivateField<bool>(notifier, "WorkInProgress"), Is.True, "the running notification keeps its flag");
        }

        [Test]
        public async Task Run_PreCanceledToken_StopsBeforeQueryingImports()
        {
            ImportChangeNotifierTestApiConn apiConnection = new();
            ImportChangeNotifier notifier = new(apiConnection, new SimulatedGlobalConfig());

            await Assert.ThrowsAsync<OperationCanceledException>(async () => await notifier.Run(new CancellationToken(canceled: true)));

            Assert.That(apiConnection.LastQuery, Is.Not.EqualTo(ReportQueries.getImportsToNotifyForRuleChanges));
            Assert.That(GetPrivateField<bool>(notifier, "WorkInProgress"), Is.False);
        }

        [Test]
        public async Task NewImportFound_UsesObjectChangeQuery_WhenEnabled()
        {
            SimulatedGlobalConfig globalConfig = new()
            {
                ImpChangeIncludeObjectChanges = true
            };
            ImportChangeNotifierTestApiConn apiConnection = new()
            {
                ImportsToNotify =
                [
                    CreateImport(11L, 3, "mgmt-c", new DateTime(2026, 7, 14, 8, 0, 0, DateTimeKind.Utc), 2),
                    CreateImport(12L, 3, "mgmt-c", new DateTime(2026, 7, 14, 8, 5, 0, DateTimeKind.Utc), 5),
                    CreateImport(13L, 5, "mgmt-e", new DateTime(2026, 7, 14, 8, 10, 0, DateTimeKind.Utc), 1)
                ]
            };
            ImportChangeNotifier notifier = new(apiConnection, globalConfig);

            bool found = await InvokePrivateAsync<bool>(notifier, "NewImportFound", false);

            Assert.That(found, Is.True);
            Assert.That(apiConnection.LastQuery, Is.EqualTo(ReportQueries.getImportsToNotifyForAnyChanges));
            Assert.That(GetPrivateField<List<int>>(notifier, "importedManagements"), Is.EqualTo(kExpectedImportedManagements));
        }

        [Test]
        public async Task NewImportFound_UsesRuleChangeQuery_WhenDisabled()
        {
            SimulatedGlobalConfig globalConfig = new()
            {
                ImpChangeIncludeObjectChanges = false
            };
            ImportChangeNotifierTestApiConn apiConnection = new()
            {
                ImportsToNotify = [CreateImport(21L, 7, "mgmt-g", new DateTime(2026, 7, 14, 9, 0, 0, DateTimeKind.Utc), 4)]
            };
            ImportChangeNotifier notifier = new(apiConnection, globalConfig);

            bool found = await InvokePrivateAsync<bool>(notifier, "NewImportFound", false);

            Assert.That(found, Is.True);
            Assert.That(apiConnection.LastQuery, Is.EqualTo(ReportQueries.getImportsToNotifyForRuleChanges));
        }

        /// <summary>
        /// Object changes may change NAT rules without a new rule version, so imports with object changes only are needed.
        /// </summary>
        [Test]
        public async Task NewImportFound_UsesObjectChangeQuery_WhenNatChangeNotificationsConfigured()
        {
            ImportChangeNotifierTestApiConn apiConnection = new()
            {
                ImportsToNotify = [CreateImport(21L, 7, "mgmt-g", new DateTime(2026, 7, 14, 9, 0, 0, DateTimeKind.Utc), 0)]
            };
            ImportChangeNotifier notifier = new(apiConnection, new SimulatedGlobalConfig { ImpChangeIncludeObjectChanges = false });

            bool found = await InvokePrivateAsync<bool>(notifier, "NewImportFound", true);

            Assert.That(found, Is.True);
            Assert.That(apiConnection.LastQuery, Is.EqualTo(ReportQueries.getImportsToNotifyForAnyChanges));
        }

        [TestCase(false, 0, false)]
        [TestCase(false, 2, true)]
        [TestCase(true, 0, true)]
        public void HasRuleChangesToNotify_DependsOnRuleChangesAndObjectChangeSetting(bool includeObjectChanges, int relevantChanges, bool expected)
        {
            ImportChangeNotifier notifier = new(new ImportChangeNotifierTestApiConn(), new SimulatedGlobalConfig { ImpChangeIncludeObjectChanges = includeObjectChanges });
            SetPrivateField(notifier, "importsToNotify", CreateImportList(
                CreateImport(22L, 7, "mgmt-g", new DateTime(2026, 7, 14, 9, 0, 0, DateTimeKind.Utc), relevantChanges)));

            Assert.That(InvokePrivate<bool>(notifier, "HasRuleChangesToNotify"), Is.EqualTo(expected));
        }

        [Test]
        public void CreateBody_SummarizesImportsPerManagement()
        {
            SimulatedGlobalConfig globalConfig = new();
            ImportChangeNotifierTestApiConn apiConnection = new();
            ImportChangeNotifier notifier = new(apiConnection, globalConfig);
            SetPrivateField(notifier, "importsToNotify", CreateImportList(
                CreateImport(31L, 2, "Alpha", new DateTime(2026, 7, 14, 10, 0, 0, DateTimeKind.Utc), 4),
                CreateImport(32L, 2, "Alpha", new DateTime(2026, 7, 14, 10, 5, 0, DateTimeKind.Utc), 1),
                CreateImport(33L, 5, "Beta", new DateTime(2026, 7, 14, 10, 10, 0, DateTimeKind.Utc), 3)));
            SetPrivateField(notifier, "importedManagements", new List<int> { 2, 5 });

            string body = InvokePrivate<string>(notifier, "CreateBody");

            Assert.That(body, Is.EqualTo(
                $"Alpha (id=2): 5 {GlobalConst.kUndefinedText}" + Environment.NewLine + Environment.NewLine +
                $"Beta (id=5): 3 {GlobalConst.kUndefinedText}"));
        }

        [TestCase(false, false)]
        [TestCase(true, true)]
        public void CreateBody_ListsManagementsWithoutRuleChangesOnlyWithObjectChanges(bool includeObjectChanges, bool expectListed)
        {
            ImportChangeNotifier notifier = new(new ImportChangeNotifierTestApiConn(), new SimulatedGlobalConfig { ImpChangeIncludeObjectChanges = includeObjectChanges });
            SetPrivateField(notifier, "importsToNotify", CreateImportList(
                CreateImport(34L, 2, "Alpha", new DateTime(2026, 7, 14, 10, 0, 0, DateTimeKind.Utc), 4),
                CreateImport(35L, 5, "ObjectsOnly", new DateTime(2026, 7, 14, 10, 5, 0, DateTimeKind.Utc), 0)));
            SetPrivateField(notifier, "importedManagements", new List<int> { 2, 5 });

            string body = InvokePrivate<string>(notifier, "CreateBody");

            Assert.Multiple(() =>
            {
                Assert.That(body, Does.StartWith($"Alpha (id=2): 4 {GlobalConst.kUndefinedText}"));
                Assert.That(body.Contains("ObjectsOnly (id=5): 0"), Is.EqualTo(expectListed));
            });
        }

        [Test]
        public async Task SetFilters_ExpandsSuperManagersAndDeduplicatesManagements()
        {
            SimulatedGlobalConfig globalConfig = new()
            {
                ImpChangeIncludeObjectChanges = true
            };
            ImportChangeNotifierTestApiConn apiConnection = new()
            {
                Managements =
                [
                    new ManagementSelect
                    {
                        Id = 1,
                        IsSuperManager = true,
                        subManagers =
                        [
                            new ManagementSelect { Id = 10, Name = "A" },
                            new ManagementSelect { Id = 11, Name = "B" },
                            new ManagementSelect { Id = 10, Name = "A duplicate" }
                        ]
                    },
                    new ManagementSelect
                    {
                        Id = 2,
                        Name = "C",
                        IsSuperManager = false
                    }
                ]
            };
            ImportChangeNotifier notifier = new(apiConnection, globalConfig);
            SetPrivateField(notifier, "importedManagements", new List<int> { 1, 2 });
            SetPrivateField(notifier, "importsToNotify", CreateImportList(
                CreateImport(41L, 1, "Super", new DateTime(2026, 7, 14, 11, 0, 0, DateTimeKind.Utc), 2),
                CreateImport(42L, 2, "Direct", new DateTime(2026, 7, 14, 11, 10, 0, DateTimeKind.Utc), 3)));

            ReportParams reportParams = await InvokePrivateAsync<ReportParams>(notifier, "SetFilters", ReportType.Changes);

            DeviceFilter deviceFilter = GetPrivateField<DeviceFilter>(notifier, "deviceFilter");
            Assert.That(reportParams.ReportType, Is.EqualTo((int)ReportType.Changes));
            Assert.That(reportParams.IncludeObjects, Is.True);
            Assert.That(reportParams.TimeFilter.TimeRangeType, Is.EqualTo(TimeRangeType.Fixeddates));
            Assert.That(deviceFilter.Managements.Select(m => m.Id), Is.EqualTo(kExpectedExpandedManagementIds));
        }

        [Test]
        public async Task SetFilters_NatChanges_IncludesObjectChangesUsedInNatRules()
        {
            SimulatedGlobalConfig globalConfig = new()
            {
                ImpChangeIncludeObjectChanges = false
            };
            ImportChangeNotifierTestApiConn apiConnection = new()
            {
                Managements = [new ManagementSelect { Id = 2, Name = "C" }]
            };
            ImportChangeNotifier notifier = new(apiConnection, globalConfig);
            SetPrivateField(notifier, "importedManagements", new List<int> { 2 });
            SetPrivateField(notifier, "importsToNotify", CreateImportList(
                CreateImport(42L, 2, "Direct", new DateTime(2026, 7, 14, 11, 10, 0, DateTimeKind.Utc), 3)));

            ReportParams reportParams = await InvokePrivateAsync<ReportParams>(notifier, "SetFilters", ReportType.NatChanges);

            Assert.That(reportParams.ReportType, Is.EqualTo((int)ReportType.NatChanges));
            Assert.That(reportParams.IncludeObjects, Is.True, "changes of objects used in NAT rules are always notified");
        }

        [Test]
        public void CreateNatChangesBody_ListsManagementsWithNatRuleChanges()
        {
            ImportChangeNotifier notifier = new(new ImportChangeNotifierTestApiConn(), new SimulatedGlobalConfig());
            ReportChanges natReport = CreateNatChangesReport(
                new ManagementReport { Id = 2, Name = "Alpha", RuleChanges = [new RuleChange(), new RuleChange()] },
                new ManagementReport { Id = 4, Name = "Unchanged", RuleChanges = [] },
                new ManagementReport { Id = 5, Name = "Beta", RuleChanges = [new RuleChange()] });

            string body = InvokePrivate<string>(notifier, "CreateNatChangesBody", natReport);

            Assert.That(body, Is.EqualTo(
                $"Alpha (id=2): 2 {GlobalConst.kUndefinedText}" + Environment.NewLine + Environment.NewLine +
                $"Beta (id=5): 1 {GlobalConst.kUndefinedText}"));
        }

        [Test]
        public void CreateNatChangesBody_ListsChangesOfObjectsUsedInNatRules()
        {
            ImportChangeNotifier notifier = new(new ImportChangeNotifierTestApiConn(), new SimulatedGlobalConfig());
            ReportChanges natReport = CreateNatChangesReport(
                new ManagementReport { Id = 2, Name = "Alpha", RuleChanges = [], ObjectChanges = [new ObjectChange()], ServiceChanges = [new ServiceChange()], UserChanges = [new UserChange()] });

            string body = InvokePrivate<string>(notifier, "CreateNatChangesBody", natReport);

            Assert.That(body, Is.EqualTo($"Alpha (id=2): 0 {GlobalConst.kUndefinedText}, 3 {GlobalConst.kUndefinedText}"));
        }

        [Test]
        public void HasNatChangesToNotify_DependsOnNatChangesInReport()
        {
            ReportChanges reportWithChanges = CreateNatChangesReport(new ManagementReport { Id = 1, RuleChanges = [new RuleChange()] });
            ReportChanges reportWithoutChanges = CreateNatChangesReport(new ManagementReport { Id = 1, RuleChanges = [] });
            ReportChanges reportWithObjectChanges = CreateNatChangesReport(new ManagementReport { Id = 1, RuleChanges = [], ServiceChanges = [new ServiceChange()] });

            Assert.Multiple(() =>
            {
                Assert.That(InvokePrivateStatic<bool>("HasNatChangesToNotify", reportWithChanges), Is.True);
                Assert.That(InvokePrivateStatic<bool>("HasNatChangesToNotify", reportWithObjectChanges), Is.True, "changes of objects used in NAT rules are notified");
                Assert.That(InvokePrivateStatic<bool>("HasNatChangesToNotify", reportWithoutChanges), Is.False);
                Assert.That(InvokePrivateStatic<bool>("HasNatChangesToNotify", kMissingReportArgument), Is.True, "failed report generation must not suppress the notification");
            });
        }

        [Test]
        public void ImportsContainOnlyNatChanges_OnlyWhenImportsContainNothingButNatRuleChanges()
        {
            ReportChanges emptyRuleChanges = CreateNatChangesReport(new ManagementReport { Id = 1, RuleChanges = [] });
            ReportChanges ruleChanges = CreateNatChangesReport(new ManagementReport { Id = 1, RuleChanges = [new RuleChange()] });
            ReportChanges objectChangesOnly = CreateNatChangesReport(new ManagementReport { Id = 1, RuleChanges = [], ObjectChanges = [new ObjectChange()] });
            ReportChanges natChanges = CreateNatChangesReport(new ManagementReport { Id = 1, RuleChanges = [new RuleChange()] });
            ReportChanges emptyNatChanges = CreateNatChangesReport(new ManagementReport { Id = 1, RuleChanges = [] });
            object?[] noChangeReport = [null, natChanges];
            object?[] noNatReport = [emptyRuleChanges, null];

            Assert.Multiple(() =>
            {
                Assert.That(InvokePrivateStatic<bool>("ImportsContainOnlyNatChanges", emptyRuleChanges, natChanges), Is.True);
                Assert.That(InvokePrivateStatic<bool>("ImportsContainOnlyNatChanges", ruleChanges, natChanges), Is.False);
                Assert.That(InvokePrivateStatic<bool>("ImportsContainOnlyNatChanges", objectChangesOnly, natChanges), Is.False, "object changes keep the rule changes report");
                Assert.That(InvokePrivateStatic<bool>("ImportsContainOnlyNatChanges", emptyRuleChanges, emptyNatChanges), Is.False);
                Assert.That(InvokePrivateStatic<bool>("ImportsContainOnlyNatChanges", noChangeReport), Is.False, "failed generation");
                Assert.That(InvokePrivateStatic<bool>("ImportsContainOnlyNatChanges", noNatReport), Is.False);
            });
        }

        /// <summary>
        /// Imports with NAT rule changes only must not be reported by both the rule change and the NAT rule change notifications,
        /// but by the rule change notifications if no NAT rule change notification resolved a recipient.
        /// </summary>
        [TestCase(false, false, true, "RuleChanges")]
        [TestCase(false, false, false, "RuleChanges")]
        [TestCase(true, false, true, "RuleChanges")]
        [TestCase(true, false, false, "RuleChanges")]
        [TestCase(true, true, false, "NatChanges")]
        [TestCase(true, true, true, "None")]
        public void ChooseRuleChangeNotificationContent_ReportsNatOnlyChangesOnce(bool ruleChangesReportEmpty, bool natReportHasChanges,
            bool natChangeNotificationsResolvedRecipients, string expectedContent)
        {
            ReportChanges changeReport = CreateNatChangesReport(new ManagementReport { Id = 1, RuleChanges = ruleChangesReportEmpty ? [] : [new RuleChange()] });
            ReportChanges natReport = CreateNatChangesReport(new ManagementReport { Id = 1, RuleChanges = natReportHasChanges ? [new RuleChange()] : [] });

            object content = InvokePrivateStatic<object>("ChooseRuleChangeNotificationContent", changeReport, natReport, natChangeNotificationsResolvedRecipients);

            Assert.That(content.ToString(), Is.EqualTo(expectedContent));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void ChooseRuleChangeNotificationContent_MissingReport_KeepsRuleChanges(bool natChangeNotificationsResolvedRecipients)
        {
            ReportChanges emptyReport = CreateNatChangesReport(new ManagementReport { Id = 1, RuleChanges = [] });
            ReportChanges natChanges = CreateNatChangesReport(new ManagementReport { Id = 1, RuleChanges = [new RuleChange()] });

            object missingChangeReport = InvokePrivateStatic<object>("ChooseRuleChangeNotificationContent", null, natChanges, natChangeNotificationsResolvedRecipients);
            object missingNatReport = InvokePrivateStatic<object>("ChooseRuleChangeNotificationContent", emptyReport, null, natChangeNotificationsResolvedRecipients);

            Assert.Multiple(() =>
            {
                Assert.That(missingChangeReport.ToString(), Is.EqualTo("RuleChanges"), "NAT-only changes cannot be recognized without rule changes report");
                Assert.That(missingNatReport.ToString(), Is.EqualTo("RuleChanges"), "NAT-only changes cannot be recognized without NAT changes report");
            });
        }

        /// <summary>
        /// With NAT rule change notifications configured, the rule changes report is needed to recognize imports with NAT
        /// rule changes only, even if all rule change notifications are simple texts without report.
        /// </summary>
        [Test]
        public void Run_SimpleTextRuleNotificationsWithNatNotifications_GeneratesBothReports()
        {
            using CancellationTokenSource cancellationTokenSource = new();
            int reportGenerations = 0;
            ImportChangeNotifierTestApiConn apiConnection = new()
            {
                ImportsToNotify = [CreateImport(11L, 1, "mgmt-a", new DateTime(2026, 7, 14, 8, 0, 0, DateTimeKind.Utc), 2)],
                Notifications = [new FwoNotification { Id = 1, Layout = NotificationLayout.SimpleText }],
                NatNotifications = [new FwoNotification { Id = 2, Layout = NotificationLayout.SimpleText }],
                OnDevicesQuery = () =>
                {
                    // stop at the second report generation, before any notification is sent
                    if (++reportGenerations == 2)
                    {
                        cancellationTokenSource.Cancel();
                        cancellationTokenSource.Token.ThrowIfCancellationRequested();
                    }
                }
            };
            ImportChangeNotifier notifier = new(apiConnection, new SimulatedGlobalConfig());

            Assert.ThrowsAsync<OperationCanceledException>(async () => await notifier.Run(cancellationTokenSource.Token));

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.DevicesQueryCalls, Is.EqualTo(2), "rule changes and NAT changes reports are generated");
                Assert.That(apiConnection.SetImportsNotifiedCalls, Is.EqualTo(0));
            });
        }

        /// <summary>
        /// Imports with NAT rule changes only are reported by the NAT rule change notifications only, not by both.
        /// This also applies to NAT rule change notifications that are only logged.
        /// </summary>
        [Test]
        public async Task Run_NatOnlyChangesWithNatNotifications_SendsOnlyNatChangeNotifications()
        {
            ImportChangeNotifierTestApiConn apiConnection = CreateApiConnectionWithReports(
                [CreateNotification(kRuleNotificationId, NotificationLayout.HtmlInBody)],
                [CreateLogOnlyNotificationWithRecipient(kNatNotificationId)],
                ruleChanges: 0, natRuleChanges: 1);
            ImportChangeNotifier notifier = new(apiConnection, new SimulatedGlobalConfig());

            await notifier.Run();

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.ChangesReportQueries, Is.EqualTo(1));
                Assert.That(apiConnection.NatChangesReportQueries, Is.EqualTo(1));
                Assert.That(apiConnection.LoggedNotificationIds, Is.EqualTo(new List<int> { kNatNotificationId }), "the NAT rule change notification resolved its recipient");
                Assert.That(apiConnection.NotificationIdsMarkedSent, Is.EqualTo(new List<int> { kNatNotificationId }), "NAT-only changes are notified once");
                Assert.That(apiConnection.SetImportsNotifiedCalls, Is.EqualTo(1));
            });
        }

        /// <summary>
        /// If no NAT rule change notification resolves a recipient, imports with NAT rule changes only are reported by the
        /// rule change notifications, as otherwise nobody would hear of them.
        /// </summary>
        [Test]
        public async Task Run_NatOnlyChangesWithNatNotificationsWithoutRecipients_RuleChangeNotificationsAreSent()
        {
            ImportChangeNotifierTestApiConn apiConnection = CreateApiConnectionWithReports(
                [CreateNotification(kRuleNotificationId, NotificationLayout.HtmlInBody)],
                [CreateNotification(kNatNotificationId, NotificationLayout.HtmlInBody)],
                ruleChanges: 0, natRuleChanges: 1);
            ImportChangeNotifier notifier = new(apiConnection, new SimulatedGlobalConfig());

            await notifier.Run();

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.ChangesReportQueries, Is.EqualTo(1));
                Assert.That(apiConnection.NatChangesReportQueries, Is.EqualTo(1));
                Assert.That(apiConnection.LoggedNotificationIds, Is.Empty);
                Assert.That(apiConnection.NotificationIdsMarkedSent, Is.EqualTo(new List<int> { kNatNotificationId, kRuleNotificationId }),
                    "the rule change notifications take over the NAT-only changes");
                Assert.That(apiConnection.SetImportsNotifiedCalls, Is.EqualTo(1));
            });
        }

        /// <summary>
        /// For imports with access rule changes, a failure of the NAT rule change notifications before their delivery result
        /// (e.g. of their attachment) must not hold back the rule change notifications. The imports stay unnotified.
        /// </summary>
        [Test]
        public void Run_MixedChangesNatNotificationFails_RuleChangeNotificationsAreSent()
        {
            ImportChangeNotifierTestApiConn apiConnection = CreateApiConnectionWithReports(
                [CreateLogOnlyNotificationWithRecipient(kRuleNotificationId)],
                [CreateLogOnlyNotificationWithRecipient(kNatNotificationId)],
                ruleChanges: 1, natRuleChanges: 1);
            apiConnection.FailingNotificationLogId = kNatNotificationId;
            ImportChangeNotifier notifier = new(apiConnection, new SimulatedGlobalConfig());

            Assert.ThrowsAsync<InvalidOperationException>(async () => await notifier.Run());

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.LoggedNotificationIds, Is.EqualTo(new List<int> { kRuleNotificationId }), "the rule change notification is processed");
                Assert.That(apiConnection.NotificationIdsMarkedSent, Is.EqualTo(new List<int> { kRuleNotificationId }));
                Assert.That(apiConnection.SetImportsNotifiedCalls, Is.EqualTo(0));
            });
        }

        /// <summary>
        /// One NAT rule change notification with a recipient is enough for the NAT-only changes to reach someone.
        /// </summary>
        [Test]
        public async Task Run_NatOnlyChangesWithOneNatNotificationResolvingRecipients_SendsOnlyNatChangeNotifications()
        {
            const int natNotificationWithoutRecipientsId = 3;
            ImportChangeNotifierTestApiConn apiConnection = CreateApiConnectionWithReports(
                [CreateNotification(kRuleNotificationId, NotificationLayout.HtmlInBody)],
                [CreateNotification(natNotificationWithoutRecipientsId, NotificationLayout.HtmlInBody), CreateLogOnlyNotificationWithRecipient(kNatNotificationId)],
                ruleChanges: 0, natRuleChanges: 1);
            ImportChangeNotifier notifier = new(apiConnection, new SimulatedGlobalConfig());

            await notifier.Run();

            Assert.That(apiConnection.NotificationIdsMarkedSent, Is.EquivalentTo([natNotificationWithoutRecipientsId, kNatNotificationId]));
        }

        /// <summary>
        /// Without NAT rule change notifications, imports with NAT rule changes only are reported by the rule change notifications.
        /// </summary>
        [Test]
        public async Task Run_NatOnlyChangesWithoutNatNotifications_RuleChangeNotificationsAreSent()
        {
            ImportChangeNotifierTestApiConn apiConnection = CreateApiConnectionWithReports(
                [CreateNotification(kRuleNotificationId, NotificationLayout.HtmlInBody)], [], ruleChanges: 0, natRuleChanges: 1);
            ImportChangeNotifier notifier = new(apiConnection, new SimulatedGlobalConfig());

            await notifier.Run();

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.ChangesReportQueries, Is.EqualTo(1));
                Assert.That(apiConnection.NatChangesReportQueries, Is.EqualTo(1), "the NAT changes report replaces the empty rule changes report");
                Assert.That(apiConnection.NotificationIdsMarkedSent, Is.EqualTo(new List<int> { kRuleNotificationId }));
                Assert.That(apiConnection.SetImportsNotifiedCalls, Is.EqualTo(1));
            });
        }

        [TestCase(true, true, 1, 1, new[] { kRuleNotificationId, kNatNotificationId }, TestName = "Run_RuleAndNatChanges_SendsBothNotifications")]
        [TestCase(true, true, 1, 0, new[] { kRuleNotificationId }, TestName = "Run_NoNatChanges_SendsOnlyRuleChangeNotifications")]
        [TestCase(false, true, 1, 1, new[] { kNatNotificationId }, TestName = "Run_OnlyNatNotificationsConfigured_SendsNatChangeNotifications")]
        [TestCase(true, false, 1, 1, new[] { kRuleNotificationId }, TestName = "Run_OnlyRuleNotificationsConfigured_SendsRuleChangeNotifications")]
        public async Task Run_SendsNotificationsForChangesFound(bool ruleNotificationsConfigured, bool natNotificationsConfigured, int ruleChanges,
            int natRuleChanges, int[] expectedNotificationIds)
        {
            ImportChangeNotifierTestApiConn apiConnection = CreateApiConnectionWithReports(
                ruleNotificationsConfigured ? [CreateNotification(kRuleNotificationId, NotificationLayout.HtmlInBody)] : [],
                natNotificationsConfigured ? [CreateNotification(kNatNotificationId, NotificationLayout.HtmlInBody)] : [],
                ruleChanges, natRuleChanges);
            ImportChangeNotifier notifier = new(apiConnection, new SimulatedGlobalConfig());

            await notifier.Run();

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.NotificationIdsMarkedSent, Is.EqualTo(expectedNotificationIds));
                Assert.That(apiConnection.SetImportsNotifiedCalls, Is.EqualTo(1));
            });
        }

        /// <summary>
        /// If the reports cannot be generated, NAT rule changes cannot be ruled out: both notifications are sent without report.
        /// </summary>
        [Test]
        public async Task Run_ReportGenerationFails_SendsNotificationsWithoutReport()
        {
            ImportChangeNotifierTestApiConn apiConnection = new()
            {
                ImportsToNotify = [CreateImport(kImportInPeriod, kReportManagementId, kReportManagementName, new DateTime(2026, 7, 14, 8, 0, 0, DateTimeKind.Utc), 1)],
                Notifications = [CreateNotification(kRuleNotificationId, NotificationLayout.SimpleText)],
                NatNotifications = [CreateNotification(kNatNotificationId, NotificationLayout.SimpleText)],
                OnDevicesQuery = () => throw new InvalidOperationException("Device query failed.")
            };
            ImportChangeNotifier notifier = new(apiConnection, new SimulatedGlobalConfig());

            await notifier.Run();

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.DevicesQueryCalls, Is.EqualTo(2), "generation of both reports is attempted");
                Assert.That(apiConnection.NotificationIdsMarkedSent, Is.EqualTo(new List<int> { kRuleNotificationId, kNatNotificationId }));
                Assert.That(apiConnection.SetImportsNotifiedCalls, Is.EqualTo(1));
            });
        }

        /// <summary>
        /// A timeout of the rule changes report query must not let a mixed import look like an import with NAT rule
        /// changes only, which would suppress the rule change notifications.
        /// </summary>
        [Test]
        public async Task Run_ChangesReportQueryTimesOut_SendsBothNotifications()
        {
            ImportChangeNotifierTestApiConn apiConnection = new()
            {
                ImportsToNotify = [CreateImport(kImportInPeriod, kReportManagementId, kReportManagementName, new DateTime(2026, 7, 14, 8, 0, 0, DateTimeKind.Utc), 1)],
                Notifications = [CreateNotification(kRuleNotificationId, NotificationLayout.HtmlInBody)],
                NatNotifications = [CreateNotification(kNatNotificationId, NotificationLayout.HtmlInBody)],
                Managements = [new ManagementSelect { Id = kReportManagementId, Name = kReportManagementName }],
                RuleChangesInChangesReport = 1,
                RuleChangesInNatChangesReport = 1,
                ChangesReportQueryTimesOut = true
            };
            ImportChangeNotifier notifier = new(apiConnection, new SimulatedGlobalConfig());

            await notifier.Run();

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.ChangesReportQueries, Is.EqualTo(1));
                Assert.That(apiConnection.NotificationIdsMarkedSent, Is.EqualTo(new List<int> { kRuleNotificationId, kNatNotificationId }));
                Assert.That(apiConnection.SetImportsNotifiedCalls, Is.EqualTo(1));
            });
        }

        [Test]
        public async Task SendNotifications_WithoutNotifications_DoesNotUpdateLastSent()
        {
            ImportChangeNotifierTestApiConn apiConnection = new();
            SimulatedGlobalConfig globalConfig = new();
            NotificationService notificationService = await NotificationService.CreateAsync(NotificationClient.ImportChange, globalConfig, apiConnection);

            await InvokePrivateStatic<Task>("SendNotifications", notificationService, "body", null);

            Assert.That(apiConnection.UpdateNotificationsLastSentCalls, Is.EqualTo(0));
        }

        [Test]
        public void Dispose_CanBeCalledTwice_AndStopsFurtherRuns()
        {
            ImportChangeNotifier notifier = new(new ImportChangeNotifierTestApiConn(), new SimulatedGlobalConfig());

            notifier.Dispose();

            Assert.Multiple(() =>
            {
                Assert.DoesNotThrow(notifier.Dispose);
                Assert.ThrowsAsync<ObjectDisposedException>(async () => await notifier.Run());
            });
        }

        [Test]
        public void MissingChangeArrays_CountAsNoChanges()
        {
            ImportChangeNotifier notifier = new(new ImportChangeNotifierTestApiConn(), new SimulatedGlobalConfig());
            ReportChanges reportWithoutArrays = CreateNatChangesReport(new ManagementReport { Id = 1, RuleChanges = null, ObjectChanges = null, ServiceChanges = null, UserChanges = null });
            ReportChanges objectChangesOnly = CreateNatChangesReport(new ManagementReport { Id = 2, Name = "Alpha", RuleChanges = null, ObjectChanges = [new ObjectChange()] });

            Assert.Multiple(() =>
            {
                Assert.That(InvokePrivateStatic<bool>("HasNatChangesToNotify", reportWithoutArrays), Is.False);
                Assert.That(InvokePrivate<string>(notifier, "CreateNatChangesBody", reportWithoutArrays), Is.Empty);
                Assert.That(InvokePrivate<string>(notifier, "CreateNatChangesBody", objectChangesOnly),
                    Is.EqualTo($"Alpha (id=2): 0 {GlobalConst.kUndefinedText}, 1 {GlobalConst.kUndefinedText}"));
            });
        }

        private static ImportChangeNotifierTestApiConn CreateApiConnectionWithReports(List<FwoNotification> ruleNotifications,
            List<FwoNotification> natNotifications, int ruleChanges, int natRuleChanges)
        {
            return new()
            {
                ImportsToNotify = [CreateImport(kImportInPeriod, kReportManagementId, kReportManagementName, new DateTime(2026, 7, 14, 8, 0, 0, DateTimeKind.Utc), 1)],
                Notifications = ruleNotifications,
                NatNotifications = natNotifications,
                Managements = [new ManagementSelect { Id = kReportManagementId, Name = kReportManagementName }],
                RuleChangesInChangesReport = ruleChanges,
                RuleChangesInNatChangesReport = natRuleChanges
            };
        }

        private static FwoNotification CreateNotification(int id, NotificationLayout layout)
        {
            return new FwoNotification { Id = id, Layout = layout, EmailSubject = $"notification {id}" };
        }

        /// <summary>
        /// Creates a notification that resolves a recipient and is only logged, so that no email is sent in the test.
        /// </summary>
        private static FwoNotification CreateLogOnlyNotificationWithRecipient(int id)
        {
            FwoNotification notification = CreateNotification(id, NotificationLayout.SimpleText);
            notification.RecipientTo = EmailRecipientOption.OtherAddresses;
            notification.EmailAddressTo = $"notification-{id}@example.com";
            notification.Logging = NotificationLoggingMode.LogOnly;
            return notification;
        }

        [Test]
        public async Task Run_LoadsNatChangeNotificationsSeparately()
        {
            ImportChangeNotifierTestApiConn apiConnection = new()
            {
                ImportsToNotify = [CreateImport(11L, 1, "mgmt-a", new DateTime(2026, 7, 14, 8, 0, 0, DateTimeKind.Utc), 3)]
            };
            ImportChangeNotifier notifier = new(apiConnection, new SimulatedGlobalConfig());

            await notifier.Run();

            Assert.That(apiConnection.RequestedNotificationClients, Is.EqualTo(kExpectedNotificationClients));
            Assert.That(apiConnection.SetImportsNotifiedCalls, Is.EqualTo(0));
        }

        private static ReportChanges CreateNatChangesReport(params ManagementReport[] managements)
        {
            ReportData reportData = new();
            reportData.ManagementData.AddRange(managements);
            return new ReportChanges(new DynGraphqlQuery(""), new SimulatedUserConfig(), ReportType.NatChanges, new TimeFilter(), false)
            {
                ReportData = reportData
            };
        }

        private static T InvokePrivateStatic<T>(string methodName, params object?[] parameters)
        {
            MethodInfo method = typeof(ImportChangeNotifier).GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Static)
                ?? throw new InvalidOperationException($"{methodName} not found.");
            return (T)method.Invoke(null, parameters)!;
        }

        [Test]
        public async Task SetImportsNotified_SwallowsErrors()
        {
            SimulatedGlobalConfig globalConfig = new();
            ImportChangeNotifierTestApiConn apiConnection = new()
            {
                ThrowOnSetImportsNotified = true
            };
            ImportChangeNotifier notifier = new(apiConnection, globalConfig);
            SetPrivateField(notifier, "importsToNotify", CreateImportList(
                CreateImport(51L, 2, "Alpha", new DateTime(2026, 7, 14, 12, 0, 0, DateTimeKind.Utc), 4)));

            await InvokePrivate(notifier, "SetImportsNotified");

            Assert.That(apiConnection.SetImportsNotifiedCalls, Is.EqualTo(1));
        }

        private static object CreateImport(long controlId, int mgmtId, string mgmtName, DateTime stopTime, int relevantChanges)
        {
            Type importType = typeof(ImportChangeNotifier).GetNestedType("ImportToNotify", BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("ImportToNotify type not found.");
            Type importManagementType = typeof(ImportChangeNotifier).GetNestedType("ImportManagement", BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("ImportManagement type not found.");

            object mgmt = Activator.CreateInstance(importManagementType)
                ?? throw new InvalidOperationException("Could not create import management.");
            importManagementType.GetProperty("MgmtName", BindingFlags.Public | BindingFlags.Instance)!
                .SetValue(mgmt, mgmtName);

            object import = Activator.CreateInstance(importType)
                ?? throw new InvalidOperationException("Could not create import.");
            importType.GetProperty("ControlId", BindingFlags.Public | BindingFlags.Instance)!.SetValue(import, controlId);
            importType.GetProperty("MgmtId", BindingFlags.Public | BindingFlags.Instance)!.SetValue(import, mgmtId);
            importType.GetProperty("Mgmt", BindingFlags.Public | BindingFlags.Instance)!.SetValue(import, mgmt);
            importType.GetProperty("StopTime", BindingFlags.Public | BindingFlags.Instance)!.SetValue(import, stopTime);
            importType.GetProperty("RelevantChanges", BindingFlags.Public | BindingFlags.Instance)!.SetValue(import, relevantChanges);
            return import;
        }

        private static object CreateImportList(params object[] imports)
        {
            Type importType = typeof(ImportChangeNotifier).GetNestedType("ImportToNotify", BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("ImportToNotify type not found.");
            Type listType = typeof(List<>).MakeGenericType(importType);
            object list = Activator.CreateInstance(listType)
                ?? throw new InvalidOperationException("Could not create import list.");

            System.Collections.IList typedList = (System.Collections.IList)list;
            foreach (object import in imports)
            {
                typedList.Add(import);
            }
            return list;
        }

        private static T InvokePrivate<T>(object instance, string methodName, params object?[] parameters)
        {
            MethodInfo method = instance.GetType().GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new InvalidOperationException($"{methodName} not found.");
            return (T)method.Invoke(instance, parameters)!;
        }

        private static async Task InvokePrivate(object instance, string methodName, params object?[] parameters)
        {
            MethodInfo method = instance.GetType().GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new InvalidOperationException($"{methodName} not found.");
            await (Task)method.Invoke(instance, parameters)!;
        }

        private static async Task<T> InvokePrivateAsync<T>(object instance, string methodName, params object?[] parameters)
        {
            MethodInfo method = instance.GetType().GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new InvalidOperationException($"{methodName} not found.");
            return await (Task<T>)method.Invoke(instance, parameters)!;
        }

        private static T GetPrivateField<T>(object instance, string fieldName)
        {
            FieldInfo field = instance.GetType().GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new InvalidOperationException($"{fieldName} not found.");
            return (T)field.GetValue(instance)!;
        }

        private static void SetPrivateField(object instance, string fieldName, object value)
        {
            FieldInfo field = instance.GetType().GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new InvalidOperationException($"{fieldName} not found.");
            field.SetValue(instance, value);
        }

        private sealed class ImportChangeNotifierTestApiConn : SimulatedApiConnection
        {
            public List<object> ImportsToNotify { get; init; } = [];
            public List<FwoNotification> Notifications { get; init; } = [];
            public List<ManagementSelect> Managements { get; init; } = [];
            public bool ThrowOnImportQuery { get; init; }
            public bool ThrowOnSetImportsNotified { get; init; }
            public Action? OnNotificationQuery { get; init; }
            public Action? OnDevicesQuery { get; init; }
            public string? LastQuery { get; private set; }
            public object? LastVariables { get; private set; }
            public int LdapQueryCalls { get; private set; }
            public int NotificationQueryCalls { get; private set; }
            public List<string> RequestedNotificationClients { get; } = [];
            public int SetImportsNotifiedCalls { get; private set; }
            public List<FwoNotification> NatNotifications { get; init; } = [];
            public int ImportQueryCalls { get; private set; }
            public int DevicesQueryCalls { get; private set; }
            public int UpdateNotificationsLastSentCalls { get; private set; }
            public int RuleChangesInChangesReport { get; init; }
            public int RuleChangesInNatChangesReport { get; init; }
            public bool ChangesReportQueryTimesOut { get; init; }
            public int ChangesReportQueries { get; private set; }
            public int NatChangesReportQueries { get; private set; }
            public List<int> NotificationIdsMarkedSent { get; } = [];
            public List<int> LoggedNotificationIds { get; } = [];
            public int? FailingNotificationLogId { get; set; }

            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, FWO.Api.Client.QueryChunkingOptions? chunkingOptions = null)
            {
                LastQuery = query;
                LastVariables = variables;

                if (TryAnswerReportQuery(query, out object? reportResponse))
                {
                    return Task.FromResult((QueryResponseType)reportResponse!);
                }

                if (TryAnswerRecipientQuery(query, out object? recipientResponse))
                {
                    return Task.FromResult((QueryResponseType)recipientResponse!);
                }

                if (query == ReportQueries.getImportsToNotifyForAnyChanges || query == ReportQueries.getImportsToNotifyForRuleChanges)
                {
                    ++ImportQueryCalls;
                    if (ThrowOnImportQuery)
                    {
                        throw new InvalidOperationException("Import query failed.");
                    }

                    return Task.FromResult((QueryResponseType)CreateImportResponse());
                }

                if (query == NotificationQueries.getNotifications)
                {
                    ++NotificationQueryCalls;
                    string client = variables?.GetType().GetProperty("client")?.GetValue(variables)?.ToString() ?? "";
                    RequestedNotificationClients.Add(client);
                    OnNotificationQuery?.Invoke();
                    List<FwoNotification> notifications = client == nameof(NotificationClient.ImportNatChange) ? NatNotifications : Notifications;
                    return Task.FromResult((QueryResponseType)(object)notifications.ToList());
                }

                if (query == AuthQueries.getLdapConnections)
                {
                    ++LdapQueryCalls;
                    return Task.FromResult((QueryResponseType)(object)new List<Ldap>());
                }

                if (query == NotificationQueries.insertNotificationLog)
                {
                    List<NotificationLogInsertEntry> entries = (List<NotificationLogInsertEntry>)variables!.GetType().GetProperty("entries")!.GetValue(variables)!;
                    if (entries.Any(entry => entry.NotificationId == FailingNotificationLogId))
                    {
                        // fails like an attachment that cannot be built: before the notification has a delivery result
                        throw new InvalidOperationException("Notification preparation failed.");
                    }
                    LoggedNotificationIds.AddRange(entries.Select(entry => entry.NotificationId));
                    return Task.FromResult((QueryResponseType)(object)new ReturnIdWrapper { ReturnIds = [new ReturnId { Id = LoggedNotificationIds.Count }] });
                }

                if (query == NotificationQueries.updateNotificationLog)
                {
                    return Task.FromResult((QueryResponseType)(object)new ReturnId { AffectedRows = 1 });
                }

                if (query == NotificationQueries.updateNotificationsLastSent)
                {
                    ++UpdateNotificationsLastSentCalls;
                    NotificationIdsMarkedSent.AddRange(ExtractIds(variables));
                    return Task.FromResult((QueryResponseType)(object)new ReturnId { AffectedRows = 0 });
                }

                if (query == ConfigQueries.getConfigItemsByUser)
                {
                    return Task.FromResult((QueryResponseType)(object)Array.Empty<ConfigItem>());
                }

                if (query == DeviceQueries.getDevicesByManagementOrSuperMgm)
                {
                    ++DevicesQueryCalls;
                    OnDevicesQuery?.Invoke();
                    return Task.FromResult((QueryResponseType)(object)Managements.Select(CloneManagement).ToList());
                }

                if (query == ReportQueries.setImportsNotified)
                {
                    ++SetImportsNotifiedCalls;
                    if (ThrowOnSetImportsNotified)
                    {
                        throw new InvalidOperationException("SetImportsNotified failed.");
                    }

                    return Task.FromResult((QueryResponseType)(object)new ReturnId { AffectedRows = ExtractIds(variables).Count });
                }

                throw new NotImplementedException();
            }

            /// <summary>
            /// Answers the queries of the changes and NAT changes report generation: one import before and one within the
            /// report period of the management, and the configured number of rule changes between them.
            /// </summary>
            private bool TryAnswerReportQuery(string query, out object? response)
            {
                response = null;
                if (query == ReportQueries.getRelevantImportIdsAtTime)
                {
                    ManagementReport management = new() { Id = kReportManagementId, Name = kReportManagementName };
                    management.Import.ImportAggregate.ImportAggregateMax.RelevantImportId = kImportBeforePeriod;
                    response = new List<ManagementReport> { management };
                }
                else if (query == ReportQueries.getRelevantImportIdsInTimeRange)
                {
                    response = new List<ManagementReport> { new() { Id = kReportManagementId, ImportControls = [new ImportControl { ControlId = kImportInPeriod }] } };
                }
                else if (query.Contains("query changeReport("))
                {
                    bool natChanges = query.Contains("natRule");
                    int ruleChanges = natChanges ? RuleChangesInNatChangesReport : RuleChangesInChangesReport;
                    _ = natChanges ? ++NatChangesReportQueries : ++ChangesReportQueries;
                    if (!natChanges && ChangesReportQueryTimesOut)
                    {
                        throw new TaskCanceledException("The changes report query timed out.");
                    }
                    response = new List<ManagementReport>
                    {
                        new()
                        {
                            Id = kReportManagementId,
                            Name = kReportManagementName,
                            RuleChanges = [.. Enumerable.Range(0, ruleChanges).Select(index => new RuleChange { ChangeAction = 'I', NewRule = new Rule { Id = index + 1 } })]
                        }
                    };
                }
                return response != null;
            }

            /// <summary>
            /// Answers the queries of the recipient resolution with no recipients, so that no email is sent.
            /// </summary>
            private static bool TryAnswerRecipientQuery(string query, out object? response)
            {
                response = null;
                if (query == OwnerQueries.getOwnerResponsibleTypes)
                {
                    response = new List<OwnerResponsibleType>();
                }
                else if (query == AuthQueries.getUserEmails)
                {
                    response = new List<UiUser>();
                }
                return response != null;
            }

            private object CreateImportResponse()
            {
                return ImportChangeNotifierTest.CreateImportList(ImportsToNotify.ToArray());
            }

            private static ManagementSelect CloneManagement(ManagementSelect management)
            {
                return new()
                {
                    Id = management.Id,
                    Name = management.Name,
                    Uid = management.Uid,
                    IsSuperManager = management.IsSuperManager,
                    subManagers = management.subManagers.Select(CloneManagement).ToList(),
                    Devices = management.Devices.Select(device => new DeviceSelect(device)).ToList()
                };
            }

            private static List<int> ExtractIds(object? variables)
            {
                if (variables == null)
                {
                    return [];
                }

                PropertyInfo? idsProperty = variables.GetType().GetProperty("ids", BindingFlags.Public | BindingFlags.Instance);
                if (idsProperty?.GetValue(variables) is IEnumerable<long> longIds)
                {
                    return longIds.Select(id => (int)id).ToList();
                }

                if (idsProperty?.GetValue(variables) is IEnumerable<int> intIds)
                {
                    return intIds.ToList();
                }

                return [];
            }
        }
    }
}
