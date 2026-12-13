using FWO.Data;
using FWO.Data.Workflow;
using FWO.Services.Workflow;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class WorkflowTaskOwnersTest
    {
        [Test]
        public void GetTaskOwnerIds_CollectsOwnersOfAllTasks()
        {
            WfReqTask first = new() { Owners = [new FwoOwnerDataHelper { Owner = new FwoOwner { Id = 1 } }] };
            WfReqTask second = new()
            {
                Owners = [new FwoOwnerDataHelper { Owner = new FwoOwner { Id = 1 } }, new FwoOwnerDataHelper { Owner = new FwoOwner { Id = 2 } }]
            };

            HashSet<int> ownerIds = WorkflowTaskOwners.GetTaskOwnerIds([first, second, new WfReqTask()]);

            Assert.That(ownerIds, Is.EquivalentTo((List<int>)[1, 2]));
        }

        [TestCase(1, true)]
        [TestCase(3, false)]
        [TestCase(null, false)]
        public void BelongsToTaskOwner_ChecksAppIdAgainstTaskOwners(int? appId, bool expected)
        {
            Assert.That(WorkflowTaskOwners.BelongsToTaskOwner(appId, [1, 2]), Is.EqualTo(expected));
        }
    }
}
