using System.Collections.ObjectModel;
using System.Globalization;

namespace FWO.Data.Modelling
{
    /// <summary>
    /// Builds the names of time objects from the naming convention: optionally a fixed prefix, then the end date in the
    /// configured format, e.g. "20261231" or "fwo261231", and optionally a fixed suffix. A time object without end is
    /// named by its start date followed by <see cref="kOpenEndMarker"/>, e.g. "20260301-". A name that is already taken
    /// by an object with another period gets a counter, "20261231_2", or, if the name is too long for it, the counter
    /// replaces the last characters of the prefix.
    /// </summary>
    public static class ModellingTimeObjectNaming
    {
        /// <summary>Longest time object name: Check Point accepts at most 11 characters, the strictest supported firewall.</summary>
        public const int kMaxNameLength = 11;

        /// <summary>Default format of the end date in the name.</summary>
        public const string kDefaultDateFormat = "yyyyMMdd";

        /// <summary>Follows the start date in the name of a time object without end, e.g. "20260301-" (valid from 1 March 2026 on).</summary>
        public const string kOpenEndMarker = "-";

        private const char kCounterSeparator = '_';
        private const int kCounterLength = 2;
        private const int kFirstCounter = 2;
        private const int kLastCounter = 99;

        /// <summary>Selectable formats of the end date, with the year in 4 or 2 digits.</summary>
        public static ReadOnlyCollection<string> DateFormats { get; } = new List<string> { kDefaultDateFormat, "yyMMdd", "ddMMyyyy", "ddMMyy" }.AsReadOnly();

        /// <summary>Most characters of the prefix that fit into a name with the given date format.</summary>
        public static int MaxPrefixLength(string dateFormat) => Math.Max(kMaxNameLength - dateFormat.Length, 0);

        /// <summary>Whether the naming settings give names a firewall accepts, with the prefix and with the approver prefix.</summary>
        public static bool IsValid(ModellingNamingConvention convention) =>
            DateFormats.Contains(convention.TimeObjectDateFormat)
            && Prefix(convention).Length <= MaxPrefixLength(convention.TimeObjectDateFormat)
            && (convention.TimeObjectApproverPrefix?.Trim() ?? "").Length <= MaxPrefixLength(convention.TimeObjectDateFormat);

        /// <summary>
        /// Whether a name of the date format followed by the origin suffix still has room for a counter ("_2") when the
        /// name is taken. Without room, a taken name cannot be replaced by a generated one; a name must be entered by hand.
        /// </summary>
        /// <param name="dateFormat">The date format of generated names.</param>
        /// <param name="suffix">The longest origin suffix.</param>
        public static bool LeavesRoomForCounter(string dateFormat, string? suffix) =>
            kMaxNameLength - dateFormat.Length - (suffix?.Length ?? 0) >= kCounterLength;

        /// <summary>The name of a time object ending on the given day, without counter.</summary>
        public static string BaseName(DateOnly endDate, ModellingNamingConvention convention) =>
            Prefix(convention) + DatePart(endDate, convention);

        /// <summary>Whether a time object name has more than <see cref="kMaxNameLength"/> characters, the limit of Check Point.</summary>
        /// <param name="name">The name as it is written to the firewall, including an origin suffix.</param>
        public static bool IsTooLong(string? name) => (name?.Trim().Length ?? 0) > kMaxNameLength;

        /// <summary>
        /// The parts of the name of a time object with the given period: the prefix, then the end date, or without end the
        /// start date followed by <see cref="kOpenEndMarker"/>, then the suffix. Null for a period with neither start nor end.
        /// </summary>
        /// <param name="startDate">First day of the validity, null for "immediately".</param>
        /// <param name="endDate">Last day of the validity, null for "never ends".</param>
        /// <param name="prefix">Fixed text at the start, e.g. the prefix of the requester or of the approver.</param>
        /// <param name="suffix">Fixed text at the end, e.g. the origin suffix.</param>
        /// <param name="convention">The naming convention with the date format.</param>
        public static TimeObjectNameParts? NameParts(DateOnly? startDate, DateOnly? endDate, string? prefix, string? suffix,
            ModellingNamingConvention convention)
        {
            string datePart;
            if (endDate is DateOnly end)
            {
                datePart = DatePart(end, convention);
            }
            else if (startDate is DateOnly start)
            {
                datePart = DatePart(start, convention) + kOpenEndMarker;
            }
            else
            {
                return null;
            }
            return new TimeObjectNameParts(prefix?.Trim() ?? "", datePart, suffix ?? "");
        }

        /// <summary>
        /// The first name that is not taken: the base name, else the base name with a counter. Null if no free name
        /// fits into <see cref="kMaxNameLength"/> characters.
        /// </summary>
        /// <param name="endDate">Last day of the validity.</param>
        /// <param name="convention">The naming convention.</param>
        /// <param name="isTaken">Whether a name is already used by another object, in FWO or on a firewall.</param>
        public static string? FreeName(DateOnly endDate, ModellingNamingConvention convention, Func<string, bool> isTaken)
        {
            return FreeName(new TimeObjectNameParts(Prefix(convention), DatePart(endDate, convention), ""), isTaken);
        }

        /// <summary>
        /// The first name that is not taken: prefix, date part and suffix, else the same with a counter. The suffix always
        /// stays at the end; the prefix is shortened as far as the name needs it. Null if no free name fits into
        /// <see cref="kMaxNameLength"/> characters.
        /// </summary>
        /// <param name="parts">The parts of the name, see <see cref="NameParts"/>.</param>
        /// <param name="isTaken">Whether a name is already used by another object, in FWO or on a firewall.</param>
        public static string? FreeName(TimeObjectNameParts parts, Func<string, bool> isTaken)
        {
            int prefixRoom = kMaxNameLength - parts.DatePart.Length - parts.Suffix.Length;
            if (prefixRoom < 0)
            {
                return null;
            }
            string prefix = parts.Prefix.Length > prefixRoom ? parts.Prefix[..prefixRoom] : parts.Prefix;
            string baseName = prefix + parts.DatePart + parts.Suffix;
            if (!isTaken(baseName))
            {
                return baseName;
            }
            for (int counter = kFirstCounter; counter <= kLastCounter; counter++)
            {
                string? candidate = WithCounter(prefix, parts, counter);
                if (candidate == null)
                {
                    return null;
                }
                if (!isTaken(candidate))
                {
                    return candidate;
                }
            }
            return null;
        }

        private static string Prefix(ModellingNamingConvention convention) => convention.TimeObjectPrefix?.Trim() ?? "";

        private static string DatePart(DateOnly date, ModellingNamingConvention convention)
        {
            string format = DateFormats.Contains(convention.TimeObjectDateFormat) ? convention.TimeObjectDateFormat : kDefaultDateFormat;
            return date.ToString(format, CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// A name with counter before the suffix: appended to the date part if it fits, else replacing the end of the
        /// prefix; null if neither fits.
        /// </summary>
        private static string? WithCounter(string prefix, TimeObjectNameParts parts, int counter)
        {
            string digits = counter.ToString(CultureInfo.InvariantCulture);
            string appended = prefix + parts.DatePart + kCounterSeparator + digits + parts.Suffix;
            if (appended.Length <= kMaxNameLength)
            {
                return appended;
            }
            return prefix.Length >= digits.Length ? prefix[..^digits.Length] + digits + parts.DatePart + parts.Suffix : null;
        }
    }
}
