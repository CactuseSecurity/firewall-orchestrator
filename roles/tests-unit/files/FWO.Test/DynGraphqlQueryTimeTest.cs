using FWO.Basics;
using FWO.Data;
using FWO.Data.Report;
using FWO.Report.Filter;
using NUnit.Framework;

namespace FWO.Test;

[TestFixture, NonParallelizable]
internal class DynGraphqlQueryTimeTest
{
    private readonly SimulatedUserConfig user = new() { UserTimeZone = "Europe/Berlin", InstallationTimeZone = "America/New_York" };

    [TestCase(3, 29, "2026-03-28T23:00:00.0000000Z", "2026-03-29T22:00:00.0000000Z")]
    [TestCase(10, 25, "2026-10-24T22:00:00.0000000Z", "2026-10-25T23:00:00.0000000Z")]
    public void TodaySpansTheWholeUserDayAcrossDst(int month, int day, string start, string end)
    {
        using FakeLocalTimeZone host = new(TimeZoneInfo.Utc);
        TimeFilter filter = new() { TimeRangeShortcut = "today" };
        DateTime now = new(2026, month, day, 12, 0, 0, DateTimeKind.Utc);
        Assert.That(DynGraphqlQuery.ForTimeZone(user).ResolveUtcRange(filter, now), Is.EqualTo((start, end)));
    }

    [Test]
    public void IntervalRetainsPrecisionAndTheActualOccurrenceOfTheRepeatedHour()
    {
        DateTime now = new DateTime(2026, 10, 25, 1, 15, 0, DateTimeKind.Utc).AddTicks(123);
        TimeFilter filter = new() { TimeRangeType = TimeRangeType.Interval, Interval = SchedulerInterval.Days, Offset = 1 };
        Assert.That(DynGraphqlQuery.ForTimeZone(user).ResolveUtcRange(filter, now),
            Is.EqualTo(("2026-10-24T00:15:00.0000123Z", "2026-10-25T01:15:00.0000123Z")));
    }

    [Test]
    public void FixedDatesPreserveInstantsAndResolveLegacyTemplatesInInstallationZone()
    {
        DateTime local = new(2026, 7, 10, 10, 0, 0);
        TimeFilter filter = new()
        {
            TimeRangeType = TimeRangeType.Fixeddates,
            StartTime = local,
            EndTime = DateTime.SpecifyKind(local.AddHours(5), DateTimeKind.Utc),
            OpenStart = false,
            OpenEnd = false
        };
        DynGraphqlQuery query = DynGraphqlQuery.ForTimeZone(user);
        Assert.That(query.ResolveUtcRange(filter), Is.EqualTo(("2026-07-10T14:00:00.0000000Z", "2026-07-10T15:00:00.0000000Z")));
        filter.OpenStart = filter.OpenEnd = true;
        Assert.That(query.ResolveUtcRange(filter), Is.EqualTo((FwoTime.Iso(DateTime.MinValue), FwoTime.Iso(DateTime.MaxValue))));
    }

    [Test]
    public void RuleReportIncludesJustCompletedImportWithUtcServerAndBerlinPicker()
    {
        using FakeLocalTimeZone host = new(TimeZoneInfo.Utc);
        DateTime imported = new(2026, 7, 10, 10, 0, 26, DateTimeKind.Utc);
        DateTime selection = FwoTime.Local(imported.AddSeconds(1), user.DisplayZone());
        ReportTemplate template = new() { Filter = "" };
        template.ReportParams.ReportType = (int)ReportType.Rules;
        template.ReportParams.TimeFilter.IsShortcut = false;
        template.ReportParams.TimeFilter.ReportTime = FwoTime.ToInstant(selection, user.DisplayZone()).UtcDateTime;
        DynGraphqlQuery query = Compiler.Compile(template, user);
        Assert.That(query.ReportTimeString, Is.EqualTo("2026-07-10T10:00:27.0000000Z"));
    }
}
