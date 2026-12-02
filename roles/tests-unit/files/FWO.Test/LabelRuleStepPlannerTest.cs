using System.Text.Json.Nodes;
using FWO.Basics;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Labelling;
using FWO.Data.Workflow;
using FWO.ExternalSystems.FirewallWrite;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Guards the planning of Guardicore rules: one rule per protocol of a connection with only the ports of that protocol,
    /// sides of labels and CIDR subnets, ruleset and comment from the modelled connection, and the step that deletes the
    /// other rules of the connection.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class LabelRuleStepPlannerTest
    {
        private const string kMarker = "FWOC12";
        private const string kAppId = "APP-1234";
        private const int kTcp = 6;
        private const int kUdp = 17;
        private const int kIcmp = 1;
        private const int kEsp = 50;

        private static readonly List<string> kProtocolOrder = ["ICMP", "TCP", "UDP"];
        private static readonly List<string> kRangeBlocks = ["10.0.0.0/28", "10.0.0.16/31"];
        private static readonly List<string> kHostBlock = ["10.0.0.5/32"];
        private static readonly List<string> kIpv6Blocks = ["2001:db8::/127", "2001:db8::2/128"];

        /// <summary>A rule task context in the app-bound side mode; the standard mode tests set it explicitly.</summary>
        private static FirewallWriteContext Context(string? marker = kMarker, string? appId = kAppId) =>
            FirewallWriteTestSupport.Context(FirewallVendors.kGuardicoreManagement) with
            {
                ConnectionMarker = marker,
                ExtAppId = appId,
                LabelModellingMode = LabelModellingMode.AppBoundSide
            };

        private static FirewallWriteContext StandardContext() => Context() with { LabelModellingMode = LabelModellingMode.Standard, AppLabelKey = "App" };

        private static WfImplElement Label(string name, ElemFieldType field) => new() { GroupName = name, Field = field.ToString(), ImplAction = nameof(RequestAction.create) };

        private static WfImplElement Service(int protoId, int? port, int? portEnd = null) => FirewallWriteTestSupport.Service($"svc{protoId}-{port}", protoId, port ?? 0, portEnd);

        private static WfImplTask AccessTask(params WfImplElement[] services)
        {
            List<WfImplElement> elements =
            [
                Label("AppRole: AR504711-001", ElemFieldType.source),
                FirewallWriteTestSupport.Network("range", "10.0.0.0", "10.0.0.17", ElemFieldType.destination),
                .. services
            ];
            return FirewallWriteTestSupport.Task(WfTaskType.access, [.. elements]);
        }

        private static List<FirewallWriteStep> Plan(WfImplTask task, FirewallWriteContext? context = null) =>
            LabelRuleStepPlanner.Plan(task, context ?? Context(), FirewallVendorProfile.For(FirewallVendor.Guardicore));

        private static JsonNode Json(FirewallWriteStep step, string placeholder) => JsonNode.Parse(step.Values[placeholder].Value)!;

        private static string Text(FirewallWriteStep step, string placeholder) => step.Values[placeholder].Value;

        [Test]
        public void Access_OneRulePerProtocolWithItsPortsOnly()
        {
            List<FirewallWriteStep> steps = Plan(AccessTask(Service(kTcp, 443), Service(kTcp, 8000, 8080), Service(kUdp, 53), Service(kIcmp, null)));

            List<FirewallWriteStep> rules = [.. steps.Where(step => step.Operation == FirewallWriteOperation.RuleCreate)];
            FirewallWriteStep tcp = rules.Single(step => Text(step, FirewallWritePlaceholders.RuleProtocol) == "TCP");
            FirewallWriteStep udp = rules.Single(step => Text(step, FirewallWritePlaceholders.RuleProtocol) == "UDP");
            FirewallWriteStep icmp = rules.Single(step => Text(step, FirewallWritePlaceholders.RuleProtocol) == "ICMP");
            Assert.Multiple(() =>
            {
                Assert.That(rules.Select(step => Text(step, FirewallWritePlaceholders.RuleProtocol)), Is.EqualTo(kProtocolOrder));
                Assert.That(Json(tcp, FirewallWritePlaceholders.RulePorts).ToJsonString(), Is.EqualTo("[443]"));
                Assert.That(Json(tcp, FirewallWritePlaceholders.RulePortRanges).ToJsonString(), Is.EqualTo("""[{"start":8000,"end":8080}]"""));
                Assert.That(Json(udp, FirewallWritePlaceholders.RulePorts).ToJsonString(), Is.EqualTo("[53]"));
                Assert.That(Json(udp, FirewallWritePlaceholders.RulePortRanges).ToJsonString(), Is.EqualTo("[]"));
                Assert.That(Json(icmp, FirewallWritePlaceholders.RulePorts).ToJsonString(), Is.EqualTo("[]"));
                Assert.That(rules.TrueForAll(step => Text(step, FirewallWritePlaceholders.RuleName) == kAppId), Is.True, "the ruleset is the app");
                Assert.That(rules.TrueForAll(step => Text(step, FirewallWritePlaceholders.RuleComment) == kMarker), Is.True);
                Assert.That(rules.TrueForAll(step => Text(step, FirewallWritePlaceholders.RuleAction) == "ALLOW"), Is.True);
                Assert.That(steps[^1].Operation, Is.EqualTo(FirewallWriteOperation.RuleDelete));
                Assert.That(Text(steps[^1], FirewallWritePlaceholders.RuleProtocol), Is.EqualTo("ICMP,TCP,UDP"));
                Assert.That(Text(steps[^1], FirewallWritePlaceholders.RuleComment), Is.EqualTo(kMarker));
            });
        }

        [Test]
        public void Access_SidesHoldLabelsAndCidrSubnets()
        {
            FirewallWriteStep rule = Plan(AccessTask(Service(kTcp, 443)))[0];

            JsonNode sources = Json(rule, FirewallWritePlaceholders.RuleSources);
            JsonNode destinations = Json(rule, FirewallWritePlaceholders.RuleDestinations);
            Assert.Multiple(() =>
            {
                Assert.That(sources.ToJsonString(), Is.EqualTo("""{"labels":{"or_labels":[{"and_labels":["AppRole: AR504711-001"]}]}}"""));
                Assert.That(destinations["subnets"]!.AsArray().Select(subnet => subnet!.GetValue<string>()), Is.EqualTo(kRangeBlocks));
                Assert.That(destinations["labels"], Is.Null);
            });
        }

        private static WfImplElement GroupLabel(string groupName, string labelName, ElemFieldType field) =>
            new() { GroupName = groupName, Name = labelName, Field = field.ToString(), ImplAction = nameof(RequestAction.create) };

        /// <summary>The elements of an AND-group name one label each; the group name is never split.</summary>
        [Test]
        public void LabelAndGroups_BecomeOneAndGroupEach()
        {
            WfImplTask task = AccessTask(Service(kTcp, 443));
            task.ImplElements.Add(GroupLabel("OS: Linux & Stage: Prod", "OS: Linux", ElemFieldType.source));
            task.ImplElements.Add(GroupLabel("OS: Linux & Stage: Prod", "Stage: Prod", ElemFieldType.source));
            task.ImplElements.Add(GroupLabel("Team: R & D", "Team: R & D", ElemFieldType.source));

            JsonNode sources = Json(Plan(task)[0], FirewallWritePlaceholders.RuleSources);

            Assert.That(sources.ToJsonString(), Is.EqualTo(
                """{"labels":{"or_labels":[{"and_labels":["AppRole: AR504711-001"]},{"and_labels":["OS: Linux","Stage: Prod"]},{"and_labels":["Team: R \u0026 D"]}]}}"""));
        }

        [Test]
        public void ServiceWithoutPort_AllowsAllPortsOfItsProtocol()
        {
            FirewallWriteStep rule = Plan(AccessTask(Service(kTcp, 443), Service(kTcp, null)))[0];

            Assert.That(Json(rule, FirewallWritePlaceholders.RulePorts).ToJsonString(), Is.EqualTo("[]"));
        }

        [Test]
        public void DeletedElements_AreNotWritten()
        {
            WfImplElement removed = Service(kUdp, 53);
            removed.ImplAction = nameof(RequestAction.delete);

            List<FirewallWriteStep> steps = Plan(AccessTask(Service(kTcp, 443), removed));

            Assert.That(steps.Count(step => step.Operation == FirewallWriteOperation.RuleCreate), Is.EqualTo(1));
        }

        [Test]
        public void RuleDelete_OnlyDeletesAllRulesOfTheConnection()
        {
            List<FirewallWriteStep> steps = Plan(FirewallWriteTestSupport.Task(WfTaskType.rule_delete, FirewallWriteTestSupport.Rule("rule-1")));

            Assert.Multiple(() =>
            {
                Assert.That(steps.Single().Operation, Is.EqualTo(FirewallWriteOperation.RuleDelete));
                Assert.That(Text(steps.Single(), FirewallWritePlaceholders.RuleProtocol), Is.Empty);
                Assert.That(steps.Single().TargetName, Does.Contain("all rules"));
            });
        }

        [Test]
        public void InvalidTasks_AreRefused()
        {
            WfImplTask noSource = FirewallWriteTestSupport.Task(WfTaskType.access, Label("AppRole: AR1", ElemFieldType.destination), Service(kTcp, 443));
            WfImplTask groupWithoutLabel = AccessTask(Service(kTcp, 443));
            groupWithoutLabel.ImplElements[0].GroupName = "AR504711-001";
            Assert.Multiple(() =>
            {
                Assert.That(Kind(() => Plan(AccessTask(Service(kTcp, 443)), Context(marker: null))), Is.EqualTo(FirewallWriteErrorKind.InvalidTaskData));
                Assert.That(Kind(() => Plan(AccessTask(Service(kTcp, 443)), Context(appId: null))), Is.EqualTo(FirewallWriteErrorKind.InvalidTaskData));
                Assert.That(Kind(() => Plan(AccessTask(Service(kEsp, null)))), Is.EqualTo(FirewallWriteErrorKind.Unsupported));
                Assert.That(Kind(() => Plan(AccessTask())), Is.EqualTo(FirewallWriteErrorKind.InvalidTaskData), "no service");
                Assert.That(Kind(() => Plan(noSource)), Is.EqualTo(FirewallWriteErrorKind.InvalidTaskData), "a side is not widened to any");
                Assert.That(Kind(() => Plan(groupWithoutLabel)), Is.EqualTo(FirewallWriteErrorKind.InvalidTaskData));
            });
        }

        private const ProvisioningPositioningAlgorithm kAppRulesets = ProvisioningPositioningAlgorithm.GuardicoreEndOfAppRulesetDistinguishCommonServices;
        private const string kNameAndId = "{name} ({id})";

        [TestCase(ProvisioningPositioningAlgorithm.Undefined, false, RulesetNameFormats.kDefault, kNameAndId, kAppId)]
        [TestCase(ProvisioningPositioningAlgorithm.DefaultEndOfRulebase, true, kNameAndId, "CS {id}", "Exchange (APP-1234)")]
        [TestCase(kAppRulesets, false, kNameAndId, "CS {id}", "Exchange (APP-1234)")]
        [TestCase(kAppRulesets, false, RulesetNameFormats.kDefault, "CS {id}", kAppId)]
        [TestCase(kAppRulesets, true, kNameAndId, RulesetNameFormats.kDefaultCommonService, "ComSvc APP-1234")]
        [TestCase(kAppRulesets, true, kNameAndId, " CS {name} ({id}) ", "CS Exchange (APP-1234)")]
        public void RuleSteps_NameTheRulesetByThePositioningAlgorithm(ProvisioningPositioningAlgorithm algorithm, bool isCommonService,
            string rulesetFormat, string commonServiceFormat, string expectedRuleset)
        {
            FirewallWriteContext context = Context() with
            {
                Settings = new GatewayDeviceSpecificSettings
                {
                    PositioningAlgorithm = algorithm,
                    RulesetNameFormat = rulesetFormat,
                    CommonServiceRulesetNameFormat = commonServiceFormat
                },
                AppName = "Exchange",
                IsCommonService = isCommonService
            };

            List<FirewallWriteStep> ruleSteps = [.. Plan(AccessTask(Service(kTcp, 443), Service(kUdp, 53)), context)
                .Where(step => step.Operation == FirewallWriteOperation.RuleCreate)];

            Assert.Multiple(() =>
            {
                Assert.That(ruleSteps, Has.Count.EqualTo(2), "one rule per protocol");
                Assert.That(ruleSteps.Select(step => Text(step, FirewallWritePlaceholders.RuleName)), Is.All.EqualTo(expectedRuleset),
                    "all rules of the connection go to the same ruleset");
                Assert.That(ruleSteps.Select(step => Text(step, FirewallWritePlaceholders.RuleComment)), Is.All.EqualTo(kMarker),
                    "the ruleset does not change the comment the rules are found by");
            });
        }

        [Test]
        public void RuleSteps_WithoutAppId_AreRefusedForAppRulesets()
        {
            FirewallWriteContext context = Context(appId: " ") with
            {
                Settings = new GatewayDeviceSpecificSettings { PositioningAlgorithm = kAppRulesets },
                AppName = "Exchange"
            };

            Assert.That(Kind(() => Plan(AccessTask(Service(kTcp, 443)), context)), Is.EqualTo(FirewallWriteErrorKind.InvalidTaskData));
        }

        private static WfImplTask LabelOnlyTask(params WfImplElement[] sides) =>
            FirewallWriteTestSupport.Task(WfTaskType.access, [.. sides, Service(kTcp, 445)]);

        /// <summary>Labels on both sides that match the hosts of all apps, e.g. "OS: Windows" to "OS: Windows", are not written.</summary>
        [Test]
        public void LabelSidesWithoutApp_FailUnlessOneSideIsRestrictedToAnApp()
        {
            FirewallWriteContext context = Context() with { AppLabelKey = "App" };
            WfImplTask allWindows = LabelOnlyTask(Label("OS: Windows", ElemFieldType.source), Label("OS: Windows", ElemFieldType.destination));
            WfImplTask ownWebServers = LabelOnlyTask(GroupLabel("App: APP-1234 & Role: Web", "App: APP-1234", ElemFieldType.source),
                GroupLabel("App: APP-1234 & Role: Web", "Role: Web", ElemFieldType.source), Label("OS: Windows", ElemFieldType.destination));
            WfImplTask oneGroupWithoutApp = LabelOnlyTask(Label("App: APP-1234", ElemFieldType.source), Label("OS: Linux", ElemFieldType.source),
                Label("OS: Windows", ElemFieldType.destination));
            WfImplTask appZoneDestination = LabelOnlyTask(Label("OS: Windows", ElemFieldType.source), Label("AppZone: AZ4711", ElemFieldType.destination));
            WfImplTask areaLabels = LabelOnlyTask(Label("NetworkArea: NA10", ElemFieldType.source), Label("NetworkArea: NA20", ElemFieldType.destination));
            WfImplTask lowerCaseAppKey = LabelOnlyTask(Label("app: APP-1234", ElemFieldType.source), Label("OS: Windows", ElemFieldType.destination));

            Assert.Multiple(() =>
            {
                Assert.That(Kind(() => Plan(allWindows, context)), Is.EqualTo(FirewallWriteErrorKind.InvalidTaskData));
                Assert.That(Kind(() => Plan(ownWebServers, context)), Is.Null);
                Assert.That(Kind(() => Plan(oneGroupWithoutApp, context)), Is.EqualTo(FirewallWriteErrorKind.InvalidTaskData), "every group of the side");
                Assert.That(Kind(() => Plan(appZoneDestination, context)), Is.Null);
                Assert.That(Kind(() => Plan(areaLabels, context)), Is.EqualTo(FirewallWriteErrorKind.InvalidTaskData));
                Assert.That(Kind(() => Plan(lowerCaseAppKey, context)), Is.EqualTo(FirewallWriteErrorKind.InvalidTaskData), "keys compare exactly");
                Assert.That(Kind(() => Plan(ownWebServers, Context())), Is.EqualTo(FirewallWriteErrorKind.InvalidTaskData), "no App label key configured");
                Assert.That(Kind(() => Plan(allWindows, context with { IsCommonService = true })), Is.Null, "common services are exempt");
            });
        }

        [Test]
        public void LabelSidesWithoutApp_MessageNamesTheRestrictingLabels()
        {
            WfImplTask allWindows = LabelOnlyTask(Label("OS: Windows", ElemFieldType.source), Label("OS: Windows", ElemFieldType.destination));

            FirewallWriteException exception = Assert.Throws<FirewallWriteException>(() => Plan(allWindows, Context() with { AppLabelKey = " App " }))!;

            Assert.That(exception.Message, Does.Contain("restricted to an app").And.Contain("the App label").And.Contain("AppRole").And.Contain("AppZone"));
        }

        /// <summary>
        /// In the standard mode each label group of both sides needs the App label of the app of the connection; groups of
        /// app roles, app zones and network areas and sides of addresses are no assigned labels and need none.
        /// </summary>
        [Test]
        public void StandardMode_EachLabelGroupNeedsTheAppLabelOfTheApp()
        {
            WfImplTask ownApp = LabelOnlyTask(GroupLabel("App: APP-1234 & Role: Web", "App: APP-1234", ElemFieldType.source),
                GroupLabel("App: APP-1234 & Role: Web", "Role: Web", ElemFieldType.source), Label("App: APP-1234", ElemFieldType.destination));
            WfImplTask otherApp = LabelOnlyTask(GroupLabel("App: APP-9999 & Role: Web", "App: APP-9999", ElemFieldType.source),
                GroupLabel("App: APP-9999 & Role: Web", "Role: Web", ElemFieldType.source), Label("App: APP-1234", ElemFieldType.destination));
            WfImplTask freeDestination = LabelOnlyTask(Label("App: APP-1234", ElemFieldType.source), Label("OS: Windows", ElemFieldType.destination));
            WfImplTask objectLabels = LabelOnlyTask(Label("AppRole: AR1234-001", ElemFieldType.source), Label("NetworkArea: NA10", ElemFieldType.destination));
            WfImplTask addresses = LabelOnlyTask(Label("App: APP-1234", ElemFieldType.source),
                FirewallWriteTestSupport.Network("host", "10.0.0.5", "10.0.0.5", ElemFieldType.destination));

            Assert.Multiple(() =>
            {
                Assert.That(Kind(() => Plan(ownApp, StandardContext())), Is.Null);
                Assert.That(Kind(() => Plan(otherApp, StandardContext())), Is.EqualTo(FirewallWriteErrorKind.InvalidTaskData));
                Assert.That(Kind(() => Plan(freeDestination, StandardContext())), Is.EqualTo(FirewallWriteErrorKind.InvalidTaskData), "both sides");
                Assert.That(Kind(() => Plan(freeDestination, Context() with { AppLabelKey = "App" })), Is.Null, "free in the app-bound side mode");
                Assert.That(Kind(() => Plan(objectLabels, StandardContext())), Is.Null);
                Assert.That(Kind(() => Plan(addresses, StandardContext())), Is.Null);
                Assert.That(Kind(() => Plan(ownApp, StandardContext() with { AppLabelKey = null })), Is.EqualTo(FirewallWriteErrorKind.InvalidTaskData),
                    "without App label key no group can hold it");
            });
        }

        [Test]
        public void StandardMode_InterfaceSidesAndCommonServicesAreExempt()
        {
            WfImplTask interfaceSource = LabelOnlyTask(Label("App: APP-9999", ElemFieldType.source), Label("App: APP-1234", ElemFieldType.destination));

            FirewallWriteException exception = Assert.Throws<FirewallWriteException>(() => Plan(interfaceSource, StandardContext()))!;

            Assert.Multiple(() =>
            {
                Assert.That(exception.Message, Does.Contain("App label of the app APP-1234"));
                Assert.That(Kind(() => Plan(interfaceSource, StandardContext() with { SourceFromInterface = true })), Is.Null);
                Assert.That(Kind(() => Plan(interfaceSource, StandardContext() with { DestinationFromInterface = true })), Is.EqualTo(FirewallWriteErrorKind.InvalidTaskData));
                Assert.That(Kind(() => Plan(interfaceSource, StandardContext() with { IsCommonService = true })), Is.Null);
            });
        }

        [Test]
        public void StandardMode_RecognizesTheAppLabelInTheConfiguredValueFormat()
        {
            WfImplTask formatted = LabelOnlyTask(Label("App: Renamed (APP-1234)", ElemFieldType.source), Label("App: Billing (APP-1234)", ElemFieldType.destination));
            WfImplTask otherFormat = LabelOnlyTask(Label("App: Renamed (APP-1234)", ElemFieldType.source), Label("App: APP-1234 Billing", ElemFieldType.destination));
            FirewallWriteContext context = StandardContext() with { AppLabelValueFormat = "{name} ({id})" };

            Assert.Multiple(() =>
            {
                Assert.That(Kind(() => Plan(formatted, context)), Is.Null, "the id in the format, whatever the name");
                Assert.That(Kind(() => Plan(otherFormat, context)), Is.EqualTo(FirewallWriteErrorKind.InvalidTaskData));
            });
        }

        /// <summary>A side of addresses only is not checked against the app and counts as restricted.</summary>
        [Test]
        public void AddressSide_CountsAsRestricted()
        {
            WfImplTask task = LabelOnlyTask(Label("OS: Windows", ElemFieldType.source),
                FirewallWriteTestSupport.Network("host", "10.0.0.5", "10.0.0.5", ElemFieldType.destination));

            Assert.That(Kind(() => Plan(task, Context() with { AppLabelKey = "App" })), Is.Null);
        }

        [Test]
        public void CidrBlocks_CoverIntervalsExactly()
        {
            Assert.Multiple(() =>
            {
                Assert.That(LabelRuleStepPlanner.CidrBlocks(Interval("10.0.0.0", "10.0.0.17")), Is.EqualTo(kRangeBlocks));
                Assert.That(LabelRuleStepPlanner.CidrBlocks(Interval("10.0.0.5", "10.0.0.5")), Is.EqualTo(kHostBlock));
                Assert.That(LabelRuleStepPlanner.CidrBlocks(Interval("2001:db8::", "2001:db8::2")), Is.EqualTo(kIpv6Blocks));
                Assert.That(LabelRuleStepPlanner.CidrBlocks(Interval("0.0.0.0", "255.255.255.255")).Single(), Is.EqualTo("0.0.0.0/0"));
            });
        }

        private static IpInterval Interval(string start, string end)
        {
            Assert.That(IpAddressSet.TryParseInterval(start, end, out IpInterval interval), Is.True);
            return interval;
        }

        private static FirewallWriteErrorKind? Kind(Action plan)
        {
            try
            {
                plan();
                return null;
            }
            catch (FirewallWriteException exception)
            {
                return exception.Error.Kind;
            }
        }
    }
}
