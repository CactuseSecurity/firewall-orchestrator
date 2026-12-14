using FWO.Basics;
using FWO.Data.Report;

namespace FWO.Report.Filter;

public partial class DynGraphqlQuery
{
    internal TimeZoneInfo UserZone { get; private init; } = TimeZoneInfo.Utc;
    internal TimeZoneInfo InstallationZone { get; private init; } = TimeZoneInfo.Utc;

    /// <summary>Resolve dates for a report and its sidebar with identical zone settings.</summary>
    public static DynGraphqlQuery ForTimeZone(FWO.Config.Api.UserConfig userConfig) => new("")
    {
        UserZone = userConfig.DisplayZone(),
        InstallationZone = userConfig.InstallationZone()
    };

    /// <summary>Calendar deadlines use the installation date even when a report is viewed elsewhere.</summary>
    private DateOnly InstallationToday() => DateOnly.FromDateTime(FwoTime.Local(DateTime.UtcNow, InstallationZone));

    /// <summary>Legacy templates can carry an installation clock reading without an offset.</summary>
    public string FixedInstant(DateTime value) => value.Kind == DateTimeKind.Unspecified
        ? FwoTime.Iso(FwoTime.ToInstant(value, InstallationZone).UtcDateTime) : FwoTime.Iso(value);

    /// <summary>Interpret relative ranges on the user's calendar and convert each boundary separately across DST.</summary>
    public (string Start, string Stop) ResolveUtcRange(TimeFilter filter, DateTime? nowUtc = null)
    {
        if (filter.TimeRangeType == TimeRangeType.Fixeddates)
        {
            return (filter.OpenStart ? FwoTime.Iso(DateTime.MinValue) : FixedInstant(filter.StartTime),
                filter.OpenEnd ? FwoTime.Iso(DateTime.MaxValue) : FixedInstant(filter.EndTime));
        }

        DateTime now = nowUtc ?? DateTime.UtcNow;
        DateTime localNow = FwoTime.Local(now, UserZone);
        (DateTime start, DateTime stop) = ResolveBounds(filter, localNow);
        string end = filter.TimeRangeType == TimeRangeType.Interval ? FwoTime.Iso(now) : LocalBoundary(stop);
        return (LocalBoundary(start), end);
    }

    /// <summary>Convert a local date or date and time to an ISO 8601 report bound.</summary>
    private string LocalBoundary(DateTime local)
    {
        return FwoTime.Iso(FwoTime.ToInstant(local, UserZone).UtcDateTime);
    }
}
