using System.Text.Json.Nodes;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Workflow;
using FWO.ExternalSystems.FirewallWrite;
using NUnit.Framework;
using RestSharp;

namespace FWO.Test
{
    /// <summary>
    /// Guards the rule writes to the Guardicore Allow section against a simulated REST API: one rule per protocol, found
    /// again by the connection marker in the comment, label names replaced by ids, other rules of the connection deleted,
    /// and a policy revision published only after a change.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class GuardicoreWriteClientRulesTest
    {
        private const string kAuthenticatePath = "/api/v3.0/authenticate";
        private const string kLabelsPath = "/api/v4.0/labels";
        private const string kRulesPath = "/api/v4.0/visibility/policy/rules";
        private const string kRevisionsPath = "/api/v4.0/visibility/policy/revisions";
        private const string kRuleDeletePath = kRulesPath + "/delete";
        private const string kRuleUndeletePath = kRulesPath + "/undelete";
        private const string kMarker = "FWOC12";
        private const string kAppRole = "AR504711-001";

        private static readonly List<string> kLabelId = ["lab-1"];
        private static readonly List<string> kHost = ["10.0.0.5/32"];
        private static readonly List<string> kTcpAndUdp = ["TCP", "UDP"];
        private static readonly List<string> kIcmpRuleDeleted = [$"{kRuleDeletePath}/r-icmp"];
        private static readonly List<string> kBothRulesDeleted = [$"{kRuleDeletePath}/r-tcp", $"{kRuleDeletePath}/r-udp"];
        private static readonly List<string> kBothRulesUndeletedInReverse = [$"{kRuleUndeletePath}/r-udp", $"{kRuleUndeletePath}/r-tcp"];
        private static readonly List<string> kTcpRuleReverted = [$"{Method.Post} {kRulesPath}/revert/r-tcp"];
        private static readonly List<string> kNewRuleUid = ["new-rule"];
        private static readonly List<string> kReplacedAndNewRuleUids = ["r-tcp", "new-rule"];
        private static readonly List<string> kTcpAndUdpRuleUids = ["r-tcp", "r-udp"];

        private static FirewallWriteContext Context() =>
            FirewallWriteTestSupport.Context(FirewallVendors.kGuardicoreManagement) with { ConnectionMarker = kMarker, ExtAppId = "APP-1" };

        private static WfImplTask AccessTask(WfTaskType taskType = WfTaskType.access)
        {
            WfImplElement source = new() { GroupName = $"AppRole: {kAppRole}", Field = nameof(ElemFieldType.source), ImplAction = nameof(RequestAction.create) };
            return FirewallWriteTestSupport.Task(taskType, source, FirewallWriteTestSupport.Network("host", "10.0.0.5", null, ElemFieldType.destination),
                FirewallWriteTestSupport.Service("https", 6, 443), FirewallWriteTestSupport.Service("dns", 17, 53));
        }

        /// <summary>The rule FWO writes for the TCP part of the access task, as the rule list would return it.</summary>
        private static JsonObject WrittenTcpRule(string id, string comment = kMarker) => new()
        {
            ["id"] = id,
            ["section_position"] = "ALLOW",
            ["action"] = "ALLOW",
            ["enabled"] = true,
            ["ruleset_name"] = "APP-1",
            ["comments"] = comment,
            ["ip_protocols"] = new JsonArray("TCP"),
            ["ports"] = new JsonArray(443),
            ["port_ranges"] = new JsonArray(),
            ["source"] = new JsonObject { ["labels"] = new JsonObject { ["or_labels"] = new JsonArray(new JsonObject { ["and_labels"] = new JsonArray(new JsonObject { ["id"] = "lab-1", ["key"] = "AppRole" }) }) } },
            ["destination"] = new JsonObject { ["subnets"] = new JsonArray("10.0.0.5/32") }
        };

        private static JsonObject OtherRule(string id, string protocol, string comment = kMarker, string section = "ALLOW") => new()
        {
            ["id"] = id,
            ["section_position"] = section,
            ["comments"] = comment,
            ["ip_protocols"] = new JsonArray(protocol)
        };

        /// <summary>A Guardicore that knows the label of the app role (unless told otherwise) and the given rules.</summary>
        private static FirewallSimulation Simulation(List<JsonObject> rules, bool labelExists = true)
        {
            FirewallSimulation simulation = new();
            string labels = labelExists ? $$"""{"objects":[{"id":"lab-1","key":"AppRole","value":"{{kAppRole}}"}]}""" : """{"objects":[]}""";
            JsonObject ruleList = new() { ["objects"] = new JsonArray([.. rules.Select(rule => (JsonNode)rule.DeepClone())]), ["total_count"] = rules.Count };
            simulation.Handler = request => (request.Method, request.Resource) switch
            {
                (_, kAuthenticatePath) => FirewallWriteTestSupport.Ok("""{"access_token":"tok"}"""),
                (Method.Get, kLabelsPath) => FirewallWriteTestSupport.Ok(labels),
                (Method.Get, kRulesPath) => FirewallWriteTestSupport.Ok(ruleList.ToJsonString()),
                (Method.Post, kRulesPath) => FirewallWriteTestSupport.Ok("""{"id":"new-rule"}"""),
                (Method.Post, kRevisionsPath) => FirewallWriteTestSupport.Ok("""{"revision":21}"""),
                _ => FirewallWriteTestSupport.Ok("{}")
            };
            return simulation;
        }

        private static Task<ModifyFirewallResult> Write(FirewallSimulation simulation, WfImplTask task, FirewallWriteContext? context = null) =>
            new FirewallWriter(new FixedFirewallWriteDataSource(context ?? Context()), new SimulatedFirewallWriteClientFactory(simulation)).ModifyFirewall(task);

        private const string kNameAndIdFormat = "{name} ({id})";

        /// <summary>
        /// The context of a connection of the app Exchange with the positioning algorithm of app rulesets, by default with
        /// the ruleset name format "{name} ({id})" and the default format of common services.
        /// </summary>
        private static FirewallWriteContext AppRulesetContext(bool isCommonService = false, string commonServiceFormat = RulesetNameFormats.kDefaultCommonService,
            string rulesetFormat = kNameAndIdFormat) =>
            Context() with
            {
                Settings = new GatewayDeviceSpecificSettings
                {
                    FwWriteDeleteObjects = true,
                    PositioningAlgorithm = ProvisioningPositioningAlgorithm.GuardicoreEndOfAppRulesetDistinguishCommonServices,
                    RulesetNameFormat = rulesetFormat,
                    CommonServiceRulesetNameFormat = commonServiceFormat
                },
                ExtAppId = "COM-1611",
                AppName = "Exchange",
                IsCommonService = isCommonService
            };

        private static List<string> CreatedRulesets(FirewallSimulation simulation) =>
            [.. Calls(simulation, Method.Post, kRulesPath).Select(request => JsonNode.Parse(request.Body!)!["ruleset_name"]!.GetValue<string>()).Distinct()];

        [TestCase(false, RulesetNameFormats.kDefaultCommonService, kNameAndIdFormat, "Exchange (COM-1611)")]
        [TestCase(true, RulesetNameFormats.kDefaultCommonService, kNameAndIdFormat, "ComSvc COM-1611")]
        [TestCase(true, " CS {name} ({id}) ", kNameAndIdFormat, "CS Exchange (COM-1611)")]
        [TestCase(false, RulesetNameFormats.kDefaultCommonService, "", "COM-1611")]
        [TestCase(true, "", "{id}", "ComSvc COM-1611")]
        [TestCase(false, RulesetNameFormats.kDefaultCommonService, "{id} - {name}", "COM-1611 - Exchange")]
        public async Task AppRulesets_NameTheAppAndSeparateCommonServices(bool isCommonService, string commonServiceFormat, string rulesetFormat, string expectedRuleset)
        {
            FirewallSimulation simulation = Simulation([]);

            ModifyFirewallResult result = await Write(simulation, AccessTask(), AppRulesetContext(isCommonService, commonServiceFormat, rulesetFormat));

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(CreatedRulesets(simulation), Is.EqualTo(new List<string> { expectedRuleset }));
            });
        }

        [Test]
        public async Task RulesInAnotherRuleset_AreMovedToTheAppRuleset()
        {
            JsonObject udp = WrittenTcpRule("r-udp");
            udp["ip_protocols"] = new JsonArray("UDP");
            udp["ports"] = new JsonArray(53);
            FirewallSimulation simulation = Simulation([WrittenTcpRule("r-tcp"), udp]);

            ModifyFirewallResult result = await Write(simulation, AccessTask(), AppRulesetContext());

            List<string> movedTo = [.. simulation.Requests.Where(request => request.Method == Method.Put && request.Resource.StartsWith(kRulesPath + "/", StringComparison.Ordinal))
                .Select(request => JsonNode.Parse(request.Body!)!["ruleset_name"]!.GetValue<string>())];
            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(movedTo, Is.EqualTo(new List<string> { "Exchange (COM-1611)", "Exchange (COM-1611)" }), "both rules keep their ids");
                Assert.That(Calls(simulation, Method.Post, kRulesPath), Is.Empty, "no rule is created");
            });
        }

        [Test]
        public async Task RulesWithoutAppId_AreInvalidTaskData()
        {
            ModifyFirewallResult result = await Write(Simulation([]), AccessTask(), AppRulesetContext() with { ExtAppId = " " });

            Assert.That(result.Error?.Kind, Is.EqualTo(FirewallWriteErrorKind.InvalidTaskData));
        }

        private static List<RecordedFirewallRequest> Calls(FirewallSimulation simulation, Method method, string resource) =>
            [.. simulation.Requests.Where(request => request.Method == method && request.Resource == resource)];

        /// <summary>The paths of the POST calls below a rules path, e.g. the rule deletions.</summary>
        private static List<string> RuleActions(FirewallSimulation simulation, string rulesPath) =>
            [.. simulation.Requests.Where(request => request.Method == Method.Post && request.Resource.StartsWith(rulesPath + "/", StringComparison.Ordinal))
                .Select(request => request.Resource)];

        [Test]
        public async Task NewConnection_CreatesOneRulePerProtocolAndPublishes()
        {
            FirewallSimulation simulation = Simulation([]);

            ModifyFirewallResult result = await Write(simulation, AccessTask());

            List<JsonNode> created = [.. Calls(simulation, Method.Post, kRulesPath).Select(request => JsonNode.Parse(request.Body!)!)];
            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(created.Select(rule => rule["ip_protocols"]![0]!.GetValue<string>()), Is.EquivalentTo(kTcpAndUdp));
                Assert.That(created.Single(rule => rule["ip_protocols"]![0]!.GetValue<string>() == "UDP")["ports"]!.ToJsonString(), Is.EqualTo("[53]"));
                Assert.That(created[0]["source"]!["labels"]!["or_labels"]![0]!["and_labels"]!.AsArray().Select(id => id!.GetValue<string>()), Is.EqualTo(kLabelId),
                    "label names are replaced by their ids");
                Assert.That(created[0]["destination"]!["subnets"]!.AsArray().Select(subnet => subnet!.GetValue<string>()), Is.EqualTo(kHost));
                Assert.That(created[0]["comments"]!.GetValue<string>(), Is.EqualTo(kMarker));
                Assert.That(created[0]["ruleset_name"]!.GetValue<string>(), Is.EqualTo("APP-1"));
                Assert.That(created[0]["section_position"]!.GetValue<string>(), Is.EqualTo("ALLOW"));
                Assert.That(Calls(simulation, Method.Get, kLabelsPath), Has.Count.EqualTo(1), "each label is looked up once");
                Assert.That(Calls(simulation, Method.Get, kRulesPath), Has.Count.EqualTo(1), "the rules are read once per task");
                Assert.That(JsonNode.Parse(Calls(simulation, Method.Post, kRevisionsPath).Single().Body!)!["comments"]!.GetValue<string>(), Does.Contain("FWO ticket 3"));
            });
        }

        [Test]
        public async Task UnchangedRules_AreNotWrittenAgainAndNothingIsPublished()
        {
            JsonObject udp = WrittenTcpRule("r-udp");
            udp["ip_protocols"] = new JsonArray("UDP");
            udp["ports"] = new JsonArray(53);
            FirewallSimulation simulation = Simulation([WrittenTcpRule("r-tcp"), udp]);

            ModifyFirewallResult result = await Write(simulation, AccessTask());

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(simulation.Requests.Where(request => request.Method is Method.Post or Method.Put or Method.Delete && request.Resource != kAuthenticatePath),
                    Is.Empty, "a repeated request changes nothing");
            });
        }

        [Test]
        public async Task ChangedRule_IsReplacedAndOtherRulesOfTheConnectionAreDeleted()
        {
            JsonObject changed = WrittenTcpRule("r-tcp");
            changed["ports"] = new JsonArray(8443);
            FirewallSimulation simulation = Simulation(
            [
                changed,
                OtherRule("r-icmp", "ICMP"),
                OtherRule("r-other-connection", "ICMP", "FWOC123"),
                OtherRule("r-other-section", "ICMP", kMarker, "BLOCK")
            ]);

            ModifyFirewallResult result = await Write(simulation, AccessTask(WfTaskType.rule_modify));

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(JsonNode.Parse(Calls(simulation, Method.Put, $"{kRulesPath}/r-tcp").Single().Body!)!["ports"]!.ToJsonString(), Is.EqualTo("[443]"));
                Assert.That(Calls(simulation, Method.Put, $"{kRulesPath}/r-tcp").Single().BodyAsBytes, Is.True, "sent without a charset parameter");
                Assert.That(Calls(simulation, Method.Post, kRulesPath), Has.Count.EqualTo(1), "the UDP rule is created");
                Assert.That(RuleActions(simulation, kRuleDeletePath), Is.EqualTo(kIcmpRuleDeleted), "only the rule of the connection in the Allow section");
                Assert.That(simulation.Requests.Exists(request => request.Method == Method.Delete), Is.False, "the API offers no DELETE for rules");
                Assert.That(Calls(simulation, Method.Post, kRevisionsPath), Has.Count.EqualTo(1));
            });
        }

        private static Task<ModifyFirewallResult> WriteWithNewRulesDisabled(FirewallSimulation simulation, WfImplTask task, bool newRulesDisabled) =>
            Write(simulation, task, Context() with { Settings = new GatewayDeviceSpecificSettings { FwWriteDeleteObjects = true, ProvisionNewRulesDisabled = newRulesDisabled } });

        private static bool WrittenEnabled(RecordedFirewallRequest request) => JsonNode.Parse(request.Body!)![GuardicoreRules.kEnabled]!.GetValue<bool>();

        /// <summary>The first rules of a connection are created disabled while new rules are provisioned disabled.</summary>
        [Test]
        public async Task NewConnection_RulesAreCreatedDisabledWhenTheSettingIsOn()
        {
            FirewallSimulation simulation = Simulation([]);

            ModifyFirewallResult result = await WriteWithNewRulesDisabled(simulation, AccessTask(), true);

            List<RecordedFirewallRequest> created = Calls(simulation, Method.Post, kRulesPath);
            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(created, Has.Count.EqualTo(2));
                Assert.That(created.Select(WrittenEnabled), Is.All.False);
                Assert.That(result.Message, Does.Contain("provisionNewRulesDisabled"));
            });
        }

        /// <summary>
        /// While new rules are provisioned disabled, a rule a person disabled stays disabled when the connection is changed, so
        /// it is not replaced at all, and a rule created for the connection takes the state of its rules.
        /// </summary>
        [Test]
        public async Task DisabledRule_StaysDisabledAndNewProtocolRuleTakesTheConnectionState()
        {
            JsonObject disabled = WrittenTcpRule("r-tcp");
            disabled[GuardicoreRules.kEnabled] = false;
            FirewallSimulation simulation = Simulation([disabled]);

            ModifyFirewallResult result = await WriteWithNewRulesDisabled(simulation, AccessTask(WfTaskType.rule_modify), true);

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(Calls(simulation, Method.Put, $"{kRulesPath}/r-tcp"), Is.Empty, "the disabled rule is unchanged");
                Assert.That(WrittenEnabled(Calls(simulation, Method.Post, kRulesPath).Single()), Is.False, "the UDP rule is created disabled");
            });
        }

        /// <summary>
        /// Without the pilot setting the template decides the state again: a disabled rule of the connection is replaced as
        /// enabled, and a rule created next to it is enabled as well.
        /// </summary>
        [Test]
        public async Task DisabledRule_IsEnabledByTheTemplateWhenTheSettingIsOff()
        {
            JsonObject disabled = WrittenTcpRule("r-tcp");
            disabled[GuardicoreRules.kEnabled] = false;
            FirewallSimulation simulation = Simulation([disabled]);

            ModifyFirewallResult result = await WriteWithNewRulesDisabled(simulation, AccessTask(WfTaskType.rule_modify), false);

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(WrittenEnabled(Calls(simulation, Method.Put, $"{kRulesPath}/r-tcp").Single()), Is.True);
                Assert.That(WrittenEnabled(Calls(simulation, Method.Post, kRulesPath).Single()), Is.True);
            });
        }

        /// <summary>An enabled rule is replaced as enabled although new rules are provisioned disabled; so is a rule created next to it.</summary>
        [Test]
        public async Task EnabledRule_IsReplacedEnabledAlthoughNewRulesAreDisabled()
        {
            JsonObject changed = WrittenTcpRule("r-tcp");
            changed["ports"] = new JsonArray(8443);
            FirewallSimulation simulation = Simulation([changed]);

            ModifyFirewallResult result = await WriteWithNewRulesDisabled(simulation, AccessTask(), true);

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(WrittenEnabled(Calls(simulation, Method.Put, $"{kRulesPath}/r-tcp").Single()), Is.True);
                Assert.That(WrittenEnabled(Calls(simulation, Method.Post, kRulesPath).Single()), Is.True);
            });
        }

        [TestCase("{\"enabled\":false}", false)]
        [TestCase("{\"enabled\":true}", true)]
        [TestCase("{}", true)]
        [TestCase("{\"enabled\":\"no\"}", true)]
        public void IsEnabled_ReadsTheEnabledFieldWithEnabledAsDefault(string rule, bool expected)
        {
            Assert.That(GuardicoreRules.IsEnabled(JsonNode.Parse(rule)), Is.EqualTo(expected));
        }

        /// <summary>
        /// Allow rules that FWO did not write (no connection marker, or one that only resembles it) are never taken over,
        /// replaced or deleted, even when they look exactly like the rule FWO would write.
        /// </summary>
        [Test]
        public async Task AllowRulesWithoutConnectionMarker_AreLeftUnchanged()
        {
            JsonObject noComment = WrittenTcpRule("r-no-comment");
            noComment.Remove("comments");
            List<JsonObject> foreignRules =
            [
                WrittenTcpRule("r-empty-comment", ""),
                noComment,
                OtherRule("r-manual", "UDP", "manual rule"),
                OtherRule("r-longer-id", "UDP", kMarker + "3"),
                OtherRule("r-suffix", "UDP", kMarker + "x"),
                OtherRule("r-prefix", "UDP", "X" + kMarker)
            ];
            FirewallSimulation modifySimulation = Simulation(foreignRules);
            FirewallSimulation deleteSimulation = Simulation(foreignRules);

            ModifyFirewallResult modify = await Write(modifySimulation, AccessTask(WfTaskType.rule_modify));
            ModifyFirewallResult delete = await Write(deleteSimulation, FirewallWriteTestSupport.Task(WfTaskType.rule_delete, FirewallWriteTestSupport.Rule("r-tcp")));

            Assert.Multiple(() =>
            {
                Assert.That(modify.Success, Is.True, modify.Message);
                Assert.That(Calls(modifySimulation, Method.Post, kRulesPath), Has.Count.EqualTo(2), "both rules of the connection are created");
                Assert.That(modifySimulation.Requests.Exists(request => request.Method == Method.Put), Is.False, "no foreign rule is replaced");
                Assert.That(RuleActions(modifySimulation, kRuleDeletePath), Is.Empty, "no foreign rule is deleted");
                Assert.That(delete.Success, Is.True, delete.Message);
                Assert.That(RuleActions(deleteSimulation, kRuleDeletePath), Is.Empty, "deleting the connection leaves the foreign rules");
                Assert.That(deleteSimulation.Requests.Exists(request => request.Method == Method.Put), Is.False);
            });
        }

        [Test]
        public async Task RuleDelete_DeletesAllRulesOfTheConnection()
        {
            FirewallSimulation simulation = Simulation([WrittenTcpRule("r-tcp"), OtherRule("r-udp", "UDP"), OtherRule("r-other", "UDP", "FWOC1")]);

            ModifyFirewallResult result = await Write(simulation, FirewallWriteTestSupport.Task(WfTaskType.rule_delete, FirewallWriteTestSupport.Rule("r-tcp")));

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(RuleActions(simulation, kRuleDeletePath), Is.EquivalentTo(kBothRulesDeleted));
                Assert.That(Calls(simulation, Method.Post, kRevisionsPath), Has.Count.EqualTo(1));
            });
        }

        /// <summary>
        /// The result names the ids of the rules written for the task, created, replaced or unchanged, not those of
        /// outdated rules of the connection deleted with it; a rule_delete task names the rules it deleted.
        /// </summary>
        [Test]
        public async Task RuleUids_NameTheRulesOfTheTask()
        {
            JsonObject changed = WrittenTcpRule("r-tcp");
            changed["ports"] = new JsonArray(8443);
            JsonObject udp = WrittenTcpRule("r-udp");
            udp["ip_protocols"] = new JsonArray("UDP");
            udp["ports"] = new JsonArray(53);

            ModifyFirewallResult created = await Write(Simulation([]), AccessTask());
            ModifyFirewallResult replaced = await Write(Simulation([changed, OtherRule("r-icmp", "ICMP")]), AccessTask(WfTaskType.rule_modify));
            ModifyFirewallResult unchanged = await Write(Simulation([WrittenTcpRule("r-tcp"), udp]), AccessTask());
            ModifyFirewallResult deleted = await Write(Simulation([WrittenTcpRule("r-tcp"), OtherRule("r-udp", "UDP")]),
                FirewallWriteTestSupport.Task(WfTaskType.rule_delete, FirewallWriteTestSupport.Rule("r-tcp")));

            Assert.Multiple(() =>
            {
                Assert.That(created.GetRuleUids(), Is.EqualTo(kNewRuleUid));
                Assert.That(replaced.GetRuleUids(), Is.EquivalentTo(kReplacedAndNewRuleUids), "the deleted ICMP rule is no implementation");
                Assert.That(unchanged.GetRuleUids(), Is.EquivalentTo(kTcpAndUdpRuleUids));
                Assert.That(deleted.GetRuleUids(), Is.EquivalentTo(kTcpAndUdpRuleUids));
            });
        }

        /// <summary>Rules deleted before a failure are undeleted in reverse order, keeping their ids, instead of being created again.</summary>
        [Test]
        public async Task FailedPublish_UndeletesTheDeletedRules()
        {
            FirewallSimulation simulation = Simulation([WrittenTcpRule("r-tcp"), OtherRule("r-udp", "UDP")]);
            Func<RecordedFirewallRequest, RestResponse> answer = simulation.Handler;
            simulation.Handler = request => request.Method == Method.Post && request.Resource == kRevisionsPath
                ? FirewallWriteTestSupport.Response(System.Net.HttpStatusCode.InternalServerError, "{\"error\":\"failed\"}")
                : answer(request);

            ModifyFirewallResult result = await Write(simulation, FirewallWriteTestSupport.Task(WfTaskType.rule_delete, FirewallWriteTestSupport.Rule("r-tcp")));

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.False);
                Assert.That(RuleActions(simulation, kRuleDeletePath), Is.EquivalentTo(kBothRulesDeleted));
                Assert.That(RuleActions(simulation, kRuleUndeletePath), Is.EqualTo(kBothRulesUndeletedInReverse));
                Assert.That(Calls(simulation, Method.Post, kRulesPath), Is.Empty, "no rule is created again");
            });
        }

        [Test]
        public async Task RuleList_IsPagedWithTheDocumentedAndTheOlderParameters()
        {
            FirewallSimulation simulation = Simulation([WrittenTcpRule("r-tcp")]);

            await Write(simulation, FirewallWriteTestSupport.Task(WfTaskType.rule_delete, FirewallWriteTestSupport.Rule("r-tcp")));

            RecordedFirewallRequest list = Calls(simulation, Method.Get, kRulesPath).First();
            Assert.Multiple(() =>
            {
                Assert.That(list.QueryParameters["start_at"], Is.EqualTo("0"));
                Assert.That(list.QueryParameters["offset"], Is.EqualTo("0"));
                Assert.That(list.QueryParameters["max_results"], Is.EqualTo("1000"));
                Assert.That(list.QueryParameters["limit"], Is.EqualTo("1000"));
            });
        }

        [Test]
        public async Task MissingLabel_FailsAndNamesIt()
        {
            FirewallSimulation simulation = Simulation([], labelExists: false);

            ModifyFirewallResult result = await Write(simulation, AccessTask());

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.False);
                Assert.That(result.Error?.Kind, Is.EqualTo(FirewallWriteErrorKind.NotFound));
                Assert.That(result.Steps.Last().Message, Does.Contain($"AppRole: {kAppRole}"));
                Assert.That(Calls(simulation, Method.Post, kRulesPath), Is.Empty);
                Assert.That(Calls(simulation, Method.Post, kRevisionsPath), Is.Empty);
            });
        }

        [Test]
        public void Markers_AreWholeTokens()
        {
            Assert.Multiple(() =>
            {
                Assert.That(GuardicoreRules.HasMarker("FWOC12", kMarker), Is.True);
                Assert.That(GuardicoreRules.HasMarker("FWOC12, ComSvc", kMarker), Is.True);
                Assert.That(GuardicoreRules.HasMarker("see (FWOC12)", kMarker), Is.True);
                Assert.That(GuardicoreRules.HasMarker("FWOC123", kMarker), Is.False);
                Assert.That(GuardicoreRules.HasMarker("XFWOC12", kMarker), Is.False);
                Assert.That(GuardicoreRules.HasMarker("FWOC123 FWOC12", kMarker), Is.True);
                Assert.That(GuardicoreRules.HasMarker("FWOC12x", kMarker), Is.False, "a marker ends at a word boundary");
                Assert.That(GuardicoreRules.HasMarker(null, kMarker), Is.False);
            });
        }

        /// <summary>A marker of another form, e.g. a shortened one, would match the markers of all connections: it matches none.</summary>
        [Test]
        public void MalformedMarkers_MatchNothing()
        {
            Assert.Multiple(() =>
            {
                Assert.That(GuardicoreRules.HasMarker("FWOC12", "F"), Is.False);
                Assert.That(GuardicoreRules.HasMarker("FWOC12", "FWOC"), Is.False);
                Assert.That(GuardicoreRules.HasMarker("12", "12"), Is.False);
                Assert.That(GuardicoreRules.HasMarker("FWO C12", "FWO C12"), Is.False);
            });
        }

        /// <summary>A configured marker may contain digits, as long as it does not end with one.</summary>
        [Test]
        public void MarkersWithDigitsInThePrefix_AreFound()
        {
            Assert.Multiple(() =>
            {
                Assert.That(GuardicoreRules.HasMarker("see FW1C12", "FW1C12"), Is.True);
                Assert.That(GuardicoreRules.HasMarker("FW1C123", "FW1C12"), Is.False);
                Assert.That(GuardicoreRules.FindConnectionId("see FW1C12", "FW1C"), Is.EqualTo("12"));
            });
        }

        /// <summary>
        /// The variance analysis reads the connection of a rule as the writer finds it: the first marker that is a whole word,
        /// so a comment the writer never matches (e.g. "XFWOC12") names no connection.
        /// </summary>
        [Test]
        public void ConnectionIds_AreReadFromWholeWordMarkersOnly()
        {
            Assert.Multiple(() =>
            {
                Assert.That(GuardicoreRules.FindConnectionId("FWOC12", "FWOC"), Is.EqualTo("12"));
                Assert.That(GuardicoreRules.FindConnectionId("XFWOC12, see FWOC13", "FWOC"), Is.EqualTo("13"));
                Assert.That(GuardicoreRules.FindConnectionId("FWOC, FWOC14", "FWOC"), Is.EqualTo("14"));
                Assert.That(GuardicoreRules.FindConnectionId("XFWOC12", "FWOC"), Is.Null);
                Assert.That(GuardicoreRules.FindConnectionId("FWOC12x", "FWOC"), Is.Null);
                Assert.That(GuardicoreRules.FindConnectionId("FWOC", "FWOC"), Is.Null);
                Assert.That(GuardicoreRules.FindConnectionId(null, "FWOC"), Is.Null);
                Assert.That(GuardicoreRules.FindConnectionId("FWOC12", ""), Is.Null);
            });
        }

        /// <summary>A simulation of the given rules whose creation of a UDP rule fails, so that the task fails after its TCP rule step.</summary>
        private static FirewallSimulation SimulationFailingOnUdp(List<JsonObject> rules)
        {
            FirewallSimulation simulation = Simulation(rules);
            Func<RecordedFirewallRequest, RestResponse> answer = simulation.Handler;
            simulation.Handler = request => request.Method == Method.Post && request.Resource == kRulesPath && request.Body!.Contains("\"UDP\"")
                ? FirewallWriteTestSupport.Response(System.Net.HttpStatusCode.InternalServerError, "{\"error\":\"failed\"}")
                : answer(request);
            return simulation;
        }

        /// <summary>The TCP rule of the connection with other ports, as the rule list returns it in the given state.</summary>
        private static JsonObject ChangedTcpRule(string state)
        {
            JsonObject changed = WrittenTcpRule("r-tcp");
            changed["ports"] = new JsonArray(8443);
            // read-only fields of the rule list, which the rule edit rejects as unknown
            changed["author"] = new JsonObject { ["id"] = "u-1", ["username"] = "api-user" };
            changed["hit_count"] = 0;
            changed["read_only"] = false;
            changed["state"] = state;
            return changed;
        }

        /// <summary>
        /// A task that fails after rule changes undoes them before anything is published: a replaced published rule is
        /// reverted to its published version (Centra rejects some edits that would restore it, e.g. any with ICMP matches).
        /// </summary>
        [Test]
        public async Task FailedTask_RevertsAReplacedPublishedRule()
        {
            FirewallSimulation simulation = SimulationFailingOnUdp([ChangedTcpRule("UNCHANGED"), OtherRule("r-icmp", "ICMP")]);

            ModifyFirewallResult result = await Write(simulation, AccessTask(WfTaskType.rule_modify));

            List<RecordedFirewallRequest> afterFailure = [.. simulation.Requests.SkipWhile(request => !(request.Method == Method.Post && request.Body!.Contains("\"UDP\""))).Skip(1)];
            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.False);
                Assert.That(Calls(simulation, Method.Put, $"{kRulesPath}/r-tcp"), Has.Count.EqualTo(1), "the TCP rule was replaced before the failure");
                Assert.That(afterFailure.Select(request => $"{request.Method} {request.Resource}"), Is.EqualTo(kTcpRuleReverted), "and is reverted, not edited back");
                Assert.That(afterFailure.Single().Body, Is.Null.Or.Empty);
                Assert.That(Calls(simulation, Method.Post, kRevisionsPath), Is.Empty, "nothing is published");
            });
        }

        /// <summary>
        /// A replaced rule that already had unpublished changes (here by someone in the Centra UI) cannot be reverted without
        /// losing them, so it is restored as read, in the form the rule edit takes.
        /// </summary>
        [Test]
        public async Task FailedTask_RestoresAReplacedUnpublishedRule()
        {
            FirewallSimulation simulation = SimulationFailingOnUdp([ChangedTcpRule("MODIFIED"), OtherRule("r-icmp", "ICMP")]);

            ModifyFirewallResult result = await Write(simulation, AccessTask(WfTaskType.rule_modify));

            List<RecordedFirewallRequest> afterFailure = [.. simulation.Requests.SkipWhile(request => !(request.Method == Method.Post && request.Body!.Contains("\"UDP\""))).Skip(1)];
            JsonObject restored = JsonNode.Parse(afterFailure.Single(request => request.Method == Method.Put).Body!)!.AsObject();
            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.False);
                Assert.That(Calls(simulation, Method.Put, $"{kRulesPath}/r-tcp"), Has.Count.EqualTo(2), "the TCP rule was replaced before the failure, then restored");
                Assert.That(afterFailure.Single(request => request.Method == Method.Put).Resource, Is.EqualTo($"{kRulesPath}/r-tcp"), "and is restored");
                Assert.That(restored["ports"]!.ToJsonString(), Is.EqualTo("[8443]"));
                Assert.That(afterFailure.Single(request => request.Method == Method.Put).BodyAsBytes, Is.True, "sent without a charset parameter");
                Assert.That(restored.Select(field => field.Key), Has.None.AnyOf("id", "author", "hit_count", "read_only", "state"), "only editable fields");
                Assert.That(restored["source"]!["labels"]!["or_labels"]![0]!["and_labels"]!.ToJsonString(), Is.EqualTo("""["lab-1"]"""), "label ids, not objects");
                Assert.That(Calls(simulation, Method.Post, kRevisionsPath), Is.Empty, "nothing is published");
            });
        }

        [Test]
        public async Task FailedTask_DeletesTheRulesItCreated()
        {
            FirewallSimulation simulation = Simulation([]);
            Func<RecordedFirewallRequest, RestResponse> answer = simulation.Handler;
            simulation.Handler = request => request.Method == Method.Post && request.Resource == kRulesPath && request.Body!.Contains("\"UDP\"")
                ? FirewallWriteTestSupport.Response(System.Net.HttpStatusCode.InternalServerError, "{\"error\":\"failed\"}")
                : answer(request);

            ModifyFirewallResult result = await Write(simulation, AccessTask());

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.False);
                Assert.That(Calls(simulation, Method.Post, $"{kRuleDeletePath}/new-rule"), Has.Count.EqualTo(1), "the created TCP rule is deleted again");
                Assert.That(Calls(simulation, Method.Post, kRevisionsPath), Is.Empty);
            });
        }

        [Test]
        public void AllowRulebases_AreRecognizedByTheImportedName()
        {
            Assert.Multiple(() =>
            {
                Assert.That(GuardicoreWriteDefaults.IsAllowRulebase("04 Allow APP-1234"), Is.True);
                Assert.That(GuardicoreWriteDefaults.IsAllowRulebase("04 Allow"), Is.True);
                Assert.That(GuardicoreWriteDefaults.IsAllowRulebase("01 Override Allow APP-1234"), Is.False);
                Assert.That(GuardicoreWriteDefaults.IsAllowRulebase("04a Authenticate APP-1234"), Is.False);
                Assert.That(GuardicoreWriteDefaults.IsAllowRulebase("05 Alert APP-1234"), Is.False);
                Assert.That(GuardicoreWriteDefaults.IsAllowRulebase("04 Allowed"), Is.False);
            });
        }

        /// <summary>
        /// The revision only publishes the rulesets the task changed (here the ruleset of the new rules and the one of a
        /// deleted rule of the connection), so unpublished changes in other rulesets stay unpublished; the step names the revision.
        /// </summary>
        [Test]
        public async Task Publish_IncludesOnlyTheChangedRulesetsAndNamesTheRevision()
        {
            JsonObject otherRuleset = OtherRule("r-old", "ICMP");
            otherRuleset["ruleset_name"] = "OLD-APP";
            FirewallSimulation simulation = Simulation([otherRuleset]);

            ModifyFirewallResult result = await Write(simulation, AccessTask(WfTaskType.rule_modify));

            JsonNode publish = JsonNode.Parse(Calls(simulation, Method.Post, kRevisionsPath).Single().Body!)!;
            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(publish["rulesets"]!.AsArray().Select(ruleset => ruleset!.GetValue<string>()), Is.EqualTo((List<string>)["APP-1", "OLD-APP"]));
                Assert.That(publish["comments"]!.GetValue<string>(), Does.Contain("FWO ticket 3"));
                Assert.That(result.Steps.Single(step => step.Operation == FirewallWriteOperation.Publish).Message,
                    Is.EqualTo("Published revision 21 of the rulesets APP-1, OLD-APP."));
            });
        }

        /// <summary>A changed rule without ruleset cannot be named in a revision, so the revision publishes all changes and the step says so.</summary>
        [Test]
        public async Task Publish_AfterChangingARuleWithoutRuleset_PublishesAllChanges()
        {
            FirewallSimulation simulation = Simulation([OtherRule("r-old", "ICMP")]);

            ModifyFirewallResult result = await Write(simulation, AccessTask(WfTaskType.rule_modify));

            JsonNode publish = JsonNode.Parse(Calls(simulation, Method.Post, kRevisionsPath).Single().Body!)!;
            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(publish["rulesets"], Is.Null);
                Assert.That(result.Steps.Single(step => step.Operation == FirewallWriteOperation.Publish).Message, Does.Contain("all unpublished rule changes"));
            });
        }

        private const string kLabelGroupsPath = "/api/v4.0/label-groups";
        private const string kUnknownRulesetsField = """{"message":{"json":{"rulesets":["Unknown field."]}}}""";

        /// <summary>
        /// A Centra like v51.15 that rejects the rulesets field of a publish (and publishes all changes without it) and
        /// lists the given rules and label groups.
        /// </summary>
        private static FirewallSimulation CentraWithoutRulesetsField(List<JsonObject> rules, List<JsonObject> labelGroups)
        {
            FirewallSimulation simulation = Simulation(rules);
            Func<RecordedFirewallRequest, RestResponse> answer = simulation.Handler;
            string groupList = new JsonObject { ["objects"] = new JsonArray([.. labelGroups.Select(group => (JsonNode)group.DeepClone())]), ["total_count"] = labelGroups.Count }.ToJsonString();
            simulation.Handler = request => (request.Method, request.Resource) switch
            {
                (Method.Post, kRevisionsPath) when JsonNode.Parse(request.Body!)!["rulesets"] != null =>
                    FirewallWriteTestSupport.Response(System.Net.HttpStatusCode.BadRequest, kUnknownRulesetsField),
                (Method.Post, kRevisionsPath) => FirewallWriteTestSupport.Ok("""{"revision":22}"""),
                (Method.Get, kLabelGroupsPath) => FirewallWriteTestSupport.Ok(groupList),
                _ => answer(request)
            };
            return simulation;
        }

        /// <summary>A rule of someone else (not of the connection) in the given ruleset and state; null leaves the field out.</summary>
        private static JsonObject ForeignRule(string id, string? ruleset, string? state = "CREATED")
        {
            JsonObject rule = OtherRule(id, "TCP", "made in the Centra UI");
            if (ruleset != null)
            {
                rule["ruleset_name"] = ruleset;
            }
            if (state != null)
            {
                rule["state"] = state;
            }
            return rule;
        }

        private static JsonObject LabelGroup(string name, string state) => new() { ["id"] = $"lg-{name}", ["name"] = name, ["state"] = state };

        /// <summary>
        /// A Centra that does not know the rulesets field publishes all changes once more without it, as only the ruleset
        /// of the task (in any case) has unpublished changes; the label groups list is paged with offset and limit only.
        /// The rejected restricted publish is not logged as a failure, only the fallback warning is. The test captures the
        /// console log, so it must not run in parallel with tests that log.
        /// </summary>
        [Test]
        [NonParallelizable]
        public async Task Publish_CentraWithoutRulesetsField_PublishesAllIfOnlyTheTaskRulesetsHaveChanges()
        {
            FirewallSimulation simulation = CentraWithoutRulesetsField(
                [ForeignRule("r-own", "app-1", "MODIFIED"), ForeignRule("r-published", "OTHER-APP", "UNCHANGED")], [LabelGroup("Web", "UNCHANGED")]);

            StringWriter logOutput = new();
            TextWriter originalOutput = Console.Out;
            ModifyFirewallResult result;
            try
            {
                Console.SetOut(logOutput);
                result = await Write(simulation, AccessTask());
            }
            finally
            {
                Console.SetOut(originalOutput);
            }
            string log = logOutput.ToString();

            List<RecordedFirewallRequest> publishes = Calls(simulation, Method.Post, kRevisionsPath);
            RecordedFirewallRequest groupList = Calls(simulation, Method.Get, kLabelGroupsPath).Single();
            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(publishes, Has.Count.EqualTo(2));
                Assert.That(JsonNode.Parse(publishes[^1].Body!)!["rulesets"], Is.Null);
                Assert.That(JsonNode.Parse(publishes[^1].Body!)!["comments"]!.GetValue<string>(), Does.Contain("FWO ticket 3"));
                Assert.That(result.Steps.Single(step => step.Operation == FirewallWriteOperation.Publish).Message,
                    Is.EqualTo("Published revision 22 of all unpublished changes, which only the rulesets APP-1 had (this Centra cannot publish single rulesets)."));
                Assert.That(groupList.QueryParameters, Is.EquivalentTo(new Dictionary<string, string> { ["offset"] = "0", ["limit"] = "1000" }));
                Assert.That(RuleActions(simulation, kRuleDeletePath), Is.Empty, "nothing is undone");
                Assert.That(log, Does.Contain("this Centra cannot publish single rulesets"), "the fallback is logged");
                Assert.That(log, Does.Not.Contain(" failed ("), "the rejected restricted publish is no failure in the log");
            });
        }

        /// <summary>
        /// Unpublished changes in another ruleset (any state but UNCHANGED, also a missing state) are not published: the
        /// task fails as a conflict, to be tried again, names the ruleset, and its created rules are deleted again.
        /// </summary>
        [TestCase("CREATED")]
        [TestCase("MODIFIED")]
        [TestCase("DELETED")]
        [TestCase(null)]
        public async Task Publish_CentraWithoutRulesetsField_FailsOnChangesInOtherRulesets(string? state)
        {
            FirewallSimulation simulation = CentraWithoutRulesetsField([ForeignRule("r-own", "APP-1"), ForeignRule("r-other", "OTHER-APP", state)], []);

            ModifyFirewallResult result = await Write(simulation, AccessTask());

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.False);
                Assert.That(result.Error?.Kind, Is.EqualTo(FirewallWriteErrorKind.Conflict));
                Assert.That(result.Error?.IsRetryable, Is.True);
                Assert.That(result.Steps.Single(step => step.Operation == FirewallWriteOperation.Publish).Message,
                    Does.Contain("would also publish the unpublished changes in the rulesets OTHER-APP. Publish or discard"));
                Assert.That(Calls(simulation, Method.Post, kRevisionsPath), Has.Count.EqualTo(1), "only the rejected publish is sent");
                Assert.That(RuleActions(simulation, kRuleDeletePath), Does.Contain($"{kRuleDeletePath}/new-rule"), "the created rules are deleted again");
            });
        }

        /// <summary>Unpublished changes of a rule without ruleset and of a label group are named as well.</summary>
        [Test]
        public async Task Publish_CentraWithoutRulesetsField_FailsOnRulesWithoutRulesetAndLabelGroups()
        {
            FirewallSimulation simulation = CentraWithoutRulesetsField([ForeignRule("r-none", null)], [LabelGroup("Web", "MODIFIED"), LabelGroup("Db", "UNCHANGED")]);

            ModifyFirewallResult result = await Write(simulation, AccessTask());

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.False);
                Assert.That(result.Steps.Single(step => step.Operation == FirewallWriteOperation.Publish).Message,
                    Does.Contain("in the rulesets (no ruleset) and the label groups Web. "));
            });
        }

        /// <summary>A publish rejected for another reason is not sent again and lists nothing.</summary>
        [Test]
        public async Task Publish_RejectedForAnotherField_FailsWithoutFallback()
        {
            FirewallSimulation simulation = Simulation([]);
            Func<RecordedFirewallRequest, RestResponse> answer = simulation.Handler;
            simulation.Handler = request => request.Method == Method.Post && request.Resource == kRevisionsPath
                ? FirewallWriteTestSupport.Response(System.Net.HttpStatusCode.BadRequest, """{"message":{"json":{"comments":["Too long."]}}}""")
                : answer(request);

            ModifyFirewallResult result = await Write(simulation, AccessTask());

            Assert.Multiple(() =>
            {
                Assert.That(result.Error?.Kind, Is.EqualTo(FirewallWriteErrorKind.Rejected));
                Assert.That(Calls(simulation, Method.Post, kRevisionsPath), Has.Count.EqualTo(1));
                Assert.That(Calls(simulation, Method.Get, kLabelGroupsPath), Is.Empty);
            });
        }

        /// <summary>
        /// A rule of the connection deleted in the Centra UI but not yet published counts as absent: the rule is created
        /// again instead of being found unchanged while the next revision deletes it, and the deleted rule is not deleted twice.
        /// </summary>
        [Test]
        public async Task RuleDeletedButNotPublished_IsWrittenAgain()
        {
            JsonObject deleted = WrittenTcpRule("r-tcp");
            deleted["state"] = "DELETED";
            JsonObject udp = WrittenTcpRule("r-udp");
            udp["ip_protocols"] = new JsonArray("UDP");
            udp["ports"] = new JsonArray(53);
            FirewallSimulation simulation = Simulation([deleted, udp]);

            ModifyFirewallResult result = await Write(simulation, AccessTask(WfTaskType.rule_modify));

            List<JsonNode> created = [.. Calls(simulation, Method.Post, kRulesPath).Select(request => JsonNode.Parse(request.Body!)!)];
            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(created.Select(rule => rule["ip_protocols"]![0]!.GetValue<string>()), Is.EqualTo((List<string>)["TCP"]));
                Assert.That(Calls(simulation, Method.Post, $"{kRuleDeletePath}/r-tcp"), Is.Empty);
                Assert.That(Calls(simulation, Method.Post, kRevisionsPath), Has.Count.EqualTo(1));
            });
        }

        /// <summary>A replace resets the fields it is not given, so a rule that differs in them is replaced, unless they hold the reset values.</summary>
        [Test]
        public void Matches_ComparesTheFieldsAReplaceResets()
        {
            JsonObject target = WrittenTcpRule("x");
            JsonObject withResetValues = WrittenTcpRule("r");
            withResetValues["exclude_ports"] = new JsonArray();
            withResetValues["exclude_port_ranges"] = new JsonArray();
            withResetValues["icmp_matches"] = new JsonArray();
            withResetValues["network_profile"] = "CORPORATE";
            withResetValues["attributes"] = new JsonObject();
            withResetValues["scope"] = new JsonArray();
            Assert.Multiple(() =>
            {
                Assert.That(GuardicoreRules.Matches(withResetValues, target), Is.True);
                Assert.That(GuardicoreRules.Matches(WithField("exclude_ports", new JsonArray(65012)), target), Is.False);
                Assert.That(GuardicoreRules.Matches(WithField("exclude_port_ranges", new JsonArray(new JsonObject { ["start"] = 1, ["end"] = 9 })), target), Is.False);
                Assert.That(GuardicoreRules.Matches(WithField("icmp_matches", new JsonArray(new JsonObject { ["icmp_type"] = 8 })), target), Is.False);
                Assert.That(GuardicoreRules.Matches(WithField("network_profile", "BOTH_NETWORKS"), target), Is.False);
                Assert.That(GuardicoreRules.Matches(WithField("attributes", new JsonObject { ["worksite"] = "ws-1" }), target), Is.False);
                Assert.That(GuardicoreRules.Matches(WithField("scope", new JsonArray(new JsonObject { ["id"] = "lab-9" })), target), Is.False);
                Assert.That(GuardicoreRules.Matches(WithField("attributes", new JsonObject { ["worksite"] = "" }), target), Is.True, "an empty attribute");
            });
        }

        private static JsonObject WithField(string field, JsonNode value)
        {
            JsonObject rule = WrittenTcpRule("r");
            rule[field] = value;
            return rule;
        }

        [Test]
        public void Matches_IgnoresOrderAndLabelRepresentationButNotOtherSideFields()
        {
            JsonObject target = WrittenTcpRule("x");
            target["source"] = new JsonObject { ["labels"] = new JsonObject { ["or_labels"] = new JsonArray(new JsonObject { ["and_labels"] = new JsonArray("lab-1") }) } };
            JsonObject withAssets = WrittenTcpRule("x");
            withAssets["destination"]!["assets"] = new JsonArray("asset-1");
            JsonObject disabled = WrittenTcpRule("x");
            disabled["enabled"] = false;
            Assert.Multiple(() =>
            {
                Assert.That(GuardicoreRules.Matches(WrittenTcpRule("r"), target), Is.True);
                Assert.That(GuardicoreRules.Matches(withAssets, target), Is.False);
                Assert.That(GuardicoreRules.Matches(disabled, target), Is.False);
            });
        }
    }
}
