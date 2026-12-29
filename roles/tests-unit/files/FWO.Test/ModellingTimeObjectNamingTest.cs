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
        public void NameParts_UseTheEndDateOrForAnOpenEndTheStartDateWithMarker()
        {
            DateOnly start = new(2026, 3, 1);
            Assert.Multiple(() =>
            {
                Assert.That(ModellingTimeObjectNaming.NameParts(start, kEnd, " fw ", "_A", Convention()),
                    Is.EqualTo(new TimeObjectNameParts("fw", "20261215", "_A")));
                Assert.That(ModellingTimeObjectNaming.NameParts(null, kEnd, null, null, Convention("yyMMdd")),
                    Is.EqualTo(new TimeObjectNameParts("", "261215", "")));
                Assert.That(ModellingTimeObjectNaming.NameParts(start, null, "", "", Convention())?.DatePart,
                    Is.EqualTo("20260301" + ModellingTimeObjectNaming.kOpenEndMarker));
                Assert.That(ModellingTimeObjectNaming.NameParts(null, null, "fw", "", Convention()), Is.Null);
            });
        }

        [Test]
        public void FreeName_KeepsTheSuffixAtTheEndAndCountsBeforeIt()
        {
            TimeObjectNameParts parts = new("", "261215", "_A");
            HashSet<string> taken = new(StringComparer.OrdinalIgnoreCase) { "261215_A" };
            Assert.Multiple(() =>
            {
                Assert.That(ModellingTimeObjectNaming.FreeName(parts, _ => false), Is.EqualTo("261215_A"));
                Assert.That(ModellingTimeObjectNaming.FreeName(parts, taken.Contains), Is.EqualTo("261215_2_A"));
            });
        }

        [Test]
        public void FreeName_ShortensThePrefixToMakeRoomForTheSuffix()
        {
            TimeObjectNameParts parts = new("fwo", "20261215", "_A");
            HashSet<string> taken = new(StringComparer.OrdinalIgnoreCase) { "f20261215_A" };
            Assert.Multiple(() =>
            {
                Assert.That(ModellingTimeObjectNaming.FreeName(parts, _ => false), Is.EqualTo("f20261215_A"));
                Assert.That(ModellingTimeObjectNaming.FreeName(parts, taken.Contains), Is.EqualTo("220261215_A"));
            });
        }

        [Test]
        public void FreeName_ReturnsNullIfDateAndSuffixLeaveNoRoom()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ModellingTimeObjectNaming.FreeName(new TimeObjectNameParts("", "20261215", "_req"), _ => false), Is.Null);
                Assert.That(ModellingTimeObjectNaming.FreeName(new TimeObjectNameParts("", "20261215", "_A"), _ => true), Is.Null);
            });
        }

        [Test]
        public void FreeName_NamesAnOpenEndByItsStartDate()
        {
            TimeObjectNameParts? parts = ModellingTimeObjectNaming.NameParts(new DateOnly(2026, 3, 1), null, "fwo", "", Convention());
            Assert.That(parts, Is.Not.Null);
            Assert.That(ModellingTimeObjectNaming.FreeName(parts!, _ => false), Is.EqualTo("fw20260301-"));
        }

        [Test]
        public void IsTooLong_ComparesTheTrimmedNameWithTheCheckPointLimit()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ModellingTimeObjectNaming.IsTooLong("20261231"), Is.False);
                Assert.That(ModellingTimeObjectNaming.IsTooLong(" 12345678901 "), Is.False);
                Assert.That(ModellingTimeObjectNaming.IsTooLong("Projekt-X-Q1"), Is.True);
                Assert.That(ModellingTimeObjectNaming.IsTooLong(null), Is.False);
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
                Assert.That(ModellingTimeObjectNaming.IsValid(new ModellingNamingConvention { TimeObjectApproverPrefix = "appr" }), Is.False);
                Assert.That(ModellingTimeObjectNaming.IsValid(new ModellingNamingConvention { TimeObjectApproverPrefix = "app" }), Is.True);
            });
        }

        [Test]
        public void LeavesRoomForCounter_NeedsTwoCharactersBesideDateAndSuffix()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ModellingTimeObjectNaming.LeavesRoomForCounter("yyyyMMdd", null), Is.True);
                Assert.That(ModellingTimeObjectNaming.LeavesRoomForCounter("yyyyMMdd", "_"), Is.True);
                Assert.That(ModellingTimeObjectNaming.LeavesRoomForCounter("yyyyMMdd", "_A"), Is.False);
                Assert.That(ModellingTimeObjectNaming.LeavesRoomForCounter("yyMMdd", "_A"), Is.True);
            });
        }
    }
}
