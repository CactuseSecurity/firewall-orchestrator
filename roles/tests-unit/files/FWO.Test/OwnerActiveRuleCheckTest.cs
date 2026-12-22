using FWO.Api.Client.Queries;
using FWO.Api.Client;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Middleware.Server;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    public class OwnerActiveRuleCheckTest
    {
        [Test]
        public async Task CheckActiveRulesSync_ReturnsZero_WhenOwnerIdIsInvalid()
        {
            OwnerActiveRuleCheckApiConn apiConnection = new();
            OwnerActiveRuleCheck service = new(apiConnection, new GlobalConfig());

            int sentNotifications = await service.CheckActiveRulesSync(new FwoOwner { Id = 0, Name = "Owner A", ExtAppId = "APP-0" });

            Assert.That(sentNotifications, Is.EqualTo(0));
            Assert.That(apiConnection.ActiveRuleQueryCalls, Is.EqualTo(0));
        }

        [Test]
        public async Task CheckActiveRulesSync_ReturnsZero_WhenNoActiveRulesExist()
        {
            OwnerActiveRuleCheckApiConn apiConnection = new();
            OwnerActiveRuleCheck service = new(apiConnection, new GlobalConfig());

            int sentNotifications = await service.CheckActiveRulesSync(new FwoOwner { Id = 7, Name = "Owner A", ExtAppId = "APP-7" });

            Assert.That(sentNotifications, Is.EqualTo(0));
            Assert.That(apiConnection.ActiveRuleQueryCalls, Is.EqualTo(1));
        }

        [Test]
        public async Task CheckActiveRules_ReturnsZero_WhenOwnerHasNoDecommDate()
        {
            OwnerActiveRuleCheckApiConn apiConnection = new();
            apiConnection.Owners =
            [
                new FwoOwner { Id = 7, Name = "Owner A", ExtAppId = "APP-7" }
            ];
            OwnerActiveRuleCheck service = new(apiConnection, new GlobalConfig());

            int sentNotifications = await service.CheckActiveRulesByScheduler();

            Assert.That(sentNotifications, Is.EqualTo(0));
            Assert.That(apiConnection.OwnerQueryCalls, Is.EqualTo(1));
            Assert.That(apiConnection.ActiveRuleQueryCalls, Is.EqualTo(0));
        }

        [Test]
        public async Task CheckActiveRules_ReturnsZero_WhenNoActiveRulesExist()
        {
            OwnerActiveRuleCheckApiConn apiConnection = new();
            apiConnection.Owners =
            [
                new FwoOwner { Id = 7, Name = "Owner A", ExtAppId = "APP-7", DecommDate = DateTime.Now.AddDays(-2) }
            ];
            OwnerActiveRuleCheck service = new(apiConnection, new GlobalConfig());

            int sentNotifications = await service.CheckActiveRulesByScheduler();

            Assert.That(sentNotifications, Is.EqualTo(0));
            Assert.That(apiConnection.OwnerQueryCalls, Is.EqualTo(1));
            Assert.That(apiConnection.ActiveRuleQueryCalls, Is.EqualTo(1));
        }

        [Test]
        public async Task CheckActiveRules_ReturnsZero_WhenOwnersAreLoadedForDailyCheck()
        {
            OwnerActiveRuleCheckApiConn apiConnection = new();
            apiConnection.Owners =
            [
                new FwoOwner { Id = 7, Name = "Owner A", ExtAppId = "APP-7", DecommDate = DateTime.Now.AddDays(-2) },
                new FwoOwner { Id = 8, Name = "Owner B", ExtAppId = "APP-8" }
            ];
            OwnerActiveRuleCheck service = new(apiConnection, new GlobalConfig());

            int sentNotifications = await service.CheckActiveRulesByScheduler();

            Assert.That(sentNotifications, Is.EqualTo(0));
            Assert.That(apiConnection.OwnerQueryCalls, Is.EqualTo(1));
            Assert.That(apiConnection.ActiveRuleQueryCalls, Is.EqualTo(1));
        }

        [Test]
        public async Task CheckActiveRulesSync_ProcessesTextAndHtmlNotificationsForActiveRules()
        {
            OwnerActiveRuleCheckApiConn apiConnection = new();
            apiConnection.ActiveRulesByOwnerId[7] = [new Rule { Uid = "rule-1", Name = "Rule A", DeviceName = "Device A" }];
            apiConnection.Notifications =
            [
                CreateNotification(1, NotificationDeadline.None, NotificationLayout.SimpleText),
                CreateNotification(2, NotificationDeadline.None, NotificationLayout.HtmlInBody),
                CreateNotification(3, NotificationDeadline.DecommissionDate, NotificationLayout.SimpleText)
            ];
            OwnerActiveRuleCheck service = new(apiConnection, new GlobalConfig { OwnerActiveRuleEmailBody = "Active rules" });

            int sent = await service.CheckActiveRulesSync(new FwoOwner { Id = 7, Name = "Owner A", ExtAppId = "APP-7" });

            Assert.That(sent, Is.Zero);
            Assert.That(apiConnection.LoggedNotifications, Is.EqualTo(2));
            Assert.That(apiConnection.UpdatedNotificationCount, Is.EqualTo(2));
        }

        [Test]
        public async Task CheckActiveRulesByScheduler_ProcessesDueNotification()
        {
            GlobalConfig globalConfig = new() { OwnerActiveRuleEmailBody = "Active rules" };
            // the check takes the day in the installation zone, not in the zone of the machine running the test
            DateTime installationToday = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, globalConfig.InstallationZone()).Date;
            OwnerActiveRuleCheckApiConn apiConnection = new()
            {
                Owners = [new FwoOwner { Id = 7, Name = "Owner A", ExtAppId = "APP-7", DecommDate = installationToday.AddDays(1) }],
                Notifications = [CreateNotification(4, NotificationDeadline.DecommissionDate, NotificationLayout.SimpleText)]
            };
            apiConnection.ActiveRulesByOwnerId[7] = [new Rule { Uid = "rule-1", Name = "Rule A", DeviceName = "Device A" }];
            OwnerActiveRuleCheck service = new(apiConnection, globalConfig);

            int sent = await service.CheckActiveRulesByScheduler();

            Assert.That(sent, Is.Zero);
            Assert.That(apiConnection.ActiveRuleQueryCalls, Is.EqualTo(1));
            Assert.That(apiConnection.UpdatedNotificationCount, Is.EqualTo(1));
        }

        private static FwoNotification CreateNotification(int id, NotificationDeadline deadline, NotificationLayout layout) => new()
        {
            Id = id,
            Active = true,
            NotificationClient = NotificationClient.AppDecomm,
            Deadline = deadline,
            Layout = layout,
            Logging = NotificationLoggingMode.LogOnly,
            RecipientTo = EmailRecipientOption.OtherAddresses,
            EmailAddressTo = "owner@example.test",
            EmailSubject = "decommission",
            EmailBody = "body",
            IntervalBeforeDeadline = SchedulerInterval.Days,
            OffsetBeforeDeadline = 1
        };

        [Test]
        public void ExtractChangeId_ReturnsField2_ForValidJson()
        {
            string changeId = InvokeExtractChangeId("{\"field-2\":\"CHG-123\",\"ChangeID\":\"fallback\"}");

            Assert.That(changeId, Is.EqualTo("CHG-123"));
        }

        [Test]
        public void ExtractChangeId_ReturnsDefaultChangeIdFallback()
        {
            string changeId = InvokeExtractChangeId("{\"ChangeID\":\"CHG-456\"}");

            Assert.That(changeId, Is.EqualTo("CHG-456"));
        }

        [Test]
        public void ExtractChangeId_ReturnsConfiguredFallback_ForSingleQuotedPayload()
        {
            string changeId = InvokeExtractChangeId(
                "{'Datum-Regelpruefung':'2026-03-19'}",
                "[\"field-2\",\"Datum-Regelpruefung\"]");

            Assert.That(changeId, Is.EqualTo("2026-03-19"));
        }

        [Test]
        public void ExtractChangeId_ReturnsEmpty_ForMalformedPayload()
        {
            string changeId = InvokeExtractChangeId("{'field-2':");

            Assert.That(changeId, Is.Empty);
        }

        private static string InvokeExtractChangeId(
            string customFields,
            string changeIdKeys = GlobalConst.kDefaultChangeIdKeys)
        {
            GlobalConfig globalConfig = new() { CustomFieldChangeIdKey = changeIdKeys };
            RuleNotificationBodyHarness harness = new(globalConfig);
            return harness.ExtractChangeIdForTest(new Rule { CustomFields = customFields });
        }

        private sealed class RuleNotificationBodyHarness(GlobalConfig globalConfig) : RuleNotificationBodyBase(globalConfig)
        {
            public string ExtractChangeIdForTest(Rule rule)
            {
                return ExtractChangeId(rule);
            }
        }

        private sealed class OwnerActiveRuleCheckApiConn : SimulatedApiConnection
        {
            public int ActiveRuleQueryCalls { get; private set; }
            public int OwnerQueryCalls { get; private set; }
            public int LoggedNotifications { get; private set; }
            public int UpdatedNotificationCount { get; private set; }

            public Dictionary<int, List<Rule>> ActiveRulesByOwnerId { get; } = [];
            public List<FwoOwner> Owners { get; set; } = [];
            public List<FwoNotification> Notifications { get; set; } = [];

            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, FWO.Api.Client.QueryChunkingOptions? chunkingOptions = null)
            {
                if (query == OwnerQueries.getOwners)
                {
                    ++OwnerQueryCalls;
                    return Task.FromResult((QueryResponseType)(object)Owners);
                }

                if (query == RuleQueries.getActiveRulesByOwner)
                {
                    ++ActiveRuleQueryCalls;
                    int ownerId = GetOwnerId(variables);
                    List<Rule> result = ActiveRulesByOwnerId.TryGetValue(ownerId, out List<Rule>? activeRules)
                        ? activeRules
                        : [];
                    return Task.FromResult((QueryResponseType)(object)result);
                }

                if (query == NotificationQueries.getNotifications)
                {
                    return Task.FromResult((QueryResponseType)(object)Notifications);
                }
                if (query == AuthQueries.getLdapConnections)
                {
                    return Task.FromResult((QueryResponseType)(object)new List<Ldap>());
                }
                if (query == OwnerQueries.getOwnerResponsibleTypes)
                {
                    return Task.FromResult((QueryResponseType)(object)new List<OwnerResponsibleType>());
                }
                if (query == AuthQueries.getUserEmails)
                {
                    return Task.FromResult((QueryResponseType)(object)new List<UiUser>());
                }
                if (query == NotificationQueries.insertNotificationLog)
                {
                    ++LoggedNotifications;
                    return Task.FromResult((QueryResponseType)(object)new ReturnIdWrapper { ReturnIds = [new ReturnId { Id = LoggedNotifications }] });
                }
                if (query == NotificationQueries.updateNotificationLog)
                {
                    return Task.FromResult((QueryResponseType)(object)new ReturnId { AffectedRows = 1 });
                }
                if (query == NotificationQueries.updateNotificationsLastSent)
                {
                    object? ids = variables?.GetType().GetProperty("ids")?.GetValue(variables);
                    UpdatedNotificationCount = ids is System.Collections.ICollection collection ? collection.Count : 0;
                    return Task.FromResult((QueryResponseType)(object)new ReturnId { AffectedRows = UpdatedNotificationCount });
                }

                throw new NotImplementedException($"Query not implemented in owner active rule check test api: {query}");
            }

            private static int GetOwnerId(object? variables)
            {
                if (variables == null)
                {
                    return 0;
                }

                var property = variables.GetType().GetProperty("ownerId");
                object? value = property?.GetValue(variables);
                return value is int ownerId ? ownerId : 0;
            }
        }
    }
}
