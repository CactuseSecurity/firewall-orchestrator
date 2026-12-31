using FWO.Data.Workflow;
using FWO.Services.Workflow;
using NUnit.Framework;
using static FWO.Test.WfHandlerSelectivePromotionTest;

namespace FWO.Test
{
    /// <summary>
    /// Tests what the task selection "manual" of the auto-forward tells the user: nothing during the actions of a state
    /// event, which the user did not start as a promotion, and a failure instead of an exception in the request task scope.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class WfHandlerSelectivePromotionReportTest
    {
        /// <summary>
        /// An auto-forward run by a state event, e.g. after an approval in the middleware, only logs that nothing could be
        /// promoted: the state change the user made did happen.
        /// </summary>
        [TestCase(WfObjectScopes.Ticket)]
        [TestCase(WfObjectScopes.RequestTask)]
        public async Task ManualSelection_NothingManualInAStateEvent_OnlyLogs(WfObjectScopes scope)
        {
            List<string> messages = [];
            WfHandler handler = CreateHandler(CreateApi(), messages, new(SystemContext: true, ActsForCaller: true));
            WfReqTask automaticTask = ReqTask(1, kOpenState, kAutomaticManagementId);
            WfTicket ticket = Ticket(handler, automaticTask);
            handler.SetTicketEnv(ticket);
            WfStatefulObject promotedObject = scope == WfObjectScopes.Ticket ? ticket : automaticTask;

            bool promoted;
            using (handler.BeginStateEventActions())
            {
                promoted = await handler.AutoPromote(promotedObject, scope, kImplementedState, AutoPromoteTaskSelection.Manual);
            }

            using (Assert.EnterMultipleScope())
            {
                Assert.That(promoted, Is.False);
                Assert.That(ImplTaskState(handler.ActTicket, 10), Is.EqualTo(kOpenState));
                Assert.That(messages, Is.Empty);
            }
        }

        /// <summary>
        /// A failure in the request task scope, e.g. as the device specific settings cannot be read, is reported and
        /// promotes nothing, so that the other actions of the state still run.
        /// </summary>
        [Test]
        public async Task ManualSelection_RequestTaskScope_FailingSettings_ReportsAndPromotesNothing()
        {
            List<string> messages = [];
            InMemoryDeviceSpecificSettingsApiConnection api = CreateApi();
            WfHandler handler = CreateHandler(api, messages, new());
            WfReqTask manualTask = ReqTask(1, kOpenState, kManualManagementId);
            WfTicket ticket = Ticket(handler, manualTask);
            handler.SetTicketEnv(ticket);
            api.BeforeQueryAsync = query => throw new InvalidOperationException($"Simulated failure of {query}.");

            bool promoted = await handler.AutoPromote(manualTask, WfObjectScopes.RequestTask, kImplementedState, AutoPromoteTaskSelection.Manual);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(promoted, Is.False);
                Assert.That(ImplTaskState(handler.ActTicket, 10), Is.EqualTo(kOpenState));
                Assert.That(ReqTaskState(handler.ActTicket, 1), Is.EqualTo(kOpenState));
                Assert.That(messages, Has.Count.EqualTo(1));
            }
        }
    }
}
