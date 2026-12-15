using System.Globalization;

namespace FWO.Basics;

/// <summary>Conversions at the boundary between instants, local clock readings and calendar dates.</summary>
public static class FwoTime
{
    private const int kMaxGapMinutes = 24 * 60;

    /// <summary>List portable IANA identifiers, including on Windows development machines.</summary>
    public static IReadOnlyList<string> ZoneNames { get; } = TimeZoneInfo.GetSystemTimeZones()
        .Select(zone => TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, out string? id) ? id : zone.Id)
        .Append("UTC").Distinct().Order(StringComparer.Ordinal).ToList().AsReadOnly();

    /// <summary>
    /// Whether the name is an IANA time zone known to the server. Windows zone ids are refused, because the importer
    /// only reads IANA names.
    /// </summary>
    public static bool IsIanaZone(string? name) => !string.IsNullOrWhiteSpace(name)
        && (ZoneNames.Contains(name, StringComparer.Ordinal) || (name.Contains('/') && TimeZoneInfo.TryFindSystemTimeZoneById(name, out _)));

    /// <summary>Use the installation zone when a personal preference is absent or unavailable.</summary>
    public static TimeZoneInfo Resolve(string? name, TimeZoneInfo fallback)
    {
        return !string.IsNullOrWhiteSpace(name) && TimeZoneInfo.TryFindSystemTimeZoneById(name, out TimeZoneInfo? zone)
            ? zone : fallback;
    }

    /// <summary>Unlabelled instants from legacy clients use UTC. Local values carry an actual offset.</summary>
    public static DateTime Utc(DateTime instant) => instant.Kind == DateTimeKind.Local
        ? instant.ToUniversalTime() : DateTime.SpecifyKind(instant, DateTimeKind.Utc);

    /// <summary>Normalize a nullable instant without inventing a value for an absent timestamp.</summary>
    public static DateTime? Utc(DateTime? instant) => instant.HasValue ? Utc(instant.Value) : null;

    /// <summary>Compare REST filters by instant regardless of the supplied offset.</summary>
    public static bool Matches(DateTime? instant, DateTime? filter) => filter == null || Utc(instant) == Utc(filter);

    /// <summary>Return the date component of a calendar field without shifting its midnight.</summary>
    public static DateOnly? CalendarDate(DateTime? value) => value.HasValue ? DateOnly.FromDateTime(value.Value) : null;

    /// <summary>Convert an instant to a clock reading suitable for a local date/time editor.</summary>
    public static DateTime Local(DateTime instant, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(new DateTimeOffset(Utc(instant)), zone).DateTime;

    /// <summary>Run missing clock readings at the first valid minute and repeated ones at their first occurrence.</summary>
    public static DateTimeOffset ToInstant(DateTime wallClock, TimeZoneInfo zone)
    {
        DateTime local = DateTime.SpecifyKind(wallClock, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(local))
        {
            local = new DateTime(local.Year, local.Month, local.Day, local.Hour, local.Minute, 0, DateTimeKind.Unspecified);
            for (int minute = 0; minute < kMaxGapMinutes && zone.IsInvalidTime(local); minute++)
            {
                local = local.AddMinutes(1);
            }
        }
        TimeSpan offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset);
    }

    /// <summary>Machine-readable instants always carry an explicit UTC designator.</summary>
    public static string Iso(DateTime instant) => Utc(instant).ToString("O", CultureInfo.InvariantCulture);
}
