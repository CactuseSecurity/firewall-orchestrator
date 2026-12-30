using FWO.Config.Api.Data;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class ConfigDataTest
    {
        [TestCase(0)]
        [TestCase(-5)]
        [TestCase(int.MinValue)]
        public void ElementsPerFetchBelowOneFallsBackToTheDefault(int storedValue)
        {
            ConfigData configData = new() { ElementsPerFetch = storedValue };

            Assert.That(configData.ElementsPerFetch, Is.EqualTo(ConfigData.kDefaultElementsPerFetch));
        }

        [TestCase(1)]
        [TestCase(250)]
        public void APositiveElementsPerFetchIsKept(int storedValue)
        {
            ConfigData configData = new() { ElementsPerFetch = storedValue };

            Assert.That(configData.ElementsPerFetch, Is.EqualTo(storedValue));
        }

        [Test]
        public void AStoredElementsPerFetchOfZeroIsReplacedWhenLoaded()
        {
            ConfigData configData = Newtonsoft.Json.JsonConvert.DeserializeObject<ConfigData>("{\"elementsPerFetch\": 0}")!;

            Assert.That(configData.ElementsPerFetch, Is.EqualTo(ConfigData.kDefaultElementsPerFetch));
        }
    }
}
