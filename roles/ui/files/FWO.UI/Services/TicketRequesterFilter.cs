using FWO.Data.Workflow;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using static FWO.Ui.Services.HasuraFilterExpressions;

namespace FWO.Ui.Services
{
    /// <summary>
    /// The request tasks whose requestor a requester condition compares (see <see cref="TicketRequesterFilter.Condition"/>).
    /// </summary>
    /// <param name="TaskIds">The ids of the compared request tasks; null for all request tasks of a ticket, empty for none.</param>
    /// <param name="AssumesMatch">
    /// True to compare the requestor of no request task, but to let a ticket match wherever its request tasks could
    /// supply the requestor, i.e. wherever the ticket leaves it blank. The condition then depends on no request task, so
    /// it can preselect tickets before it is known which request tasks the user may see.
    /// </param>
    public sealed record RequesterTaskSelection(IReadOnlyCollection<long>? TaskIds, bool AssumesMatch = false)
    {
        private static readonly long[] kNoTaskIds = [];

        /// <summary>All request tasks of a ticket.</summary>
        public static readonly RequesterTaskSelection All = new(TaskIds: null);

        /// <summary>No request task: only the requester of the ticket itself is compared.</summary>
        public static readonly RequesterTaskSelection None = new(kNoTaskIds);

        /// <summary>No request task is compared, but each one may match, see <see cref="AssumesMatch"/>.</summary>
        public static readonly RequesterTaskSelection AnyMayMatch = new(TaskIds: null, AssumesMatch: true);
    }

    /// <summary>
    /// Filter on the requester of a ticket as the ticket overview shows it (see <see cref="WfTicket.RequesterDisplayName"/>):
    /// the user name of the requester, the requestor and actual requester that tickets created through the REST API keep
    /// in their additional info, and the requestor name and id of the request tasks for each of both the ticket leaves blank.
    /// </summary>
    public static class TicketRequesterFilter
    {
        private const string kRequesterRelationship = "uiuser";
        private const string kTasksRelationship = "reqtasks";
        private const string kUserNameField = "uiuser_username";
        private const string kAdditionalInfoField = "additional_info";
        private const string kIregex = "_iregex";
        private const string kIsNull = "_is_null";
        private const string kTaskIdField = "id";
        private const string kQuote = "\"";

        /// <summary>
        /// One character of a JSON string: a character other than quote and backslash, a Unicode escape as a whole, or
        /// another escape. A "u" after a backslash only starts a Unicode escape, so a pattern can neither start nor end
        /// inside "\u00FC" and match its hex digits as text.
        /// </summary>
        private const string kJsonStringCharacter = "[^\"\\\\]|\\\\u[0-9a-fA-F]{4}|\\\\[^u]";

        /// <summary>Any content of a JSON string.</summary>
        private const string kJsonStringContent = "(?:" + kJsonStringCharacter + ")*";

        /// <summary>Non-empty content of a JSON string.</summary>
        private const string kNonEmptyJsonStringContent = "(?:" + kJsonStringCharacter + ")+";

        /// <summary>
        /// One character of a JSON string that is not white space (see <see cref="char.IsWhiteSpace(char)"/>): written as
        /// itself, escaped other than as tab, line feed, carriage return or form feed, or as a Unicode escape of none of
        /// the white space characters.
        /// </summary>
        private const string kNonBlankJsonStringCharacter = "(?:[^\"\\\\\\s]|\\\\[^utnrf]"
            + "|\\\\u(?!00(?:0[9a-dA-D]|20|85|[aA]0)|1680|200[0-9aA]|202[89fF]|205[fF]|3000)[0-9a-fA-F]{4})";

        /// <summary>Requester keys a ticket keeps in its additional info, as regular expression alternatives.</summary>
        private const string kTicketRequesterKeys = AdditionalInfoKeys.RequestorName + "|" + AdditionalInfoKeys.RequestorId
            + "|" + AdditionalInfoKeys.ActualRequester;

        /// <summary>
        /// Encoder of JSON writers that only escape what JSON requires (e.g. Newtonsoft.Json), unlike the default encoder of
        /// System.Text.Json, which also escapes all non-ASCII and HTML-sensitive characters.
        /// </summary>
        private static readonly JsonSerializerOptions kMinimalEscaping = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        /// <summary>
        /// Builds the condition of a text filter on the requester: it matches if the user name of the requester, a
        /// requester value in the additional info of the ticket or a requestor shown from its request tasks matches. A
        /// ticket without additional info is compared by its user name and its request tasks, also for negated operators.
        /// </summary>
        /// <param name="positiveOperator">The operator; negated operators are applied by the caller.</param>
        /// <param name="value">The text to compare with.</param>
        /// <param name="tasks">
        /// The request tasks whose requestor is compared, e.g. those the user may see; null for all request tasks of the ticket.
        /// </param>
        public static Dictionary<string, object> Condition(FancyColumnFilterOperator positiveOperator, string value,
            RequesterTaskSelection? tasks = null)
        {
            RequesterTaskSelection comparedTasks = tasks ?? RequesterTaskSelection.All;
            Dictionary<string, object> additionalInfoComparison = new()
            {
                // without the null check a negated filter would drop tickets without additional info: NOT (false OR NULL) is NULL
                [kIsNull] = false,
                [kIregex] = AdditionalInfoPattern(positiveOperator, value)
            };
            List<object> alternatives =
            [
                Nested(kRequesterRelationship, Field(kUserNameField, TextComparison(positiveOperator, value))),
                Field(kAdditionalInfoField, additionalInfoComparison),
                TaskRequestorCondition(AdditionalInfoKeys.RequestorName, positiveOperator, value, comparedTasks),
                TaskRequestorCondition(AdditionalInfoKeys.RequestorId, positiveOperator, value, comparedTasks)
            ];
            return new Dictionary<string, object> { [kOr] = alternatives };
        }

        /// <summary>
        /// Builds the PostgreSQL regular expression (used case-insensitively) that finds the value in a requester entry of the
        /// additional info of a ticket, which is a JSON object of strings.
        /// </summary>
        /// <param name="positiveOperator">The operator; "contains" for operators without text comparison.</param>
        /// <param name="value">The text to compare with.</param>
        public static string AdditionalInfoPattern(FancyColumnFilterOperator positiveOperator, string value)
        {
            return ValuePattern(kTicketRequesterKeys, positiveOperator, value);
        }

        /// <summary>
        /// Builds the PostgreSQL regular expression (used case-insensitively) that finds the value in the entry of a key in
        /// the additional info of a request task.
        /// </summary>
        /// <param name="key">The key of the entry, <see cref="AdditionalInfoKeys.RequestorName"/> or <see cref="AdditionalInfoKeys.RequestorId"/>.</param>
        /// <param name="positiveOperator">The operator; "contains" for operators without text comparison.</param>
        /// <param name="value">The text to compare with.</param>
        public static string TaskAdditionalInfoPattern(string key, FancyColumnFilterOperator positiveOperator, string value)
        {
            return ValuePattern(key, positiveOperator, value);
        }

        /// <summary>
        /// Builds the PostgreSQL regular expression that matches additional info with an entry of the key that is not blank
        /// (see <see cref="string.IsNullOrWhiteSpace(string?)"/>), i.e. an entry the ticket overview shows.
        /// </summary>
        /// <param name="key">The key of the entry.</param>
        public static string NonBlankValuePattern(string key)
        {
            return ValueStart(key) + kJsonStringContent + kNonBlankJsonStringCharacter + kJsonStringContent + kQuote;
        }

        /// <summary>
        /// The requestor name or id of the request tasks is shown if the ticket leaves it blank (see
        /// <see cref="WfTicket.GetTicketOrTaskAdditionalInfoValue"/>). The overview shows the first value found; the
        /// condition matches the value of any request task, as the tasks of a ticket are not sorted. If the selection
        /// assumes a match, it matches each ticket that leaves the value blank, without looking at its request tasks.
        /// </summary>
        /// <param name="key">The key of the entry.</param>
        /// <param name="positiveOperator">The operator; "contains" for operators without text comparison.</param>
        /// <param name="value">The text to compare with.</param>
        /// <param name="tasks">The request tasks compared.</param>
        private static Dictionary<string, object> TaskRequestorCondition(string key, FancyColumnFilterOperator positiveOperator, string value,
            RequesterTaskSelection tasks)
        {
            Dictionary<string, object> ticketHasValue = Field(kAdditionalInfoField, Comparison(kIregex, NonBlankValuePattern(key)));
            List<object> ticketLeavesValueBlank =
            [
                // without the null check the negation would be null for tickets without additional info
                Field(kAdditionalInfoField, Comparison(kIsNull, true)),
                new Dictionary<string, object> { [kNot] = ticketHasValue }
            ];
            Dictionary<string, object> ticketLeavesBlank = new() { [kOr] = ticketLeavesValueBlank };
            if (tasks.AssumesMatch)
            {
                return ticketLeavesBlank;
            }
            Dictionary<string, object> requestorMatches = Field(kAdditionalInfoField,
                Comparison(kIregex, TaskAdditionalInfoPattern(key, positiveOperator, value)));
            Dictionary<string, object> taskMatches = Nested(kTasksRelationship, RestrictToTasks(requestorMatches, tasks.TaskIds));
            List<object> conditions = [ticketLeavesBlank, taskMatches];
            return new Dictionary<string, object> { [kAnd] = conditions };
        }

        /// <summary>
        /// Restricts a condition on a request task to the given tasks; an empty list matches no task.
        /// </summary>
        /// <param name="taskCondition">The condition on a request task.</param>
        /// <param name="taskIds">The ids of the request tasks; null for all request tasks.</param>
        private static Dictionary<string, object> RestrictToTasks(Dictionary<string, object> taskCondition, IReadOnlyCollection<long>? taskIds)
        {
            if (taskIds == null)
            {
                return taskCondition;
            }
            List<object> conditions = [Field(kTaskIdField, Comparison(kIn, taskIds)), taskCondition];
            return new Dictionary<string, object> { [kAnd] = conditions };
        }

        /// <summary>
        /// Builds the regular expression that finds the value in the entry of one of the keys.
        /// </summary>
        /// <param name="keys">The keys as regular expression alternatives.</param>
        /// <param name="positiveOperator">The operator; "contains" for operators without text comparison.</param>
        /// <param name="value">The text to compare with.</param>
        private static string ValuePattern(string keys, FancyColumnFilterOperator positiveOperator, string value)
        {
            string valuePattern = JsonStringPattern(value);
            string contentPattern = positiveOperator switch
            {
                FancyColumnFilterOperator.Equals => valuePattern,
                FancyColumnFilterOperator.StartsWith => valuePattern + kJsonStringContent,
                FancyColumnFilterOperator.EndsWith => kJsonStringContent + valuePattern,
                FancyColumnFilterOperator.IsNotEmpty => kNonEmptyJsonStringContent,
                _ => kJsonStringContent + valuePattern + kJsonStringContent
            };
            return ValueStart(keys) + contentPattern + kQuote;
        }

        /// <summary>Start of the JSON string value of one of the keys.</summary>
        /// <param name="keys">The keys as regular expression alternatives; they consist of letters only.</param>
        private static string ValueStart(string keys)
        {
            return $"\"(?:{keys})\"\\s*:\\s*\"";
        }

        /// <summary>
        /// Matches the text as JSON writers put it into a string: each character may be escaped (System.Text.Json writes
        /// e.g. "ü" as "\u00FC") or not. Letters match in both cases, also where their escapes differ.
        /// </summary>
        private static string JsonStringPattern(string value)
        {
            StringBuilder pattern = new();
            foreach (Rune character in value.EnumerateRunes())
            {
                List<string> variants = [.. CharacterVariants(character).Distinct(StringComparer.OrdinalIgnoreCase)];
                pattern.Append(variants.Count == 1 ? variants[0] : $"(?:{string.Join('|', variants)})");
            }
            return pattern.ToString();
        }

        /// <summary>
        /// The ways a character is written into a JSON string, as regular expressions: escaped by System.Text.Json and only
        /// where JSON requires it, each in lower and upper case.
        /// </summary>
        private static IEnumerable<string> CharacterVariants(Rune character)
        {
            foreach (Rune caseVariant in new[] { Rune.ToLowerInvariant(character), Rune.ToUpperInvariant(character) })
            {
                yield return RegexLiteral(JsonStringContent(caseVariant, JsonSerializerOptions.Default));
                yield return RegexLiteral(JsonStringContent(caseVariant, kMinimalEscaping));
            }
        }

        private static string JsonStringContent(Rune character, JsonSerializerOptions options)
        {
            string quoted = JsonSerializer.Serialize(character.ToString(), options);
            return quoted[1..^1];
        }

        /// <summary>
        /// Escapes the ASCII characters that are not letters or digits, so that they match literally. In PostgreSQL regular
        /// expressions a backslash before such a character always stands for the character itself; letters and digits
        /// must not be escaped, as a backslash makes them a class or a back reference.
        /// </summary>
        private static string RegexLiteral(string text)
        {
            StringBuilder literal = new();
            foreach (char character in text)
            {
                if (char.IsAscii(character) && !char.IsAsciiLetterOrDigit(character))
                {
                    literal.Append('\\');
                }
                literal.Append(character);
            }
            return literal.ToString();
        }
    }
}
