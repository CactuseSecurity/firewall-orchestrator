using FWO.Config.Api;
using FWO.Data.Middleware;
using FWO.Data.Modelling;

namespace FWO.Ui.Services;

/// <summary>Texts for time object names that may not be used.</summary>
public static class TimeObjectNameMessages
{
    /// <summary>
    /// The message for a name that may not be used: too long, taken by a time object with another period (with that
    /// period, if the time object belongs to the same ticket), no free name found, or a period that starts after it ends.
    /// </summary>
    /// <param name="result">The result of the check.</param>
    /// <param name="userConfig">The user config, for texts and time format.</param>
    public static string Text(TimeObjectNameResult result, UserConfig userConfig)
    {
        return result.Status switch
        {
            TimeObjectNameStatus.TooLong => userConfig.GetText("E5135"),
            TimeObjectNameStatus.InvalidPeriod => userConfig.GetText("E5119"),
            TimeObjectNameStatus.TakenWithOtherPeriod => $"{userConfig.GetText("E5136")} {PeriodInTicket(result.Conflict, userConfig)}".TrimEnd(),
            _ => userConfig.GetText("E5137")
        };
    }

    /// <summary>
    /// The stored name of a time object as it is shown: a name longer than Check Point accepts is followed by a hint,
    /// e.g. for tickets from before the length check or for time objects of the Flow catalog.
    /// </summary>
    /// <param name="name">The stored name.</param>
    /// <param name="userConfig">The user config, for the hint text.</param>
    public static string WithLengthHint(string? name, UserConfig userConfig)
    {
        return ModellingTimeObjectNaming.IsTooLong(name) ? $"{name} ({userConfig.GetText("time_object_name_too_long")})" : name ?? "";
    }

    private static string PeriodInTicket(TimeObjectNameEntry? conflict, UserConfig userConfig)
    {
        List<string> bounds = [];
        if (conflict?.StartTime is DateTime start)
        {
            bounds.Add($"{userConfig.GetText("valid_from")} {userConfig.FormatTime(start)}");
        }
        if (conflict?.EndTime is DateTime end)
        {
            bounds.Add($"{userConfig.GetText("valid_to")} {userConfig.FormatTime(end)}");
        }
        return bounds.Count == 0 ? "" : $"{userConfig.GetText("time_object_in_ticket")}: {string.Join(", ", bounds)}";
    }
}
