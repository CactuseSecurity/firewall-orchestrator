using FWO.Data;
using FWO.Data.Flow;
using FWO.Services;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class FlowSyncRunPlanTest
    {
        private static readonly List<SuperMgmToMgmsMapping> kSuperManagement =
            [new SuperMgmToMgmsMapping { SuperMgmId = 1, SubMgmIds = [new SubMgmId { MgmId = 11 }, new SubMgmId { MgmId = 12 }] }];

        [Test]
        public void Build_TakesNewestPendingImportPerManagementAndAddsRequestedManagements()
        {
            List<ImportControl> pendingImports =
            [
                new() { ControlId = 5, MgmId = 7 },
                new() { ControlId = 9, MgmId = 7 },
                new() { ControlId = 6, MgmId = null }
            ];

            FlowSyncRunPlan plan = FlowSyncRunPlan.Build(FlowSyncRunMode.ImportsAndRequests, pendingImports, [8, 8], [], "");

            Assert.That(plan.PendingImportsByManagement, Is.EqualTo((List<(int, long)>)[(7, 9)]));
            Assert.That(plan.RequestedManagementIds, Is.EqualTo((List<int>)[8]));
            Assert.That(plan.ManagementIdsToSync, Is.EquivalentTo((List<int>)[7, 8]));
            Assert.That(plan.UseManagementNamesForFlow, Is.False);
        }

        [Test]
        public void Build_InRequestsOnlyModeKeepsOnlyPendingImportsOfRequestedManagements()
        {
            List<ImportControl> pendingImports = [new() { ControlId = 5, MgmId = 7 }, new() { ControlId = 6, MgmId = 8 }];

            FlowSyncRunPlan plan = FlowSyncRunPlan.Build(FlowSyncRunMode.RequestsOnly, pendingImports, [8], [], "");

            Assert.That(plan.PendingImportsByManagement, Is.EqualTo((List<(int, long)>)[(8, 6)]));
            Assert.That(plan.ManagementIdsToSync, Is.EqualTo((List<int>)[8]));
        }

        [Test]
        public void Build_AddsSubManagementsOfRequestedSuperManagementAndSynchronizesThemLast()
        {
            FlowSyncRunPlan plan = FlowSyncRunPlan.Build(FlowSyncRunMode.RequestsOnly, [], [1], kSuperManagement, "");

            Assert.That(plan.ManagementIdsToSync, Is.EqualTo((List<int>)[1, 11, 12]));
            Assert.That(plan.SuperMgmToSubMgmIds[1], Is.EqualTo((List<int>)[11, 12]));
        }

        [Test]
        public void Build_OrdersByConfiguredManagementRanking()
        {
            FlowSyncRunPlan plan = FlowSyncRunPlan.Build(FlowSyncRunMode.ImportsAndRequests,
                [new() { ControlId = 5, MgmId = 7 }], [8], [], "[8,7]");

            Assert.That(plan.ManagementIdsToSync, Is.EqualTo((List<int>)[8, 7]));
            Assert.That(plan.UseManagementNamesForFlow, Is.True);
        }

        [Test]
        public void Build_IsEmptyWithoutPendingImportsAndRequests()
        {
            Assert.That(FlowSyncRunPlan.Build(FlowSyncRunMode.ImportsAndRequests, [new() { ControlId = 5, MgmId = null }], [], [], "").IsEmpty, Is.True);
        }
    }
}
