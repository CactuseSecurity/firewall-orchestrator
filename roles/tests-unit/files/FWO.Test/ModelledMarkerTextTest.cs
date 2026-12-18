using FWO.Services.Modelling;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class ModelledMarkerTextTest
    {
        [TestCase("Web access FWOC456", "FWOC", "Web access 456")]
        [TestCase("fwoc1 and FWOC2", "FWOC", "1 and 2")]
        [TestCase("FWOC-test", "FWOC", "FWOC-test")]
        [TestCase("plain", "FWOC", "plain")]
        [TestCase(null, "FWOC", "")]
        [TestCase("FWOC1", "", "FWOC1")]
        public void Strip_RemovesMarkersFollowedByDigits(string? text, string marker, string expected)
        {
            Assert.That(ModelledMarkerText.Strip(text, marker), Is.EqualTo(expected));
        }

        [TestCase("rule (FWOC123)", "FWOC", 1)]
        [TestCase("FWOC456 rule (fwoc123)", "FWOC", 2)]
        [TestCase("FWOC-test (FWOC123)", "FWOC", 1)]
        [TestCase("FWOC", "FWOC", 0)]
        [TestCase(null, "FWOC", 0)]
        public void CountMarkedIds_CountsMarkersFollowedByDigits(string? text, string marker, int expected)
        {
            Assert.That(ModelledMarkerText.CountMarkedIds(text, marker), Is.EqualTo(expected));
        }
    }
}
