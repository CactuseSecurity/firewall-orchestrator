using FWO.Data;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Workflow;
using FWO.ExternalSystems.FirewallWrite;
using NUnit.Framework;
using RestSharp;
using System.Net;
using static FWO.Test.FirewallWriteTestSupport;

namespace FWO.Test
{
    /// <summary>
    /// Guards that the firewall write reads the uid of every rule it writes from the firewall's answer (or takes the uid
    /// the call addressed), so that it can be stored in the implementation task for the review phase.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class FirewallWriteRuleUidTest
    {
        private const string kCheckPointLogin = "{\"sid\":\"sid-1\"}";
        private const string kFortiManagerLogin = "{\"result\":[{\"status\":{\"code\":0}}],\"session\":\"fmg-session\"}";

        private static RenderedFirewallRequest Request(FirewallWriteOperation operation, string? addressedRuleUid = null)
        {
            FirewallWriteStep step = new(operation) { TargetName = "rule-1" };
            if (addressedRuleUid == null)
            {
                step.SetMissing(FirewallWritePlaceholders.RuleUid, "a rule to be created has no uid yet");
            }
            else
            {
                step.SetText(FirewallWritePlaceholders.RuleUid, addressedRuleUid);
            }
            return new RenderedFirewallRequest { Step = step, Method = "POST", Path = "call", Body = "{}" };
        }

        private static FirewallStepResult Step(FirewallWriteOperation operation, bool success, params string[] ruleUids) =>
            new(operation, "rule", success, success ? 200 : 400, "", null, ruleUids.Length == 0 ? null : ruleUids);

        private static async Task<FirewallStepResult> CheckPointAnswer(FirewallWriteOperation operation, string answer, string? addressedRuleUid = null)
        {
            FirewallSimulation simulation = new() { Handler = request => Ok(request.Resource == "login" ? kCheckPointLogin : answer) };
            SimulatedCheckPointWriteClient client = new(Management(FirewallVendors.kCheckPointR8x), simulation);
            await client.Login();
            return await client.Execute(Request(operation, addressedRuleUid));
        }

        [Test]
        public async Task CheckPoint_ReadsTheUidOfTheWrittenRule()
        {
            FirewallStepResult created = await CheckPointAnswer(FirewallWriteOperation.RuleCreate, "{\"uid\":\"cp-uid-1\",\"type\":\"access-rule\"}");
            FirewallStepResult modified = await CheckPointAnswer(FirewallWriteOperation.RuleModify, "{\"uid\":\"cp-uid-2\"}", "cp-uid-2");
            FirewallStepResult deleted = await CheckPointAnswer(FirewallWriteOperation.RuleDelete, "{\"message\":\"OK\"}", "cp-uid-3");
            FirewallStepResult host = await CheckPointAnswer(FirewallWriteOperation.HostCreate, "{\"uid\":\"host-uid\"}");

            using (Assert.EnterMultipleScope())
            {
                Assert.That(created.RuleUids, Is.EqualTo(new List<string> { "cp-uid-1" }));
                Assert.That(modified.RuleUids, Is.EqualTo(new List<string> { "cp-uid-2" }));
                Assert.That(deleted.RuleUids, Is.EqualTo(new List<string> { "cp-uid-3" }), "a deletion answers no uid, the addressed one is taken");
                Assert.That(host.RuleUids, Is.Null, "only rule calls have rule uids");
            }
        }

        [Test]
        public async Task CheckPoint_CreationWithoutUidInTheAnswerHasNoUid()
        {
            FirewallStepResult created = await CheckPointAnswer(FirewallWriteOperation.RuleCreate, "{}");

            Assert.That(created.RuleUids, Is.Null);
        }

        [Test]
        public async Task FailedRuleCall_HasNoUid()
        {
            FirewallSimulation simulation = new()
            {
                Handler = request => request.Resource == "login" ? Ok(kCheckPointLogin) : Response(HttpStatusCode.BadRequest, "{\"uid\":\"cp-uid\"}")
            };
            SimulatedCheckPointWriteClient client = new(Management(FirewallVendors.kCheckPointR8x), simulation);
            await client.Login();

            FirewallStepResult result = await client.Execute(Request(FirewallWriteOperation.RuleModify, "cp-uid"));

            using (Assert.EnterMultipleScope())
            {
                Assert.That(result.Success, Is.False);
                Assert.That(result.RuleUids, Is.Null);
            }
        }

        [Test]
        public async Task FortiManager_ReadsThePolicyIdOfTheFirstResult()
        {
            FirewallSimulation simulation = new()
            {
                Handler = request => Ok(request.Body != null && request.Body.Contains("/sys/login/user")
                    ? kFortiManagerLogin
                    : "{\"result\":[{\"data\":{\"policyid\":5},\"status\":{\"code\":0}}]}")
            };
            SimulatedFortiManagerWriteClient client = new(Management(FirewallVendors.kFortiGate5ff), simulation);
            await client.Login();

            FirewallStepResult result = await client.Execute(Request(FirewallWriteOperation.RuleCreate));

            Assert.That(result.RuleUids, Is.EqualTo(new List<string> { "5" }));
        }

        [Test]
        public async Task FortiOs_ReadsTheKeyOfThePolicy()
        {
            FirewallSimulation simulation = new() { Handler = _ => Ok("{\"http_method\":\"POST\",\"mkey\":17,\"status\":\"success\"}") };
            SimulatedFortiOsWriteClient client = new(Management(FirewallVendors.kFortiOsManagement), simulation);
            await client.Login();

            FirewallStepResult result = await client.Execute(Request(FirewallWriteOperation.RuleCreate));

            Assert.That(result.RuleUids, Is.EqualTo(new List<string> { "17" }));
        }

        [Test]
        public async Task OpnSense_ReadsTheUuidOfANewRuleAndKeepsTheAddressedUidOfAChangedOne()
        {
            FirewallSimulation simulation = new()
            {
                Handler = request => Ok(request.Resource.Contains("addRule") ? "{\"result\":\"saved\",\"uuid\":\"opn-uuid-1\"}" : "{\"result\":\"saved\"}")
            };
            SimulatedOpnSenseWriteClient client = new(Management(FirewallVendors.kOpnSense), simulation);
            await client.Login();
            RenderedFirewallRequest create = Request(FirewallWriteOperation.RuleCreate);
            create.Path = "/api/firewall/filter/addRule";
            RenderedFirewallRequest modify = Request(FirewallWriteOperation.RuleModify, "opn-uuid-2");
            modify.Path = "/api/firewall/filter/setRule/opn-uuid-2";

            FirewallStepResult created = await client.Execute(create);
            FirewallStepResult modified = await client.Execute(modify);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(created.RuleUids, Is.EqualTo(new List<string> { "opn-uuid-1" }));
                Assert.That(modified.RuleUids, Is.EqualTo(new List<string> { "opn-uuid-2" }));
            }
        }

        [Test]
        public async Task Azure_TakesTheNameOfTheWrittenRule()
        {
            FirewallSimulation simulation = new();
            simulation.Handler = request => request.Resource switch
            {
                string resource when resource.Contains("oauth2") => Ok("{\"access_token\":\"token-1\"}"),
                _ when request.Method == Method.Get => Response(HttpStatusCode.NotFound, "{}"),
                _ => Response(HttpStatusCode.Created, "{}")
            };
            FirewallWriter writer = new(new FixedFirewallWriteDataSource(Context(FirewallVendors.kAzureFirewall, configPath: "rg1")),
                new SimulatedFirewallWriteClientFactory(simulation));
            WfImplTask task = Task(WfTaskType.access, Network(null, "10.0.0.1"),
                Network(null, "10.0.1.0/24", field: ElemFieldType.destination), Service(null, 6, 443));
            task.RuleAction = 1;

            ModifyFirewallResult result = await writer.ModifyFirewall(task);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(result.GetRuleUids(), Is.EqualTo(new List<string> { "rule-1" }));
            }
        }

        [Test]
        public async Task FortiOs_DeletionKeepsTheUidsOfTheDeletedRules()
        {
            FirewallWriter writer = new(new FixedFirewallWriteDataSource(Context(FirewallVendors.kFortiOsManagement)),
                new SimulatedFirewallWriteClientFactory(new FirewallSimulation()));

            ModifyFirewallResult result = await writer.ModifyFirewall(Task(WfTaskType.rule_delete, Rule("42"), Rule("43")));

            using (Assert.EnterMultipleScope())
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(result.GetRuleUids(), Is.EqualTo(new List<string> { "42", "43" }));
            }
        }

        [Test]
        public void GetRuleUids_PrefersWrittenRulesOverDeletedOnesAndSkipsFailedCalls()
        {
            ModifyFirewallResult written = ModifyFirewallResult.Succeeded("",
            [
                Step(FirewallWriteOperation.HostCreate, true),
                Step(FirewallWriteOperation.RuleCreate, true, "new-1"),
                Step(FirewallWriteOperation.RuleModify, true, "changed-1", "new-1", " "),
                Step(FirewallWriteOperation.RuleDelete, true, "outdated-1")
            ]);
            ModifyFirewallResult deleted = ModifyFirewallResult.Succeeded("",
            [
                Step(FirewallWriteOperation.RuleDelete, true, "deleted-1"),
                Step(FirewallWriteOperation.RuleDelete, true, "deleted-2")
            ]);
            ModifyFirewallResult failed = ModifyFirewallResult.Failed("", new FirewallWriteError(FirewallWriteErrorKind.Rejected, ""),
            [
                Step(FirewallWriteOperation.RuleCreate, false, "never-1")
            ]);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(written.GetRuleUids(), Is.EqualTo(new List<string> { "new-1", "changed-1" }));
                Assert.That(deleted.GetRuleUids(), Is.EqualTo(new List<string> { "deleted-1", "deleted-2" }));
                Assert.That(failed.GetRuleUids(), Is.Empty);
                Assert.That(ModifyFirewallResult.Succeeded("Nothing to write.", []).GetRuleUids(), Is.Empty);
            }
        }

        [Test]
        public void IsRuleOperation_CoversTheRuleCallsOnly()
        {
            using (Assert.EnterMultipleScope())
            {
                Assert.That(FirewallWriteClient.IsRuleOperation(FirewallWriteOperation.RuleCreate), Is.True);
                Assert.That(FirewallWriteClient.IsRuleOperation(FirewallWriteOperation.RuleModify), Is.True);
                Assert.That(FirewallWriteClient.IsRuleOperation(FirewallWriteOperation.RuleDelete), Is.True);
                Assert.That(FirewallWriteClient.IsRuleOperation(FirewallWriteOperation.Publish), Is.False);
                Assert.That(FirewallWriteClient.IsRuleOperation(FirewallWriteOperation.GroupCreate), Is.False);
            }
        }
    }
}
