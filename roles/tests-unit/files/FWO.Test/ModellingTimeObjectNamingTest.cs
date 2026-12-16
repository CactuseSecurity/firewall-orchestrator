using FWO.Data.Modelling;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Tests the generated names of modelled time objects: date format, user part, counter on collision and the length
    /// limit of Check Point.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class ModellingTimeObjectNamingTest
    {
        private static readonly DateOnly kEnd = new(2026, 12, 15);

        private static ModellingNamingConvention Convention(string format = ModellingTimeObjectNaming.kDefaultDateFormat, int userChars = 0) =>
            new() { TimeObjectDateFormat = format, TimeObjectUserChars = userChars };

        [TestCase("yyyyMMdd", 0, "imat", "20261215")]
        [TestCase("yyMMdd", 0, "imat", "261215")]
        [TestCase("ddMMyyyy", 0, "imat", "15122026")]
        [TestCase("ddMMyy", 3, "imat", "ima151226")]
        [TestCase("yyyyMMdd", 3, "I.Mat", "ima20261215")]
        [TestCase("yyyyMMdd", 3, "Ä.b", "b20261215")]
        [TestCase("yyyyMMdd", 3, null, "20261215")]
        public void BaseName_UsesUserPartAndDateFormat(string format, int userChars, string? userName, string expected)
        {
            Assert.That(ModellingTimeObjectNaming.BaseName(kEnd, userName, Convention(format, userChars)), Is.EqualTo(expected));
        }

        [Test]
        public void BaseName_WithUnknownFormatUsesTheDefault()
        {
            Assert.That(ModellingTimeObjectNaming.BaseName(kEnd, null, Convention("MM/dd")), Is.EqualTo("20261215"));
        }

        [Test]
        public void FreeName_ReturnsTheBaseNameIfItIsFree()
        {
            Assert.That(ModellingTimeObjectNaming.FreeName(kEnd, null, Convention(), _ => false), Is.EqualTo("20261215"));
        }

        [Test]
        public void FreeName_AppendsACounterIfTheNameFits()
        {
            HashSet<string> taken = new(StringComparer.OrdinalIgnoreCase) { "20261215", "20261215_2" };
            Assert.That(ModellingTimeObjectNaming.FreeName(kEnd, null, Convention(), taken.Contains), Is.EqualTo("20261215_3"));
        }

        [Test]
        public void FreeName_ReplacesTheEndOfTheUserPartIfTheCounterDoesNotFit()
        {
            HashSet<string> taken = new(StringComparer.OrdinalIgnoreCase) { "ima20261215" };
            Assert.That(ModellingTimeObjectNaming.FreeName(kEnd, "imat", Convention(userChars: 3), taken.Contains), Is.EqualTo("im220261215"));
        }

        [Test]
        public void FreeName_ReturnsNullIfNoNameFits()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ModellingTimeObjectNaming.FreeName(kEnd, "i", Convention(userChars: 3), _ => true), Is.Null);
                Assert.That(ModellingTimeObjectNaming.FreeName(kEnd, null, Convention(), _ => true), Is.Null);
            });
        }

        [Test]
        public void IsValid_ChecksFormatAndLength()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ModellingTimeObjectNaming.IsValid(Convention("yyyyMMdd", 3)), Is.True);
                Assert.That(ModellingTimeObjectNaming.IsValid(Convention("yyyyMMdd", 4)), Is.False);
                Assert.That(ModellingTimeObjectNaming.IsValid(Convention("yyMMdd", 5)), Is.True);
                Assert.That(ModellingTimeObjectNaming.IsValid(Convention("yyMMdd", -1)), Is.False);
                Assert.That(ModellingTimeObjectNaming.IsValid(Convention("MM/dd", 0)), Is.False);
                Assert.That(ModellingTimeObjectNaming.MaxUserChars("yyyyMMdd"), Is.EqualTo(3));
                Assert.That(ModellingTimeObjectNaming.UserPart("imat", 0), Is.Empty);
            });
        }
    }
}
