using System.Text.Json.Serialization;
using FWO.Basics;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;


namespace FWO.Data.Report
{
    public enum TimeRangeType
    {
        Shortcut = 0,
        Interval = 1,
        Fixeddates = 2
    }

    public static class TimeRangeShortcuts
    {
        // of course an enum would be better, but there are already values with blanks in the database
        public static readonly IReadOnlyList<string> Ranges =
        [
            "this year",
            "last year",
            "this month",
            "last month",
            "this week",
            "last week",
            "today",
            "yesterday"
        ];
    }

    public class TimeFilter
    {
        [JsonProperty("is_shortcut"), JsonPropertyName("is_shortcut")]
        public bool IsShortcut { get; set; } = true;

        [JsonProperty("shortcut"), JsonPropertyName("shortcut")]
        public string TimeShortcut { get; set; } = "now";

        // Preserve offset-free legacy readings even when the GraphQL serializer normalizes other dates to UTC.
        [Newtonsoft.Json.JsonConverter(typeof(IsoDateTimeConverter))]
        [JsonProperty("report_time"), JsonPropertyName("report_time")]
        public DateTime ReportTime { get; set; } = DateTime.UtcNow;

        [JsonProperty("timerange_type"), JsonPropertyName("timerange_type")]
        public TimeRangeType TimeRangeType { get; set; } = TimeRangeType.Shortcut;

        [JsonProperty("shortcut_range"), JsonPropertyName("shortcut_range")]
        public string TimeRangeShortcut { get; set; } = "this year";

        [JsonProperty("offset"), JsonPropertyName("offset")]
        // Number of interval units (days/weeks/months/years) to shift relative time windows.
        public int Offset { get; set; } = 0;

        [JsonProperty("interval"), JsonPropertyName("interval")]
        public SchedulerInterval Interval { get; set; } = SchedulerInterval.Days;

        [Newtonsoft.Json.JsonConverter(typeof(IsoDateTimeConverter))]
        [JsonProperty("start_time"), JsonPropertyName("start_time")]
        public DateTime StartTime { get; set; } = DateTime.UtcNow;

        [JsonProperty("open_start"), JsonPropertyName("open_start")]
        public bool OpenStart { get; set; } = false;

        [Newtonsoft.Json.JsonConverter(typeof(IsoDateTimeConverter))]
        [JsonProperty("end_time"), JsonPropertyName("end_time")]
        public DateTime EndTime { get; set; } = DateTime.UtcNow;

        [JsonProperty("open_end"), JsonPropertyName("open_end")]
        public bool OpenEnd { get; set; } = false;

        /// <summary>Only legacy fixed times without an offset refer to the installation clock.</summary>
        public static DateTime FixedUtc(DateTime value, TimeZoneInfo installationZone) =>
            value.Kind == DateTimeKind.Unspecified ? FwoTime.ToInstant(value, installationZone).UtcDateTime : FwoTime.Utc(value);

        public TimeFilter()
        { }

        public TimeFilter(TimeFilter source)
        {
            IsShortcut = source.IsShortcut;
            TimeShortcut = source.TimeShortcut;
            ReportTime = source.ReportTime;
            TimeRangeType = source.TimeRangeType;
            TimeRangeShortcut = source.TimeRangeShortcut;
            Offset = source.Offset;
            Interval = source.Interval;
            StartTime = source.StartTime;
            OpenStart = source.OpenStart;
            EndTime = source.EndTime;
            OpenEnd = source.OpenEnd;
        }
    }
}
