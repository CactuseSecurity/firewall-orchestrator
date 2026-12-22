using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Data;
using FWO.DeviceAutoDiscovery;
using NUnit.Framework;
using System.Text.Json;

namespace FWO.Test
{
    [TestFixture]
    internal class AutoDiscoveryBaseTest
    {
        private sealed class DiscoveryApi : SimulatedApiConnection
        {
            public List<Management> Existing { get; set; } = [];
            public bool FailManagementLookup { get; set; }
            public bool CancelManagementLookup { get; set; }

            public override Task<T> SendQueryAsync<T>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                if (query == DeviceQueries.getManagementsDetails)
                {
                    if (CancelManagementLookup)
                    {
                        throw new OperationCanceledException("management lookup canceled");
                    }
                    if (FailManagementLookup)
                    {
                        throw new InvalidOperationException("lookup failed");
                    }
                    return Task.FromResult((T)(object)Existing);
                }
                return base.SendQueryAsync<T>(query, variables, operationName, chunkingOptions);
            }
        }

        private static Management CreateSuper(string type = "CheckPoint") => new()
        {
            Id = 1,
            Name = "super",
            Hostname = "manager.example",
            Port = 443,
            DeviceType = new DeviceType { Id = 13, Name = type },
            ImportCredential = new Credential { Id = 7, Name = "import" }
        };

        [TestCase("FortiManager")]
        [TestCase("CheckPoint")]
        [TestCase("Check Point")]
        [TestCase("Azure")]
        public async Task Run_PropagatesCancellationForSupportedManagers(string type)
        {
            AutoDiscoveryBase discovery = new(CreateSuper(type), new DiscoveryApi(), true);
            using CancellationTokenSource canceled = new();
            canceled.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => discovery.Run(canceled.Token));
        }

        [Test]
        public void Run_RejectsUnsupportedManagerType()
        {
            AutoDiscoveryBase discovery = new(CreateSuper("unknown"), new DiscoveryApi(), true);
            Assert.Throws<NotSupportedException>(() => discovery.Run());
        }

        [Test]
        public async Task GetDeltas_ReturnsAddedDeletedAndChangedGateways()
        {
            Management existing = new() { Id = 4, Name = "domain", ConfigPath = "domain", SuperManagerId = 1 };
            existing.Devices = [new Device { Name = "same", Uid = "same" }, new Device { Name = "removed", Uid = "removed" }];
            Management discovered = new() { Name = "domain", ConfigPath = "domain", SuperManagerId = 1 };
            discovered.Devices = [new Device { Name = "same", Uid = "same" }, new Device { Name = "added", Uid = "added" }];
            Management vanished = new() { Id = 5, Name = "vanished", ConfigPath = "vanished", SuperManagerId = 1 };
            Management disabled = new() { Id = 6, Name = "disabled", ConfigPath = "disabled", SuperManagerId = 1, ImportDisabled = true };
            DiscoveryApi api = new() { Existing = [existing, vanished, disabled] };
            AutoDiscoveryBase discovery = new(CreateSuper(), api, true);

            List<Management> changes = await discovery.GetDeltas([discovered]);

            Assert.Multiple(() =>
            {
                Assert.That(changes, Does.Contain(existing));
                Assert.That(existing.Devices.Select(device => device.Name), Is.EquivalentTo(["added", "removed"]));
                Assert.That(existing.Devices.Single(device => device.Name == "removed").Delete, Is.True);
                Assert.That(changes, Does.Contain(vanished));
                Assert.That(vanished.Delete, Is.True);
                Assert.That(changes, Does.Not.Contain(disabled));
            });
        }

        [Test]
        public async Task GetDeltas_ReportsNewAndDisabledManagementsButSkipsGlobal()
        {
            Management stored = new() { Id = 4, Name = "disabled", ConfigPath = "disabled", SuperManagerId = 1, ImportDisabled = true };
            Management discoveredDisabled = new() { Name = "disabled", ConfigPath = "disabled", SuperManagerId = 1 };
            Management added = new() { Name = "added", ConfigPath = "added", SuperManagerId = 1 };
            Management global = new() { Name = "global", ConfigPath = "global", SuperManagerId = 1 };
            DiscoveryApi api = new() { Existing = [stored] };
            AutoDiscoveryBase discovery = new(CreateSuper(), api, true);

            List<Management> changes = await discovery.GetDeltas([discoveredDisabled, added, global]);

            Assert.Multiple(() =>
            {
                Assert.That(changes, Does.Contain(stored));
                Assert.That(changes, Does.Contain(added));
                Assert.That(changes, Does.Not.Contain(global));
                Assert.That(added.Delete, Is.False);
            });
        }

        [Test]
        public async Task GetDeltas_ThrowsWhenStoredManagementLookupFails()
        {
            AutoDiscoveryBase discovery = new(CreateSuper(), new DiscoveryApi { FailManagementLookup = true }, true);
            DiscoveryProcessingException? error = await Assert.ThrowsAsync<DiscoveryProcessingException>(
                () => discovery.GetDeltas([new Management { Name = "new" }]));
            Assert.That(error?.InnerException, Is.TypeOf<InvalidOperationException>());
        }

        [Test]
        public async Task GetDeltas_PropagatesCanceledManagementLookup()
        {
            AutoDiscoveryBase discovery = new(CreateSuper(), new DiscoveryApi { CancelManagementLookup = true }, true);

            OperationCanceledException? error = await Assert.ThrowsAsync<OperationCanceledException>(() => discovery.GetDeltas([]));

            Assert.That(error?.Message, Is.EqualTo("management lookup canceled"));
        }

        [Test]
        public void ConvertToActions_CoversManagementAndGatewayTransitions()
        {
            AutoDiscoveryBase discovery = new(CreateSuper(), new DiscoveryApi(), true);
            Management deleted = new() { Id = 3, Delete = true, Devices = [new Device { Id = 31 }] };
            Management added = new() { Name = "new", ConfigPath = "new", DeviceType = null!, Devices = [new Device { Name = "new-gateway" }] };
            Management changed = new()
            {
                Id = 4,
                Name = "existing",
                ImportDisabled = true,
                Devices =
                [
                    new Device { Id = 41, Delete = true },
                    new Device { Id = 42, ImportDisabled = true },
                    new Device { Name = "additional" }
                ]
            };

            List<ActionItem> actions = discovery.ConvertToActions([deleted, added, changed]);

            Assert.Multiple(() =>
            {
                Assert.That(actions.Select(action => action.ActionType), Is.EquivalentTo(
                [
                    nameof(ActionCode.DeleteManagement), nameof(ActionCode.DeleteGateway), nameof(ActionCode.AddManagement),
                    nameof(ActionCode.AddGatewayToNewManagement), nameof(ActionCode.ReactivateManagement),
                    nameof(ActionCode.DeleteGateway), nameof(ActionCode.ReactivateGateway), nameof(ActionCode.AddGatewayToExistingManagement)
                ]));
                Assert.That(JsonSerializer.Deserialize<Management>(actions.Single(action => action.ActionType == nameof(ActionCode.AddManagement)).JsonData!.ToString()!)!.ImportCredential.Id, Is.EqualTo(7));
                Assert.That(added.Devices.Single().Management.Id, Is.Zero);
                Assert.That(changed.Devices.Last().Management.Id, Is.EqualTo(4));
            });
        }
    }
}
