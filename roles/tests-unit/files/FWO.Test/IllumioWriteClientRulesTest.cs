using System.Net;
using System.Text.Json.Nodes;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Workflow;
using FWO.ExternalSystems.FirewallWrite;
using NUnit.Framework;
using RestSharp;

namespace FWO.Test
{
    /// <summary>
    /// Writing the rules of modelled connections to Illumio rule sets through the firewall writer, against a simulated PCE:
    /// one rule per connection in the FWO rule set of the app (created with the App label as scope), found again by the
    /// connection marker in its description, IP lists named by name replaced by their hrefs, addresses written to IP lists
    /// of the rule, other rules of the connection deleted, and exactly the changed rule sets and IP lists provisioned.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class IllumioWriteClientRulesTest
    {
        private const string kOrg = "/orgs/1";
        private const string kIpListsPath = kOrg + "/sec_policy/draft/ip_lists";
        private const string kRuleSetsPath = kOrg + "/sec_policy/draft/rule_sets";
        private const string kLabelsPath = kOrg + "/labels";
        private const string kProvisionPath = kOrg + "/sec_policy";
        private const string kRevertPath = kOrg + "/sec_policy/delete";
        private const string kMarker = "FWOC12";
        private const string kAppRoleList = "AppRole: AR4711-001";
        private const string kAppRoleListHref = kIpListsPath + "/17";
        private const string kProvidersList = kMarker + " providers";
        private const string kConsumersList = kMarker + " consumers";
        private const string kRuleSet = "APP-1";
        private const string kRuleSetHref = kRuleSetsPath + "/5";
        private const string kRuleHref = kRuleSetHref + "/sec_rules/7";
        private const string kAppLabelHref = kLabelsPath + "/1";

        /// <summary>The ingress services of the access task: TCP 443 and UDP 53.</summary>
        private const string kServices = """[{"proto":6,"port":443},{"proto":17,"port":53}]""";

        /// <summary>A simulated PCE: draft IP lists, rule sets (with their rules) and labels, which calls create and change.</summary>
        private sealed class Pce
        {
            private int nextId = 50;

            public List<JsonObject> IpLists { get; } = [];
            public List<JsonObject> RuleSets { get; } = [];
            public List<JsonObject> Labels { get; } = [];
            public FirewallSimulation Simulation { get; } = new();

            /// <summary>Answers of single calls that replace the simulated one, by method and path.</summary>
            public Dictionary<(Method, string), RestResponse> Overrides { get; } = [];

            public Pce()
            {
                Simulation.Handler = Answer;
            }

            public JsonObject AddIpList(string name, string href, string dataSet = "FWO", string? updateType = null, params string[] ranges)
            {
                JsonObject ipList = new()
                {
                    ["href"] = href,
                    ["name"] = name,
                    ["ip_ranges"] = new JsonArray([.. ranges.Select(range => (JsonNode)new JsonObject { ["from_ip"] = range })]),
                    ["external_data_set"] = dataSet,
                    ["update_type"] = updateType
                };
                IpLists.Add(ipList);
                return ipList;
            }

            /// <summary>
            /// Adds a rule set; the FWO rule set of the app is scoped to its App label (app: APP-1), which the PCE then has,
            /// as FWO creates it.
            /// </summary>
            public JsonObject AddRuleSet(string name, string href, string? dataSet = "FWO", string? updateType = null, params JsonObject[] rules)
            {
                bool isAppRuleSet = name == kRuleSet && dataSet == "FWO";
                if (isAppRuleSet && !Labels.Exists(label => (string?)label["href"] == kAppLabelHref))
                {
                    Labels.Add(new JsonObject { ["href"] = kAppLabelHref, ["key"] = "app", ["value"] = kRuleSet });
                }
                JsonObject ruleSet = new()
                {
                    ["href"] = href,
                    ["name"] = name,
                    ["scopes"] = isAppRuleSet ? AppScope() : new JsonArray(new JsonArray()),
                    ["rules"] = new JsonArray([.. rules]),
                    ["external_data_set"] = dataSet,
                    ["update_type"] = updateType
                };
                RuleSets.Add(ruleSet);
                return ruleSet;
            }

            private RestResponse Answer(RecordedFirewallRequest request)
            {
                if (Overrides.TryGetValue((request.Method, request.Resource), out RestResponse? overridden))
                {
                    return overridden;
                }
                return (request.Method, request.Resource) switch
                {
                    (Method.Get, kIpListsPath) => List(IpLists.Where(ipList => Name(ipList).Contains(Query(request, "name"), StringComparison.Ordinal))),
                    (Method.Post, kIpListsPath) => CreatedIpList(request),
                    (Method.Get, kRuleSetsPath) => List(RuleSets.Where(ruleSet => Matches(ruleSet, request))),
                    (Method.Post, kRuleSetsPath) => Created(kRuleSetsPath),
                    (Method.Get, kLabelsPath) => List(Labels.Where(label => (string?)label["key"] == Query(request, "key")
                        && ((string?)label["value"] ?? "").Contains(Query(request, "value"), StringComparison.Ordinal))),
                    (Method.Post, kLabelsPath) => Created(kLabelsPath),
                    (Method.Post, kProvisionPath) => FirewallWriteTestSupport.Response(HttpStatusCode.Created, """{"version":4}"""),
                    (Method.Post, _) when request.Resource.EndsWith("/sec_rules", StringComparison.Ordinal) => Created(request.Resource),
                    _ => FirewallWriteTestSupport.Response(HttpStatusCode.NoContent, "")
                };
            }

            private static bool Matches(JsonObject ruleSet, RecordedFirewallRequest request) =>
                (!request.QueryParameters.TryGetValue("external_data_set", out string? dataSet) || (string?)ruleSet["external_data_set"] == dataSet)
                && Name(ruleSet).Contains(Query(request, "name"), StringComparison.Ordinal);

            /// <summary>Creates an IP list in the draft, so that the rule finds it by name.</summary>
            private RestResponse CreatedIpList(RecordedFirewallRequest request)
            {
                JsonNode body = JsonNode.Parse(request.Body!)!;
                RestResponse response = Created(kIpListsPath);
                string href = JsonNode.Parse(response.Content!)!["href"]!.GetValue<string>();
                AddIpList(body["name"]!.GetValue<string>(), href, body["external_data_set"]!.GetValue<string>(), "create");
                return response;
            }

            private RestResponse Created(string collection) =>
                FirewallWriteTestSupport.Response(HttpStatusCode.Created, new JsonObject { ["href"] = $"{collection}/{nextId++}" }.ToJsonString());

            private static RestResponse List(IEnumerable<JsonObject> objects) =>
                FirewallWriteTestSupport.Ok(new JsonArray([.. objects.Select(item => item.DeepClone())]).ToJsonString());

            private static string Name(JsonObject item) => (string?)item["name"] ?? "";

            private static string Query(RecordedFirewallRequest request, string name) => request.QueryParameters.GetValueOrDefault(name, "");
        }

        /// <summary>The scope FWO gives the rule set of the app: its App label.</summary>
        private static JsonArray AppScope() => new(new JsonArray(new JsonObject { ["label"] = new JsonObject { ["href"] = kAppLabelHref } }));

        private static FirewallWriteContext Context(GlobalDeviceSpecificSettings? settings = null) =>
            FirewallWriteTestSupport.Context(FirewallVendors.kIllumioManagement, settings) with
            {
                ConnectionMarker = kMarker,
                ExtAppId = kRuleSet,
                AppName = "Billing"
            };

        /// <summary>An access task from the app role to a host, with TCP 443 and UDP 53.</summary>
        private static WfImplTask AccessTask(WfTaskType taskType = WfTaskType.access)
        {
            WfImplElement source = new() { GroupName = kAppRoleList, Field = nameof(ElemFieldType.source), ImplAction = nameof(RequestAction.create) };
            return FirewallWriteTestSupport.Task(taskType, source, FirewallWriteTestSupport.Network("host", "10.0.0.5", null, ElemFieldType.destination),
                FirewallWriteTestSupport.Service("https", 6, 443), FirewallWriteTestSupport.Service("dns", 17, 53));
        }

        /// <summary>The rule FWO writes for the access task, as the PCE returns it, with the providers IP list of the given href.</summary>
        private static JsonObject WrittenRule(string href, string providersHref, bool enabled = true, string? updateType = null, string description = kMarker) => new()
        {
            ["href"] = href,
            ["description"] = description,
            ["enabled"] = enabled,
            ["consumers"] = new JsonArray(new JsonObject { ["ip_list"] = new JsonObject { ["href"] = kAppRoleListHref } }),
            ["providers"] = new JsonArray(new JsonObject { ["ip_list"] = new JsonObject { ["href"] = providersHref } }),
            ["ingress_services"] = JsonNode.Parse(kServices),
            ["unscoped_consumers"] = false,
            ["network_type"] = "brn",
            ["update_type"] = updateType,
            ["resolve_labels_as"] = new JsonObject { ["consumers"] = new JsonArray("workloads"), ["providers"] = new JsonArray("workloads") }
        };

        /// <summary>A PCE in which the app role IP list (provisioned) and the providers IP list of the rule exist.</summary>
        private static Pce PceWithLists()
        {
            Pce pce = new();
            pce.AddIpList(kAppRoleList, kAppRoleListHref, "FWO", null, "10.0.1.0/24");
            pce.AddIpList(kProvidersList, kIpListsPath + "/18", "FWO", null, "10.0.0.5");
            return pce;
        }

        private static Task<ModifyFirewallResult> Write(Pce pce, WfImplTask task, FirewallWriteContext? context = null) =>
            new FirewallWriter(new FixedFirewallWriteDataSource(context ?? Context()), new SimulatedFirewallWriteClientFactory(pce.Simulation)).ModifyFirewall(task);

        private static List<RecordedFirewallRequest> Writes(Pce pce) => [.. pce.Simulation.Requests.Where(request => request.Method != Method.Get)];

        private static RecordedFirewallRequest Single(Pce pce, Method method, Func<string, bool> resource) =>
            pce.Simulation.Requests.Single(request => request.Method == method && resource(request.Resource));

        private static List<string> ChangeSubset(RecordedFirewallRequest request, string kind) =>
            JsonNode.Parse(request.Body!)!["change_subset"]![kind] is JsonArray hrefs ? [.. hrefs.Select(item => item!["href"]!.GetValue<string>())] : [];

        private static FirewallStepResult Step(ModifyFirewallResult result, FirewallWriteOperation operation) => result.Steps.Single(step => step.Operation == operation);

        [Test]
        public async Task NewConnection_CreatesRuleSetWithAppLabelScopeAndRule_AndProvisionsExactlyThem()
        {
            Pce pce = new();
            pce.AddIpList(kAppRoleList, kAppRoleListHref, "FWO", null, "10.0.1.0/24");
            ModifyFirewallResult result = await Write(pce, AccessTask());

            RecordedFirewallRequest providersList = Single(pce, Method.Post, resource => resource == kIpListsPath);
            RecordedFirewallRequest label = Single(pce, Method.Post, resource => resource == kLabelsPath);
            RecordedFirewallRequest ruleSet = Single(pce, Method.Post, resource => resource == kRuleSetsPath);
            RecordedFirewallRequest rule = Single(pce, Method.Post, resource => resource.EndsWith("/sec_rules", StringComparison.Ordinal));
            RecordedFirewallRequest provision = Single(pce, Method.Post, resource => resource == kProvisionPath);
            JsonNode ruleSetBody = JsonNode.Parse(ruleSet.Body!)!;
            JsonNode ruleBody = JsonNode.Parse(rule.Body!)!;
            string providersHref = kIpListsPath + "/50";
            string ruleSetHref = kRuleSetsPath + "/52";
            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(JsonNode.Parse(providersList.Body!)!["name"]!.GetValue<string>(), Is.EqualTo(kProvidersList));
                Assert.That(JsonNode.Parse(providersList.Body!)!["ip_ranges"]!.ToJsonString(), Is.EqualTo("""[{"from_ip":"10.0.0.5/32"}]"""));
                Assert.That(JsonNode.Parse(label.Body!)!.ToJsonString(),
                    Is.EqualTo("""{"key":"app","value":"APP-1","external_data_set":"FWO","external_data_reference":"app: APP-1"}"""));
                Assert.That(ruleSetBody["name"]!.GetValue<string>(), Is.EqualTo(kRuleSet));
                Assert.That(ruleSetBody["scopes"]!.ToJsonString(), Is.EqualTo($$$"""[[{"label":{"href":"{{{kLabelsPath}}}/51"}}]]"""));
                Assert.That(ruleSetBody["external_data_set"]!.GetValue<string>(), Is.EqualTo("FWO"));
                Assert.That(rule.Resource, Is.EqualTo(ruleSetHref + "/sec_rules"));
                Assert.That(ruleBody["description"]!.GetValue<string>(), Is.EqualTo(kMarker));
                Assert.That(ruleBody["consumers"]!.ToJsonString(), Is.EqualTo($$$"""[{"ip_list":{"href":"{{{kAppRoleListHref}}}"}}]"""));
                Assert.That(ruleBody["providers"]!.ToJsonString(), Is.EqualTo($$$"""[{"ip_list":{"href":"{{{providersHref}}}"}}]"""));
                Assert.That(ruleBody["ingress_services"]!.ToJsonString(), Is.EqualTo(kServices));
                Assert.That(ruleBody["enabled"]!.GetValue<bool>(), Is.True);
                Assert.That(Step(result, FirewallWriteOperation.RuleCreate).RuleUids, Is.EqualTo(new List<string> { kOrg + "/sec_policy/active/rule_sets/52/sec_rules/53" }));
                Assert.That(ChangeSubset(provision, "ip_lists"), Is.EqualTo(new List<string> { providersHref }));
                Assert.That(ChangeSubset(provision, "rule_sets"), Is.EqualTo(new List<string> { ruleSetHref }));
                Assert.That(Writes(pce).Exists(request => request.Method == Method.Delete), Is.False);
                Assert.That(pce.Simulation.Requests.Exists(request => request.Method == Method.Get && request.Resource == kIpListsPath
                    && request.QueryParameters.GetValueOrDefault("name") == kConsumersList), Is.True, "the consumers have no addresses, so their IP list is deleted if it exists");
            });
        }

        [Test]
        public async Task RepeatedRequest_WritesAndProvisionsNothing()
        {
            Pce pce = PceWithLists();
            pce.AddRuleSet(kRuleSet, kRuleSetHref, "FWO", null, WrittenRule(kRuleHref, kIpListsPath + "/18"));
            ModifyFirewallResult result = await Write(pce, AccessTask());

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(Step(result, FirewallWriteOperation.RuleCreate).Message, Does.StartWith(FirewallWriteClient.kAlreadyPresentNote));
                Assert.That(Step(result, FirewallWriteOperation.RuleCreate).RuleUids, Is.EqualTo(new List<string> { kOrg + "/sec_policy/active/rule_sets/5/sec_rules/7" }));
                Assert.That(Step(result, FirewallWriteOperation.Publish).Message, Does.StartWith("Nothing to provision"));
                Assert.That(Writes(pce), Is.Empty);
            });
        }

        /// <summary>A rule found as requested whose change an earlier task left in the draft is provisioned with this task.</summary>
        [Test]
        public async Task UnprovisionedRule_IsProvisionedWithTheTask()
        {
            Pce pce = PceWithLists();
            pce.AddRuleSet(kRuleSet, kRuleSetHref, "FWO", "update", WrittenRule(kRuleHref, kIpListsPath + "/18", updateType: "create"));
            ModifyFirewallResult result = await Write(pce, AccessTask());

            RecordedFirewallRequest provision = Single(pce, Method.Post, resource => resource == kProvisionPath);
            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(Step(result, FirewallWriteOperation.RuleCreate).Message, Does.Contain("pending draft change is provisioned"));
                Assert.That(ChangeSubset(provision, "rule_sets"), Is.EqualTo(new List<string> { kRuleSetHref }));
                Assert.That(Writes(pce), Has.Count.EqualTo(1));
            });
        }

        [Test]
        public async Task ChangedServices_ChangeTheRuleInPlace()
        {
            Pce pce = PceWithLists();
            JsonObject existing = WrittenRule(kRuleHref, kIpListsPath + "/18");
            existing["ingress_services"] = JsonNode.Parse("""[{"proto":6,"port":80}]""");
            pce.AddRuleSet(kRuleSet, kRuleSetHref, "FWO", null, existing);
            ModifyFirewallResult result = await Write(pce, AccessTask(WfTaskType.rule_modify));

            RecordedFirewallRequest change = Single(pce, Method.Put, resource => resource == kRuleHref);
            RecordedFirewallRequest provision = Single(pce, Method.Post, resource => resource == kProvisionPath);
            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(JsonNode.Parse(change.Body!)!["ingress_services"]!.ToJsonString(), Is.EqualTo(kServices));
                Assert.That(Step(result, FirewallWriteOperation.RuleCreate).RuleUids, Is.EqualTo(new List<string> { kOrg + "/sec_policy/active/rule_sets/5/sec_rules/7" }));
                Assert.That(ChangeSubset(provision, "rule_sets"), Is.EqualTo(new List<string> { kRuleSetHref }));
                Assert.That(ChangeSubset(provision, "ip_lists"), Is.Empty);
            });
        }

        /// <summary>A rule of the connection in another FWO rule set (e.g. after the app was renamed) is deleted, the rule is created in the target rule set.</summary>
        [Test]
        public async Task RuleInOtherRuleSet_IsMovedToTheTargetRuleSet()
        {
            Pce pce = PceWithLists();
            pce.AddRuleSet(kRuleSet, kRuleSetHref, "FWO");
            pce.AddRuleSet("APP-OLD", kRuleSetsPath + "/3", "FWO", null, WrittenRule(kRuleSetsPath + "/3/sec_rules/4", kIpListsPath + "/18"));
            ModifyFirewallResult result = await Write(pce, AccessTask(WfTaskType.rule_modify));

            RecordedFirewallRequest provision = Single(pce, Method.Post, resource => resource == kProvisionPath);
            List<string> deleted = [.. pce.Simulation.Requests.Where(request => request.Method == Method.Delete).Select(request => request.Resource)];
            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(Single(pce, Method.Post, resource => resource.EndsWith("/sec_rules", StringComparison.Ordinal)).Resource, Is.EqualTo(kRuleSetHref + "/sec_rules"));
                Assert.That(deleted, Is.EqualTo(new List<string> { kRuleSetsPath + "/3/sec_rules/4" }));
                Assert.That(Step(result, FirewallWriteOperation.RuleDelete).RuleUids, Is.EqualTo(new List<string> { kOrg + "/sec_policy/active/rule_sets/3/sec_rules/4" }));
                Assert.That(ChangeSubset(provision, "rule_sets"), Is.EqualTo(new List<string> { kRuleSetHref, kRuleSetsPath + "/3" }));
                Assert.That(pce.Simulation.Requests.Exists(request => request.Method == Method.Post && request.Resource == kRuleSetsPath), Is.False);
            });
        }

        [Test]
        public async Task RuleDelete_DeletesAllRulesOfTheConnectionAndItsAddressLists()
        {
            Pce pce = PceWithLists();
            pce.AddRuleSet(kRuleSet, kRuleSetHref, "FWO", null, WrittenRule(kRuleHref, kIpListsPath + "/18"),
                WrittenRule(kRuleSetHref + "/sec_rules/8", kIpListsPath + "/18", description: $"{kMarker} second"),
                WrittenRule(kRuleSetHref + "/sec_rules/9", kIpListsPath + "/18", description: "FWOC123"));
            ModifyFirewallResult result = await Write(pce, FirewallWriteTestSupport.Task(WfTaskType.rule_delete));

            List<string> deleted = [.. pce.Simulation.Requests.Where(request => request.Method == Method.Delete).Select(request => request.Resource)];
            RecordedFirewallRequest provision = Single(pce, Method.Post, resource => resource == kProvisionPath);
            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(deleted, Is.EqualTo(new List<string> { kRuleHref, kRuleSetHref + "/sec_rules/8", kIpListsPath + "/18" }));
                Assert.That(ChangeSubset(provision, "rule_sets"), Is.EqualTo(new List<string> { kRuleSetHref }));
                Assert.That(ChangeSubset(provision, "ip_lists"), Is.EqualTo(new List<string> { kIpListsPath + "/18" }));
                Assert.That(result.Steps.Count(step => step.Operation == FirewallWriteOperation.LabelDelete), Is.EqualTo(2));
            });
        }

        /// <summary>The rule set of the app exists, but FWO did not create it: nothing is written to it, and the draft changes of the task are reverted.</summary>
        [Test]
        public async Task ForeignRuleSetOfTheName_FailsTheTaskAndRevertsItsDraftChanges()
        {
            Pce pce = new();
            pce.AddIpList(kAppRoleList, kAppRoleListHref, "FWO", null, "10.0.1.0/24");
            pce.AddRuleSet(kRuleSet, kRuleSetHref, null);
            ModifyFirewallResult result = await Write(pce, AccessTask());

            RecordedFirewallRequest revert = Single(pce, Method.Put, resource => resource == kRevertPath);
            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.False);
                Assert.That(result.Error?.Kind, Is.EqualTo(FirewallWriteErrorKind.Unsupported));
                Assert.That(Step(result, FirewallWriteOperation.RuleCreate).Message, Does.Contain("FWO did not create it"));
                Assert.That(ChangeSubset(revert, "ip_lists"), Is.EqualTo(new List<string> { kIpListsPath + "/50" }));
                Assert.That(pce.Simulation.Requests.Exists(request => request.Resource.Contains("/sec_rules", StringComparison.Ordinal)), Is.False);
                Assert.That(pce.Simulation.Requests.Exists(request => request.Resource == kProvisionPath), Is.False);
            });
        }

        [Test]
        public async Task RuleSetPendingDeletion_FailsTheTask()
        {
            Pce pce = PceWithLists();
            pce.AddRuleSet(kRuleSet, kRuleSetHref, "FWO", "delete");
            ModifyFirewallResult result = await Write(pce, AccessTask());

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.False);
                Assert.That(Step(result, FirewallWriteOperation.RuleCreate).Message, Does.Contain("deleted in the draft policy"));
            });
        }

        /// <summary>An IP list a rule names that does not exist (or only as pending deletion) fails the step and is named.</summary>
        [TestCase(false)]
        [TestCase(true)]
        public async Task MissingIpList_FailsTheRuleAndNamesIt(bool pendingDeletion)
        {
            Pce pce = new();
            pce.AddIpList(kProvidersList, kIpListsPath + "/18", "FWO", null, "10.0.0.5");
            if (pendingDeletion)
            {
                pce.AddIpList(kAppRoleList, kAppRoleListHref, "FWO", "delete", "10.0.1.0/24");
            }
            ModifyFirewallResult result = await Write(pce, AccessTask());

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.False);
                Assert.That(result.Error?.Kind, Is.EqualTo(FirewallWriteErrorKind.NotFound));
                Assert.That(Step(result, FirewallWriteOperation.RuleCreate).Message, Does.Contain(kAppRoleList));
                Assert.That(pce.Simulation.Requests.Exists(request => request.Method == Method.Post && request.Resource == kRuleSetsPath), Is.False);
            });
        }

        /// <summary>An FWO IP list the rule names that an earlier task left in the draft is provisioned with the rule, which needs it.</summary>
        [Test]
        public async Task UnprovisionedIpListOfTheRule_IsProvisionedWithIt()
        {
            Pce pce = new();
            pce.AddIpList(kAppRoleList, kAppRoleListHref, "FWO", "create", "10.0.1.0/24");
            pce.AddIpList(kProvidersList, kIpListsPath + "/18", "FWO", null, "10.0.0.5");
            pce.AddRuleSet(kRuleSet, kRuleSetHref, "FWO", null, WrittenRule(kRuleHref, kIpListsPath + "/18"));
            ModifyFirewallResult result = await Write(pce, AccessTask());

            RecordedFirewallRequest provision = Single(pce, Method.Post, resource => resource == kProvisionPath);
            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(ChangeSubset(provision, "ip_lists"), Is.EqualTo(new List<string> { kAppRoleListHref }));
                Assert.That(ChangeSubset(provision, "rule_sets"), Is.Empty);
            });
        }

        /// <summary>The configured App label key scopes the rule set, an existing App label is used and not created again.</summary>
        [Test]
        public async Task ExistingAppLabelOfTheConfiguredKey_ScopesTheNewRuleSet()
        {
            Pce pce = PceWithLists();
            pce.Labels.Add(new JsonObject { ["href"] = kLabelsPath + "/3", ["key"] = "App", ["value"] = "APP-10" });
            pce.Labels.Add(new JsonObject { ["href"] = kLabelsPath + "/4", ["key"] = "App", ["value"] = "APP-1" });
            ModifyFirewallResult result = await Write(pce, AccessTask(), Context() with { AppLabelKey = "App" });

            RecordedFirewallRequest ruleSet = Single(pce, Method.Post, resource => resource == kRuleSetsPath);
            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(JsonNode.Parse(ruleSet.Body!)!["scopes"]!.ToJsonString(), Is.EqualTo($$$"""[[{"label":{"href":"{{{kLabelsPath}}}/4"}}]]"""));
                Assert.That(pce.Simulation.Requests.Exists(request => request.Method == Method.Post && request.Resource == kLabelsPath), Is.False);
            });
        }

        [Test]
        public async Task AppLabelThatCannotBeCreated_FailsTheRuleAndSaysWhy()
        {
            Pce pce = PceWithLists();
            pce.Overrides[(Method.Post, kLabelsPath)] = FirewallWriteTestSupport.Response(HttpStatusCode.NotAcceptable, """[{"token":"invalid_label_key"}]""");
            ModifyFirewallResult result = await Write(pce, AccessTask(), Context() with { AppLabelKey = "App" });

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.False);
                Assert.That(Step(result, FirewallWriteOperation.RuleCreate).Message, Does.Contain("label dimension"));
                Assert.That(pce.Simulation.Requests.Exists(request => request.Method == Method.Post && request.Resource == kRuleSetsPath), Is.False);
            });
        }

        [Test]
        public async Task FailedRuleSetCreation_FailsTheRule()
        {
            Pce pce = PceWithLists();
            pce.Overrides[(Method.Post, kRuleSetsPath)] = FirewallWriteTestSupport.Response(HttpStatusCode.NotAcceptable, """[{"token":"name_in_use"}]""");
            ModifyFirewallResult result = await Write(pce, AccessTask());

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.False);
                Assert.That(Step(result, FirewallWriteOperation.RuleCreate).Message, Does.StartWith($"Creating the rule set '{kRuleSet}' failed."));
            });
        }

        /// <summary>While new rules are provisioned disabled, a new connection gets a disabled rule and a changed rule keeps its state.</summary>
        [TestCase(false, false)]
        [TestCase(true, true)]
        public async Task NewRulesDisabled_KeepTheEnabledStateOfTheConnection(bool hasRule, bool expectedEnabled)
        {
            Pce pce = PceWithLists();
            JsonObject existing = WrittenRule(kRuleHref, kIpListsPath + "/18", enabled: true);
            existing["ingress_services"] = JsonNode.Parse("""[{"proto":6,"port":80}]""");
            pce.AddRuleSet(kRuleSet, kRuleSetHref, "FWO", null, hasRule ? [existing] : []);
            GatewayDeviceSpecificSettings settings = new() { FwWriteDeleteObjects = true, ProvisionNewRulesDisabled = true };
            ModifyFirewallResult result = await Write(pce, AccessTask(), Context(settings));

            RecordedFirewallRequest written = pce.Simulation.Requests.Single(request => request.Resource.Contains("/sec_rules", StringComparison.Ordinal));
            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(written.Method, Is.EqualTo(hasRule ? Method.Put : Method.Post));
                Assert.That(JsonNode.Parse(written.Body!)!["enabled"]!.GetValue<bool>(), Is.EqualTo(expectedEnabled));
            });
        }

        /// <summary>The PCE returns at most 500 objects at once: a full answer is read again as job, polled until it is done.</summary>
        [Test]
        public async Task ManyFwoRuleSets_AreReadAsJob()
        {
            Pce pce = PceWithLists();
            for (int index = 0; index < 500; index++)
            {
                pce.AddRuleSet($"APP-X{index}", $"{kRuleSetsPath}/{1000 + index}");
            }
            List<JsonObject> allRuleSets = [.. pce.RuleSets.Select(ruleSet => ruleSet.DeepClone().AsObject())];
            allRuleSets.Add(new JsonObject
            {
                ["href"] = kRuleSetHref,
                ["name"] = kRuleSet,
                ["external_data_set"] = "FWO",
                ["scopes"] = AppScope(),
                ["rules"] = new JsonArray(WrittenRule(kRuleHref, kIpListsPath + "/18"))
            });
            pce.Labels.Add(new JsonObject { ["href"] = kAppLabelHref, ["key"] = "app", ["value"] = kRuleSet });
            int jobPolls = 0;
            Func<RecordedFirewallRequest, RestResponse> answer = pce.Simulation.Handler;
            pce.Simulation.Handler = request => request switch
            {
                { Resource: kRuleSetsPath } when request.Headers.ContainsKey("Prefer") => new RestResponse(new RestRequest())
                {
                    StatusCode = HttpStatusCode.Accepted,
                    IsSuccessStatusCode = true,
                    ResponseStatus = ResponseStatus.Completed,
                    Content = "",
                    Headers = [new HeaderParameter("Location", kOrg + "/jobs/77")]
                },
                { Resource: kOrg + "/jobs/77" } => FirewallWriteTestSupport.Ok(++jobPolls < 2
                    ? """{"status":"running"}"""
                    : $$$"""{"status":"done","result":{"href":"{{{kOrg}}}/datafiles/77"}}"""),
                { Resource: kOrg + "/datafiles/77" } => FirewallWriteTestSupport.Ok(new JsonArray([.. allRuleSets]).ToJsonString()),
                _ => answer(request)
            };
            ModifyFirewallResult result = await Write(pce, AccessTask());

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(jobPolls, Is.EqualTo(2));
                Assert.That(Step(result, FirewallWriteOperation.RuleCreate).Message, Does.StartWith(FirewallWriteClient.kAlreadyPresentNote));
                Assert.That(Writes(pce), Is.Empty);
            });
        }

        /// <summary>A job the PCE names outside the org is not followed, so that no call and no credentials go elsewhere.</summary>
        [TestCase("https://elsewhere.test/orgs/1/jobs/1")]
        [TestCase("/orgs/1/../2/jobs/1")]
        [TestCase("/orgs/1/%2e%2e/2/jobs/1")]
        [TestCase("/orgs/1/jobs/1?org=2")]
        [TestCase("/orgs/1//jobs/1")]
        [TestCase("/orgs/1/")]
        [TestCase("")]
        public async Task JobOutsideTheOrg_IsNotFollowed(string location)
        {
            Pce pce = PceWithLists();
            for (int index = 0; index < 500; index++)
            {
                pce.AddRuleSet($"APP-X{index}", $"{kRuleSetsPath}/{1000 + index}");
            }
            Func<RecordedFirewallRequest, RestResponse> answer = pce.Simulation.Handler;
            pce.Simulation.Handler = request => request.Resource == kRuleSetsPath && request.Headers.ContainsKey("Prefer")
                ? new RestResponse(new RestRequest())
                {
                    StatusCode = HttpStatusCode.Accepted,
                    IsSuccessStatusCode = true,
                    ResponseStatus = ResponseStatus.Completed,
                    Content = "",
                    Headers = [new HeaderParameter("Location", location)]
                }
                : answer(request);
            ModifyFirewallResult result = await Write(pce, AccessTask());

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.False);
                Assert.That(result.Error?.Kind, Is.EqualTo(FirewallWriteErrorKind.FirewallError));
                Assert.That(pce.Simulation.Requests.Exists(request => request.Resource.Contains("jobs", StringComparison.Ordinal)), Is.False);
            });
        }

        /// <summary>A failed job fails the task; its path, which the PCE names, is quoted shortened.</summary>
        [TestCase("78")]
        [TestCase("78-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
        public async Task FailedJob_FailsTheTask(string jobId)
        {
            string jobPath = kOrg + "/jobs/" + jobId;
            Pce pce = PceWithLists();
            for (int index = 0; index < 500; index++)
            {
                pce.AddRuleSet($"APP-X{index}", $"{kRuleSetsPath}/{1000 + index}");
            }
            Func<RecordedFirewallRequest, RestResponse> answer = pce.Simulation.Handler;
            pce.Simulation.Handler = request => request switch
            {
                { Resource: kRuleSetsPath } when request.Headers.ContainsKey("Prefer") => new RestResponse(new RestRequest())
                {
                    StatusCode = HttpStatusCode.Accepted,
                    IsSuccessStatusCode = true,
                    ResponseStatus = ResponseStatus.Completed,
                    Headers = [new HeaderParameter("Location", jobPath)]
                },
                _ when request.Resource == jobPath => FirewallWriteTestSupport.Ok("""{"status":"failed"}"""),
                _ => answer(request)
            };
            ModifyFirewallResult result = await Write(pce, AccessTask());

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.False);
                Assert.That(result.Message, Does.Contain("failed"));
                Assert.That(result.Message, Does.Contain(jobPath.Length > 200 ? jobPath[..200] + "..." : jobPath));
            });
        }

        /// <summary>The PCE names an href that is no rule of a draft rule set of the org: it is not used as request path.</summary>
        [TestCase("/orgs/2/sec_policy/draft/rule_sets/5/sec_rules/7")]
        [TestCase(kRuleSetHref + "/sec_rules/7/../../9")]
        [TestCase(kRuleSetHref + "/deny_rules/7")]
        public async Task RuleHrefOutsideTheOrg_IsNotUsed(string href)
        {
            Pce pce = PceWithLists();
            JsonObject existing = WrittenRule(href, kIpListsPath + "/18");
            existing["ingress_services"] = JsonNode.Parse("""[{"proto":6,"port":80}]""");
            pce.AddRuleSet(kRuleSet, kRuleSetHref, "FWO", null, existing);
            ModifyFirewallResult result = await Write(pce, AccessTask());

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.False);
                Assert.That(result.Message, Does.Contain("rule of a draft rule set"));
                Assert.That(pce.Simulation.Requests.Exists(request => request.Method == Method.Put && request.Resource == href), Is.False);
            });
        }

        [Test]
        public async Task FailedDeletionOfAnotherRule_FailsTheTask()
        {
            Pce pce = PceWithLists();
            pce.AddRuleSet(kRuleSet, kRuleSetHref, "FWO", null, WrittenRule(kRuleHref, kIpListsPath + "/18"));
            pce.Overrides[(Method.Delete, kRuleHref)] = FirewallWriteTestSupport.Response(HttpStatusCode.NotAcceptable, """[{"token":"rule_in_use"}]""");
            ModifyFirewallResult result = await Write(pce, FirewallWriteTestSupport.Task(WfTaskType.rule_delete));

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.False);
                Assert.That(Step(result, FirewallWriteOperation.RuleDelete).Success, Is.False);
            });
        }

        /// <summary>
        /// A rule already deleted by someone else counts as deleted, as reading it answers "not found" too; its rule set, which
        /// FWO did not change, is not provisioned.
        /// </summary>
        [Test]
        public async Task RuleAlreadyGone_CountsAsDeleted()
        {
            Pce pce = PceWithLists();
            pce.AddRuleSet(kRuleSet, kRuleSetHref, "FWO", null, WrittenRule(kRuleHref, kIpListsPath + "/18"));
            pce.Overrides[(Method.Delete, kRuleHref)] = FirewallWriteTestSupport.Response(HttpStatusCode.NotFound, "");
            pce.Overrides[(Method.Get, kRuleHref)] = FirewallWriteTestSupport.Response(HttpStatusCode.NotFound, "");
            ModifyFirewallResult result = await Write(pce, FirewallWriteTestSupport.Task(WfTaskType.rule_delete));

            RecordedFirewallRequest provision = Single(pce, Method.Post, resource => resource == kProvisionPath);
            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(Step(result, FirewallWriteOperation.RuleDelete).RuleUids, Is.EqualTo(new List<string> { kOrg + "/sec_policy/active/rule_sets/5/sec_rules/7" }));
                Assert.That(ChangeSubset(provision, "rule_sets"), Is.Empty);
            });
        }

        /// <summary>
        /// A delete call that answers "not found" for a rule that still exists (e.g. a rule delete template with a wrong
        /// endpoint) fails the step: the rule must not count as deleted.
        /// </summary>
        [Test]
        public async Task NotFoundForARuleThatStillExists_FailsTheStep()
        {
            Pce pce = PceWithLists();
            pce.AddRuleSet(kRuleSet, kRuleSetHref, "FWO", null, WrittenRule(kRuleHref, kIpListsPath + "/18"));
            pce.Overrides[(Method.Delete, kRuleHref)] = FirewallWriteTestSupport.Response(HttpStatusCode.NotFound, "");
            ModifyFirewallResult result = await Write(pce, FirewallWriteTestSupport.Task(WfTaskType.rule_delete));

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.False);
                Assert.That(Step(result, FirewallWriteOperation.RuleDelete).Message, Does.Contain("still exists"));
                Assert.That(pce.Simulation.Requests.Exists(request => request.Resource == kProvisionPath), Is.False);
            });
        }

        /// <summary>
        /// A rule with the marker of the connection in a rule set FWO did not create (e.g. a connection implemented by hand)
        /// fails the task before any rule is written or deleted, and the rule set is named: FWO does not touch it, but the
        /// variance analysis counts it.
        /// </summary>
        [TestCase(WfTaskType.access)]
        [TestCase(WfTaskType.rule_delete)]
        public async Task MarkedRuleInAForeignRuleSet_FailsTheTaskBeforeWritingRules(WfTaskType taskType)
        {
            Pce pce = PceWithLists();
            pce.AddRuleSet(kRuleSet, kRuleSetHref, "FWO", null, WrittenRule(kRuleHref, kIpListsPath + "/18"));
            pce.AddRuleSet("Billing", kRuleSetsPath + "/3", null, null, WrittenRule(kRuleSetsPath + "/3/sec_rules/4", kIpListsPath + "/18"));
            pce.AddRuleSet("Other", kRuleSetsPath + "/6", null, null, WrittenRule(kRuleSetsPath + "/6/sec_rules/8", kIpListsPath + "/18", description: "FWOC123"));
            WfImplTask task = taskType == WfTaskType.access ? AccessTask() : FirewallWriteTestSupport.Task(taskType);
            ModifyFirewallResult result = await Write(pce, task);

            FirewallStepResult failed = result.Steps.Single(step => !step.Success);
            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.False);
                Assert.That(result.Error?.Kind, Is.EqualTo(FirewallWriteErrorKind.Unsupported));
                Assert.That(failed.Message, Does.Contain("'Billing'"));
                Assert.That(failed.Message, Does.Not.Contain("'Other'"));
                Assert.That(pce.Simulation.Requests.Exists(request => request.Method != Method.Get && request.Resource.Contains("/rule_sets", StringComparison.Ordinal)), Is.False);
                Assert.That(pce.Simulation.Requests.Exists(request => request.Resource == kProvisionPath), Is.False);
            });
        }

        /// <summary>A rule that fails after its rule set was created reverts the rule set with the IP lists of the task.</summary>
        [Test]
        public async Task FailedRuleAfterTheRuleSetWasCreated_RevertsTheRuleSet()
        {
            Pce pce = new();
            pce.AddIpList(kAppRoleList, kAppRoleListHref, "FWO", null, "10.0.1.0/24");
            pce.Overrides[(Method.Post, kRuleSetsPath + "/52/sec_rules")] = FirewallWriteTestSupport.Response(HttpStatusCode.NotAcceptable, """[{"token":"invalid_rule"}]""");
            ModifyFirewallResult result = await Write(pce, AccessTask());

            RecordedFirewallRequest revert = Single(pce, Method.Put, resource => resource == kRevertPath);
            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.False);
                Assert.That(Step(result, FirewallWriteOperation.RuleCreate).Success, Is.False);
                Assert.That(ChangeSubset(revert, "rule_sets"), Is.EqualTo(new List<string> { kRuleSetsPath + "/52" }));
                Assert.That(ChangeSubset(revert, "ip_lists"), Is.EqualTo(new List<string> { kIpListsPath + "/50" }));
                Assert.That(pce.Simulation.Requests.Exists(request => request.Resource == kProvisionPath), Is.False);
            });
        }

        /// <summary>
        /// A rule the PCE refuses to change fails the task, which reverts the IP list it changed before; the rule set, which
        /// the failed call did not change, is not reverted.
        /// </summary>
        [Test]
        public async Task FailedRuleChange_RevertsOnlyWhatTheTaskChanged()
        {
            Pce pce = new();
            pce.AddIpList(kAppRoleList, kAppRoleListHref, "FWO", null, "10.0.1.0/24");
            pce.AddIpList(kProvidersList, kIpListsPath + "/18", "FWO", null, "10.0.0.6");
            JsonObject existing = WrittenRule(kRuleHref, kIpListsPath + "/18");
            existing["ingress_services"] = JsonNode.Parse("""[{"proto":6,"port":80}]""");
            pce.AddRuleSet(kRuleSet, kRuleSetHref, "FWO", null, existing);
            pce.Overrides[(Method.Put, kRuleHref)] = FirewallWriteTestSupport.Response(HttpStatusCode.NotAcceptable, """[{"token":"invalid_rule"}]""");
            ModifyFirewallResult result = await Write(pce, AccessTask());

            RecordedFirewallRequest revert = Single(pce, Method.Put, resource => resource == kRevertPath);
            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.False);
                Assert.That(ChangeSubset(revert, "rule_sets"), Is.Empty);
                Assert.That(ChangeSubset(revert, "ip_lists"), Is.EqualTo(new List<string> { kIpListsPath + "/18" }));
            });
        }

        /// <summary>A connection from two label groups (each with OS: Linux) to a host, written in the label-bound mode.</summary>
        private static WfImplTask LabelTask()
        {
            static WfImplElement Label(string group, string label) =>
                new() { GroupName = group, Name = label, Field = nameof(ElemFieldType.source), ImplAction = nameof(RequestAction.create) };
            return FirewallWriteTestSupport.Task(WfTaskType.access, Label("OS: Linux & Stage: Test", "OS: Linux"), Label("OS: Linux & Stage: Test", "Stage: Test"),
                Label("OS: Linux & Role: Web", "OS: Linux"), Label("OS: Linux & Role: Web", "Role: Web"),
                FirewallWriteTestSupport.Network("host", "10.0.0.5", null, ElemFieldType.destination), FirewallWriteTestSupport.Service("https", 6, 443));
        }

        private static Pce PceWithLabels(params (string Key, string Value, int Id)[] labels)
        {
            Pce pce = PceWithLists();
            foreach ((string key, string value, int id) in labels)
            {
                pce.Labels.Add(new JsonObject { ["href"] = $"{kLabelsPath}/{id}", ["key"] = key, ["value"] = value });
            }
            return pce;
        }

        /// <summary>
        /// Label actors are replaced by the hrefs of the labels, each label looked up once per task; a label whose value only
        /// contains the requested one is no match. Both rules are extra-scope rules (their consumers lack the App label).
        /// </summary>
        [Test]
        public async Task LabelActors_AreReplacedByTheHrefsOfTheLabels()
        {
            Pce pce = PceWithLabels(("OS", "Linux-2", 7), ("OS", "Linux", 8), ("Stage", "Test", 10), ("Role", "Web", 11));
            ModifyFirewallResult result = await Write(pce, LabelTask(), Context() with { LabelModellingMode = FWO.Data.Labelling.LabelModellingMode.AppBoundSide });

            List<JsonNode> rules = [.. pce.Simulation.Requests.Where(request => request.Method == Method.Post && request.Resource.EndsWith("/sec_rules", StringComparison.Ordinal))
                .Select(request => JsonNode.Parse(request.Body!)!)];
            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(rules.Select(rule => rule["consumers"]!.ToJsonString()), Is.EqualTo(new List<string>
                {
                    $$$"""[{"label":{"href":"{{{kLabelsPath}}}/8"}},{"label":{"href":"{{{kLabelsPath}}}/10"}}]""",
                    $$$"""[{"label":{"href":"{{{kLabelsPath}}}/8"}},{"label":{"href":"{{{kLabelsPath}}}/11"}}]"""
                }));
                Assert.That(rules.TrueForAll(rule => rule["unscoped_consumers"]!.GetValue<bool>()), Is.True);
                Assert.That(pce.Simulation.Requests.Count(request => request.Resource == kLabelsPath && request.QueryParameters.GetValueOrDefault("key") == "OS"), Is.EqualTo(1));
            });
        }

        /// <summary>A label a rule names that the PCE does not have fails the rule and is named; FWO does not create labels of rules.</summary>
        [Test]
        public async Task MissingLabel_FailsTheRuleAndNamesIt()
        {
            Pce pce = PceWithLabels(("OS", "Linux", 8), ("Role", "Web", 11));
            ModifyFirewallResult result = await Write(pce, LabelTask(), Context() with { LabelModellingMode = FWO.Data.Labelling.LabelModellingMode.AppBoundSide });

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.False);
                Assert.That(result.Error?.Kind, Is.EqualTo(FirewallWriteErrorKind.NotFound));
                Assert.That(result.Steps.Single(step => !step.Success).Message, Does.Contain("the labels Stage: Test do not exist"));
                Assert.That(pce.Simulation.Requests.Exists(request => request.Method == Method.Post && request.Resource == kLabelsPath), Is.False);
                Assert.That(pce.Simulation.Requests.Exists(request => request.Resource.Contains("/sec_rules", StringComparison.Ordinal)), Is.False);
            });
        }

        /// <summary>A label query the PCE refuses (e.g. a key that is no label dimension) counts as a missing label, other read errors fail as such.</summary>
        [TestCase(HttpStatusCode.NotAcceptable, "label dimension")]
        [TestCase(HttpStatusCode.InternalServerError, "the label 'OS: Linux'")]
        public async Task RefusedLabelQuery_CountsAsMissingLabel(HttpStatusCode status, string expected)
        {
            Pce pce = PceWithLabels(("OS", "Linux", 8));
            pce.Overrides[(Method.Get, kLabelsPath)] = FirewallWriteTestSupport.Response(status, """[{"token":"invalid_key"}]""");
            ModifyFirewallResult result = await Write(pce, LabelTask(), Context() with { LabelModellingMode = FWO.Data.Labelling.LabelModellingMode.AppBoundSide });

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.False);
                Assert.That(result.Message + string.Join(" ", result.Steps.Select(step => step.Message)), Does.Contain(expected));
                Assert.That(pce.Simulation.Requests.Exists(request => request.Resource.Contains("/sec_rules", StringComparison.Ordinal)), Is.False);
            });
        }

        /// <summary>
        /// A rule of the label task as the PCE returns it: the consumers are OS: Linux (8) and the label of the given id, the
        /// providers the providers IP list, an extra-scope rule.
        /// </summary>
        private static JsonObject LabelRule(string href, int secondLabelId, string services = """[{"proto":6,"port":443}]""")
        {
            JsonObject rule = WrittenRule(href, kIpListsPath + "/18");
            rule["consumers"] = JsonNode.Parse($$$"""[{"label":{"href":"{{{kLabelsPath}}}/8"}},{"label":{"href":"{{{kLabelsPath}}}/{{{secondLabelId}}}"}}]""");
            rule["unscoped_consumers"] = true;
            rule["ingress_services"] = JsonNode.Parse(services);
            return rule;
        }

        private static FirewallWriteContext LabelContext() => Context() with { LabelModellingMode = FWO.Data.Labelling.LabelModellingMode.AppBoundSide };

        /// <summary>A connection written as two rules is found again: a repeated request writes nothing, whatever the order of the rules.</summary>
        [Test]
        public async Task RepeatedRequestOfSeveralRules_WritesNothing()
        {
            Pce pce = PceWithLabels(("OS", "Linux", 8), ("Stage", "Test", 10), ("Role", "Web", 11));
            pce.AddRuleSet(kRuleSet, kRuleSetHref, "FWO", null, LabelRule(kRuleSetHref + "/sec_rules/21", 11), LabelRule(kRuleSetHref + "/sec_rules/20", 10));
            ModifyFirewallResult result = await Write(pce, LabelTask(), LabelContext());

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(Writes(pce), Is.Empty);
                Assert.That(result.Steps.Where(step => step.Operation == FirewallWriteOperation.RuleCreate).Select(step => step.RuleUids!.Single()),
                    Is.EqualTo(new List<string> { kOrg + "/sec_policy/active/rule_sets/5/sec_rules/20", kOrg + "/sec_policy/active/rule_sets/5/sec_rules/21" }));
            });
        }

        /// <summary>
        /// With several rules per connection, a rule step takes no rule that another step matches exactly: the rule of the
        /// other combination stays as it is, and the step changes a rule of the same sides or creates its own.
        /// </summary>
        [TestCase(true)]
        [TestCase(false)]
        public async Task RuleOfAnotherCombination_IsNotRewritten(bool hasRuleOfTheSameSides)
        {
            Pce pce = PceWithLabels(("OS", "Linux", 8), ("Stage", "Test", 10), ("Role", "Web", 11), ("Role", "Db", 12));
            List<JsonObject> rules = [LabelRule(kRuleSetHref + "/sec_rules/21", 11), LabelRule(kRuleSetHref + "/sec_rules/22", 12)];
            if (hasRuleOfTheSameSides)
            {
                rules.Add(LabelRule(kRuleSetHref + "/sec_rules/20", 10, """[{"proto":6,"port":80}]"""));
            }
            pce.AddRuleSet(kRuleSet, kRuleSetHref, "FWO", null, [.. rules]);
            ModifyFirewallResult result = await Write(pce, LabelTask(), LabelContext());

            List<string> changed = [.. Writes(pce).Where(request => request.Method == Method.Put).Select(request => request.Resource)];
            List<string> created = [.. Writes(pce).Where(request => request.Method == Method.Post && request.Resource.EndsWith("/sec_rules", StringComparison.Ordinal))
                .Select(request => JsonNode.Parse(request.Body!)!["consumers"]!.ToJsonString())];
            List<string> deleted = [.. Writes(pce).Where(request => request.Method == Method.Delete).Select(request => request.Resource)];
            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(changed, Is.EqualTo(hasRuleOfTheSameSides ? new List<string> { kRuleSetHref + "/sec_rules/20" } : []));
                Assert.That(created, Is.EqualTo(hasRuleOfTheSameSides ? []
                    : new List<string> { $$$"""[{"label":{"href":"{{{kLabelsPath}}}/8"}},{"label":{"href":"{{{kLabelsPath}}}/10"}}]""" }));
                Assert.That(deleted, Is.EqualTo(new List<string> { kRuleSetHref + "/sec_rules/22" }));
                Assert.That(result.Steps.Last(step => step.Operation == FirewallWriteOperation.RuleCreate).Message, Does.StartWith(FirewallWriteClient.kAlreadyPresentNote));
            });
        }

        /// <summary>
        /// Rules leave the App label out of their actors, so an FWO rule set whose scope is not exactly the App label (changed
        /// in the PCE) fails the rule instead of getting rules that apply to other workloads.
        /// </summary>
        [TestCase($$$"""[[{"label":{"href":"{{{kLabelsPath}}}/9"}}]]""", false)]
        [TestCase("""[[]]""", false)]
        [TestCase($$$"""[[{"label":{"href":"{{{kAppLabelHref}}}"}}],[]]""", false)]
        [TestCase($$$"""[[{"label":{"href":"{{{kAppLabelHref}}}"}},{"label":{"href":"{{{kLabelsPath}}}/9"}}]]""", false)]
        [TestCase($$$"""[[{"label":{"href":"{{{kAppLabelHref}}}"},"exclusion":true}]]""", false)]
        [TestCase($$"""[[{"label":{"href":"{{kAppLabelHref}}"},"exclusion":false}]]""", true)]
        public async Task RuleSetOfAnotherScope_FailsTheRule(string scopes, bool fits)
        {
            Pce pce = PceWithLists();
            pce.AddRuleSet(kRuleSet, kRuleSetHref, "FWO", null, WrittenRule(kRuleHref, kIpListsPath + "/18"))["scopes"] = JsonNode.Parse(scopes);
            ModifyFirewallResult result = await Write(pce, AccessTask());

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.EqualTo(fits), result.Message);
                Assert.That(Writes(pce).Exists(request => request.Resource.Contains("/sec_rules", StringComparison.Ordinal)), Is.False);
                if (!fits)
                {
                    Assert.That(result.Error?.Kind, Is.EqualTo(FirewallWriteErrorKind.Unsupported));
                    Assert.That(Step(result, FirewallWriteOperation.RuleCreate).Message, Does.Contain("'APP-1' of '").And.Contain("is not scoped to exactly the App label 'app: APP-1'"));
                }
            });
        }

        /// <summary>A rule in a disabled rule set has no effect: the task must not succeed, whether the rule already is there or not.</summary>
        [TestCase(true)]
        [TestCase(false)]
        public async Task DisabledRuleSet_FailsTheRule(bool ruleExists)
        {
            Pce pce = PceWithLists();
            List<JsonObject> rules = ruleExists ? [WrittenRule(kRuleHref, kIpListsPath + "/18")] : [];
            pce.AddRuleSet(kRuleSet, kRuleSetHref, "FWO", null, [.. rules])["enabled"] = false;

            ModifyFirewallResult result = await Write(pce, AccessTask());

            using (Assert.EnterMultipleScope())
            {
                Assert.That(result.Success, Is.False);
                Assert.That(Step(result, FirewallWriteOperation.RuleCreate).Message, Does.Contain($"The rule set '{kRuleSet}' is disabled in the draft policy").And.Contain("enable it in the PCE"));
                Assert.That(Writes(pce).Exists(request => request.Resource.Contains("/sec_rules", StringComparison.Ordinal)), Is.False);
            }
        }

        /// <summary>An FWO rule set cannot be scoped to an App label the PCE does not have: the rule fails, and no label is created.</summary>
        [Test]
        public async Task RuleSetWhoseAppLabelIsMissing_FailsTheRule()
        {
            Pce pce = PceWithLists();
            pce.AddRuleSet(kRuleSet, kRuleSetHref, "FWO", null, WrittenRule(kRuleHref, kIpListsPath + "/18"));
            pce.Labels.Clear();
            ModifyFirewallResult result = await Write(pce, AccessTask());

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.False);
                Assert.That(Step(result, FirewallWriteOperation.RuleCreate).Message, Does.Contain("is not scoped to exactly the App label"));
                Assert.That(Writes(pce).Exists(request => request.Resource == kLabelsPath), Is.False);
            });
        }

        /// <summary>
        /// The value filter of a label query matches parts of values: a full answer of 500 labels, which may lack the label
        /// itself, is read again as job of the PCE.
        /// </summary>
        [Test]
        public async Task LabelQueryWithAFullAnswer_IsReadAsJob()
        {
            Pce pce = PceWithLabels(("OS", "Linux", 8), ("Stage", "Test", 10), ("Role", "Web", 11));
            List<JsonObject> similar = [.. Enumerable.Range(0, 500).Select(index => new JsonObject
                { ["href"] = $"{kLabelsPath}/{1000 + index}", ["key"] = "OS", ["value"] = $"Linux-{index}" })];
            List<JsonObject> allMatches = [.. similar.Select(label => label.DeepClone().AsObject()), .. pce.Labels.Where(label => (string?)label["key"] == "OS")
                .Select(label => label.DeepClone().AsObject())];
            int jobs = 0;
            Func<RecordedFirewallRequest, RestResponse> answer = pce.Simulation.Handler;
            pce.Simulation.Handler = request =>
            {
                bool osQuery = request.Resource == kLabelsPath && request.QueryParameters.GetValueOrDefault("key") == "OS";
                if (osQuery && request.Headers.ContainsKey("Prefer"))
                {
                    jobs++;
                    return new RestResponse(new RestRequest())
                    {
                        StatusCode = HttpStatusCode.Accepted,
                        IsSuccessStatusCode = true,
                        ResponseStatus = ResponseStatus.Completed,
                        Content = "",
                        Headers = [new HeaderParameter("Location", kOrg + "/jobs/78")]
                    };
                }
                return osQuery ? FirewallWriteTestSupport.Ok(new JsonArray([.. similar]).ToJsonString()) : request switch
                {
                    { Resource: kOrg + "/jobs/78" } => FirewallWriteTestSupport.Ok($$$"""{"status":"done","result":{"href":"{{{kOrg}}}/datafiles/78"}}"""),
                    { Resource: kOrg + "/datafiles/78" } => FirewallWriteTestSupport.Ok(new JsonArray([.. allMatches]).ToJsonString()),
                    _ => answer(request)
                };
            };
            ModifyFirewallResult result = await Write(pce, LabelTask(), LabelContext());

            List<string> consumers = [.. pce.Simulation.Requests.Where(request => request.Method == Method.Post && request.Resource.EndsWith("/sec_rules", StringComparison.Ordinal))
                .Select(request => JsonNode.Parse(request.Body!)!["consumers"]![0]!.ToJsonString())];
            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(jobs, Is.EqualTo(1));
                Assert.That(consumers, Is.EqualTo(new List<string> { $$$"""{"label":{"href":"{{{kLabelsPath}}}/8"}}""", $$$"""{"label":{"href":"{{{kLabelsPath}}}/8"}}""" }));
            });
        }
    }
}
