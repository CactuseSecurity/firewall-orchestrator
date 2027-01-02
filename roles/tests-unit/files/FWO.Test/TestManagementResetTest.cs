using System.Net;
using System.Text.Json.Nodes;
using FWO.Data;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Middleware;
using FWO.ExternalSystems.FirewallWrite;
using NUnit.Framework;
using RestSharp;

namespace FWO.Test
{
    /// <summary>
    /// Guards the removal of FWO's objects from a test management on a simulated Illumio PCE: only the objects FWO wrote are
    /// listed and deleted, exactly the previewed ones, the deletion is provisioned with exactly these changes (and reverted
    /// if provisioning fails), and only managements with the setting at the management may be reset.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class TestManagementResetTest
    {
        private const int kIllumioId = 1;
        private const int kGuardicoreId = 2;
        private const string kMarker = "FWOC";
        private const string kDescription = "FWO test reset by tester";
        private const string kProvisionPath = SimulatedIllumio.kOrg + "/sec_policy";

        /// <summary>
        /// A test management with FWO's objects: rule set A (rules FWOC1 and FWOC2), rule set B (rule FWOC3 and a manual rule),
        /// a foreign rule set C with a marked rule, FWO IP lists 1 to 5 (L3 used by the manual rule, L4 by the foreign rule,
        /// L5 unused) and a foreign IP list.
        /// </summary>
        private sealed class Setup
        {
            public SimulatedIllumio Pce { get; } = new();
            public InMemoryDeviceSpecificSettingsApiConnection Api { get; } = new();
            public string RuleSetA { get; }
            public string RuleSetB { get; }
            public string RuleSetC { get; }
            public List<string> FwoIpLists { get; }
            public string ForeignIpList { get; }
            public string Rule1 { get; }
            public string Rule2 { get; }
            public string Rule3 { get; }
            public string ManualRule { get; }

            public Setup(bool resetAllowed = true)
            {
                Api.Managements.Add(Management(kIllumioId, "Lab PCE", FirewallVendors.kIllumioManagement));
                Api.Managements.Add(Management(kGuardicoreId, "Lab Centra", FirewallVendors.kGuardicoreManagement));
                Api.AddNode(1, DeviceSpecificScopeType.Global, "global");
                Api.AddNode(2, DeviceSpecificScopeType.DeviceType, FirewallVendors.kIllumioManagement.ToString(), 1);
                Api.AddNode(3, DeviceSpecificScopeType.Management, kIllumioId.ToString(), 2);
                Api.AddNode(4, DeviceSpecificScopeType.DeviceType, FirewallVendors.kGuardicoreManagement.ToString(), 1);
                Api.AddNode(5, DeviceSpecificScopeType.Management, kGuardicoreId.ToString(), 4);
                Api.SetValue(3, DeviceSpecificSettingKeys.TestManagementResetAllowed, resetAllowed);
                Api.SetValue(5, DeviceSpecificSettingKeys.TestManagementResetAllowed, true);
                FwoIpLists = [.. Enumerable.Range(1, 5).Select(index => Pce.AddIpList($"FWOC{index} consumers", true, $"10.0.0.{index}"))];
                ForeignIpList = Pce.AddIpList("Security team", false, "10.9.9.9");
                RuleSetA = Pce.AddRuleSet("App1", true);
                RuleSetB = Pce.AddRuleSet("App2", true);
                RuleSetC = Pce.AddRuleSet("Security team rules", false);
                Rule1 = Pce.AddRule(RuleSetA, "FWOC1", true, FwoIpLists[0]);
                Rule2 = Pce.AddRule(RuleSetA, "FWOC2", true, FwoIpLists[1]);
                Rule3 = Pce.AddRule(RuleSetB, "FWOC3", true, FwoIpLists[1]);
                ManualRule = Pce.AddRule(RuleSetB, "manual", true, FwoIpLists[2]);
                Pce.AddRule(RuleSetC, "FWOC4", true, FwoIpLists[3]);
            }

            public TestManagementReset Reset() => new(Api, new SimulatedFirewallWriteClientFactory(Pce.Simulation));

            public Management Lab => Api.Managements[0];

            public List<string> PreviewedIds { get; } = [];

            public async Task<List<TestResetObject>> Preview(bool removeAppLabels = false)
            {
                List<TestResetObject> objects = await Reset().Preview(Lab, kMarker, removeAppLabels);
                PreviewedIds.AddRange(objects.Select(item => item.Id));
                return objects;
            }

            public Task<TestManagementResetResult> Execute(List<string> ids) => Reset().Execute(Lab, kMarker, ids, kDescription);

            public List<RecordedFirewallRequest> Provisions() => [.. Pce.Writes().Where(request => request.Resource == kProvisionPath)];
        }

        private static Management Management(int id, string name, int deviceTypeId) => new()
        {
            Id = id,
            Name = name,
            Hostname = "pce.example.test",
            Port = 8443,
            ConfigPath = "1",
            DeviceType = new DeviceType { Id = deviceTypeId, Name = name },
            ExportCredential = new Credential { Name = "export", ImportUser = "api_key", Secret = "secret" }
        };

        private static List<string> Hrefs(JsonNode? changeSubset, string kind) =>
            [.. (changeSubset?[kind] as JsonArray ?? []).Select(item => item?["href"]?.GetValue<string>() ?? "")];

        [Test]
        public async Task Preview_ListsOnlyTheObjectsOfFwo()
        {
            Setup setup = new();

            List<TestResetObject> objects = await setup.Preview();

            using (Assert.EnterMultipleScope())
            {
                Assert.That(objects.Select(item => (item.Kind, item.Name, item.Container)), Is.EqualTo((List<(string, string, string)>)
                [
                    (TestResetObjectKinds.kRule, "FWOC1", "App1"),
                    (TestResetObjectKinds.kRule, "FWOC2", "App1"),
                    (TestResetObjectKinds.kRule, "FWOC3", "App2"),
                    (TestResetObjectKinds.kRuleSet, "App1", ""),
                    (TestResetObjectKinds.kIpList, "FWOC1 consumers", ""),
                    (TestResetObjectKinds.kIpList, "FWOC2 consumers", ""),
                    (TestResetObjectKinds.kIpList, "FWOC5 consumers", "")
                ]), "the manual rule, the foreign rule set and the IP lists they use stay");
                Assert.That(setup.Pce.Writes(), Is.Empty);
            }
        }

        [Test]
        public async Task Execute_DeletesThePreviewedObjectsAndProvisionsExactlyThem()
        {
            Setup setup = new();
            setup.Pce.ChangeInDraft(setup.ForeignIpList, "10.8.8.8");
            await setup.Preview();

            TestManagementResetResult result = await setup.Execute(setup.PreviewedIds);

            JsonNode? provision = JsonNode.Parse(setup.Provisions().Single().Body!);
            using (Assert.EnterMultipleScope())
            {
                Assert.That((result.Success, result.Deleted.Count, result.Failed.Count, result.Skipped), Is.EqualTo((true, 7, 0, 0)));
                Assert.That(setup.Pce.ActiveRuleSets.Keys, Is.EquivalentTo((List<string>)[setup.RuleSetB, setup.RuleSetC]));
                Assert.That(setup.Pce.ActiveRuleSets[setup.RuleSetB]["rules"]!.AsArray().Select(rule => rule!["href"]!.GetValue<string>()),
                    Is.EqualTo((List<string>)[setup.ManualRule]));
                Assert.That(setup.Pce.ActiveIpLists.Keys, Is.EquivalentTo((List<string>)[setup.FwoIpLists[2], setup.FwoIpLists[3], setup.ForeignIpList]));
                Assert.That(Hrefs(provision?["change_subset"], "rule_sets"), Is.EquivalentTo((List<string>)[setup.RuleSetA, setup.RuleSetB]));
                Assert.That(Hrefs(provision?["change_subset"], "ip_lists"), Is.EquivalentTo((List<string>)[setup.FwoIpLists[0], setup.FwoIpLists[1], setup.FwoIpLists[4]]));
                Assert.That(provision?["update_description"]?.GetValue<string>(), Is.EqualTo(kDescription));
                Assert.That(setup.Pce.DraftIpLists[setup.ForeignIpList]["update_type"]?.GetValue<string>(), Is.EqualTo("update"), "the draft of others stays pending");
            }
        }

        [Test]
        public async Task ObjectsCreatedAfterThePreview_StayDraftOnlyAndKeepTheirRuleSet()
        {
            Setup setup = new();
            await setup.Preview();
            string newRule = setup.Pce.AddRule(setup.RuleSetA, "FWOC9", false, setup.FwoIpLists[0]);

            TestManagementResetResult result = await setup.Execute(setup.PreviewedIds);

            JsonNode? provision = JsonNode.Parse(setup.Provisions().Single().Body!);
            using (Assert.EnterMultipleScope())
            {
                Assert.That(result.Success, Is.False);
                Assert.That(result.Failed.Select(failure => failure.Object.Name), Is.EquivalentTo((List<string>)
                    ["FWOC1", "FWOC2", "App1", "FWOC1 consumers", "FWOC2 consumers"]), "rule set A has a draft change, so nothing in it is deleted");
                Assert.That(result.Failed.Where(failure => failure.Object.Container == "App1" || failure.Object.Name == "App1")
                    .Select(failure => failure.Reason), Has.All.Contain("draft changes that are not provisioned"));
                Assert.That(result.Deleted.Select(item => item.Name), Is.EquivalentTo((List<string>)["FWOC3", "FWOC5 consumers"]));
                Assert.That(Hrefs(provision?["change_subset"], "rule_sets"), Is.EqualTo((List<string>)[setup.RuleSetB]));
                Assert.That(setup.Pce.DraftRuleSets[setup.RuleSetA]["rules"]!.AsArray().Select(rule => rule!["href"]!.GetValue<string>()),
                    Is.EqualTo((List<string>)[setup.Rule1, setup.Rule2, newRule]));
                Assert.That(setup.Pce.ActiveRuleSets[setup.RuleSetA]["rules"]!.AsArray().Select(rule => rule!["href"]!.GetValue<string>()),
                    Is.EqualTo((List<string>)[setup.Rule1, setup.Rule2]), "the new rule stays draft-only");
            }
        }

        [TestCase(true)]
        [TestCase(false)]
        public async Task DraftChangeOfOthersInASharedRuleSet_IsNeitherProvisionedNorReverted(bool provisioningFails)
        {
            Setup setup = new();
            await setup.Preview();
            string draftRule = setup.Pce.AddRule(setup.RuleSetB, "manual draft", false, setup.FwoIpLists[2]);
            if (provisioningFails)
            {
                Func<RecordedFirewallRequest, RestResponse> answer = setup.Pce.Simulation.Handler;
                setup.Pce.Simulation.Handler = request => request.Resource == kProvisionPath && request.Method == Method.Post
                    ? FirewallWriteTestSupport.Response(HttpStatusCode.NotAcceptable, """{"error":"dependency"}""")
                    : answer(request);
            }

            TestManagementResetResult result = await setup.Execute(setup.PreviewedIds);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(result.Failed.Single(failure => failure.Object.Id == setup.Rule3).Reason, Does.Contain("draft changes that are not provisioned"));
                Assert.That(setup.Pce.DraftRuleSets[setup.RuleSetB]["rules"]!.AsArray().Select(rule => rule!["href"]!.GetValue<string>()),
                    Is.EqualTo((List<string>)[setup.Rule3, setup.ManualRule, draftRule]), "the draft of B is kept");
                Assert.That(setup.Pce.ActiveRuleSets[setup.RuleSetB]["rules"]!.AsArray().Select(rule => rule!["href"]!.GetValue<string>()),
                    Is.EqualTo((List<string>)[setup.Rule3, setup.ManualRule]), "the draft rule of others is not provisioned");
                Assert.That(setup.Provisions().Concat(setup.Pce.Writes().Where(request => request.Resource == SimulatedIllumio.kOrg + "/sec_policy/delete"))
                    .Select(request => request.Body ?? ""), Has.None.Contain(setup.RuleSetB), "B is neither provisioned nor reverted");
            }
        }

        [TestCase("deny_rules")]
        [TestCase("ip_tables_rules")]
        public async Task RuleSetWithAManualRuleOfAnotherKind_IsKeptWithTheIpListsItUses(string collection)
        {
            Setup setup = new();
            string manualRule = setup.Pce.AddOtherRule(setup.RuleSetA, collection, setup.FwoIpLists[4]);

            List<TestResetObject> objects = await setup.Preview();
            TestManagementResetResult result = await setup.Execute(setup.PreviewedIds);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(objects.Exists(item => item.Kind == TestResetObjectKinds.kRuleSet && item.Name == "App1"), Is.False);
                Assert.That(objects.Exists(item => item.Id == setup.FwoIpLists[4]), Is.EqualTo(collection == "ip_tables_rules"),
                    "a deny rule uses its IP lists, an iptables rule names none");
                Assert.That(result.Success, Is.True);
                Assert.That(setup.Pce.ActiveRuleSets[setup.RuleSetA][collection]!.AsArray().Select(rule => rule!["href"]!.GetValue<string>()),
                    Is.EqualTo((List<string>)[manualRule]));
                Assert.That(setup.Pce.ActiveRuleSets[setup.RuleSetA]["rules"]!.AsArray(), Is.Empty, "the FWO rules are deleted one by one");
            }
        }

        [Test]
        public async Task IpListWithADraftChange_IsNotDeleted()
        {
            Setup setup = new();
            setup.Pce.ChangeInDraft(setup.FwoIpLists[4], "10.0.0.99");

            TestManagementResetResult result = await setup.Execute([setup.FwoIpLists[4]]);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(result.Failed.Single().Reason, Does.Contain("draft changes that are not provisioned"));
                Assert.That(setup.Pce.DraftIpLists[setup.FwoIpLists[4]]["update_type"]?.GetValue<string>(), Is.EqualTo("update"));
                Assert.That(setup.Pce.Writes(), Is.Empty);
            }
        }

        [Test]
        public async Task IdsOfOthersOrUnknown_AreSkippedAndNothingIsWritten()
        {
            Setup setup = new();

            TestManagementResetResult result = await setup.Execute([setup.ForeignIpList, setup.ManualRule, setup.RuleSetC, SimulatedIllumio.kOrg + "/sec_policy/draft/ip_lists/999"]);

            using (Assert.EnterMultipleScope())
            {
                Assert.That((result.Success, result.Deleted.Count, result.Skipped), Is.EqualTo((true, 0, 4)));
                Assert.That(setup.Pce.Writes(), Is.Empty);
            }
        }

        [Test]
        public async Task FailedProvisioning_RevertsTheDeletion()
        {
            Setup setup = new();
            await setup.Preview();
            Func<RecordedFirewallRequest, RestResponse> answer = setup.Pce.Simulation.Handler;
            setup.Pce.Simulation.Handler = request => request.Resource == kProvisionPath && request.Method == Method.Post
                ? FirewallWriteTestSupport.Response(HttpStatusCode.NotAcceptable, """{"error":"dependency"}""")
                : answer(request);

            TestManagementResetResult result = await setup.Execute(setup.PreviewedIds);

            using (Assert.EnterMultipleScope())
            {
                Assert.That((result.Success, result.Deleted.Count, result.Failed.Count), Is.EqualTo((false, 0, 7)));
                Assert.That(result.Failed[0].Reason, Does.Contain("406").And.Contain("reverted"));
                Assert.That(setup.Pce.Reverts, Has.Count.EqualTo(1));
                Assert.That(setup.Pce.HasPendingDraft, Is.False);
                Assert.That(setup.Pce.ActiveRuleSets, Has.Count.EqualTo(3));
            }
        }

        [Test]
        public async Task FailedProvisioning_ReportsDraftOnlyObjectsAsDeleted()
        {
            Setup setup = new();
            string draftRuleSet = setup.Pce.AddRuleSet("App3", true);
            setup.Pce.ActiveRuleSets.Remove(draftRuleSet);
            setup.Pce.DraftRuleSets[draftRuleSet]["update_type"] = "create";
            string draftRule = setup.Pce.AddRule(draftRuleSet, "FWOC8", false);
            Func<RecordedFirewallRequest, RestResponse> answer = setup.Pce.Simulation.Handler;
            setup.Pce.Simulation.Handler = request => request.Resource == kProvisionPath && request.Method == Method.Post
                ? FirewallWriteTestSupport.Response(HttpStatusCode.NotAcceptable, """{"error":"dependency"}""")
                : answer(request);

            TestManagementResetResult result = await setup.Execute([draftRuleSet, draftRule, setup.Rule3]);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(result.Deleted.Select(item => item.Id), Is.EquivalentTo((List<string>)[draftRuleSet, draftRule]),
                    "a revert cannot restore what only existed in the draft");
                Assert.That(result.Failed.Select(failure => failure.Object.Id), Is.EqualTo((List<string>)[setup.Rule3]));
                Assert.That(result.Message, Does.Contain("2 object(s) that only existed in the draft policy cannot be restored"));
                Assert.That(setup.Pce.DraftRuleSets.ContainsKey(draftRuleSet), Is.False);
                Assert.That(setup.Pce.ActiveRuleSets[setup.RuleSetB]["rules"]!.AsArray(), Has.Count.EqualTo(2), "the provisioned rule is restored");
            }
        }

        [Test]
        public async Task DraftOnlyObjects_AreDeletedWithoutProvisioning()
        {
            Setup setup = new();
            string draftRuleSet = setup.Pce.AddRuleSet("App3", true);
            setup.Pce.ActiveRuleSets.Remove(draftRuleSet);
            setup.Pce.DraftRuleSets[draftRuleSet]["update_type"] = "create";
            string draftRule = setup.Pce.AddRule(draftRuleSet, "FWOC7", false);
            await setup.Preview();

            TestManagementResetResult result = await setup.Execute([draftRuleSet, draftRule]);

            using (Assert.EnterMultipleScope())
            {
                Assert.That((result.Success, result.Deleted.Count), Is.EqualTo((true, 2)));
                Assert.That(setup.Pce.DraftRuleSets.ContainsKey(draftRuleSet), Is.False);
                Assert.That(setup.Provisions(), Is.Empty);
            }
        }

        [Test]
        public async Task PendingDeletion_IsProvisionedWithoutAnotherDelete()
        {
            Setup setup = new();
            setup.Pce.DraftIpLists[setup.FwoIpLists[4]]["update_type"] = "delete";

            TestManagementResetResult result = await setup.Execute([setup.FwoIpLists[4]]);

            using (Assert.EnterMultipleScope())
            {
                Assert.That((result.Success, result.Deleted.Count), Is.EqualTo((true, 1)));
                Assert.That(setup.Pce.Writes().Where(request => request.Method == Method.Delete), Is.Empty);
                Assert.That(setup.Pce.ActiveIpLists.ContainsKey(setup.FwoIpLists[4]), Is.False);
            }
        }

        [Test]
        public async Task RemoveAppLabels_TakesTheLabelsOfFwoOffTheWorkloads()
        {
            Setup setup = new();
            string appLabel = setup.Pce.AddFwoLabel("app", "APP-4711");
            string envLabel = setup.Pce.AddLabel("env", "prod");
            string workload = setup.Pce.AddWorkload("srv-1", ["10.0.0.1"], appLabel, envLabel);
            setup.Pce.AddWorkload("srv-2", ["10.0.0.2"], envLabel);

            List<TestResetObject> withoutLabels = await setup.Reset().Preview(setup.Lab, kMarker, false);
            List<TestResetObject> objects = await setup.Preview(true);
            TestManagementResetResult result = await setup.Execute([workload]);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(withoutLabels.Exists(item => item.Kind == TestResetObjectKinds.kWorkloadLabel), Is.False);
                Assert.That(objects.Where(item => item.Kind == TestResetObjectKinds.kWorkloadLabel).Select(item => (item.Id, item.Container)),
                    Is.EqualTo((List<(string, string)>)[(workload, "app: APP-4711")]));
                Assert.That(result.Deleted.Select(item => item.Id), Is.EqualTo((List<string>)[workload]));
                Assert.That(setup.Pce.LabelNamesOf(workload), Is.EqualTo((List<string>)["env: prod"]));
                Assert.That(setup.Pce.Labels.ContainsKey(appLabel), Is.True, "the label itself stays");
            }
        }

        [Test]
        public async Task OnlyManagementsWithTheSettingOfAVendorThatSupportsIt_MayBeReset()
        {
            Setup allowed = new();
            Setup notAllowed = new(resetAllowed: false);

            using (Assert.EnterMultipleScope())
            {
                Assert.That((await allowed.Reset().AllowedManagement(kIllumioId))?.ExportCredential?.Secret, Is.EqualTo("secret"));
                Assert.That(await notAllowed.Reset().AllowedManagement(kIllumioId), Is.Null);
                Assert.That(await allowed.Reset().AllowedManagement(kGuardicoreId), Is.Null, "Guardicore does not support it yet (#5830)");
                Assert.That(await allowed.Reset().AllowedManagement(99), Is.Null);
                Assert.That(TestManagementReset.Supports(allowed.Api.Managements[1]), Is.False);
            }
        }

        /// <summary>A workload carrying an App label of FWO (app: APP-4711) and a label of the PCE (env: prod).</summary>
        private static (string AppLabel, string Workload) AddLabelledWorkload(Setup setup)
        {
            string appLabel = setup.Pce.AddFwoLabel("app", "APP-4711");
            return (appLabel, setup.Pce.AddWorkload("srv-1", ["10.0.0.1"], appLabel, setup.Pce.AddLabel("env", "prod")));
        }

        private static void FailProvisioning(Setup setup)
        {
            Func<RecordedFirewallRequest, RestResponse> answer = setup.Pce.Simulation.Handler;
            setup.Pce.Simulation.Handler = request => request.Resource == kProvisionPath && request.Method == Method.Post
                ? FirewallWriteTestSupport.Response(HttpStatusCode.NotAcceptable, """{"error":"dependency"}""")
                : answer(request);
        }

        /// <summary>The workload keeps all its labels and is reported as failed, as a remaining rule set or rule uses one.</summary>
        private static void AssertLabelsKept(Setup setup, string workload, TestManagementResetResult result)
        {
            using (Assert.EnterMultipleScope())
            {
                Assert.That(setup.Pce.LabelNamesOf(workload), Is.EqualTo((List<string>)["app: APP-4711", "env: prod"]));
                Assert.That(result.Success, Is.False);
                Assert.That(result.Failed.SingleOrDefault(failure => failure.Object.Id == workload)?.Reason, Does.Contain("uses a label of the workload"));
                Assert.That(result.Deleted.Select(item => item.Id), Has.None.EqualTo(workload));
            }
        }

        [Test]
        public async Task RemoveAppLabels_TakesTheLabelOfARuleSetRemovedInTheSameRun()
        {
            Setup setup = new();
            (string appLabel, string workload) = AddLabelledWorkload(setup);
            setup.Pce.AddScope(setup.RuleSetA, appLabel);
            await setup.Preview(true);

            TestManagementResetResult result = await setup.Execute(setup.PreviewedIds);

            using (Assert.EnterMultipleScope())
            {
                Assert.That((result.Success, result.Failed.Count), Is.EqualTo((true, 0)));
                Assert.That(setup.Pce.ActiveRuleSets.ContainsKey(setup.RuleSetA), Is.False);
                Assert.That(setup.Pce.LabelNamesOf(workload), Is.EqualTo((List<string>)["env: prod"]));
            }
        }

        /// <summary>Without the label, the rules that a failed provisioning left in force would no longer apply to the workload.</summary>
        [Test]
        public async Task RemoveAppLabels_KeepsTheLabelOfARuleSetLeftByAFailedProvisioning()
        {
            Setup setup = new();
            (string appLabel, string workload) = AddLabelledWorkload(setup);
            setup.Pce.AddScope(setup.RuleSetA, appLabel);
            await setup.Preview(true);
            FailProvisioning(setup);

            TestManagementResetResult result = await setup.Execute(setup.PreviewedIds);

            AssertLabelsKept(setup, workload, result);
        }

        [Test]
        public async Task RemoveAppLabels_KeepsTheLabelOfARuleSetWithUnprovisionedChanges()
        {
            Setup setup = new();
            (string appLabel, string workload) = AddLabelledWorkload(setup);
            setup.Pce.AddScope(setup.RuleSetA, appLabel);
            setup.Pce.AddRule(setup.RuleSetA, "FWOC9", false);
            await setup.Preview(true);

            TestManagementResetResult result = await setup.Execute(setup.PreviewedIds);

            AssertLabelsKept(setup, workload, result);
            Assert.That(setup.Provisions(), Has.Count.EqualTo(1), "the other rule set is changed");
        }

        /// <summary>A rule of any kind in a rule set of others uses the label, itself or within a nested label group.</summary>
        [TestCase("rules", "consumers", false)]
        [TestCase("rules", "providers", true)]
        [TestCase("deny_rules", "providers", false)]
        [TestCase("ip_tables_rules", "actors", true)]
        public async Task RemoveAppLabels_KeepsTheLabelARemainingRuleUses(string collection, string field, bool withinGroup)
        {
            Setup setup = new();
            (string appLabel, string workload) = AddLabelledWorkload(setup);
            string outerGroup = setup.Pce.AddLabelGroup([], [setup.Pce.AddLabelGroup([appLabel], [])]);
            setup.Pce.AddActorRule(setup.RuleSetC, collection, field, withinGroup ? "label_group" : "label", withinGroup ? outerGroup : appLabel);

            AssertLabelsKept(setup, workload, await setup.Execute([workload]));
        }

        /// <summary>A disabled rule set can be enabled again, and one that excludes the label would apply to the workload without it.</summary>
        [TestCase(false, false)]
        [TestCase(true, true)]
        public async Task RemoveAppLabels_KeepsTheLabelADisabledOrExcludingScopeUses(bool enabled, bool exclusion)
        {
            Setup setup = new();
            (string appLabel, string workload) = AddLabelledWorkload(setup);
            setup.Pce.AddScope(setup.RuleSetC, appLabel, exclusion);
            setup.Pce.DraftRuleSets[setup.RuleSetC]["enabled"] = enabled;
            setup.Pce.ActiveRuleSets[setup.RuleSetC]["enabled"] = enabled;

            AssertLabelsKept(setup, workload, await setup.Execute([workload]));
        }

        /// <summary>A rule set deleted in the draft only is still enforced, one created in the draft only will be.</summary>
        [TestCase(true)]
        [TestCase(false)]
        public async Task RemoveAppLabels_KeepsTheLabelARuleSetOfOnePolicyUses(bool active)
        {
            Setup setup = new();
            (string appLabel, string workload) = AddLabelledWorkload(setup);
            setup.Pce.AddScope(setup.RuleSetC, appLabel);
            if (active)
            {
                setup.Pce.DraftRuleSets[setup.RuleSetC]["update_type"] = "delete";
            }
            else
            {
                setup.Pce.ActiveRuleSets.Remove(setup.RuleSetC);
                setup.Pce.DraftRuleSets[setup.RuleSetC]["update_type"] = "create";
            }

            AssertLabelsKept(setup, workload, await setup.Execute([workload]));
        }

        /// <summary>Label groups nested in a cycle are read once each; a group or label the rules do not use keeps nothing.</summary>
        [Test]
        public async Task RemoveAppLabels_TakesTheLabelOnlyUnusedGroupsHold()
        {
            Setup setup = new();
            (string appLabel, string workload) = AddLabelledWorkload(setup);
            string other = setup.Pce.AddFwoLabel("app", "APP-0815");
            string used = setup.Pce.AddLabelGroup([other], []);
            string nested = setup.Pce.AddLabelGroup([], [used]);
            ((JsonArray)setup.Pce.LabelGroups[used]["sub_groups"]!).Add(new JsonObject { ["href"] = nested });
            setup.Pce.AddLabelGroup([appLabel], []);
            setup.Pce.AddActorRule(setup.RuleSetC, "rules", "consumers", "label_group", used);

            TestManagementResetResult result = await setup.Execute([workload]);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(setup.Pce.LabelNamesOf(workload), Is.EqualTo((List<string>)["env: prod"]));
            }
        }

        [Test]
        public async Task RemoveAppLabels_ReportsAWorkloadThePceRefusesToChange()
        {
            Setup setup = new();
            (string _, string workload) = AddLabelledWorkload(setup);
            Func<RecordedFirewallRequest, RestResponse> answer = setup.Pce.Simulation.Handler;
            setup.Pce.Simulation.Handler = request => request.Resource == workload
                ? FirewallWriteTestSupport.Response(HttpStatusCode.NotAcceptable, "")
                : answer(request);

            TestManagementResetResult result = await setup.Execute([workload]);

            using (Assert.EnterMultipleScope())
            {
                Assert.That((result.Success, result.Deleted.Count), Is.EqualTo((false, 0)));
                Assert.That(result.Failed.Single().Reason, Does.Contain("Writing its labels failed").And.Contain("406"));
            }
        }

        [Test]
        public async Task RemoveAppLabels_KeepsAllLabelsIfTheirUseCannotBeRead()
        {
            Setup setup = new();
            (string _, string workload) = AddLabelledWorkload(setup);
            Func<RecordedFirewallRequest, RestResponse> answer = setup.Pce.Simulation.Handler;
            setup.Pce.Simulation.Handler = request => request.Resource == SimulatedIllumio.kActiveRuleSetsPath
                ? FirewallWriteTestSupport.Response(HttpStatusCode.ServiceUnavailable, "")
                : answer(request);

            TestManagementResetResult result = await setup.Execute([setup.Rule3, workload]);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(setup.Pce.LabelNamesOf(workload), Is.EqualTo((List<string>)["app: APP-4711", "env: prod"]));
                Assert.That(result.Deleted.Select(item => item.Id), Is.EqualTo((List<string>)[setup.Rule3]), "what was removed before is reported");
                Assert.That(result.Failed.Single().Object.Id, Is.EqualTo(workload));
                Assert.That(result.Failed.Single().Reason, Does.Contain("could not be checked").And.Contain("503"));
            }
        }
    }
}
