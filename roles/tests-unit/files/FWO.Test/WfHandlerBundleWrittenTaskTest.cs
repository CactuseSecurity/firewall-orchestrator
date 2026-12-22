using FWO.Data.Workflow;
using FWO.Services.Workflow;
using NUnit.Framework;
using static FWO.Test.WfHandlerSelectivePromotionTest;

namespace FWO.Test
{
    /// <summary>
    /// Tests that the request tasks of a bundle following a promoted implementation task do not pass an implementation
    /// task of their own the provisioning is still writing.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class WfHandlerBundleWrittenTaskTest
    {
        private const string kBundleId = "bundle-1-2";
        private const long kManualImplTaskId = 10;
        private const long kAutomaticImplTaskId = 20;

        /// <summary>Ways of promoting the manual implementation task 10 of request task 1.</summary>
        public enum PromotionMode
        {
            TicketManual,
            RequestTaskManual,
            ImplTaskAutoForward,
            ImplTaskDialog
        }

        /// <summary>
        /// Request task 1 has the manual task 10, request task 2 of its bundle the task 20 on an automatic target, both
        /// visible. Promoting task 10 into "implemented" lets request task 1 finish. While FWO is still writing task 20 in
        /// "open", request task 2 keeps its state, and so the ticket is not finished; once task 20 is finished, request
        /// task 2 and the ticket finish with request task 1.
        /// </summary>
        /// <param name="mode">How task 10 is promoted.</param>
        /// <param name="task20BeingWritten">Whether FWO is still writing task 20, else it is finished.</param>
        [Test]
        public async Task PromotingTheManualTask_BundledTaskBeingWritten_KeepsItsRequestTaskOpen(
            [Values] PromotionMode mode, [Values] bool task20BeingWritten)
        {
            List<string> messages = [];
            WfHandler handler = CreateHandler(CreateApi(), messages, new());
            handler.userConfig.ReqConsiderBundling = true;
            WfReqTask reqTask1 = ReqTask(1, kOpenState, kManualManagementId);
            WfReqTask reqTask2 = ReqTask(2, kOpenState, kAutomaticManagementId);
            WfImplTask task20 = reqTask2.ImplementationTasks.Single();
            if (task20BeingWritten)
            {
                task20.SetImplementedAutomatically(true);
                task20.ProvisioningRunning = true;
            }
            else
            {
                task20.StateId = kImplementedState;
            }
            reqTask1.SetAddInfo(AdditionalInfoKeys.FlowBundleId, kBundleId);
            reqTask2.SetAddInfo(AdditionalInfoKeys.FlowBundleId, kBundleId);
            WfTicket ticket = Ticket(handler, reqTask1, reqTask2);

            bool promoted = await Promote(handler, ticket, reqTask1, mode);

            int expectedReqTask2State = task20BeingWritten ? kOpenState : kImplementedState;
            using (Assert.EnterMultipleScope())
            {
                Assert.That(promoted, Is.True);
                Assert.That(ImplTaskState(handler.ActTicket, kManualImplTaskId), Is.EqualTo(kImplementedState));
                Assert.That(ImplTaskState(handler.ActTicket, kAutomaticImplTaskId), Is.EqualTo(expectedReqTask2State), "left to the provisioning");
                Assert.That(ReqTaskState(handler.ActTicket, 1), Is.EqualTo(kImplementedState));
                Assert.That(ReqTaskState(handler.ActTicket, 2), Is.EqualTo(expectedReqTask2State));
                Assert.That(handler.ActTicket.StateId, task20BeingWritten ? Is.LessThan(kImplementedState) : Is.EqualTo(kImplementedState));
                Assert.That(messages, Is.Empty);
            }
        }

        private static async Task<bool> Promote(WfHandler handler, WfTicket ticket, WfReqTask reqTask1, PromotionMode mode)
        {
            WfImplTask task10 = reqTask1.ImplementationTasks.Single();
            switch (mode)
            {
                case PromotionMode.TicketManual:
                    return await handler.AutoPromote(ticket, WfObjectScopes.Ticket, kImplementedState, AutoPromoteTaskSelection.Manual);
                case PromotionMode.RequestTaskManual:
                    return await handler.AutoPromote(reqTask1, WfObjectScopes.RequestTask, kImplementedState, AutoPromoteTaskSelection.Manual);
                case PromotionMode.ImplTaskAutoForward:
                    return await handler.AutoPromote(task10, WfObjectScopes.ImplementationTask, kImplementedState);
                default:
                    handler.SetImplTaskEnv(task10);
                    await handler.PromoteImplTask(new WfStatefulObject { StateId = kImplementedState });
                    return ImplTaskState(handler.ActTicket, kManualImplTaskId) == kImplementedState;
            }
        }
    }
}
