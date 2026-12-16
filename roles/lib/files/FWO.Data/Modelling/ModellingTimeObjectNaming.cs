using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;

namespace FWO.Data.Modelling
{
    /// <summary>
    /// Builds the names of modelled time objects from the naming convention: optionally the first characters of the
    /// user name, then the end date in the configured format, e.g. "20261231" or "ima261231". A name that is already
    /// taken by an object with another period gets a counter, "20261231_2", or, if the name is too long for it, the
    /// counter replaces the last characters of the user part.
    /// </summary>
    public static class ModellingTimeObjectNaming
    {
        /// <summary>Longest time object name: Check Point accepts at most 11 characters, the strictest supported firewall.</summary>
        public const int kMaxNameLength = 11;

        /// <summary>Default format of the end date in the name.</summary>
        public const string kDefaultDateFormat = "yyyyMMdd";

        private const char kCounterSeparator = '_';
        private const int kFirstCounter = 2;
        private const int kLastCounter = 99;

        /// <summary>Selectable formats of the end date, with the year in 4 or 2 digits.</summary>
        public static ReadOnlyCollection<string> DateFormats { get; } = new List<string> { kDefaultDateFormat, "yyMMdd", "ddMMyyyy", "ddMMyy" }.AsReadOnly();

        /// <summary>Most characters of the user name that fit into a name with the given date format.</summary>
        public static int MaxUserChars(string dateFormat) => Math.Max(kMaxNameLength - dateFormat.Length, 0);

        /// <summary>Whether the naming settings give names a firewall accepts.</summary>
        public static bool IsValid(ModellingNamingConvention convention) =>
            DateFormats.Contains(convention.TimeObjectDateFormat)
            && convention.TimeObjectUserChars >= 0
            && convention.TimeObjectUserChars <= MaxUserChars(convention.TimeObjectDateFormat);

        /// <summary>The name of a time object ending on the given day, without counter.</summary>
        public static string BaseName(DateOnly endDate, string? userName, ModellingNamingConvention convention) =>
            UserPart(userName, convention.TimeObjectUserChars) + DatePart(endDate, convention);

        /// <summary>
        /// The first name that is not taken: the base name, else the base name with a counter. Null if no free name
        /// fits into <see cref="kMaxNameLength"/> characters.
        /// </summary>
        /// <param name="endDate">Last day of the validity.</param>
        /// <param name="userName">Name of the user creating the time object.</param>
        /// <param name="convention">The naming convention.</param>
        /// <param name="isTaken">Whether a name is already used by another object, in FWO or on a firewall.</param>
        public static string? FreeName(DateOnly endDate, string? userName, ModellingNamingConvention convention, Func<string, bool> isTaken)
        {
            string userPart = UserPart(userName, convention.TimeObjectUserChars);
            string datePart = DatePart(endDate, convention);
            if (!isTaken(userPart + datePart))
            {
                return userPart + datePart;
            }
            for (int counter = kFirstCounter; counter <= kLastCounter; counter++)
            {
                string? candidate = WithCounter(userPart, datePart, counter);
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

        /// <summary>The first characters of a user name that are letters or digits, in lower case.</summary>
        public static string UserPart(string? userName, int chars)
        {
            if (chars <= 0 || string.IsNullOrWhiteSpace(userName))
            {
                return "";
            }
            StringBuilder userPart = new();
            foreach (char character in userName.Where(char.IsAsciiLetterOrDigit))
            {
                if (userPart.Length == chars)
                {
                    break;
                }
                userPart.Append(char.ToLowerInvariant(character));
            }
            return userPart.ToString();
        }

        private static string DatePart(DateOnly endDate, ModellingNamingConvention convention)
        {
            string format = DateFormats.Contains(convention.TimeObjectDateFormat) ? convention.TimeObjectDateFormat : kDefaultDateFormat;
            return endDate.ToString(format, CultureInfo.InvariantCulture);
        }

        /// <summary>A name with counter: appended if it fits, else replacing the end of the user part; null if neither fits.</summary>
        private static string? WithCounter(string userPart, string datePart, int counter)
        {
            string digits = counter.ToString(CultureInfo.InvariantCulture);
            string appended = userPart + datePart + kCounterSeparator + digits;
            if (appended.Length <= kMaxNameLength)
            {
                return appended;
            }
            return userPart.Length >= digits.Length ? userPart[..^digits.Length] + digits + datePart : null;
        }
    }
}
