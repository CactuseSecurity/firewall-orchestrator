using FWO.Data;
using FWO.Ui.Display;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Verifies that the last-modified column of rule reports shows the calendar day in the user's zone and date
    /// format, and that the csv export keeps an ISO day in that zone.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class RuleDisplayBaseTest
    {
        // 23:30 UTC is already the next day in Berlin (01:30) and still the same day in New York (19:30)
        private static readonly DateTime kLateUtcChange = new(2026, 7, 14, 23, 30, 0, DateTimeKind.Utc);
        private static readonly DateTime kCreatedEarlier = new(2026, 5, 2, 8, 0, 0, DateTimeKind.Utc);

        [Test]
        public void LastModifiedDay_UsesTheCalendarDayOfTheDisplayZone()
        {
            Rule rule = RuleModifiedAt(kLateUtcChange);

            Assert.Multiple(() =>
            {
                Assert.That(RuleDisplayBase.LastModifiedDay(rule, UserIn("Europe/Berlin", "dmy")), Is.EqualTo(new DateOnly(2026, 7, 15)));
                Assert.That(RuleDisplayBase.LastModifiedDay(rule, UserIn("America/New_York", "mdy")), Is.EqualTo(new DateOnly(2026, 7, 14)));
                Assert.That(RuleDisplayBase.LastModifiedDay(rule, null), Is.EqualTo(new DateOnly(2026, 7, 14)));
            });
        }

        [Test]
        public void DisplayLastModified_UsesTheDateFormatOfTheUser()
        {
            Rule rule = RuleModifiedAt(kLateUtcChange);

            Assert.Multiple(() =>
            {
                Assert.That(RuleDisplayBase.DisplayLastModified(rule, UserIn("Europe/Berlin", "dmy")), Is.EqualTo("15.07.2026"));
                Assert.That(RuleDisplayBase.DisplayLastModified(rule, UserIn("America/New_York", "mdy")), Is.EqualTo("07/14/2026"));
                Assert.That(RuleDisplayBase.DisplayLastModified(rule, UserIn("Asia/Tokyo", "iso")), Is.EqualTo("2026-07-15"));
            });
        }

        [Test]
        public void DisplayLastModified_WithoutConfiguration_IsTheIsoDayInUtc()
        {
            Assert.That(RuleDisplayBase.DisplayLastModified(RuleModifiedAt(kLateUtcChange), null), Is.EqualTo("2026-07-14"));
        }

        [Test]
        public void DisplayLastModified_InstanceUsesTheConfigurationOfTheDisplay()
        {
            RuleDisplayHtml display = new(UserIn("Europe/Berlin", "dmy"));

            Assert.That(display.DisplayLastModified(RuleModifiedAt(kLateUtcChange)), Is.EqualTo("15.07.2026"));
        }

        [Test]
        public void DisplayLastModified_FallsBackToTheCreationOfTheRule()
        {
            Rule rule = new() { Metadata = new RuleMetadata { CreatedImport = new ImportControl { StartTime = kCreatedEarlier } } };

            Assert.That(RuleDisplayBase.DisplayLastModified(rule, UserIn("Europe/Berlin", "dmy")), Is.EqualTo("02.05.2026"));
        }

        [Test]
        public void DisplayLastModified_WithoutAnyTime_IsEmpty()
        {
            Rule rule = new();

            Assert.Multiple(() =>
            {
                Assert.That(RuleDisplayBase.LastModifiedDay(rule, UserIn("Europe/Berlin", "dmy")), Is.Null);
                Assert.That(RuleDisplayBase.DisplayLastModified(rule, UserIn("Europe/Berlin", "dmy")), Is.Empty);
                Assert.That(RuleDisplayBase.DisplayLastModified(rule, null), Is.Empty);
                Assert.That(new RuleDisplayCsv(UserIn("Europe/Berlin", "dmy")).DisplayLastModifiedCsv(rule), Is.EqualTo("\"\","));
            });
        }

        [Test]
        public void DisplayLastModifiedCsv_IsAnIsoDayInTheDisplayZone()
        {
            Rule rule = RuleModifiedAt(kLateUtcChange);

            Assert.Multiple(() =>
            {
                Assert.That(new RuleDisplayCsv(UserIn("Europe/Berlin", "dmy")).DisplayLastModifiedCsv(rule), Is.EqualTo("\"2026-07-15\","));
                Assert.That(new RuleDisplayCsv(UserIn("America/New_York", "mdy")).DisplayLastModifiedCsv(rule), Is.EqualTo("\"2026-07-14\","));
            });
        }

        private static Rule RuleModifiedAt(DateTime changeTime)
        {
            return new Rule
            {
                RemovedImport = new ImportControl { StartTime = changeTime },
                Metadata = new RuleMetadata { CreatedImport = new ImportControl { StartTime = kCreatedEarlier } }
            };
        }

        private static SimulatedUserConfig UserIn(string timeZone, string dateTimeFormat)
        {
            return new SimulatedUserConfig { InstallationTimeZone = "Europe/Berlin", UserTimeZone = timeZone, DateTimeFormat = dateTimeFormat };
        }
    }
}
