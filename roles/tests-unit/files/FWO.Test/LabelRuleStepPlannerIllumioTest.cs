using System.Text.Json.Nodes;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Labelling;
using FWO.Data.Workflow;
using FWO.ExternalSystems.FirewallWrite;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Guards the planning of Illumio rules: one rule per combination of source and destination actor set with all
    /// protocols as ingress services, IP lists (app roles by name, addresses in IP lists of the rule) and label groups as
    /// sides, the rule set of the app with the App label as scope, and the steps that delete the other rules of the
    /// connection and address IP lists not needed any more.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class LabelRuleStepPlannerIllumioTest
    {
        private const string kMarker = "FWOC12";
        private const string kAppId = "APP-1234";
        private const string kAppRole = "AppRole: AR504711-001";
        private const int kTcp = 6;
        private const int kUdp = 17;
        private const int kIcmp = 1;
        private const int kEsp = 50;

        private static readonly List<FirewallWriteOperation> kAccessOperations =
        [
            FirewallWriteOperation.LabelWrite, FirewallWriteOperation.RuleCreate, FirewallWriteOperation.RuleDelete, FirewallWriteOperation.LabelDelete
        ];
        private static readonly List<FirewallWriteOperation> kDeleteOperations =
        [
            FirewallWriteOperation.RuleDelete, FirewallWriteOperation.LabelDelete, FirewallWriteOperation.LabelDelete
        ];

        private static FirewallWriteContext Context() =>
            FirewallWriteTestSupport.Context(FirewallVendors.kIllumioManagement) with
            {
                ConnectionMarker = kMarker,
                ExtAppId = kAppId,
                AppName = "Billing",
                LabelModellingMode = LabelModellingMode.AppBoundSide
            };

        private static WfImplElement Group(string name, ElemFieldType field, string? labelName = null) =>
            new() { GroupName = name, Name = labelName, Field = field.ToString(), ImplAction = nameof(RequestAction.create) };

        private static WfImplElement Service(int protoId, int? port, int? portEnd = null) =>
            FirewallWriteTestSupport.Service($"svc{protoId}-{port}", protoId, port ?? 0, portEnd);

        /// <summary>An access task from the app role to an address range, with the given services.</summary>
        private static WfImplTask AccessTask(params WfImplElement[] services) =>
            FirewallWriteTestSupport.Task(WfTaskType.access, [Group(kAppRole, ElemFieldType.source),
                FirewallWriteTestSupport.Network("range", "10.0.0.0", "10.0.0.17", ElemFieldType.destination), .. services]);

        private static List<FirewallWriteStep> Plan(WfImplTask task, FirewallWriteContext? context = null) =>
            LabelRuleStepPlanner.Plan(task, context ?? Context(), FirewallVendorProfile.For(FirewallVendor.Illumio));

        private static string Value(FirewallWriteStep step, string placeholder) => step.Values[placeholder].Value;

        [Test]
        public void Access_WritesTheAddressListThenOneRuleOfAllProtocols()
        {
            List<FirewallWriteStep> steps = Plan(AccessTask(Service(kTcp, 443), Service(kUdp, 53), Service(kIcmp, null)));

            FirewallWriteStep addressList = steps[0];
            FirewallWriteStep rule = steps[1];
            Assert.Multiple(() =>
            {
                Assert.That(steps.Select(step => step.Operation), Is.EqualTo(kAccessOperations));
                Assert.That(addressList.TargetName, Is.EqualTo("FWOC12 providers"));
                Assert.That(addressList.ReplacesMembers, Is.True);
                Assert.That(addressList.MembersToAdd, Is.EqualTo(new List<string> { "10.0.0.0-10.0.0.17" }));
                Assert.That(Value(addressList, FirewallWritePlaceholders.LabelCriteria), Is.EqualTo("""[{"from_ip":"10.0.0.0","to_ip":"10.0.0.17"}]"""));
                Assert.That(rule.TargetName, Is.EqualTo(kMarker));
                Assert.That(Value(rule, FirewallWritePlaceholders.RuleName), Is.EqualTo(kAppId));
                Assert.That(Value(rule, FirewallWritePlaceholders.RuleComment), Is.EqualTo(kMarker));
                Assert.That(Value(rule, FirewallWritePlaceholders.RuleAction), Is.EqualTo("allow"));
                Assert.That(Value(rule, FirewallWritePlaceholders.RuleSources), Is.EqualTo($$$"""[{"ip_list":{"name":"{{{kAppRole}}}"}}]"""));
                Assert.That(Value(rule, FirewallWritePlaceholders.RuleDestinations), Is.EqualTo("""[{"ip_list":{"name":"FWOC12 providers"}}]"""));
                Assert.That(Value(rule, FirewallWritePlaceholders.RuleServices), Is.EqualTo("""[{"proto":1},{"proto":6,"port":443},{"proto":17,"port":53}]"""));
                Assert.That(rule.RulesetScope?.Name, Is.EqualTo("app: APP-1234"));
                Assert.That(steps[2].TargetName, Is.EqualTo("FWOC12 other rules"));
                Assert.That(Value(steps[2], FirewallWritePlaceholders.RuleComment), Is.EqualTo(kMarker));
                Assert.That(steps[3].TargetName, Is.EqualTo("FWOC12 consumers"));
                Assert.That(Value(steps[3], FirewallWritePlaceholders.GroupName), Is.EqualTo("FWOC12 consumers"));
            });
        }

        /// <summary>A side of app roles and addresses names both; the rule set is named by the configured format and scoped by the configured App label.</summary>
        [Test]
        public void MixedSide_NamesTheIpListsAndTheAddressList()
        {
            WfImplTask task = FirewallWriteTestSupport.Task(WfTaskType.rule_modify, Group(kAppRole, ElemFieldType.source),
                Group("AppZone: AZ1", ElemFieldType.source), FirewallWriteTestSupport.Network("host", "10.1.0.1"),
                Group("NetworkArea: NA1", ElemFieldType.destination), Service(kTcp, 22));
            GatewayDeviceSpecificSettings settings = new() { RulesetNameFormat = "{name} ({id})" };
            FirewallWriteContext context = Context() with { Settings = settings, AppLabelKey = "App", AppLabelValueFormat = "{name} ({id})" };
            List<FirewallWriteStep> steps = Plan(task, context);

            FirewallWriteStep rule = steps.Single(step => step.Operation == FirewallWriteOperation.RuleCreate);
            Assert.Multiple(() =>
            {
                Assert.That(Value(rule, FirewallWritePlaceholders.RuleSources),
                    Is.EqualTo($$$"""[{"ip_list":{"name":"{{{kAppRole}}}"}},{"ip_list":{"name":"AppZone: AZ1"}},{"ip_list":{"name":"FWOC12 consumers"}}]"""));
                Assert.That(Value(rule, FirewallWritePlaceholders.RuleDestinations), Is.EqualTo("""[{"ip_list":{"name":"NetworkArea: NA1"}}]"""));
                Assert.That(Value(rule, FirewallWritePlaceholders.RuleName), Is.EqualTo("Billing (APP-1234)"));
                Assert.That(rule.RulesetScope?.Name, Is.EqualTo("App: Billing (APP-1234)"));
                Assert.That(steps[0].TargetName, Is.EqualTo("FWOC12 consumers"));
                Assert.That(steps[^1].Operation, Is.EqualTo(FirewallWriteOperation.LabelDelete));
                Assert.That(steps[^1].TargetName, Is.EqualTo("FWOC12 providers"));
            });
        }

        [Test]
        public void RuleDelete_DeletesAllRulesAndBothAddressLists()
        {
            List<FirewallWriteStep> steps = Plan(FirewallWriteTestSupport.Task(WfTaskType.rule_delete));

            Assert.Multiple(() =>
            {
                Assert.That(steps.Select(step => step.Operation), Is.EqualTo(kDeleteOperations));
                Assert.That(steps[0].TargetName, Is.EqualTo("FWOC12 all rules"));
                Assert.That(steps.Skip(1).Select(step => step.TargetName), Is.EqualTo(new List<string> { "FWOC12 consumers", "FWOC12 providers" }));
            });
        }

        /// <summary>
        /// A service without port allows all ports of its protocol, which makes the other entries of the protocol needless; a
        /// range keeps its end, other protocols (e.g. ESP) are written without ports, and duplicates once.
        /// </summary>
        [Test]
        public void IngressServices_AreMinimal()
        {
            List<FirewallWriteStep> steps = Plan(AccessTask(Service(kUdp, 53), Service(kUdp, null), Service(kTcp, 8000, 8010),
                Service(kTcp, 8000, 8010), Service(kTcp, 22, 22), Service(kEsp, null)));

            FirewallWriteStep rule = steps.Single(step => step.Operation == FirewallWriteOperation.RuleCreate);
            Assert.That(Value(rule, FirewallWritePlaceholders.RuleServices),
                Is.EqualTo("""[{"proto":6,"port":22},{"proto":6,"port":8000,"to_port":8010},{"proto":17},{"proto":50}]"""));
        }

        /// <summary>The PCE accepts ports only for TCP and UDP: an ICMP or ESP service that carries a port is written without it.</summary>
        [Test]
        public void PortsOfProtocolsOtherThanTcpAndUdp_AreLeftOut()
        {
            List<FirewallWriteStep> steps = Plan(AccessTask(Service(kIcmp, 8), Service(kEsp, 500, 510), Service(kTcp, 443)));

            FirewallWriteStep rule = steps.Single(step => step.Operation == FirewallWriteOperation.RuleCreate);
            Assert.That(Value(rule, FirewallWritePlaceholders.RuleServices), Is.EqualTo("""[{"proto":1},{"proto":6,"port":443},{"proto":50}]"""));
        }

        [Test]
        public void ServiceWithoutProtocol_IsRefused()
        {
            WfImplElement service = Service(kTcp, 80);
            service.ProtoId = null;
            FirewallWriteException? exception = Assert.Throws<FirewallWriteException>(() => Plan(AccessTask(service)));
            Assert.That(exception!.Message, Does.Contain("has no protocol"));
        }

        [Test]
        public void TaskWithoutService_IsRefused()
        {
            FirewallWriteException? exception = Assert.Throws<FirewallWriteException>(() => Plan(AccessTask()));
            Assert.That(exception!.Message, Does.Contain("has no service"));
        }

        /// <summary>The label elements of AND-groups: each element names one label of the group.</summary>
        private static IEnumerable<WfImplElement> LabelGroup(string groupName, ElemFieldType field, params string[] labels) =>
            labels.Select(label => Group(groupName, field, label));

        private static List<FirewallWriteStep> Rules(List<FirewallWriteStep> steps) => [.. steps.Where(step => step.Operation == FirewallWriteOperation.RuleCreate)];

        /// <summary>
        /// Each label group is an actor set of its own: the connection gets one rule per source group. The App label of the
        /// scope is no actor; a group with it lies in the scope (intra-scope rule), a group without it does not (unscoped
        /// consumers).
        /// </summary>
        [Test]
        public void LabelGroups_GiveOneRulePerCombinationOfActorSets()
        {
            WfImplTask task = FirewallWriteTestSupport.Task(WfTaskType.access, [.. LabelGroup("OS: Linux & App: APP-1234", ElemFieldType.source, "OS: Linux", "App: APP-1234"),
                .. LabelGroup("Stage: Test", ElemFieldType.source, "Stage: Test"), Group(kAppRole, ElemFieldType.destination), Service(kTcp, 22)]);
            List<FirewallWriteStep> rules = Rules(Plan(task, Context() with { AppLabelKey = "App" }));

            Assert.Multiple(() =>
            {
                Assert.That(rules.Select(rule => rule.TargetName), Is.EqualTo(new List<string> { $"{kMarker} (1/2)", $"{kMarker} (2/2)" }));
                Assert.That(Value(rules[0], FirewallWritePlaceholders.RuleSources), Is.EqualTo("""[{"label":{"key":"OS","value":"Linux"}}]"""));
                Assert.That(Value(rules[0], FirewallWritePlaceholders.RuleUnscopedConsumers), Is.EqualTo("false"));
                Assert.That(Value(rules[1], FirewallWritePlaceholders.RuleSources), Is.EqualTo("""[{"label":{"key":"Stage","value":"Test"}}]"""));
                Assert.That(Value(rules[1], FirewallWritePlaceholders.RuleUnscopedConsumers), Is.EqualTo("true"));
                Assert.That(rules.Select(rule => Value(rule, FirewallWritePlaceholders.RuleDestinations)).Distinct(),
                    Is.EqualTo(new List<string> { $$$"""[{"ip_list":{"name":"{{{kAppRole}}}"}}]""" }));
                Assert.That(rules.TrueForAll(rule => rule.RulesetScope == new DynamicIpLabel("App", kAppId)), Is.True);
                Assert.That(rules.TrueForAll(rule => rule.ConnectionRuleCount == 2), Is.True);
                Assert.That(rules[0].RequiredPlaceholders, Is.Empty);
                Assert.That(rules[1].RequiredPlaceholders.Keys, Is.EqualTo(new List<string> { FirewallWritePlaceholders.RuleUnscopedConsumers }));
            });
        }

        /// <summary>A rule template without the placeholder of unscoped consumers fails an extra-scope rule instead of narrowing it to the scope.</summary>
        [Test]
        public void ExtraScopeRule_NeedsTheTemplateToSetUnscopedConsumers()
        {
            WfImplTask task = FirewallWriteTestSupport.Task(WfTaskType.access, [.. LabelGroup("Stage: Test", ElemFieldType.source, "Stage: Test"),
                Group(kAppRole, ElemFieldType.destination), Service(kTcp, 22)]);
            FirewallWriteStep rule = Rules(Plan(task, Context() with { AppLabelKey = "App" })).Single();
            FirewallWriteDefault create = IllumioWriteDefaults.Operations[FirewallWriteOperation.RuleCreate];
            string withoutPlaceholder = create.Template!.Replace(FirewallWritePlaceholders.RuleUnscopedConsumers, "false", StringComparison.Ordinal);

            FirewallWriteException? exception = Assert.Throws<FirewallWriteException>(() => FirewallTemplateRenderer.Render(rule, create.Endpoint, withoutPlaceholder));
            Assert.Multiple(() =>
            {
                Assert.That(exception!.Error.Kind, Is.EqualTo(FirewallWriteErrorKind.Unsupported));
                Assert.That(exception.Message, Does.Contain(FirewallWritePlaceholders.RuleUnscopedConsumers));
                Assert.That(JsonNode.Parse(FirewallTemplateRenderer.Render(rule, create.Endpoint, create.Template).Body!)!["unscoped_consumers"]!.GetValue<bool>(), Is.True);
            });
        }

        /// <summary>
        /// Groups that differ in one key only are one actor set (the PCE ORs labels of a key); a group of only the App label
        /// stands for all workloads of the scope.
        /// </summary>
        [Test]
        public void GroupsDifferingInOneKey_AreMergedAndTheAppLabelAloneIsAllWorkloadsOfTheScope()
        {
            WfImplTask task = FirewallWriteTestSupport.Task(WfTaskType.access, [.. LabelGroup("App: APP-1234 & OS: Linux", ElemFieldType.source, "App: APP-1234", "OS: Linux"),
                .. LabelGroup("App: APP-1234 & OS: Windows", ElemFieldType.source, "App: APP-1234", "OS: Windows"),
                .. LabelGroup("App: APP-1234", ElemFieldType.destination, "App: APP-1234"), Service(kTcp, 22)]);
            List<FirewallWriteStep> rules = Rules(Plan(task, Context() with { AppLabelKey = "App", LabelModellingMode = LabelModellingMode.Standard }));

            Assert.Multiple(() =>
            {
                Assert.That(rules, Has.Count.EqualTo(1));
                Assert.That(rules[0].TargetName, Is.EqualTo(kMarker));
                Assert.That(rules[0].ConnectionRuleCount, Is.EqualTo(1));
                Assert.That(Value(rules[0], FirewallWritePlaceholders.RuleSources),
                    Is.EqualTo("""[{"label":{"key":"OS","value":"Linux"}},{"label":{"key":"OS","value":"Windows"}}]"""));
                Assert.That(Value(rules[0], FirewallWritePlaceholders.RuleDestinations), Is.EqualTo("""[{"actors":"ams"}]"""));
                Assert.That(Value(rules[0], FirewallWritePlaceholders.RuleUnscopedConsumers), Is.EqualTo("false"));
            });
        }

        /// <summary>Providers always lie in the scope of the rule set: a destination label group without the App label of the app is refused.</summary>
        [Test]
        public void DestinationLabelGroupOutsideTheScope_IsRefused()
        {
            WfImplTask task = FirewallWriteTestSupport.Task(WfTaskType.access, [Group(kAppRole, ElemFieldType.source),
                .. LabelGroup("Role: DB", ElemFieldType.destination, "Role: DB"), Service(kTcp, 5432)]);
            FirewallWriteException? exception = Assert.Throws<FirewallWriteException>(() => Plan(task, Context() with { AppLabelKey = "App" }));
            Assert.Multiple(() =>
            {
                Assert.That(exception!.Error.Kind, Is.EqualTo(FirewallWriteErrorKind.Unsupported));
                Assert.That(exception.Message, Does.Contain("'Role: DB' lacks the App label 'App: APP-1234'"));
            });
        }

        /// <summary>An AND-group with two labels of one key cannot be an Illumio actor list, which would OR them.</summary>
        [Test]
        public void GroupWithTwoLabelsOfOneKey_IsRefused()
        {
            WfImplTask task = FirewallWriteTestSupport.Task(WfTaskType.access, [.. LabelGroup("OS: Linux & OS: Windows", ElemFieldType.source, "OS: Linux", "OS: Windows"),
                Group(kAppRole, ElemFieldType.destination), Service(kTcp, 22)]);
            FirewallWriteException? exception = Assert.Throws<FirewallWriteException>(() => Plan(task, Context() with { AppLabelKey = "App" }));
            Assert.Multiple(() =>
            {
                Assert.That(exception!.Error.Kind, Is.EqualTo(FirewallWriteErrorKind.Unsupported));
                Assert.That(exception.Message, Does.Contain("two labels of the key 'OS'"));
            });
        }

        [Test]
        public void TaskWithoutApp_IsRefused()
        {
            FirewallWriteException? exception = Assert.Throws<FirewallWriteException>(() => Plan(AccessTask(Service(kTcp, 22)), Context() with { ExtAppId = null }));
            Assert.That(exception!.Message, Does.Contain("names no app"));
        }

        /// <summary>The shipped Illumio rule calls render to valid JSON with the planned values and keep the runtime ids for the client.</summary>
        [Test]
        public void ShippedRuleCalls_RenderThePlannedRule()
        {
            FirewallWriteStep rule = Plan(AccessTask(Service(kTcp, 443))).Single(step => step.Operation == FirewallWriteOperation.RuleCreate);
            FirewallWriteDefault create = IllumioWriteDefaults.Operations[FirewallWriteOperation.RuleCreate];
            FirewallWriteDefault delete = IllumioWriteDefaults.Operations[FirewallWriteOperation.RuleDelete];
            RenderedFirewallRequest rendered = FirewallTemplateRenderer.Render(rule, create.Endpoint, create.Template);

            JsonNode body = JsonNode.Parse(rendered.Body!)!;
            Assert.Multiple(() =>
            {
                Assert.That(rendered.Method, Is.EqualTo("POST"));
                Assert.That(rendered.Path, Is.EqualTo("/sec_policy/draft/rule_sets/@@RULESET_ID@@/sec_rules"));
                Assert.That(body["description"]!.GetValue<string>(), Is.EqualTo(kMarker));
                Assert.That(body["ingress_services"]!.ToJsonString(), Is.EqualTo("""[{"proto":6,"port":443}]"""));
                Assert.That(body["unscoped_consumers"]!.GetValue<bool>(), Is.False, "IP lists are not restricted by the scope");
                Assert.That(delete.Endpoint, Is.EqualTo("DELETE /sec_policy/draft/rule_sets/@@RULESET_ID@@/sec_rules/@@RULE_ID@@"));
                Assert.That(FirewallWritePlaceholders.RuntimePlaceholders, Does.Contain(FirewallWritePlaceholders.RulesetId));
            });
        }

        [Test]
        public void IllumioProfile_WritesOneRulePerConnectionToTheAllowRulebase()
        {
            FirewallVendorProfile profile = FirewallVendorProfile.For(FirewallVendor.Illumio);
            Assert.Multiple(() =>
            {
                Assert.That(profile.WritesLabelRules, Is.True);
                Assert.That(profile.WritesRules, Is.True);
                Assert.That(profile.WritesAllProtocolsInOneRule, Is.True);
                Assert.That(FirewallVendorProfile.For(FirewallVendor.Guardicore).WritesAllProtocolsInOneRule, Is.False);
                Assert.That(profile.AssignsAppLabels, Is.True);
                Assert.That(FirewallVendors.HostsHoldOneLabelPerKey(FirewallVendors.kIllumioManagement), Is.True);
                Assert.That(FirewallVendors.AppLabelScopesRuleSets(FirewallVendors.kIllumioManagement), Is.True);
                Assert.That(FirewallVendors.HostsHoldOneLabelPerKey(FirewallVendors.kGuardicoreManagement), Is.False, "an asset may carry several labels of a key");
                Assert.That(FirewallVendors.AppLabelScopesRuleSets(FirewallVendors.kGuardicoreManagement), Is.False);
                Assert.That(FirewallVendors.AllowRulebaseName(FirewallVendors.kIllumioManagement), Is.EqualTo("3 Allow"));
                Assert.That(FirewallVendors.AllowRulebaseName(FirewallVendors.kGuardicoreManagement), Is.EqualTo("04 Allow"));
                Assert.That(FirewallVendors.AllowRulebaseName(-1), Is.EqualTo("04 Allow"));
                Assert.That(GuardicoreRulesets.RulesetOfRulebase("3 Allow APP-1", "3 Allow"), Is.EqualTo("APP-1"));
                Assert.That(GuardicoreRulesets.RulesetOfRulebase("2 Deny APP-1", "3 Allow"), Is.Null);
                Assert.That(GuardicoreWriteDefaults.IsAllowRulebase("3 Allowed", "3 Allow"), Is.False);
                Assert.That(FirewallVendors.IsOutsideWrittenSection(FirewallVendors.kIllumioManagement, "2 Deny Billing"), Is.True);
                Assert.That(FirewallVendors.IsOutsideWrittenSection(FirewallVendors.kIllumioManagement, "3 Allow Billing"), Is.False);
                Assert.That(FirewallVendors.IsOutsideWrittenSection(FirewallVendors.kGuardicoreManagement, "01 Override Allow Billing"), Is.True);
                Assert.That(FirewallVendors.IsOutsideWrittenSection(FirewallVendors.kGuardicoreManagement, "04 Allow Billing"), Is.False);
                Assert.That(FirewallVendors.IsOutsideWrittenSection(FirewallVendors.kGuardicoreManagement, null), Is.False);
                Assert.That(FirewallVendors.IsOutsideWrittenSection(FirewallVendors.kCheckPointR8x, "Network"), Is.False);
            });
        }
    }
}
