using FWO.ExternalSystems.FirewallWrite;
using NUnit.Framework;
using System.Text.Json.Nodes;

namespace FWO.Test
{
    /// <summary>
    /// Converting a Guardicore rule as the rule list returns it into the body of the rule edit (PUT), which restores a
    /// replaced rule: the edit rejects the read-only fields of the list and takes ids instead of reference objects.
    /// </summary>
    [TestFixture]
    internal class GuardicoreRulesTest
    {
        /// <summary>
        /// A rule as the rule list of Centra v52.8 returns it (read-only fields, label objects in the sides and the scope),
        /// with the side fields of the v4 list format (label groups, assets and user groups as objects).
        /// </summary>
        private const string kListedRule = """
            {
              "id": "r-1", "action": "ALLOW", "section_position": "ALLOW", "enabled": true, "ruleset_name": "APP-1003",
              "comments": "FWOC6", "ip_protocols": ["TCP"], "ports": [345], "port_ranges": [{"start": 8000, "end": 8010}],
              "exclude_ports": [8005], "exclude_port_ranges": [], "icmp_matches": [], "network_profile": "CORPORATE",
              "attributes": {"worksite": "ws-1"},
              "scope": [{"id": "lab-scope", "key": "Env", "value": "Prod"}],
              "author": {"id": "u-1", "username": "api-user", "description": ""},
              "creation_time": 1796077532724, "last_change_time": 1796078777610, "hit_count": 0,
              "hit_count_reset_time": 1796077532724, "last_hit": null, "read_only": false, "recently_hit": false,
              "state": "MODIFIED",
              "source": {
                "labels": {"or_labels": [{"and_labels": [{"id": "lab-1", "key": "AppRole", "value": "AR1"}, {"id": "lab-2"}]}, {"and_labels": ["lab-3"]}]},
                "label_groups": [{"id": "lg-1", "name": "Group: 1"}],
                "assets": [{"id": "a-1", "name": "srv-1"}],
                "asset_ids": ["a-0"],
                "processes": ["/usr/bin/curl"],
                "unknown_side_field": ["x"]
              },
              "destination": {
                "subnets": ["10.20.1.0/24"],
                "address_classification": "Private",
                "user_groups": [{"id": "ug-1", "title": "Admins"}],
                "domains": ["example.org"]
              }
            }
            """;

        private const string kEditBody = """
            {
              "section_position": "ALLOW", "action": "ALLOW", "enabled": true, "ruleset_name": "APP-1003", "comments": "FWOC6",
              "ip_protocols": ["TCP"], "ports": [345], "port_ranges": [{"start": 8000, "end": 8010}], "exclude_ports": [8005],
              "exclude_port_ranges": [], "icmp_matches": [], "network_profile": "CORPORATE", "attributes": {"worksite": "ws-1"},
              "scope": ["lab-scope"],
              "source": {
                "labels": {"or_labels": [{"and_labels": ["lab-1", "lab-2"]}, {"and_labels": ["lab-3"]}]},
                "processes": ["/usr/bin/curl"],
                "asset_ids": ["a-0", "a-1"],
                "label_group_ids": ["lg-1"]
              },
              "destination": {
                "address_classification": "Private",
                "subnets": ["10.20.1.0/24"],
                "domains": ["example.org"],
                "user_group_ids": ["ug-1"]
              }
            }
            """;

        [Test]
        public void EditBody_KeepsTheEditableFieldsWithIdsInsteadOfObjects()
        {
            JsonObject body = GuardicoreRules.EditBody(JsonNode.Parse(kListedRule)!.AsObject());

            Assert.That(JsonNode.DeepEquals(body, JsonNode.Parse(kEditBody)), Is.True, body.ToJsonString());
        }

        [Test]
        public void EditBody_OfAMinimalRule_HasEmptySidesAndNoScope()
        {
            JsonObject body = GuardicoreRules.EditBody(JsonNode.Parse("""{"id":"r-2","action":"ALLOW","section_position":"ALLOW","source":null}""")!.AsObject());

            Assert.That(JsonNode.DeepEquals(body, JsonNode.Parse("""{"action":"ALLOW","section_position":"ALLOW","source":{},"destination":{}}""")),
                Is.True, body.ToJsonString());
        }

        [Test]
        public void IsUnchanged_OnlyForAPublishedRule()
        {
            Assert.Multiple(() =>
            {
                Assert.That(GuardicoreRules.IsUnchanged(JsonNode.Parse("""{"state":"UNCHANGED"}""")), Is.True);
                Assert.That(GuardicoreRules.IsUnchanged(JsonNode.Parse("""{"state":"unchanged"}""")), Is.True);
                Assert.That(GuardicoreRules.IsUnchanged(JsonNode.Parse("""{"state":"MODIFIED"}""")), Is.False);
                Assert.That(GuardicoreRules.IsUnchanged(JsonNode.Parse("""{"state":"CREATED"}""")), Is.False);
                Assert.That(GuardicoreRules.IsUnchanged(JsonNode.Parse("""{"id":"r-1"}""")), Is.False, "without a state, nothing says the rule is published");
                Assert.That(GuardicoreRules.IsUnchanged(null), Is.False);
            });
        }

        [Test]
        public void EditBody_DoesNotChangeTheListedRule()
        {
            JsonObject listed = JsonNode.Parse(kListedRule)!.AsObject();

            GuardicoreRules.EditBody(listed);

            Assert.That(JsonNode.DeepEquals(listed, JsonNode.Parse(kListedRule)), Is.True);
        }
    }
}
