using FWO.Data;
using FWO.Data.Flow;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class FlowSyncSkipCauseEntryTest
    {
        [Test]
        public void Properties_DescribeAService()
        {
            FlowSyncSkipCauseEntry entry = new()
            {
                ManagementId = 7,
                ReasonName = nameof(FlowSyncSkipReason.ServiceWithoutPorts),
                Management = new Management { Id = 7, Name = "Branch-HAM" },
                Service = new NetworkService { Id = 3, Name = "icmp-echo", Uid = "uid-3" }
            };

            Assert.That(entry.Kind, Is.EqualTo(FlowSyncSkipCauseKind.Service));
            Assert.That(entry.ObjectId, Is.EqualTo(3));
            Assert.That(entry.ObjectName, Is.EqualTo("icmp-echo"));
            Assert.That(entry.ObjectUid, Is.EqualTo("uid-3"));
            Assert.That(entry.ManagementName, Is.EqualTo("Branch-HAM"));
            Assert.That(entry.Reason, Is.EqualTo(FlowSyncSkipReason.ServiceWithoutPorts));
            Assert.That(entry.IsMappable, Is.True);
            Assert.That(entry.IsMappedSinceSync, Is.False);
        }

        [Test]
        public void Properties_DescribeANetworkObjectAndATimeObject()
        {
            FlowSyncSkipCauseEntry networkObject = new()
            {
                ManagementId = 8,
                ReasonName = nameof(FlowSyncSkipReason.NetworkObjectWithoutIp),
                NetworkObject = new NetworkObject { Id = 1, Name = "www", Uid = "uid-1", FlowNetworkObjectId = 5 }
            };
            FlowSyncSkipCauseEntry timeObject = new()
            {
                ReasonName = nameof(FlowSyncSkipReason.TimeObjectWithoutTimes),
                TimeObject = new TimeObject { Id = 2, Name = "weekdays", Uid = "uid-2" }
            };

            Assert.That(networkObject.Kind, Is.EqualTo(FlowSyncSkipCauseKind.NetworkObject));
            Assert.That(networkObject.ManagementName, Is.EqualTo("#8"));
            Assert.That(networkObject.IsMappedSinceSync, Is.True);
            Assert.That(timeObject.Kind, Is.EqualTo(FlowSyncSkipCauseKind.TimeObject));
            Assert.That(timeObject.ObjectName, Is.EqualTo("weekdays"));
            Assert.That(timeObject.IsMappable, Is.True);
        }

        [Test]
        public void Reason_IsUnknownForAnUnknownName()
        {
            FlowSyncSkipCauseEntry entry = new() { ReasonName = "SomethingNew", NetworkObject = new NetworkObject { Id = 1 } };

            Assert.That(entry.Reason, Is.EqualTo(FlowSyncSkipReason.Unknown));
            Assert.That(entry.IsMappable, Is.False);
        }
    }
}
