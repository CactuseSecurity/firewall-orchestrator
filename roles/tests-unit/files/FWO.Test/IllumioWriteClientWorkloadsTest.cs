using System.Net;
using System.Text.Json.Nodes;
using FWO.Basics;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Workflow;
using FWO.ExternalSystems.FirewallWrite;
using NUnit.Framework;
using RestSharp;

namespace FWO.Test
{
    /// <summary>
    /// The App label of an app on the workloads of an Illumio PCE, through the firewall writer against a simulated PCE: the
    /// label goes to exactly the workloads of the app servers (other labels stay), a workload carrying the App label of
    /// another app keeps it, app servers without workload are named, the label is created or renamed in place, and deleting
    /// it takes it from all workloads but keeps the label.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class IllumioWriteClientWorkloadsTest
    {
        private const string kOrg = "/orgs/1";
        private const string kLabelsPath = kOrg + "/labels";
        private const string kWorkloadsPath = kOrg + "/workloads";
        private const string kAppLabel = kLabelsPath + "/1";
        private const string kOtherAppLabel = kLabelsPath + "/2";
        private const string kOsLabel = kLabelsPath + "/5";

        /// <summary>A simulated PCE with labels and workloads, which records the calls.</summary>
        private sealed class Pce
        {
            public List<JsonObject> Labels { get; } = [];
            public List<JsonObject> Workloads { get; } = [];
            public FirewallSimulation Simulation { get; } = new();

            /// <summary>Answers of single calls that replace the simulated one, by method and path.</summary>
            public Dictionary<(Method, string), RestResponse> Overrides { get; } = [];

            public Pce()
            {
                Simulation.Handler = Answer;
            }

            public void AddLabel(string href, string key, string value) => Labels.Add(new JsonObject { ["href"] = href, ["key"] = key, ["value"] = value });

            public void AddWorkload(string id, string name, string address, bool deleted = false, params string[] labelHrefs) => Workloads.Add(new JsonObject
            {
                ["href"] = $"{kWorkloadsPath}/{id}",
                ["name"] = name,
                ["deleted"] = deleted,
                ["interfaces"] = new JsonArray(new JsonObject { ["name"] = "eth0", ["address"] = address }),
                ["labels"] = new JsonArray([.. labelHrefs.Select(href => (JsonNode)new JsonObject { ["href"] = href })])
            });

            private RestResponse Answer(RecordedFirewallRequest request)
            {
                if (Overrides.TryGetValue((request.Method, request.Resource), out RestResponse? overridden))
                {
                    return overridden;
                }
                return (request.Method, request.Resource) switch
                {
                    (Method.Get, kLabelsPath) => List(Labels.Where(label => (string?)label["key"] == Query(request, "key")
                        && ((string?)label["value"] ?? "").Contains(Query(request, "value"), StringComparison.Ordinal))),
                    (Method.Post, kLabelsPath) => FirewallWriteTestSupport.Response(HttpStatusCode.Created, $$$"""{"href":"{{{kLabelsPath}}}/60"}"""),
                    (Method.Get, kWorkloadsPath) => List(Workloads),
                    _ => FirewallWriteTestSupport.Response(HttpStatusCode.NoContent, "")
                };
            }

            private static RestResponse List(IEnumerable<JsonObject> objects) =>
                FirewallWriteTestSupport.Ok(new JsonArray([.. objects.Select(item => item.DeepClone())]).ToJsonString());

            private static string Query(RecordedFirewallRequest request, string name) => request.QueryParameters.GetValueOrDefault(name, "");
        }

        private static IpInterval Interval(string notation, string? end = null)
        {
            Assert.That(IpAddressSet.TryParseInterval(notation, end, out IpInterval interval), Is.True, notation);
            return interval;
        }

        /// <summary>The context of the App label task of app APP-1 (app servers 10.0.0.1, 10.1.0.0-10.1.0.255 and 10.2.0.1).</summary>
        private static FirewallWriteContext AppLabelContext(string? formerLabelName = null) =>
            FirewallWriteTestSupport.Context(FirewallVendors.kIllumioManagement) with
            {
                AppLabelKey = "app",
                LabelName = "app: APP-1",
                FormerLabelName = formerLabelName,
                ExtAppId = "APP-1",
                AppLabelAppServers = [Interval("10.0.0.1"), Interval("10.1.0.0", "10.1.0.255"), Interval("10.2.0.1")]
            };

        /// <summary>The PCE of the main case: App labels of APP-1 and APP-2, an OS label and five workloads.</summary>
        private static Pce PceWithWorkloads()
        {
            Pce pce = new();
            pce.AddLabel(kAppLabel, "app", "APP-1");
            pce.AddLabel(kOtherAppLabel, "app", "APP-2");
            pce.AddLabel(kOsLabel, "os", "Linux");
            pce.AddWorkload("w1", "web-1", "10.0.0.1", false, kOsLabel);
            pce.AddWorkload("w2", "web-2", "10.1.0.7", false, kAppLabel);
            pce.AddWorkload("w3", "old-3", "10.9.9.9", false, kAppLabel, kOsLabel);
            pce.AddWorkload("w4", "shared-4", "10.1.0.8", false, kOtherAppLabel);
            pce.AddWorkload("w5", "gone-5", "10.0.0.1", true);
            return pce;
        }

        private static Task<ModifyFirewallResult> Write(Pce pce, FirewallWriteContext context, WfTaskType taskType = WfTaskType.group_create) =>
            new FirewallWriter(new FixedFirewallWriteDataSource(context), new SimulatedFirewallWriteClientFactory(pce.Simulation))
                .ModifyFirewall(FirewallWriteTestSupport.Task(taskType));

        private static List<RecordedFirewallRequest> Writes(Pce pce) => [.. pce.Simulation.Requests.Where(request => request.Method != Method.Get)];

        /// <summary>The label hrefs a workload write sets.</summary>
        private static List<string> LabelsOf(RecordedFirewallRequest write) =>
            [.. JsonNode.Parse(write.Body!)!["labels"]!.AsArray().Select(label => label!["href"]!.GetValue<string>())];

        private static FirewallStepResult LabelStep(ModifyFirewallResult result) =>
            result.Steps.Single(step => step.Operation is FirewallWriteOperation.LabelWrite or FirewallWriteOperation.LabelDelete);

        [Test]
        public async Task AppLabel_IsOnExactlyTheWorkloadsOfTheAppServers_AndOtherLabelsStay()
        {
            Pce pce = PceWithWorkloads();
            ModifyFirewallResult result = await Write(pce, AppLabelContext());

            List<RecordedFirewallRequest> writes = Writes(pce);
            string message = LabelStep(result).Message;
            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(writes.Select(write => (write.Method, write.Resource)), Is.EqualTo(new List<(Method, string)>
                {
                    (Method.Put, kWorkloadsPath + "/w1"),
                    (Method.Put, kWorkloadsPath + "/w3")
                }));
                Assert.That(LabelsOf(writes[0]), Is.EqualTo(new List<string> { kOsLabel, kAppLabel }));
                Assert.That(LabelsOf(writes[1]), Is.EqualTo(new List<string> { kOsLabel }));
                Assert.That(message, Does.Contain("Assigned the App label to 1 workloads and took it from 1 workloads."));
                Assert.That(message, Does.Contain("The workloads 'shared-4' carry another label of the key and keep it"));
                Assert.That(message, Does.Contain("No workload has the addresses of the app servers '10.2.0.1/32'; FWO creates no workloads."));
                Assert.That(pce.Simulation.Requests.Exists(request => request.Resource == kOrg + "/sec_policy"), Is.False, "workload labels have no draft");
            });
        }

        [Test]
        public async Task RepeatedRequest_WritesNothing()
        {
            Pce pce = new();
            pce.AddLabel(kAppLabel, "app", "APP-1");
            pce.AddWorkload("w1", "web-1", "10.0.0.1", false, kAppLabel);
            pce.AddWorkload("w2", "web-2", "10.1.0.7", false, kOsLabel, kAppLabel);
            pce.AddWorkload("w3", "db-3", "10.2.0.1", false, kAppLabel);
            ModifyFirewallResult result = await Write(pce, AppLabelContext());

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(Writes(pce), Is.Empty);
                Assert.That(LabelStep(result).Message, Is.EqualTo($"{FirewallWriteClient.kAlreadyPresentNote} No workload changes."));
            });
        }

        [Test]
        public async Task MissingAppLabel_IsCreatedAsFwosAndAssigned()
        {
            Pce pce = new();
            pce.AddWorkload("w1", "web-1", "10.0.0.1");
            ModifyFirewallResult result = await Write(pce, AppLabelContext());

            List<RecordedFirewallRequest> writes = Writes(pce);
            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(writes.Select(write => write.Resource), Is.EqualTo(new List<string> { kLabelsPath, kWorkloadsPath + "/w1" }));
                Assert.That(JsonNode.Parse(writes[0].Body!)!.ToJsonString(),
                    Is.EqualTo("""{"key":"app","value":"APP-1","external_data_set":"FWO","external_data_reference":"app: APP-1"}"""));
                Assert.That(LabelsOf(writes[1]), Is.EqualTo(new List<string> { kLabelsPath + "/60" }));
                Assert.That(LabelStep(result).Message, Does.StartWith("Created the App label 'app: APP-1'."));
            });
        }

        /// <summary>The label of a former value is renamed in place, so that the rule set it scopes and its workloads keep it.</summary>
        [Test]
        public async Task FormerAppLabel_IsRenamedInPlace()
        {
            Pce pce = new();
            pce.AddLabel(kLabelsPath + "/3", "app", "OLD-1");
            pce.AddWorkload("w1", "web-1", "10.0.0.1", false, kLabelsPath + "/3");
            ModifyFirewallResult result = await Write(pce, AppLabelContext("app: OLD-1"), WfTaskType.group_modify);

            List<RecordedFirewallRequest> writes = Writes(pce);
            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(writes.Select(write => (write.Method, write.Resource)), Is.EqualTo(new List<(Method, string)> { (Method.Put, kLabelsPath + "/3") }));
                Assert.That(writes[0].Body, Is.EqualTo("""{"value":"APP-1"}"""));
                Assert.That(LabelStep(result).Message, Does.StartWith("Renamed the App label from 'OLD-1'."));
            });
        }

        [Test]
        public async Task FailedRename_FailsTheStep()
        {
            Pce pce = new();
            pce.AddLabel(kLabelsPath + "/3", "app", "OLD-1");
            pce.Overrides[(Method.Put, kLabelsPath + "/3")] = FirewallWriteTestSupport.Response(HttpStatusCode.NotAcceptable, """[{"token":"label_in_use"}]""");
            ModifyFirewallResult result = await Write(pce, AppLabelContext("app: OLD-1"), WfTaskType.group_modify);

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.False);
                Assert.That(LabelStep(result).Message, Does.StartWith("Renaming the App label 'OLD-1' to 'APP-1' failed."));
                Assert.That(pce.Simulation.Requests.Exists(request => request.Resource == kWorkloadsPath), Is.False);
            });
        }

        /// <summary>Deleting the App label of a deactivated app takes it from all workloads; the label stays, as it scopes the rule set.</summary>
        [Test]
        public async Task DeleteTask_TakesTheLabelFromAllWorkloadsAndKeepsIt()
        {
            Pce pce = PceWithWorkloads();
            ModifyFirewallResult result = await Write(pce, AppLabelContext() with { AppLabelAppServers = [] }, WfTaskType.group_delete);

            List<RecordedFirewallRequest> writes = Writes(pce);
            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(writes.Select(write => (write.Method, write.Resource)), Is.EqualTo(new List<(Method, string)>
                {
                    (Method.Put, kWorkloadsPath + "/w2"),
                    (Method.Put, kWorkloadsPath + "/w3")
                }));
                Assert.That(LabelsOf(writes[0]), Is.Empty);
                Assert.That(LabelsOf(writes[1]), Is.EqualTo(new List<string> { kOsLabel }));
                Assert.That(LabelStep(result).Message, Does.Contain("took it from 2 workloads").And.Contain("The label stays"));
            });
        }

        [Test]
        public async Task DeleteTask_OfAMissingLabel_ChangesNothing()
        {
            Pce pce = new();
            pce.AddWorkload("w1", "web-1", "10.0.0.1");
            ModifyFirewallResult result = await Write(pce, AppLabelContext() with { AppLabelAppServers = [] }, WfTaskType.group_delete);

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(Writes(pce), Is.Empty);
                Assert.That(pce.Simulation.Requests.Exists(request => request.Resource == kWorkloadsPath), Is.False);
                Assert.That(LabelStep(result).Message, Does.Contain("does not exist"));
            });
        }

        /// <summary>Workload labels have no draft: a failed write fails the step and says that the earlier ones stay.</summary>
        [Test]
        public async Task FailedWorkloadWrite_FailsTheStepAndNamesWhatStays()
        {
            Pce pce = PceWithWorkloads();
            pce.Overrides[(Method.Put, kWorkloadsPath + "/w3")] = FirewallWriteTestSupport.Response(HttpStatusCode.NotAcceptable, """[{"token":"invalid_label"}]""");
            ModifyFirewallResult result = await Write(pce, AppLabelContext());

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.False);
                Assert.That(LabelStep(result).Message, Does.StartWith("Writing the labels of the workload 'old-3' failed; the 1 workloads written before keep their change"));
                Assert.That(Writes(pce).Select(write => write.Resource), Is.EqualTo(new List<string> { kWorkloadsPath + "/w1", kWorkloadsPath + "/w3" }));
            });
        }

        /// <summary>A workload href the PCE names outside the org is never written to.</summary>
        [TestCase("/orgs/2/workloads/w9")]
        [TestCase("/orgs/1/workloads/../labels/1")]
        [TestCase("/orgs/1/workloads/")]
        public async Task WorkloadOutsideTheOrg_IsNotWritten(string href)
        {
            Pce pce = PceWithWorkloads();
            pce.Workloads[0]["href"] = href;
            ModifyFirewallResult result = await Write(pce, AppLabelContext());

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.False);
                Assert.That(result.Error?.Kind, Is.EqualTo(FirewallWriteErrorKind.FirewallError));
                Assert.That(Writes(pce).Exists(request => request.Method == Method.Put), Is.False);
            });
        }

        /// <summary>Many workloads of the app servers that carry other App labels are named up to ten.</summary>
        [Test]
        public async Task ManyWorkloadsOfOtherApps_AreNamedUpToTen()
        {
            Pce pce = new();
            pce.AddLabel(kAppLabel, "app", "APP-1");
            pce.AddLabel(kOtherAppLabel, "app", "APP-2");
            for (int index = 0; index < 12; index++)
            {
                pce.AddWorkload($"w{index}", $"web-{index}", $"10.1.0.{index}", false, kOtherAppLabel);
            }
            ModifyFirewallResult result = await Write(pce, AppLabelContext());

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(Writes(pce), Is.Empty);
                Assert.That(LabelStep(result).Message, Does.Contain("'web-9' and 2 more carry another label"));
            });
        }

        /// <summary>
        /// If the label of the former value still exists besides the current label (a rename failed before the label was
        /// created for the rule set), the workloads move from it: the app servers get the current label, all lose the former.
        /// </summary>
        [Test]
        public async Task FormerLabelBesideTheCurrentOne_IsReplacedOnTheWorkloads()
        {
            Pce pce = new();
            pce.AddLabel(kAppLabel, "app", "APP-1");
            pce.AddLabel(kLabelsPath + "/3", "app", "OLD-1");
            pce.AddWorkload("w1", "web-1", "10.0.0.1", false, kLabelsPath + "/3", kOsLabel);
            pce.AddWorkload("w2", "old-2", "10.9.9.9", false, kLabelsPath + "/3");
            ModifyFirewallResult result = await Write(pce, AppLabelContext("app: OLD-1"), WfTaskType.group_modify);

            List<RecordedFirewallRequest> writes = Writes(pce);
            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(writes.Select(write => (write.Method, write.Resource)), Is.EqualTo(new List<(Method, string)>
                {
                    (Method.Put, kWorkloadsPath + "/w1"),
                    (Method.Put, kWorkloadsPath + "/w2")
                }));
                Assert.That(LabelsOf(writes[0]), Is.EqualTo(new List<string> { kOsLabel, kAppLabel }));
                Assert.That(LabelsOf(writes[1]), Is.Empty);
                Assert.That(LabelStep(result).Message, Does.Contain("Assigned the App label to 1 workloads and took it from 1 workloads.").And.Not.Contain("another label"));
            });
        }

        /// <summary>A failed read of the workloads fails the step before anything is written.</summary>
        [Test]
        public async Task FailedWorkloadRead_FailsTheStepWithoutWrites()
        {
            Pce pce = PceWithWorkloads();
            pce.Overrides[(Method.Get, kWorkloadsPath)] = FirewallWriteTestSupport.Response(HttpStatusCode.InternalServerError, "[]");
            ModifyFirewallResult result = await Write(pce, AppLabelContext());

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.False);
                Assert.That(Writes(pce), Is.Empty);
            });
        }

        /// <summary>The planner gives the App label write the app server addresses and the deletion an empty list, which the writer tells apart from IP lists.</summary>
        [Test]
        public void AppLabelSteps_NameTheAppServers()
        {
            FirewallWriteStep write = LabelStepPlanner.Plan(FirewallWriteTestSupport.Task(WfTaskType.group_create), AppLabelContext()).Single();
            FirewallWriteStep delete = LabelStepPlanner.Plan(FirewallWriteTestSupport.Task(WfTaskType.group_delete), AppLabelContext() with { AppLabelAppServers = [] }).Single();
            FirewallWriteContext checkPoint = FirewallWriteTestSupport.Context(FirewallVendors.kCheckPointR8x) with { LabelName = "app: APP-1", AppLabelAppServers = [] };

            Assert.Multiple(() =>
            {
                Assert.That(write.AssetAddresses, Is.EqualTo(new List<string> { "10.0.0.1/32", "10.1.0.0/24", "10.2.0.1/32" }));
                Assert.That(delete.Operation, Is.EqualTo(FirewallWriteOperation.LabelDelete));
                Assert.That(delete.AssetAddresses, Is.Empty);
                Assert.That(() => LabelStepPlanner.Plan(FirewallWriteTestSupport.Task(WfTaskType.group_create), checkPoint),
                    Throws.TypeOf<FirewallWriteException>().With.Message.Contains("cannot be assigned"));
            });
        }
    }
}
