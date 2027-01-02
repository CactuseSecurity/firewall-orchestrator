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
    /// Variance analysis of the App label of the owner on a Guardicore (and Illumio) management: the label is requested with
    /// the imported assets (workloads) of the app servers of the owner, compared by address, and renamed from a former name
    /// or format.
    /// </summary>
    [TestFixture]
    internal class ModellingVarianceAnalysisAppLabelTest
    {
        private const string kAppLabelName = "App: 4711";
        private static readonly FwoOwner Application = new() { Id = 1, Name = "App1", ExtAppId = "4711" };
        private static readonly ExtStateTestApiConn ExtStateApiConnection = new();

        /// <summary>Assets: srv-1 on app server 1, srv-2 with one of two addresses in the app server range, other elsewhere.</summary>
        private static readonly List<NetworkObject> Assets =
        [
            Group(3001, "srv-1", "asset:a-1", "1.2.3.4"),
            Group(3002, "srv-2", "asset:a-2", "10.0.0.5", "192.0.2.5"),
            Group(3003, "other", "asset:a-3", "9.9.9.9")
        ];
        private static readonly List<string> kAssetAddresses = ["1.2.3.4/32", "10.0.0.5/32", "192.0.2.5/32"];
        private static readonly List<string> kAssetNames = ["srv-1", "srv-2", "srv-2"];

        private static NetworkObject Group(long id, string name, string uid, params string[] addresses) => new()
        {
            Id = id,
            Uid = uid,
            Name = name,
            Type = new() { Name = ObjectType.Group },
            ObjectGroupFlats = [.. addresses.Select((address, index) => new GroupFlat<NetworkObject>
            {
                Object = new() { Id = (id * 10) + index, Name = address, IP = address + "/32", IpEnd = address + "/32", Type = new() { Name = ObjectType.Host } }
            })]
        };

        /// <summary>A Guardicore management whose import shows the standard labels, the assets and the given further labels.</summary>
        private static GuardicoreVarianceTestApiConn Api(params NetworkObject[] labels) =>
            new() { ImportedLabels = [.. GuardicoreVarianceTestApiConn.StandardLabels, .. Assets, .. labels] };

        private static Task<List<WfReqTask>> Request(GuardicoreVarianceTestApiConn api, bool labelBasedModelling = true, string appLabelValueFormat = "{id}",
            FwoOwner? owner = null)
        {
            SimulatedUserConfig userConfig = new() { LabelBasedModelling = labelBasedModelling, AppLabelValueFormat = appLabelValueFormat };
            return new ModellingVarianceAnalysis(api, new ExtStateHandler(ExtStateApiConnection), userConfig, owner ?? Application, DefaultInit.DoNothing)
                .AnalyseModelledConnectionsForRequest([]);
        }

        private static List<WfReqTask> AppLabelTasks(List<WfReqTask> tasks) =>
            [.. tasks.Where(task => task.GetAddInfoValue(AdditionalInfoKeys.GrpType) == AppLabelAssets.kGroupType)];

        private static List<string> Addresses(WfReqTask task, RequestAction action) =>
            [.. task.Elements.Where(element => element.RequestAction == action.ToString()).Select(element => element.IpString ?? "")];

        [Test]
        public async Task MissingAppLabel_IsCreatedWithTheAssetsOfTheAppServers()
        {
            WfReqTask task = AppLabelTasks(await Request(Api())).Single();

            Assert.Multiple(() =>
            {
                Assert.That(task.Title, Is.EqualTo("New App label: " + kAppLabelName));
                Assert.That(task.TaskType, Is.EqualTo(nameof(WfTaskType.group_create)));
                Assert.That(task.ManagementId, Is.EqualTo(GuardicoreVarianceTestApiConn.kManagementId));
                Assert.That(task.GetAddInfoValue(AdditionalInfoKeys.GrpName), Is.EqualTo("4711"));
                Assert.That(task.GetAddInfoValue(AdditionalInfoKeys.LabelName), Is.EqualTo(kAppLabelName));
                Assert.That(Addresses(task, RequestAction.create), Is.EqualTo(kAssetAddresses), "all addresses of the assets of the app servers");
                Assert.That(task.Elements.Select(element => element.Name), Is.EqualTo(kAssetNames));
                Assert.That(task.Elements.Select(element => element.IpEnd), Is.EqualTo(kAssetAddresses), "host addresses as start and end");
            });
        }

        [Test]
        public async Task AppLabelOnTheAssetsOfTheAppServers_IsNotRequested()
        {
            NetworkObject appLabel = Group(4001, kAppLabelName, "lab-app", "1.2.3.4", "10.0.0.5", "192.0.2.5");

            Assert.That(AppLabelTasks(await Request(Api(appLabel))), Is.Empty);
        }

        [Test]
        public async Task AppLabelOnOtherAddresses_IsUpdated()
        {
            NetworkObject appLabel = Group(4001, kAppLabelName, "lab-app", "1.2.3.4", "9.9.9.9");

            WfReqTask task = AppLabelTasks(await Request(Api(appLabel))).Single();

            List<string> added = ["10.0.0.5/32", "192.0.2.5/32"];
            List<string> unchanged = ["1.2.3.4/32"];
            List<string> removed = ["9.9.9.9/32"];
            Assert.Multiple(() =>
            {
                Assert.That(task.Title, Is.EqualTo("Update App label: " + kAppLabelName));
                Assert.That(task.TaskType, Is.EqualTo(nameof(WfTaskType.group_modify)));
                Assert.That(Addresses(task, RequestAction.create), Is.EqualTo(added));
                Assert.That(Addresses(task, RequestAction.unchanged), Is.EqualTo(unchanged));
                Assert.That(Addresses(task, RequestAction.delete), Is.EqualTo(removed));
                Assert.That(task.GetAddInfoValue(AdditionalInfoKeys.FormerLabelName), Is.Empty);
            });
        }

        [Test]
        public async Task AppLabelOfAFormerFormat_IsRenamed()
        {
            NetworkObject formerLabel = Group(4001, kAppLabelName, "lab-app", "1.2.3.4", "10.0.0.5", "192.0.2.5");
            NetworkObject otherApp = Group(4002, "App: App2 (4712)", "lab-other");

            WfReqTask task = AppLabelTasks(await Request(Api(otherApp, formerLabel), appLabelValueFormat: "{name} ({id})")).Single();

            Assert.Multiple(() =>
            {
                Assert.That(task.TaskType, Is.EqualTo(nameof(WfTaskType.group_modify)));
                Assert.That(task.GetAddInfoValue(AdditionalInfoKeys.LabelName), Is.EqualTo("App: App1 (4711)"));
                Assert.That(task.GetAddInfoValue(AdditionalInfoKeys.FormerLabelName), Is.EqualTo(kAppLabelName), "not the App label of another app");
                Assert.That(Addresses(task, RequestAction.unchanged), Is.EqualTo(kAssetAddresses));
            });
        }

        private static readonly FwoOwner DeactivatedApplication = new() { Id = 1, Name = "App1", ExtAppId = "4711", Active = false };

        /// <summary>A Guardicore management showing the App label of the owner, on which the firewall writer may delete objects or not.</summary>
        private static GuardicoreVarianceTestApiConn DeletionApi(bool deleteObjects = true)
        {
            GuardicoreVarianceTestApiConn api = Api(Group(4001, kAppLabelName, "lab-app", "1.2.3.4"));
            api.Settings.SetValue(1, FirewallWriteSettingKeys.DeleteObjects, deleteObjects);
            return api;
        }

        private static Task<List<WfReqTask>> RequestDeactivated(GuardicoreVarianceTestApiConn api, List<ModellingConnection> connections)
        {
            SimulatedUserConfig userConfig = new() { LabelBasedModelling = true, AppLabelValueFormat = "{id}" };
            return new ModellingVarianceAnalysis(api, new ExtStateHandler(ExtStateApiConnection), userConfig, DeactivatedApplication, DefaultInit.DoNothing)
                .AnalyseModelledConnectionsForRequest(connections);
        }

        [Test]
        public async Task AppLabelOfADeactivatedAppWithoutConnections_IsDeleted()
        {
            ModellingConnection documentationOnly = new() { Id = 1, Name = "Doku", ExtraConfigs = [new() { ExtraConfigType = GlobalConst.kDoku_ + "1" }] };

            List<WfReqTask> tasks = await RequestDeactivated(DeletionApi(), [documentationOnly]);
            WfReqTask task = AppLabelTasks(tasks).Single();

            using (Assert.EnterMultipleScope())
            {
                Assert.That(task.Title, Is.EqualTo("Delete App label: " + kAppLabelName));
                Assert.That(task.TaskType, Is.EqualTo(nameof(WfTaskType.group_delete)));
                Assert.That(task.RequestAction, Is.EqualTo(nameof(RequestAction.delete)));
                Assert.That(task.GetAddInfoValue(AdditionalInfoKeys.GrpName), Is.EqualTo("4711"));
                Assert.That(task.GetAddInfoValue(AdditionalInfoKeys.LabelName), Is.EqualTo(kAppLabelName));
                Assert.That(task.Elements.Select(element => element.RequestAction), Is.EqualTo((List<string>)[nameof(RequestAction.delete)]));
                Assert.That(tasks.SkipWhile(other => other != task).Select(other => other.TaskType), Is.All.EqualTo(nameof(WfTaskType.group_delete)),
                    "among the object deletions, after the rule tasks");
            }
        }

        [Test]
        public async Task AppLabelOfADeactivatedApp_StaysWhileConnectionsAreLeftOrObjectsAreNotDeleted()
        {
            ModellingConnection connection = new() { Id = 1, Name = "Conn1", IsRequested = true };
            ModellingConnection unchangedInterface = new() { Id = 2, Name = "Interface1", IsInterface = true, IsRequested = true };

            using (Assert.EnterMultipleScope())
            {
                Assert.That(AppLabelTasks(await RequestDeactivated(DeletionApi(), [connection])), Is.Empty, "a connection is left");
                Assert.That(AppLabelTasks(await RequestDeactivated(DeletionApi(), [unchangedInterface])), Is.Empty, "an interface is left");
                Assert.That(AppLabelTasks(await RequestDeactivated(DeletionApi(deleteObjects: false), [])), Is.Empty, "objects are not deleted");
                Assert.That(AppLabelTasks(await RequestDeactivated(Api(), [])), Is.Empty, "no App label exists");
            }
        }

        [Test]
        public async Task AppLabel_IsNotRequestedWithoutLabelBasedModellingAnAppIdOrAManagementWritingLabels()
        {
            GuardicoreVarianceTestApiConn checkPoint = Api();
            checkPoint.ManagementDeviceTypeId = FirewallVendors.kCheckPointR8x;
            checkPoint.ManagementExtMgtData = "{\"id\":\"1\",\"name\":\"CheckpointExt\"}";

            using (Assert.EnterMultipleScope())
            {
                Assert.That(AppLabelTasks(await Request(Api(), labelBasedModelling: false)), Is.Empty);
                Assert.That(AppLabelTasks(await Request(Api(), owner: new() { Id = 1, Name = "App1" })), Is.Empty);
                Assert.That(AppLabelTasks(await Request(checkPoint)), Is.Empty);
            }
        }

        /// <summary>The addresses of the workloads of <see cref="IllumioApi"/> (w-9 shares those of w-2).</summary>
        private static readonly Dictionary<string, string[]> WorkloadAddresses = new()
        {
            ["w-1"] = ["1.2.3.4"],
            ["w-2"] = ["10.0.0.5", "192.0.2.5"],
            ["w-3"] = ["9.9.9.9"],
            ["w-9"] = ["10.0.0.5", "192.0.2.5"]
        };

        /// <summary>A label as the Illumio import shows it: the workloads carrying it as members, flattened to their addresses.</summary>
        private static NetworkObject IllumioLabel(long id, string name, string uid, params string[] workloadIds)
        {
            NetworkObject label = Group(id, name, uid, [.. workloadIds.SelectMany(workloadId => WorkloadAddresses[workloadId])]);
            label.MemberRefs = string.Join("|", workloadIds.Select(workloadId => "workload:" + workloadId));
            return label;
        }

        /// <summary>An Illumio management whose import shows the workloads of the assets above ("workload:&lt;id&gt;") and the given labels.</summary>
        private static GuardicoreVarianceTestApiConn IllumioApi(params NetworkObject[] labels) => new()
        {
            ImportedLabels =
            [
                .. GuardicoreVarianceTestApiConn.StandardLabels,
                Group(3001, "srv-1", "workload:w-1", "1.2.3.4"),
                Group(3002, "srv-2", "workload:w-2", "10.0.0.5", "192.0.2.5"),
                Group(3003, "other", "workload:w-3", "9.9.9.9"),
                .. labels
            ],
            ManagementDeviceTypeId = FirewallVendors.kIllumioManagement
        };

        [Test]
        public async Task MissingAppLabel_IsCreatedWithTheWorkloadsOfTheAppServersOnIllumio()
        {
            WfReqTask task = AppLabelTasks(await Request(IllumioApi())).Single();

            Assert.Multiple(() =>
            {
                Assert.That(task.TaskType, Is.EqualTo(nameof(WfTaskType.group_create)));
                Assert.That(Addresses(task, RequestAction.create), Is.EqualTo(kAssetAddresses));
                Assert.That(task.Elements.Select(element => element.Name), Is.EqualTo(kAssetNames));
            });
        }

        /// <summary>
        /// An Illumio workload holds one label per key: a workload of the app servers carrying the App label of another app
        /// keeps it, so the App label of the owner is not requested for it. A Guardicore asset can carry both.
        /// </summary>
        [Test]
        public async Task WorkloadWithTheAppLabelOfAnotherApp_IsLeftToItOnIllumio()
        {
            NetworkObject otherApp = IllumioLabel(4002, "App: 4712", "lab-other", "w-2");
            NetworkObject appLabel = IllumioLabel(4001, kAppLabelName, "lab-app", "w-1");

            using (Assert.EnterMultipleScope())
            {
                Assert.That(Addresses(AppLabelTasks(await Request(IllumioApi(otherApp))).Single(), RequestAction.create), Is.EqualTo((List<string>)["1.2.3.4/32"]));
                Assert.That(AppLabelTasks(await Request(IllumioApi(otherApp, appLabel))), Is.Empty, "requested once, not again and again");
                Assert.That(Addresses(AppLabelTasks(await Request(Api(otherApp))).Single(), RequestAction.create), Is.EqualTo(kAssetAddresses));
            }
        }

        /// <summary>
        /// On Illumio the App label of a deactivated app scopes its rule set: its deletion only takes it from the workloads,
        /// so it is requested while workloads carry it, and not again once none does.
        /// </summary>
        [Test]
        public async Task AppLabelOfADeactivatedAppOnIllumio_IsRequestedWhileWorkloadsCarryIt()
        {
            GuardicoreVarianceTestApiConn withWorkloads = IllumioApi(IllumioLabel(4001, kAppLabelName, "lab-app", "w-1"));
            GuardicoreVarianceTestApiConn withoutWorkloads = IllumioApi(IllumioLabel(4001, kAppLabelName, "lab-app"));
            withWorkloads.Settings.SetValue(1, FirewallWriteSettingKeys.DeleteObjects, true);
            withoutWorkloads.Settings.SetValue(1, FirewallWriteSettingKeys.DeleteObjects, true);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(AppLabelTasks(await RequestDeactivated(withWorkloads, [])).Single().TaskType, Is.EqualTo(nameof(WfTaskType.group_delete)));
                Assert.That(AppLabelTasks(await RequestDeactivated(withoutWorkloads, [])), Is.Empty);
            }
        }

        /// <summary>
        /// The import of Illumio also shows AND-groups of rule sides whose names begin with the App label of the owner (e.g.
        /// "App: 4711 &amp; Role: web"): they are no App label of another app, so the workloads in them are no reason to request
        /// the label again and again.
        /// </summary>
        [Test]
        public async Task AndGroupOfTheOwnLabel_IsNoLabelOfAnotherAppOnIllumio()
        {
            NetworkObject appLabel = IllumioLabel(4001, kAppLabelName, "lab-app", "w-1", "w-2");
            NetworkObject andGroup = IllumioLabel(4003, kAppLabelName + " & Role: web", "lab-app&lab-web", "w-2");

            Assert.That(AppLabelTasks(await Request(IllumioApi(appLabel, andGroup))), Is.Empty);
        }

        /// <summary>
        /// A workload sharing its addresses with a workload of another app (w-9) carries no label of the key, so it is requested
        /// for the label of the owner (the writer decides by labels, too), and it keeps the label once it carries it. The workload
        /// of the other app keeps the label of that app.
        /// </summary>
        [Test]
        public async Task WorkloadSharingAnAddressWithAnotherApp_GetsAndKeepsTheLabelOfTheOwnerOnIllumio()
        {
            NetworkObject twin = Group(3009, "twin", "workload:w-9", "10.0.0.5", "192.0.2.5");
            NetworkObject otherApp = IllumioLabel(4002, "App: 4712", "lab-other", "w-9");
            NetworkObject appLabel = IllumioLabel(4001, kAppLabelName, "lab-app", "w-1");
            NetworkObject appLabelOnBoth = IllumioLabel(4001, kAppLabelName, "lab-app", "w-1", "w-2");

            using (Assert.EnterMultipleScope())
            {
                WfReqTask task = AppLabelTasks(await Request(IllumioApi(twin, otherApp, appLabel))).Single();
                Assert.That(task.TaskType, Is.EqualTo(nameof(WfTaskType.group_modify)));
                Assert.That(Addresses(task, RequestAction.create), Is.EqualTo((List<string>)["10.0.0.5/32", "192.0.2.5/32"]));
                Assert.That(task.Elements.Select(element => element.Name), Has.None.EqualTo("twin"));
                Assert.That(AppLabelTasks(await Request(IllumioApi(twin, otherApp, appLabelOnBoth))), Is.Empty, "requested once, not again and again");
            }
        }

        /// <summary>
        /// Workloads still carrying a label of a former value of the owner while the current label exists (a rename failed)
        /// are requested for the current label, naming the former one, so that the writer moves them.
        /// </summary>
        [Test]
        public async Task FormerOwnLabelBesideTheCurrentOne_IsNamedForTheMoveOnIllumio()
        {
            NetworkObject currentLabel = IllumioLabel(4001, "App: App1 (4711)", "lab-app", "w-1");
            NetworkObject formerLabel = IllumioLabel(4002, kAppLabelName, "lab-former", "w-2");

            WfReqTask task = AppLabelTasks(await Request(IllumioApi(currentLabel, formerLabel), appLabelValueFormat: "{name} ({id})")).Single();

            Assert.Multiple(() =>
            {
                Assert.That(task.TaskType, Is.EqualTo(nameof(WfTaskType.group_modify)));
                Assert.That(task.GetAddInfoValue(AdditionalInfoKeys.LabelName), Is.EqualTo("App: App1 (4711)"));
                Assert.That(task.GetAddInfoValue(AdditionalInfoKeys.FormerLabelName), Is.EqualTo(kAppLabelName));
                Assert.That(Addresses(task, RequestAction.create), Is.EqualTo((List<string>)["10.0.0.5/32", "192.0.2.5/32"]));
            });
        }

        private const string kIdAndName = "{id} {name}";
        private const string kNamedAppLabel = "App: 4711 App1";

        /// <summary>
        /// With a value format ending in the name, the name of an AND-group ("App: 4711 App1 &amp; Role: web") reads like a label
        /// of the owner with another name: it is none, so an App label that is as requested causes no task.
        /// </summary>
        [Test]
        public async Task AndGroupOfTheOwnLabel_IsNoFormerLabelWithAFormatEndingInTheName()
        {
            NetworkObject appLabel = IllumioLabel(4001, kNamedAppLabel, "lab-app", "w-1", "w-2");
            NetworkObject andGroup = IllumioLabel(4003, kNamedAppLabel + " & Role: web", "lab-app&lab-web", "w-2");
            NetworkObject guardicoreLabel = Group(4001, kNamedAppLabel, "lab-app", "1.2.3.4", "10.0.0.5", "192.0.2.5");
            NetworkObject guardicoreAndGroup = Group(4003, kNamedAppLabel + " & Role: web", "lab-app&lab-web", "1.2.3.4");

            using (Assert.EnterMultipleScope())
            {
                Assert.That(AppLabelTasks(await Request(IllumioApi(appLabel, andGroup), appLabelValueFormat: kIdAndName)), Is.Empty);
                Assert.That(AppLabelTasks(await Request(Api(guardicoreLabel, guardicoreAndGroup), appLabelValueFormat: kIdAndName)), Is.Empty);
            }
        }

        /// <summary>A missing App label is created, not taken for the AND-group; a label whose value holds the separator still is one.</summary>
        [Test]
        public async Task MissingAppLabel_IsCreatedBesideAnAndGroupButALabelWithTheSeparatorIsRenamed()
        {
            NetworkObject andGroup = IllumioLabel(4003, "App: 4711 Old & Role: web", "lab-app&lab-web", "w-2");
            NetworkObject formerLabel = IllumioLabel(4001, "App: 4711 Sales & Marketing", "lab-app", "w-1", "w-2");

            WfReqTask created = AppLabelTasks(await Request(IllumioApi(andGroup), appLabelValueFormat: kIdAndName)).Single();
            WfReqTask renamed = AppLabelTasks(await Request(IllumioApi(andGroup, formerLabel), appLabelValueFormat: kIdAndName)).Single();

            using (Assert.EnterMultipleScope())
            {
                Assert.That(created.TaskType, Is.EqualTo(nameof(WfTaskType.group_create)));
                Assert.That(created.GetAddInfoValue(AdditionalInfoKeys.LabelName), Is.EqualTo(kNamedAppLabel));
                Assert.That(renamed.TaskType, Is.EqualTo(nameof(WfTaskType.group_modify)));
                Assert.That(renamed.GetAddInfoValue(AdditionalInfoKeys.FormerLabelName), Is.EqualTo("App: 4711 Sales & Marketing"));
            }
        }
    }
}
