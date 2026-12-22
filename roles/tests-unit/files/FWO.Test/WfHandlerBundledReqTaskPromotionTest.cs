using FWO.Data.Workflow;
using FWO.Services.Workflow;
using NUnit.Framework;
using static FWO.Test.WfHandlerSelectivePromotionTest;

namespace FWO.Test
{
    /// <summary>
    /// Tests the promotion of a ticket whose request tasks form a bundle: the first request task of the bundle holds the
    /// implementation tasks of all of them, and the others, without implementation tasks of their own, follow it. A promotion
    /// that holds the first request task back, e.g. as FWO writes one of its implementation tasks (#6040), holds them back
    /// as well, so that they do not pass the task that implements them.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class WfHandlerBundledReqTaskPromotionTest
    {
        private const string kBundleId = "bundle-1-2";

        /// <summary>
        /// Request task 1 holds the manual task 10 and task 11 on an automatic target; request task 2 has no implementation
        /// tasks. Bundled, both form one bundle.
        /// </summary>
        private static (WfHandler Handler, List<string> Messages, WfTicket Ticket) BundleTicket(bool bundled, bool task11BeingWritten)
        {
            List<string> messages = [];
            WfHandler handler = CreateHandler(CreateApi(), messages, new());
            handler.userConfig.ReqConsiderBundling = bundled;
            WfReqTask leader = ReqTask(1, kOpenState, kManualManagementId, kAutomaticManagementId);
            leader.ImplementationTasks[1].SetImplementedAutomatically(task11BeingWritten);
            leader.ImplementationTasks[1].ProvisioningRunning = task11BeingWritten;
            WfReqTask follower = ReqTask(2, kOpenState);
            if (bundled)
            {
                leader.SetAddInfo(AdditionalInfoKeys.FlowBundleId, kBundleId);
                follower.SetAddInfo(AdditionalInfoKeys.FlowBundleId, kBundleId);
            }
            return (handler, messages, Ticket(handler, leader, follower));
        }

        /// <summary>
        /// A person promotes the ticket in the implementation phase while FWO writes task 11. Request task 2 of the bundle
        /// is held back with request task 1, so nothing is promoted and the person is told. Without bundle, request task 2
        /// is implemented as a whole by a person and promoted; with the bundle moving as a whole, it is promoted with it.
        /// </summary>
        [TestCase(true, true, kOpenState)]
        [TestCase(false, true, kImplementedState)]
        [TestCase(true, false, kImplementedState)]
        public async Task AllSelection_ImplementationPhase_MemberWithoutImplTasksFollowsItsBundle(bool bundled, bool task11BeingWritten,
            int expectedFollowerState)
        {
            (WfHandler handler, List<string> messages, WfTicket ticket) = BundleTicket(bundled, task11BeingWritten);

            await handler.AutoPromote(ticket, WfObjectScopes.Ticket, kImplementedState);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(ReqTaskState(handler.ActTicket, 2), Is.EqualTo(expectedFollowerState));
                Assert.That(ReqTaskState(handler.ActTicket, 1), Is.EqualTo(task11BeingWritten ? kOpenState : kImplementedState));
                Assert.That(messages, Has.Count.EqualTo(bundled && task11BeingWritten ? 1 : 0));
            }
        }

        /// <summary>
        /// The task selection "manual" promotes task 10 only, as task 11 is written to the firewall. Request task 2 of the
        /// bundle is not promoted as a whole, but follows request task 1, which stays below "implemented" with task 11.
        /// Without bundle, request task 2 is implemented as a whole by a person and promoted.
        /// </summary>
        [TestCase(true)]
        [TestCase(false)]
        public async Task ManualSelection_MemberWithoutImplTasksFollowsItsBundle(bool bundled)
        {
            (WfHandler handler, _, WfTicket ticket) = BundleTicket(bundled, false);

            bool promoted = await handler.AutoPromote(ticket, WfObjectScopes.Ticket, kImplementedState, AutoPromoteTaskSelection.Manual);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(promoted, Is.True);
                Assert.That(ImplTaskState(handler.ActTicket, 10), Is.EqualTo(kImplementedState));
                Assert.That(ImplTaskState(handler.ActTicket, 11), Is.EqualTo(kOpenState));
                Assert.That(ReqTaskState(handler.ActTicket, 1), Is.LessThan(kImplementedState));
                Assert.That(ReqTaskState(handler.ActTicket, 2), bundled ? Is.EqualTo(ReqTaskState(handler.ActTicket, 1)) : Is.EqualTo(kImplementedState));
            }
        }

        /// <summary>
        /// Once the bundle has no open implementation task left, the task selection "manual" promotes request task 1 with
        /// its task 10, and request task 2 follows it into "implemented".
        /// </summary>
        [Test]
        public async Task ManualSelection_BundleImplementedByAPerson_MemberFollowsIntoTheTarget()
        {
            List<string> messages = [];
            WfHandler handler = CreateHandler(CreateApi(), messages, new());
            handler.userConfig.ReqConsiderBundling = true;
            WfReqTask leader = ReqTask(1, kOpenState, kManualManagementId);
            WfReqTask follower = ReqTask(2, kOpenState);
            leader.SetAddInfo(AdditionalInfoKeys.FlowBundleId, kBundleId);
            follower.SetAddInfo(AdditionalInfoKeys.FlowBundleId, kBundleId);
            WfTicket ticket = Ticket(handler, leader, follower);

            bool promoted = await handler.AutoPromote(ticket, WfObjectScopes.Ticket, kImplementedState, AutoPromoteTaskSelection.Manual);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(promoted, Is.True);
                Assert.That(ReqTaskState(handler.ActTicket, 1), Is.EqualTo(kImplementedState));
                Assert.That(ReqTaskState(handler.ActTicket, 2), Is.EqualTo(kImplementedState));
            }
        }
    }
}
