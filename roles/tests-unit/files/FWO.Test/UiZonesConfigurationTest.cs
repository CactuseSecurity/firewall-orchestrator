using Bunit;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Services;
using FWO.Ui.Pages.Compliance;
using FWO.Ui.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using NetTools;
using FWO.Test.Helpers;
using NUnit.Framework;
using System.Reflection;

namespace FWO.Test
{
    [TestFixture]
    [FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
    internal class UiZonesConfigurationTest
    {
        private static readonly IPAddressRange kZoneRange = IPAddressRange.Parse("192.0.2.0/24");
        private static readonly IPAddressRange[] kAutoCalculatedZoneRanges = [kZoneRange];

        private sealed class ZonesConfigurationApiConnection : SimulatedApiConnection
        {
            public List<string> SentQueries { get; } = [];
            public List<NetworkZone> NetworkZones { get; } = [];
            public bool ThrowWhenLoadingNetworkZones { get; set; }
            public string? ThrowOnQuery { get; set; }

            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                SentQueries.Add(query);
                if (query == ThrowOnQuery)
                {
                    throw new InvalidOperationException("Zone mutation failed.");
                }
                if (typeof(QueryResponseType) == typeof(List<NetworkZone>))
                {
                    if (ThrowWhenLoadingNetworkZones)
                    {
                        throw new InvalidOperationException("Unable to refresh special zones.");
                    }
                    return Task.FromResult((QueryResponseType)(object)NetworkZones);
                }
                return Task.FromResult(default(QueryResponseType)!);
            }
        }

        private static BunitContext CreateContext(NetworkZoneService networkZoneService, ZonesConfigurationApiConnection? apiConnection = null, GlobalConfig? globalConfig = null)
        {
            BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddLocalization();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new MonitoringTestAuthStateProvider(Roles.Admin));
            context.Services.AddSingleton<ApiConnection>(apiConnection ?? new ZonesConfigurationApiConnection());
            context.Services.AddSingleton<UserConfig>(globalConfig == null ? new SimulatedUserConfig() : UserConfig.ForTextOnly(globalConfig));
            context.Services.AddSingleton(networkZoneService);
            context.Services.AddScoped<DomEventService>();
            return context;
        }

        private static IRenderedComponent<ZonesConfiguration> Render(BunitContext context, Func<Task>? configChanged = null)
        {
            return context.Render<ZonesConfiguration>(parameters => parameters
                .AddCascadingValue(context.Services.GetRequiredService<AuthenticationStateProvider>().GetAuthenticationStateAsync())
                .Add(p => p.SelectedMatrix, new ComplianceCriterion { Id = 1, Name = "matrix" })
                .Add(p => p.ReadonlyMode, false)
                .Add(p => p.ConfigChanged, configChanged ?? DefaultInit.DoNothing));
        }

        [Test]
        public async Task AddingZoneShowsEditableFieldsAndPersistsTheNewZone()
        {
            NetworkZone existingZone = new() { Id = 5, CriterionId = 1, Name = "Existing" };
            NetworkZoneService service = new() { NetworkZones = [existingZone] };
            ZonesConfigurationApiConnection api = new();
            int reloads = 0;
            await using BunitContext context = CreateContext(service, api);
            context.Services.GetRequiredService<UserConfig>().MatrixAllowNestedZones = true;
            context.Services.GetRequiredService<UserConfig>().User.Roles = [Roles.Admin];
            IRenderedComponent<ZonesConfiguration> page = Render(context, () => { reloads++; return Task.CompletedTask; });

            page.Find(".btn-group.mb-1 button.btn-success").Click();
            page.WaitForAssertion(() => Assert.That(page.FindAll(".popup-outer #name"), Has.Count.EqualTo(1)));
            Assert.Multiple(() =>
            {
                Assert.That(page.FindAll("#addIpAddress"), Has.Count.EqualTo(1));
                Assert.That(page.FindAll("#addSubzone"), Has.Count.EqualTo(1));
                Assert.That(page.Find(".popup-outer #id").GetAttribute("value"), Is.EqualTo("-"));
            });

            page.Find(".popup-outer #name").Change("New zone");
            SetField(page.Instance, "ipRangeToAdd", kZoneRange);
            page.Find("#addIpAddress").Click();
            NetworkZoneService.AdditionsDeletions changes = GetField<NetworkZoneService.AdditionsDeletions>(page.Instance, "addDel");
            Assert.That(changes.IpRangesToAdd, Is.EqualTo(new[] { kZoneRange }));
            Assert.That(page.FindAll("#addSubzone"), Is.Empty);

            page.Find(".popup-outer .custom-modal-footer button.btn-primary").Click();
            page.WaitForAssertion(() => Assert.That(reloads, Is.EqualTo(1)));
            Assert.That(api.SentQueries, Does.Contain(NetworkZoneQueries.addNetworkZone));
            Assert.That(page.FindAll(".popup-outer"), Is.Empty);
        }

        [Test]
        public async Task EditingNestedZoneRendersCommunicationsAndCancelsChanges()
        {
            NetworkZone source = new() { Id = 2, Name = "Source" };
            NetworkZone destination = new() { Id = 3, Name = "Destination" };
            NetworkZone child = new() { Id = 4, Name = "Child" };
            NetworkZone parent = new()
            {
                Id = 1,
                Name = "Parent",
                Subzones = [child],
                AllowedCommunicationSources = [source],
                AllowedCommunicationDestinations = [destination]
            };
            NetworkZoneService service = new() { NetworkZones = [parent, source, destination, child] };
            await using BunitContext context = CreateContext(service);
            context.Services.GetRequiredService<UserConfig>().MatrixAllowNestedZones = true;
            IRenderedComponent<ZonesConfiguration> page = Render(context);

            service.InvokeOnEditZone(parent);
            page.WaitForAssertion(() => Assert.That(page.FindAll(".popup-outer #name"), Has.Count.EqualTo(1)));
            Assert.Multiple(() =>
            {
                Assert.That(page.Find(".popup-outer #id").GetAttribute("value"), Is.EqualTo("1"));
                Assert.That(page.FindAll("#addIpAddress"), Is.Empty);
                Assert.That(page.FindAll("#addSubzone"), Has.Count.EqualTo(1));
                Assert.That(page.Markup, Does.Contain("Source"));
                Assert.That(page.Markup, Does.Contain("Destination"));
                Assert.That(page.Markup, Does.Contain("Child"));
            });

            page.Find(".popup-outer .popup-close").Click();
            Assert.That(page.FindAll(".popup-outer"), Is.Empty);
            service.InvokeOnEditZone(parent);
            page.WaitForAssertion(() => Assert.That(page.FindAll(".popup-outer #name"), Has.Count.EqualTo(1)));
            page.Find(".popup-outer .custom-modal-footer button.btn-secondary").Click();
            Assert.That(page.FindAll(".popup-outer"), Is.Empty);
        }

        private static void SetField<T>(ZonesConfiguration component, string name, T value) =>
            typeof(ZonesConfiguration).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(component, value);

        private static T GetField<T>(ZonesConfiguration component, string name) =>
            (T)typeof(ZonesConfiguration).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(component)!;

        [Test]
        public async Task AutoCalculatedInternetZoneFailureReloadsAndEnablesRetry()
        {
            NetworkZoneService service = new();
            ZonesConfigurationApiConnection api = new() { ThrowWhenLoadingNetworkZones = true };
            SimulatedGlobalConfig globalConfig = new() { AutoCalculateInternetZone = true };
            int reloads = 0;
            await using BunitContext context = CreateContext(service, api, globalConfig);
            context.Services.GetRequiredService<UserConfig>().User.Roles = [Roles.Admin];
            IRenderedComponent<ZonesConfiguration> page = Render(context, () => { reloads++; return Task.CompletedTask; });

            page.Find("#add-auto-calculated-internet-zone").Click();

            page.WaitForAssertion(() => Assert.That(reloads, Is.EqualTo(1)));
            Assert.That(page.Find("#add-auto-calculated-internet-zone").HasAttribute("disabled"), Is.False);
            Assert.That(api.SentQueries, Does.Contain(NetworkZoneQueries.getNetworkZonesForMatrix));
        }

        [Test]
        public async Task AddingAutoCalculatedInternetZoneReloadsTheMatrix()
        {
            NetworkZoneService service = new();
            ZonesConfigurationApiConnection api = new();
            SimulatedGlobalConfig globalConfig = new() { AutoCalculateInternetZone = true };
            int reloads = 0;
            await using BunitContext context = CreateContext(service, api, globalConfig);
            context.Services.GetRequiredService<UserConfig>().User.Roles = [Roles.Admin];
            IRenderedComponent<ZonesConfiguration> page = Render(context, () => { reloads++; return Task.CompletedTask; });

            SetField(page.Instance, "addingAutoCalculatedInternetZone", true);
            await page.InvokeAsync(() => InvokeTask(page.Instance, "AddAutoCalculatedInternetZone"));
            Assert.That(api.SentQueries, Is.Empty);

            SetField(page.Instance, "addingAutoCalculatedInternetZone", false);
            page.Find("#add-auto-calculated-internet-zone").Click();

            page.WaitForAssertion(() => Assert.That(reloads, Is.EqualTo(1)));
            Assert.That(api.SentQueries, Does.Contain(NetworkZoneQueries.addNetworkZone));
            Assert.That(page.Find("#add-auto-calculated-internet-zone").HasAttribute("disabled"), Is.False);
        }

        [Test]
        public async Task EditingAddressCoverageShowsNoAutoCalculatedCommunicationWarning()
        {
            NetworkZone zone = new() { Id = 5, CriterionId = 1, Name = "Internal" };
            NetworkZoneService service = new() { NetworkZones = [zone] };
            SimulatedGlobalConfig globalConfig = new() { AutoCalculateInternetZone = true };
            await using BunitContext context = CreateContext(service, globalConfig: globalConfig);
            IRenderedComponent<ZonesConfiguration> page = Render(context);

            service.InvokeOnEditZone(zone);
            page.WaitForAssertion(() => Assert.That(page.FindAll(".popup-outer #name"), Has.Count.EqualTo(1)));
            NetworkZoneService.AdditionsDeletions changes = new();
            changes.IpRangesToAdd.Add(kZoneRange);
            SetField(page.Instance, "addDel", changes);
            RenderedComponentRenderExtensions.Render(page, _ => { });

            // communications of the auto-calculated zones survive the recalculation, so there is nothing to warn about
            Assert.That(page.FindAll(".popup-outer .alert-warning"), Is.Empty);
        }

        [Test]
        public async Task FailedZoneMutationsKeepEditorsAvailable()
        {
            NetworkZone existing = new() { Id = 5, CriterionId = 1, Name = "Existing" };
            NetworkZoneService service = new() { NetworkZones = [existing] };
            ZonesConfigurationApiConnection api = new() { ThrowOnQuery = NetworkZoneQueries.addNetworkZone };
            await using BunitContext context = CreateContext(service, api);
            IRenderedComponent<ZonesConfiguration> page = Render(context);

            page.Find(".btn-group.mb-1 button.btn-success").Click();
            page.WaitForAssertion(() => Assert.That(page.FindAll(".popup-outer #name"), Has.Count.EqualTo(1)));
            page.Find(".popup-outer .custom-modal-footer button.btn-primary").Click();
            Assert.That(page.FindAll(".popup-outer"), Has.Count.EqualTo(1));
            Assert.That(api.SentQueries, Does.Contain(NetworkZoneQueries.addNetworkZone));

            service.InvokeOnEditZone(existing);
            page.WaitForAssertion(() => Assert.That(page.Find(".popup-outer #id").GetAttribute("value"), Is.EqualTo("5")));
            api.ThrowOnQuery = NetworkZoneQueries.updateNetworkZone;
            page.Find(".popup-outer .custom-modal-footer button.btn-primary").Click();
            Assert.That(page.FindAll(".popup-outer"), Has.Count.EqualTo(1));
            Assert.That(api.SentQueries, Does.Contain(NetworkZoneQueries.updateNetworkZone));

            service.InvokeOnDeleteZone(existing);
            api.ThrowOnQuery = NetworkZoneQueries.removeNetworkZone;
            await page.InvokeAsync(async () => await InvokeTask(page.Instance, "ExecuteNetworkZoneDeletion"));
            Assert.That(api.SentQueries, Does.Contain(NetworkZoneQueries.removeNetworkZone));
        }

        [Test]
        public async Task CommunicationZoneInputAcceptsUniqueZoneAndRejectsDuplicateOrMissingSelection()
        {
            NetworkZone zone = new() { Id = 5, Name = "Peer" };
            await using BunitContext context = CreateContext(new NetworkZoneService());
            ZonesConfiguration component = Render(context).Instance;
            List<NetworkZone> selected = [];
            MethodInfo method = typeof(ZonesConfiguration).GetMethod("AddCommunicationZone", BindingFlags.Instance | BindingFlags.NonPublic)!;

            object?[] first = [selected, zone, ""];
            Assert.That(method.Invoke(component, first), Is.True);
            Assert.Multiple(() =>
            {
                Assert.That(selected, Is.EqualTo(new[] { zone }));
                Assert.That(first[1], Is.Null);
                Assert.That(first[2], Is.EqualTo("is-valid"));
            });

            object?[] duplicate = [selected, zone, ""];
            Assert.That(method.Invoke(component, duplicate), Is.False);
            Assert.That(duplicate[2], Is.EqualTo("is-invalid"));
            object?[] missing = [selected, null, ""];
            Assert.That(method.Invoke(component, missing), Is.False);
            Assert.That(missing[2], Is.EqualTo("is-invalid"));
        }

        private static async Task InvokeTask(ZonesConfiguration component, string methodName)
        {
            MethodInfo method = typeof(ZonesConfiguration).GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic)!;
            await (Task)method.Invoke(component, null)!;
        }

        [Test]
        [NonParallelizable] // the log is captured by redirecting the process global console output
        public async Task ZoneChangesAreAuditedWithTheUser()
        {
            NetworkZone zone = new() { Id = 5, CriterionId = 1, Name = "Internal" };
            NetworkZoneService service = new() { NetworkZones = [zone] };
            await using BunitContext context = CreateContext(service, globalConfig: new SimulatedGlobalConfig { AutoCalculateInternetZone = true });
            UserConfig userConfig = context.Services.GetRequiredService<UserConfig>();
            userConfig.User.Name = "admin1";
            userConfig.User.Dn = "uid=admin1,dc=fworch";
            IRenderedComponent<ZonesConfiguration> page = Render(context);
            NetworkZoneService.AdditionsDeletions changes = new();
            changes.DestinationZonesToAdd.Add(new NetworkZone { Id = 6, Name = "DMZ" });
            SetField(page.Instance, "addDel", changes);

            string log = await ConsoleOutput.CaptureAsync(() => page.InvokeAsync(async () =>
            {
                SetField(page.Instance, "networkZoneInEdit", new NetworkZone { CriterionId = 1, Name = "New" });
                await InvokeTask(page.Instance, "ExecuteNetworkZoneAddition");
                SetField(page.Instance, "networkZoneInEdit", zone);
                await InvokeTask(page.Instance, "ExecuteNetworkZoneUpdate");
                await InvokeTask(page.Instance, "ExecuteNetworkZoneDeletion");
                await InvokeTask(page.Instance, "AddAutoCalculatedInternetZone");
            }));

            const string kSuffix = " in matrix matrix (id=1) by User: admin1 (DN: uid=admin1,dc=fworch)";
            Assert.Multiple(() =>
            {
                Assert.That(log, Does.Contain("Added zone New (allowed destinations [DMZ (id=6)])" + kSuffix));
                Assert.That(log, Does.Contain("Updated zone Internal (id=5) (allowed destinations [DMZ (id=6)])" + kSuffix));
                Assert.That(log, Does.Contain("Removed zone Internal (id=5)" + kSuffix));
                Assert.That(log, Does.Contain("Added the auto-calculated Internet zone" + kSuffix));
            });
        }

        [Test]
        public async Task UpdatingZoneRefreshesAutoCalculatedInternetZone()
        {
            NetworkZone normalZone = new() { Id = 1, CriterionId = 1, Name = "normal" };
            NetworkZone internetZone = new()
            {
                Id = 2,
                CriterionId = 1,
                IsAutoCalculatedInternetZone = true,
                Name = "Auto-calculated Internet Zone"
            };
            NetworkZoneService networkZoneService = new()
            {
                NetworkZones = [normalZone, internetZone]
            };
            ZonesConfigurationApiConnection apiConnection = new();
            apiConnection.NetworkZones.Add(normalZone);
            apiConnection.NetworkZones.Add(internetZone);
            SimulatedGlobalConfig globalConfig = new()
            {
                AutoCalculateInternetZone = true,
                AutoCalculateUndefinedInternalZone = false
            };
            await using BunitContext context = CreateContext(networkZoneService, apiConnection, globalConfig);
            IRenderedComponent<ZonesConfiguration> page = Render(context);

            networkZoneService.InvokeOnEditZone(normalZone);
            NetworkZoneService.AdditionsDeletions addDel = new();
            addDel.IpRangesToAdd.Add(kZoneRange);
            typeof(ZonesConfiguration)
                .GetField("addDel", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .SetValue(page.Instance, addDel);
            await page.InvokeAsync(async () =>
            {
                Task updateTask = (Task)typeof(ZonesConfiguration)
                    .GetMethod("ExecuteNetworkZoneModifications", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .Invoke(page.Instance, null)!;
                await updateTask;
            });

            // the normal zone is saved, then the existing internet zone is recalculated in place
            Assert.That(apiConnection.SentQueries, Is.EqualTo(new List<string>
            {
                NetworkZoneQueries.updateNetworkZone,
                NetworkZoneQueries.getNetworkZonesForMatrix,
                NetworkZoneQueries.updateNetworkZone
            }));
        }

        [Test]
        public async Task UpdatingZoneCreatesUndefinedInternalZoneWhenOnlyItIsEnabled()
        {
            NetworkZone normalZone = new() { Id = 1, CriterionId = 1, Name = "normal" };
            NetworkZoneService networkZoneService = new() { NetworkZones = [normalZone] };
            ZonesConfigurationApiConnection apiConnection = new();
            apiConnection.NetworkZones.Add(normalZone);
            SimulatedGlobalConfig globalConfig = new()
            {
                AutoCalculateInternetZone = false,
                AutoCalculateUndefinedInternalZone = true
            };
            await using BunitContext context = CreateContext(networkZoneService, apiConnection, globalConfig);
            IRenderedComponent<ZonesConfiguration> page = Render(context);

            await SaveZoneWithChangedAddressCoverage(page, networkZoneService, normalZone);

            Assert.That(apiConnection.SentQueries, Is.EqualTo(new List<string>
            {
                NetworkZoneQueries.updateNetworkZone,
                NetworkZoneQueries.getNetworkZonesForMatrix,
                NetworkZoneQueries.addNetworkZone
            }));
        }

        [Test]
        public async Task UpdatingZoneWithAutoCalculationDisabledRemovesStaleSpecialZones()
        {
            NetworkZone normalZone = new() { Id = 1, CriterionId = 1, Name = "normal" };
            NetworkZone internetZone = new() { Id = 2, CriterionId = 1, IsAutoCalculatedInternetZone = true, Name = "Internet" };
            NetworkZone undefinedInternalZone = new() { Id = 3, CriterionId = 1, IsAutoCalculatedUndefinedInternalZone = true, Name = "Undefined" };
            NetworkZoneService networkZoneService = new() { NetworkZones = [normalZone, internetZone, undefinedInternalZone] };
            ZonesConfigurationApiConnection apiConnection = new();
            apiConnection.NetworkZones.AddRange([normalZone, internetZone, undefinedInternalZone]);
            SimulatedGlobalConfig globalConfig = new()
            {
                AutoCalculateInternetZone = false,
                AutoCalculateUndefinedInternalZone = false
            };
            await using BunitContext context = CreateContext(networkZoneService, apiConnection, globalConfig);
            IRenderedComponent<ZonesConfiguration> page = Render(context);

            await SaveZoneWithChangedAddressCoverage(page, networkZoneService, normalZone);

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.SentQueries.Count(query => query == NetworkZoneQueries.removeNetworkZone), Is.EqualTo(2));
                Assert.That(apiConnection.SentQueries, Does.Not.Contain(NetworkZoneQueries.addNetworkZone));
            });
        }

        private static async Task SaveZoneWithChangedAddressCoverage(IRenderedComponent<ZonesConfiguration> page,
            NetworkZoneService networkZoneService, NetworkZone zone)
        {
            networkZoneService.InvokeOnEditZone(zone);
            NetworkZoneService.AdditionsDeletions addDel = new();
            addDel.IpRangesToAdd.Add(kZoneRange);
            SetField(page.Instance, "addDel", addDel);
            await page.InvokeAsync(async () =>
            {
                Task updateTask = (Task)typeof(ZonesConfiguration)
                    .GetMethod("ExecuteNetworkZoneModifications", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(page.Instance, null)!;
                await updateTask;
            });
        }

        [Test]
        public async Task UpdatingZoneWithoutAddressCoverageChangeDoesNotRefreshAutoCalculatedZones()
        {
            NetworkZone normalZone = new() { Id = 1, CriterionId = 1, Name = "normal" };
            NetworkZone internetZone = new()
            {
                Id = 2,
                CriterionId = 1,
                IsAutoCalculatedInternetZone = true,
                Name = "Auto-calculated Internet Zone"
            };
            NetworkZoneService networkZoneService = new()
            {
                NetworkZones = [normalZone, internetZone]
            };
            ZonesConfigurationApiConnection apiConnection = new();
            apiConnection.NetworkZones.Add(normalZone);
            apiConnection.NetworkZones.Add(internetZone);
            SimulatedGlobalConfig globalConfig = new()
            {
                AutoCalculateInternetZone = true
            };
            await using BunitContext context = CreateContext(networkZoneService, apiConnection, globalConfig);
            IRenderedComponent<ZonesConfiguration> page = Render(context);

            networkZoneService.InvokeOnEditZone(normalZone);
            await page.InvokeAsync(async () =>
            {
                Task updateTask = (Task)typeof(ZonesConfiguration)
                    .GetMethod("ExecuteNetworkZoneModifications", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .Invoke(page.Instance, null)!;
                await updateTask;
            });

            Assert.That(apiConnection.SentQueries, Is.EqualTo(new List<string> { NetworkZoneQueries.updateNetworkZone }));
        }

        [Test]
        public async Task EditingAutoCalculatedZoneHidesIpRangeControls()
        {
            NetworkZone internetZone = new()
            {
                Id = 2,
                CriterionId = 1,
                IsAutoCalculatedInternetZone = true,
                Name = "Auto-calculated Internet Zone",
                IPRanges = kAutoCalculatedZoneRanges
            };
            NetworkZoneService networkZoneService = new()
            {
                NetworkZones = [internetZone]
            };
            await using BunitContext context = CreateContext(networkZoneService);
            IRenderedComponent<ZonesConfiguration> page = Render(context);

            networkZoneService.InvokeOnEditZone(internetZone);

            page.WaitForAssertion(() =>
            {
                Assert.That(page.FindAll("#addIpAddress"), Is.Empty);
                Assert.That(page.FindAll(".badge.bg-danger"), Is.Empty);
            });
        }

        [Test]
        public async Task EditingEmptyAutoCalculatedZoneHidesSubzoneControls()
        {
            NetworkZone undefinedInternalZone = new()
            {
                Id = 2,
                CriterionId = 1,
                IsAutoCalculatedUndefinedInternalZone = true,
                Name = "Auto-calculated Undefined-internal Zone"
            };
            NetworkZoneService networkZoneService = new()
            {
                NetworkZones = [undefinedInternalZone]
            };
            await using BunitContext context = CreateContext(networkZoneService);
            IRenderedComponent<ZonesConfiguration> page = Render(context);

            networkZoneService.InvokeOnEditZone(undefinedInternalZone);

            page.WaitForAssertion(() => Assert.That(page.FindAll("#addSubzone"), Is.Empty));
        }

        [Test]
        public async Task UpdatingAutoCalculatedZoneWithAddressCoverageChangeDoesNotRefreshAutoCalculatedZones()
        {
            NetworkZone undefinedInternalZone = new()
            {
                Id = 2,
                CriterionId = 1,
                IsAutoCalculatedUndefinedInternalZone = true,
                Name = "Auto-calculated Undefined-internal Zone"
            };
            NetworkZoneService networkZoneService = new()
            {
                NetworkZones = [undefinedInternalZone]
            };
            ZonesConfigurationApiConnection apiConnection = new();
            apiConnection.NetworkZones.Add(undefinedInternalZone);
            SimulatedGlobalConfig globalConfig = new()
            {
                AutoCalculateInternetZone = true
            };
            await using BunitContext context = CreateContext(networkZoneService, apiConnection, globalConfig);
            IRenderedComponent<ZonesConfiguration> page = Render(context);

            networkZoneService.InvokeOnEditZone(undefinedInternalZone);
            NetworkZoneService.AdditionsDeletions addDel = new();
            addDel.SubzonesToAdd.Add(new NetworkZone { Id = 3, CriterionId = 1, Name = "subzone" });
            typeof(ZonesConfiguration)
                .GetField("addDel", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .SetValue(page.Instance, addDel);
            await page.InvokeAsync(async () =>
            {
                Task updateTask = (Task)typeof(ZonesConfiguration)
                    .GetMethod("ExecuteNetworkZoneModifications", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .Invoke(page.Instance, null)!;
                await updateTask;
            });

            Assert.That(apiConnection.SentQueries, Is.EqualTo(new List<string> { NetworkZoneQueries.updateNetworkZone }));
        }

        [Test]
        public async Task DeletingZoneDisplaysNoAutoCalculatedZoneCommunicationWarning()
        {
            NetworkZone normalZone = new() { Id = 1, CriterionId = 1, Name = "normal" };
            NetworkZoneService networkZoneService = new()
            {
                NetworkZones = [normalZone]
            };
            SimulatedGlobalConfig globalConfig = new()
            {
                AutoCalculateInternetZone = true
            };
            await using BunitContext context = CreateContext(networkZoneService, globalConfig: globalConfig);
            IRenderedComponent<ZonesConfiguration> page = Render(context);

            networkZoneService.InvokeOnDeleteZone(normalZone);

            page.WaitForAssertion(() => Assert.That(page.FindAll(".popup-outer"), Is.Not.Empty));
            Assert.That(page.FindAll(".alert-warning"), Is.Empty);
        }

        [Test]
        public async Task DeletingAutoCalculatedInternetZone_DoesNotRecreateIt()
        {
            NetworkZone internetZone = new()
            {
                Id = 2,
                CriterionId = 1,
                IsAutoCalculatedInternetZone = true,
                Name = "Auto-calculated Internet Zone"
            };
            NetworkZoneService networkZoneService = new()
            {
                NetworkZones = [internetZone]
            };
            ZonesConfigurationApiConnection apiConnection = new();
            apiConnection.NetworkZones.Add(internetZone);
            SimulatedGlobalConfig globalConfig = new()
            {
                AutoCalculateInternetZone = true
            };
            await using BunitContext context = CreateContext(networkZoneService, apiConnection, globalConfig);
            IRenderedComponent<ZonesConfiguration> page = Render(context);

            networkZoneService.InvokeOnDeleteZone(internetZone);
            await page.InvokeAsync(async () =>
            {
                Task deleteTask = (Task)typeof(ZonesConfiguration)
                    .GetMethod("ExecuteNetworkZoneDeletion", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .Invoke(page.Instance, null)!;
                await deleteTask;
            });

            Assert.That(apiConnection.SentQueries, Is.EqualTo(new List<string> { NetworkZoneQueries.removeNetworkZone }));
        }

        [Test]
        public async Task RecalculationFailureAfterZoneUpdate_ReloadsThePersistedState()
        {
            NetworkZone normalZone = new() { Id = 1, CriterionId = 1, Name = "normal" };
            NetworkZoneService networkZoneService = new()
            {
                NetworkZones = [normalZone]
            };
            ZonesConfigurationApiConnection apiConnection = new()
            {
                ThrowWhenLoadingNetworkZones = true
            };
            SimulatedGlobalConfig globalConfig = new()
            {
                AutoCalculateInternetZone = true
            };
            int configChangedCalls = 0;
            await using BunitContext context = CreateContext(networkZoneService, apiConnection, globalConfig);
            IRenderedComponent<ZonesConfiguration> page = Render(context, () =>
            {
                configChangedCalls++;
                return Task.CompletedTask;
            });

            networkZoneService.InvokeOnEditZone(normalZone);
            NetworkZoneService.AdditionsDeletions changes = new();
            changes.IpRangesToAdd.Add(kZoneRange);
            SetField(page.Instance, "addDel", changes);
            await page.InvokeAsync(async () =>
            {
                Task updateTask = (Task)typeof(ZonesConfiguration)
                    .GetMethod("ExecuteNetworkZoneModifications", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .Invoke(page.Instance, null)!;
                await updateTask;
            });

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.SentQueries.First(), Is.EqualTo(NetworkZoneQueries.updateNetworkZone));
                Assert.That(apiConnection.SentQueries, Does.Contain(NetworkZoneQueries.getNetworkZonesForMatrix));
                Assert.That(configChangedCalls, Is.EqualTo(1));
            });
        }

        [Test]
        public async Task RecalculationFailureAfterZoneDeletion_ReloadsThePersistedState()
        {
            NetworkZone normalZone = new() { Id = 1, CriterionId = 1, Name = "normal" };
            NetworkZoneService networkZoneService = new()
            {
                NetworkZones = [normalZone]
            };
            ZonesConfigurationApiConnection apiConnection = new()
            {
                ThrowWhenLoadingNetworkZones = true
            };
            SimulatedGlobalConfig globalConfig = new()
            {
                AutoCalculateInternetZone = true
            };
            int configChangedCalls = 0;
            await using BunitContext context = CreateContext(networkZoneService, apiConnection, globalConfig);
            IRenderedComponent<ZonesConfiguration> page = Render(context, () =>
            {
                configChangedCalls++;
                return Task.CompletedTask;
            });

            networkZoneService.InvokeOnDeleteZone(normalZone);
            await page.InvokeAsync(async () =>
            {
                Task deleteTask = (Task)typeof(ZonesConfiguration)
                    .GetMethod("ExecuteNetworkZoneDeletion", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .Invoke(page.Instance, null)!;
                await deleteTask;
            });

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.SentQueries.First(), Is.EqualTo(NetworkZoneQueries.removeNetworkZone));
                Assert.That(configChangedCalls, Is.EqualTo(1));
            });
        }

        [Test]
        public async Task SubscribesToTheZoneEventsWhileItIsRendered()
        {
            NetworkZoneService networkZoneService = new();
            await using BunitContext context = CreateContext(networkZoneService);

            Render(context);

            // proves the probe below detects an attached handler, so the dispose tests are meaningful
            Assert.Multiple(() =>
            {
                Assert.That(HasNoSubscribers(networkZoneService, nameof(NetworkZoneService.OnEditZone)), Is.False);
                Assert.That(HasNoSubscribers(networkZoneService, nameof(NetworkZoneService.OnDeleteZone)), Is.False);
            });
            Assert.DoesNotThrow(() => networkZoneService.InvokeOnEditZone(new NetworkZone { Id = 5 }));
        }

        [Test]
        public async Task DisposingDetachesTheEditZoneHandler()
        {
            NetworkZoneService networkZoneService = new();
            await using BunitContext context = CreateContext(networkZoneService);
            IRenderedComponent<ZonesConfiguration> page = Render(context);

            page.Instance.Dispose();

            // an attached handler would still run against the disposed component and re-render it
            Assert.DoesNotThrow(() => networkZoneService.InvokeOnEditZone(new NetworkZone { Id = 5 }));
            Assert.That(HasNoSubscribers(networkZoneService, nameof(NetworkZoneService.OnEditZone)), Is.True);
        }

        [Test]
        public async Task DisposingDetachesTheDeleteZoneHandler()
        {
            NetworkZoneService networkZoneService = new();
            await using BunitContext context = CreateContext(networkZoneService);
            IRenderedComponent<ZonesConfiguration> page = Render(context);

            page.Instance.Dispose();

            Assert.DoesNotThrow(() => networkZoneService.InvokeOnDeleteZone(new NetworkZone { Id = 5 }));
            Assert.That(HasNoSubscribers(networkZoneService, nameof(NetworkZoneService.OnDeleteZone)), Is.True);
        }

        [Test]
        public async Task RenderingThePageRepeatedlyDoesNotAccumulateHandlers()
        {
            // this is the actual leak: the service outlives the page, so every visit used to leave
            // another handler behind that kept the disposed page and its zone data alive
            NetworkZoneService networkZoneService = new();
            await using BunitContext context = CreateContext(networkZoneService);

            for (int visit = 0; visit < 3; visit++)
            {
                IRenderedComponent<ZonesConfiguration> page = Render(context);
                page.Instance.Dispose();
            }

            Assert.Multiple(() =>
            {
                Assert.That(HasNoSubscribers(networkZoneService, nameof(NetworkZoneService.OnEditZone)), Is.True);
                Assert.That(HasNoSubscribers(networkZoneService, nameof(NetworkZoneService.OnDeleteZone)), Is.True);
            });
        }

        private static bool HasNoSubscribers(NetworkZoneService service, string eventName)
        {
            System.Reflection.FieldInfo? field = typeof(NetworkZoneService)
                .GetField(eventName, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            return field?.GetValue(service) is not Delegate handler || handler.GetInvocationList().Length == 0;
        }
    }
}
