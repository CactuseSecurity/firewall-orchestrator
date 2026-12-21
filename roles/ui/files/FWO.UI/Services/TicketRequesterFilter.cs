using FWO.Data.Workflow;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using static FWO.Ui.Services.HasuraFilterExpressions;

namespace FWO.Ui.Services
{
    /// <summary>
    /// Filter on the requester of a ticket as the ticket overview shows it (see <see cref="WfTicket.RequesterDisplayName"/>):
    /// the user name of the requester, and the requestor and actual requester that tickets created through the REST API
    /// keep in their additional info. Requestors kept only in the additional info of request tasks are not compared.
    /// </summary>
    public static class TicketRequesterFilter
    {
        private const string kRequesterRelationship = "uiuser";
        private const string kUserNameField = "uiuser_username";
        private const string kAdditionalInfoField = "additional_info";
        private const string kIregex = "_iregex";
        private const string kIsNull = "_is_null";
        private const string kQuote = "\"";

        /// <summary>Any content of a JSON string: characters other than quote and backslash, or an escape sequence.</summary>
        private const string kJsonStringContent = "(?:[^\"\\\\]|\\\\.)*";

        /// <summary>Non-empty content of a JSON string.</summary>
        private const string kNonEmptyJsonStringContent = "(?:[^\"\\\\]|\\\\.)+";

        /// <summary>Start of the JSON string value of one of the requester keys in the additional info.</summary>
        private static readonly string kRequesterValueStart = $"\"(?:{AdditionalInfoKeys.RequestorName}|{AdditionalInfoKeys.RequestorId}"
            + $"|{AdditionalInfoKeys.ActualRequester})\"\\s*:\\s*\"";

        /// <summary>
        /// Encoder of JSON writers that only escape what JSON requires (e.g. Newtonsoft.Json), unlike the default encoder of
        /// System.Text.Json, which also escapes all non-ASCII and HTML-sensitive characters.
        /// </summary>
        private static readonly JsonSerializerOptions kMinimalEscaping = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        /// <summary>
        /// Builds the condition of a text filter on the requester: it matches if the user name of the requester or a
        /// requester value in the additional info of the ticket matches. A ticket without additional info is compared by
        /// its user name only, also for negated operators.
        /// </summary>
        /// <param name="positiveOperator">The operator; negated operators are applied by the caller.</param>
        /// <param name="value">The text to compare with.</param>
        public static Dictionary<string, object> Condition(FancyColumnFilterOperator positiveOperator, string value)
        {
            Dictionary<string, object> additionalInfoComparison = new()
            {
                // without the null check a negated filter would drop tickets without additional info: NOT (false OR NULL) is NULL
                [kIsNull] = false,
                [kIregex] = AdditionalInfoPattern(positiveOperator, value)
            };
            List<object> alternatives =
            [
                Nested(kRequesterRelationship, Field(kUserNameField, TextComparison(positiveOperator, value))),
                Field(kAdditionalInfoField, additionalInfoComparison)
            ];
            return new Dictionary<string, object> { [kOr] = alternatives };
        }

        /// <summary>
        /// Builds the PostgreSQL regular expression (used case-insensitively) that finds the value in a requester entry of the
        /// additional info, which is a JSON object of strings.
        /// </summary>
        /// <param name="positiveOperator">The operator; "contains" for operators without text comparison.</param>
        /// <param name="value">The text to compare with.</param>
        public static string AdditionalInfoPattern(FancyColumnFilterOperator positiveOperator, string value)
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
            return kRequesterValueStart + contentPattern + kQuote;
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
