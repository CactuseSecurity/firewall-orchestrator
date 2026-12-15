using FWO.Basics;
using Newtonsoft.Json;
using System.Globalization;
using System.Text.Json.Serialization;

namespace FWO.Config.Api.Data;

public partial class ConfigData
{
    [JsonProperty("installationTimeZone"), JsonPropertyName("installationTimeZone")]
    public string InstallationTimeZone { get; set; } = "";

    [JsonProperty("userTimeZone"), JsonPropertyName("userTimeZone"), UserConfigData]
    public string UserTimeZone { get; set; } = "";

    [JsonProperty("dateTimeFormat"), JsonPropertyName("dateTimeFormat"), UserConfigData]
    public string DateTimeFormat { get; set; } = "iso";

    /// <summary>Resolve the common wall clock for jobs and calendar rules.</summary>
    public TimeZoneInfo InstallationZone(TimeZoneInfo? fallback = null) =>
        FwoTime.Resolve(InstallationTimeZone, fallback ?? TimeZoneInfo.Utc);

    /// <summary>Personal display preferences never change the time zone used by automated jobs.</summary>
    public TimeZoneInfo DisplayZone() => FwoTime.Resolve(UserTimeZone, InstallationZone());

    /// <summary>Determine the current installation date independently of the process time zone.</summary>
    public DateOnly Today() => InstallationDate(DateTime.UtcNow);

    /// <summary>Return the calendar day of an instant in the installation zone, e.g. for texts sent to other people.</summary>
    public DateOnly InstallationDate(DateTime instant) => DateOnly.FromDateTime(FwoTime.Local(instant, InstallationZone()));

    /// <summary>Return the calendar day of an instant in the user's display zone.</summary>
    public DateOnly DisplayDate(DateTime instant) => DateOnly.FromDateTime(FwoTime.Local(instant, DisplayZone()));

    /// <summary>Use only supported numeric formats, regardless of UI language or server culture.</summary>
    public string DatePattern() => DateTimeFormat switch
    {
        "dmy" => "dd.MM.yyyy",
        "mdy" => "MM/dd/yyyy",
        _ => "yyyy-MM-dd"
    };

    /// <summary>Format a calendar date without converting it to an instant.</summary>
    public string FormatDate(DateOnly? date) => date?.ToString(DatePattern(), CultureInfo.InvariantCulture) ?? "";

    /// <summary>Format the calendar day of an instant in the user's display zone and date format.</summary>
    public string FormatDay(DateTime instant) => FormatDate(DisplayDate(instant));

    /// <summary>Show a fixed report selection in the display zone, including legacy installation times.</summary>
    public string FormatReportTime(DateTime selection) => FormatTime(FWO.Data.Report.TimeFilter.FixedUtc(selection, InstallationZone()));

    /// <summary>Show a recurring wall clock without shifting it to a personal zone.</summary>
    public string FormatWallClock(DateTime value) =>
        value.ToString(DatePattern() + (DateTimeFormat == "mdy" ? " hh:mm:ss tt" : " HH:mm:ss"), CultureInfo.InvariantCulture);

    /// <summary>Display a strongly typed UTC timestamp.</summary>
    public string FormatTime(DateTime instant, bool includeOffset = true) =>
        FormatTime(new DateTimeOffset(FwoTime.Utc(instant)), includeOffset);

    /// <summary>Show an instant in the user's zone with the offset applicable on that day.</summary>
    public string FormatTime(DateTime? instant, bool includeOffset = true) =>
        instant.HasValue ? FormatTime(new DateTimeOffset(FwoTime.Utc(instant.Value)), includeOffset) : "";

    /// <summary>Format an offset-bearing instant in the user's zone.</summary>
    public string FormatTime(DateTimeOffset instant, bool includeOffset = true)
    {
        string clock = DateTimeFormat == "mdy" ? " hh:mm:ss tt" : " HH:mm:ss";
        string pattern = DatePattern() + clock + (includeOffset ? " zzz" : "");
        return TimeZoneInfo.ConvertTime(instant, DisplayZone()).ToString(pattern, CultureInfo.InvariantCulture);
    }
}
