using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Data;
using FWO.DeviceAutoDiscovery;
using FWO.Test.Mocks;
using MailKit.Security;
using NUnit.Framework;
using System.Net;
using System.Reflection;

namespace FWO.Test
{
    [TestFixture]
    internal class AutoDiscoveryFortiManagerRunTest
    {
        private sealed class DiscoveryApi : SimulatedApiConnection
        {
            public List<string> Queries { get; } = [];

            public override Task<T> SendQueryAsync<T>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                Queries.Add(query);
                object result = query == DeviceQueries.getManagementsDetails ? new List<Management>() : new ReturnId { UpdatedId = 1 };
                return Task.FromResult((T)result);
            }
        }

        private sealed class TestDiscovery : AutoDiscoveryFortiManager
        {
            private readonly StubFortiManagerClient client;

            public TestDiscovery(Management management, DiscoveryApi api, StubFortiManagerClient client) : base(management, api, true)
            {
                this.client = client;
            }

            protected override FortiManagerClient CreateFortiManagerClient() => client;
        }

        private static Management CreateManagement(string typeName = "FortiManager") => new()
        {
            Id = 1,
            Name = "fm",
            Hostname = "fortimanager.test",
            Port = 443,
            DeviceType = new DeviceType { Id = 12, Name = typeName },
            ImportCredential = new Credential { ImportUser = "api" }
        };

        private static TestDiscovery CreateDiscovery(Management management, DiscoveryApi api, DiscoveryHttpHandler handler) =>
            new(management, api, new StubFortiManagerClient(management, handler));

        [Test]
        public async Task Run_DiscoversCustomAdomVdomsAndUpdatesMissingManagerUid()
        {
            Management management = CreateManagement();
            DiscoveryApi api = new();
            DiscoveryHttpHandler handler = new();
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"session":"session"}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"result":[{"data":[{"name":"prod","uuid":"adom-uid"},{"name":"rootp","uuid":"predefined"}]}]}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"result":[{"data":[{"name":"firewall","hostname":"gw.example","vdom":[{"name":"root"}]}]}]}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"result":[{"data":[]}]}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, "{}"));
            TestDiscovery discovery = CreateDiscovery(management, api, handler);

            List<Management> changes = await discovery.Run();

            Assert.Multiple(() =>
            {
                Assert.That(changes, Has.Count.EqualTo(1));
                Assert.That(changes[0].Name, Is.EqualTo("fm_prod"));
                Assert.That(changes[0].Uid, Is.EqualTo("adom-uid"));
                Assert.That(changes[0].Devices.Single().Name, Is.EqualTo("firewall_root"));
                Assert.That(changes[0].Devices.Single().Uid, Is.EqualTo("firewall_root"));
                Assert.That(management.Uid, Is.EqualTo("fm"));
                Assert.That(management.IsSupermanager, Is.True);
                Assert.That(api.Queries, Does.Contain(DeviceQueries.updateManagementUid));
                Assert.That(handler.Requests.Last().Body, Does.Contain("/sys/logout"));
            });
        }

        [Test]
        public async Task Run_EmptyAdomsAndFailedLogoutReturnNoChanges()
        {
            Management management = CreateManagement();
            management.Uid = "known";
            DiscoveryHttpHandler handler = new();
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"session":"session"}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"result":[{"data":[]}]}"""));
            handler.Responses.Enqueue((HttpStatusCode.BadRequest, "{}"));
            TestDiscovery discovery = CreateDiscovery(management, new DiscoveryApi(), handler);

            Assert.That(await discovery.Run(), Is.Empty);
            Assert.That(handler.Requests, Has.Count.EqualTo(3));
        }

        [Test]
        public async Task Run_RejectsBadLoginAndCancellation()
        {
            Management management = CreateManagement();
            DiscoveryHttpHandler handler = new();
            handler.Responses.Enqueue((HttpStatusCode.Unauthorized, "{}"));
            TestDiscovery discovery = CreateDiscovery(management, new DiscoveryApi(), handler);
            await Assert.ThrowsAsync<AuthenticationException>(() => discovery.Run());

            using CancellationTokenSource canceled = new();
            canceled.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => discovery.Run(canceled.Token));
            Assert.That(handler.Requests, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task Run_OtherDeviceTypeDoesNotConnect()
        {
            Management management = CreateManagement("other");
            DiscoveryHttpHandler handler = new();
            TestDiscovery discovery = CreateDiscovery(management, new DiscoveryApi(), handler);
            Assert.That(await discovery.Run(), Is.Empty);
            Assert.That(handler.Requests, Is.Empty);
        }

        [Test]
        public async Task BuildAdomDeviceVdomStructure_ExpandsPhysicalDevicesAndHandlesFailedQuery()
        {
            Management management = CreateManagement();
            DiscoveryHttpHandler handler = new();
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"result":[{"data":[{"name":"firewall","hostname":"gw.example","vdom":[{"name":"root"},{"name":"guest"}]}]}]}"""));
            handler.Responses.Enqueue((HttpStatusCode.BadRequest, "{}"));
            StubFortiManagerClient client = new(management, handler);
            TestDiscovery discovery = new(management, new DiscoveryApi(), client);
            List<Adom> adoms = [new Adom { Name = "prod" }, new Adom { Name = "unavailable" }];

            await discovery.BuildAdomDeviceVdomStructure("session", adoms, client);

            Assert.Multiple(() =>
            {
                Assert.That(adoms[0].DeviceList.Select(device => device.Name), Is.EquivalentTo(["firewall_root", "firewall_guest"]));
                Assert.That(adoms[0].DeviceList.All(device => device.Hostname == "gw.example"), Is.True);
                Assert.That(adoms[1].DeviceList, Is.Empty);
            });

            List<FortiGate> additional = [];
            discovery.BuildAdomDeviceVdomStructurePerPhysicalDevice(new FortiGate { Name = "no-vdoms", VdomList = null! }, additional);
            Assert.That(additional, Is.Empty);
            using CancellationTokenSource canceled = new();
            canceled.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => discovery.BuildAdomDeviceVdomStructure("session", adoms, client, canceled.Token));
        }

        [Test]
        public void DefaultClientFactory_CreatesFortiManagerClient()
        {
            AutoDiscoveryFortiManager discovery = new(CreateManagement(), new DiscoveryApi(), true);
            MethodInfo factory = typeof(AutoDiscoveryFortiManager).GetMethod("CreateFortiManagerClient", BindingFlags.Instance | BindingFlags.NonPublic)!;
            Assert.That(factory.Invoke(discovery, null), Is.TypeOf<FortiManagerClient>());
        }
    }
}
