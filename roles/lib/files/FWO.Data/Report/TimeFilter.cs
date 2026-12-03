using System.Text.Json.Serialization;
using Newtonsoft.Json;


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

        [JsonProperty("report_time"), JsonPropertyName("report_time")]
        public DateTime ReportTime { get; set; } = DateTime.Now.AddSeconds(-DateTime.Now.Second);

        [JsonProperty("timerange_type"), JsonPropertyName("timerange_type")]
        public TimeRangeType TimeRangeType { get; set; } = TimeRangeType.Shortcut;

        [JsonProperty("shortcut_range"), JsonPropertyName("shortcut_range")]
        public string TimeRangeShortcut { get; set; } = "this year";

        [JsonProperty("offset"), JsonPropertyName("offset")]
        // Number of interval units (days/weeks/months/years) to shift relative time windows.
        public int Offset { get; set; } = 0;

        [JsonProperty("interval"), JsonPropertyName("interval")]
        public SchedulerInterval Interval { get; set; } = SchedulerInterval.Days;

        [JsonProperty("start_time"), JsonPropertyName("start_time")]
        public DateTime StartTime { get; set; } = DateTime.Now.AddSeconds(-DateTime.Now.Second);

        [JsonProperty("open_start"), JsonPropertyName("open_start")]
        public bool OpenStart { get; set; } = false;

        [JsonProperty("end_time"), JsonPropertyName("end_time")]
        public DateTime EndTime { get; set; } = DateTime.Now.AddSeconds(-DateTime.Now.Second);

        [JsonProperty("open_end"), JsonPropertyName("open_end")]
        public bool OpenEnd { get; set; } = false;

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
