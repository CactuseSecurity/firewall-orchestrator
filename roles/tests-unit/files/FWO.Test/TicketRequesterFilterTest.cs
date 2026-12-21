using FWO.Data.Workflow;
using FWO.Ui.Services;
using NUnit.Framework;
using System.Text.Encodings.Web;
using System.Text.Json;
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

        private static bool Matches(FancyColumnFilterOperator positiveOperator, string value, string additionalInfo)
        {
            string pattern = TicketRequesterFilter.AdditionalInfoPattern(positiveOperator, value);
            return Regex.IsMatch(additionalInfo, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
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

        [Test]
        public void Condition_ComparesTheUserNameOrANotNullAdditionalInfo()
        {
            string condition = JsonSerializer.Serialize(TicketRequesterFilter.Condition(FancyColumnFilterOperator.StartsWith, "a_b"));
            string expectedPattern = JsonSerializer.Serialize(TicketRequesterFilter.AdditionalInfoPattern(FancyColumnFilterOperator.StartsWith, "a_b"));

            Assert.That(condition, Is.EqualTo("""{"_or":[{"uiuser":{"uiuser_username":{"_ilike":"a\\_b%"}}},{"additional_info":{"_is_null":false,"_iregex":"""
                + expectedPattern + "}}]}"));
        }
    }
}
