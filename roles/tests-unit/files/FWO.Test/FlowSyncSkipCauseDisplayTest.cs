using FWO.Data;
using FWO.Data.Flow;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class FlowSyncSkipCauseDisplayTest
    {
        [TestCase(FlowSyncSkipReason.ServiceWithoutProtocol, "flow_skip_reason_service_without_protocol")]
        [TestCase(FlowSyncSkipReason.ServiceWithoutPorts, "flow_skip_reason_service_without_ports")]
        [TestCase(FlowSyncSkipReason.NetworkObjectWithoutIp, "flow_skip_reason_network_object_without_ip")]
        [TestCase(FlowSyncSkipReason.TimeObjectWithoutTimes, "flow_skip_reason_time_object_without_times")]
        [TestCase(FlowSyncSkipReason.GroupWithoutMembers, "flow_skip_reason_group_without_members")]
        [TestCase(FlowSyncSkipReason.GroupNotInFlow, "flow_skip_reason_group_not_in_flow")]
        [TestCase(FlowSyncSkipReason.Unknown, "flow_skip_reason_unknown")]
        public void GetReasonTextKey_ReturnsTheKeyOfTheReason(FlowSyncSkipReason reason, string expectedKey)
        {
            Assert.That(FlowSyncSkipCauseDisplay.GetReasonTextKey(reason), Is.EqualTo(expectedKey));
        }

        [Test]
        public void GetStatusTextKeyAndCanMap_DependOnReasonAndMapping()
        {
            FlowSyncSkipCauseEntry open = CreateServiceEntry(nameof(FlowSyncSkipReason.ServiceWithoutPorts), null);
            FlowSyncSkipCauseEntry mapped = CreateServiceEntry(nameof(FlowSyncSkipReason.ServiceWithoutPorts), 42);
            FlowSyncSkipCauseEntry notMappable = CreateServiceEntry(nameof(FlowSyncSkipReason.ServiceWithoutProtocol), null);

            Assert.That(FlowSyncSkipCauseDisplay.GetStatusTextKey(open), Is.EqualTo(FlowSyncSkipCauseDisplay.kStatusOpen));
            Assert.That(FlowSyncSkipCauseDisplay.GetStatusTextKey(mapped), Is.EqualTo(FlowSyncSkipCauseDisplay.kStatusMapped));
            Assert.That(FlowSyncSkipCauseDisplay.GetStatusTextKey(notMappable), Is.EqualTo(FlowSyncSkipCauseDisplay.kStatusNotMappable));
            Assert.That(FlowSyncSkipCauseDisplay.CanMap(open), Is.True);
            Assert.That(FlowSyncSkipCauseDisplay.CanMap(mapped), Is.False);
            Assert.That(FlowSyncSkipCauseDisplay.CanMap(notMappable), Is.False);
        }

        [Test]
        public void FormatTechnicalDetails_ShowsProtocolTypeOrGroup()
        {
            FlowSyncSkipCauseEntry service = CreateServiceEntry(nameof(FlowSyncSkipReason.ServiceWithoutPorts), null);
            service.Service!.Protocol = new NetworkProtocol { Name = "ICMP" };
            FlowSyncSkipCauseEntry serviceGroup = CreateServiceEntry(nameof(FlowSyncSkipReason.GroupWithoutMembers), null);
            serviceGroup.Service!.Type = new NetworkServiceType { Name = "group" };
            FlowSyncSkipCauseEntry networkObject = new() { NetworkObject = new NetworkObject { Id = 1, Type = new NetworkObjectType { Name = "domain" } } };
            FlowSyncSkipCauseEntry timeObject = new() { TimeObject = new TimeObject { Id = 2 } };

            Assert.That(FlowSyncSkipCauseDisplay.FormatTechnicalDetails(service), Is.EqualTo("ICMP"));
            Assert.That(FlowSyncSkipCauseDisplay.FormatTechnicalDetails(serviceGroup), Is.EqualTo("group"));
            Assert.That(FlowSyncSkipCauseDisplay.FormatTechnicalDetails(networkObject), Is.EqualTo("domain"));
            Assert.That(FlowSyncSkipCauseDisplay.FormatTechnicalDetails(timeObject), Is.EqualTo("-"));
        }

        [Test]
        public void FindSuggestion_ReturnsTheOnlyCompatibleCandidateWithTheSameName()
        {
            List<NetworkService> candidates =
            [
                new() { Id = 1, Name = " ICMP-Echo ", ProtoId = 1 },
                new() { Id = 2, Name = "icmp-echo", ProtoId = 58 },
                new() { Id = 3, Name = "icmp-reply", ProtoId = 1 }
            ];

            NetworkService? suggestion = FlowSyncSkipCauseDisplay.FindSuggestion(candidates, "icmp-echo", service => service.Name, service => service.ProtoId == 1);

            Assert.That(suggestion?.Id, Is.EqualTo(1));
        }

        [Test]
        public void FindSuggestion_ReturnsNothingForAmbiguousOrMissingMatchesOrEmptyName()
        {
            List<NetworkService> candidates = [new() { Id = 1, Name = "gre", ProtoId = 47 }, new() { Id = 2, Name = "GRE", ProtoId = 47 }];

            Assert.That(FlowSyncSkipCauseDisplay.FindSuggestion(candidates, "gre", service => service.Name, _ => true), Is.Null);
            Assert.That(FlowSyncSkipCauseDisplay.FindSuggestion(candidates, "esp", service => service.Name, _ => true), Is.Null);
            Assert.That(FlowSyncSkipCauseDisplay.FindSuggestion(candidates, " ", service => service.Name, _ => true), Is.Null);
        }

        [Test]
        public void WithSelectedFirst_MovesTheSelectedCandidateToTheFrontAndKeepsTheOtherOrder()
        {
            NetworkService first = new() { Id = 1 };
            NetworkService second = new() { Id = 2 };
            NetworkService selected = new() { Id = 3 };
            NetworkService last = new() { Id = 4 };

            List<NetworkService> reordered = FlowSyncSkipCauseDisplay.WithSelectedFirst([first, second, selected, last], selected);

            Assert.That(reordered.Select(service => service.Id), Is.EqualTo(new List<long> { 3, 1, 2, 4 }));
        }

        [Test]
        public void WithSelectedFirst_KeepsTheCandidatesWithoutSelection()
        {
            List<NetworkService> candidates = [new() { Id = 1 }, new() { Id = 2 }];

            Assert.That(FlowSyncSkipCauseDisplay.WithSelectedFirst(candidates, null), Is.SameAs(candidates));
        }

        private static FlowSyncSkipCauseEntry CreateServiceEntry(string reason, long? flowSvcObjectId)
        {
            return new FlowSyncSkipCauseEntry
            {
                ReasonName = reason,
                Service = new NetworkService { Id = 3, Name = "icmp-echo", Uid = "uid-3", ProtoId = 1, FlowServiceObjectId = flowSvcObjectId }
            };
        }

        [TestCase(FlowSyncSkipCauseKind.NetworkObject, "network_objects_without_flow", "type")]
        [TestCase(FlowSyncSkipCauseKind.Service, "service_objects_without_flow", "protocol")]
        [TestCase(FlowSyncSkipCauseKind.TimeObject, "time_objects_without_flow", null)]
        public void TitleKeys_NameTheKindOfObjectAndItsTechnicalData(FlowSyncSkipCauseKind kind, string listTitleKey, string? detailsTitleKey)
        {
            Assert.Multiple(() =>
            {
                Assert.That(FlowSyncSkipCauseDisplay.GetListTitleKey(kind), Is.EqualTo(listTitleKey));
                Assert.That(FlowSyncSkipCauseDisplay.GetTechnicalDetailsTitleKey(kind), Is.EqualTo(detailsTitleKey));
            });
        }
    }
}
