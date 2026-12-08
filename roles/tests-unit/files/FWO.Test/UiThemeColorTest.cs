using FWO.Ui.Services.Theme;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Checks the colour arithmetic of the UI themes: hex validation, WCAG 2.x contrast, readable text colour,
    /// mixing and the RGB triplets Bootstrap needs.
    /// </summary>
    [TestFixture]
    public class UiThemeColorTest
    {
        private const double kTolerance = 0.01;

        [TestCase("#054b8c")]
        [TestCase("#ABCDEF")]
        public void IsValidHexAcceptsSixDigitHex(string value)
        {
            Assert.That(UiThemeColor.IsValidHex(value), Is.True);
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("#fff")]
        [TestCase("054b8c")]
        [TestCase("#054b8c0")]
        [TestCase("#fff;}body{")]
        [TestCase("#054b8c\n")]
        public void IsValidHexRejectsEverythingElse(string? value)
        {
            Assert.That(UiThemeColor.IsValidHex(value), Is.False);
        }

        [Test]
        public void BlackOnWhiteIsTwentyOne()
        {
            Assert.That(UiThemeColor.ContrastRatio("#000000", "#ffffff"), Is.EqualTo(21).Within(kTolerance));
        }

        [Test]
        public void SameColourIsOne()
        {
            Assert.That(UiThemeColor.ContrastRatio("#054b8c", "#054b8c"), Is.EqualTo(1).Within(kTolerance));
        }

        [Test]
        public void OldHeadingOnPageBackgroundIsLow()
        {
            Assert.That(UiThemeColor.ContrastRatio("#2fa5ed", "#eef2f6"), Is.EqualTo(2.42).Within(kTolerance));
        }

        [Test]
        public void ContrastIsSymmetric()
        {
            Assert.That(UiThemeColor.ContrastRatio("#eef2f6", "#2fa5ed"), Is.EqualTo(UiThemeColor.ContrastRatio("#2fa5ed", "#eef2f6")));
        }

        [TestCase("#054b8c", "#1f2933", "#ffffff")]
        [TestCase("#ffd400", "#1f2933", "#1f2933")]
        [TestCase("#0ea5e9", "#0f172a", "#0f172a")]
        public void ReadableOnPicksTheStrongerText(string background, string darkCandidate, string expected)
        {
            Assert.That(UiThemeColor.ReadableOn(background, darkCandidate), Is.EqualTo(expected));
        }

        [Test]
        public void MixBlendsHalfway()
        {
            Assert.That(UiThemeColor.Mix("#000000", "#ffffff", 0.5), Is.EqualTo("#808080"));
        }

        [Test]
        public void ToRgbTripletWritesDecimalChannels()
        {
            Assert.That(UiThemeColor.ToRgbTriplet("#054b8c"), Is.EqualTo("5, 75, 140"));
        }
    }
}
