using FWO.Data;
using FWO.Data.Middleware;
using FWO.Data.Workflow;
using FWO.Services.Workflow;
using FWO.Test.Mocks;
using NUnit.Framework;
using System.Net;
using System.Security.Claims;

namespace FWO.Test
{
    /// <summary>
    /// Tests the compliance check of the access tasks in the UI, which delegates the check of a stored ticket to the middleware.
    /// </summary>
    [TestFixture]
    internal class ActionHandlerComplianceMiddlewareTest
    {
        private static readonly List<string> kReasons = ["forbidden service"];

        [Test]
        public async Task CheckRequestTaskCompliance_InUiChecksStoredTicketInMiddleware()
        {
            ComplianceMiddlewareClient middleware = new()
            {
                Results =
                [
                    new RequestTaskComplianceResponse { TaskId = 61, IsCompliant = false, Reasons = [.. kReasons] },
                    new RequestTaskComplianceResponse { TaskId = 62, IsCompliant = true }
                ]
            };
            FixedResultPolicyChecker localChecker = new(new Dictionary<long, RequestTaskComplianceResult>());
            (_, ActionHandler handler) = await CreateUiHandler(middleware, localChecker);
            WfTicket ticket = Ticket(601, ApprovalComplianceTestHelper.CheckableAccessTask(61, "a"), ApprovalComplianceTestHelper.CheckableAccessTask(62, "b"));

            IReadOnlyDictionary<long, RequestTaskComplianceResult>? results = await handler.CheckRequestTaskCompliance(ticket, recheckAll: true);

            Assert.Multiple(() =>
            {
                Assert.That(middleware.Requests, Is.EqualTo(new List<(long, bool)> { (601, true) }));
                Assert.That(localChecker.CheckCount, Is.Zero);
                Assert.That(results!.Keys, Is.EquivalentTo(new List<long> { 61, 62 }));
                Assert.That(results[61].IsCompliant, Is.False);
                Assert.That(results[61].Reasons, Is.EqualTo(kReasons));
                Assert.That(results[62].IsCompliant, Is.True);
                Assert.That(handler.MatchesLastComplianceCheck(ticket), Is.True);
            });
        }

        [Test]
        public async Task CheckRequestTaskCompliance_InUiReusesTheLastMiddlewareResultForUnchangedContent()
        {
            ComplianceMiddlewareClient middleware = new()
            {
                Results = [new RequestTaskComplianceResponse { TaskId = 63, IsCompliant = true }]
            };
            (_, ActionHandler handler) = await CreateUiHandler(middleware);
            WfTicket ticket = Ticket(603, ApprovalComplianceTestHelper.CheckableAccessTask(63, "a"));

            await handler.CheckRequestTaskCompliance(ticket);
            await handler.CheckRequestTaskCompliance(ticket);

            Assert.That(middleware.Requests, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task CheckRequestTaskCompliance_InUiStoresTheMiddlewareResults()
        {
            ComplianceMiddlewareClient middleware = new()
            {
                Results =
                [
                    new RequestTaskComplianceResponse { TaskId = 64, IsCompliant = false, Reasons = [.. kReasons] },
                    new RequestTaskComplianceResponse { TaskId = 65, IsCompliant = true }
                ]
            };
            (_, ActionHandler handler) = await CreateUiHandler(middleware);
            WfReqTask notAllowed = ApprovalComplianceTestHelper.CheckableAccessTask(64, "a");
            WfReqTask allowed = ApprovalComplianceTestHelper.CheckableAccessTask(65, "b");

            await handler.CheckRequestTaskCompliance(Ticket(604, notAllowed, allowed), recheckAll: true, storeResults: true);

            Assert.Multiple(() =>
            {
                Assert.That(RequestTaskCompliance.StoredResult(notAllowed), Is.False);
                Assert.That(RequestTaskCompliance.StoredResult(allowed), Is.True);
            });
        }

        [TestCase(true, null)]
        [TestCase(false, true)]
        public async Task CheckRequestTaskCompliance_InUiFailedMiddlewareCheckReturnsNull(bool storeResults, bool? expectedStoredResult)
        {
            ComplianceMiddlewareClient middleware = new() { FailureStatus = HttpStatusCode.InternalServerError };
            (_, ActionHandler handler) = await CreateUiHandler(middleware);
            WfReqTask task = ApprovalComplianceTestHelper.CheckableAccessTask(66, "a");
            task.SetAddInfo(AdditionalInfoKeys.ComplianceOk, "true");
            WfTicket ticket = Ticket(606, task);

            IReadOnlyDictionary<long, RequestTaskComplianceResult>? results = await handler.CheckRequestTaskCompliance(ticket, recheckAll: true, storeResults);

            Assert.Multiple(() =>
            {
                Assert.That(results, Is.Null);
                Assert.That(RequestTaskCompliance.StoredResult(task), Is.EqualTo(expectedStoredResult));
                Assert.That(handler.MatchesLastComplianceCheck(ticket), Is.Null);
            });
        }

        [Test]
        public async Task CheckRequestTaskCompliance_InUiChecksUnsavedTicketLocally()
        {
            ComplianceMiddlewareClient middleware = new();
            FixedResultPolicyChecker localChecker = new(new Dictionary<long, RequestTaskComplianceResult> { [67] = new(67, false, kReasons) });
            (_, ActionHandler handler) = await CreateUiHandler(middleware, localChecker);

            IReadOnlyDictionary<long, RequestTaskComplianceResult>? results = await handler.CheckRequestTaskCompliance(
                Ticket(0, ApprovalComplianceTestHelper.CheckableAccessTask(67, "a")));

            Assert.Multiple(() =>
            {
                Assert.That(middleware.Requests, Is.Empty);
                Assert.That(localChecker.CheckCount, Is.EqualTo(1));
                Assert.That(results![67].IsCompliant, Is.False);
            });
        }

        [Test]
        public async Task CheckRequestTaskCompliance_InUiWithoutLocalCheckerCannotCheckUnsavedTicket()
        {
            ComplianceMiddlewareClient middleware = new();
            (_, ActionHandler handler) = await CreateUiHandler(middleware);
            WfTicket ticket = Ticket(0, ApprovalComplianceTestHelper.CheckableAccessTask(69, "a"));

            IReadOnlyDictionary<long, RequestTaskComplianceResult>? results = await handler.CheckRequestTaskCompliance(ticket);

            Assert.Multiple(() =>
            {
                Assert.That(results, Is.Null);
                Assert.That(middleware.Requests, Is.Empty);
                Assert.That(handler.MatchesLastComplianceCheck(ticket), Is.Null);
            });
        }

        [Test]
        public async Task CheckRequestTaskCompliance_InUiWithoutPolicyCheckAsksNothing()
        {
            ComplianceMiddlewareClient middleware = new();
            WfHandler wfHandler = CreateUiWfHandler(middleware, null);
            ActionHandler handler = new(new SimulatedApiConnection(), wfHandler, null, false);
            await handler.Init([]);

            IReadOnlyDictionary<long, RequestTaskComplianceResult>? results = await handler.CheckRequestTaskCompliance(
                Ticket(608, ApprovalComplianceTestHelper.CheckableAccessTask(68, "a")));

            Assert.Multiple(() =>
            {
                Assert.That(results, Is.Null);
                Assert.That(middleware.Requests, Is.Empty);
            });
        }

        /// <summary>Creates an action handler as used in the UI, with a middleware client and a conditional policy check.</summary>
        internal static async Task<(WfHandler WfHandler, ActionHandler ActionHandler)> CreateUiHandler(ComplianceMiddlewareClient middleware,
            IRequestedRulePolicyChecker? localChecker = null)
        {
            WfHandler wfHandler = CreateUiWfHandler(middleware, localChecker);
            ActionHandler handler = new(new SimulatedApiConnection(), wfHandler, null, false, localChecker);
            List<WfState> states = [new WfState { Id = 2, Actions = [ApprovalComplianceTestHelper.ConditionalPolicyCheckAction()] }];
            await handler.Init(states);
            wfHandler.ActionHandler = handler;
            return (wfHandler, handler);
        }

        private static WfHandler CreateUiWfHandler(ComplianceMiddlewareClient middleware, IRequestedRulePolicyChecker? localChecker)
        {
            return new WfHandler((_, _, _, _) => { }, new SimulatedUserConfig(), new ClaimsPrincipal(), new SimulatedApiConnection(),
                middleware, WorkflowPhases.approval, localChecker);
        }

        private static WfTicket Ticket(long id, params WfReqTask[] tasks)
        {
            return new WfTicket { Id = id, Tasks = [.. tasks] };
        }
    }
}
