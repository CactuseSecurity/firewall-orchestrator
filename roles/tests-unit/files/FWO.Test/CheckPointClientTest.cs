using FWO.Data;
using FWO.DeviceAutoDiscovery;
using FWO.Test.Mocks;
using NUnit.Framework;
using System.Net;
using System.Text.Json;

namespace FWO.Test
{
    [TestFixture]
    internal class CheckPointClientTest
    {
        private static readonly JsonSerializerOptions kJsonOptions = new() { PropertyNameCaseInsensitive = true };

        private static StubCheckPointClient CreateClient(DiscoveryHttpHandler handler) => new(
            new Management { Hostname = "checkpoint.test", Port = 443 }, handler);

        [Test]
        public async Task LoginAndLogout_SendCredentialsDomainAndSessionHeader()
        {
            DiscoveryHttpHandler handler = new();
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"sid":"session-1"}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"sid":"session-1"}"""));
            StubCheckPointClient client = CreateClient(handler);

            Assert.That((await client.AuthenticateUser(null, "secret", "domain")).Data, Is.Null);
            Assert.That(handler.Requests, Is.Empty);
            Assert.That((await client.AuthenticateUser("alice", null, "domain-1")).Data?.SessionId, Is.EqualTo("session-1"));
            await client.DeAuthenticateUser("session-1");

            using JsonDocument login = JsonDocument.Parse(handler.Requests[0].Body);
            Assert.Multiple(() =>
            {
                Assert.That(handler.Requests.Select(request => request.Path), Is.EqualTo(new List<string> { "/web_api/login", "/web_api/logout" }));
                Assert.That(login.RootElement.GetProperty("user").GetString(), Is.EqualTo("alice"));
                Assert.That(login.RootElement.GetProperty("password").GetString(), Is.Empty);
                Assert.That(login.RootElement.GetProperty("domain").GetString(), Is.EqualTo("domain-1"));
                Assert.That(handler.Requests[1].Session, Is.EqualTo("session-1"));
            });
        }

        [Test]
        public async Task Domains_EmptyListStaysEmptyAndErrorsReturnNull()
        {
            DiscoveryHttpHandler handler = new();
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"objects":[],"total":0}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"objects":[{"name":"domain-1","uid":"uid-1","domain-type":"domain"}],"total":1}"""));
            handler.Responses.Enqueue((HttpStatusCode.BadRequest, "{}"));
            StubCheckPointClient client = CreateClient(handler);

            List<Domain> emptyDomains = (await client.GetDomains("session"))!;
            List<Domain> domains = (await client.GetDomains("session"))!;
            List<Domain>? failed = await client.GetDomains("session");

            Assert.Multiple(() =>
            {
                Assert.That(emptyDomains, Is.Empty);
                Assert.That(domains.Single().Uid, Is.EqualTo("uid-1"));
                Assert.That(domains.Single().DomainType, Is.EqualTo("domain"));
                Assert.That(failed, Is.Null);
                Assert.That(handler.Requests.All(request => request.Session == "session"), Is.True);
                Assert.That(handler.Requests.All(request => request.Body.Contains("details-level")), Is.True);
            });
        }

        [Test]
        public async Task Domains_LoadsAllPagesAndRejectsAnIncompleteResult()
        {
            DiscoveryHttpHandler handler = new();
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"objects":[{"name":"one","uid":"1"}],"total":2}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"objects":[{"name":"two","uid":"2"}],"total":2}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"objects":[{"name":"one","uid":"1"}],"total":2}"""));
            handler.Responses.Enqueue((HttpStatusCode.InternalServerError, "{}"));
            StubCheckPointClient client = CreateClient(handler);

            Assert.That((await client.GetDomains("session"))?.Select(domain => domain.Name), Is.EqualTo(new List<string> { "one", "two" }));
            Assert.That(await client.GetDomains("session"), Is.Null);
            Assert.That(handler.Requests[1].Body, Does.Contain("\"offset\":1"));
        }

        [Test]
        public async Task Devices_LoadsAllPagesAndRejectsAnIncompleteResult()
        {
            DiscoveryHttpHandler handler = new();
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"objects":[{"name":"one"}],"total":2}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"objects":[{"name":"two"}],"total":2}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"objects":[{"name":"one"}],"total":2}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"objects":[],"total":2}"""));
            StubCheckPointClient client = CreateClient(handler);

            Assert.That((await client.GetAllCpDevices("session"))?.Select(device => device.Name), Is.EqualTo(new List<string> { "one", "two" }));
            Assert.That(await client.GetAllCpDevices("session"), Is.Null);
            Assert.That(handler.Requests[1].Body, Does.Contain("\"offset\":1"));
        }

        [Test]
        public async Task FullPageWithoutTotalIsRejectedForDomainsAndDevices()
        {
            DiscoveryHttpHandler handler = new();
            string fullPage = JsonSerializer.Serialize(new
            {
                objects = Enumerable.Range(1, 500).Select(number => new { name = $"object-{number}" })
            });
            handler.Responses.Enqueue((HttpStatusCode.OK, fullPage));
            handler.Responses.Enqueue((HttpStatusCode.OK, fullPage));
            StubCheckPointClient client = CreateClient(handler);

            Assert.That(await client.GetDomains("session"), Is.Null);
            Assert.That(await client.GetAllCpDevices("session"), Is.Null);
            Assert.That(handler.Requests, Has.Count.EqualTo(2));
        }

        [Test]
        public async Task MissingObjectsAndUnnamedDomainsAreRejectedButExplicitEmptyDevicesAreValid()
        {
            DiscoveryHttpHandler handler = new();
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"total":0}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"objects":[{"uid":"domain-1"}],"total":1}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"total":0}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"objects":[],"total":0}"""));
            StubCheckPointClient client = CreateClient(handler);

            Assert.That(await client.GetDomains("session"), Is.Null);
            Assert.That(await client.GetDomains("session"), Is.Null);
            Assert.That(await client.GetAllCpDevices("session"), Is.Null);
            Assert.That(await client.GetAllCpDevices("session"), Is.Empty);
        }

        [Test]
        public async Task Devices_RejectNullObjectAndPageLargerThanReportedTotal()
        {
            DiscoveryHttpHandler handler = new();
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"objects":[null],"total":1}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"objects":[{"name":"one","uid":"1"},{"name":"two","uid":"2"}],"total":1}"""));
            StubCheckPointClient client = CreateClient(handler);

            Assert.That(await client.GetAllCpDevices("session"), Is.Null);
            Assert.That(await client.GetAllCpDevices("session"), Is.Null);
            Assert.That(handler.Requests, Has.Count.EqualTo(2));
        }

        [TestCase("""{"objects":[{"name":"one","uid":"1"}],"total":2}""", """{"objects":[{"name":"one","uid":"1"}],"total":2}""")]
        [TestCase("""{"objects":[{"name":"one","uid":"1"}],"total":2}""", """{"objects":[]}""")]
        [TestCase("""{"objects":[{"name":"one","uid":"1"}],"total":2}""", """{"objects":[{"name":"two","uid":"2"}],"total":3}""")]
        public async Task Domains_RejectIncompleteOrDuplicatePages(string firstPage, string secondPage)
        {
            DiscoveryHttpHandler handler = new();
            handler.Responses.Enqueue((HttpStatusCode.OK, firstPage));
            handler.Responses.Enqueue((HttpStatusCode.OK, secondPage));

            Assert.That(await CreateClient(handler).GetDomains("session"), Is.Null);
            Assert.That(handler.Requests, Has.Count.EqualTo(2));
        }

        [TestCase("""{"objects":[{"name":"one","uid":"1"}],"total":2}""", """{"objects":[{"name":"one","uid":"1"}],"total":2}""")]
        [TestCase("""{"objects":[{"name":"one","uid":"1"}],"total":2}""", """{"objects":[]}""")]
        [TestCase("""{"objects":[{"name":"one","uid":"1"}],"total":2}""", """{"objects":[{"name":"two","uid":"2"}],"total":3}""")]
        public async Task Devices_RejectIncompleteOrDuplicatePages(string firstPage, string secondPage)
        {
            DiscoveryHttpHandler handler = new();
            handler.Responses.Enqueue((HttpStatusCode.OK, firstPage));
            handler.Responses.Enqueue((HttpStatusCode.OK, secondPage));

            Assert.That(await CreateClient(handler).GetAllCpDevices("session"), Is.Null);
            Assert.That(handler.Requests, Has.Count.EqualTo(2));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void PagedQueries_StopAfterCancellationOnFirstPage(bool domains)
        {
            DiscoveryHttpHandler handler = new();
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"objects":[{"name":"one","uid":"1"}],"total":2}"""));
            using CancellationTokenSource cancellation = new();
            handler.AfterResponse = _ => cancellation.Cancel();
            StubCheckPointClient client = CreateClient(handler);

            if (domains)
                Assert.That(async () => await client.GetDomains("session", cancellation.Token), Throws.InstanceOf<OperationCanceledException>());
            else
                Assert.That(async () => await client.GetAllCpDevices("session", cancellation.Token), Throws.InstanceOf<OperationCanceledException>());
            Assert.That(handler.Requests, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task Managers_FailedQueryReturnsNull()
        {
            DiscoveryHttpHandler handler = new();
            handler.Responses.Enqueue((HttpStatusCode.InternalServerError, "{}"));
            StubCheckPointClient client = CreateClient(handler);

            Assert.That(await client.GetManagers("session", "MDS"), Is.Null);
        }

        [Test]
        public async Task DevicesAndGlobalDomain_ParseVendorResponses()
        {
            DiscoveryHttpHandler handler = new();
            const string devices = """{"objects":[{"name":"gw","uid":"gw-uid","type":"simple-gateway","ipv4-address":"192.0.2.1","policy":{"access-policy-installed":false}},{"name":"manager","uid":"manager-uid","type":"checkpoint-host","ipv4-address":"192.0.2.2"}]}""";
            handler.Responses.Enqueue((HttpStatusCode.OK, devices));
            handler.Responses.Enqueue((HttpStatusCode.OK, devices));
            handler.Responses.Enqueue((HttpStatusCode.OK, devices));
            handler.Responses.Enqueue((HttpStatusCode.InternalServerError, "{}"));
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"name":"Global","uid":"global-uid"}"""));
            handler.Responses.Enqueue((HttpStatusCode.BadRequest, "{}"));
            StubCheckPointClient client = CreateClient(handler);

            List<CpDevice> all = (await client.GetAllCpDevices("session"))!;
            List<CpDevice> managers = (await client.GetManagers("session", "MDS"))!;
            List<CpDevice> gateways = (await client.GetGateways("session"))!;
            List<CpDevice>? failedGateways = await client.GetGateways("session");
            string globalUid = await client.GetGlobalDomainUid("session");
            string missingUid = await client.GetGlobalDomainUid("session");

            Assert.Multiple(() =>
            {
                Assert.That(all, Has.Count.EqualTo(2));
                Assert.That(managers, Has.Count.EqualTo(2));
                Assert.That(gateways[0].Policy.AccessPolicyInstalled, Is.False);
                Assert.That(failedGateways, Is.Null);
                Assert.That(globalUid, Is.EqualTo("global-uid"));
                Assert.That(missingUid, Is.Empty);
                Assert.That(handler.Requests[0].Path, Is.EqualTo("/web_api/show-gateways-and-servers"));
                Assert.That(handler.Requests[4].Path, Is.EqualTo("/web_api/show-global-domain"));
            });
        }

        [Test]
        public async Task GlobalDomain_NullResponseReturnsEmptyUid()
        {
            DiscoveryHttpHandler handler = new();
            handler.Responses.Enqueue((HttpStatusCode.OK, "null"));

            Assert.That(await CreateClient(handler).GetGlobalDomainUid("session"), Is.Empty);
        }

        [Test]
        public async Task MdsUid_ReturnsFirstMdsAndHandlesRejectedOrIncompleteResponses()
        {
            Management management = new() { Hostname = "checkpoint.test", Port = 443 };
            management.ImportCredential.ImportUser = "alice";
            management.ImportCredential.Secret = "secret";
            DiscoveryHttpHandler handler = new();
            handler.Responses.Enqueue((HttpStatusCode.Forbidden, "{}"));
            handler.Responses.Enqueue((HttpStatusCode.OK, "{}"));
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"sid":"session"}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"objects":[]}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, "{}"));
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"sid":"session"}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"objects":[{"name":"mds","uid":"mds-uid"}]}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, "{}"));
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"sid":"session"}"""));
            handler.Responses.Enqueue((HttpStatusCode.BadRequest, "{}"));
            handler.Responses.Enqueue((HttpStatusCode.OK, "{}"));
            StubCheckPointClient client = CreateClient(handler);

            Assert.That(await client.GetMdsUid(management), Is.Empty);
            Assert.That(await client.GetMdsUid(management), Is.Empty);
            Assert.That(await client.GetMdsUid(management), Is.Empty);
            Assert.That(await client.GetMdsUid(management), Is.EqualTo("mds-uid"));
            Assert.That(await client.GetMdsUid(management), Is.Empty);
            Assert.That(handler.Requests.Any(request => request.Path == "/web_api/show-mdss" && request.Session == "session"), Is.True);
        }

        [Test]
        public async Task MdsUid_NullLookupResponseReturnsEmptyAndLogsOut()
        {
            Management management = new() { Hostname = "checkpoint.test", Port = 443 };
            management.ImportCredential.ImportUser = "alice";
            DiscoveryHttpHandler handler = new();
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"sid":"system-session"}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, "null"));
            handler.Responses.Enqueue((HttpStatusCode.OK, "{}"));

            Assert.That(await CreateClient(handler).GetMdsUid(management), Is.Empty);
            Assert.That(handler.Requests.Select(request => request.Path),
                Is.EqualTo(new List<string> { "/web_api/login", "/web_api/show-mdss", "/web_api/logout" }));
        }

        [Test]
        public void VendorDtos_RoundTripDocumentedJsonFields()
        {
            const string json = """{"name":"gateway","uid":"u","type":"simple-gateway","ipv4-address":"192.0.2.1","domain":{"name":"d","uid":"du","domain-type":"domain"},"policy":{"access-policy-installed":true,"access-policy-name":"p"},"package":{"name":"pkg","uid":"pu","access-layers":[{"name":"layer","uid":"lu","type":"access","parent-layer":"parent","firewall":true,"shared":true,"applications-and-url-filtering":true,"content-awareness":true,"mobile-access":true,"implicit-cleanup-action":"accept"}]}}""";
            CpDevice device = JsonSerializer.Deserialize<CpDevice>(json, kJsonOptions)!;
            CpAccessLayer layer = device.Package.CpAccessLayers.Single();
            layer.LayerType = "network";
            device.LocalLayerName = "local";
            device.GlobalLayerName = "global";
            device.Layers.Add(layer);
            CpApiStatus status = JsonSerializer.Deserialize<CpApiStatus>("""{"code":1,"message":"ok"}""")!;
            DevObjectsHelper objectName = JsonSerializer.Deserialize<DevObjectsHelper>("""{"name":"object"}""")!;
            CpPackagesHelper packages = JsonSerializer.Deserialize<CpPackagesHelper>("""{"packages":[{"name":"pkg"}]}""")!;
            string serialized = JsonSerializer.Serialize(device);

            Assert.Multiple(() =>
            {
                Assert.That(device.Name, Is.EqualTo("gateway"));
                Assert.That(device.Uid, Is.EqualTo("u"));
                Assert.That(device.CpDevType, Is.EqualTo("simple-gateway"));
                Assert.That(device.ManagementIp, Is.EqualTo("192.0.2.1"));
                Assert.That(device.Domain.Name, Is.EqualTo("d"));
                Assert.That(device.Policy.AccessPolicyInstalled, Is.True);
                Assert.That(device.Policy.AccessPolicyName, Is.EqualTo("p"));
                Assert.That(device.Package.CpAccessLayers.Single().ParentLayer, Is.EqualTo("parent"));
                Assert.That(layer.IsFirewallEnabled && layer.IsShared && layer.IsApplicationsAndUrlFilteringEnabled && layer.IsContentAwarenessEnabled && layer.IsMobileAccessEnabled, Is.True);
                Assert.That(layer.ImplicitCleanupAction, Is.EqualTo("accept"));
                Assert.That(layer.LayerType, Is.EqualTo("network"));
                Assert.That(device.LocalLayerName, Is.EqualTo("local"));
                Assert.That(device.GlobalLayerName, Is.EqualTo("global"));
                Assert.That(device.Layers, Does.Contain(layer));
                Assert.That(status.Code, Is.EqualTo(1));
                Assert.That(status.Message, Is.EqualTo("ok"));
                Assert.That(objectName.Name, Is.EqualTo("object"));
                Assert.That(packages.PackageList.Single().Name, Is.EqualTo("pkg"));
                Assert.That(serialized, Does.Contain("access-policy-installed"));
            });
        }
    }
}
