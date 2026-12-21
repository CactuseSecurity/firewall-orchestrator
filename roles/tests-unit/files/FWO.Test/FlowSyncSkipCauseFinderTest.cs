using FWO.Basics;
using FWO.Data;
using FWO.Data.Flow;
using FWO.Services;
using FWO.Services.Flow;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class FlowSyncSkipCauseFinderTest
    {
        private const int kTcp = 6;
        private const int kIcmp = 1;
        private const string kRandomHash = "abababababababababababababababababababababababababababababababab";

        [Test]
        public void FindCauses_NamesProtocolOnlyServiceWithProtocolName()
        {
            NetworkService icmp = CreateService(3, "icmp-echo", kIcmp, null);
            icmp.Protocol = new NetworkProtocol { Id = kIcmp, Name = "icmp" };
            Rule rule = CreateRule(CreateHost(1, "10.0.0.1"), CreateHost(2, "10.0.0.2"), icmp);

            List<FlowSyncSkipCause> causes = FlowSyncSkipCauseFinder.FindCauses(rule, CreateFlowData());

            Assert.That(causes, Is.EqualTo(new List<FlowSyncSkipCause>
            {
                new(FlowSyncSkipReason.ServiceWithoutPorts, FlowSyncSkipCauseFinder.kKindService, 3, "icmp-echo", "uid-3", "icmp")
            }));
        }

        [Test]
        public void FindCauses_UsesProtocolIdWhenProtocolNameIsMissing()
        {
            Rule rule = CreateRule(CreateHost(1, "10.0.0.1"), CreateHost(2, "10.0.0.2"), CreateService(3, "gre", 47, null));

            FlowSyncSkipCause cause = FlowSyncSkipCauseFinder.FindCauses(rule, CreateFlowData()).Single();

            Assert.That(cause.Protocol, Is.EqualTo("47"));
        }

        [Test]
        public void FindCauses_NamesServiceWithoutProtocol()
        {
            Rule rule = CreateRule(CreateHost(1, "10.0.0.1"), CreateHost(2, "10.0.0.2"), CreateService(3, "dcerpc", null, null));

            FlowSyncSkipCause cause = FlowSyncSkipCauseFinder.FindCauses(rule, CreateFlowData()).Single();

            Assert.That(cause.Reason, Is.EqualTo(FlowSyncSkipReason.ServiceWithoutProtocol));
            Assert.That(cause.ObjectId, Is.EqualTo(3));
        }

        [Test]
        public void FindCauses_IgnoresManuallyMappedProtocolOnlyService()
        {
            NetworkService icmp = CreateService(3, "icmp-echo", kIcmp, null);
            NetworkObject noIp = CreateHost(1, "");
            FlowSyncFlowData flowData = CreateFlowData(
                svcObjects: [new FlowSvcObject { Id = 201, Hash = kRandomHash, ProtoId = kIcmp, Services = [icmp] }]);

            List<FlowSyncSkipCause> causes = FlowSyncSkipCauseFinder.FindCauses(CreateRule(noIp, CreateHost(2, "10.0.0.2"), icmp), flowData);

            Assert.That(causes.Select(cause => cause.Reason), Is.EqualTo(new[] { FlowSyncSkipReason.NetworkObjectWithoutIp }));
        }

        [Test]
        public void FindCauses_ListsAllBlockingObjectsOfTheRule()
        {
            NetworkObject fqdnSource = CreateHost(1, "");
            NetworkObject dynamicDestination = CreateHost(2, "");
            NetworkService icmp = CreateService(3, "icmp-echo", kIcmp, null);
            NetworkService rpc = CreateService(4, "rpc", null, null);
            Rule rule = CreateRule(fqdnSource, dynamicDestination, icmp);
            rule.Services = [new ServiceWrapper { Content = icmp }, new ServiceWrapper { Content = rpc }];
            rule.RuleTimes = [new RuleTime { Id = 9, TimeObj = new TimeObject { Id = 5, Name = "always", Uid = "uid-5" } }];

            List<FlowSyncSkipCause> causes = FlowSyncSkipCauseFinder.FindCauses(rule, CreateFlowData());

            Assert.That(causes.Select(cause => (cause.Reason, cause.ObjectId)), Is.EqualTo(new[]
            {
                (FlowSyncSkipReason.NetworkObjectWithoutIp, 1L),
                (FlowSyncSkipReason.NetworkObjectWithoutIp, 2L),
                (FlowSyncSkipReason.ServiceWithoutPorts, 3L),
                (FlowSyncSkipReason.ServiceWithoutProtocol, 4L),
                (FlowSyncSkipReason.TimeObjectWithoutTimes, 5L)
            }));
        }

        [Test]
        public void FindCauses_ReportsSameObjectOnlyOnce()
        {
            NetworkObject noIp = CreateHost(1, "");

            List<FlowSyncSkipCause> causes = FlowSyncSkipCauseFinder.FindCauses(CreateRule(noIp, noIp, CreateTcpService(3)), CreateFlowData());

            Assert.That(causes, Has.Count.EqualTo(1));
        }

        [Test]
        public void FindCauses_NamesBlockingMembersOfGroupsInsteadOfGroups()
        {
            NetworkObject resolvableMember = CreateHost(1, "10.0.0.1");
            NetworkObject fqdnMember = CreateHost(2, "");
            NetworkObject nwGroup = CreateNetworkGroup(10, resolvableMember, fqdnMember);
            NetworkService icmp = CreateService(3, "icmp-echo", kIcmp, null);
            NetworkService svcGroup = CreateServiceGroup(11, CreateTcpService(4), icmp);

            List<FlowSyncSkipCause> causes = FlowSyncSkipCauseFinder.FindCauses(CreateRule(nwGroup, CreateHost(5, "10.0.0.5"), svcGroup), CreateFlowData());

            Assert.That(causes.Select(cause => (cause.ObjectKind, cause.ObjectId)), Is.EqualTo(new[]
            {
                (FlowSyncSkipCauseFinder.kKindNetworkObject, 2L),
                (FlowSyncSkipCauseFinder.kKindService, 3L)
            }));
        }

        [Test]
        public void FindCauses_NamesGroupsWithoutUsableMembers()
        {
            NetworkObject nestedOnly = CreateNetworkGroup(10, CreateNetworkGroup(12));
            NetworkService emptyServiceGroup = CreateServiceGroup(11);

            List<FlowSyncSkipCause> causes = FlowSyncSkipCauseFinder.FindCauses(CreateRule(nestedOnly, CreateHost(5, "10.0.0.5"), emptyServiceGroup), CreateFlowData());

            Assert.That(causes.Select(cause => (cause.Reason, cause.ObjectKind, cause.ObjectId)), Is.EqualTo(new[]
            {
                (FlowSyncSkipReason.GroupWithoutMembers, FlowSyncSkipCauseFinder.kKindNetworkGroup, 10L),
                (FlowSyncSkipReason.GroupWithoutMembers, FlowSyncSkipCauseFinder.kKindServiceGroup, 11L)
            }));
        }

        [Test]
        public void FindCauses_NamesGroupsWhoseMembersResolveButHaveNoFlowGroup()
        {
            NetworkObject nwGroup = CreateNetworkGroup(10, CreateHost(1, "10.0.0.1"));
            NetworkService tcpMember = CreateTcpService(4);
            NetworkService svcGroup = CreateServiceGroup(11, tcpMember);
            FlowSyncFlowData flowData = CreateFlowData(svcObjects: [CreateFlowSvcObject(201, tcpMember)]);

            List<FlowSyncSkipCause> causes = FlowSyncSkipCauseFinder.FindCauses(CreateRule(nwGroup, CreateHost(5, "10.0.0.5"), svcGroup), flowData);

            Assert.That(causes.Select(cause => (cause.Reason, cause.ObjectId)), Is.EqualTo(new[]
            {
                (FlowSyncSkipReason.GroupNotInFlow, 10L),
                (FlowSyncSkipReason.GroupNotInFlow, 11L)
            }));
        }

        [Test]
        public void FindCauses_NamesServiceGroupWhoseMemberHasNoFlowObject()
        {
            NetworkService tcpMember = CreateTcpService(4);
            NetworkService svcGroup = CreateServiceGroup(11, tcpMember);

            FlowSyncSkipCause cause = FlowSyncSkipCauseFinder.FindCauses(CreateRule(CreateHost(1, "10.0.0.1"), CreateHost(5, "10.0.0.5"), svcGroup), CreateFlowData()).Single();

            Assert.That((cause.Reason, cause.ObjectId), Is.EqualTo((FlowSyncSkipReason.GroupNotInFlow, 11L)));
        }

        [Test]
        public void FindCauses_NamesEmptyRuleFields()
        {
            Rule rule = new() { Id = 99, Uid = "rule-99" };

            List<FlowSyncSkipCause> causes = FlowSyncSkipCauseFinder.FindCauses(rule, CreateFlowData());

            Assert.That(causes, Is.EqualTo(new List<FlowSyncSkipCause>
            {
                new(FlowSyncSkipReason.RuleFieldEmpty, FlowSyncSkipCauseFinder.kFieldSource, 0),
                new(FlowSyncSkipReason.RuleFieldEmpty, FlowSyncSkipCauseFinder.kFieldDestination, 0),
                new(FlowSyncSkipReason.RuleFieldEmpty, FlowSyncSkipCauseFinder.kFieldService, 0)
            }));
        }

        [Test]
        public void FindCauses_ReturnsUnknownWhenNoObjectBlocks()
        {
            Rule rule = CreateRule(CreateHost(1, "10.0.0.1"), CreateHost(2, "10.0.0.2"), CreateTcpService(3));
            rule.RuleTimes = [new RuleTime { Id = 9, TimeObj = null }];

            FlowSyncSkipCause cause = FlowSyncSkipCauseFinder.FindCauses(rule, CreateFlowData()).Single();

            Assert.That(cause.Reason, Is.EqualTo(FlowSyncSkipReason.Unknown));
        }

        private static FlowSyncFlowData CreateFlowData(List<FlowSvcObject>? svcObjects = null)
        {
            return new(new FlowSyncFlowDataInput
            {
                NwObjects = [],
                NwGroups = [],
                SvcObjects = svcObjects ?? [],
                SvcGroups = [],
                TimeObjects = [],
                Accesses = []
            });
        }

        private static NetworkObject CreateHost(long id, string ip)
        {
            return new()
            {
                Id = id,
                Name = $"host-{id}",
                Uid = $"uid-{id}",
                IP = ip,
                IpEnd = ip,
                Type = new NetworkObjectType { Name = "host" }
            };
        }

        private static NetworkObject CreateNetworkGroup(long id, params NetworkObject[] members)
        {
            return new()
            {
                Id = id,
                Name = $"group-{id}",
                Uid = $"uid-{id}",
                Type = new NetworkObjectType { Name = ObjectType.Group },
                ObjectGroupFlats = [.. members.Select(member => new GroupFlat<NetworkObject> { Id = member.Id, Object = member })]
            };
        }

        private static NetworkService CreateService(long id, string name, int? protoId, int? port)
        {
            return new()
            {
                Id = id,
                Name = name,
                Uid = $"uid-{id}",
                ProtoId = protoId,
                DestinationPort = port,
                DestinationPortEnd = port,
                Type = new NetworkServiceType { Name = "simple" }
            };
        }

        private static NetworkService CreateTcpService(long id)
        {
            return CreateService(id, $"tcp-{id}", kTcp, 8000 + (int)id);
        }

        private static NetworkService CreateServiceGroup(long id, params NetworkService[] members)
        {
            return new()
            {
                Id = id,
                Name = $"service-group-{id}",
                Uid = $"uid-{id}",
                Type = new NetworkServiceType { Name = ServiceType.Group },
                ServiceGroupFlats = [.. members.Select(member => new GroupFlat<NetworkService> { Id = member.Id, Object = member })]
            };
        }

        private static FlowSvcObject CreateFlowSvcObject(long id, NetworkService service)
        {
            int protoId = service.ProtoId ?? throw new ArgumentException("Service protocol is required.", nameof(service));
            int port = service.DestinationPort ?? throw new ArgumentException("Service port is required.", nameof(service));
            return new()
            {
                Id = id,
                ProtoId = protoId,
                PortStart = port,
                PortEnd = port,
                Hash = FlowHashGenerator.GenerateSvcObjectHash(protoId, port, port),
                Services = [service]
            };
        }

        private static Rule CreateRule(NetworkObject source, NetworkObject destination, NetworkService service)
        {
            return new()
            {
                Id = 99,
                Uid = "rule-99",
                Froms = [new NetworkLocation(new NetworkUser(), source)],
                Tos = [new NetworkLocation(new NetworkUser(), destination)],
                Services = [new ServiceWrapper { Content = service }]
            };
        }
    }
}
