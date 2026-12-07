using FWO.Data;
using FWO.Data.Flow;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class FlowManagementCoverageTest
    {
        private static Management CreateManagement(int id, string name, params long?[] flowObjectIds)
        {
            return new Management
            {
                Id = id,
                Name = name,
                Services = [.. flowObjectIds.Select((flowObjectId, index) => new NetworkService { Id = id * 100 + index, FlowServiceObjectId = flowObjectId })]
            };
        }

        private static FlowManagementCoverage Build(params Management[] managements)
        {
            return FlowManagementCoverage.Build(managements, management => management.Services.Select(service => service.FlowServiceObjectId));
        }

        [Test]
        public void Build_CountsEachManagementOnceAndListsTheirNames()
        {
            FlowManagementCoverage coverage = Build(
                CreateManagement(1, "fw-b", 5, 5, 6),
                CreateManagement(2, "fw-a", 5, null));

            Assert.Multiple(() =>
            {
                Assert.That(coverage.TotalManagements, Is.EqualTo(2));
                Assert.That(coverage.Count(5), Is.EqualTo(2));
                Assert.That(coverage.FormatCount(5), Is.EqualTo("2 / 2"));
                Assert.That(coverage.FormatNames(5), Is.EqualTo("fw-a, fw-b"));
                Assert.That(coverage.Count(6), Is.EqualTo(1));
                Assert.That(coverage.FormatNames(6), Is.EqualTo("fw-b"));
            });
        }

        [Test]
        public void UnmappedFlowObject_HasNoManagement()
        {
            FlowManagementCoverage coverage = Build(CreateManagement(1, "fw-a", 5));

            Assert.Multiple(() =>
            {
                Assert.That(coverage.Count(99), Is.Zero);
                Assert.That(coverage.FormatCount(99), Is.EqualTo("0 / 1"));
                Assert.That(coverage.FormatNames(99), Is.Empty);
                Assert.That(FlowManagementCoverage.Empty.TotalManagements, Is.Zero);
            });
        }
    }
}
