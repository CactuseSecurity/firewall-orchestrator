using System.Text.Json.Nodes;
using FWO.ExternalSystems.FirewallWrite;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Reading Illumio rules: the connection marker as whole word of the description, the enabled state, and the comparison
    /// with the rule FWO would write, which ignores order and treats empty values as missing.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class IllumioRulesTest
    {
        [TestCase("FWOC12", true)]
        [TestCase("FWOC12 web access", true)]
        [TestCase("FWOC123", false)]
        [TestCase("XFWOC12", false)]
        [TestCase("", false)]
        public void BelongsTo_FindsTheMarkerAsWholeWord(string description, bool expected)
        {
            Assert.That(IllumioRules.BelongsTo(new JsonObject { ["description"] = description }, "FWOC12"), Is.EqualTo(expected));
        }

        [Test]
        public void IsEnabled_ReadsTheStateAndDefaultsToEnabled()
        {
            Assert.Multiple(() =>
            {
                Assert.That(IllumioRules.IsEnabled(new JsonObject { ["enabled"] = false }), Is.False);
                Assert.That(IllumioRules.IsEnabled(new JsonObject { ["enabled"] = true }), Is.True);
                Assert.That(IllumioRules.IsEnabled(new JsonObject()), Is.True);
                Assert.That(IllumioRules.IsEnabled(null), Is.True);
            });
        }

        [Test]
        public void Matches_IgnoresOrderAndEmptyValuesAndFieldsTheTargetDoesNotName()
        {
            JsonObject existing = JsonNode.Parse("""
                {"href":"/orgs/1/sec_policy/draft/rule_sets/5/sec_rules/7","description":"FWOC12","enabled":true,"stateless":false,
                 "consumers":[{"ip_list":{"href":"/b"}},{"ip_list":{"href":"/a"}}],"providers":[{"label":{"href":"/l"},"exclusion":false}],
                 "ingress_services":[{"proto":17,"port":53},{"proto":6,"port":443}],"egress_services":[],"network_type":"brn"}
                """)!.AsObject();
            JsonObject target = JsonNode.Parse("""
                {"description":"FWOC12","enabled":true,"unscoped_consumers":false,"consumers":[{"ip_list":{"href":"/a"}},{"ip_list":{"href":"/b"}}],
                 "providers":[{"label":{"href":"/l"}}],"ingress_services":[{"proto":6,"port":443},{"proto":17,"port":53}],"egress_services":null}
                """)!.AsObject();
            Assert.That(IllumioRules.Matches(existing, target), Is.True);
        }

        [TestCase("description", "\"FWOC13\"")]
        [TestCase("enabled", "false")]
        [TestCase("unscoped_consumers", "true")]
        [TestCase("consumers", """[{"ip_list":{"href":"/a"}}]""")]
        [TestCase("ingress_services", """[{"proto":6,"port":443,"to_port":444}]""")]
        [TestCase("ingress_services", """[{"proto":6,"port":443.5}]""")]
        public void Matches_SeesEveryDifferenceInANamedField(string field, string value)
        {
            JsonObject existing = JsonNode.Parse("""
                {"description":"FWOC12","enabled":true,"consumers":[{"ip_list":{"href":"/a"}},{"ip_list":{"href":"/b"}}],
                 "ingress_services":[{"proto":6,"port":443}]}
                """)!.AsObject();
            JsonObject target = existing.DeepClone().AsObject();
            target[field] = JsonNode.Parse(value);
            Assert.That(IllumioRules.Matches(existing, target), Is.False);
        }

        [Test]
        public void Text_ReadsStringsAndOtherValues()
        {
            Assert.Multiple(() =>
            {
                Assert.That(IllumioRules.Text(JsonValue.Create("x")), Is.EqualTo("x"));
                Assert.That(IllumioRules.Text(JsonValue.Create(7)), Is.EqualTo("7"));
                Assert.That(IllumioRules.Text(new JsonObject()), Is.Empty);
                Assert.That(IllumioRules.Text(null), Is.Empty);
            });
        }
    }
}
