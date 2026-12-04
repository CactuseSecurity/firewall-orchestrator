using FWO.Data.Flow;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class FlowCustomObjectRowsTest
    {
        private static FlowObjectMappingRow Mapping(long flowObjectId, int managementId, string managementName, long objectId, string objectName, bool isLeading)
        {
            return new FlowObjectMappingRow
            {
                FlowObjectId = flowObjectId,
                ManagementId = managementId,
                ManagementName = managementName,
                ObjectId = objectId,
                ObjectName = objectName,
                ObjectUid = $"uid-{objectId}",
                IsLeading = isLeading
            };
        }

        [Test]
        public void Build_AttachesMappingsByManagementWithTheLeadingObjectFirstAndIgnoresOtherFlowObjects()
        {
            List<FlowCustomObjectRow> rows = FlowCustomObjectRows.Build(
                [new FlowCustomObjectRow { FlowObjectId = 2, Name = "icmp" }, new FlowCustomObjectRow { FlowObjectId = 1, Name = "gre" }],
                [
                    Mapping(2, 20, "mgm B", 21, "icmp", true),
                    Mapping(2, 10, "mgm A", 11, "icmp-b", false),
                    Mapping(2, 10, "mgm A", 12, "icmp-a", true),
                    Mapping(99, 10, "mgm A", 13, "other", true)
                ]);

            Assert.That(rows.Select(row => row.Name), Is.EqualTo(new List<string> { "gre", "icmp" }));
            Assert.That(rows[0].Mappings, Is.Empty);
            Assert.That(rows[1].Mappings.Select(mapping => mapping.ObjectId), Is.EqualTo(new List<long> { 12, 11, 21 }));
        }

        [Test]
        public void FormatMappingSummary_MarksTheLeadingObjectOnlyWhereAManagementHasSeveral()
        {
            FlowCustomObjectRow row = new()
            {
                FlowObjectId = 2,
                Name = "icmp",
                Mappings = [Mapping(2, 10, "mgm A", 12, "icmp-a", true), Mapping(2, 10, "mgm A", 11, "icmp-b", false), Mapping(2, 20, "mgm B", 21, "icmp", true)]
            };

            Assert.That(row.FormatMappingSummary("leading", "none"), Is.EqualTo("mgm A: icmp-a (leading), icmp-b; mgm B: icmp"));
            Assert.That(new FlowCustomObjectRow().FormatMappingSummary("leading", "none"), Is.EqualTo("none"));
        }

        [Test]
        public void GetLeading_ReturnsTheLeadingObjectOfTheManagement()
        {
            FlowCustomObjectRow row = new() { Mappings = [Mapping(2, 10, "mgm A", 11, "icmp-b", false), Mapping(2, 10, "mgm A", 12, "icmp-a", true)] };

            Assert.That(row.GetLeading(10)?.ObjectId, Is.EqualTo(12));
            Assert.That(row.GetLeading(20), Is.Null);
        }

        [Test]
        public void GetSuccessor_IsTheNextObjectOfTheManagementOnlyWhenTheLeadingOneIsRemoved()
        {
            FlowObjectMappingRow leading = Mapping(2, 10, "mgm A", 12, "icmp-a", true);
            FlowObjectMappingRow additional = Mapping(2, 10, "mgm A", 11, "icmp-b", false);
            FlowCustomObjectRow row = new() { Mappings = [leading, additional, Mapping(2, 20, "mgm B", 21, "icmp", true)] };

            Assert.That(FlowCustomObjectRows.GetSuccessor(row, leading)?.ObjectId, Is.EqualTo(11));
            Assert.That(FlowCustomObjectRows.GetSuccessor(row, additional), Is.Null);
            Assert.That(FlowCustomObjectRows.GetSuccessor(new FlowCustomObjectRow { Mappings = [leading] }, leading), Is.Null);
        }

        [Test]
        public void SearchText_ContainsTheNamesOfTheMappedObjectsAndManagements()
        {
            FlowCustomObjectRow row = new() { FlowObjectId = 2, Name = "icmp", Details = "ICMP", Mappings = [Mapping(2, 10, "mgm A", 12, "icmp-a", true)] };

            Assert.That(row.SearchText, Does.Contain("mgm A icmp-a uid-12"));
            Assert.That(row.SearchText, Does.StartWith("2 icmp ICMP"));
        }
    }
}
