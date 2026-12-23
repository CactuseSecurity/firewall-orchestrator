using FWO.Basics;
using FWO.Config.Api.Data;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class TicketIdFormatTest
    {
        [TestCase(123, "FWOT", "FWOT123")]
        [TestCase(123, "", "123")]
        [TestCase(123, null, "123")]
        [TestCase(123, "  CR-  ", "CR-123")]
        [TestCase(7, "<b>X</b>", "bXb7")]
        [TestCase(0, "FWOT", "")]
        [TestCase(-5, "FWOT", "")]
        public void Format_PutsTheNormalizedPrefixBeforePositiveIds(long ticketId, string? prefix, string expected)
        {
            Assert.That(TicketIdFormat.Format(ticketId, prefix), Is.EqualTo(expected));
        }

        [Test]
        public void Format_OfNoIdIsEmpty()
        {
            Assert.Multiple(() =>
            {
                Assert.That(TicketIdFormat.Format((long?)null, "FWOT"), Is.Empty);
                Assert.That(TicketIdFormat.Format((long?)42, "FWOT"), Is.EqualTo("FWOT42"));
            });
        }

        [TestCase("FWOT123", "FWOT", 123)]
        [TestCase("fwot123", "FWOT", 123)]
        [TestCase(" FWOT 123 ", "FWOT", 123)]
        [TestCase("123", "FWOT", 123)]
        [TestCase("123", "", 123)]
        [TestCase("123", null, 123)]
        [TestCase("CR-9", " CR- ", 9)]
        public void TryParse_AcceptsIdsWithAndWithoutPrefix(string input, string? prefix, long expected)
        {
            bool parsed = TicketIdFormat.TryParse(input, prefix, out long ticketId);

            Assert.Multiple(() =>
            {
                Assert.That(parsed, Is.True);
                Assert.That(ticketId, Is.EqualTo(expected));
            });
        }

        [TestCase("FWOT", "FWOT")]
        [TestCase("FWOTabc", "FWOT")]
        [TestCase("OTHER123", "FWOT")]
        [TestCase("FWOT123", "")]
        [TestCase("0", "FWOT")]
        [TestCase("FWOT-1", "FWOT")]
        [TestCase("+5", "FWOT")]
        [TestCase("1.5", "FWOT")]
        [TestCase("", "FWOT")]
        [TestCase(null, "FWOT")]
        [TestCase("99999999999999999999", "FWOT")]
        public void TryParse_RejectsOtherInput(string? input, string? prefix)
        {
            bool parsed = TicketIdFormat.TryParse(input, prefix, out long ticketId);

            Assert.Multiple(() =>
            {
                Assert.That(parsed, Is.False);
                Assert.That(ticketId, Is.Zero);
            });
        }

        [TestCase("FWOT", true)]
        [TestCase("", true)]
        [TestCase(null, true)]
        [TestCase(" CR_1- ", true)]
        [TestCase("ABCDEFGHIJKLMNOP", true)]
        [TestCase("ABCDEFGHIJKLMNOPQ", false)]
        [TestCase("FW OT", false)]
        [TestCase("FWOT<", false)]
        [TestCase("FWÖT", false)]
        [TestCase("1", false)]
        [TestCase(" 42 ", false)]
        [TestCase("T1", true)]
        public void IsValidPrefix_AllowsShortPrefixesOfLettersDigitsDashAndUnderscore(string? prefix, bool expected)
        {
            Assert.That(TicketIdFormat.IsValidPrefix(prefix), Is.EqualTo(expected));
        }

        [Test]
        public void NormalizePrefix_CutsLongPrefixes()
        {
            Assert.Multiple(() =>
            {
                Assert.That(TicketIdFormat.NormalizePrefix("ABCDEFGHIJKLMNOPQRST"), Is.EqualTo("ABCDEFGHIJKLMNOP"));
                Assert.That(TicketIdFormat.NormalizePrefix("   "), Is.Empty);
                Assert.That(TicketIdFormat.NormalizePrefix("\"x\""), Is.EqualTo("x"));
            });
        }

        [Test]
        public void DigitPrefix_IsNotUsed_SoPlainAndPrefixedIdsStayDistinct()
        {
            Assert.Multiple(() =>
            {
                Assert.That(TicketIdFormat.NormalizePrefix("1"), Is.Empty);
                Assert.That(TicketIdFormat.Format(123, "1"), Is.EqualTo("123"));
                Assert.That(TicketIdFormat.TryParse("123", "1", out long plainId), Is.True);
                Assert.That(plainId, Is.EqualTo(123));
                Assert.That(TicketIdFormat.TryParse("T1123", "T1", out long prefixedId), Is.True);
                Assert.That(prefixedId, Is.EqualTo(123));
                Assert.That(TicketIdFormat.TryParse("123", "T1", out long plainWithPrefixId), Is.True);
                Assert.That(plainWithPrefixId, Is.EqualTo(123));
            });
        }

        [Test]
        public void ConfigData_FormatsAndParsesWithTheConfiguredPrefix()
        {
            ConfigData defaults = new();
            ConfigData configured = new() { ReqTicketPrefix = "REQ" };

            Assert.Multiple(() =>
            {
                Assert.That(defaults.ReqTicketPrefix, Is.EqualTo(TicketIdFormat.kDefaultPrefix));
                Assert.That(defaults.FormatTicketId(5), Is.EqualTo("FWOT5"));
                Assert.That(configured.FormatTicketId(5), Is.EqualTo("REQ5"));
                Assert.That(configured.FormatTicketId(null), Is.Empty);
                Assert.That(configured.TryParseTicketId("req5", out long withPrefix), Is.True);
                Assert.That(withPrefix, Is.EqualTo(5));
                Assert.That(configured.TryParseTicketId("FWOT5", out _), Is.False);
            });
        }
    }
}
