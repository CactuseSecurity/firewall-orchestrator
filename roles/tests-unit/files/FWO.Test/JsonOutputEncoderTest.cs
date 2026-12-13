using FWO.Encoders;
using NUnit.Framework;
using System.Text.Json;

namespace FWO.Test
{
    [TestFixture]
    [Parallelizable]
    internal class JsonOutputEncoderTest
    {
        [TestCase("plain")]
        [TestCase("action=\"accept\"")]
        [TestCase("back\\slash")]
        [TestCase("line\nbreak\r\u0001")]
        [TestCase("\", \"injected\": \"x")]
        [TestCase("<b>Grüße</b>")]
        [TestCase("")]
        public void EncodeString_RoundTripsAsOneJsonString(string value)
        {
            string encoded = JsonOutputEncoder.EncodeString(value);

            using JsonDocument document = JsonDocument.Parse($"{{\"key\": {encoded}}}");
            JsonElement root = document.RootElement;
            Assert.Multiple(() =>
            {
                Assert.That(root.EnumerateObject().Count(), Is.EqualTo(1));
                Assert.That(root.GetProperty("key").GetString(), Is.EqualTo(value));
            });
        }

        [Test]
        public void EncodeString_TreatsNullAsEmpty()
        {
            Assert.That(JsonOutputEncoder.EncodeString(null), Is.EqualTo("\"\""));
        }
    }
}
