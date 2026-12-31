using System.Net;
using FWO.Data;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Labelling;
using FWO.Data.Middleware;
using FWO.ExternalSystems.FirewallWrite;
using NUnit.Framework;
using RestSharp;

namespace FWO.Test
{
    /// <summary>
    /// Guards the isolation of an app by its modellers on Illumio (<see cref="AppIsolation"/> with the
    /// <see cref="IllumioWriteClient"/> against a simulated PCE): exactly the workloads carrying the App label change their
    /// enforcement mode, by bulk update, and only on managements of an isolating vendor whose setting allows it.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class AppIsolationTest
    {
        private const int kIllumioId = 1;
        private const int kGuardicoreId = 2;
        private const string kFull = IllumioWriteClient.kIsolatedMode;
        private const string kVisibilityOnly = IllumioWriteClient.kVisibilityOnlyMode;
        private const string kBulkUpdatePath = SimulatedIllumio.kOrg + "/workloads/bulk_update";
        private static readonly DynamicIpLabel AppLabel = new("app", "APP-4711");

        /// <summary>An Illumio management (org 1) with the setting ownerIsolation on its device type, and the simulated PCE.</summary>
        private sealed class Setup
        {
            public SimulatedIllumio Pce { get; } = new();
            public InMemoryDeviceSpecificSettingsApiConnection Api { get; } = new();
            public string AppLabelHref { get; }

            public Setup(bool ownerIsolation = true)
            {
                Api.Managements.Add(Management(kIllumioId, "Illumio", FirewallVendors.kIllumioManagement));
                Api.AddNode(1, DeviceSpecificScopeType.Global, "global");
                Api.AddNode(2, DeviceSpecificScopeType.DeviceType, FirewallVendors.kIllumioManagement.ToString(), 1);
                Api.AddNode(3, DeviceSpecificScopeType.Management, kIllumioId.ToString(), 2);
                Api.SetValue(2, DeviceSpecificSettingKeys.OwnerIsolation, ownerIsolation);
                AppLabelHref = Pce.AddLabel(AppLabel.Key, AppLabel.Value);
            }

            /// <summary>The clients the isolations created.</summary>
            public List<FirewallWriteClient> Clients { get; } = [];

            public AppIsolation Isolation() => new(Api, new RecordingClientFactory(new SimulatedFirewallWriteClientFactory(Pce.Simulation), Clients));

            public int BulkUpdates => Pce.Writes().Count(request => request.Resource == kBulkUpdatePath);
        }

        /// <summary>Keeps the clients it creates, so that a test can look at them afterwards.</summary>
        private sealed class RecordingClientFactory(IFirewallWriteClientFactory factory, List<FirewallWriteClient> created) : IFirewallWriteClientFactory
        {
            public FirewallWriteClient Create(FirewallWriteContext context)
            {
                FirewallWriteClient client = factory.Create(context);
                created.Add(client);
                return client;
            }
        }

        /// <summary>Gives each management its own PCE.</summary>
        private sealed class PerManagementClientFactory(Dictionary<int, IFirewallWriteClientFactory> factories) : IFirewallWriteClientFactory
        {
            public FirewallWriteClient Create(FirewallWriteContext context) => factories[context.Management.Id].Create(context);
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

        [Test]
        public async Task Isolate_SetsExactlyTheWorkloadsCarryingTheAppLabelToFull()
        {
            Setup setup = new();
            string other = setup.Pce.AddLabel("app", "APP-OTHER");
            string own = setup.Pce.AddWorkload("srv-1", ["10.0.0.1"], setup.AppLabelHref);
            string foreign = setup.Pce.AddWorkload("srv-2", ["10.0.0.2"], other);
            string unlabelled = setup.Pce.AddWorkload("srv-3", ["10.0.0.3"]);

            AppIsolationResult result = (await setup.Isolation().SetIsolation(AppLabel, true, null)).Single();

            using (Assert.EnterMultipleScope())
            {
                Assert.That(result, Is.EqualTo(result with { ManagementId = kIllumioId, ManagementName = "Illumio", Success = true, Changed = 1, Unchanged = 0, Failed = 0 }));
                Assert.That(setup.Pce.EnforcementModeOf(own), Is.EqualTo(kFull));
                Assert.That(setup.Pce.EnforcementModeOf(foreign), Is.EqualTo(kVisibilityOnly));
                Assert.That(setup.Pce.EnforcementModeOf(unlabelled), Is.EqualTo(kVisibilityOnly));
                Assert.That(setup.BulkUpdates, Is.EqualTo(1));
                Assert.That(setup.Pce.Writes().Where(request => request.Resource != kBulkUpdatePath), Is.Empty, "nothing else is written");
            }
        }

        [Test]
        public async Task Revert_SetsTheWorkloadsBackAndCountsThoseAlreadyInTheMode()
        {
            Setup setup = new();
            string isolated = setup.Pce.AddWorkload("srv-1", ["10.0.0.1"], setup.AppLabelHref);
            await setup.Isolation().SetIsolation(AppLabel, true, null);
            string added = setup.Pce.AddWorkload("srv-2", ["10.0.0.2"], setup.AppLabelHref);

            AppIsolationResult result = (await setup.Isolation().SetIsolation(AppLabel, false, null)).Single();

            using (Assert.EnterMultipleScope())
            {
                Assert.That((result.Success, result.Changed, result.Unchanged), Is.EqualTo((true, 1, 1)));
                Assert.That(setup.Pce.EnforcementModeOf(isolated), Is.EqualTo(kVisibilityOnly));
                Assert.That(setup.Pce.EnforcementModeOf(added), Is.EqualTo(kVisibilityOnly));
            }
        }

        [TestCase("selective")]
        [TestCase("idle")]
        public async Task Revert_LeavesAModeSetInThePceAsItIs(string mode)
        {
            Setup setup = new();
            string isolated = setup.Pce.AddWorkload("srv-1", ["10.0.0.1"], setup.AppLabelHref);
            string enforcedInThePce = setup.Pce.AddWorkload("srv-2", ["10.0.0.2"], setup.AppLabelHref);
            await setup.Isolation().SetIsolation(AppLabel, true, null);
            setup.Pce.Workloads[enforcedInThePce]["enforcement_mode"] = mode;

            AppIsolationResult result = (await setup.Isolation().SetIsolation(AppLabel, false, null)).Single();

            using (Assert.EnterMultipleScope())
            {
                Assert.That((result.Success, result.Changed, result.Unchanged), Is.EqualTo((true, 1, 1)));
                Assert.That(setup.Pce.EnforcementModeOf(isolated), Is.EqualTo(kVisibilityOnly));
                Assert.That(setup.Pce.EnforcementModeOf(enforcedInThePce), Is.EqualTo(mode));
            }
        }

        [Test]
        public async Task WorkloadsAlreadyInTheMode_AreNotWritten()
        {
            Setup setup = new();
            setup.Pce.AddWorkload("srv-1", ["10.0.0.1"], setup.AppLabelHref);

            AppIsolationResult result = (await setup.Isolation().SetIsolation(AppLabel, false, null)).Single();

            using (Assert.EnterMultipleScope())
            {
                Assert.That((result.Success, result.Changed, result.Unchanged), Is.EqualTo((true, 0, 1)));
                Assert.That(setup.BulkUpdates, Is.Zero);
            }
        }

        [Test]
        public async Task RefusedWorkload_FailsTheResultAndIsNamed()
        {
            Setup setup = new();
            string refusing = setup.Pce.AddWorkload("unmanaged-1", ["10.0.0.1"], setup.AppLabelHref);
            string accepting = setup.Pce.AddWorkload("srv-2", ["10.0.0.2"], setup.AppLabelHref);
            setup.Pce.RefusingWorkloads.Add(refusing);

            AppIsolationResult result = (await setup.Isolation().SetIsolation(AppLabel, true, null)).Single();

            using (Assert.EnterMultipleScope())
            {
                Assert.That((result.Success, result.Changed, result.Failed), Is.EqualTo((false, 1, 1)));
                Assert.That(result.Message, Does.Contain("unmanaged-1"));
                Assert.That(setup.Pce.EnforcementModeOf(accepting), Is.EqualTo(kFull));
            }
        }

        [Test]
        public async Task MissingAppLabel_FailsWithoutWriting()
        {
            Setup setup = new();
            setup.Pce.AddWorkload("srv-1", ["10.0.0.1"], setup.AppLabelHref);

            AppIsolationResult result = (await setup.Isolation().SetIsolation(new DynamicIpLabel("app", "APP-NONE"), true, null)).Single();

            using (Assert.EnterMultipleScope())
            {
                Assert.That(result.Success, Is.False);
                Assert.That(result.Message, Does.Contain("app: APP-NONE"));
                Assert.That(setup.Pce.Writes(), Is.Empty);
            }
        }

        [Test]
        public async Task ManyWorkloads_AreWrittenInChunksOfTheBulkLimit()
        {
            Setup setup = new();
            List<string> workloads = [.. Enumerable.Range(0, IllumioWriteClient.kMaxBulkUpdateWorkloads + 1)
                .Select(index => setup.Pce.AddWorkload($"srv-{index}", [$"10.1.{index / 256}.{index % 256}"], setup.AppLabelHref))];

            AppIsolationResult result = (await setup.Isolation().SetIsolation(AppLabel, true, null)).Single();

            using (Assert.EnterMultipleScope())
            {
                Assert.That((result.Success, result.Changed), Is.EqualTo((true, workloads.Count)));
                Assert.That(setup.BulkUpdates, Is.EqualTo(2));
                Assert.That(workloads.Select(setup.Pce.EnforcementModeOf), Is.All.EqualTo(kFull));
            }
        }

        [Test]
        public async Task FailedBulkUpdate_IsAFailedResult()
        {
            Setup setup = new();
            setup.Pce.AddWorkload("srv-1", ["10.0.0.1"], setup.AppLabelHref);
            Func<RecordedFirewallRequest, RestResponse> answer = setup.Pce.Simulation.Handler;
            setup.Pce.Simulation.Handler = request => request.Resource == kBulkUpdatePath
                ? FirewallWriteTestSupport.Response(HttpStatusCode.InternalServerError, """{"error":"down"}""")
                : answer(request);

            AppIsolationResult result = (await setup.Isolation().SetIsolation(AppLabel, true, null)).Single();

            using (Assert.EnterMultipleScope())
            {
                Assert.That((result.Success, result.Changed, result.Failed), Is.EqualTo((false, 0, 1)));
                Assert.That(result.Message, Does.Contain("enforcement mode").And.Contain("500"));
            }
        }

        [Test]
        public async Task FailedLaterBulkUpdate_CountsTheEarlierWorkloadsAsChanged()
        {
            Setup setup = new();
            List<string> workloads = [.. Enumerable.Range(0, IllumioWriteClient.kMaxBulkUpdateWorkloads + 1)
                .Select(index => setup.Pce.AddWorkload($"srv-{index}", [$"10.1.{index / 256}.{index % 256}"], setup.AppLabelHref))];
            Func<RecordedFirewallRequest, RestResponse> answer = setup.Pce.Simulation.Handler;
            int bulkUpdates = 0;
            setup.Pce.Simulation.Handler = request => request.Resource == kBulkUpdatePath && ++bulkUpdates > 1
                ? FirewallWriteTestSupport.Response(HttpStatusCode.InternalServerError, """{"error":"down"}""")
                : answer(request);

            AppIsolationResult result = (await setup.Isolation().SetIsolation(AppLabel, true, null)).Single();

            using (Assert.EnterMultipleScope())
            {
                Assert.That((result.Success, result.Changed, result.Failed), Is.EqualTo((false, IllumioWriteClient.kMaxBulkUpdateWorkloads, 1)));
                Assert.That(result.Message, Does.Contain("500").And.Contain("1 workload(s) were not written"));
                Assert.That(workloads.Count(workload => setup.Pce.EnforcementModeOf(workload) == kFull), Is.EqualTo(IllumioWriteClient.kMaxBulkUpdateWorkloads));
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task Isolation_LogsOutAlsoAfterAFailure(bool failing)
        {
            Setup setup = new();
            setup.Pce.AddWorkload("srv-1", ["10.0.0.1"], setup.AppLabelHref);
            Func<RecordedFirewallRequest, RestResponse> answer = setup.Pce.Simulation.Handler;
            setup.Pce.Simulation.Handler = request => failing && request.Resource.StartsWith(SimulatedIllumio.kOrg + "/workloads", StringComparison.Ordinal)
                ? throw new HttpRequestException("connection reset")
                : answer(request);

            AppIsolationResult result = (await setup.Isolation().SetIsolation(AppLabel, true, null)).Single();

            using (Assert.EnterMultipleScope())
            {
                Assert.That(result.Success, Is.EqualTo(!failing));
                Assert.That(setup.Clients.Cast<SimulatedIllumioWriteClient>().Select(client => client.Logouts), Is.EqualTo((List<int>)[1]));
            }
        }

        [Test]
        public async Task SettingOff_IsolatesNowhere()
        {
            Setup setup = new(ownerIsolation: false);
            setup.Pce.AddWorkload("srv-1", ["10.0.0.1"], setup.AppLabelHref);

            List<AppIsolationResult> results = await setup.Isolation().SetIsolation(AppLabel, true, null);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(results, Is.Empty);
                Assert.That(setup.Pce.Simulation.Requests, Is.Empty, "the PCE is not contacted");
            }
        }

        /// <summary>With two managements allowing isolation, only the PCE of the visible one is contacted and changed.</summary>
        [Test]
        public async Task HiddenManagement_IsNeitherContactedNorNamed()
        {
            const int kHiddenId = 3;
            Setup visible = new();
            Setup hidden = new();
            string visibleWorkload = visible.Pce.AddWorkload("srv-1", ["10.0.0.1"], visible.AppLabelHref);
            string hiddenWorkload = hidden.Pce.AddWorkload("srv-2", ["10.0.0.2"], hidden.AppLabelHref);
            visible.Api.Managements.Add(Management(kHiddenId, "Hidden", FirewallVendors.kIllumioManagement));
            AppIsolation isolation = new(visible.Api, new PerManagementClientFactory(new()
            {
                [kIllumioId] = new SimulatedFirewallWriteClientFactory(visible.Pce.Simulation),
                [kHiddenId] = new SimulatedFirewallWriteClientFactory(hidden.Pce.Simulation)
            }));

            List<AppIsolationResult> restricted = await isolation.SetIsolation(AppLabel, true, new HashSet<int> { kIllumioId });

            using (Assert.EnterMultipleScope())
            {
                Assert.That(restricted.Select(result => (result.ManagementId, result.Changed)), Is.EqualTo((List<(int, int)>)[(kIllumioId, 1)]));
                Assert.That(visible.Pce.EnforcementModeOf(visibleWorkload), Is.EqualTo(kFull));
                Assert.That(hidden.Pce.EnforcementModeOf(hiddenWorkload), Is.EqualTo(kVisibilityOnly));
                Assert.That(hidden.Pce.Simulation.Requests, Is.Empty, "the PCE of the hidden management is not contacted");
            }

            List<AppIsolationResult> unrestricted = await isolation.SetIsolation(AppLabel, true, null);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(unrestricted.Select(result => result.ManagementId), Is.EqualTo((List<int>)[kHiddenId, kIllumioId]), "ordered by name");
                Assert.That(hidden.Pce.EnforcementModeOf(hiddenWorkload), Is.EqualTo(kFull));
            }
        }

        [Test]
        public async Task ManagementIgnoredInWorkflows_IsLeftOut()
        {
            Setup setup = new();
            setup.Api.SetValue(3, DeviceSpecificSettingKeys.IgnoreInWorkflows, true);

            List<Management> managements = await setup.Isolation().IsolatingManagements();

            Assert.That(managements, Is.Empty);
        }

        [Test]
        public async Task ManagementOfAVendorThatDoesNotIsolate_IsLeftOut()
        {
            Setup setup = new();
            setup.Api.Managements.Add(Management(kGuardicoreId, "Guardicore", FirewallVendors.kGuardicoreManagement));
            setup.Api.SetValue(1, DeviceSpecificSettingKeys.OwnerIsolation, true);

            List<Management> managements = await setup.Isolation().IsolatingManagements();

            Assert.That(managements.Select(management => management.Id), Is.EqualTo((List<int>)[kIllumioId]));
        }
    }
}
