using FWO.Basics.Exceptions;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Workflow;
using FWO.ExternalSystems.FirewallWrite;
using NUnit.Framework;
using System.Text.Json.Nodes;
using static FWO.Test.FirewallWriteTestSupport;

namespace FWO.Test
{
    /// <summary>
    /// New rules are written disabled while the device specific setting provisionNewRulesDisabled is on: the enabled field of
    /// the rendered rule create body is set to false, also against a customized template, while rule changes stay untouched
    /// and vendors without such a field fail before anything is sent.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class FirewallDisabledRulesTest
    {
        private const string kCheckPointLogin = "{\"sid\":\"sid-1\"}";
        private const string kAddAccessRule = "add-access-rule";
        private const string kEnabled = "enabled";
        private static readonly Dictionary<string, string> kImportedRuleLayers = new() { { "uid-1", "imported-layer" } };
        internal static readonly string[] expected = new[] { "uid-1", "gw-@@RULE_ID@@" };

        private static GatewayDeviceSpecificSettings DisabledSettings() => new() { FwWriteDeleteObjects = true, ProvisionNewRulesDisabled = true };

        private static (FirewallWriter Writer, FirewallSimulation Simulation) Writer(FirewallWriteContext context)
        {
            FirewallSimulation simulation = new();
            simulation.Handler = request => Ok(request.Resource == "login" ? kCheckPointLogin : "{}");
            return (new FirewallWriter(new FixedFirewallWriteDataSource(context), new SimulatedFirewallWriteClientFactory(simulation)), simulation);
        }

        private static WfImplTask AccessTask()
        {
            WfImplTask task = Task(WfTaskType.access, Network("src", null), Network("dst", null, field: ElemFieldType.destination), Service("https", 6, 443));
            task.RuleAction = 1;
            return task;
        }

        private static JsonNode NewRule(FirewallSimulation simulation) =>
            JsonNode.Parse(simulation.Requests.Single(request => request.Resource == kAddAccessRule).Body!)!;

        [Test]
        public async Task CheckPoint_NewRuleIsWrittenDisabledWhenTheSettingIsOn()
        {
            (FirewallWriter writer, FirewallSimulation simulation) = Writer(Context(FirewallVendors.kCheckPointR8x, DisabledSettings()));

            ModifyFirewallResult result = await writer.ModifyFirewall(AccessTask());

            JsonNode rule = NewRule(simulation);
            using (Assert.EnterMultipleScope())
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(rule[kEnabled]!.GetValue<bool>(), Is.False);
                Assert.That(rule["name"]!.GetValue<string>(), Is.EqualTo("rule-1"));
                Assert.That(result.Message, Does.Contain("provisionNewRulesDisabled"));
            }
        }

        [Test]
        public async Task CheckPoint_NewRuleKeepsTheTemplateWhenTheSettingIsOff()
        {
            (FirewallWriter writer, FirewallSimulation simulation) = Writer(Context(FirewallVendors.kCheckPointR8x));

            ModifyFirewallResult result = await writer.ModifyFirewall(AccessTask());

            using (Assert.EnterMultipleScope())
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(NewRule(simulation).AsObject().ContainsKey(kEnabled), Is.False);
                Assert.That(result.Message, Does.Not.Contain("provisionNewRulesDisabled"));
            }
        }

        [Test]
        public async Task CheckPoint_SettingWinsOverACustomizedTemplate()
        {
            GatewayDeviceSpecificSettings settings = DisabledSettings();
            settings.FwWriteTemplates[FirewallWriteOperation.RuleCreate] =
                "{\"layer\":\"@@LAYER_NAME@@\",\"name\":\"@@RULE_NAME@@\",\"enabled\":true,\"action\":\"@@RULE_ACTION@@\",\"source\":@@RULE_SOURCES@@}";
            (FirewallWriter writer, FirewallSimulation simulation) = Writer(Context(FirewallVendors.kCheckPointR8x, settings));

            ModifyFirewallResult result = await writer.ModifyFirewall(AccessTask());

            JsonNode rule = NewRule(simulation);
            using (Assert.EnterMultipleScope())
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(rule[kEnabled]!.GetValue<bool>(), Is.False);
                Assert.That(rule["action"]!.GetValue<string>(), Is.EqualTo("Accept"));
            }
        }

        /// <summary>Both pilot groups stay isolated even when the template overrides or omits install-on.</summary>
        [TestCase(true, """{"install-on":["Policy Targets"],"enabled":true}""")]
        [TestCase(false, """{"install-on":["Policy Targets"],"enabled":true}""")]
        [TestCase(false, """{"enabled":true}""")]
        public async Task CheckPoint_SplitRuleEnforcesTargetsAfterRendering(bool disabled, string template)
        {
            const int secondId = 300;
            FirewallWriteContext context = Context(FirewallVendors.kCheckPointR8x);
            context.Settings.ProvisionNewRulesDisabled = disabled;
            context.Settings.FwWriteTemplates[FirewallWriteOperation.RuleCreate] = template;
            context.Gateway!.Uid = "uid-1";
            context.Management.Devices = [context.Gateway, new() { Id = secondId, Name = "gw-@@RULE_ID@@" }];
            (FirewallWriter writer, FirewallSimulation simulation) = Writer(context);

            ModifyFirewallResult result = await writer.ModifyFirewall(AccessTask(), [kGatewayId, secondId], restrictToGateways: true);

            Assert.That(result.Success, Is.True, result.Message);
            JsonNode rule = NewRule(simulation);
            Assert.That(rule["install-on"]!.AsArray().Select(node => node!.GetValue<string>()), Is.EqualTo(expected));
            Assert.That(rule[kEnabled]!.GetValue<bool>(), Is.EqualTo(!disabled));
        }

        /// <summary>Unusable targets must fail before a split rule can reach the firewall.</summary>
        [TestCase(null)]
        [TestCase("")]
        [TestCase("Policy Targets")]
        public async Task CheckPoint_SplitRuleRequiresExplicitTargets(string? gatewayName)
        {
            FirewallWriteContext context = Context(FirewallVendors.kCheckPointR8x);
            context.Gateway!.Name = gatewayName ?? "";
            (FirewallWriter writer, FirewallSimulation simulation) = Writer(context);
            List<int> targets = gatewayName == null ? [] : [kGatewayId];

            ModifyFirewallResult result = await writer.ModifyFirewall(AccessTask(), targets, restrictToGateways: true);

            Assert.That(result.Success, Is.False);
            Assert.That(simulation.Requests, Is.Empty);
        }

        [Test]
        public async Task CheckPoint_RuleModifyKeepsTheEnabledState()
        {
            FirewallWriteContext context = Context(FirewallVendors.kCheckPointR8x, DisabledSettings()) with { RuleLayerUids = kImportedRuleLayers };
            (FirewallWriter writer, FirewallSimulation simulation) = Writer(context);
            WfImplTask task = Task(WfTaskType.rule_modify, Rule("uid-1"), Network("add", null),
                Network("keep", null, field: ElemFieldType.destination, action: RequestAction.unchanged), Service("https", 6, 443, action: RequestAction.unchanged));

            ModifyFirewallResult result = await writer.ModifyFirewall(task);

            JsonNode rule = JsonNode.Parse(simulation.Requests.Single(request => request.Resource == "set-access-rule").Body!)!;
            using (Assert.EnterMultipleScope())
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(rule.AsObject().ContainsKey(kEnabled), Is.False);
                Assert.That(result.Message, Does.Not.Contain("provisionNewRulesDisabled"));
            }
        }

        /// <summary>
        /// While new rules are provisioned disabled, a customized modify template cannot change the enabled state of an
        /// existing rule; without the setting the template decides as before.
        /// </summary>
        [TestCase(true, true)]
        [TestCase(false, true)]
        [TestCase(true, false)]
        [TestCase(false, false)]
        public async Task CheckPoint_CustomizedModifyTemplateChangesTheEnabledStateOnlyWithoutTheSetting(bool templateEnabled, bool settingOn)
        {
            GatewayDeviceSpecificSettings settings = settingOn ? DisabledSettings() : new GatewayDeviceSpecificSettings { FwWriteDeleteObjects = true };
            settings.FwWriteTemplates[FirewallWriteOperation.RuleModify] =
                $"{{\"uid\":\"@@RULE_UID@@\",\"layer\":\"@@LAYER_NAME@@\",\"enabled\":{(templateEnabled ? "true" : "false")},\"source\":@@RULE_SOURCES@@}}";
            FirewallWriteContext context = Context(FirewallVendors.kCheckPointR8x, settings) with { RuleLayerUids = kImportedRuleLayers };
            (FirewallWriter writer, FirewallSimulation simulation) = Writer(context);
            WfImplTask task = Task(WfTaskType.rule_modify, Rule("uid-1"), Network("add", null),
                Network("keep", null, field: ElemFieldType.destination, action: RequestAction.unchanged), Service("https", 6, 443, action: RequestAction.unchanged));

            ModifyFirewallResult result = await writer.ModifyFirewall(task);

            JsonObject rule = JsonNode.Parse(simulation.Requests.Single(request => request.Resource == "set-access-rule").Body!)!.AsObject();
            using (Assert.EnterMultipleScope())
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(rule.ContainsKey(kEnabled), Is.EqualTo(!settingOn));
                Assert.That(rule["uid"]!.GetValue<string>(), Is.EqualTo("uid-1"));
                Assert.That(rule.ContainsKey("source"), Is.True);
            }
        }

        [Test]
        public async Task Azure_NewRuleFailsBeforeAnythingIsSent()
        {
            (FirewallWriter writer, FirewallSimulation simulation) = Writer(Context(FirewallVendors.kAzureFirewall, DisabledSettings(), "rg1"));
            WfImplTask task = Task(WfTaskType.access, Network(null, "10.0.0.1"), Network(null, "10.0.1.0/24", field: ElemFieldType.destination), Service(null, 6, 443));
            task.RuleAction = 1;

            ModifyFirewallResult result = await writer.ModifyFirewall(task);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(result.Success, Is.False);
                Assert.That(result.Error!.Kind, Is.EqualTo(FirewallWriteErrorKind.Unsupported));
                Assert.That(result.Message, Does.Contain("cannot be created disabled"));
                Assert.That(simulation.Requests, Is.Empty);
            }
        }

        [Test]
        public async Task Azure_ObjectTaskIsWrittenAlthoughTheSettingIsOn()
        {
            FirewallSimulation simulation = new();
            simulation.Handler = request => Ok(request.Resource.Contains("oauth2") ? "{\"access_token\":\"token-1\"}" : "{\"location\":\"westeurope\"}");
            FirewallWriter writer = new(new FixedFirewallWriteDataSource(Context(FirewallVendors.kAzure, DisabledSettings(), "rg1")),
                new SimulatedFirewallWriteClientFactory(simulation));

            ModifyFirewallResult result = await writer.ModifyFirewall(Task(WfTaskType.group_delete));

            Assert.That(result.Error?.Kind, Is.Not.EqualTo(FirewallWriteErrorKind.Unsupported), result.Message);
        }

        /// <summary>The Guardicore client keeps the enabled state of existing rules only while the pilot setting is on.</summary>
        [TestCase(true)]
        [TestCase(false)]
        public void ClientFactory_GuardicoreKeepsTheRuleStateOnlyWithTheSetting(bool settingOn)
        {
            GatewayDeviceSpecificSettings settings = new() { ProvisionNewRulesDisabled = settingOn };

            FirewallWriteClient client = new FirewallWriteClientFactory().Create(Context(FirewallVendors.kGuardicoreManagement, settings));

            Assert.That(((GuardicoreWriteClient)client).KeepsRuleEnabledState, Is.EqualTo(settingOn));
        }

        [TestCase(WfTaskType.access, true, true)]
        [TestCase(WfTaskType.access, false, false)]
        [TestCase(WfTaskType.rule_modify, true, false)]
        [TestCase(WfTaskType.group_create, true, false)]
        public void Applies_OnlyToAccessTasksWithTheSettingOn(WfTaskType taskType, bool settingOn, bool expected)
        {
            GatewayDeviceSpecificSettings settings = new() { ProvisionNewRulesDisabled = settingOn };

            bool applies = FirewallDisabledRules.Applies(Task(taskType), Context(FirewallVendors.kCheckPointR8x, settings));

            Assert.That(applies, Is.EqualTo(expected));
        }

        [TestCase("{\"name\":\"r\",\"enabled\":true}", "{\"name\":\"r\",\"enabled\":false}")]
        [TestCase("{\"name\":\"r\"}", "{\"enabled\":false,\"name\":\"r\"}")]
        [TestCase("{}", "{\"enabled\":false}")]
        [TestCase(" { \"enabled\" : \"yes\" , \"x\":1}", " { \"enabled\" : false , \"x\":1}")]
        [TestCase("{\"enabled\":{\"a\":[1,2]},\"x\":1}", "{\"enabled\":false,\"x\":1}")]
        [TestCase("{\"enabled\":true,\"enabled\":true}", "{\"enabled\":false,\"enabled\":false}")]
        [TestCase("{\"track\":{\"enabled\":true}}", "{\"enabled\":false,\"track\":{\"enabled\":true}}")]
        public void SetTopLevelProperty_ReplacesOrInsertsOnlyTheTopLevelField(string body, string expected)
        {
            string result = FirewallDisabledRules.SetTopLevelProperty(body, kEnabled, "false", FirewallWriteOperation.RuleCreate);

            Assert.That(result, Is.EqualTo(expected));
        }

        /// <summary>
        /// The rest of the body keeps its exact rendering: data escaped by the renderer stays escaped, so it can never form a
        /// placeholder, and non-ASCII text stays as it is.
        /// </summary>
        [Test]
        public void SetTopLevelProperty_KeepsEscapesAndTextUnchanged()
        {
            const string kBody = "{\"comments\":\"\\u0040\\u0040RULE_ID\\u0040\\u0040 Größe\",\"enabled\":true}";

            string result = FirewallDisabledRules.SetTopLevelProperty(kBody, kEnabled, "false", FirewallWriteOperation.RuleCreate);

            Assert.That(result, Is.EqualTo("{\"comments\":\"\\u0040\\u0040RULE_ID\\u0040\\u0040 Größe\",\"enabled\":false}"));
        }

        [Test]
        public void SetTopLevelProperty_ToleratesRuntimePlaceholdersAsBareValues()
        {
            string body = $"{{\"id\":{FirewallWritePlaceholders.RuleId},\"enabled\":true}}";

            string result = FirewallDisabledRules.SetTopLevelProperty(body, kEnabled, "false", FirewallWriteOperation.RuleCreate);

            Assert.That(result, Is.EqualTo($"{{\"id\":{FirewallWritePlaceholders.RuleId},\"enabled\":false}}"));
        }

        [TestCase("{\"a\":1,\"enabled\":true}", "{\"a\":1}")]
        [TestCase("{\"enabled\":true,\"a\":1}", "{\"a\":1}")]
        [TestCase("{\"enabled\":true}", "{}")]
        [TestCase("{ \"enabled\" : true }", "{ }")]
        [TestCase("{\"a\":1, \"enabled\":true , \"b\":\"x\"}", "{\"a\":1,\"b\":\"x\"}")]
        [TestCase("{\"a\":1,\"enabled\":true,\"enabled\":false}", "{\"a\":1}")]
        [TestCase("{\"track\":{\"enabled\":true}}", "{\"track\":{\"enabled\":true}}")]
        [TestCase("{\"id\":@@RULE_ID@@,\"enabled\":true}", "{\"id\":@@RULE_ID@@}")]
        public void RemoveTopLevelProperty_RemovesOnlyTheTopLevelField(string body, string expected)
        {
            string result = FirewallDisabledRules.RemoveTopLevelProperty(body, kEnabled, FirewallWriteOperation.RuleModify);

            Assert.That(result, Is.EqualTo(expected));
        }

        [TestCase(null)]
        [TestCase("[{\"enabled\":true}]")]
        public void RemoveTopLevelProperty_FailsForBodiesThatAreNoJsonObject(string? body)
        {
            Assert.Throws<ConfigException>(() => FirewallDisabledRules.RemoveTopLevelProperty(body, kEnabled, FirewallWriteOperation.RuleModify));
        }

        [TestCase(null)]
        [TestCase(" ")]
        [TestCase("[{\"enabled\":true}]")]
        [TestCase("{\"enabled\":")]
        public void SetTopLevelProperty_FailsForBodiesThatAreNoJsonObject(string? body)
        {
            Assert.Throws<ConfigException>(() => FirewallDisabledRules.SetTopLevelProperty(body, kEnabled, "false", FirewallWriteOperation.RuleCreate));
        }
    }
}
