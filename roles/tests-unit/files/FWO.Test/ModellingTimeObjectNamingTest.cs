using FWO.Data.Modelling;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Tests the generated names of modelled time objects: date format, prefix, counter on collision and the length
    /// limit of Check Point.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class ModellingTimeObjectNamingTest
    {
        private static readonly DateOnly kEnd = new(2026, 12, 15);

        private static ModellingNamingConvention Convention(string format = ModellingTimeObjectNaming.kDefaultDateFormat, string prefix = "") =>
            new() { TimeObjectDateFormat = format, TimeObjectPrefix = prefix };

        [TestCase("yyyyMMdd", "", "20261215")]
        [TestCase("yyMMdd", "", "261215")]
        [TestCase("ddMMyyyy", "", "15122026")]
        [TestCase("ddMMyy", "fwo", "fwo151226")]
        [TestCase("yyyyMMdd", "T", "T20261215")]
        [TestCase("yyyyMMdd", " fw ", "fw20261215")]
        public void BaseName_UsesPrefixAndDateFormat(string format, string prefix, string expected)
        {
            Assert.That(ModellingTimeObjectNaming.BaseName(kEnd, Convention(format, prefix)), Is.EqualTo(expected));
        }

        [Test]
        public void BaseName_WithUnknownFormatUsesTheDefault()
        {
            Assert.That(ModellingTimeObjectNaming.BaseName(kEnd, Convention("MM/dd")), Is.EqualTo("20261215"));
        }

        [Test]
        public void FreeName_ReturnsTheBaseNameIfItIsFree()
        {
            Assert.That(ModellingTimeObjectNaming.FreeName(kEnd, Convention(), _ => false), Is.EqualTo("20261215"));
        }

        [Test]
        public void FreeName_AppendsACounterIfTheNameFits()
        {
            HashSet<string> taken = new(StringComparer.OrdinalIgnoreCase) { "20261215", "20261215_2" };
            Assert.That(ModellingTimeObjectNaming.FreeName(kEnd, Convention(), taken.Contains), Is.EqualTo("20261215_3"));
        }

        [Test]
        public void FreeName_ReplacesTheEndOfThePrefixIfTheCounterDoesNotFit()
        {
            HashSet<string> taken = new(StringComparer.OrdinalIgnoreCase) { "fwo20261215" };
            Assert.That(ModellingTimeObjectNaming.FreeName(kEnd, Convention(prefix: "fwo"), taken.Contains), Is.EqualTo("fw220261215"));
        }

        [Test]
        public void FreeName_ReturnsNullIfNoNameFits()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ModellingTimeObjectNaming.FreeName(kEnd, Convention(prefix: "f"), _ => true), Is.Null);
                Assert.That(ModellingTimeObjectNaming.FreeName(kEnd, Convention(), _ => true), Is.Null);
            });
        }

        [Test]
        public void IsValid_ChecksFormatAndLength()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ModellingTimeObjectNaming.IsValid(Convention("yyyyMMdd", "fwo")), Is.True);
                Assert.That(ModellingTimeObjectNaming.IsValid(Convention("yyyyMMdd", "fwoT")), Is.False);
                Assert.That(ModellingTimeObjectNaming.IsValid(Convention("yyMMdd", "fwoTi")), Is.True);
                Assert.That(ModellingTimeObjectNaming.IsValid(Convention("yyMMdd", "fwoTim")), Is.False);
                Assert.That(ModellingTimeObjectNaming.IsValid(Convention("MM/dd")), Is.False);
                Assert.That(ModellingTimeObjectNaming.MaxPrefixLength("yyyyMMdd"), Is.EqualTo(3));
            });
        }
    }
}
