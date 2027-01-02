using FWO.Basics;
using FWO.Data;
using FWO.Ui.Display;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Verifies that the JSON rule export keeps imported values inside their JSON string.
    /// </summary>
    [TestFixture]
    internal class RuleDisplayJsonTest
    {
        private const string kInjectedHeader = "x\", \"injected\": \"1\" } { \"\\";
        private static readonly List<string> kSectionHeaderOnly = ["section header"];

        [Test]
        public void DisplayRuleJsonObject_SectionHeaderWithJsonPayload_StaysOneStringValue()
        {
            RuleDisplayJson ruleDisplayJson = new(new SimulatedUserConfig());
            Rule rule = new() { SectionHeader = kInjectedHeader };

            string json = ruleDisplayJson.DisplayRuleJsonObject(rule, ReportType.Rules).TrimEnd().TrimEnd(',');
            JObject parsed = JObject.Parse(json);

            Assert.Multiple(() =>
            {
                Assert.That(parsed.Properties().Select(property => property.Name), Is.EquivalentTo(kSectionHeaderOnly));
                Assert.That(parsed["section header"]!.Value<string>(), Is.EqualTo(kInjectedHeader));
            });
        }

        [Test]
        public void DisplayTreeHeaderJsonObject_Layer_WritesTypeNumberAndText()
        {
            RuleDisplayJson ruleDisplayJson = new(new SimulatedUserConfig());

            JObject parsed = JObject.Parse(ruleDisplayJson.DisplayTreeHeaderJsonObject("layer", "1", "Layer A").TrimEnd().TrimEnd(','));

            Assert.That(parsed, Is.EqualTo(JObject.Parse("{\"header type\": \"layer\", \"number\": \"1\", \"section header\": \"Layer A\"}")).Using<JToken>(JToken.DeepEquals));
        }

        [Test]
        public void DisplayTreeHeaderJsonObject_Section_OmitsNumber_AndEscapesText()
        {
            RuleDisplayJson ruleDisplayJson = new(new SimulatedUserConfig());

            JObject parsed = JObject.Parse(ruleDisplayJson.DisplayTreeHeaderJsonObject("section", "", kInjectedHeader).TrimEnd().TrimEnd(','));

            Assert.Multiple(() =>
            {
                Assert.That(parsed.ContainsKey("number"), Is.False);
                Assert.That(parsed["header type"]!.Value<string>(), Is.EqualTo("section"));
                Assert.That(parsed["section header"]!.Value<string>(), Is.EqualTo(kInjectedHeader));
            });
        }

        [Test]
        public void DisplayTreeHeaderJsonObject_Reference_WritesListedIn()
        {
            RuleDisplayJson ruleDisplayJson = new(new SimulatedUserConfig());

            JObject parsed = JObject.Parse(ruleDisplayJson.DisplayTreeHeaderJsonObject("rulebase reference", "", "RB", "Start A").TrimEnd().TrimEnd(','));

            Assert.That(parsed["listed in"]!.Value<string>(), Is.EqualTo("Start A"));
        }

        [Test]
        public void DisplayRuleJsonObject_WritesDisplayNumber()
        {
            RuleDisplayJson ruleDisplayJson = new(new SimulatedUserConfig());
            Rule rule = new() { Name = "r", OrderNumber = 3, DisplayOrderNumberString = "1.2.1" };

            JObject parsed = JObject.Parse(ruleDisplayJson.DisplayRuleJsonObject(rule, ReportType.ResolvedRules).TrimEnd().TrimEnd(','));

            Assert.That(parsed["number"]!.Value<int>(), Is.EqualTo(3));
            Assert.That(parsed["display number"]!.Value<string>(), Is.EqualTo("1.2.1"));
        }
    }
}
