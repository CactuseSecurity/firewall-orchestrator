using FWO.Data.Workflow;
using FWO.Ui.Services;
using NUnit.Framework;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace FWO.Test
{
    /// <summary>
    /// Checks the requester filter of the ticket overview. The regular expressions are written for PostgreSQL (used by
    /// Hasura's case-insensitive "_iregex"); they only use constructs that .NET regular expressions read the same way
    /// (non-capturing groups, bracket expressions, \s and backslash-escaped punctuation), so .NET checks what they match.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class TicketRequesterFilterTest
    {
        private static readonly JsonSerializerOptions kMinimalEscaping = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        /// <summary>Additional info as the REST API writes it with System.Text.Json, which escapes e.g. "ü" as "\u00FC".</summary>
        private static string AdditionalInfo(Dictionary<string, string> values)
        {
            return JsonSerializer.Serialize(values);
        }

        private const RegexOptions kRegexOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        private static readonly TimeSpan kRegexTimeout = TimeSpan.FromSeconds(1);

        private static bool Matches(FancyColumnFilterOperator positiveOperator, string value, string additionalInfo)
        {
            string pattern = TicketRequesterFilter.AdditionalInfoPattern(positiveOperator, value);
            return Regex.IsMatch(additionalInfo, pattern, kRegexOptions, kRegexTimeout);
        }

        private static bool MatchesTask(string key, FancyColumnFilterOperator positiveOperator, string value, string additionalInfo)
        {
            string pattern = TicketRequesterFilter.TaskAdditionalInfoPattern(key, positiveOperator, value);
            return Regex.IsMatch(additionalInfo, pattern, kRegexOptions, kRegexTimeout);
        }

        [TestCase(FancyColumnFilterOperator.Contains, "müller", true)]
        [TestCase(FancyColumnFilterOperator.Contains, "MÜLLER", true)]
        [TestCase(FancyColumnFilterOperator.Equals, "jürgen müller", true)]
        [TestCase(FancyColumnFilterOperator.Equals, "jürgen", false)]
        [TestCase(FancyColumnFilterOperator.StartsWith, "JÜRGEN", true)]
        [TestCase(FancyColumnFilterOperator.StartsWith, "müller", false)]
        [TestCase(FancyColumnFilterOperator.EndsWith, "Müller", true)]
        [TestCase(FancyColumnFilterOperator.EndsWith, "Jürgen", false)]
        [TestCase(FancyColumnFilterOperator.Equals, "u1234", true)]
        [TestCase(FancyColumnFilterOperator.Contains, "api-user", true)]
        [TestCase(FancyColumnFilterOperator.IsNotEmpty, "", true)]
        public void AdditionalInfoPattern_MatchesTheRequesterEntries(FancyColumnFilterOperator positiveOperator, string value, bool expected)
        {
            string additionalInfo = AdditionalInfo(new()
            {
                [AdditionalInfoKeys.RequestorName] = "Jürgen Müller",
                [AdditionalInfoKeys.RequestorId] = "u1234",
                [AdditionalInfoKeys.ActualRequester] = "api-user"
            });

            Assert.That(Matches(positiveOperator, value, additionalInfo), Is.EqualTo(expected));
        }

        [Test]
        public void AdditionalInfoPattern_MatchesValuesWrittenWithoutEscapingNonAsciiCharacters()
        {
            string additionalInfo = JsonSerializer.Serialize(new Dictionary<string, string> { [AdditionalInfoKeys.RequestorName] = "Jürgen Müller" },
                kMinimalEscaping);

            Assert.Multiple(() =>
            {
                Assert.That(additionalInfo, Does.Contain("ü"));
                Assert.That(Matches(FancyColumnFilterOperator.Contains, "MÜLLER", additionalInfo), Is.True);
            });
        }

        [Test]
        public void AdditionalInfoPattern_MatchesQuotesAndRegexCharactersLiterally()
        {
            string additionalInfo = AdditionalInfo(new() { [AdditionalInfoKeys.RequestorName] = "O'Neil \"Jr.\" (50%)" });

            Assert.Multiple(() =>
            {
                Assert.That(Matches(FancyColumnFilterOperator.Contains, "o'neil \"jr.\" (50%)", additionalInfo), Is.True);
                Assert.That(Matches(FancyColumnFilterOperator.Contains, "Jr.\" (5", additionalInfo), Is.True);
                // "." and "(" must not act as regex wildcards or groups
                Assert.That(Matches(FancyColumnFilterOperator.Contains, "Jrx", additionalInfo), Is.False);
                Assert.That(Matches(FancyColumnFilterOperator.Contains, "(.*)", additionalInfo), Is.False);
            });
        }

        [Test]
        public void AdditionalInfoPattern_IgnoresOtherKeysAndDoesNotReachIntoTheNextValue()
        {
            string additionalInfo = AdditionalInfo(new()
            {
                [AdditionalInfoKeys.RequestContactName] = "Bob",
                [AdditionalInfoKeys.RequestorName] = "Al",
                [AdditionalInfoKeys.RequestContactId] = "ice"
            });

            Assert.Multiple(() =>
            {
                Assert.That(Matches(FancyColumnFilterOperator.Contains, "Bob", additionalInfo), Is.False);
                Assert.That(Matches(FancyColumnFilterOperator.Contains, "ice", additionalInfo), Is.False);
                Assert.That(Matches(FancyColumnFilterOperator.Equals, "Al", additionalInfo), Is.True);
                Assert.That(Matches(FancyColumnFilterOperator.StartsWith, "Al\",", additionalInfo), Is.False);
            });
        }

        [Test]
        public void AdditionalInfoPattern_NoRequesterEntry_IsNotEmptyDoesNotMatch()
        {
            Assert.Multiple(() =>
            {
                Assert.That(Matches(FancyColumnFilterOperator.IsNotEmpty, "", AdditionalInfo(new() { [AdditionalInfoKeys.RequestorName] = "" })), Is.False);
                Assert.That(Matches(FancyColumnFilterOperator.Contains, "", AdditionalInfo(new() { [AdditionalInfoKeys.RequestContactName] = "Bob" })), Is.False);
            });
        }

        [TestCase(FancyColumnFilterOperator.Contains, "27", "O'Neil", false)]
        [TestCase(FancyColumnFilterOperator.Contains, "u0027", "O'Neil", false)]
        [TestCase(FancyColumnFilterOperator.Contains, "fc", "Müller", false)]
        [TestCase(FancyColumnFilterOperator.EndsWith, "e9", "André", false)]
        [TestCase(FancyColumnFilterOperator.Contains, "D6", "Ölaf", false)]
        [TestCase(FancyColumnFilterOperator.Contains, "'", "O'Neil", true)]
        [TestCase(FancyColumnFilterOperator.Contains, "'n", "O'Neil", true)]
        [TestCase(FancyColumnFilterOperator.Contains, "ü", "Müller", true)]
        [TestCase(FancyColumnFilterOperator.EndsWith, "é", "André", true)]
        [TestCase(FancyColumnFilterOperator.StartsWith, "Ö", "Ölaf", true)]
        [TestCase(FancyColumnFilterOperator.Equals, "o'neil", "O'Neil", true)]
        public void AdditionalInfoPattern_MatchesEscapedCharactersOnlyAsAWhole(FancyColumnFilterOperator positiveOperator, string value,
            string requestorName, bool expected)
        {
            string additionalInfo = AdditionalInfo(new() { [AdditionalInfoKeys.RequestorName] = requestorName });

            Assert.Multiple(() =>
            {
                Assert.That(additionalInfo, Does.Contain("\\u00"));
                Assert.That(Matches(positiveOperator, value, additionalInfo), Is.EqualTo(expected));
            });
        }

        [Test]
        public void TaskAdditionalInfoPattern_MatchesOnlyTheEntryOfTheKey()
        {
            string additionalInfo = AdditionalInfo(new()
            {
                [AdditionalInfoKeys.RequestorName] = "Jane Doe",
                [AdditionalInfoKeys.RequestorId] = "jd42"
            });

            Assert.Multiple(() =>
            {
                Assert.That(MatchesTask(AdditionalInfoKeys.RequestorName, FancyColumnFilterOperator.Contains, "jane", additionalInfo), Is.True);
                Assert.That(MatchesTask(AdditionalInfoKeys.RequestorName, FancyColumnFilterOperator.Contains, "jd42", additionalInfo), Is.False);
                Assert.That(MatchesTask(AdditionalInfoKeys.RequestorId, FancyColumnFilterOperator.Equals, "JD42", additionalInfo), Is.True);
                Assert.That(MatchesTask(AdditionalInfoKeys.RequestorId, FancyColumnFilterOperator.Contains, "jane", additionalInfo), Is.False);
            });
        }

        [TestCase("", false)]
        [TestCase("  ", false)]
        [TestCase("\t\r\n", false)]
        [TestCase("\u00a0\u2003\u3000", false)]
        [TestCase("x", true)]
        [TestCase(" x ", true)]
        [TestCase("\"", true)]
        [TestCase("\\", true)]
        [TestCase("ü", true)]
        [TestCase("\u200b", true)]
        public void NonBlankValuePattern_MatchesValuesTheOverviewShows(string requestorName, bool expected)
        {
            string additionalInfo = AdditionalInfo(new() { [AdditionalInfoKeys.RequestorName] = requestorName });
            string pattern = TicketRequesterFilter.NonBlankValuePattern(AdditionalInfoKeys.RequestorName);

            Assert.Multiple(() =>
            {
                Assert.That(string.IsNullOrWhiteSpace(requestorName), Is.EqualTo(!expected));
                Assert.That(Regex.IsMatch(additionalInfo, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, kRegexTimeout), Is.EqualTo(expected));
            });
        }

        [Test]
        public void NonBlankValuePattern_IgnoresOtherKeys()
        {
            string additionalInfo = AdditionalInfo(new() { [AdditionalInfoKeys.RequestorId] = "jd42", [AdditionalInfoKeys.RequestorName] = " " });
            string pattern = TicketRequesterFilter.NonBlankValuePattern(AdditionalInfoKeys.RequestorName);

            Assert.That(Regex.IsMatch(additionalInfo, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, kRegexTimeout), Is.False);
        }

        [Test]
        public void Condition_ComparesTheUserNameTheAdditionalInfoAndTheRequestorOfTheTasks()
        {
            string condition = JsonSerializer.Serialize(TicketRequesterFilter.Condition(FancyColumnFilterOperator.StartsWith, "a_b"));
            string expectedPattern = JsonSerializer.Serialize(TicketRequesterFilter.AdditionalInfoPattern(FancyColumnFilterOperator.StartsWith, "a_b"));

            Assert.That(condition, Is.EqualTo("""{"_or":[{"uiuser":{"uiuser_username":{"_ilike":"a\\_b%"}}},{"additional_info":{"_is_null":false,"_iregex":"""
                + expectedPattern + "}}," + TaskRequestorJson(AdditionalInfoKeys.RequestorName, FancyColumnFilterOperator.StartsWith, "a_b")
                + "," + TaskRequestorJson(AdditionalInfoKeys.RequestorId, FancyColumnFilterOperator.StartsWith, "a_b") + "]}"));
        }

        /// <summary>The expected condition on the requestor of the tasks for one key (see <see cref="TicketRequesterFilter.Condition"/>).</summary>
        private static string TaskRequestorJson(string key, FancyColumnFilterOperator positiveOperator, string value)
        {
            return """{"_and":[{"_or":[{"additional_info":{"_is_null":true}},{"_not":{"additional_info":{"_iregex":"""
                + JsonSerializer.Serialize(TicketRequesterFilter.NonBlankValuePattern(key))
                + """}}}]},{"reqtasks":{"additional_info":{"_iregex":"""
                + JsonSerializer.Serialize(TicketRequesterFilter.TaskAdditionalInfoPattern(key, positiveOperator, value)) + "}}}]}";
        }

        /// <summary>
        /// Tickets whose requester is shown from different sources (see <see cref="WfTicket.RequesterDisplayName"/>), by name.
        /// </summary>
        private static Dictionary<string, WfTicket> DisplayFixtures()
        {
            return new()
            {
                ["user name only"] = Ticket("alice", null),
                ["ticket requestor"] = Ticket("api-user", AdditionalInfo(new()
                {
                    [AdditionalInfoKeys.RequestorName] = "Jürgen Müller",
                    [AdditionalInfoKeys.RequestorId] = "u1234",
                    [AdditionalInfoKeys.ActualRequester] = "api-user"
                })),
                ["task requestor"] = Ticket("api-user", null, RequestTask(AdditionalInfoKeys.RequestorName, "Jane Doe")),
                ["second task requestor"] = Ticket("api-user", "{}", RequestTask(AdditionalInfoKeys.RequestContactName, "Bob"),
                    RequestTask(AdditionalInfoKeys.RequestorId, "jd42")),
                ["blank ticket requestor"] = Ticket("api-user", AdditionalInfo(new() { [AdditionalInfoKeys.RequestorName] = " " }),
                    RequestTask(AdditionalInfoKeys.RequestorName, "Jane Doe")),
                ["name of the ticket, id of a task"] = Ticket("api-user", AdditionalInfo(new() { [AdditionalInfoKeys.RequestorName] = "Max" }),
                    RequestTask(AdditionalInfoKeys.RequestorName, "Moritz"), RequestTask(AdditionalInfoKeys.RequestorId, "m7"))
            };
        }

        private static WfTicket Ticket(string userName, string? additionalInfo, params WfReqTask[] tasks)
        {
            return new WfTicket { Requester = new() { Name = userName }, AdditionalInfo = additionalInfo, Tasks = [.. tasks] };
        }

        private static WfReqTask RequestTask(string key, string value)
        {
            WfReqTask task = new();
            task.SetAddInfo(key, value);
            return task;
        }

        [TestCase("user name only", "ALI", true)]
        [TestCase("ticket requestor", "müller", true)]
        [TestCase("ticket requestor", "u1234", true)]
        [TestCase("task requestor", "jane", true)]
        [TestCase("task requestor", "api-user", true)]
        [TestCase("second task requestor", "JD42", true)]
        [TestCase("second task requestor", "bob", false)]
        [TestCase("blank ticket requestor", "Jane", true)]
        [TestCase("name of the ticket, id of a task", "max", true)]
        [TestCase("name of the ticket, id of a task", "m7", true)]
        [TestCase("name of the ticket, id of a task", "moritz", false)]
        public void Condition_SearchFindsTheShownRequester(string fixture, string value, bool expected)
        {
            WfTicket ticket = DisplayFixtures()[fixture];
            Dictionary<string, object> condition = TicketRequesterFilter.Condition(FancyColumnFilterOperator.Contains, value);
            Dictionary<string, object> negated = HasuraFilterExpressions.ApplyNegation(FancyColumnFilterOperator.NotContains, condition)!;

            Assert.Multiple(() =>
            {
                Assert.That(ticket.RequesterDisplayName.Contains(value, StringComparison.OrdinalIgnoreCase)
                    || ticket.Requester!.Name.Contains(value, StringComparison.OrdinalIgnoreCase), Is.EqualTo(expected));
                Assert.That(HasuraConditionEvaluator.Evaluate(condition, ticket), Is.EqualTo(expected));
                Assert.That(HasuraConditionEvaluator.Evaluate(negated, ticket), Is.EqualTo(!expected));
            });
        }

        [TestCase("task requestor", FancyColumnFilterOperator.Equals, "jane doe", true)]
        [TestCase("task requestor", FancyColumnFilterOperator.StartsWith, "Doe", false)]
        [TestCase("second task requestor", FancyColumnFilterOperator.Equals, "jd42", true)]
        [TestCase("blank ticket requestor", FancyColumnFilterOperator.EndsWith, "doe", true)]
        [TestCase("user name only", FancyColumnFilterOperator.Equals, "alice", true)]
        [TestCase("user name only", FancyColumnFilterOperator.Equals, "jane doe", false)]
        public void Condition_ColumnFilterComparesTheShownRequester(string fixture, FancyColumnFilterOperator positiveOperator, string value, bool expected)
        {
            WfTicket ticket = DisplayFixtures()[fixture];

            Assert.That(HasuraConditionEvaluator.Evaluate(TicketRequesterFilter.Condition(positiveOperator, value), ticket), Is.EqualTo(expected));
        }

        /// <summary>
        /// Evaluates the parts of a Hasura where expression that the requester condition uses on a ticket with SQL's three-valued
        /// logic: a comparison with null is null, "_not" keeps null, and an array relationship matches if any row matches.
        /// </summary>
        private static class HasuraConditionEvaluator
        {
            public static bool? Evaluate(Dictionary<string, object> condition, WfTicket ticket)
            {
                JsonNode node = JsonNode.Parse(JsonSerializer.Serialize(condition))!;
                return EvaluateTicket(node.AsObject(), ticket);
            }

            private static bool? EvaluateTicket(JsonObject condition, WfTicket ticket)
            {
                return And(condition.Select(entry => EvaluateTicketEntry(entry.Key, entry.Value!, ticket)));
            }

            private static bool? EvaluateTicketEntry(string key, JsonNode value, WfTicket ticket)
            {
                return key switch
                {
                    "_or" => Or(value.AsArray().Select(alternative => EvaluateTicket(alternative!.AsObject(), ticket))),
                    "_and" => And(value.AsArray().Select(part => EvaluateTicket(part!.AsObject(), ticket))),
                    "_not" => !EvaluateTicket(value.AsObject(), ticket),
                    "uiuser" => Compare(value["uiuser_username"]!.AsObject(), ticket.Requester?.Name),
                    "additional_info" => Compare(value.AsObject(), ticket.AdditionalInfo),
                    "reqtasks" => ticket.Tasks.Any(task => Compare(value["additional_info"]!.AsObject(), task.AdditionalInfo) == true),
                    _ => throw new NotSupportedException(key)
                };
            }

            private static bool? Compare(JsonObject comparison, string? value)
            {
                return And(comparison.Select(entry => CompareEntry(entry.Key, entry.Value!, value)));
            }

            private static bool? CompareEntry(string comparisonOperator, JsonNode operand, string? value)
            {
                return comparisonOperator switch
                {
                    "_is_null" => (value == null) == operand.GetValue<bool>(),
                    "_iregex" => value == null ? null : Regex.IsMatch(value, operand.GetValue<string>(), kRegexOptions, kRegexTimeout),
                    "_ilike" => value == null ? null : Regex.IsMatch(value, LikeToRegex(operand.GetValue<string>()), kRegexOptions, kRegexTimeout),
                    _ => throw new NotSupportedException(comparisonOperator)
                };
            }

            private static string LikeToRegex(string likePattern)
            {
                System.Text.StringBuilder regex = new("^");
                int index = 0;
                while (index < likePattern.Length)
                {
                    char character = likePattern[index];
                    if (character == '\\')
                    {
                        index++;
                        regex.Append(Regex.Escape(likePattern[index].ToString()));
                    }
                    else
                    {
                        regex.Append(character switch { '%' => ".*", '_' => ".", _ => Regex.Escape(character.ToString()) });
                    }
                    index++;
                }
                return regex.Append('$').ToString();
            }

            private static bool? And(IEnumerable<bool?> values)
            {
                List<bool?> results = [.. values];
                return results.Contains(false) ? false : results.Contains(null) ? null : true;
            }

            private static bool? Or(IEnumerable<bool?> values)
            {
                List<bool?> results = [.. values];
                return results.Contains(true) ? true : results.Contains(null) ? null : false;
            }
        }
    }
}
