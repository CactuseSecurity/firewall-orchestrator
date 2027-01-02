using System.Reflection;
using System.Text.Json.Nodes;
using FWO.Basics;
using FWO.Data;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Labelling;
using FWO.Data.Modelling;
using FWO.Data.Workflow;
using FWO.ExternalSystems.FirewallWrite;
using FWO.Services;
using FWO.Services.Modelling;
using FWO.Services.Workflow;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Runs the whole Illumio provisioning chain with the real code and simulated APIs: modelled connection → variance
    /// analysis → request tasks → "Create implementation tasks" → firewall write (with the real data source) against a
    /// simulated PCE → re-import of its active policy into the next variance analysis. It guards the hand-over between the
    /// steps and the policy states of the PCE: FWO provisions only what it wrote, reverts its draft changes when a task
    /// fails, and the re-import of the active policy shows the connection in sync.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class IllumioProvisioningChainTest
    {
        private const int kManagementId = GuardicoreVarianceTestApiConn.kManagementId;
        private const int kGatewayId = 1;
        private const long kTicketId = 3;
        private const int kOpenStateId = 4;
        private const int kCompletedStateId = 10;
        private const string kAppId = "APP-4711";
        private const string kAppLabelKey = IllumioWriteDefaults.kAppLabelKey;
        private const string kMarker = "FWOC1";
        private const string kAppRoleName = "AR504711-002";
        private const string kRecognitionOption =
            "{\"nwRegardIp\":true,\"nwRegardName\":false,\"nwRegardGroupName\":false,\"nwResolveGroup\":false,\"nwSeparateGroupAnalysis\":true," +
            "\"svcRegardPortAndProt\":true,\"svcRegardName\":false,\"svcRegardGroupName\":false,\"svcResolveGroup\":true,\"svcSplitPortRanges\":false}";

        private static readonly List<string> kTaskTypes =
        [
            nameof(WfTaskType.access), nameof(WfTaskType.rule_modify), nameof(WfTaskType.rule_delete),
            nameof(WfTaskType.group_create), nameof(WfTaskType.group_modify), nameof(WfTaskType.group_delete),
            nameof(WfTaskType.object_create), nameof(WfTaskType.object_modify)
        ];
        private static readonly List<string> kRuleTaskTypes = [nameof(WfTaskType.access), nameof(WfTaskType.rule_modify), nameof(WfTaskType.rule_delete)];

        private static readonly FwoOwner Application = new() { Id = 1, Name = "App1", ExtAppId = kAppId };
        private static readonly ExtStateTestApiConn ExtStateApiConnection = new();
        private static readonly ModellingAppRole AppRole = new()
        {
            Id = 2,
            Name = kAppRoleName,
            IdString = kAppRoleName,
            AppId = Application.Id,
            AppServers = [new() { Content = GuardicoreVarianceTestApiConn.AppServer3 }]
        };

        private static ModellingService Service(int id, string name, int protoId, int port) => new() { Id = id, Name = name, ProtoId = protoId, Port = port, PortEnd = port };

        /// <summary>AppRole → app server range with TCP 443, UDP 53 and a service group with TCP 8443.</summary>
        private static ModellingConnection Connection() => new()
        {
            Id = 1,
            AppId = Application.Id,
            App = Application,
            Name = "Conn1",
            SourceAppRoles = [new() { Content = AppRole }],
            DestinationAppServers = [new() { Content = GuardicoreVarianceTestApiConn.AppServerRange }],
            Services = [new() { Content = Service(1, "https", 6, 443) }, new() { Content = Service(2, "dns", 17, 53) }],
            ServiceGroups = [new() { Content = new ModellingServiceGroup { Id = 7, Name = "Admin", AppId = Application.Id, Services = [new() { Content = Service(3, "admin", 6, 8443) }] } }]
        };

        /// <summary>The PCE, the FWO side of the workflow and firewall write, and the ids handed out so far.</summary>
        private sealed class Chain
        {
            private long nextReqTaskId = 1;
            private long nextImplTaskId = 1;

            public SimulatedIllumio Pce { get; } = new();
            public InMemoryDeviceSpecificSettingsApiConnection Api { get; } = new();
            public Management Management { get; }
            public Device Gateway { get; }

            /// <summary>Label modelling mode the firewall write checks the rules against; app-bound side unless a test sets another.</summary>
            public LabelModellingMode LabelModellingMode { get; init; } = LabelModellingMode.AppBoundSide;

            /// <summary>The owner requesting the connections, a copy of the application.</summary>
            public FwoOwner Owner { get; } = new(Application);

            /// <summary>Whether the firewall write may delete objects.</summary>
            public bool DeleteObjects { get; init; }

            public Chain()
            {
                Management = new()
                {
                    Id = kManagementId,
                    Name = "Illumio",
                    Hostname = "pce.example.test",
                    Port = 8443,
                    ConfigPath = "1",
                    DeviceType = new DeviceType { Id = FirewallVendors.kIllumioManagement, Name = "Illumio PCE" },
                    ExportCredential = new Credential { Name = "export", ImportUser = "api_key", Secret = "secret" }
                };
                Gateway = new Device { Id = kGatewayId, Name = "Illumio policy", Management = Management };
                Management.Devices = [Gateway];
                Api.Managements.Add(Management);
                Api.AddNode(1, DeviceSpecificScopeType.Global, "global");
                Api.AddNode(2, DeviceSpecificScopeType.DeviceType, FirewallVendors.kIllumioManagement.ToString(), 1);
                Api.AddNode(3, DeviceSpecificScopeType.Management, kManagementId.ToString(), 2);
                Api.AddNode(4, DeviceSpecificScopeType.Gateway, kGatewayId.ToString(), 3);
                Api.SetValue(1, DeviceSpecificSettingKeys.AutoPlanImplementationForRules, true);
                Api.Owners.Add(Owner);
                Api.AppServersByOwner[Owner.Id] =
                    [GuardicoreVarianceTestApiConn.AppServer1, GuardicoreVarianceTestApiConn.AppServerRange, GuardicoreVarianceTestApiConn.AppServer3];
            }

            /// <summary>
            /// Requests the connections as modelling does (with the active policy of the PCE imported, unless told otherwise),
            /// creates the implementation tasks and writes them in the order of the request tasks.
            /// </summary>
            public async Task<ChainRun> Run(List<ModellingConnection> connections, bool reimport = true)
            {
                Api.SetValue(1, FirewallWriteSettingKeys.DeleteObjects, DeleteObjects);
                List<WfReqTask> requested = await Request(connections, reimport);
                WfTicket ticket = new() { Id = kTicketId, Tasks = requested };
                Api.Connections.RemoveAll(stored => connections.Exists(connection => connection.Id == stored.Id));
                Api.Connections.AddRange(connections);
                foreach (WfReqTask reqTask in requested)
                {
                    reqTask.Id = nextReqTaskId++;
                    reqTask.TicketId = kTicketId;
                    reqTask.StateId = kOpenStateId;
                    Api.RequestTaskAdditionalInfo[reqTask.Id] = reqTask.AdditionalInfo ?? "{}";
                    Api.RequestTaskOwners[reqTask.Id] = [.. reqTask.Owners.Select(owner => owner.Owner.Id)];
                }
                await Handler().CreateMissingImplTasksForTicket(ticket);
                List<(WfImplTask Task, ModifyFirewallResult Result)> written = [];
                ModelledObjectNaming naming = new(null, null, kAppLabelKey, null, LabelModellingMode);
                FirewallWriter writer = new(new ApiFirewallWriteDataSource(Api, naming), new SimulatedFirewallWriteClientFactory(Pce.Simulation));
                foreach (WfImplTask implTask in requested.SelectMany(reqTask => reqTask.ImplementationTasks))
                {
                    implTask.Id = nextImplTaskId++;
                    written.Add((implTask, await writer.ModifyFirewall(implTask)));
                }
                return new ChainRun(requested, written);
            }

            private async Task<List<WfReqTask>> Request(List<ModellingConnection> connections, bool reimport)
            {
                GuardicoreVarianceTestApiConn analysisApi = new() { ManagementDeviceTypeId = FirewallVendors.kIllumioManagement };
                analysisApi.Settings.SetValue(1, FirewallWriteSettingKeys.DeleteObjects, DeleteObjects);
                analysisApi.Rules = reimport ? Pce.ImportedRules(kManagementId, Gateway) : [];
                analysisApi.ImportedLabels = reimport ? Pce.ImportedGroups() : [];
                SimulatedUserConfig userConfig = new()
                {
                    ModNamingConvention = "{\"networkAreaRequired\":false,\"fixedPartLength\":4,\"freePartLength\":5,\"networkAreaPattern\":\"NA\",\"appRolePattern\":\"AR\",\"applicationZone\":\"AZ\"}",
                    CreateAppZones = false,
                    RuleRecognitionOption = kRecognitionOption,
                    ModRolloutNatHeuristic = false,
                    LabelBasedModelling = true,
                    LabelModellingMode = LabelModellingMode,
                    AppLabelKey = kAppLabelKey
                };
                ModellingVarianceAnalysis analysis = new(analysisApi, new ExtStateHandler(ExtStateApiConnection), userConfig, Owner, DefaultInit.DoNothing);
                return await analysis.AnalyseModelledConnectionsForRequest(connections);
            }

            private WfHandler Handler()
            {
                WfHandler handler = new(new SimulatedUserConfig(), Api, WorkflowPhases.planning, null)
                {
                    Devices = [Gateway],
                    Managements = [Management]
                };
                FieldInfo field = typeof(WfHandler).GetField("stateMatrixDict", BindingFlags.NonPublic | BindingFlags.Instance)
                    ?? throw new MissingFieldException(nameof(WfHandler), "stateMatrixDict");
                StateMatrixDict matrices = (StateMatrixDict)field.GetValue(handler)!;
                kTaskTypes.ForEach(taskType => matrices.Matrices[taskType] = new StateMatrix { MinTicketCompleted = kCompletedStateId });
                return handler;
            }
        }

        private sealed record ChainRun(List<WfReqTask> Requested, List<(WfImplTask Task, ModifyFirewallResult Result)> Written)
        {
            public List<WfReqTask> RuleTasks => [.. Requested.Where(task => kRuleTaskTypes.Contains(task.TaskType))];

            public string Failures => string.Join(" | ", Written.Where(write => !write.Result.Success)
                .Select(write => $"{write.Task.TaskType} {write.Task.Title}: {write.Result.Message} {string.Join("; ", write.Result.Steps.Select(step => step.Message))}"));

            public string Titles => string.Join(" | ", Requested.Select(task => $"{task.TaskType} {task.Title}"));
        }

        private static ConnectionLabel ConnLabel(int andGroup, string key, string value) =>
            new() { AndGroup = andGroup, Label = new() { Value = value, Key = new() { Name = key } } };

        private static string IngressServices(JsonObject rule) =>
            string.Join(",", (rule["ingress_services"] as JsonArray ?? []).Select(service => $"{service!["proto"]}/{service["port"]}"));

        private static JsonObject IpListNamed(Dictionary<string, JsonObject> ipLists, string name) =>
            ipLists.Values.Single(ipList => ipList["name"]!.GetValue<string>() == name);

        [Test]
        public async Task NewConnection_IsProvisionedAndInSyncAfterReimport()
        {
            Chain chain = new();
            chain.Pce.AddWorkload("srv-3", ["2.2.2.2"]);

            ChainRun first = await chain.Run([Connection()]);
            int writesAfterFirstRun = chain.Pce.Writes().Count;
            ChainRun second = await chain.Run([Connection()]);

            JsonObject rule = chain.Pce.ActiveRules(kMarker).Single();
            JsonObject ruleSet = chain.Pce.ActiveRuleSets.Values.Single();
            Assert.Multiple(() =>
            {
                Assert.That(first.Failures, Is.Empty, first.Titles);
                Assert.That(first.RuleTasks.Single().TaskType, Is.EqualTo(nameof(WfTaskType.access)));
                Assert.That(ruleSet["name"]!.GetValue<string>(), Is.EqualTo(kAppId));
                Assert.That(IngressServices(rule), Is.EqualTo("6/443,6/8443,17/53"), "all services in one rule, the group resolved");
                Assert.That(IpListNamed(chain.Pce.ActiveIpLists, kMarker + " providers")["ip_ranges"]!.ToJsonString(), Does.Contain("10.0.0.0"));
                Assert.That(chain.Pce.HasPendingDraft, Is.False, "everything FWO wrote is provisioned");
                Assert.That(chain.Pce.LabelNamesOf(chain.Pce.Workloads.Keys.Single()), Does.Contain($"{kAppLabelKey}: {kAppId}"), "the workload of the app server carries the App label");
                Assert.That(second.Requested, Is.Empty, $"after the re-import the connection is in sync: {second.Titles}");
                Assert.That(chain.Pce.Writes(), Has.Count.EqualTo(writesAfterFirstRun));
            });
        }

        [Test]
        public async Task RepeatedRequest_WritesNothing()
        {
            Chain chain = new();
            chain.Pce.AddWorkload("srv-3", ["2.2.2.2"]);
            await chain.Run([Connection()]);
            int writes = chain.Pce.Writes().Count;
            int provisions = chain.Pce.Provisions.Count;

            ChainRun repeated = await chain.Run([Connection()], reimport: false);

            Assert.Multiple(() =>
            {
                Assert.That(repeated.Failures, Is.Empty);
                Assert.That(repeated.RuleTasks.Single().TaskType, Is.EqualTo(nameof(WfTaskType.access)), "without import the connection is requested again");
                Assert.That(chain.Pce.Writes(), Has.Count.EqualTo(writes), $"the writer finds everything as requested: {repeated.Titles}");
                Assert.That(chain.Pce.ActiveRules(kMarker), Has.Count.EqualTo(1));
                Assert.That(chain.Pce.Provisions, Has.Count.EqualTo(provisions), "nothing to provision");
            });
        }

        [Test]
        public async Task ChangedConnection_ChangesTheRuleInPlace()
        {
            Chain chain = new();
            chain.Pce.AddWorkload("srv-3", ["2.2.2.2"]);
            await chain.Run([Connection()]);
            string ruleHref = chain.Pce.ActiveRules(kMarker).Single()["href"]!.GetValue<string>();
            int provisions = chain.Pce.Provisions.Count;
            ModellingConnection changed = Connection();
            changed.Services = [new() { Content = Service(1, "http-alt", 6, 8080) }];
            changed.DestinationAppServers = [new() { Content = GuardicoreVarianceTestApiConn.AppServer1 }];

            ChainRun change = await chain.Run([changed]);
            ChainRun after = await chain.Run([changed]);

            JsonObject rule = chain.Pce.ActiveRules(kMarker).Single();
            Assert.Multiple(() =>
            {
                Assert.That(change.Failures, Is.Empty, change.Titles);
                Assert.That(change.RuleTasks.Single().TaskType, Is.EqualTo(nameof(WfTaskType.rule_modify)));
                Assert.That(rule["href"]!.GetValue<string>(), Is.EqualTo(ruleHref), "the rule is changed, not created again");
                Assert.That(IngressServices(rule), Is.EqualTo("6/8080,6/8443"));
                Assert.That(IpListNamed(chain.Pce.ActiveIpLists, kMarker + " providers")["ip_ranges"]!.ToJsonString(), Does.Contain("1.2.3.4").And.Not.Contain("10.0.0.0"));
                Assert.That(chain.Pce.Provisions, Has.Count.GreaterThan(provisions));
                Assert.That(chain.Pce.HasPendingDraft, Is.False);
                Assert.That(after.Requested, Is.Empty, after.Titles);
            });
        }

        /// <summary>The address IP lists of a deleted connection are deleted with its rules, as the firewall write may delete objects.</summary>
        [Test]
        public async Task DeletedConnection_DeletesItsRuleAndAddressList()
        {
            Chain chain = new() { DeleteObjects = true };
            chain.Pce.AddWorkload("srv-3", ["2.2.2.2"]);
            await chain.Run([Connection()]);
            ModellingConnection documentationOnly = Connection();
            documentationOnly.ExtraConfigs = [new() { ExtraConfigType = "Doku_only" }];

            ChainRun delete = await chain.Run([documentationOnly]);
            ChainRun after = await chain.Run([documentationOnly]);

            Assert.Multiple(() =>
            {
                Assert.That(delete.Failures, Is.Empty, delete.Titles);
                Assert.That(delete.RuleTasks.Single().TaskType, Is.EqualTo(nameof(WfTaskType.rule_delete)));
                Assert.That(chain.Pce.ActiveRules(kMarker), Is.Empty);
                Assert.That(chain.Pce.ActiveIpLists.Values.Select(ipList => ipList["name"]!.GetValue<string>()), Does.Not.Contain(kMarker + " providers"));
                Assert.That(chain.Pce.HasPendingDraft, Is.False, "the deletions are provisioned");
                Assert.That(after.RuleTasks, Is.Empty, after.Titles);
            });
        }

        /// <summary>
        /// An earlier attempt deleted the rule of the connection in the draft and stopped before provisioning: the retry
        /// finds the rule in the active policy only, and provisions its deletion instead of reporting nothing to do.
        /// </summary>
        [TestCase(false)]
        [TestCase(true)]
        public async Task RuleDeletedInTheDraftOnly_IsDeletedInTheActivePolicyByTheRetry(bool withLiveDuplicate)
        {
            Chain chain = new();
            chain.Pce.AddWorkload("srv-3", ["2.2.2.2"]);
            await chain.Run([Connection()]);
            JsonObject ruleSet = chain.Pce.DraftRuleSets.Values.Single(set => (set["rules"] as JsonArray ?? []).Any(rule => rule?["description"]?.GetValue<string>() == kMarker));
            JsonArray rules = ruleSet["rules"]!.AsArray();
            JsonNode deletedRule = rules.Single(rule => rule!["description"]?.GetValue<string>() == kMarker)!;
            string deletedHref = deletedRule["href"]!.GetValue<string>();
            string duplicateHref = withLiveDuplicate ? chain.Pce.AddRule(ruleSet["href"]!.GetValue<string>(), kMarker, true) : "";
            rules.Remove(deletedRule);
            ruleSet["update_type"] = "update";
            ModellingConnection documentationOnly = Connection();
            documentationOnly.ExtraConfigs = [new() { ExtraConfigType = "Doku_only" }];

            ChainRun retry = await chain.Run([documentationOnly]);

            Assert.Multiple(() =>
            {
                Assert.That(retry.Failures, Is.Empty, retry.Titles);
                Assert.That(retry.RuleTasks.Single().TaskType, Is.EqualTo(nameof(WfTaskType.rule_delete)));
                Assert.That(chain.Pce.ActiveRules(kMarker), Is.Empty, "the deletion is provisioned");
                Assert.That(chain.Pce.HasPendingDraft, Is.False);
                string messages = string.Join(" ", retry.Written.SelectMany(write => write.Result.Steps).Select(step => step.Message));
                Assert.That(messages, Does.Contain($"The rules {deletedHref} were deleted in the draft only"));
                Assert.That(messages.Contains($"Deleted the rules {duplicateHref}."), Is.EqualTo(withLiveDuplicate));
            });
        }

        /// <summary>
        /// Draft changes of others to an active rule of the connection are conflicts: its rule set deleted in the draft (whose
        /// provisioning would delete all its rules, also manual ones), or its description changed so that the draft rule
        /// lost the marker. The task fails before it writes, and neither provisions nor reverts the rule set, for a deletion
        /// as for a change of the connection.
        /// </summary>
        [TestCase(true, false)]
        [TestCase(true, true)]
        [TestCase(false, false)]
        [TestCase(false, true)]
        public async Task DraftChangeOfOthersToAnActiveConnectionRule_IsAConflictThatChangesNothing(bool ruleSetDeleted, bool connectionChanged)
        {
            Chain chain = new();
            chain.Pce.AddWorkload("srv-3", ["2.2.2.2"]);
            await chain.Run([Connection()]);
            JsonObject ruleSet = chain.Pce.DraftRuleSets.Values.Single(set => (set["rules"] as JsonArray ?? []).Any(rule => rule?["description"]?.GetValue<string>() == kMarker));
            string ruleSetHref = ruleSet["href"]!.GetValue<string>();
            chain.Pce.AddRule(ruleSetHref, "manual", true);
            if (ruleSetDeleted)
            {
                ruleSet["update_type"] = "delete";
            }
            else
            {
                JsonNode draftRule = ruleSet["rules"]!.AsArray().Single(rule => rule!["description"]?.GetValue<string>() == kMarker)!;
                draftRule["description"] = "edited by hand";
                draftRule["update_type"] = "update";
                ruleSet["update_type"] = "update";
            }
            string draftBefore = ruleSet.ToJsonString();
            string activeBefore = chain.Pce.ActiveRuleSets[ruleSetHref].ToJsonString();
            int provisions = chain.Pce.Provisions.Count;
            int reverts = chain.Pce.Reverts.Count;
            ModellingConnection connection = Connection();
            if (connectionChanged)
            {
                connection.Services = [new() { Content = Service(1, "http-alt", 6, 8080) }];
            }
            else
            {
                connection.ExtraConfigs = [new() { ExtraConfigType = "Doku_only" }];
            }

            ChainRun run = await chain.Run([connection]);

            string quotedHref = $"\"{ruleSetHref}\"";
            Assert.Multiple(() =>
            {
                Assert.That(run.RuleTasks.Single().TaskType, Is.EqualTo(connectionChanged ? nameof(WfTaskType.rule_modify) : nameof(WfTaskType.rule_delete)));
                Assert.That(run.Failures, Does.Contain(ruleSetDeleted ? "are deleted in the draft policy" : "description was changed in the draft policy"));
                Assert.That(chain.Pce.DraftRuleSets[ruleSetHref].ToJsonString(), Is.EqualTo(draftBefore), "the draft change of others stays");
                Assert.That(chain.Pce.ActiveRuleSets[ruleSetHref].ToJsonString(), Is.EqualTo(activeBefore), "both active rules stay");
                Assert.That(chain.Pce.Provisions.Skip(provisions).Concat(chain.Pce.Reverts.Skip(reverts)).Select(subset => subset.ToJsonString()),
                    Has.None.Contain(quotedHref), "the rule set is neither provisioned nor reverted");
            });
        }

        /// <summary>
        /// A task that fails after it changed the draft reverts its draft changes: nothing of it is provisioned, and the
        /// active policy is unchanged. Here the label of the source is missing on the PCE, found only after the address IP
        /// list of the destination is written.
        /// </summary>
        [Test]
        public async Task FailedTask_RevertsItsDraftChangesAndProvisionsNothing()
        {
            Chain chain = new();
            chain.Pce.AddWorkload("srv-3", ["2.2.2.2"]);
            ModellingConnection connection = Connection();
            connection.SourceLabels = [ConnLabel(0, "role", "missing")];

            ChainRun run = await chain.Run([connection]);

            (WfImplTask Task, ModifyFirewallResult Result) access = run.Written.Single(write => write.Task.TaskType == nameof(WfTaskType.access));
            Assert.Multiple(() =>
            {
                Assert.That(access.Result.Success, Is.False);
                Assert.That(run.Failures, Does.Contain("role: missing"));
                Assert.That(chain.Pce.ActiveRules(kMarker), Is.Empty);
                Assert.That(chain.Pce.ActiveIpLists.Values.Select(ipList => ipList["name"]!.GetValue<string>()), Does.Not.Contain(kMarker + " providers"));
                Assert.That(chain.Pce.Reverts, Is.Not.Empty, "the draft changes of the task are reverted");
                Assert.That(chain.Pce.HasPendingDraft, Is.False, "no draft change of FWO is left");
            });
        }

        /// <summary>Changes others made in the draft are neither provisioned nor reverted by FWO.</summary>
        [Test]
        public async Task DraftOfOthers_IsNotProvisioned()
        {
            Chain chain = new();
            chain.Pce.AddWorkload("srv-3", ["2.2.2.2"]);
            string foreign = chain.Pce.AddForeignIpList("security-team", "192.0.2.1");
            chain.Pce.ChangeInDraft(foreign, "192.0.2.99");

            ChainRun run = await chain.Run([Connection()]);

            List<string> provisioned = [.. chain.Pce.Provisions.SelectMany(subset => subset.Select(kind => kind.Value).OfType<JsonArray>().SelectMany(items => items))
                .Select(item => item?["href"]?.GetValue<string>() ?? "")];
            List<string> reverted = [.. chain.Pce.Reverts.SelectMany(subset => subset.Select(kind => kind.Value).OfType<JsonArray>().SelectMany(items => items))
                .Select(item => item?["href"]?.GetValue<string>() ?? "")];
            Assert.Multiple(() =>
            {
                Assert.That(run.Failures, Is.Empty, run.Titles);
                Assert.That(chain.Pce.ActiveRules(kMarker), Has.Count.EqualTo(1));
                Assert.That(provisioned, Does.Not.Contain(foreign));
                Assert.That(reverted, Does.Not.Contain(foreign));
                Assert.That(chain.Pce.ActiveIpLists[foreign]["ip_ranges"]!.ToJsonString(), Does.Contain("192.0.2.1\""));
                Assert.That(chain.Pce.DraftIpLists[foreign]["ip_ranges"]!.ToJsonString(), Does.Contain("192.0.2.99"), "the draft of others stays");
            });
        }

        /// <summary>
        /// A side of an app role and a label group is split into one rule per combination of the actor sets; after the
        /// re-import the rules together implement the connection.
        /// </summary>
        [Test]
        public async Task LabelGroupSide_IsSplitIntoRulesAndInSyncAfterReimport()
        {
            Chain chain = new();
            string db = chain.Pce.AddLabel("role", "db");
            chain.Pce.AddWorkload("srv-3", ["2.2.2.2"]);
            chain.Pce.AddWorkload("db-1", ["10.9.0.1"], db);
            ModellingConnection connection = Connection();
            connection.SourceLabels = [ConnLabel(0, "role", "db")];

            ChainRun first = await chain.Run([connection]);
            ChainRun second = await chain.Run([connection]);

            List<JsonObject> rules = chain.Pce.ActiveRules(kMarker);
            Assert.Multiple(() =>
            {
                Assert.That(first.Failures, Is.Empty, first.Titles);
                Assert.That(rules, Has.Count.EqualTo(2), "one rule per source actor set");
                JsonObject labelRule = rules.Single(rule => rule["consumers"]!.ToJsonString().Contains(db, StringComparison.Ordinal));
                Assert.That(labelRule["unscoped_consumers"]!.GetValue<bool>(), Is.True, "the label group lies outside the scope of the rule set");
                Assert.That(rules.Single(rule => rule != labelRule)["unscoped_consumers"]!.GetValue<bool>(), Is.False, "the scope does not restrict IP lists");
                Assert.That(second.Requested, Is.Empty, second.Titles);
            });
        }

        /// <summary>
        /// FWO keeps the App label on the workloads of the app servers of the app: a workload added later for an app server
        /// gets it with the next request, a workload of other addresses never.
        /// </summary>
        [Test]
        public async Task AppLabel_IsAssignedToTheWorkloadsOfTheAppServersAndInSyncAfterReimport()
        {
            Chain chain = new();
            string appServerWorkload = chain.Pce.AddWorkload("srv-3", ["2.2.2.2"]);
            string otherWorkload = chain.Pce.AddWorkload("other", ["9.9.9.9"]);
            List<ModellingConnection> connections = [Connection()];

            ChainRun first = await chain.Run(connections);
            ChainRun inSync = await chain.Run(connections);
            string newWorkload = chain.Pce.AddWorkload("srv-range", ["10.0.0.5", "192.0.2.5"]);
            ChainRun added = await chain.Run(connections);
            ChainRun after = await chain.Run(connections);

            string appLabel = $"{kAppLabelKey}: {kAppId}";
            List<string> requestedFirst = [.. first.Requested.Select(task => task.TaskType)];
            Assert.Multiple(() =>
            {
                Assert.That(first.Failures, Is.Empty, first.Titles);
                Assert.That(requestedFirst.IndexOf(nameof(WfTaskType.group_create)), Is.LessThan(requestedFirst.IndexOf(nameof(WfTaskType.access))),
                    "the App label is written before the rule set it scopes");
                Assert.That(inSync.Requested, Is.Empty, inSync.Titles);
                Assert.That(added.Failures, Is.Empty, added.Titles);
                Assert.That(added.Requested.Single().Title, Does.Contain(appLabel));
                Assert.That(chain.Pce.LabelNamesOf(appServerWorkload), Does.Contain(appLabel));
                Assert.That(chain.Pce.LabelNamesOf(newWorkload), Does.Contain(appLabel));
                Assert.That(chain.Pce.LabelNamesOf(otherWorkload), Does.Not.Contain(appLabel));
                Assert.That(after.Requested, Is.Empty, after.Titles);
            });
        }
    }
}
