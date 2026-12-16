using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Middleware.Server;
using FWO.Services;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    public class RuleNotificationBodyBaseTest
    {
        [Test]
        public void BuildRuleTextBodyUsesIntroTextAndAppendsTableHeaders()
        {
            SimulatedGlobalConfig globalConfig = CreateGlobalConfig();
            RuleNotificationBodyHarness harness = new(globalConfig);
            FwoOwner owner = new() { Name = "Owner A", ExtAppId = "APP-1" };

            string body = harness.BuildTextBody(
                owner,
                $"Rules for {Placeholder.APPNAME}/{Placeholder.APPID} during {Placeholder.TIME_INTERVAL}{Placeholder.RULE_TABLE}",
                "2026-07",
                [],
                ["Extra"]);

            Assert.That(body, Does.Contain("Rules for Owner A/APP-1 during 2026-07"));
            Assert.That(body, Does.Contain("Uid | Name | Source | Destination | Service | Change-ID | Last Hit | Extra"));
        }

        [Test]
        public void BuildRuleHtmlBodyWrapsFrameAndKeepsReportBody()
        {
            SimulatedGlobalConfig globalConfig = CreateGlobalConfig();
            RuleNotificationBodyHarness harness = new(globalConfig);
            FwoOwner owner = new() { Name = "Owner A", ExtAppId = "APP-1" };

            string body = harness.BuildHtmlBody(
                owner,
                $"Rules for {Placeholder.APPNAME}/{Placeholder.APPID} during {Placeholder.TIME_INTERVAL}{Placeholder.RULE_TABLE}",
                "2026-07",
                [],
                ["Extra"],
                "Frame Title");

            Assert.That(body, Does.Contain("Rules for Owner A/APP-1 during 2026-07"));
            Assert.That(body, Does.Contain(NotificationTableBodyBuilder.HtmlTableStyleBlock));
            Assert.That(body, Does.Contain("<h2>Frame Title</h2>"));
            Assert.That(body, Does.Contain("<p>Owners: Owner A</p>"));
            Assert.That(body, Does.Contain("Uid"));
            Assert.That(body, Does.Contain("Extra"));
        }

        [Test]
        public void LastHitIsTheDayInTheInstallationZone()
        {
            SimulatedGlobalConfig globalConfig = CreateGlobalConfig();
            globalConfig.InstallationTimeZone = "Europe/Berlin";
            RuleNotificationBodyHarness harness = new(globalConfig);
            Rule rule = new() { Uid = "rule-1", Name = "late hit" };
            // 23:30 UTC is already the next day in Berlin
            rule.Metadata.LastHit = new DateTime(2026, 7, 14, 23, 30, 0, DateTimeKind.Utc);

            string body = harness.BuildTextBody(new FwoOwner { Name = "Owner A" }, Placeholder.RULE_TABLE, "", [rule], null);

            Assert.That(body, Does.Contain("2026-07-15"));
            Assert.That(body, Does.Not.Contain("2026-07-14"));
        }

        [Test]
        public void FormatMailDayUsesTheInstallationZoneAndDateFormat()
        {
            SimulatedGlobalConfig globalConfig = CreateGlobalConfig();
            globalConfig.InstallationTimeZone = "America/New_York";
            globalConfig.DateTimeFormat = "dmy";
            RuleNotificationBodyHarness harness = new(globalConfig);

            Assert.Multiple(() =>
            {
                Assert.That(harness.FormatDay(new DateTime(2026, 7, 15, 2, 0, 0, DateTimeKind.Utc)), Is.EqualTo("14.07.2026"));
                Assert.That(harness.FormatDay(null), Is.Empty);
            });
        }

        private static SimulatedGlobalConfig CreateGlobalConfig()
        {
            return new SimulatedGlobalConfig();
        }

        private sealed class RuleNotificationBodyHarness(GlobalConfig globalConfig) : RuleNotificationBodyBase(globalConfig)
        {
            public string BuildTextBody(FwoOwner owner, string bodyTemplate, string timeIntervalText, IEnumerable<Rule> rules, IEnumerable<string>? extraHeaders)
            {
                return BuildRuleTextBody(owner, bodyTemplate, timeIntervalText, rules, extraHeaders);
            }

            public string BuildHtmlBody(FwoOwner owner, string bodyTemplate, string timeIntervalText, IEnumerable<Rule> rules, IEnumerable<string>? extraHeaders, string? frameTitle)
            {
                return BuildRuleHtmlBody(owner, bodyTemplate, timeIntervalText, rules, extraHeaders, frameTitle: frameTitle);
            }

            public string FormatDay(DateTime? instant)
            {
                return FormatMailDay(instant);
            }
        }
    }
}
