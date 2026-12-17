using FWO.Basics;
using FWO.Data;
using Newtonsoft.Json;
using System.Text.Json.Serialization;


namespace FWO.Data.Report
{
    public class ReportSchedule
    {
        [JsonProperty("report_schedule_id"), JsonPropertyName("report_schedule_id")]
        public int Id { get; set; }

        [JsonProperty("report_schedule_name"), JsonPropertyName("report_schedule_name")]
        public string Name { get; set; } = "";

        // the API returns null for a user outside the tenant of the caller (SEC-19)
        private UiUser scheduleOwningUser = new();

        [JsonProperty("report_schedule_owner_user"), JsonPropertyName("report_schedule_owner_user")]
        public UiUser ScheduleOwningUser
        {
            get => scheduleOwningUser;
            set => scheduleOwningUser = value ?? new UiUser();
        }

        [JsonProperty("report_schedule_start_time"), JsonPropertyName("report_schedule_start_time")]
        public DateTime StartTime { get; set => field = DateTime.SpecifyKind(value, DateTimeKind.Unspecified); }

        [JsonProperty("report_schedule_repeat"), JsonPropertyName("report_schedule_repeat")]
        public int RepeatOffset { get; set; } = 1;

        [JsonProperty("report_schedule_every"), JsonPropertyName("report_schedule_every")]
        public SchedulerInterval RepeatInterval { get; set; }

        [JsonProperty("report_schedule_template"), JsonPropertyName("report_schedule_template")]
        public ReportTemplate Template { get; set; } = new();

        [JsonProperty("report_schedule_formats"), JsonPropertyName("report_schedule_formats")]
        public List<FileFormat> OutputFormat { get; set; } = [];

        [JsonProperty("report_schedule_active"), JsonPropertyName("report_schedule_active")]
        public bool Active { get; set; } = true;

        [JsonProperty("report_schedule_counter"), JsonPropertyName("report_schedule_counter")]
        public int Counter { get; set; }

        [JsonProperty("archive"), JsonPropertyName("archive")]
        public bool Archive { get; set; }

        [JsonProperty("notifications"), JsonPropertyName("notifications")]
        public List<FwoNotification> Notifications { get; set; } = [];

        /// <summary>
        /// Checks that a repeating schedule advances: every interval except Never needs an offset of at least 1.
        /// </summary>
        /// <returns>True if the schedule is not repeated or is repeated with a positive offset.</returns>
        public bool HasValidRepeatOffset()
        {
            return RepeatInterval == SchedulerInterval.Never || RepeatOffset > 0;
        }

        public bool Sanitize()
        {
            bool shortened = false;
            Name = Name.SanitizeMand(ref shortened);
            return shortened;
        }
    }
}
