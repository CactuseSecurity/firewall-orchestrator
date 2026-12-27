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
    internal class AutoDiscoveryCpMdsTest
    {
        private sealed class DiscoveryApi : SimulatedApiConnection
        {
            public List<string> Queries { get; } = [];
            public List<Management> ExistingManagements { get; set; } = [];

            public override Task<T> SendQueryAsync<T>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                Queries.Add(query);
                object result = query == DeviceQueries.getManagementsDetails ? ExistingManagements : new ReturnId { UpdatedId = 1 };
                return Task.FromResult((T)result);
            }
        }

        private sealed class TestDiscovery : AutoDiscoveryCpMds
        {
            private readonly StubCheckPointClient client;

            public TestDiscovery(Management management, DiscoveryApi api, StubCheckPointClient client) : base(management, api, true)
            {
                this.client = client;
            }

            protected override CheckPointClient CreateCheckPointClient(Management management) => client;
            public Task<List<CpDevice>> Managers(string session) => GetManagers(client, session);
            public Task<string> ManagementUid(string session, string hostname) => GetMgmUid(client, session, hostname);
            public static Task<string> GlobalUid(CheckPointClient client, string session) => GetGlobalDomainUid(client, session);
        }

        private static Management CreateManagement(int typeId = 13, string typeName = "Check Point")
        {
            Management management = new()
            {
                Id = 1,
                Name = "mds",
                Hostname = "127.0.0.1",
                Port = 443,
                DeviceType = new DeviceType { Id = typeId, Name = typeName },
                ImportCredential = new Credential { ImportUser = "api" }
            };
            return management;
        }

        private static TestDiscovery CreateDiscovery(Management management, DiscoveryApi api, DiscoveryHttpHandler handler) =>
            new(management, api, new StubCheckPointClient(management, handler));

        private const string kDevices = """{"objects":[{"name":"manager","uid":"manager-uid","type":"checkpoint-host","ipv4-address":"127.0.0.1"},{"name":"gateway","uid":"gateway-uid","type":"simple-gateway"},{"name":"member","uid":"member-uid","type":"cluster-member"}]}""";

        [TestCase("""{"total":0}""")]
        [TestCase("""{"objects":[{"uid":"domain-uid"}],"total":1}""")]
        public async Task Run_MalformedDomainInventoryCannotDeleteStoredDomain(string domainResponse)
        {
            Management management = CreateManagement();
            management.Uid = "stored-uid";
            management.DomainUid = "stored-domain-uid";
            DiscoveryApi api = new() { ExistingManagements = [new Management { Name = "mds__domain-1", ConfigPath = "domain-1", SuperManagerId = management.Id, Devices = [new Device { Name = "gateway", Uid = "gateway-uid" }] }] };
            DiscoveryHttpHandler handler = new();
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"sid":"main"}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, domainResponse));
            handler.Responses.Enqueue((HttpStatusCode.OK, "{}"));

            await Assert.ThrowsAsync<InvalidOperationException>(() => CreateDiscovery(management, api, handler).Run());
            Assert.That(api.Queries, Does.Not.Contain(DeviceQueries.getManagementsDetails));
        }

        [Test]
        public async Task Run_MissingGatewayObjectsCannotDeleteStoredGateway()
        {
            Management management = CreateManagement();
            management.Uid = "stored-uid";
            management.DomainUid = "stored-domain-uid";
            DiscoveryApi api = new() { ExistingManagements = [new Management { Name = "mds__domain-1", ConfigPath = "domain-1", SuperManagerId = management.Id, Devices = [new Device { Name = "gateway", Uid = "gateway-uid" }] }] };
            DiscoveryHttpHandler handler = new();
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"sid":"main"}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"objects":[{"name":"domain-1","uid":"domain-uid"}],"total":1}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"sid":"domain"}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"total":0}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, "{}"));
            handler.Responses.Enqueue((HttpStatusCode.OK, "{}"));

            await Assert.ThrowsAsync<InvalidOperationException>(() => CreateDiscovery(management, api, handler).Run());
            Assert.That(api.Queries, Does.Not.Contain(DeviceQueries.getManagementsDetails));
        }

        [Test]
        public void Run_CancellationAfterFirstDomainPageLogsOutWithoutRequestingNextPage()
        {
            Management management = CreateManagement();
            management.Uid = "stored-uid";
            management.DomainUid = "stored-domain-uid";
            DiscoveryApi api = new();
            using CancellationTokenSource cancellation = new();
            DiscoveryHttpHandler handler = new();
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"sid":"main"}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"objects":[{"name":"domain-1","uid":"domain-1"}],"total":2}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, "{}"));
            handler.AfterResponse = request => { if (request.Path == "/web_api/show-domains") cancellation.Cancel(); };

            Assert.That(async () => await CreateDiscovery(management, api, handler).Run(cancellation.Token),
                Throws.InstanceOf<OperationCanceledException>());
            Assert.Multiple(() =>
            {
                Assert.That(handler.Requests.Count(request => request.Path == "/web_api/show-domains"), Is.EqualTo(1));
                Assert.That(handler.Requests.Count(request => request.Path == "/web_api/logout"), Is.EqualTo(1));
                Assert.That(api.Queries, Does.Not.Contain(DeviceQueries.getManagementsDetails));
            });
        }

        [Test]
        public async Task Run_MdsDiscoversDomainsAndGatewaysThenLogsOut()
        {
            Management management = CreateManagement();
            DiscoveryApi api = new();
            DiscoveryHttpHandler handler = new();
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"sid":"main"}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"sid":"system"}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"objects":[{"name":"mds","uid":"mds-uid"}]}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, "{}"));
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"objects":[{"name":"domain-1","uid":"domain-uid"},{"name":"https://invalid.example","uid":"rejected"}]}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"sid":"domain"}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, kDevices));
            handler.Responses.Enqueue((HttpStatusCode.OK, kDevices));
            handler.Responses.Enqueue((HttpStatusCode.OK, "{}"));
            handler.Responses.Enqueue((HttpStatusCode.OK, "{}"));
            TestDiscovery discovery = CreateDiscovery(management, api, handler);

            List<Management> changes = await discovery.Run();

            Assert.Multiple(() =>
            {
                Assert.That(changes, Has.Count.EqualTo(1));
                Assert.That(changes[0].Name, Is.EqualTo("mds__domain-1"));
                Assert.That(changes[0].Uid, Is.EqualTo("manager-uid"));
                Assert.That(changes[0].Devices.Select(device => device.Name), Is.EqualTo(new List<string> { "gateway" }));
                Assert.That(management.Uid, Is.EqualTo("mds-uid"));
                Assert.That(api.Queries, Does.Contain(DeviceQueries.updateManagementUids));
                Assert.That(handler.Requests.Count(request => request.Path == "/web_api/logout"), Is.EqualTo(3));
            });
        }

        [Test]
        public async Task Run_StandaloneManagementCreatesChildWithoutSupermanager()
        {
            Management management = CreateManagement(DeviceTypeIds.kCheckPointR8x);
            management.Uid = "known-uid";
            DiscoveryApi api = new();
            DiscoveryHttpHandler handler = new();
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"sid":"main"}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"sid":"domain"}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, kDevices));
            handler.Responses.Enqueue((HttpStatusCode.OK, kDevices));
            handler.Responses.Enqueue((HttpStatusCode.OK, "{}"));
            handler.Responses.Enqueue((HttpStatusCode.BadRequest, "{}"));
            TestDiscovery discovery = CreateDiscovery(management, api, handler);

            List<Management> changes = await discovery.Run();

            Assert.Multiple(() =>
            {
                Assert.That(changes.Single().Name, Is.EqualTo("mds"));
                Assert.That(changes.Single().SuperManagerId, Is.Null);
                Assert.That(changes.Single().ConfigPath, Is.Empty);
                Assert.That(changes.Single().IsSupermanager, Is.False);
                Assert.That(api.Queries, Does.Not.Contain(DeviceQueries.updateManagementUids));
            });
        }

        [Test]
        public async Task Run_AcceptsCheckPointNamesAndIgnoresUnsupportedNames()
        {
            foreach (string typeName in new[] { "CheckPoint", "Check Point" })
            {
                Management management = CreateManagement(typeName: typeName);
                DiscoveryHttpHandler handler = new();
                EnqueueSuccessfulMdsResponses(handler);
                TestDiscovery discovery = CreateDiscovery(management, new DiscoveryApi(), handler);

                List<Management> changes = await discovery.Run();

                Assert.Multiple(() =>
                {
                    Assert.That(changes.Single().Name, Is.EqualTo("mds__domain-1"));
                    Assert.That(handler.Requests, Is.Not.Empty);
                });
            }

            Management unsupportedManagement = CreateManagement(typeName: "FortiManager");
            DiscoveryHttpHandler unsupportedHandler = new();
            TestDiscovery unsupportedDiscovery = CreateDiscovery(unsupportedManagement, new DiscoveryApi(), unsupportedHandler);
            await Assert.ThrowsAsync<NotSupportedException>(() => unsupportedDiscovery.Run());
            Assert.That(unsupportedHandler.Requests, Is.Empty);

            Management nullManagement = CreateManagement();
            TestDiscovery nullDiscovery = CreateDiscovery(nullManagement, new DiscoveryApi(), new DiscoveryHttpHandler());
            nullDiscovery.SuperManagement = null!;
            await Assert.ThrowsAsync<InvalidOperationException>(() => nullDiscovery.Run());
        }

        [Test]
        public async Task Run_ThrowsWhenAllReturnedDomainsAreRejected()
        {
            Management management = CreateManagement();
            management.Uid = "known-uid";
            management.DomainUid = "known-domain-uid";
            DiscoveryApi api = new();
            DiscoveryHttpHandler handler = new();
            handler.Responses.Enqueue((HttpStatusCode.OK, "{\"sid\":\"main\"}"));
            handler.Responses.Enqueue((HttpStatusCode.OK, "{\"objects\":[{\"name\":\"https://invalid.example\",\"uid\":\"rejected\"}]}"));
            handler.Responses.Enqueue((HttpStatusCode.OK, "{}"));
            TestDiscovery discovery = CreateDiscovery(management, api, handler);

            await Assert.ThrowsAsync<InvalidOperationException>(() => discovery.Run());
            Assert.That(api.Queries, Does.Not.Contain(DeviceQueries.getManagementsDetails));
        }

        [Test]
        public async Task Run_ThrowsWhenDomainQueryFails()
        {
            Management management = CreateManagement();
            management.Uid = "known-uid";
            management.DomainUid = "known-domain-uid";
            DiscoveryHttpHandler handler = new();
            handler.Responses.Enqueue((HttpStatusCode.OK, "{\"sid\":\"main\"}"));
            handler.Responses.Enqueue((HttpStatusCode.Forbidden, "{}"));
            handler.Responses.Enqueue((HttpStatusCode.OK, "{}"));
            TestDiscovery discovery = CreateDiscovery(management, new DiscoveryApi(), handler);

            await Assert.ThrowsAsync<InvalidOperationException>(() => discovery.Run());
        }

        [Test]
        public async Task Run_ThrowsWhenMdsReportsNoDomains()
        {
            Management management = CreateManagement();
            management.Uid = "stored-uid";
            management.DomainUid = "known-domain-uid";
            DiscoveryHttpHandler handler = new();
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"sid":"main"}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"objects":[],"total":0}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, "{}"));
            DiscoveryApi api = new();
            TestDiscovery discovery = CreateDiscovery(management, api, handler);

            InvalidOperationException? error = await Assert.ThrowsAsync<InvalidOperationException>(() => discovery.Run());
            Assert.That(error?.Message, Does.Contain("reported no domains"));
            Assert.That(api.Queries, Does.Not.Contain(DeviceQueries.getManagementsDetails));
            Assert.That(handler.Requests.Count(request => request.Path == "/web_api/logout"), Is.EqualTo(1));
        }

        [Test]
        public async Task Run_ThrowsWhenDomainGatewayQueryFails()
        {
            Management management = CreateManagement();
            management.Uid = "known-uid";
            management.DomainUid = "known-domain-uid";
            DiscoveryHttpHandler handler = new();
            handler.Responses.Enqueue((HttpStatusCode.OK, "{\"sid\":\"main\"}"));
            handler.Responses.Enqueue((HttpStatusCode.OK, "{\"objects\":[{\"name\":\"domain-1\",\"uid\":\"domain-uid\"}]}"));
            handler.Responses.Enqueue((HttpStatusCode.OK, "{\"sid\":\"domain\"}"));
            handler.Responses.Enqueue((HttpStatusCode.InternalServerError, "{}"));
            handler.Responses.Enqueue((HttpStatusCode.OK, "{}"));
            handler.Responses.Enqueue((HttpStatusCode.OK, "{}"));
            DiscoveryApi api = new();
            TestDiscovery discovery = CreateDiscovery(management, api, handler);

            await Assert.ThrowsAsync<InvalidOperationException>(() => discovery.Run());
            Assert.Multiple(() =>
            {
                Assert.That(handler.Requests.Count(request => request.Path == "/web_api/logout"), Is.EqualTo(2));
                Assert.That(api.Queries, Does.Not.Contain(DeviceQueries.getManagementsDetails));
            });
        }

        [Test]
        public async Task Run_ThrowsWhenSecondGatewayQueryFailsWithoutLeakingSession()
        {
            Management management = CreateManagement();
            management.Uid = "known-uid";
            management.DomainUid = "known-domain-uid";
            DiscoveryHttpHandler handler = new();
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"sid":"main"}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"objects":[{"name":"domain-1","uid":"domain-uid"}]}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"sid":"secret-domain-session"}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, kDevices));
            handler.Responses.Enqueue((HttpStatusCode.InternalServerError, "{}"));
            handler.Responses.Enqueue((HttpStatusCode.OK, "{}"));
            handler.Responses.Enqueue((HttpStatusCode.OK, "{}"));
            DiscoveryApi api = new();
            TestDiscovery discovery = CreateDiscovery(management, api, handler);

            InvalidOperationException? error = await Assert.ThrowsAsync<InvalidOperationException>(() => discovery.Run());

            Assert.Multiple(() =>
            {
                Assert.That(error?.Message, Does.Contain("mds__domain-1"));
                Assert.That(error?.Message, Does.Not.Contain("secret-domain-session"));
                Assert.That(handler.Requests.Count(request => request.Path == "/web_api/logout"), Is.EqualTo(2));
                Assert.That(api.Queries, Does.Not.Contain(DeviceQueries.getManagementsDetails));
            });
        }

        [Test]
        public async Task Run_UnsupportedCheckPointDeviceTypeThrowsWithoutDeltaCalculation()
        {
            Management management = CreateManagement(typeId: 999);
            management.Uid = "known-uid";
            management.DomainUid = "known-domain-uid";
            DiscoveryHttpHandler handler = new();
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"sid":"main"}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, "{}"));
            DiscoveryApi api = new();

            TestDiscovery discovery = CreateDiscovery(management, api, handler);
            await Assert.ThrowsAsync<NotSupportedException>(() => discovery.Run());

            Assert.Multiple(() =>
            {
                Assert.That(handler.Requests.Select(request => request.Path),
                    Is.EqualTo(new List<string> { "/web_api/login", "/web_api/logout" }));
                Assert.That(api.Queries, Does.Not.Contain(DeviceQueries.getManagementsDetails));
            });
        }

        [Test]
        public async Task Managers_ThrowsWhenDeviceQueryFails()
        {
            Management management = CreateManagement();
            DiscoveryHttpHandler handler = new();
            handler.Responses.Enqueue((HttpStatusCode.InternalServerError, "{}"));
            TestDiscovery discovery = CreateDiscovery(management, new DiscoveryApi(), handler);

            await Assert.ThrowsAsync<InvalidOperationException>(() => discovery.Managers("session"));
        }

        [Test]
        public async Task Run_FailedMdsUidLookupWritesNoUidAndDiscoversDomains()
        {
            Management management = CreateManagement();
            DiscoveryHttpHandler handler = new();
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"sid":"main"}"""));
            handler.Responses.Enqueue((HttpStatusCode.Forbidden, "{}"));
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"objects":[{"name":"domain-1","uid":"domain-uid"}]}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"sid":"domain"}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, kDevices));
            handler.Responses.Enqueue((HttpStatusCode.OK, kDevices));
            handler.Responses.Enqueue((HttpStatusCode.OK, "{}"));
            handler.Responses.Enqueue((HttpStatusCode.OK, "{}"));
            DiscoveryApi api = new();
            TestDiscovery discovery = CreateDiscovery(management, api, handler);

            List<Management> changes = await discovery.Run();
            Assert.Multiple(() =>
            {
                Assert.That(management.Uid, Is.Null.Or.Empty);
                Assert.That(api.Queries, Does.Not.Contain(DeviceQueries.updateManagementUids));
                Assert.That(changes.Single().Name, Is.EqualTo("mds__domain-1"));
                Assert.That(handler.Requests.Count(request => request.Path == "/web_api/logout"), Is.EqualTo(2));
            });
        }

        [Test]
        public async Task Run_StandaloneWithoutManagerUidStillDiscoversGateways()
        {
            Management management = CreateManagement(DeviceTypeIds.kCheckPointR8x);
            DiscoveryHttpHandler handler = new();
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"sid":"main"}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"objects":[]}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"sid":"domain"}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"objects":[]}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"objects":[{"name":"gateway","uid":"gateway-uid","type":"simple-gateway"}]}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, "{}"));
            handler.Responses.Enqueue((HttpStatusCode.OK, "{}"));
            DiscoveryApi api = new();

            List<Management> changes = await CreateDiscovery(management, api, handler).Run();

            Assert.Multiple(() =>
            {
                Assert.That(changes.Single().Devices.Single().Uid, Is.EqualTo("gateway-uid"));
                Assert.That(api.Queries, Does.Not.Contain(DeviceQueries.updateManagementUids));
                Assert.That(handler.Requests.Count(request => request.Path == "/web_api/logout"), Is.EqualTo(2));
            });
        }

        private static void EnqueueSuccessfulMdsResponses(DiscoveryHttpHandler handler)
        {
            handler.Responses.Enqueue((HttpStatusCode.OK, "{\"sid\":\"main\"}"));
            handler.Responses.Enqueue((HttpStatusCode.OK, "{\"sid\":\"system\"}"));
            handler.Responses.Enqueue((HttpStatusCode.OK, "{\"objects\":[{\"name\":\"mds\",\"uid\":\"mds-uid\"}]}"));
            handler.Responses.Enqueue((HttpStatusCode.OK, "{}"));
            handler.Responses.Enqueue((HttpStatusCode.OK, "{\"objects\":[{\"name\":\"domain-1\",\"uid\":\"domain-uid\"}]}"));
            handler.Responses.Enqueue((HttpStatusCode.OK, "{\"sid\":\"domain\"}"));
            handler.Responses.Enqueue((HttpStatusCode.OK, "{\"objects\":[]}"));
            handler.Responses.Enqueue((HttpStatusCode.OK, "{\"objects\":[]}"));
            handler.Responses.Enqueue((HttpStatusCode.OK, "{}"));
            handler.Responses.Enqueue((HttpStatusCode.OK, "{}"));
        }

        [Test]
        public async Task Run_RepeatedMdsRunsWithoutDomainUidLookUpAndWriteUidOnlyOnce()
        {
            Management management = CreateManagement();
            DiscoveryApi api = new();
            DiscoveryHttpHandler handler = new();
            EnqueueSuccessfulMdsResponses(handler);
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"sid":"main"}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"objects":[{"name":"domain-1","uid":"domain-uid"}]}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"sid":"domain"}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"objects":[]}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"objects":[]}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, "{}"));
            handler.Responses.Enqueue((HttpStatusCode.OK, "{}"));
            TestDiscovery discovery = CreateDiscovery(management, api, handler);

            await discovery.Run();
            await discovery.Run();

            Assert.Multiple(() =>
            {
                Assert.That(management.Uid, Is.EqualTo("mds-uid"));
                Assert.That(management.DomainUid, Is.Null.Or.Empty);
                Assert.That(api.Queries.Count(query => query == DeviceQueries.updateManagementUids), Is.EqualTo(1));
                Assert.That(handler.Requests.Count(request => request.Path == "/web_api/show-mdss"), Is.EqualTo(1));
                Assert.That(handler.Requests.Count(request => request.Path == "/web_api/show-domains"), Is.EqualTo(2));
                Assert.That(handler.Responses, Is.Empty);
            });
        }

        [Test]
        public async Task Run_MdsWithStoredUidAndEmptyDomainUidSkipsUidLookup()
        {
            Management management = CreateManagement();
            management.Uid = "stored-uid";
            DiscoveryApi api = new();
            DiscoveryHttpHandler handler = new();
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"sid":"main"}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"objects":[{"name":"domain-1","uid":"domain-uid"}]}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"sid":"domain"}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, kDevices));
            handler.Responses.Enqueue((HttpStatusCode.OK, kDevices));
            handler.Responses.Enqueue((HttpStatusCode.OK, "{}"));
            handler.Responses.Enqueue((HttpStatusCode.OK, "{}"));

            List<Management> changes = await CreateDiscovery(management, api, handler).Run();

            Assert.Multiple(() =>
            {
                Assert.That(changes.Single().Name, Is.EqualTo("mds__domain-1"));
                Assert.That(management.Uid, Is.EqualTo("stored-uid"));
                Assert.That(api.Queries, Does.Not.Contain(DeviceQueries.updateManagementUids));
                Assert.That(handler.Requests.Count(request => request.Path == "/web_api/show-mdss"), Is.EqualTo(0));
                Assert.That(handler.Requests.Count(request => request.Path == "/web_api/logout"), Is.EqualTo(2));
            });
        }

        [Test]
        public async Task Run_RejectsFailedLoginAndCancellation()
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
        public async Task Helpers_ResolveManagerUidAndGlobalDomain()
        {
            Management management = CreateManagement();
            DiscoveryHttpHandler handler = new();
            handler.Responses.Enqueue((HttpStatusCode.OK, kDevices));
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"objects":[{"name":"gateway","uid":"gw","type":"simple-gateway"}]}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, kDevices));
            handler.Responses.Enqueue((HttpStatusCode.OK, kDevices));
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"name":"Global","uid":"global-uid"}"""));
            TestDiscovery discovery = CreateDiscovery(management, new DiscoveryApi(), handler);

            string exactUid = await discovery.ManagementUid("session", "127.0.0.1");
            string noHostUid = await discovery.ManagementUid("session", "127.0.0.1");
            string fallbackUid = await discovery.ManagementUid("session", "127.0.0.2");
            List<CpDevice> managers = await discovery.Managers("session");
            string globalUid = await TestDiscovery.GlobalUid(new StubCheckPointClient(management, handler), "session");

            Assert.Multiple(() =>
            {
                Assert.That(exactUid, Is.EqualTo("manager-uid"));
                Assert.That(noHostUid, Is.Empty);
                Assert.That(fallbackUid, Is.EqualTo("manager-uid"));
                Assert.That(managers.Single().Name, Is.EqualTo("manager"));
                Assert.That(globalUid, Is.EqualTo("global-uid"));
            });
        }

        [Test]
        public void DefaultClientFactory_CreatesCheckPointClient()
        {
            Management management = CreateManagement();
            AutoDiscoveryCpMds discovery = new(management, new DiscoveryApi(), true);
            MethodInfo factory = typeof(AutoDiscoveryCpMds).GetMethod("CreateCheckPointClient", BindingFlags.Instance | BindingFlags.NonPublic)!;
            Assert.That(factory.Invoke(discovery, [management]), Is.TypeOf<CheckPointClient>());
        }
    }
}
