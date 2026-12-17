using FWO.Basics;
using FWO.Data.Report;
using NUnit.Framework;

namespace FWO.Test;

[TestFixture, NonParallelizable]
internal class FwoTimeTest
{
    private static readonly TimeZoneInfo kBerlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

    [TestCase(3, 29, 1, 0, 2)]
    [TestCase(10, 25, 0, 30, 2)]
    [TestCase(12, 14, 1, 30, 1)]
    public void ClockReadingsUseFirstValidInstant(int month, int day, int hour, int minute, int offset)
    {
        using FakeLocalTimeZone host = new(TimeZoneInfo.FindSystemTimeZoneById("America/New_York"));
        DateTime local = new(2026, month, day, 2, 30, 0);
        DateTimeOffset resolved = FwoTime.ToInstant(local, kBerlin);
        Assert.That(resolved.UtcDateTime, Is.EqualTo(new DateTime(2026, month, day, hour, minute, 0, DateTimeKind.Utc)));
        Assert.That(resolved.Offset, Is.EqualTo(TimeSpan.FromHours(offset)));
    }

    [Test]
    public void InstantAndCalendarBoundariesKeepDifferentSemantics()
    {
        using FakeLocalTimeZone host = new(kBerlin);
        DateTime instant = new(2026, 6, 30, 22, 30, 0, DateTimeKind.Utc);
        DateTime local = instant.ToLocalTime();
        Assert.That(FwoTime.Iso(local), Is.EqualTo("2026-06-30T22:30:00.0000000Z"));
        Assert.That(FwoTime.Matches(local, instant), Is.True);
        Assert.That(FwoTime.Matches(null, instant), Is.False);
        Assert.That(FwoTime.Matches(local, null), Is.True);
        Assert.That(FwoTime.CalendarDate(local), Is.EqualTo(new DateOnly(2026, 7, 1)));
        Assert.That(FwoTime.CalendarDate(null), Is.Null);
        Assert.That(FwoTime.Utc((DateTime?)null), Is.Null);
        Assert.That(FwoTime.Utc(DateTime.SpecifyKind(instant, DateTimeKind.Unspecified)).Kind, Is.EqualTo(DateTimeKind.Utc));
        Assert.That(FwoTime.Local(instant, kBerlin).Kind, Is.EqualTo(DateTimeKind.Unspecified));
        Assert.That(new ReportSchedule { StartTime = instant }.StartTime.Kind, Is.EqualTo(DateTimeKind.Unspecified));
    }

    [Test]
    public void UserSettingsOverrideDisplayOnly()
    {
        SimulatedUserConfig settings = new() { InstallationTimeZone = "Europe/Berlin" };
        DateTime instant = new(2026, 7, 1, 0, 30, 0, DateTimeKind.Utc);
        Assert.That(settings.FormatTime(instant), Is.EqualTo("2026-07-01 02:30:00 +02:00"));
        settings.UserTimeZone = "America/New_York";
        settings.DateTimeFormat = "mdy";
        Assert.That(settings.FormatTime((DateTime?)instant), Is.EqualTo("06/30/2026 08:30:00 PM -04:00"));
        Assert.That(settings.FormatWallClock(instant), Is.EqualTo("07/01/2026 12:30:00 AM"));
        Assert.That(settings.FormatDate(new DateOnly(2026, 7, 1)), Is.EqualTo("07/01/2026"));
        settings.UserTimeZone = "Unknown/Zone";
        settings.DateTimeFormat = "dmy";
        Assert.That(settings.FormatTime(instant, false), Is.EqualTo("01.07.2026 02:30:00"));
        Assert.That(settings.FormatWallClock(instant), Is.EqualTo("01.07.2026 00:30:00"));
        Assert.That(settings.FormatTime((DateTime?)null), Is.Empty);
        Assert.That(settings.FormatDate(null), Is.Empty);
        Assert.That(FwoTime.ZoneNames, Does.Contain("UTC"));
        Assert.That(FwoTime.Resolve(null, kBerlin), Is.EqualTo(kBerlin));
        Assert.That(settings.Today(), Is.EqualTo(DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, kBerlin))));
    }

    [TestCase("Europe/Berlin", true)]
    [TestCase("UTC", true)]
    [TestCase("Mars/Base", false)]
    [TestCase("W. Europe Standard Time", false)]
    [TestCase("", false)]
    [TestCase(null, false)]
    public void IsIanaZoneAcceptsOnlyKnownIanaNames(string? name, bool expected)
    {
        Assert.That(FwoTime.IsIanaZone(name), Is.EqualTo(expected));
    }

    [Test]
    public void FormatDayShowsTheCalendarDayOfTheDisplayZoneInTheUserFormat()
    {
        SimulatedUserConfig settings = new() { InstallationTimeZone = "Europe/Berlin", UserTimeZone = "America/New_York", DateTimeFormat = "mdy" };

        Assert.That(settings.FormatDay(new DateTime(2026, 7, 1, 2, 0, 0, DateTimeKind.Utc)), Is.EqualTo("06/30/2026"));
    }

    [Test]
    public void CalendarDayOfAnInstantFollowsTheInstallationOrTheDisplayZone()
    {
        using FakeLocalTimeZone host = new(TimeZoneInfo.Utc);
        SimulatedUserConfig settings = new() { InstallationTimeZone = "Europe/Berlin", UserTimeZone = "America/New_York" };
        DateTime afterBerlinMidnight = new(2026, 6, 30, 22, 30, 0, DateTimeKind.Utc);
        DateTime afterNewYorkMidnight = new(2026, 7, 1, 4, 30, 0, DateTimeKind.Utc);
        Assert.Multiple(() =>
        {
            Assert.That(settings.InstallationDate(afterBerlinMidnight), Is.EqualTo(new DateOnly(2026, 7, 1)));
            Assert.That(settings.DisplayDate(afterBerlinMidnight), Is.EqualTo(new DateOnly(2026, 6, 30)));
            Assert.That(settings.DisplayDate(afterNewYorkMidnight), Is.EqualTo(new DateOnly(2026, 7, 1)));
            Assert.That(settings.InstallationDate(DateTime.SpecifyKind(afterBerlinMidnight, DateTimeKind.Unspecified)), Is.EqualTo(new DateOnly(2026, 7, 1)));
        });
    }
}
