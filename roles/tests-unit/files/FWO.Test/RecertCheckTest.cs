using System.Reflection;
using System.Text.Json;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Config.Api.Data;
using FWO.Config.File;
using FWO.Data;
using FWO.Data.Generic;
using FWO.Data.Report;
using FWO.Data.Workflow;
using FWO.Middleware.Server;
using FWO.Middleware.Server.Services;
using FWO.Test.Helpers;
using FWO.Report;
using Microsoft.IdentityModel.Tokens;
using NUnit.Framework;
using System.Security.Cryptography;

namespace FWO.Test
{
    [TestFixture]
    internal class RecertCheckTest
    {
        private static readonly string kUpcomingText = "upcoming for " + Placeholder.APPNAME;
        private static readonly string kOverdueText = "overdue for " + Placeholder.APPNAME;
        private static readonly string[] kExpectedQueries =
        [
            OwnerQueries.getOwners
        ];
        internal static readonly string[] kExpectedRecertRuleUids = ["A"];

        [Test]
        public async Task CheckRecertifications_ReturnsZeroWhenInternalGroupsAreMissing()
        {
            RecertCheckApiConnection apiConnection = new()
            {
                Owners =
                [
                    new FwoOwner { Id = 1, Name = "Owner A", RecertActive = true }
                ]
            };
            RecertCheck recertCheck = CreateRecertCheck(apiConnection, CreateGlobalConfig());

            int emailsSent = await recertCheck.CheckRecertifications();

            Assert.Multiple(() =>
            {
                Assert.That(emailsSent, Is.Zero);
                Assert.That(apiConnection.Queries, Is.SupersetOf(kExpectedQueries));
            });
        }

        [Test]
        public async Task CheckRecertifications_ReturnsZeroWhenOwnerLoadingThrows()
        {
            RecertCheckApiConnection apiConnection = new()
            {
                ThrowOnOwners = true
            };
            RecertCheck recertCheck = CreateRecertCheck(apiConnection, CreateGlobalConfig());

            int emailsSent = await recertCheck.CheckRecertifications();

            Assert.Multiple(() =>
            {
                Assert.That(emailsSent, Is.Zero);
                Assert.That(apiConnection.Queries, Has.Count.EqualTo(1));
                Assert.That(apiConnection.Queries[0], Is.EqualTo(OwnerQueries.getOwners));
            });
        }

        [Test]
        public async Task CheckRecertifications_DoesNotCountButMarksLogOnlyNotificationAsProcessed()
        {
            RecertCheckApiConnection apiConnection = new()
            {
                Owners =
                [
                    new FwoOwner
                    {
                        Id = 1,
                        Name = "Owner A",
                        RecertActive = true,
                        LastRecertCheck = DateTime.Today.AddDays(-8),
                        NextRecertDate = DateTime.Today.AddDays(-1)
                    }
                ],
                Notifications =
                [
                    new FwoNotification
                    {
                        Id = 7,
                        NotificationClient = NotificationClient.Recertification,
                        Deadline = NotificationDeadline.None,
                        Logging = NotificationLoggingMode.LogOnly,
                        RecipientTo = EmailRecipientOption.OtherAddresses,
                        EmailAddressTo = "owner@example.test",
                        EmailSubject = "recertification",
                        EmailBody = "body"
                    }
                ]
            };

            RecertCheck recertCheck = CreateRecertCheck(apiConnection, CreateGlobalConfig());

            int emailsSent = await recertCheck.CheckRecertifications();

            Assert.Multiple(() =>
            {
                Assert.That(emailsSent, Is.Zero);
                Assert.That(apiConnection.LastUpdatedNotificationIdCount, Is.EqualTo(1));
                Assert.That(apiConnection.UpdatedOwnerIds, Is.Empty);
                Assert.That(apiConnection.Queries, Does.Contain(NotificationQueries.getNotifications));
            });
        }

        [Test]
        public async Task CheckRecertifications_CanceledAfterFirstOwner_UpdatesLastSentOfProcessedNotificationsAndRethrows()
        {
            using CancellationTokenSource cancellationTokenSource = new();
            RecertCheckApiConnection apiConnection = new()
            {
                Owners =
                [
                    CreateDueOwner(1, "Owner A"),
                    CreateDueOwner(2, "Owner B")
                ],
                Notifications = [CreateLogOnlyRecertNotification()],
                OnNotificationLogged = cancellationTokenSource.Cancel
            };
            RecertCheck recertCheck = CreateRecertCheck(apiConnection, CreateGlobalConfig());

            await Assert.ThrowsAsync<OperationCanceledException>(async () => await recertCheck.CheckRecertifications(cancellationTokenSource.Token));

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.Queries.Count(query => query == NotificationQueries.insertNotificationLog), Is.EqualTo(1),
                    "the second owner is not checked after the cancellation");
                Assert.That(apiConnection.LastUpdatedNotificationIdCount, Is.EqualTo(1),
                    "the notification processed for the first owner is not repeated on the next run");
            });
        }

        [Test]
        public async Task InitEnv_LoadsGlobalParamsAndQueryData()
        {
            RecertCheckApiConnection apiConnection = new()
            {
                Owners =
                [
                    new FwoOwner { Id = 7, Name = "Owner B" }
                ]
            };
            GlobalConfig globalConfig = CreateGlobalConfig();
            RecertCheck recertCheck = CreateRecertCheck(apiConnection, globalConfig);

            await InvokePrivateTask(recertCheck, "InitEnv");

            RecertCheckParams? loadedParams = GetPrivateField<RecertCheckParams?>(recertCheck, "globCheckParams");
            List<FwoOwner> owners = GetPrivateField<List<FwoOwner>>(recertCheck, "owners");

            Assert.Multiple(() =>
            {
                Assert.That(loadedParams, Is.Not.Null);
                Assert.That(loadedParams!.RecertCheckInterval, Is.EqualTo(SchedulerInterval.Days));
                Assert.That(loadedParams.RecertCheckOffset, Is.EqualTo(7));
                Assert.That(owners, Has.Count.EqualTo(1));
            });
        }

        [Test]
        public void IsRecertCheckTime_ReturnsTrueForDueDaysAndFalseForInactiveOwners()
        {
            RecertCheck recertCheck = CreateRecertCheck(new RecertCheckApiConnection(), CreateGlobalConfig());
            SetPrivateField(recertCheck, "globCheckParams", new RecertCheckParams
            {
                RecertCheckInterval = SchedulerInterval.Days,
                RecertCheckOffset = 7
            });

            FwoOwner dueOwner = new()
            {
                RecertActive = true,
                LastRecertCheck = new DateTime(2026, 7, 13)
            };
            FwoOwner inactiveOwner = new()
            {
                RecertActive = false,
                LastRecertCheck = new DateTime(2026, 7, 13)
            };

            bool due = InvokePrivate<bool>(recertCheck, "IsRecertCheckTime", dueOwner);
            bool inactive = InvokePrivate<bool>(recertCheck, "IsRecertCheckTime", inactiveOwner);

            Assert.Multiple(() =>
            {
                Assert.That(due, Is.True);
                Assert.That(inactive, Is.False);
            });
        }

        [Test]
        public void IsRecertCheckTime_UsesOwnerSpecificParameters()
        {
            RecertCheck recertCheck = CreateRecertCheck(new RecertCheckApiConnection(), CreateGlobalConfig());
            SetPrivateField(recertCheck, "globCheckParams", new RecertCheckParams
            {
                RecertCheckInterval = SchedulerInterval.Days,
                RecertCheckOffset = 14
            });

            FwoOwner owner = new()
            {
                RecertActive = true,
                LastRecertCheck = new DateTime(2026, 7, 13),
                RecertCheckParamString = JsonSerializer.Serialize(new RecertCheckParams
                {
                    RecertCheckInterval = SchedulerInterval.Weeks,
                    RecertCheckOffset = 1,
                    RecertCheckWeekday = (int)DayOfWeek.Monday
                })
            };

            bool due = InvokePrivate<bool>(recertCheck, "IsRecertCheckTime", owner);

            Assert.That(due, Is.True);
        }

        [Test]
        public void CalcForWeeks_JumpsToConfiguredWeekday()
        {
            RecertCheckParams checkParams = new()
            {
                RecertCheckOffset = 1,
                RecertCheckWeekday = (int)DayOfWeek.Friday
            };

            DateTime nextCheck = InvokePrivate<DateTime>(typeof(RecertCheck), "CalcForWeeks", new DateTime(2026, 7, 20), checkParams);

            Assert.That(nextCheck, Is.EqualTo(new DateTime(2026, 7, 24)));
        }

        [Test]
        public void CalcForWeeks_UsesOffsetWhenWeekdayIsUnset()
        {
            RecertCheckParams checkParams = new()
            {
                RecertCheckOffset = 2
            };

            DateTime nextCheck = InvokePrivate<DateTime>(typeof(RecertCheck), "CalcForWeeks", new DateTime(2026, 7, 20), checkParams);

            Assert.That(nextCheck, Is.EqualTo(new DateTime(2026, 8, 3)));
        }

        [Test]
        public void CalcForMonths_FallsBackToNextMonthWhenConfiguredDayIsMissing()
        {
            RecertCheckParams checkParams = new()
            {
                RecertCheckOffset = 1,
                RecertCheckDayOfMonth = 31
            };

            DateTime nextCheck = InvokePrivate<DateTime>(typeof(RecertCheck), "CalcForMonths", new DateTime(2026, 1, 31), checkParams);

            Assert.That(nextCheck.Date, Is.EqualTo(new DateTime(2026, 3, 1)));
        }

        [Test]
        public void CalcForMonths_UsesOffsetWhenDayOfMonthIsUnset()
        {
            RecertCheckParams checkParams = new()
            {
                RecertCheckOffset = 3
            };

            DateTime nextCheck = InvokePrivate<DateTime>(typeof(RecertCheck), "CalcForMonths", new DateTime(2026, 1, 31), checkParams);

            Assert.That(nextCheck.Date, Is.EqualTo(new DateTime(2026, 4, 30)));
        }

        [Test]
        public void IsRecertCheckTime_ReturnsFalseForFutureDates()
        {
            RecertCheck recertCheck = CreateRecertCheck(new RecertCheckApiConnection(), CreateGlobalConfig());
            SetPrivateField(recertCheck, "globCheckParams", new RecertCheckParams
            {
                RecertCheckInterval = SchedulerInterval.Days,
                RecertCheckOffset = 30
            });

            FwoOwner owner = new()
            {
                RecertActive = true,
                LastRecertCheck = DateTime.Today
            };

            bool due = InvokePrivate<bool>(recertCheck, "IsRecertCheckTime", owner);

            Assert.That(due, Is.False);
        }

        [Test]
        public void IsRecertCheckTime_ThrowsForUnsupportedInterval()
        {
            RecertCheck recertCheck = CreateRecertCheck(new RecertCheckApiConnection(), CreateGlobalConfig());
            SetPrivateField(recertCheck, "globCheckParams", new RecertCheckParams
            {
                RecertCheckInterval = (SchedulerInterval)999,
                RecertCheckOffset = 1
            });

            FwoOwner owner = new()
            {
                RecertActive = true,
                LastRecertCheck = DateTime.Today
            };

            TargetInvocationException exception = Assert.Throws<TargetInvocationException>(() => InvokePrivate<bool>(recertCheck, "IsRecertCheckTime", owner))!;
            Assert.That(exception.InnerException, Is.TypeOf<NotSupportedException>());
        }

        [TestCase(NotificationLayout.HtmlInBody, true)]
        [TestCase(NotificationLayout.SimpleText, false)]
        [TestCase(NotificationLayout.PdfAsAttachment, false)]
        public void BuildBodies_EncodeValuesForTheNotificationLayout(NotificationLayout layout, bool encoded)
        {
            const string kPayload = "<b>x</b>\" onmouseover=\"x'";
            RecertCheck recertCheck = CreateRecertCheck(new RecertCheckApiConnection(), CreateGlobalConfig());
            FwoNotification notification = new() { Layout = layout };
            FwoOwner owner = new() { Name = kPayload, NextRecertDate = DateTime.Today.AddDays(1) };
            List<Rule> upcomingRules = [new Rule { Name = kPayload, DeviceName = kPayload, Uid = kPayload }];
            List<Rule> overdueRules = [];

            string ownerBody = InvokePrivate<string>(recertCheck, "BuildOwnerBody", notification, owner);
            string rulesBody = InvokePrivate<string>(recertCheck, "BuildRulesBody", notification, RulesOnly(upcomingRules, overdueRules), kPayload);

            string expectedValue = encoded ? System.Net.WebUtility.HtmlEncode(kPayload) : kPayload;
            Assert.Multiple(() =>
            {
                Assert.That(ownerBody, Is.EqualTo("upcoming for " + expectedValue));
                Assert.That(rulesBody.Split(expectedValue).Length - 1, Is.EqualTo(4));
            });
        }

        [TestCase(true)]
        [TestCase(false)]
        public void PrepareBodies_EncodeOwnerAndRuleValuesOnlyForHtmlBodies(bool isHtmlBody)
        {
            const string kPayload = "<b>x</b>\" onmouseover=\"x'";
            RecertCheck recertCheck = CreateRecertCheck(new RecertCheckApiConnection(), CreateGlobalConfig());
            FwoOwner owner = new() { Name = kPayload, NextRecertDate = DateTime.Today.AddDays(1) };
            List<Rule> upcomingRules = [new Rule { Name = kPayload, DeviceName = kPayload, Uid = kPayload }];
            List<Rule> overdueRules = [];

            string ownerBody = InvokePrivate<string>(recertCheck, "PrepareOwnerBody", owner, isHtmlBody);
            string rulesBody = InvokePrivate<string>(recertCheck, "PrepareRulesBody", RulesOnly(upcomingRules, overdueRules), kPayload, isHtmlBody);

            string expectedValue = isHtmlBody ? System.Net.WebUtility.HtmlEncode(kPayload) : kPayload;
            Assert.Multiple(() =>
            {
                Assert.That(ownerBody, Is.EqualTo("upcoming for " + expectedValue));
                // owner name in the text plus device name, rule name and uid of the rule line
                Assert.That(rulesBody.Split(expectedValue).Length - 1, Is.EqualTo(4));
                Assert.That(rulesBody.Contains("<b>x</b>"), Is.EqualTo(!isHtmlBody));
            });
        }

        [Test]
        public void PrepareOwnerBody_ChoosesUpcomingAndOverdueMessages()
        {
            SimulatedGlobalConfig globalConfig = CreateGlobalConfig();
            globalConfig.RecCheckEmailUpcomingText = kUpcomingText;
            globalConfig.RecCheckEmailOverdueText = kOverdueText;
            RecertCheck recertCheck = CreateRecertCheck(new RecertCheckApiConnection(), globalConfig);

            string upcoming = InvokePrivate<string>(recertCheck, "PrepareOwnerBody", new FwoOwner
            {
                Name = "Owner A",
                NextRecertDay = globalConfig.Today().AddDays(1)
            }, false);
            string overdue = InvokePrivate<string>(recertCheck, "PrepareOwnerBody", new FwoOwner
            {
                Name = "Owner B",
                NextRecertDay = globalConfig.Today().AddDays(-1)
            }, false);

            Assert.Multiple(() =>
            {
                Assert.That(upcoming, Does.Contain("Owner A"));
                Assert.That(upcoming, Does.Contain("upcoming"));
                Assert.That(overdue, Does.Contain("Owner B"));
                Assert.That(overdue, Does.Contain("overdue"));
            });
        }

        [Test]
        public void PrepareRulesBody_FormatsUpcomingAndOverdueSections()
        {
            SimulatedGlobalConfig globalConfig = CreateGlobalConfig();
            globalConfig.RecCheckEmailUpcomingText = kUpcomingText;
            globalConfig.RecCheckEmailOverdueText = kOverdueText;
            RecertCheck recertCheck = CreateRecertCheck(new RecertCheckApiConnection(), globalConfig);
            Rule upcomingRule = CreateRule("Upcoming Rule", "UID-UP", new DateTime(2026, 7, 24));
            Rule overdueRule = CreateRule("Overdue Rule", "UID-OVER", new DateTime(2026, 7, 10));

            string body = InvokePrivate<string>(recertCheck, "PrepareRulesBody", RulesOnly([upcomingRule], [overdueRule]), "Owner A", false);

            Assert.Multiple(() =>
            {
                Assert.That(body, Does.Contain("Owner A"));
                Assert.That(body, Does.Contain("upcoming"));
                Assert.That(body, Does.Contain("overdue"));
                Assert.That(body, Does.Contain("Upcoming Rule"));
                Assert.That(body, Does.Contain("Overdue Rule"));
                Assert.That(body, Does.Contain("UID-UP"));
                Assert.That(body, Does.Contain("UID-OVER"));
            });
        }

        [TestCase(true)]
        [TestCase(false)]
        public void PrepareRulesBody_ListsGenericItemsEncodedOnlyForHtmlBodies(bool isHtmlBody)
        {
            const string kPayload = "<b>x</b>\" onmouseover=\"x'";
            SimulatedGlobalConfig globalConfig = CreateGlobalConfig();
            globalConfig.RecCheckEmailUpcomingText = kUpcomingText;
            globalConfig.RecCheckEmailOverdueText = kOverdueText;
            RecertCheck recertCheck = CreateRecertCheck(new RecertCheckApiConnection(), globalConfig);
            GenericConfigItem upcomingItem = new()
            {
                ItemUid = kPayload,
                ItemName = "Proxy Rule Up",
                NextRecertDate = new DateTime(2026, 7, 24),
                Management = new GenericItemManagement { Name = kPayload }
            };
            GenericConfigItem overdueItem = new() { ItemUid = "UID-OVER", NextRecertDate = null };
            RuleRecertNotificationContent content = new([], [], [upcomingItem], [overdueItem]);

            string body = InvokePrivate<string>(recertCheck, "PrepareRulesBody", content, "Owner A", isHtmlBody);

            string expectedValue = isHtmlBody ? System.Net.WebUtility.HtmlEncode(kPayload) : kPayload;
            Assert.Multiple(() =>
            {
                Assert.That(body, Does.Contain("upcoming"));
                Assert.That(body, Does.Contain("overdue"));
                Assert.That(body, Does.Contain("Proxy Rule Up"));
                Assert.That(body, Does.Contain(DateOnly.FromDateTime(new DateTime(2026, 7, 24)).ToString()));
                // the item without name is shown with its uid as name and as uid
                Assert.That(body.Split("UID-OVER").Length - 1, Is.EqualTo(2));
                // management name and uid of the upcoming item
                Assert.That(body.Split(expectedValue).Length - 1, Is.EqualTo(2));
                Assert.That(body.Contains("<b>x</b>"), Is.EqualTo(!isHtmlBody));
            });
        }

        [Test]
        public void RuleRecertNotificationContent_IsEmptyOnlyWithoutRulesAndItems()
        {
            Assert.Multiple(() =>
            {
                Assert.That(new RuleRecertNotificationContent([], [], [], []).IsEmpty, Is.True);
                Assert.That(new RuleRecertNotificationContent([], [], [], [new GenericConfigItem()]).IsEmpty, Is.False);
                Assert.That(new RuleRecertNotificationContent([new Rule()], [], [], []).IsEmpty, Is.False);
            });
        }

        [Test]
        public async Task LoadDueGenericItemsByOwner_GroupsDueItemsOfOwnedItems()
        {
            SimulatedGlobalConfig globalConfig = CreateGlobalConfig();
            globalConfig.RecertificationNoticePeriod = 10;
            globalConfig.InitialRecertificationPeriod = 30;
            RecertCheck recertCheck = CreateRecertCheck(new RecertCheckApiConnection(), globalConfig);
            GenericItemManagement proxy = new() { Id = 1, Name = "proxy", DevTypId = 1001 };
            SimulatedGenericApiConnection genericApi = new()
            {
                KeyConfigs = [new GenericKeyConfig { DevTypId = 1001 }],
                Managements = [proxy],
                Items =
                [
                    new GenericConfigItem { Id = 1, MgmId = 1, ItemUid = "due", OwnerId = 7, FirstSeen = DateTime.Now.AddDays(-100), Management = proxy },
                    new GenericConfigItem { Id = 2, MgmId = 1, ItemUid = "soon", OwnerId = 7, FirstSeen = DateTime.Now.AddDays(-25), Management = proxy },
                    new GenericConfigItem { Id = 3, MgmId = 1, ItemUid = "later", OwnerId = 7, FirstSeen = DateTime.Now, Management = proxy },
                    new GenericConfigItem { Id = 4, MgmId = 1, ItemUid = "unowned", FirstSeen = DateTime.Now.AddDays(-100), Management = proxy }
                ]
            };

            Dictionary<int, List<GenericConfigItem>> dueItems = await InvokePrivateAsync<Dictionary<int, List<GenericConfigItem>>>(
                recertCheck, "LoadDueGenericItemsByOwner", genericApi);

            Assert.That(dueItems.Keys, Is.EqualTo([7]));
            Assert.That(dueItems[7].Select(item => item.ItemUid), Is.EquivalentTo(["due", "soon"]));
        }

        [Test]
        public async Task LoadDueGenericItemsByOwner_IsEmptyWithoutGenericManagementsOrOnErrors()
        {
            RecertCheck recertCheck = CreateRecertCheck(new RecertCheckApiConnection(), CreateGlobalConfig());

            Dictionary<int, List<GenericConfigItem>> withoutManagements = await InvokePrivateAsync<Dictionary<int, List<GenericConfigItem>>>(
                recertCheck, "LoadDueGenericItemsByOwner", new SimulatedGenericApiConnection());
            Dictionary<int, List<GenericConfigItem>> onError = await InvokePrivateAsync<Dictionary<int, List<GenericConfigItem>>>(
                recertCheck, "LoadDueGenericItemsByOwner", new SimulatedApiConnection());

            Assert.That(withoutManagements, Is.Empty);
            Assert.That(onError, Is.Empty);
        }

        [Test]
        public async Task LoadDueGenericItemsByOwner_IsEmptyWithoutGenericRecertificationModule()
        {
            SimulatedGlobalConfig globalConfig = CreateGlobalConfig();
            globalConfig.AvailableModules = "[1,2,3,4,5,6]";
            RecertCheck recertCheck = CreateRecertCheck(new RecertCheckApiConnection(), globalConfig);
            GenericItemManagement proxy = new() { Id = 1, Name = "proxy", DevTypId = 1001 };
            SimulatedGenericApiConnection genericApi = new()
            {
                KeyConfigs = [new GenericKeyConfig { DevTypId = 1001 }],
                Managements = [proxy],
                Items = [new GenericConfigItem { Id = 1, MgmId = 1, ItemUid = "due", OwnerId = 7, FirstSeen = DateTime.Now.AddDays(-1000), Management = proxy }]
            };

            Dictionary<int, List<GenericConfigItem>> dueItems = await InvokePrivateAsync<Dictionary<int, List<GenericConfigItem>>>(
                recertCheck, "LoadDueGenericItemsByOwner", genericApi);

            Assert.That(dueItems, Is.Empty);
        }

        [Test]
        public async Task LoadDueGenericItemsByOwner_ComparesDueDatesWithInjectedClockInUtc()
        {
            // The clock lies years before the real time, so a check against the real clock would find all items due.
            DateTime nowUtc = new(2020, 1, 15, 12, 0, 0, DateTimeKind.Utc);
            SimulatedGlobalConfig globalConfig = CreateGlobalConfig();
            globalConfig.RecertificationNoticePeriod = 10;
            globalConfig.InitialRecertificationPeriod = 30;
            RecertCheck recertCheck = CreateRecertCheck(new RecertCheckApiConnection(), globalConfig, new FixedTimeProvider(new DateTimeOffset(nowUtc)));
            GenericItemManagement proxy = new() { Id = 1, Name = "proxy", DevTypId = 1001 };
            DateTime lastFirstSeenDue = nowUtc.AddDays(globalConfig.RecertificationNoticePeriod - globalConfig.InitialRecertificationPeriod);
            SimulatedGenericApiConnection genericApi = new()
            {
                KeyConfigs = [new GenericKeyConfig { DevTypId = 1001 }],
                Managements = [proxy],
                Items =
                [
                    new GenericConfigItem { Id = 1, MgmId = 1, ItemUid = "edge", OwnerId = 7, FirstSeen = lastFirstSeenDue, Management = proxy },
                    new GenericConfigItem { Id = 2, MgmId = 1, ItemUid = "minuteLater", OwnerId = 7, FirstSeen = lastFirstSeenDue.AddMinutes(1), Management = proxy }
                ]
            };

            Dictionary<int, List<GenericConfigItem>> dueItems = await InvokePrivateAsync<Dictionary<int, List<GenericConfigItem>>>(
                recertCheck, "LoadDueGenericItemsByOwner", genericApi);

            Assert.That(dueItems[7].Select(item => item.ItemUid), Is.EquivalentTo(["edge"]));
        }

        [Test]
        public void IsOverdue_ComparesDueDateAsUtcInstant()
        {
            DateTime nowUtc = new(2020, 1, 15, 12, 0, 0, DateTimeKind.Utc);

            Assert.Multiple(() =>
            {
                Assert.That(InvokePrivate<bool>(typeof(RecertCheck), "IsOverdue",
                    new GenericConfigItem { NextRecertDate = nowUtc.AddMinutes(-1) }, nowUtc), Is.True);
                Assert.That(InvokePrivate<bool>(typeof(RecertCheck), "IsOverdue",
                    new GenericConfigItem { NextRecertDate = nowUtc }, nowUtc), Is.False);
                Assert.That(InvokePrivate<bool>(typeof(RecertCheck), "IsOverdue",
                    new GenericConfigItem { NextRecertDate = nowUtc.AddMinutes(1).ToLocalTime() }, nowUtc), Is.False);
                Assert.That(InvokePrivate<bool>(typeof(RecertCheck), "IsOverdue",
                    new GenericConfigItem { NextRecertDate = nowUtc.AddMinutes(-1).ToLocalTime() }, nowUtc), Is.True);
                Assert.That(InvokePrivate<bool>(typeof(RecertCheck), "IsOverdue",
                    new GenericConfigItem { NextRecertDate = null }, nowUtc), Is.False);
            });
        }

        private static RuleRecertNotificationContent RulesOnly(List<Rule> upcomingRules, List<Rule> overdueRules)
        {
            return new RuleRecertNotificationContent(upcomingRules, overdueRules, [], []);
        }

        [Test]
        public void PrepareLine_UsesEmptyDatePrefixWhenRecertDateMissing()
        {
            Rule rule = CreateRule("No date rule", "UID-NO-DATE", new DateTime(2026, 7, 24));
            rule.Metadata.RuleRecertification[0].NextRecertDate = null;

            string line = InvokePrivate<string>(typeof(RecertCheck), "PrepareLine", rule, false);

            Assert.That(line, Does.StartWith(": Device A: No date rule:UID-NO-DATE"));
        }

        [Test]
        public async Task GenerateRulesRecertificationReport_ReturnsEmptyWhenDeviceLookupThrows()
        {
            RecertCheckApiConnection apiConnection = new()
            {
                ThrowOnDevicesQuery = true
            };
            RecertCheck recertCheck = CreateRecertCheck(apiConnection, CreateGlobalConfig());

            List<Rule> result = await InvokePrivateAsync<List<Rule>>(recertCheck, "GenerateRulesRecertificationReport", apiConnection, new FwoOwner
            {
                Id = 7,
                Name = "Owner A"
            });

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.Empty);
                Assert.That(apiConnection.Queries, Does.Contain(ConfigQueries.getConfigItemsByUser));
                Assert.That(apiConnection.Queries, Does.Contain(ConfigQueries.getCustomTextsPerLanguage));
                Assert.That(apiConnection.Queries, Does.Contain(DeviceQueries.getDevicesByManagement));
            });
        }

        [Test]
        public async Task CheckRecertifications_RuleByRuleProcessesUpcomingAndOverdueRules()
        {
            RecertCheckApiConnection apiConnection = new()
            {
                Owners = [new FwoOwner { Id = 7, Name = "Owner A" }],
                Notifications = [new FwoNotification
                {
                    Id = 17,
                    Active = true,
                    NotificationClient = NotificationClient.RuleRecertification,
                    Deadline = NotificationDeadline.None,
                    Logging = NotificationLoggingMode.LogOnly,
                    RecipientTo = EmailRecipientOption.OtherAddresses,
                    EmailAddressTo = "owner@example.test",
                    EmailSubject = "recertification",
                    EmailBody = "body"
                }]
            };
            SimulatedGlobalConfig globalConfig = CreateGlobalConfig();
            globalConfig.RecertificationMode = RecertificationMode.RuleByRule;
            RuleByRuleRecertCheck recertCheck = new(apiConnection, globalConfig,
                [CreateRule("Upcoming Rule", "UP", DateTime.Now.AddDays(2)),
                 CreateRule("Overdue Rule", "OVER", DateTime.Now.AddDays(-2))]);

            int sent = await recertCheck.CheckRecertifications();

            Assert.That(sent, Is.Zero);
            Assert.That(apiConnection.Queries, Does.Contain(NotificationQueries.insertNotificationLog));
            Assert.That(apiConnection.LastUpdatedNotificationIdCount, Is.EqualTo(1));
        }

        [Test]
        public async Task CheckRecertifications_RuleByRuleSkipsOwnersWithoutOpenRules()
        {
            RecertCheckApiConnection apiConnection = new() { Owners = [new FwoOwner { Id = 7, Name = "Owner A" }] };
            SimulatedGlobalConfig globalConfig = CreateGlobalConfig();
            globalConfig.RecertificationMode = RecertificationMode.RuleByRule;
            RuleByRuleRecertCheck recertCheck = new(apiConnection, globalConfig, []);

            int sent = await recertCheck.CheckRecertifications();

            Assert.That(sent, Is.Zero);
            Assert.That(apiConnection.Queries, Does.Not.Contain(NotificationQueries.insertNotificationLog));
        }

        [Test]
        public async Task GenerateRulesRecertificationReport_HandlesEmptyDeviceSelection()
        {
            RecertCheckApiConnection apiConnection = new();
            RecertCheck recertCheck = CreateRecertCheck(apiConnection, CreateGlobalConfig());

            List<Rule> rules = await InvokePrivateAsync<List<Rule>>(recertCheck, "GenerateRulesRecertificationReport",
                apiConnection, new FwoOwner { Id = 7, Name = "Owner A" });

            Assert.That(rules, Is.Empty);
            Assert.That(apiConnection.Queries, Does.Contain(DeviceQueries.getDevicesByManagement));
        }

        [Test]
        public async Task GenerateRulesRecertificationReport_CollectsRulesFromManagementRulebases()
        {
            RecertCheckApiConnection apiConnection = new();
            ReportData reportData = new()
            {
                ManagementData =
                [
                    new ManagementReport
                    {
                        Rulebases = [new RulebaseReport { Rules = [CreateRule("Rule A", "A", DateTime.Today.AddDays(1))] }]
                    }
                ]
            };
            ReportDataRecertCheck recertCheck = new(apiConnection, CreateGlobalConfig(), reportData);

            List<Rule> rules = await recertCheck.GenerateRulesForTest(apiConnection, new FwoOwner { Id = 7, Name = "Owner A" });

            Assert.That(rules.Select(rule => rule.Uid), Is.EqualTo(kExpectedRecertRuleUids));
        }

        [Test]
        public void IsRecertCheckTime_HandlesMonthlyInterval()
        {
            RecertCheck recertCheck = CreateRecertCheck(new RecertCheckApiConnection(), CreateGlobalConfig());
            SetPrivateField(recertCheck, "globCheckParams", new RecertCheckParams
            {
                RecertCheckInterval = SchedulerInterval.Months,
                RecertCheckOffset = 1
            });

            bool due = InvokePrivate<bool>(recertCheck, "IsRecertCheckTime", new FwoOwner
            {
                RecertActive = true,
                LastRecertCheck = DateTime.Today.AddMonths(-2)
            });

            Assert.That(due, Is.True);
        }

        private sealed class ReportDataRecertCheck(RecertCheckApiConnection apiConnection, GlobalConfig globalConfig, ReportData reportData)
            : RecertCheck(apiConnection, globalConfig, new TokenLifetimeProvider())
        {
            public Task<List<Rule>> GenerateRulesForTest(ApiConnection reporterConnection, FwoOwner owner) =>
                GenerateRulesRecertificationReport(reporterConnection, owner);

            protected override Task<ReportBase?> GenerateRuleReport(ReportTemplate template, ApiConnection reporterConnection, UserConfig userConfig) =>
                Task.FromResult<ReportBase?>(new ReportRecertEvent(new(""), new SimulatedUserConfig(), ReportType.Recertification)
                {
                    ReportData = reportData
                });
        }

        private sealed class RuleByRuleRecertCheck(RecertCheckApiConnection apiConnection, GlobalConfig globalConfig, List<Rule> rules)
            : RecertCheck(apiConnection, globalConfig, new TokenLifetimeProvider())
        {
            protected override ApiConnection CreateReporterConnection() => new RecertCheckApiConnection();

            protected override Task<List<Rule>> GenerateRulesRecertificationReport(ApiConnection reporterConnection, FwoOwner owner) =>
                Task.FromResult(rules);
        }

        [Test]
        [NonParallelizable]
        public void CreateReporterConnection_UsesConfiguredApiAndReporterToken()
        {
            Type configFileType = typeof(ConfigFile);
            PropertyInfo dataProperty = configFileType.GetProperty("Data", BindingFlags.Static | BindingFlags.NonPublic)!;
            FieldInfo keyField = configFileType.GetField("jwtPrivateKey", BindingFlags.Static | BindingFlags.NonPublic)!;
            object? originalData = dataProperty.GetValue(null);
            object? originalKey = keyField.GetValue(null);
            using RSA rsa = RSA.Create();
            try
            {
                Type configDataType = configFileType.GetNestedType("ConfigFileData", BindingFlags.NonPublic)!;
                object configData = Activator.CreateInstance(configDataType)!;
                configDataType.GetProperty("ApiServerUriSetting")!.SetValue(configData, "http://127.0.0.1:12345/graphql");
                dataProperty.SetValue(null, configData);
                keyField.SetValue(null, new RsaSecurityKey(rsa));

                ReporterConnectionRecertCheck recertCheck = new(new RecertCheckApiConnection(), CreateGlobalConfig());
                using ApiConnection connection = recertCheck.CreateDefaultReporterConnection();

                Assert.That(connection, Is.InstanceOf<GraphQlApiConnection>());
                Assert.That(((GraphQlApiConnection)connection).ApiServerUri, Is.EqualTo("http://127.0.0.1:12345/graphql"));
            }
            finally
            {
                dataProperty.SetValue(null, originalData);
                keyField.SetValue(null, originalKey);
            }
        }

        private sealed class ReporterConnectionRecertCheck(ApiConnection apiConnection, GlobalConfig globalConfig)
            : RecertCheck(apiConnection, globalConfig, new TokenLifetimeProvider())
        {
            public ApiConnection CreateDefaultReporterConnection() => CreateReporterConnection();
        }

        [Test]
        public async Task SetOwnerLastCheck_SendsMutationWithOwnerId()
        {
            RecertCheckApiConnection apiConnection = new();
            RecertCheck recertCheck = CreateRecertCheck(apiConnection, CreateGlobalConfig());
            FwoOwner owner = new() { Id = 42 };

            await InvokePrivateTask(recertCheck, "SetOwnerLastCheck", owner);

            Assert.That(apiConnection.Queries, Does.Contain(OwnerQueries.setOwnerLastCheck));
        }

        [Test]
        public async Task PrepareOwnerReport_ReturnsNullWhenNoReportDataExists()
        {
            RecertCheckApiConnection apiConnection = new();
            SimulatedGlobalConfig globalConfig = CreateGlobalConfig();
            RecertCheck recertCheck = CreateRecertCheck(apiConnection, globalConfig);
            using UserConfig userConfig = UserConfig.ForGlobalSettings(
                globalConfig, apiConnection, globalConfig.DefaultLanguage);

            ReportBase? report = await InvokePrivateAsync<ReportBase?>(
                recertCheck,
                "PrepareOwnerReport",
                new FwoOwner { Id = 42, Name = "Owner A" },
                userConfig);

            Assert.That(report, Is.Null);
        }

        private static SimulatedGlobalConfig CreateGlobalConfig()
        {
            return new SimulatedGlobalConfig
            {
                RecCheckParams = JsonSerializer.Serialize(new RecertCheckParams
                {
                    RecertCheckInterval = SchedulerInterval.Days,
                    RecertCheckOffset = 7
                }),
                RecCheckEmailSubject = "Recertification check",
                RecCheckEmailUpcomingText = kUpcomingText,
                RecCheckEmailOverdueText = kOverdueText,
                DefaultLanguage = GlobalConst.kEnglish,
                RecertificationMode = RecertificationMode.OwnersAndRules,
                UseDummyEmailAddress = true,
                DummyEmailAddress = "dummy@example.test"
            };
        }

        private static FwoOwner CreateDueOwner(int id, string name)
        {
            return new FwoOwner
            {
                Id = id,
                Name = name,
                RecertActive = true,
                LastRecertCheck = DateTime.Today.AddDays(-8),
                NextRecertDate = DateTime.Today.AddDays(-1)
            };
        }

        private static FwoNotification CreateLogOnlyRecertNotification()
        {
            return new FwoNotification
            {
                Id = 7,
                NotificationClient = NotificationClient.Recertification,
                Deadline = NotificationDeadline.None,
                Logging = NotificationLoggingMode.LogOnly,
                RecipientTo = EmailRecipientOption.OtherAddresses,
                EmailAddressTo = "owner@example.test",
                EmailSubject = "recertification",
                EmailBody = "body"
            };
        }

        private static RecertCheck CreateRecertCheck(RecertCheckApiConnection apiConnection, GlobalConfig globalConfig, TimeProvider? timeProvider = null)
        {
            return new RecertCheck(apiConnection, globalConfig, new TokenLifetimeProvider(), timeProvider);
        }

        private static T InvokePrivate<T>(object instance, string methodName, params object?[] parameters)
        {
            MethodInfo method = instance.GetType().GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new MissingMethodException(instance.GetType().FullName, methodName);
            object? result = method.Invoke(instance, parameters);
            return result is T typedResult ? typedResult : throw new InvalidOperationException($"Unexpected result type for {methodName}.");
        }

        private static T InvokePrivate<T>(Type type, string methodName, params object?[] parameters)
        {
            MethodInfo method = type.GetMethod(methodName, BindingFlags.Static | BindingFlags.NonPublic)
                ?? throw new MissingMethodException(type.FullName, methodName);
            object? result = method.Invoke(null, parameters);
            return result is T typedResult ? typedResult : throw new InvalidOperationException($"Unexpected result type for {methodName}.");
        }

        private static Task<T> InvokePrivateAsync<T>(object instance, string methodName, params object?[] parameters)
        {
            MethodInfo method = instance.GetType().GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new MissingMethodException(instance.GetType().FullName, methodName);
            object? result = method.Invoke(instance, parameters);
            return result is Task<T> typedTask ? typedTask : throw new InvalidOperationException($"Unexpected task type for {methodName}.");
        }

        private static Task InvokePrivateTask(object instance, string methodName, params object?[] parameters)
        {
            MethodInfo method = instance.GetType().GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new MissingMethodException(instance.GetType().FullName, methodName);
            object? result = method.Invoke(instance, parameters);
            return result is Task typedTask ? typedTask : throw new InvalidOperationException($"Unexpected task type for {methodName}.");
        }

        private static void SetPrivateField<T>(object instance, string fieldName, T value)
        {
            FieldInfo field = instance.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new MissingFieldException(instance.GetType().FullName, fieldName);
            field.SetValue(instance, value);
        }

        private static T GetPrivateField<T>(object instance, string fieldName)
        {
            FieldInfo field = instance.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new MissingFieldException(instance.GetType().FullName, fieldName);
            return (T)field.GetValue(instance)!;
        }

        private static Rule CreateRule(string name, string ruleUid, DateTime nextRecertDate)
        {
            return new Rule
            {
                Name = name,
                Uid = ruleUid,
                DeviceName = "Device A",
                Metadata =
                {
                    RuleRecertification =
                    [
                        new Recertification
                        {
                            RecertDate = null,
                            NextRecertDate = nextRecertDate
                        }
                    ]
                }
            };
        }

        private sealed class RecertCheckApiConnection : JobTestApiConnectionBase
        {
            public bool ThrowOnOwners { get; set; }
            public bool ThrowOnDevicesQuery { get; set; }
            public List<FwoOwner> Owners { get; set; } = [];
            public List<ManagementSelect> Managements { get; set; } = [];
            public List<FwoNotification> Notifications { get; set; } = [];
            public Action? OnNotificationLogged { get; set; }
            public List<int> UpdatedOwnerIds { get; } = [];
            public int LastUpdatedNotificationIdCount { get; private set; }

            protected override Task<QueryResponseType> HandleQueryAsync<QueryResponseType>(
                string query,
                object? variables,
                string? operationName,
                QueryChunkingOptions? chunkingOptions)
            {
                if (query == ConfigQueries.getConfigItemsByUser && typeof(QueryResponseType) == typeof(ConfigItem[]))
                {
                    return Task.FromResult((QueryResponseType)(object)Array.Empty<ConfigItem>());
                }

                if (query == ConfigQueries.getCustomTextsPerLanguage && typeof(QueryResponseType) == typeof(List<UiText>))
                {
                    return Task.FromResult((QueryResponseType)(object)new List<UiText>());
                }

                if (query == OwnerQueries.getOwners && typeof(QueryResponseType) == typeof(List<FwoOwner>))
                {
                    if (ThrowOnOwners)
                    {
                        throw new InvalidOperationException("boom");
                    }
                    return Task.FromResult((QueryResponseType)(object)Owners);
                }

                if (query == NotificationQueries.getNotifications && typeof(QueryResponseType) == typeof(List<FwoNotification>))
                {
                    return Task.FromResult((QueryResponseType)(object)Notifications);
                }

                if (query == AuthQueries.getLdapConnections && typeof(QueryResponseType) == typeof(List<Ldap>))
                {
                    return Task.FromResult((QueryResponseType)(object)new List<Ldap>());
                }

                if (query == DeviceQueries.getDevicesByManagement && typeof(QueryResponseType) == typeof(List<ManagementSelect>))
                {
                    if (ThrowOnDevicesQuery)
                    {
                        throw new InvalidOperationException("boom");
                    }
                    return Task.FromResult((QueryResponseType)(object)Managements);
                }

                if (query == OwnerQueries.setOwnerLastCheck)
                {
                    if (variables?.GetType().GetProperty("id")?.GetValue(variables) is int ownerId)
                    {
                        UpdatedOwnerIds.Add(ownerId);
                    }
                    return Task.FromResult(default(QueryResponseType)!);
                }

                if (query == NotificationQueries.updateNotificationsLastSent && typeof(QueryResponseType) == typeof(ReturnId))
                {
                    LastUpdatedNotificationIdCount = CountIds(variables);
                    return Task.FromResult((QueryResponseType)(object)new ReturnId { AffectedRows = LastUpdatedNotificationIdCount });
                }

                if (query == NotificationQueries.insertNotificationLog && typeof(QueryResponseType) == typeof(ReturnIdWrapper))
                {
                    OnNotificationLogged?.Invoke();
                    return Task.FromResult((QueryResponseType)(object)new ReturnIdWrapper
                    {
                        ReturnIds = [new ReturnId { Id = 1 }]
                    });
                }

                if (query == NotificationQueries.updateNotificationLog && typeof(QueryResponseType) == typeof(ReturnId))
                {
                    return Task.FromResult((QueryResponseType)(object)new ReturnId { AffectedRows = 1 });
                }

                throw new InvalidOperationException($"Unexpected query in recert check test: {query}");
            }

            private static int CountIds(object? variables)
            {
                object? ids = variables?.GetType().GetProperty("ids")?.GetValue(variables);
                return ids is System.Collections.ICollection collection ? collection.Count : 0;
            }
        }
    }
}
