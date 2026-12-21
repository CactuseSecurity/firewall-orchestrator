using FWO.Data;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Modelling;
using FWO.Data.Workflow;
using FWO.ExternalSystems.FirewallWrite;
using NUnit.Framework;
using System.Text.Json.Nodes;
using static FWO.Test.FirewallWriteTestSupport;

namespace FWO.Test
{
    /// <summary>
    /// Tests the service steps of the firewall write library: TCP and UDP services with ports, services of other protocols
    /// that match the whole protocol, and the names built for services without name.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class FirewallElementValuesTest
    {
        private const int kIcmp = 1;
        private const int kTcp = 6;
        private const int kUdp = 17;
        private const int kEsp = 50;
        private const int kGre = 47;
        private static readonly FirewallVendorProfile CheckPoint = FirewallVendorProfile.For(FirewallVendor.CheckPoint);

        private static WfImplElement ProtocolService(string? name, int? protoId, int? port = null) => new()
        {
            Name = name,
            ProtoId = protoId,
            Port = port,
            Field = ElemFieldType.service.ToString(),
            ImplAction = RequestAction.create.ToString()
        };

        private static void AssertKind(FirewallWriteErrorKind kind, TestDelegate action)
        {
            FirewallWriteException? exception = Assert.Throws<FirewallWriteException>(action);
            Assert.That(exception?.Error.Kind, Is.EqualTo(kind));
        }

        [TestCase(kTcp, 8080, null, "tcp_8080")]
        [TestCase(kUdp, 1000, 1010, "udp_1000-1010")]
        [TestCase(kIcmp, null, null, "icmp_all")]
        [TestCase(kEsp, null, null, "esp_all")]
        [TestCase(kGre, null, null, "47_all")]
        public void ServiceName_IsBuiltFromProtocolAndPorts(int protoId, int? port, int? portEnd, string expected)
        {
            WfImplElement element = ProtocolService(null, protoId, port);
            element.PortEnd = portEnd;
            Assert.That(FirewallElementValues.ServiceName(element), Is.EqualTo(expected));
        }

        [TestCase(kTcp, 8080, null)]
        [TestCase(kEsp, null, null)]
        [TestCase(kGre, null, null)]
        public void ServiceName_WithoutName_IsTheNameOfTheModelling(int protoId, int? port, int? portEnd)
        {
            WfImplElement element = ProtocolService(null, protoId, port);
            element.PortEnd = portEnd;
            ModellingService modelled = new() { Name = "modelled", ProtoId = protoId, Port = port, PortEnd = portEnd };

            Assert.That(FirewallElementValues.ServiceName(element), Is.EqualTo(ServiceNaming.GeneratedName(modelled)));
        }

        [Test]
        public void ServiceName_KeepsTheGivenName()
        {
            Assert.That(FirewallElementValues.ServiceName(ProtocolService(" ssh ", kTcp, 22)), Is.EqualTo("ssh"));
        }

        [TestCase(RequestAction.create, FirewallWriteOperation.ProtocolServiceCreate)]
        [TestCase(RequestAction.modify, FirewallWriteOperation.ProtocolServiceModify)]
        [TestCase(RequestAction.delete, FirewallWriteOperation.ProtocolServiceDelete)]
        public void ServicesOfOtherProtocols_UseTheProtocolServiceOperations(RequestAction action, FirewallWriteOperation expected)
        {
            FirewallWriteStep step = FirewallElementValues.ServiceStep(ProtocolService(null, kEsp), action.ToString(), CheckPoint, "c");
            using (Assert.EnterMultipleScope())
            {
                Assert.That(step.Operation, Is.EqualTo(expected));
                Assert.That(step.Values[FirewallWritePlaceholders.ProtocolId].Value, Is.EqualTo("50"));
            }
        }

        [Test]
        public void TcpService_KeepsTheServiceOperations()
        {
            FirewallWriteStep step = FirewallElementValues.ServiceStep(Service(null, kTcp, 443), RequestAction.create.ToString(), CheckPoint, "c");
            Assert.That(step.Operation, Is.EqualTo(FirewallWriteOperation.ServiceCreate));
        }

        [Test]
        public void ProtocolService_RendersTheShippedCheckPointCall()
        {
            FirewallWriteStep step = FirewallElementValues.ServiceStep(ProtocolService(null, kIcmp), RequestAction.create.ToString(), CheckPoint, "c");
            FirewallWriteDefault shipped = FirewallWriteDefaults.Get(FirewallVendors.kCheckPointR8x, FirewallWriteOperation.ProtocolServiceCreate)!;
            RenderedFirewallRequest request = FirewallTemplateRenderer.Render(step, shipped.Endpoint, shipped.Template);
            JsonNode body = JsonNode.Parse(request.Body!)!;

            using (Assert.EnterMultipleScope())
            {
                Assert.That(request.Path, Is.EqualTo("add-service-other"));
                Assert.That(body["name"]!.GetValue<string>(), Is.EqualTo("icmp_all"));
                Assert.That(body["ip-protocol"]!.GetValue<int>(), Is.EqualTo(kIcmp));
            }
        }

        [Test]
        public void Services_WithoutProtocolOrWithPortsOfOtherProtocols_AreRefused()
        {
            using (Assert.EnterMultipleScope())
            {
                AssertKind(FirewallWriteErrorKind.InvalidTaskData,
                    () => FirewallElementValues.ServiceStep(ProtocolService("x", null), RequestAction.create.ToString(), CheckPoint, "c"));
                AssertKind(FirewallWriteErrorKind.Unsupported,
                    () => FirewallElementValues.ServiceStep(ProtocolService("x", kEsp, 500), RequestAction.create.ToString(), CheckPoint, "c"));
                AssertKind(FirewallWriteErrorKind.InvalidTaskData,
                    () => FirewallElementValues.ServiceStep(ProtocolService("x", kTcp, 80), "keep", CheckPoint, "c"));
                Assert.DoesNotThrow(() => FirewallElementValues.ServiceStep(ProtocolService("x", null), RequestAction.delete.ToString(), CheckPoint, "c"));
            }
        }
    }
}
