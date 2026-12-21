using FWO.Basics;
using System.Globalization;

namespace FWO.Ui.Services
{
    /// <summary>
    /// Building blocks for Hasura where expressions from the column filters of a FancyTable in server mode:
    /// text comparisons, day ranges and name lookups. Negated operators are answered by the positive operator in a
    /// "_not" expression, see <see cref="PositiveOperator"/>.
    /// </summary>
    public static class HasuraFilterExpressions
    {
        /// <summary>Hasura "and" operator.</summary>
        public const string kAnd = "_and";
        /// <summary>Hasura "or" operator.</summary>
        public const string kOr = "_or";
        /// <summary>Hasura "not" operator.</summary>
        public const string kNot = "_not";
        /// <summary>Hasura "in" comparison.</summary>
        public const string kIn = "_in";
        /// <summary>Hasura "equals" comparison.</summary>
        public const string kEq = "_eq";
        /// <summary>Hasura "less than" comparison.</summary>
        public const string kLt = "_lt";
        /// <summary>Hasura "greater than or equal" comparison.</summary>
        public const string kGte = "_gte";
        /// <summary>Hasura order direction ascending.</summary>
        public const string kAscending = "asc";
        /// <summary>Hasura order direction descending.</summary>
        public const string kDescending = "desc";

        private const string kIlike = "_ilike";
        private const string kIsNull = "_is_null";
        private const string kWildcard = "%";
        private const string kDayFormat = "yyyy-MM-dd";
        private const string kAfterLastDay = "infinity";
        private const string kBeforeFirstDay = "-infinity";

        /// <summary>
        /// Returns the operator whose result a negated operator inverts, or the operator itself if it is not negated.
        /// </summary>
        public static FancyColumnFilterOperator PositiveOperator(FancyColumnFilterOperator filterOperator)
        {
            return filterOperator switch
            {
                FancyColumnFilterOperator.NotEquals => FancyColumnFilterOperator.Equals,
                FancyColumnFilterOperator.NotContains => FancyColumnFilterOperator.Contains,
                FancyColumnFilterOperator.IsEmpty => FancyColumnFilterOperator.IsNotEmpty,
                _ => filterOperator
            };
        }

        /// <summary>
        /// Wraps the condition of the positive operator in "_not" if the filter operator is negated.
        /// </summary>
        /// <param name="filterOperator">Operator of the filter.</param>
        /// <param name="positiveCondition">Condition of the positive operator, null if the filter is ignored.</param>
        /// <returns>The condition of the filter, null if it is ignored.</returns>
        public static Dictionary<string, object>? ApplyNegation(FancyColumnFilterOperator filterOperator, Dictionary<string, object>? positiveCondition)
        {
            if (positiveCondition == null)
            {
                return null;
            }
            return PositiveOperator(filterOperator) == filterOperator ? positiveCondition : new Dictionary<string, object> { [kNot] = positiveCondition };
        }

        /// <summary>
        /// Like <see cref="ApplyNegation"/>, for a field that may be null: a negated comparison ("does not equal", "does not
        /// contain") also matches the rows without value. "_not" alone drops them, as a comparison with null is null in SQL
        /// and so is its negation. "Is empty" already matches them, as "is not empty" is false for null.
        /// </summary>
        /// <param name="filterOperator">Operator of the filter.</param>
        /// <param name="positiveCondition">Condition of the positive operator, null if the filter is ignored.</param>
        /// <param name="nullableField">The field that may be null.</param>
        /// <returns>The condition of the filter, null if it is ignored.</returns>
        public static Dictionary<string, object>? ApplyNegationKeepingNulls(FancyColumnFilterOperator filterOperator,
            Dictionary<string, object>? positiveCondition, string nullableField)
        {
            Dictionary<string, object>? condition = ApplyNegation(filterOperator, positiveCondition);
            if (condition == null || ReferenceEquals(condition, positiveCondition) || filterOperator == FancyColumnFilterOperator.IsEmpty)
            {
                return condition;
            }
            List<object> alternatives = [Field(nullableField, Comparison(kIsNull, true)), condition];
            return new Dictionary<string, object> { [kOr] = alternatives };
        }

        /// <summary>
        /// Escapes the LIKE wildcards and the escape character itself, so user input matches literally.
        /// </summary>
        public static string EscapeLikePattern(string value)
        {
            return value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
        }

        /// <summary>
        /// Case-insensitive text comparison for the positive operators of a text column filter; "is not empty" matches
        /// texts that are neither null nor empty.
        /// </summary>
        public static Dictionary<string, object> TextComparison(FancyColumnFilterOperator positiveOperator, string value)
        {
            string escaped = EscapeLikePattern(value);
            return positiveOperator switch
            {
                FancyColumnFilterOperator.Equals => Comparison(kIlike, escaped),
                FancyColumnFilterOperator.StartsWith => Comparison(kIlike, escaped + kWildcard),
                FancyColumnFilterOperator.EndsWith => Comparison(kIlike, kWildcard + escaped),
                FancyColumnFilterOperator.IsNotEmpty => new Dictionary<string, object> { [kIsNull] = false, ["_neq"] = "" },
                _ => Comparison(kIlike, kWildcard + escaped + kWildcard)
            };
        }

        /// <summary>
        /// Resolves a text filter on displayed names (e.g. of states) to the keys of the matching names, compared case-insensitively.
        /// </summary>
        public static List<int> MatchingKeys(FancyColumnFilterOperator positiveOperator, string value, IReadOnlyDictionary<int, string> names)
        {
            return [.. names.Where(name => NameMatches(positiveOperator, name.Value, value)).Select(name => name.Key).Order()];
        }

        /// <summary>
        /// Translates a date operator on a calendar date column (PostgreSQL date) into a range of days: a day reaches from
        /// its start up to the start of the next day. The table sends the days as invariant "yyyy-MM-dd" strings.
        /// </summary>
        /// <returns>The comparison, or null for another format or an operator without day comparison.</returns>
        public static Dictionary<string, object>? DayComparison(FancyColumnFilterOperator positiveOperator, string value, string? valueTo)
        {
            return DayComparison(positiveOperator, value, valueTo, CalendarDayStart);
        }

        /// <summary>
        /// Translates a date operator on an instant column (PostgreSQL timestamptz) into a range of instants: a day reaches
        /// from its midnight in the given zone up to the midnight of the next day, so that it matches the day the table shows.
        /// The bounds are sent as UTC instants, never as days the database would read in its own session zone.
        /// </summary>
        /// <param name="positiveOperator">Operator of the filter.</param>
        /// <param name="value">The day, as invariant "yyyy-MM-dd" string.</param>
        /// <param name="valueTo">The last day of a "between" filter.</param>
        /// <param name="zone">Zone the days are shown in, normally the display zone of the user.</param>
        /// <returns>The comparison, or null for another format or an operator without day comparison.</returns>
        public static Dictionary<string, object>? InstantDayComparison(FancyColumnFilterOperator positiveOperator, string value, string? valueTo,
            TimeZoneInfo zone)
        {
            return DayComparison(positiveOperator, value, valueTo, day => InstantDayStart(day, zone));
        }

        private static Dictionary<string, object>? DayComparison(FancyColumnFilterOperator positiveOperator, string value, string? valueTo,
            Func<DateOnly, string> dayStart)
        {
            if (!TryParseDay(value, out DateOnly day))
            {
                return null;
            }

            DayBounds bounds = new(dayStart);
            return positiveOperator switch
            {
                FancyColumnFilterOperator.Equals => bounds.Range(day, day),
                FancyColumnFilterOperator.GreaterThan => Comparison(kGte, bounds.StartOfNextDay(day)),
                FancyColumnFilterOperator.GreaterThanOrEqual => Comparison(kGte, bounds.StartOfDay(day)),
                FancyColumnFilterOperator.LessThan => Comparison(kLt, bounds.StartOfDay(day)),
                FancyColumnFilterOperator.LessThanOrEqual => Comparison(kLt, bounds.StartOfNextDay(day)),
                FancyColumnFilterOperator.Between when TryParseDay(valueTo, out DateOnly dayTo) => day <= dayTo ? bounds.Range(day, dayTo) : bounds.Range(dayTo, day),
                _ => null
            };
        }

        /// <summary>Matches a field that is not null.</summary>
        public static Dictionary<string, object> NotNull()
        {
            return new Dictionary<string, object> { [kIsNull] = false };
        }

        /// <summary>Builds a comparison like { "_eq": value }.</summary>
        public static Dictionary<string, object> Comparison(string comparisonOperator, object value)
        {
            return new Dictionary<string, object> { [comparisonOperator] = value };
        }

        /// <summary>Applies a comparison to a field.</summary>
        public static Dictionary<string, object> Field(string fieldName, Dictionary<string, object> comparison)
        {
            return new Dictionary<string, object> { [fieldName] = comparison };
        }

        /// <summary>Applies a condition to the objects of a relationship.</summary>
        public static Dictionary<string, object> Nested(string relationship, Dictionary<string, object> condition)
        {
            return new Dictionary<string, object> { [relationship] = condition };
        }

        private static bool NameMatches(FancyColumnFilterOperator positiveOperator, string name, string value)
        {
            return positiveOperator switch
            {
                FancyColumnFilterOperator.Equals => name.Equals(value, StringComparison.OrdinalIgnoreCase),
                FancyColumnFilterOperator.StartsWith => name.StartsWith(value, StringComparison.OrdinalIgnoreCase),
                FancyColumnFilterOperator.EndsWith => name.EndsWith(value, StringComparison.OrdinalIgnoreCase),
                FancyColumnFilterOperator.IsNotEmpty => name.Length > 0,
                _ => name.Contains(value, StringComparison.OrdinalIgnoreCase)
            };
        }

        private static bool TryParseDay(string? value, out DateOnly day)
        {
            return DateOnly.TryParseExact(value?.Trim(), kDayFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out day);
        }

        private static string CalendarDayStart(DateOnly day)
        {
            return day.ToString(kDayFormat, CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Midnight of the day in the zone as UTC instant; the first representable day starts before every instant, as its
        /// midnight east of UTC lies before the first representable UTC instant.
        /// </summary>
        private static string InstantDayStart(DateOnly day, TimeZoneInfo zone)
        {
            if (day == DateOnly.MinValue)
            {
                return kBeforeFirstDay;
            }
            DateTimeOffset midnight = FwoTime.ToInstant(day.ToDateTime(TimeOnly.MinValue), zone);
            return FwoTime.Iso(midnight.UtcDateTime);
        }

        /// <summary>
        /// Start of a day and of the following day in the representation of the column.
        /// </summary>
        /// <param name="StartOf">Start of a day.</param>
        private sealed record DayBounds(Func<DateOnly, string> StartOf)
        {
            public string StartOfDay(DateOnly day) => StartOf(day);

            /// <summary>
            /// The last representable day has no next day, so PostgreSQL's "infinity" timestamp ends it.
            /// </summary>
            public string StartOfNextDay(DateOnly day) => day == DateOnly.MaxValue ? kAfterLastDay : StartOf(day.AddDays(1));

            public Dictionary<string, object> Range(DateOnly firstDay, DateOnly lastDay)
            {
                return new Dictionary<string, object> { [kGte] = StartOfDay(firstDay), [kLt] = StartOfNextDay(lastDay) };
            }
        }
    }
}
