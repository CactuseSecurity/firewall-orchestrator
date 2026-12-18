using FWO.Basics;
using Newtonsoft.Json;
using System.Globalization;
using System.Text.Json.Serialization;

namespace FWO.Data.Modelling
{
    /// <summary>
    /// Validity of modelled connections: a named period of calendar days, from the start of its start date (or at once)
    /// to the end of its end date. Time objects belong to no app, so connections of several apps may use the same one;
    /// the app they were created in only decides in which library they are listed.
    /// </summary>
    public class ModellingTimeObject
    {
        private const int kLastHour = 23;
        private const int kLastMinute = 59;
        private const string kDateFormat = "yyyy-MM-dd";

        [JsonProperty("id"), JsonPropertyName("id")]
        public int Id { get; set; }

        /// <summary>Generated name, also used on the firewall.</summary>
        [JsonProperty("name"), JsonPropertyName("name")]
        public string Name { get; set; } = "";

        /// <summary>First day of the validity; null if the connection is valid at once.</summary>
        [JsonProperty("start_date"), JsonPropertyName("start_date")]
        public DateOnly? StartDate { get; set; }

        /// <summary>Last day of the validity, valid until its end (23:59).</summary>
        [JsonProperty("end_date"), JsonPropertyName("end_date")]
        public DateOnly EndDate { get; set; }

        /// <summary>App the time object was created in.</summary>
        [JsonProperty("app_id"), JsonPropertyName("app_id")]
        public int? AppId { get; set; }

        [JsonProperty("creator"), JsonPropertyName("creator")]
        public string? Creator { get; set; }

        [JsonProperty("creation_date"), JsonPropertyName("creation_date")]
        public DateTime? CreationDate { get; set; }

        /// <summary>
        /// Whether the time object was deleted in FWO: it is kept for the removed connections using it, and its name stays
        /// taken; creating one with the same period again reactivates it.
        /// </summary>
        [JsonProperty("removed"), JsonPropertyName("removed")]
        public bool Removed { get; set; }

        [JsonProperty("removal_date"), JsonPropertyName("removal_date")]
        public DateTime? RemovalDate { get; set; }

        public ModellingTimeObject()
        { }

        public ModellingTimeObject(ModellingTimeObject timeObject)
        {
            Id = timeObject.Id;
            Name = timeObject.Name;
            StartDate = timeObject.StartDate;
            EndDate = timeObject.EndDate;
            AppId = timeObject.AppId;
            Creator = timeObject.Creator;
            CreationDate = timeObject.CreationDate;
            Removed = timeObject.Removed;
            RemovalDate = timeObject.RemovalDate;
        }

        /// <summary>Whether the time object covers the given period.</summary>
        public bool HasPeriod(DateOnly? startDate, DateOnly endDate) => StartDate == startDate && EndDate == endDate;

        /// <summary>Whether the validity has ended before the given day.</summary>
        public bool IsExpired(DateOnly today) => HasEnded(EndDate, today);

        /// <summary>Whether a validity with the given end date has ended before the given day, so that it never applies any more.</summary>
        public static bool HasEnded(DateOnly endDate, DateOnly today) => endDate < today;

        /// <summary>
        /// A start that is not in the future means "at once": the firewall treats a past start like an immediate one,
        /// and the same period is not stored twice.
        /// </summary>
        public static DateOnly? NormalizedStart(DateOnly? startDate, DateOnly today) => startDate > today ? startDate : null;

        /// <summary>The start as instant: midnight of the start date on the clock of the zone; null if valid at once.</summary>
        public DateTime? StartInstant(TimeZoneInfo zone) =>
            StartDate is DateOnly start ? FwoTime.ToInstant(start.ToDateTime(TimeOnly.MinValue), zone).UtcDateTime : null;

        /// <summary>The end as instant: 23:59 of the end date on the clock of the zone, the last minute a firewall can write.</summary>
        public DateTime EndInstant(TimeZoneInfo zone) =>
            FwoTime.ToInstant(EndDate.ToDateTime(new TimeOnly(kLastHour, kLastMinute)), zone).UtcDateTime;

        /// <summary>A date in the form the database accepts, e.g. "2026-12-31".</summary>
        public static string? DbDate(DateOnly? date) => date?.ToString(kDateFormat, CultureInfo.InvariantCulture);
    }
}
