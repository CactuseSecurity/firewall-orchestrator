using System.Globalization;
using System.Text.Json;
using FWO.Basics;

namespace FWO.Data.Workflow
{
    /// <summary>
    /// Identifies who introduced a time object: a workflow participant or the network modelling.
    /// </summary>
    public enum TimeObjectOrigin
    {
        /// <summary>The original requester.</summary>
        Requester,
        /// <summary>An approver or responsible approval department.</summary>
        Approver,
        /// <summary>The network modelling; its names get no origin suffix.</summary>
        Modelling,
        /// <summary>A planner renaming the time object; the name is used as entered, without origin suffix.</summary>
        Planner
    }

    /// <summary>
    /// Parses configured time-object suffixes and builds consistent display names.
    /// </summary>
    public static class TimeObjectNamingHelper
    {
        /// <summary>
        /// Parses the serialized origin-to-suffix configuration, using empty suffixes for missing or invalid values.
        /// </summary>
        /// <param name="serializedSuffixes">The serialized suffix configuration.</param>
        /// <returns>A case-insensitive dictionary containing the supported origins.</returns>
        public static Dictionary<string, string> ParseSuffixes(string? serializedSuffixes)
        {
            Dictionary<string, string> suffixes = new(StringComparer.OrdinalIgnoreCase)
            {
                [TimeObjectOrigin.Requester.ToString().ToLowerInvariant()] = "",
                [TimeObjectOrigin.Approver.ToString().ToLowerInvariant()] = ""
            };
            if (!string.IsNullOrWhiteSpace(serializedSuffixes))
            {
                try
                {
                    Dictionary<string, string>? configured = JsonSerializer.Deserialize<Dictionary<string, string>>(serializedSuffixes);
                    if (configured != null)
                    {
                        foreach ((string key, string value) in configured)
                        {
                            if (Enum.TryParse<TimeObjectOrigin>(key, true, out TimeObjectOrigin origin))
                            {
                                suffixes[origin.ToString().ToLowerInvariant()] = value ?? "";
                            }
                        }
                    }
                }
                catch (JsonException)
                {
                    // Keep the empty defaults for malformed or legacy configuration.
                }
            }
            return suffixes;
        }

        /// <summary>
        /// Adds the configured suffix for an origin unless the name already ends in any configured suffix.
        /// </summary>
        /// <param name="baseName">The existing time-object name.</param>
        /// <param name="origin">The origin to use when a suffix is needed.</param>
        /// <param name="suffixes">The configured origin suffixes.</param>
        /// <returns>The unchanged or suffixed name.</returns>
        public static string BuildDisplayName(string? baseName, TimeObjectOrigin? origin,
            IReadOnlyDictionary<string, string>? suffixes)
        {
            if (string.IsNullOrWhiteSpace(baseName) || suffixes == null)
            {
                return baseName ?? "";
            }

            if (HasConfiguredSuffix(baseName, suffixes))
            {
                return baseName;
            }

            if (!origin.HasValue)
            {
                return baseName;
            }

            string key = origin.Value.ToString().ToLowerInvariant();
            return suffixes.TryGetValue(key, out string? suffix) && !string.IsNullOrEmpty(suffix)
                ? baseName + suffix
                : baseName;
        }

        private static bool HasConfiguredSuffix(string baseName, IReadOnlyDictionary<string, string> suffixes)
        {
            return suffixes.Values
                .Where(suffix => !string.IsNullOrEmpty(suffix))
                .Any(suffix => baseName.EndsWith(suffix, StringComparison.Ordinal));
        }

        /// <summary>
        /// Builds the conventional date-based fallback name of two instants on the clock of the given zone. Flow
        /// creation persists this name, so callers that show it in advance pass the same zone, the installation zone.
        /// </summary>
        /// <param name="start">The start instant of the validity interval.</param>
        /// <param name="end">The end instant of the validity interval.</param>
        /// <param name="precision">The configured display precision.</param>
        /// <param name="zone">The zone whose clock the name shows.</param>
        /// <returns>A date-based name, including open-bound markers where applicable.</returns>
        public static string BuildDateBasedName(DateTime? start, DateTime? end, string precision, TimeZoneInfo zone)
        {
            DateTime? startClock = start.HasValue ? FwoTime.Local(start.Value, zone) : null;
            DateTime? endClock = end.HasValue ? FwoTime.Local(end.Value, zone) : null;
            return BuildDateBasedName(startClock, endClock, precision);
        }

        /// <summary>
        /// Builds the conventional date-based fallback name of two clock readings using the configured precision.
        /// An open start at date precision whose end lies within its day, such as the default end time of the editor,
        /// is marked "&lt;=", because the object is still valid on that day; a midnight end stays exclusive ("&lt;").
        /// </summary>
        /// <param name="start">The start of the validity interval.</param>
        /// <param name="end">The end of the validity interval.</param>
        /// <param name="precision">The configured display precision.</param>
        /// <returns>A date-based name, including open-bound markers where applicable.</returns>
        public static string BuildDateBasedName(DateTime? start, DateTime? end, string precision)
        {
            string Format(DateTime value) => precision switch
            {
                FlowIntegrationTimePrecisionOptions.Date => value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                FlowIntegrationTimePrecisionOptions.Hours => value.ToString("yyyy-MM-dd HH 'h'", CultureInfo.InvariantCulture),
                FlowIntegrationTimePrecisionOptions.Minutes => value.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                _ => value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
            };

            if (start.HasValue && end.HasValue)
            {
                return $"{Format(start.Value)} - {Format(end.Value)}";
            }
            if (start.HasValue)
            {
                return $">= {Format(start.Value)}";
            }
            if (!end.HasValue)
            {
                return "";
            }
            bool endsWithinDay = precision == FlowIntegrationTimePrecisionOptions.Date && end.Value.TimeOfDay != TimeSpan.Zero;
            string endMarker = endsWithinDay ? "<=" : "<";
            return $"{endMarker} {Format(end.Value)}";
        }
    }

    /// <summary>
    /// Rules for the period of a time object that hold for its name, its display and its storage alike.
    /// </summary>
    public static class TimeObjectPeriodHelper
    {
        /// <summary>
        /// The start a new time object is stored with: a start that is not in the future means "at once" (null), as a
        /// firewall treats a past start like an immediate one. So requests with different past starts and the same end
        /// share one time object. Without end the start is kept, as the time object needs at least one bound; so is a start
        /// after the end, for the check of the period to refuse it.
        /// </summary>
        /// <param name="start">The entered start, null for "at once".</param>
        /// <param name="end">The entered end, null for "never ends".</param>
        /// <param name="now">The current instant.</param>
        public static DateTime? EffectiveStart(DateTime? start, DateTime? end, DateTime now)
        {
            if (start is not DateTime entered || end is not DateTime until || FwoTime.Utc(entered) > FwoTime.Utc(until))
            {
                return start;
            }
            return FwoTime.Utc(entered) <= FwoTime.Utc(now) ? null : start;
        }

        /// <summary>
        /// A clock reading on the last day an end bound includes: an end at midnight belongs to the day before.
        /// </summary>
        /// <param name="endClock">The end bound as clock reading.</param>
        public static DateTime OnLastValidDay(DateTime endClock) => endClock.TimeOfDay == TimeSpan.Zero ? endClock.AddDays(-1) : endClock;
    }

    /// <summary>
    /// Formats time-object values according to the configured precision.
    /// </summary>
    public static class TimeObjectDisplayHelper
    {
        /// <summary>
        /// Formats one validity boundary and converts a date-precision end boundary to its inclusive date.
        /// </summary>
        /// <param name="value">The stored validity boundary.</param>
        /// <param name="precision">The configured time-object precision.</param>
        /// <param name="isEndDate">Whether the boundary is the end of the validity interval.</param>
        /// <param name="dateFormat">The date portion format used by the caller.</param>
        /// <returns>The formatted value, or an empty string when no value is present.</returns>
        public static string FormatValue(DateTime? value, string precision, bool isEndDate, string dateFormat)
        {
            if (!value.HasValue)
            {
                return "";
            }

            DateTime date = value.Value;
            string normalizedPrecision = precision.Trim().ToLowerInvariant();
            if (normalizedPrecision == FlowIntegrationTimePrecisionOptions.Date)
            {
                if (isEndDate)
                {
                    date = TimeObjectPeriodHelper.OnLastValidDay(date);
                }
                return date.ToString(dateFormat, CultureInfo.InvariantCulture);
            }

            return normalizedPrecision switch
            {
                FlowIntegrationTimePrecisionOptions.Hours => date.ToString($"{dateFormat} H 'h'", CultureInfo.InvariantCulture),
                FlowIntegrationTimePrecisionOptions.Minutes => date.ToString($"{dateFormat} HH:mm", CultureInfo.InvariantCulture),
                _ => date.ToString($"{dateFormat} HH:mm:ss", CultureInfo.InvariantCulture)
            };
        }

        /// <summary>
        /// Formats one validity boundary, stored as instant, on the clock of the given zone (see
        /// <see cref="FormatValue(DateTime?, string, bool, string)"/>).
        /// </summary>
        /// <param name="value">The stored validity boundary.</param>
        /// <param name="precision">The configured time-object precision.</param>
        /// <param name="isEndDate">Whether the boundary is the end of the validity interval.</param>
        /// <param name="dateFormat">The date portion format, usually the reader's date pattern.</param>
        /// <param name="zone">The zone whose clock is shown, usually the reader's display zone.</param>
        /// <returns>The formatted value, or an empty string when no value is present.</returns>
        public static string FormatInstant(DateTime? value, string precision, bool isEndDate, string dateFormat, TimeZoneInfo zone)
        {
            DateTime? clock = value.HasValue ? FwoTime.Local(value.Value, zone) : null;
            return FormatValue(clock, precision, isEndDate, dateFormat);
        }

        /// <summary>
        /// Aligns a clock reading entered in a time-object editor to the configured precision: hours drop minutes and
        /// seconds, minutes drop seconds. A date-precision bound keeps its time of day, because the editor sets it to the
        /// start or end of the day.
        /// </summary>
        /// <param name="clock">The clock reading of the editor.</param>
        /// <param name="precision">The configured time-object precision.</param>
        /// <returns>The aligned clock reading, without fractions of a second.</returns>
        public static DateTime AlignClock(DateTime clock, string precision)
        {
            return precision.Trim().ToLowerInvariant() switch
            {
                FlowIntegrationTimePrecisionOptions.Hours => new DateTime(clock.Year, clock.Month, clock.Day, clock.Hour, 0, 0, clock.Kind),
                FlowIntegrationTimePrecisionOptions.Minutes => new DateTime(clock.Year, clock.Month, clock.Day, clock.Hour, clock.Minute, 0, clock.Kind),
                _ => new DateTime(clock.Year, clock.Month, clock.Day, clock.Hour, clock.Minute, clock.Second, clock.Kind)
            };
        }
    }
}
