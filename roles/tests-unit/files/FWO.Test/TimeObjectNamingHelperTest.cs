using FWO.Data.Workflow;
using System;
using System.Collections.Generic;
using NUnit.Framework;

namespace FWO.Test
{
    internal class TimeObjectNamingHelperTest
    {
        [Test]
        public void ParseSuffixes_UsesEmptyDefaults()
        {
            Dictionary<string, string> suffixes = TimeObjectNamingHelper.ParseSuffixes(null);

            Assert.Multiple(() =>
            {
                Assert.That(suffixes["requester"], Is.Empty);
                Assert.That(suffixes["approver"], Is.Empty);
            });
        }

        [Test]
        public void ParseSuffixes_UsesConfiguredValuesCaseInsensitively()
        {
            Dictionary<string, string> suffixes = TimeObjectNamingHelper.ParseSuffixes("{\"REQUESTER\":\"_user\",\"approver\":\"_approval\"}");

            Assert.Multiple(() =>
            {
                Assert.That(suffixes["requester"], Is.EqualTo("_user"));
                Assert.That(suffixes["approver"], Is.EqualTo("_approval"));
            });
        }

        [Test]
        public void ParseSuffixes_RejectsMalformedConfigurationSafely()
        {
            Dictionary<string, string> suffixes = TimeObjectNamingHelper.ParseSuffixes("not-json");

            Assert.That(suffixes["requester"], Is.Empty);
        }

        [Test]
        public void BuildDisplayName_AppendsConfiguredOriginSuffix()
        {
            Dictionary<string, string> suffixes = new() { ["requester"] = "_user", ["approver"] = "_approval" };

            string result = TimeObjectNamingHelper.BuildDisplayName("maintenance", TimeObjectOrigin.Approver, suffixes);

            Assert.That(result, Is.EqualTo("maintenance_approval"));
        }

        [Test]
        public void BuildDisplayName_DoesNotAppendSuffixTwice()
        {
            Dictionary<string, string> suffixes = new() { ["requester"] = "_user", ["approver"] = "_approval" };

            string result = TimeObjectNamingHelper.BuildDisplayName("maintenance_approval", TimeObjectOrigin.Approver, suffixes);

            Assert.That(result, Is.EqualTo("maintenance_approval"));
        }

        [Test]
        public void BuildDisplayName_PreservesSuffixFromAnotherOrigin()
        {
            Dictionary<string, string> suffixes = new() { ["requester"] = "_user", ["approver"] = "_approval" };

            string result = TimeObjectNamingHelper.BuildDisplayName("maintenance_user", TimeObjectOrigin.Approver, suffixes);

            Assert.That(result, Is.EqualTo("maintenance_user"));
        }

        [TestCase(FlowIntegrationTimePrecisionOptions.Date, "2026-08-01 - 2026-08-02")]
        [TestCase(FlowIntegrationTimePrecisionOptions.Hours, "2026-08-01 08 h - 2026-08-02 17 h")]
        [TestCase(FlowIntegrationTimePrecisionOptions.Minutes, "2026-08-01 08:15 - 2026-08-02 17:45")]
        [TestCase(FlowIntegrationTimePrecisionOptions.Seconds, "2026-08-01 08:15:30 - 2026-08-02 17:45:45")]
        public void BuildDateBasedName_UsesConfiguredPrecision(string precision, string expected)
        {
            string result = TimeObjectNamingHelper.BuildDateBasedName(
                new DateTime(2026, 8, 1, 8, 15, 30),
                new DateTime(2026, 8, 2, 17, 45, 45), precision);

            Assert.That(result, Is.EqualTo(expected));
        }

        [Test]
        public void BuildDateBasedName_SupportsOpenBounds()
        {
            Assert.Multiple(() =>
            {
                Assert.That(TimeObjectNamingHelper.BuildDateBasedName(new DateTime(2026, 8, 1), null, FlowIntegrationTimePrecisionOptions.Date), Is.EqualTo(">= 2026-08-01"));
                Assert.That(TimeObjectNamingHelper.BuildDateBasedName(null, new DateTime(2026, 8, 2), FlowIntegrationTimePrecisionOptions.Date), Is.EqualTo("< 2026-08-02"));
                Assert.That(TimeObjectNamingHelper.BuildDateBasedName(null, null, FlowIntegrationTimePrecisionOptions.Date), Is.Empty);
            });
        }

        [Test]
        public void BuildDateBasedName_MarksAnEndWithinTheLastDayAsInclusiveAtDatePrecision()
        {
            DateTime endOfDay = new(2026, 8, 2, 23, 59, 0);

            Assert.Multiple(() =>
            {
                Assert.That(TimeObjectNamingHelper.BuildDateBasedName(null, endOfDay, FlowIntegrationTimePrecisionOptions.Date),
                    Is.EqualTo("<= 2026-08-02"));
                Assert.That(TimeObjectNamingHelper.BuildDateBasedName(null, endOfDay, FlowIntegrationTimePrecisionOptions.Minutes),
                    Is.EqualTo("< 2026-08-02 23:59"));
                Assert.That(TimeObjectNamingHelper.BuildDateBasedName(new DateTime(2026, 8, 1), endOfDay, FlowIntegrationTimePrecisionOptions.Date),
                    Is.EqualTo("2026-08-01 - 2026-08-02"));
            });
        }

        [TestCase(FlowIntegrationTimePrecisionOptions.Date, "01.08.2026")]
        [TestCase(FlowIntegrationTimePrecisionOptions.Hours, "01.08.2026 8 h")]
        [TestCase(FlowIntegrationTimePrecisionOptions.Minutes, "01.08.2026 08:15")]
        [TestCase(FlowIntegrationTimePrecisionOptions.Seconds, "01.08.2026 08:15:30")]
        public void DisplayValue_UsesPrecisionAndCallerDateFormat(string precision, string expected)
        {
            string result = TimeObjectDisplayHelper.FormatValue(
                new DateTime(2026, 8, 1, 8, 15, 30), precision, isEndDate: false, dateFormat: "dd.MM.yyyy");

            Assert.That(result, Is.EqualTo(expected));
        }

        [Test]
        public void BuildDateBasedName_ShowsInstantsOnTheClockOfTheGivenZone()
        {
            // Berlin 2026-07-15 00:00 and 2026-07-20 23:59:59; on the UTC clock the start is July 14
            DateTime begin = new(2026, 7, 14, 22, 0, 0, DateTimeKind.Utc);
            DateTime end = new(2026, 7, 20, 21, 59, 59, DateTimeKind.Utc);
            TimeZoneInfo berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

            Assert.Multiple(() =>
            {
                Assert.That(TimeObjectNamingHelper.BuildDateBasedName(begin, end, FlowIntegrationTimePrecisionOptions.Date, berlin),
                    Is.EqualTo("2026-07-15 - 2026-07-20"));
                Assert.That(TimeObjectNamingHelper.BuildDateBasedName(begin, end, FlowIntegrationTimePrecisionOptions.Date, TimeZoneInfo.Utc),
                    Is.EqualTo("2026-07-14 - 2026-07-20"));
                Assert.That(TimeObjectNamingHelper.BuildDateBasedName(null, end, FlowIntegrationTimePrecisionOptions.Hours, berlin),
                    Is.EqualTo("< 2026-07-20 23 h"));
                Assert.That(TimeObjectNamingHelper.BuildDateBasedName(null, null, FlowIntegrationTimePrecisionOptions.Date, berlin), Is.Empty);
            });
        }

        [Test]
        public void FormatInstant_ShowsTheBoundOnTheClockOfTheGivenZone()
        {
            TimeZoneInfo berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
            TimeZoneInfo kolkata = TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata");
            // exclusive end at Berlin midnight of July 21, shown as inclusive July 20
            DateTime exclusiveEnd = new(2026, 7, 20, 22, 0, 0, DateTimeKind.Utc);

            Assert.Multiple(() =>
            {
                Assert.That(TimeObjectDisplayHelper.FormatInstant(new DateTime(2026, 7, 14, 22, 0, 0, DateTimeKind.Utc),
                    FlowIntegrationTimePrecisionOptions.Date, false, "yyyy-MM-dd", berlin), Is.EqualTo("2026-07-15"));
                Assert.That(TimeObjectDisplayHelper.FormatInstant(exclusiveEnd, FlowIntegrationTimePrecisionOptions.Date, true, "dd.MM.yyyy", berlin),
                    Is.EqualTo("20.07.2026"));
                Assert.That(TimeObjectDisplayHelper.FormatInstant(new DateTime(2026, 7, 15, 4, 30, 0, DateTimeKind.Utc),
                    FlowIntegrationTimePrecisionOptions.Hours, false, "yyyy-MM-dd", kolkata), Is.EqualTo("2026-07-15 10 h"));
                Assert.That(TimeObjectDisplayHelper.FormatInstant(null, FlowIntegrationTimePrecisionOptions.Date, false, "yyyy-MM-dd", berlin), Is.Empty);
            });
        }

        [TestCase(FlowIntegrationTimePrecisionOptions.Date, 10, 15, 30)]
        [TestCase(FlowIntegrationTimePrecisionOptions.Hours, 10, 0, 0)]
        [TestCase(FlowIntegrationTimePrecisionOptions.Minutes, 10, 15, 0)]
        [TestCase(FlowIntegrationTimePrecisionOptions.Seconds, 10, 15, 30)]
        [TestCase(" HOURS ", 10, 0, 0)]
        public void AlignClock_DropsTheUnitsBelowThePrecision(string precision, int hour, int minute, int second)
        {
            DateTime clock = new DateTime(2026, 7, 15, 10, 15, 30, DateTimeKind.Unspecified).AddMilliseconds(250);

            DateTime aligned = TimeObjectDisplayHelper.AlignClock(clock, precision);

            Assert.Multiple(() =>
            {
                Assert.That(aligned, Is.EqualTo(new DateTime(2026, 7, 15, hour, minute, second)));
                Assert.That(aligned.Kind, Is.EqualTo(DateTimeKind.Unspecified));
            });
        }
    }
}
