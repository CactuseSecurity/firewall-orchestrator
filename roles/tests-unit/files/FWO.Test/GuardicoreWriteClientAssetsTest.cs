using FWO.Basics;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Workflow;
using FWO.ExternalSystems.FirewallWrite;
using NUnit.Framework;
using RestSharp;
using System.Text.Json.Nodes;

namespace FWO.Test
{
    /// <summary>
    /// Writing the App label of an app to Guardicore: it is assigned statically to exactly the assets with an address among
    /// the app servers of the app, which the client reads from the paged asset list, and holds no IP criteria; a plain group
    /// task cannot write a label of the App key.
    /// </summary>
    [TestFixture]
    internal class GuardicoreWriteClientAssetsTest
    {
        private const string kAuthenticatePath = "/api/v3.0/authenticate";
        private const string kLabelsPath = "/api/v4.0/labels";
        private const string kBulkPath = "/api/v4.0/labels/bulk";
        private const string kAssetsPath = "/api/v4.0/assets";
        private const string kNoLabels = """{"objects":[]}""";
        private const string kAppLabelName = "App: APP-1";

        private static readonly List<string> kAppServerAssets = ["a-1", "a-2"];
        private static readonly List<string> kOnlyStartAtAndMaxResults = ["max_results", "start_at"];
        private static readonly List<string> kAssetPageStarts = ["0", "2"];

        /// <summary>
        /// Assets: a-1 on an app server, a-2 (switched off) with one of two addresses in the app server range, a-3 elsewhere,
        /// a-4 deleted with the address of an app server, which Centra still lists.
        /// </summary>
        private static readonly JsonArray Assets =
        [
            Asset("a-1", "srv-1", "on", "10.0.0.1"),
            Asset("a-2", "srv-2", "off", "192.0.2.9", "10.1.0.5"),
            Asset("a-3", "other", "on", "10.9.9.9"),
            Asset("a-4", "old-srv-1", "deleted", "10.0.0.1")
        ];

        private static JsonObject Asset(string id, string name, string status, params string[] addresses)
        {
            JsonArray nics = [new JsonObject { ["ip_addresses"] = new JsonArray([.. addresses.Select(address => (JsonNode)JsonValue.Create(address))]) }];
            return new JsonObject { ["id"] = id, ["name"] = name, ["status"] = status, ["nics"] = nics };
        }

        private static IpInterval Interval(string notation, string? end = null)
        {
            Assert.That(IpAddressSet.TryParseInterval(notation, end, out IpInterval interval), Is.True, notation);
            return interval;
        }

        private static List<IpInterval> AppServers() => [Interval("10.0.0.1"), Interval("10.1.0.0", "10.1.0.255")];

        /// <summary>The context of the App label task of app APP-1, as the data source loads it.</summary>
        private static FirewallWriteContext AppLabelContext() =>
            FirewallWriteTestSupport.Context(FirewallVendors.kGuardicoreManagement) with
            {
                AppLabelKey = "App",
                LabelName = kAppLabelName,
                ExtAppId = "APP-1",
                AppLabelAppServers = AppServers()
            };

        private static string LabelList(JsonArray dynamicCriteria, JsonArray staticCriteria)
        {
            JsonObject label = new() { ["id"] = "lab-1", ["key"] = "App", ["value"] = "APP-1", ["dynamic_criteria"] = dynamicCriteria, ["static_criteria"] = staticCriteria };
            JsonArray objects = [label];
            return new JsonObject { ["objects"] = objects }.ToJsonString();
        }

        private static JsonObject Assignment(string assetId) => new() { ["field"] = "id", ["op"] = "EQUALS", ["argument"] = assetId };

        /// <summary>A Guardicore with the given labels whose asset list answers pages of two assets.</summary>
        private static FirewallSimulation Simulation(string labels)
        {
            FirewallSimulation simulation = new();
            simulation.Handler = request => request.Resource switch
            {
                kAuthenticatePath => FirewallWriteTestSupport.Ok("""{"access_token":"tok"}"""),
                kLabelsPath => FirewallWriteTestSupport.Ok(labels),
                kBulkPath => FirewallWriteTestSupport.Ok("""{"succeeded":["lab-1"],"failed":[]}"""),
                kAssetsPath => FirewallWriteTestSupport.Ok(AssetPage(request)),
                _ => FirewallWriteTestSupport.Ok("{}")
            };
            return simulation;
        }

        private static string AssetPage(RecordedFirewallRequest request)
        {
            int start = int.Parse(request.QueryParameters.GetValueOrDefault("start_at") ?? "0");
            JsonArray page = [.. Assets.Skip(start).Take(2).Select(asset => asset?.DeepClone())];
            return new JsonObject { ["objects"] = page, ["total_count"] = Assets.Count }.ToJsonString();
        }

        private static Task<ModifyFirewallResult> Write(FirewallSimulation simulation, FirewallWriteContext context, WfTaskType taskType = WfTaskType.group_create) =>
            new FirewallWriter(new FixedFirewallWriteDataSource(context), new SimulatedFirewallWriteClientFactory(simulation))
                .ModifyFirewall(FirewallWriteTestSupport.Task(taskType));

        private static JsonArray CriteriaOf(RecordedFirewallRequest bulk) => JsonNode.Parse(bulk.Body!)![0]!["criteria"]!.AsArray();

        [Test]
        public async Task AppLabel_IsCreatedAssignedToTheAssetsOfTheAppServers()
        {
            FirewallSimulation simulation = Simulation(kNoLabels);

            ModifyFirewallResult result = await Write(simulation, AppLabelContext());

            RecordedFirewallRequest bulk = simulation.Requests.Single(request => request.Resource == kBulkPath);
            List<RecordedFirewallRequest> assetPages = [.. simulation.Requests.Where(request => request.Resource == kAssetsPath)];
            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(bulk.QueryParameters, Is.Empty, "a missing label is created, not overridden");
                Assert.That(bulk.BodyAsBytes, Is.True, "sent without a charset parameter");
                Assert.That(CriteriaOf(bulk).Select(criterion => criterion!["field"]!.GetValue<string>()), Is.All.EqualTo("id"), "no IP criteria");
                Assert.That(CriteriaOf(bulk).Select(criterion => criterion!["argument"]!.GetValue<string>()), Is.EqualTo(kAppServerAssets),
                    "the switched-off asset a-2 is assigned, the deleted asset a-4 on an app server address is not");
                Assert.That(assetPages.Select(page => page.QueryParameters["start_at"]), Is.EqualTo(kAssetPageStarts), "paged until the total");
                Assert.That(assetPages[0].QueryParameters.Keys.Order(), Is.EqualTo(kOnlyStartAtAndMaxResults));
                Assert.That(result.Steps.Single(step => step.Operation == FirewallWriteOperation.LabelWrite).Message, Does.Contain("2 assets"));
            });
        }

        [Test]
        public async Task AppLabel_AssignedToExactlyTheAssets_IsNotWrittenAgain()
        {
            FirewallSimulation simulation = Simulation(LabelList([], [Assignment("a-2"), Assignment("a-1")]));

            ModifyFirewallResult result = await Write(simulation, AppLabelContext());

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(simulation.Requests.Exists(request => request.Resource == kBulkPath), Is.False);
                Assert.That(result.Steps.Single(step => step.Operation == FirewallWriteOperation.LabelWrite).Message, Does.StartWith(FirewallWriteClient.kAlreadyPresentNote));
            });
        }

        [Test]
        public async Task AppLabel_LosesItsIpCriteriaAndOtherAssignments_KeepsCriteriaFwoDoesNotManage()
        {
            JsonObject ipCriterion = new() { ["field"] = "numeric_ip_addresses", ["op"] = "SUBNET", ["argument"] = "10.0.0.0/8" };
            JsonObject nameCriterion = new() { ["id"] = "c-9", ["field"] = "name", ["op"] = "CONTAINS", ["argument"] = "srv", ["read_only"] = false };
            FirewallSimulation simulation = Simulation(LabelList([ipCriterion, nameCriterion], [Assignment("a-1"), Assignment("a-old")]));

            ModifyFirewallResult result = await Write(simulation, AppLabelContext());

            RecordedFirewallRequest bulk = simulation.Requests.Single(request => request.Resource == kBulkPath);
            List<string> written = [.. CriteriaOf(bulk).Select(criterion => $"{criterion!["field"]} {criterion["argument"]}")];
            List<string> expected = ["name srv", "id a-1", "id a-2"];
            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(bulk.QueryParameters["override"], Is.EqualTo("true"));
                Assert.That(bulk.QueryParameters["append"], Is.EqualTo("false"));
                Assert.That(written, Is.EqualTo(expected));
                Assert.That(CriteriaOf(bulk)[0]!.AsObject().ContainsKey("id"), Is.False, "ids set by Guardicore are not written back");
            });
        }

        [Test]
        public async Task FailedAssetList_FailsTheTaskWithoutWriting()
        {
            FirewallSimulation simulation = Simulation(kNoLabels);
            Func<RecordedFirewallRequest, RestResponse> answer = simulation.Handler;
            simulation.Handler = request => request.Resource == kAssetsPath
                ? FirewallWriteTestSupport.Response(System.Net.HttpStatusCode.Forbidden, """{"error":"forbidden"}""")
                : answer(request);

            ModifyFirewallResult result = await Write(simulation, AppLabelContext());

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.False);
                Assert.That(simulation.Requests.Exists(request => request.Resource == kBulkPath), Is.False);
            });
        }

        [Test]
        public async Task AppLabelDelete_DeletesTheLabelValue()
        {
            FirewallSimulation simulation = Simulation(LabelList([], [Assignment("a-1")]));

            ModifyFirewallResult result = await Write(simulation, AppLabelContext(), WfTaskType.group_delete);

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(simulation.Requests.Exists(request => request.Method == Method.Delete && request.Resource == kLabelsPath + "/lab-1"), Is.True);
            });
        }

        [Test]
        public void AppLabel_IsPlannedWithTheAppServersAndWithoutCriteria()
        {
            List<FirewallWriteStep> steps = LabelStepPlanner.Plan(FirewallWriteTestSupport.Task(WfTaskType.group_modify), AppLabelContext() with { FormerLabelName = "App: Old (APP-1)" });

            FirewallWriteStep step = steps.Single();
            List<string> appServers = ["10.0.0.1/32", "10.1.0.0/24"];
            Assert.Multiple(() =>
            {
                Assert.That(step.TargetName, Is.EqualTo(kAppLabelName));
                Assert.That(step.AssetAddresses, Is.EqualTo(appServers));
                Assert.That(step.FormerLabelValue, Is.EqualTo("Old (APP-1)"));
                Assert.That(step.Values[FirewallWritePlaceholders.LabelCriteria].Value, Is.EqualTo("[]"));
                Assert.That(() => LabelStepPlanner.Plan(FirewallWriteTestSupport.Task(WfTaskType.access), AppLabelContext()),
                    Throws.TypeOf<FirewallWriteException>().With.Property(nameof(FirewallWriteException.Error)).With.Property(nameof(FirewallWriteError.Kind)).EqualTo(FirewallWriteErrorKind.Unsupported));
                Assert.That(() => LabelStepPlanner.Plan(FirewallWriteTestSupport.Task(WfTaskType.group_create), AppLabelContext() with { LabelName = null }),
                    Throws.TypeOf<FirewallWriteException>().With.Property(nameof(FirewallWriteException.Error)).With.Property(nameof(FirewallWriteError.Kind)).EqualTo(FirewallWriteErrorKind.InvalidTaskData));
            });
        }

        [Test]
        public async Task AppLabel_WithCompoundCriteria_IsNotWritten()
        {
            JsonObject compound = new() { ["id"] = "c-9", ["compound_criteria"] = new JsonArray(new JsonObject { ["field"] = "name", ["op"] = "STARTSWITH", ["argument"] = "srv" }) };
            FirewallSimulation simulation = Simulation(LabelList([compound], [Assignment("a-1")]));

            ModifyFirewallResult result = await Write(simulation, AppLabelContext());

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.False);
                Assert.That(result.Error?.Kind, Is.EqualTo(FirewallWriteErrorKind.Unsupported));
                Assert.That(simulation.Requests.Exists(request => request.Resource == kBulkPath), Is.False);
            });
        }

        /// <summary>
        /// An App label of the former value with compound criteria fails the step before the rename if its assets would have
        /// to be rewritten, and is only renamed if it already has exactly the assets of the app servers.
        /// </summary>
        [Test]
        public async Task RenamedAppLabel_WithCompoundCriteria_IsOnlyRenamedIfNoWriteFollows()
        {
            FirewallSimulation needingWrite = SimulationWithCompoundFormerLabel([Assignment("a-1")]);
            FirewallSimulation renameOnly = SimulationWithCompoundFormerLabel([Assignment("a-1"), Assignment("a-2")]);
            FirewallWriteContext context = AppLabelContext() with { FormerLabelName = "App: Old (APP-1)" };

            ModifyFirewallResult failed = await Write(needingWrite, context, WfTaskType.group_modify);
            ModifyFirewallResult renamed = await Write(renameOnly, context, WfTaskType.group_modify);

            Assert.Multiple(() =>
            {
                Assert.That(failed.Success, Is.False);
                Assert.That(failed.Error?.Kind, Is.EqualTo(FirewallWriteErrorKind.Unsupported));
                Assert.That(needingWrite.Requests.Exists(request => request.Method != Method.Get && request.Resource != kAuthenticatePath), Is.False,
                    "neither renamed nor written");
                Assert.That(renamed.Success, Is.True, renamed.Message);
                Assert.That(renameOnly.Requests.Count(request => request.Method == Method.Put), Is.EqualTo(1), "renamed");
                Assert.That(renameOnly.Requests.Exists(request => request.Resource == kBulkPath), Is.False);
            });
        }

        /// <summary>A Guardicore that has the App label only under its former value "Old (APP-1)", with compound criteria.</summary>
        private static FirewallSimulation SimulationWithCompoundFormerLabel(JsonArray assignments)
        {
            JsonObject compound = new() { ["id"] = "c-9", ["compound_criteria"] = new JsonArray(new JsonObject { ["field"] = "name", ["op"] = "STARTSWITH", ["argument"] = "srv" }) };
            JsonObject label = JsonNode.Parse(LabelList([compound], assignments))!["objects"]![0]!.AsObject();
            label["value"] = "Old (APP-1)";
            JsonArray objects = [label.DeepClone()];
            string formerLabel = new JsonObject { ["objects"] = objects }.ToJsonString();
            FirewallSimulation simulation = Simulation(kNoLabels);
            Func<RecordedFirewallRequest, RestResponse> answer = simulation.Handler;
            simulation.Handler = request => request.Resource == kLabelsPath && request.QueryParameters["value"] == "Old (APP-1)"
                ? FirewallWriteTestSupport.Ok(formerLabel)
                : answer(request);
            return simulation;
        }

        /// <summary>An App label read with fewer criteria than Guardicore counts is not written, as the override would delete the others.</summary>
        [Test]
        public async Task AppLabel_ReadWithoutAllItsCriteria_IsNotWritten()
        {
            JsonObject label = JsonNode.Parse(LabelList([], [Assignment("a-1")]))!["objects"]![0]!.AsObject();
            label["static_criteria_counter"] = 400;
            JsonArray objects = [label.DeepClone()];
            FirewallSimulation simulation = Simulation(new JsonObject { ["objects"] = objects }.ToJsonString());

            ModifyFirewallResult result = await Write(simulation, AppLabelContext());

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.False);
                Assert.That(result.Error?.Kind, Is.EqualTo(FirewallWriteErrorKind.Unsupported));
                Assert.That(result.IsRetryable, Is.False, "a later attempt reads the same criteria");
                Assert.That(result.Message, Does.Contain("1 of 400 static_criteria"));
                Assert.That(simulation.Requests.Exists(request => request.Resource == kBulkPath), Is.False);
            });
        }

        /// <summary>
        /// A plain group task cannot write a label of the App key with IP criteria: App labels are assigned to the assets of
        /// the app servers of their app only, by the App label task, whose app the data source checks.
        /// </summary>
        [Test]
        public void PlainGroupTask_OfTheAppKey_IsInvalidTaskData()
        {
            WfImplElement member = FirewallWriteTestSupport.Network("10.0.0.1", "10.0.0.1");
            member.GroupName = "App: APP-2";
            FirewallWriteContext context = FirewallWriteTestSupport.Context(FirewallVendors.kGuardicoreManagement) with { AppLabelKey = "App" };

            Assert.Multiple(() =>
            {
                Assert.That(() => LabelStepPlanner.Plan(FirewallWriteTestSupport.Task(WfTaskType.group_create, member), context),
                    Throws.TypeOf<FirewallWriteException>().With.Property(nameof(FirewallWriteException.Error)).With.Property(nameof(FirewallWriteError.Kind)).EqualTo(FirewallWriteErrorKind.InvalidTaskData));
                Assert.That(LabelStepPlanner.Plan(FirewallWriteTestSupport.Task(WfTaskType.group_create, member), context with { AppLabelKey = "Owner" }),
                    Has.Count.EqualTo(1), "a label of another key is written");
            });
        }
    }
}
