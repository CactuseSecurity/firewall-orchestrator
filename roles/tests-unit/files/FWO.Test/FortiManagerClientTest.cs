using FWO.Data;
using FWO.DeviceAutoDiscovery;
using FWO.Test.Mocks;
using NUnit.Framework;
using System.Net;
using System.Text.Json;

namespace FWO.Test
{
    [TestFixture]
    internal class FortiManagerClientTest
    {
        [Test]
        public async Task JsonRpcRequests_IncludeCredentialsSessionAndScopedDevicePath()
        {
            DiscoveryHttpHandler handler = new();
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"session":"session-1"}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"session":"session-1"}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, "{}"));
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"id":1,"status":{"code":0,"message":"ok"},"result":[{"data":[{"name":"adom-1","oid":4,"uuid":"adom-uid"}]}]}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"result":[{"data":[{"name":"gateway","hostname":"gw.example","mgt_vdom":"root","vdom":[{"name":"vdom-1"}]}]}]}"""));
            handler.Responses.Enqueue((HttpStatusCode.OK, """{"result":[{"data":[]}]}"""));
            StubFortiManagerClient client = new(new Management { Hostname = "fortimanager.test", Port = 443 }, handler);

            Assert.That((await client.AuthenticateUser("alice", "secret")).Data?.SessionId, Is.EqualTo("session-1"));
            await client.DeAuthenticateUser("session-1");
            Assert.That(await client.GetFortiManagerDetails("session-1"), Is.EqualTo("dummy-uid"));
            FmApiTopLevelHelper adoms = (await client.GetAdoms("session-1")).Data!;
            FmApiTopLevelHelperDev devices = (await client.GetDevices("session-1")).Data!;
            FmApiTopLevelHelperDev scoped = (await client.GetDevicesPerAdom("session-1", "adom-1")).Data!;

            using JsonDocument login = JsonDocument.Parse(handler.Requests[0].Body);
            using JsonDocument adomRequest = JsonDocument.Parse(handler.Requests[3].Body);
            using JsonDocument scopedRequest = JsonDocument.Parse(handler.Requests[5].Body);
            Assert.Multiple(() =>
            {
                Assert.That(handler.Requests, Has.Count.EqualTo(6));
                Assert.That(login.RootElement.GetProperty("params")[0].GetProperty("data")[0].GetProperty("user").GetString(), Is.EqualTo("alice"));
                Assert.That(login.RootElement.GetProperty("params")[0].GetProperty("data")[0].GetProperty("passwd").GetString(), Is.EqualTo("secret"));
                Assert.That(adomRequest.RootElement.GetProperty("session").GetString(), Is.EqualTo("session-1"));
                Assert.That(adomRequest.RootElement.GetProperty("params")[0].GetProperty("url").GetString(), Is.EqualTo("/dvmdb/adom"));
                Assert.That(scopedRequest.RootElement.GetProperty("params")[0].GetProperty("url").GetString(), Is.EqualTo("/dvmdb/adom/adom-1/device"));
                Assert.That(adoms.Result.Single().AdomList.Single().Uid, Is.EqualTo("adom-uid"));
                Assert.That(devices.Result.Single().FortiGates.Single().VdomList.Single().Name, Is.EqualTo("vdom-1"));
                Assert.That(scoped.Result.Single().FortiGates, Is.Empty);
            });
        }

        [Test]
        public void VendorDtos_RoundTripAdomDeviceAndSessionFields()
        {
            const string adomJson = """{"id":2,"status":{"code":0,"message":"ok"},"result":[{"data":[{"oid":3,"name":"prod","uuid":"adom-uid","devices":[{"oid":4,"name":"fw","hostname":"fw.example","mgt_vdom":"root","vdom":[{"oid":5,"name":"vdom"}]}]}]}]}""";
            FmApiTopLevelHelper adoms = JsonSerializer.Deserialize<FmApiTopLevelHelper>(adomJson)!;
            Adom adom = adoms.Result.Single().AdomList.Single();
            FortiGate firewall = adom.DeviceList.Single();
            firewall.Uid = "fw-uid";
            FmApiTopLevelHelperDev devices = JsonSerializer.Deserialize<FmApiTopLevelHelperDev>("""{"id":6,"status":{"code":0,"message":"ok"},"result":[{"data":[{"name":"fw"}]}]}""")!;
            SessionAuthInfo session = JsonSerializer.Deserialize<SessionAuthInfo>("""{"session":"session-1"}""")!;
            string serialized = JsonSerializer.Serialize(adoms);

            Assert.Multiple(() =>
            {
                Assert.That(adoms.Id, Is.EqualTo(2));
                Assert.That(adoms.Status.Code, Is.Zero);
                Assert.That(adoms.Status.Message, Is.EqualTo("ok"));
                Assert.That(adom.Oid, Is.EqualTo(3));
                Assert.That(adom.Name, Is.EqualTo("prod"));
                Assert.That(adom.Uid, Is.EqualTo("adom-uid"));
                Assert.That(firewall.Oid, Is.EqualTo(4));
                Assert.That(firewall.Name, Is.EqualTo("fw"));
                Assert.That(firewall.Hostname, Is.EqualTo("fw.example"));
                Assert.That(firewall.MgtVdom, Is.EqualTo("root"));
                Assert.That(firewall.VdomList.Single().Oid, Is.EqualTo(5));
                Assert.That(firewall.Uid, Is.EqualTo("fw-uid"));
                Assert.That(devices.Id, Is.EqualTo(6));
                Assert.That(devices.Status.Message, Is.EqualTo("ok"));
                Assert.That(devices.Result.Single().FortiGates.Single().Name, Is.EqualTo("fw"));
                Assert.That(session.SessionId, Is.EqualTo("session-1"));
                Assert.That(serialized, Does.Contain("adom-uid"));
            });
        }
    }
}
