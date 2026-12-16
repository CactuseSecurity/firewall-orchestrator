using BlazorTable;
using FWO.Ui.Shared;
using NUnit.Framework;

namespace FWO.Test;

[TestFixture]
internal class DisplayDateFilterTest
{
    private static readonly TimeZoneInfo kBerlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

    /// <summary>The selected day starts inclusively and ends at the next local midnight, even across DST.</summary>
    [TestCase(3, 29, 23, 23)]
    [TestCase(7, 15, 22, 24)]
    [TestCase(10, 25, 22, 25)]
    public void FilterUsesBothDisplayMidnights(int month, int day, int startHour, int duration)
    {
        DateOnly date = new(2026, month, day);
        DateTime start = new(2026, month, day - 1, startHour, 0, 0, DateTimeKind.Utc);
        DateTime end = start.AddHours(duration);
        DateTime?[] events = [null, start.AddTicks(-1), start, start.AddMinutes(30), end.AddTicks(-1), end];

        IEnumerable<DateTime?> Matches(NumberCondition condition)
        {
            DisplayDateFilter<DateTime?>.Selection selection = new(date, condition, kBerlin, value => value);
            return events.Where(selection.Predicate().Compile());
        }

        Assert.That(Matches(NumberCondition.IsEqualTo), Is.EqualTo(events[2..5]));
        Assert.That(Matches(NumberCondition.IsNotEqualTo), Is.EqualTo(new[] { events[1], end }));
        Assert.That(Matches(NumberCondition.IsGreaterThanOrEqualTo), Is.EqualTo(events[2..]));
        Assert.That(Matches(NumberCondition.IsGreaterThan), Is.EqualTo(events[5..]));
        Assert.That(Matches(NumberCondition.IsLessThanOrEqualTo), Is.EqualTo(events[1..5]));
        Assert.That(Matches(NumberCondition.IsLessThan), Is.EqualTo(events[1..2]));
        Assert.That(Matches(NumberCondition.IsNull), Is.EqualTo(events[..1]));
        Assert.That(Matches(NumberCondition.IsNotNull), Is.EqualTo(events[1..]));
    }

    /// <summary>Both 02:30 readings belong to one local day.</summary>
    [Test]
    public void RepeatedHourIncludesBothOccurrences()
    {
        DisplayDateFilter<DateTime>.Selection selection = new(new DateOnly(2026, 10, 25), NumberCondition.IsEqualTo, kBerlin, value => value);
        DateTime first = new(2026, 10, 25, 0, 30, 0, DateTimeKind.Utc);
        Func<DateTime, bool> matches = selection.Predicate().Compile();
        Assert.That(matches(first), Is.True);
        Assert.That(matches(first.AddHours(1)), Is.True);
    }
}
