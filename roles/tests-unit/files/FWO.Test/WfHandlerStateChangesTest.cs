using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Data;
using FWO.Data.Workflow;
using FWO.Services;
using FWO.Services.Workflow;
using FWO.Test.Mocks;
using NUnit.Framework;
using System.Net;
using System.Reflection;
using System.Security.Claims;
using System.Text;
using FWO.Test.Helpers;

namespace FWO.Test
{
    [TestFixture]
    internal class WfHandlerStateChangesTest
    {
        private static readonly int[] kPromotedTaskStates = [2, 2];
        private static readonly int[] kApprovalOutcomeStates = [99, 610];
        // triggerActions, targetTicketStateId, approvalComment, storedTicket of UpdateRequestTasksFromTicket
        private static readonly object?[] kUpdateRequestTasksArguments = [true, null, null, null];

        private static void SetMatrix(WfHandler handler, string taskType, StateMatrix matrix)
        {
            FieldInfo? field = typeof(WfHandler).GetField("stateMatrixDict", BindingFlags.NonPublic | BindingFlags.Instance);
            StateMatrixDict dict = (StateMatrixDict)(field?.GetValue(handler) ?? new StateMatrixDict());
            dict.Matrices[taskType] = matrix;
        }

        /// <summary>
        /// Wires the db access the way production does: on the handler's own action handler, not on a
        /// second instance. State actions delegated from the db access therefore reach the same action
        /// handler the promote later flushes the email bundle through.
        /// </summary>
        private static void SetDbAccess(WfHandler handler, ApiConnection apiConnection)
        {
            ActionHandler actionHandler = handler.ActionHandler ?? new ActionHandler(apiConnection, handler);
            actionHandler.Init([]).GetAwaiter().GetResult();
            handler.ActionHandler = actionHandler;
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, handler.userConfig, apiConnection, actionHandler, true, WorkflowPhases.request);
            typeof(WfHandler).GetField("dbAcc", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(handler, dbAccess);
        }

        [Test]
        public async Task PromoteTicket_SetsStateAndCompletionAndResetsFlags()
        {
            WfHandler handler = new();
            handler.MasterStateMatrix = new StateMatrix
            {
                MinTicketCompleted = 2,
                LowestEndState = 10,
                PhaseActive = new() { { WorkflowPhases.planning, false } }
            };
            handler.ActTicket = new WfTicket { Id = 1, StateId = 0 };
            handler.TicketList.Add(handler.ActTicket);
            handler.DisplayTicketMode = true;
            handler.EditTicketMode = true;
            handler.AddTicketMode = true;
            handler.DisplayPromoteTicketMode = true;
            handler.DisplaySaveTicketMode = true;

            bool ok = await handler.PromoteTicket(new WfStatefulObject { StateId = 2 });

            Assert.That(ok, Is.True);
            Assert.That(handler.ActTicket.StateId, Is.EqualTo(2));
            Assert.That(handler.ActTicket.CompletionDate, Is.Not.Null);
            Assert.That(handler.DisplayTicketMode, Is.False);
            Assert.That(handler.EditTicketMode, Is.False);
            Assert.That(handler.AddTicketMode, Is.False);
            Assert.That(handler.DisplayPromoteTicketMode, Is.False);
            Assert.That(handler.DisplaySaveTicketMode, Is.False);
        }

        [Test]
        public async Task PromoteTicketAndTasks_ReportsEmailFailureButStillSucceeds()
        {
            List<string> displayedMessages = [];
            MonitoringStateChangeApiConn apiConn = new();
            using TestMiddlewareClient middlewareClient = new();
            middlewareClient.UseHandler(new SingleResponseHandler(HttpStatusCode.InternalServerError, "\"flush failed\""));
            WfHandler handler = BuildBundleFlushHandler(displayedMessages, apiConn, middlewareClient);
            SetMatrix(handler, WfTaskType.access.ToString(), new StateMatrix { MinTicketCompleted = 99 });
            handler.ActTicket = new WfTicket
            {
                Id = 42,
                StateId = 0,
                Tasks = [new WfReqTask { Id = 7, TicketId = 42, StateId = 0, TaskType = WfTaskType.access.ToString() }]
            };
            handler.TicketList.Add(handler.ActTicket);
            SetDbAccess(handler, apiConn);

            bool ok = await handler.PromoteTicketAndTasks(new WfStatefulObject { StateId = 2 });

            Assert.Multiple(() =>
            {
                Assert.That(ok, Is.True, "a failed email flush must not turn a completed state change into a failure");
                Assert.That(displayedMessages, Has.Some.Contains("bundled emails could not be sent"));
                Assert.That(handler.WorkflowEmailBundleId, Is.Null, "the bundle must be cleared afterwards");
            });
        }

        [Test]
        public async Task PromoteTicketAndTasks_SkipsFlushAndStaysSilentWhenNothingWasBundled()
        {
            List<string> displayedMessages = [];
            MonitoringStateChangeApiConn apiConn = new();
            using TestMiddlewareClient middlewareClient = new();
            RecordingFlushHandler flushHandler = new();
            middlewareClient.UseHandler(flushHandler);
            WfHandler handler = BuildBundleFlushHandler(displayedMessages, apiConn, middlewareClient);
            // A ticket without request tasks delegates nothing under the bundle, so no collector can
            // exist middleware side and the flush round trip would only risk a bogus delivery error.
            handler.ActTicket = new WfTicket { Id = 44, StateId = 0, Tasks = [] };
            handler.TicketList.Add(handler.ActTicket);
            SetDbAccess(handler, apiConn);

            bool ok = await handler.PromoteTicketAndTasks(new WfStatefulObject { StateId = 2 });

            Assert.Multiple(() =>
            {
                Assert.That(ok, Is.True);
                Assert.That(flushHandler.FlushOnlyRequestCount, Is.Zero, "an empty bundle must not cost a round trip");
                Assert.That(displayedMessages, Is.Empty, "nothing failed, so the user must not be told emails were lost");
                Assert.That(handler.WorkflowEmailBundleId, Is.Null);
            });
        }

        [Test]
        public async Task PromoteTicketAndTasks_ReportsFailedFlushOnlyOnce()
        {
            List<string> displayedMessages = [];
            MonitoringStateChangeApiConn apiConn = new();
            using TestMiddlewareClient middlewareClient = new();
            middlewareClient.UseHandler(new SingleResponseHandler(HttpStatusCode.InternalServerError, "\"flush failed\""));
            WfHandler handler = BuildBundleFlushHandler(displayedMessages, apiConn, middlewareClient);
            SetMatrix(handler, WfTaskType.access.ToString(), new StateMatrix { MinTicketCompleted = 99 });
            handler.ActTicket = new WfTicket
            {
                Id = 43,
                StateId = 0,
                Tasks = [new WfReqTask { Id = 9, TicketId = 43, StateId = 0, TaskType = WfTaskType.access.ToString() }]
            };
            handler.TicketList.Add(handler.ActTicket);
            SetDbAccess(handler, apiConn);

            await handler.PromoteTicketAndTasks(new WfStatefulObject { StateId = 2 });

            Assert.That(displayedMessages.Count(message => message.Contains("bundled emails could not be sent")),
                Is.EqualTo(1), "one delivery failure must not be reported twice");
            // Ids differ per test on purpose: middleware delegation is deduplicated by a static key over
            // scope, object, ticket, state and phase, so shared ids would silently drop the delegation.
        }

        [Test]
        public async Task PromoteTicketAndTasks_FlushesCapturedEmailsWhenTaskLoopThrows()
        {
            List<string> displayedMessages = [];
            MonitoringStateChangeApiConn apiConn = new();
            using TestMiddlewareClient middlewareClient = new();
            RecordingFlushHandler flushHandler = new();
            middlewareClient.UseHandler(flushHandler);
            WfHandler handler = BuildBundleFlushHandler(displayedMessages, apiConn, middlewareClient);
            // The first task has a matrix and delegates under the bundle, the second has none so the
            // request task loop throws afterwards - an abort after something was already captured.
            SetMatrix(handler, WfTaskType.access.ToString(), new StateMatrix { MinTicketCompleted = 99 });
            handler.ActTicket = new WfTicket
            {
                Id = 45,
                StateId = 0,
                Tasks =
                [
                    new WfReqTask { Id = 10, TicketId = 45, StateId = 0, TaskType = WfTaskType.access.ToString() },
                    new WfReqTask { Id = 11, TicketId = 45, StateId = 0, TaskType = WfTaskType.master.ToString() }
                ]
            };
            handler.TicketList.Add(handler.ActTicket);
            SetDbAccess(handler, apiConn);

            bool ok = await handler.PromoteTicketAndTasks(new WfStatefulObject { StateId = 2 });

            Assert.Multiple(() =>
            {
                Assert.That(ok, Is.False, "the promote itself failed");
                Assert.That(flushHandler.FlushOnlyRequestCount, Is.EqualTo(1),
                    "captured emails were suppressed at their action, so an aborted promote must still flush them");
                Assert.That(handler.WorkflowEmailBundleId, Is.Null);
            });
        }

        private static WfHandler BuildBundleFlushHandler(List<string> displayedMessages, ApiConnection apiConnection,
            TestMiddlewareClient middlewareClient)
        {
            WfHandler handler = new((_, _, message, _) => displayedMessages.Add(message),
                new SimulatedUserConfig(), new ClaimsPrincipal(), apiConnection, middlewareClient, WorkflowPhases.request)
            {
                MasterStateMatrix = new StateMatrix
                {
                    MinTicketCompleted = 99,
                    LowestEndState = 10,
                    PhaseActive = new() { { WorkflowPhases.planning, false } }
                }
            };
            handler.ActionHandler = new ActionHandler(apiConnection, handler);
            handler.ActionHandler.Init([]).GetAwaiter().GetResult();
            return handler;
        }

        private sealed class RecordingFlushHandler : HttpMessageHandler
        {
            public int FlushOnlyRequestCount { get; private set; }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                string body = request.Content != null ? await request.Content.ReadAsStringAsync(cancellationToken) : "";
                if (body.Contains("\"EmailBundleFlushOnly\":true", StringComparison.OrdinalIgnoreCase)
                    || body.Contains("\"emailBundleFlushOnly\":true", StringComparison.OrdinalIgnoreCase))
                {
                    ++FlushOnlyRequestCount;
                }

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"success\":true,\"messages\":[],\"errorMessage\":\"\"}", Encoding.UTF8, "application/json")
                };
            }
        }

        [Test]
        public async Task PromoteReqTask_SetsStartAndHandlerAndClearsFlag()
        {
            WfHandler handler = new();
            handler.MasterStateMatrix = new StateMatrix
            {
                LowestInputState = 0,
                LowestStartedState = 2,
                LowestEndState = 5,
                PhaseActive = new() { { WorkflowPhases.planning, false } }
            };
            handler.ActStateMatrix = new StateMatrix
            {
                LowestInputState = 0,
                LowestStartedState = 2,
                LowestEndState = 5
            };
            handler.ActReqTask = new WfReqTask { Id = 7, TicketId = 10, StateId = 0 };
            handler.ActTicket = new WfTicket { Id = 10, Tasks = { handler.ActReqTask } };
            handler.DisplayPromoteReqTaskMode = true;

            await handler.PromoteReqTask(new WfStatefulObject { StateId = 2 });

            Assert.That(handler.ActReqTask.StateId, Is.EqualTo(2));
            Assert.That(handler.ActReqTask.Start, Is.Not.Null);
            Assert.That(handler.ActReqTask.CurrentHandler, Is.EqualTo(handler.userConfig.User));
            Assert.That(handler.DisplayPromoteReqTaskMode, Is.False);
        }

        [Test]
        public async Task PromoteReqTask_UpdatesThePendingApprovalObject()
        {
            StateMatrix matrix = new()
            {
                LowestStartedState = 2,
                LowestEndState = 10,
                ApprovalLowestEndState = 5,
                PhaseActive = new() { { WorkflowPhases.approval, true } }
            };
            WfApproval approval = new() { Id = 12, TaskId = 7, StateId = 0 };
            WfReqTask reqTask = new()
            {
                Id = 7,
                TicketId = 10,
                TaskType = WfTaskType.access.ToString(),
                StateId = 0,
                Approvals = { approval }
            };
            WfHandler handler = new()
            {
                Phase = WorkflowPhases.approval,
                ActReqTask = reqTask,
                ActTicket = new WfTicket { Id = 10, Tasks = { reqTask } },
                MasterStateMatrix = new StateMatrix { LowestEndState = 10 },
                ActStateMatrix = matrix
            };
            SetMatrix(handler, WfTaskType.access.ToString(), matrix);

            await handler.PromoteReqTask(new WfStatefulObject { StateId = 2 });

            Assert.Multiple(() =>
            {
                Assert.That(reqTask.StateId, Is.EqualTo(2));
                Assert.That(approval.StateId, Is.EqualTo(2));
            });
        }

        [Test]
        public async Task PromoteReqTask_PromotesAllBundledTasksToTheSameState()
        {
            WfReqTask firstTask = new()
            {
                Id = 7,
                TicketId = 10,
                StateId = 0,
                TaskType = WfTaskType.access.ToString()
            };
            firstTask.SetAddInfo(AdditionalInfoKeys.FlowBundleId, "bundle-7-8");
            WfReqTask secondTask = new()
            {
                Id = 8,
                TicketId = 10,
                StateId = 0,
                TaskType = WfTaskType.access.ToString()
            };
            secondTask.SetAddInfo(AdditionalInfoKeys.FlowBundleId, "bundle-7-8");
            WfHandler handler = new()
            {
                ActReqTask = firstTask,
                ActTicket = new WfTicket { Id = 10, Tasks = [firstTask, secondTask] },
                MasterStateMatrix = new StateMatrix { MinTicketCompleted = 99, LowestEndState = 10 },
                ActStateMatrix = new StateMatrix { LowestStartedState = 2, LowestEndState = 10 }
            };
            handler.userConfig.ReqConsiderBundling = true;
            SetMatrix(handler, WfTaskType.access.ToString(), handler.ActStateMatrix);

            await handler.PromoteReqTask(new WfStatefulObject { StateId = 2 });

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActReqTask.StateId, Is.EqualTo(2));
                Assert.That(handler.ActTicket.Tasks.Select(task => task.StateId), Is.EqualTo(kPromotedTaskStates));
                Assert.That(handler.ActTicket.Tasks.All(task => task.CurrentHandler == handler.userConfig.User), Is.True);
            });
        }

        [Test]
        public async Task PromoteReqTask_DoesNotPromoteBundledTaskInDifferentStateRow()
        {
            WfReqTask selectedTask = new()
            {
                Id = 7,
                TicketId = 10,
                StateId = 0,
                TaskType = WfTaskType.access.ToString()
            };
            selectedTask.SetAddInfo(AdditionalInfoKeys.FlowBundleId, "bundle-7-8");
            WfReqTask differentStateTask = new()
            {
                Id = 8,
                TicketId = 10,
                StateId = 3,
                TaskType = WfTaskType.access.ToString()
            };
            differentStateTask.SetAddInfo(AdditionalInfoKeys.FlowBundleId, "bundle-7-8");
            WfHandler handler = new()
            {
                ActReqTask = selectedTask,
                ActTicket = new WfTicket { Id = 10, Tasks = [selectedTask, differentStateTask] },
                MasterStateMatrix = new StateMatrix { MinTicketCompleted = 99, LowestEndState = 10 },
                ActStateMatrix = new StateMatrix { LowestStartedState = 2, LowestEndState = 10 }
            };
            handler.userConfig.ReqConsiderBundling = true;
            SetMatrix(handler, WfTaskType.access.ToString(), handler.ActStateMatrix);

            await handler.PromoteReqTask(new WfStatefulObject { StateId = 2 });

            Assert.Multiple(() =>
            {
                Assert.That(selectedTask.StateId, Is.EqualTo(2));
                Assert.That(differentStateTask.StateId, Is.EqualTo(3));
            });
        }

        [Test]
        public async Task PromoteReqTask_PromotesBundledTaskInLowerStateRow()
        {
            WfReqTask selectedTask = new()
            {
                Id = 7,
                TicketId = 10,
                StateId = 0,
                TaskType = WfTaskType.access.ToString()
            };
            selectedTask.SetAddInfo(AdditionalInfoKeys.FlowBundleId, "bundle-7-8");
            WfReqTask laggingTask = new()
            {
                Id = 8,
                TicketId = 10,
                StateId = 1,
                TaskType = WfTaskType.access.ToString()
            };
            laggingTask.SetAddInfo(AdditionalInfoKeys.FlowBundleId, "bundle-7-8");
            WfHandler handler = new()
            {
                ActReqTask = selectedTask,
                ActTicket = new WfTicket { Id = 10, Tasks = [selectedTask, laggingTask] },
                MasterStateMatrix = new StateMatrix { MinTicketCompleted = 99, LowestEndState = 10 },
                ActStateMatrix = new StateMatrix { LowestStartedState = 2, LowestEndState = 10 }
            };
            handler.userConfig.ReqConsiderBundling = true;
            SetMatrix(handler, WfTaskType.access.ToString(), handler.ActStateMatrix);

            await handler.PromoteReqTask(new WfStatefulObject { StateId = 2 });

            Assert.That(handler.ActTicket.Tasks.Select(task => task.StateId), Is.EqualTo(kPromotedTaskStates));
        }

        [Test]
        public async Task PromoteReqTask_WithStartedHandlerDisabled_DoesNotSetStartOrHandler()
        {
            WfHandler handler = new();
            handler.MasterStateMatrix = new StateMatrix
            {
                LowestInputState = 0,
                LowestStartedState = 2,
                LowestEndState = 5,
                PhaseActive = new() { { WorkflowPhases.planning, false } }
            };
            handler.ActStateMatrix = new StateMatrix
            {
                LowestInputState = 0,
                LowestStartedState = 2,
                LowestEndState = 5
            };
            handler.ActReqTask = new WfReqTask { Id = 7, TicketId = 10, StateId = 0 };
            handler.ActTicket = new WfTicket { Id = 10, Tasks = { handler.ActReqTask } };
            handler.DisplayPromoteReqTaskMode = true;

            await handler.PromoteReqTask(new WfStatefulObject { StateId = 2 }, setStartedHandler: false);

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActReqTask.StateId, Is.EqualTo(2));
                Assert.That(handler.ActReqTask.Start, Is.Null);
                Assert.That(handler.ActReqTask.CurrentHandler, Is.Null);
                Assert.That(handler.DisplayPromoteReqTaskMode, Is.False);
            });
        }

        [Test]
        public async Task PromoteImplTask_SetsStopAndUpdatesReqAndTicket()
        {
            WfHandler handler = new() { Phase = WorkflowPhases.implementation };
            handler.MasterStateMatrix = new StateMatrix
            {
                LowestInputState = 0,
                LowestStartedState = 2,
                LowestEndState = 5
            };
            handler.ActStateMatrix = new StateMatrix
            {
                LowestInputState = 0,
                LowestStartedState = 2,
                LowestEndState = 5
            };
            WfImplTask implTask = new() { Id = 3, ReqTaskId = 7, StateId = 0 };
            WfReqTask reqTask = new()
            {
                Id = 7,
                TicketId = 1,
                ImplementationTasks = { implTask }
            };
            handler.ActImplTask = implTask;
            handler.ActReqTask = reqTask;
            handler.ActTicket = new WfTicket { Id = 1, Tasks = { reqTask } };
            handler.DisplayPromoteImplTaskMode = true;

            await handler.PromoteImplTask(new WfStatefulObject { StateId = 5 });

            Assert.That(handler.ActImplTask.StateId, Is.EqualTo(5));
            Assert.That(handler.ActImplTask.Stop, Is.Not.Null);
            Assert.That(handler.ActReqTask.StateId, Is.EqualTo(5));
            Assert.That(handler.ActReqTask.Stop, Is.Not.Null);
            Assert.That(handler.ActTicket.StateId, Is.EqualTo(5));
            Assert.That(handler.DisplayPromoteImplTaskMode, Is.False);
        }

        [Test]
        public async Task PromoteImplTask_PromotesAllBundledRequestTasks()
        {
            WfHandler handler = CreateImplementationHandler(considerBundling: true);
            WfImplTask implTask = new() { Id = 3, ReqTaskId = 7, StateId = 2 };
            WfReqTask firstReqTask = CreateBundledReqTask(7, implTask);
            WfReqTask secondReqTask = CreateBundledReqTask(8);
            firstReqTask.SetAddInfo(AdditionalInfoKeys.FlowBundleId, "bundle-7-8");
            secondReqTask.SetAddInfo(AdditionalInfoKeys.FlowBundleId, "bundle-7-8");
            handler.ActImplTask = implTask;
            handler.ActReqTask = firstReqTask;
            handler.ActTicket = new WfTicket { Id = 1, Tasks = { firstReqTask, secondReqTask } };

            await handler.PromoteImplTask(new WfStatefulObject { StateId = 5 });

            Assert.Multiple(() =>
            {
                Assert.That(firstReqTask.StateId, Is.EqualTo(5));
                Assert.That(secondReqTask.StateId, Is.EqualTo(5));
                Assert.That(firstReqTask.Stop, Is.Not.Null);
                Assert.That(secondReqTask.Stop, Is.EqualTo(firstReqTask.Stop));
                Assert.That(handler.ActTicket.StateId, Is.EqualTo(5));
            });
        }

        [Test]
        public async Task PromoteImplTask_UpdatesLaggingBundledTaskInDifferentStateRow()
        {
            WfHandler handler = CreateImplementationHandler(considerBundling: true);
            WfImplTask implTask = new() { Id = 3, ReqTaskId = 7, StateId = 2 };
            WfReqTask selectedReqTask = CreateBundledReqTask(7, implTask);
            WfReqTask differentStateReqTask = CreateBundledReqTask(8);
            differentStateReqTask.StateId = 3;
            selectedReqTask.SetAddInfo(AdditionalInfoKeys.FlowBundleId, "bundle-7-8");
            differentStateReqTask.SetAddInfo(AdditionalInfoKeys.FlowBundleId, "bundle-7-8");
            handler.ActImplTask = implTask;
            handler.ActReqTask = selectedReqTask;
            handler.ActTicket = new WfTicket { Id = 1, Tasks = { selectedReqTask, differentStateReqTask } };

            await handler.PromoteImplTask(new WfStatefulObject { StateId = 5 });

            Assert.Multiple(() =>
            {
                Assert.That(selectedReqTask.StateId, Is.EqualTo(5));
                Assert.That(differentStateReqTask.StateId, Is.EqualTo(5));
                Assert.That(differentStateReqTask.Stop, Is.EqualTo(selectedReqTask.Stop));
            });
        }

        [Test]
        public async Task PromoteImplTask_IgnoresBundleMarkersWhenBundlingDisabled()
        {
            WfHandler handler = CreateImplementationHandler(considerBundling: false);
            WfImplTask implTask = new() { Id = 3, ReqTaskId = 7, StateId = 2 };
            WfReqTask firstReqTask = CreateBundledReqTask(7, implTask);
            WfReqTask secondReqTask = CreateBundledReqTask(8);
            firstReqTask.SetAddInfo(AdditionalInfoKeys.FlowBundleId, "bundle-7-8");
            secondReqTask.SetAddInfo(AdditionalInfoKeys.FlowBundleId, "bundle-7-8");
            handler.ActImplTask = implTask;
            handler.ActReqTask = firstReqTask;
            handler.ActTicket = new WfTicket { Id = 1, Tasks = { firstReqTask, secondReqTask } };

            await handler.PromoteImplTask(new WfStatefulObject { StateId = 5 });

            Assert.Multiple(() =>
            {
                Assert.That(firstReqTask.StateId, Is.EqualTo(5));
                Assert.That(secondReqTask.StateId, Is.EqualTo(0));
                Assert.That(secondReqTask.Stop, Is.Null);
            });
        }

        [Test]
        public async Task StartWorkOnImplTask_PromotesAllBundledRequestTasks()
        {
            const string taskType = "access";
            StateMatrix matrix = new()
            {
                LowestInputState = 0,
                LowestStartedState = 2,
                LowestEndState = 5,
                PhaseActive = new() { { WorkflowPhases.planning, false } }
            };
            matrix.Matrix[0] = [2];
            WfHandler handler = new()
            {
                Phase = WorkflowPhases.implementation,
                userConfig = new SimulatedUserConfig { ReqConsiderBundling = true },
                MasterStateMatrix = new StateMatrix
                {
                    LowestInputState = 0,
                    LowestStartedState = 2,
                    LowestEndState = 5
                }
            };
            SetMatrix(handler, taskType, matrix);
            WfImplTask implTask = new() { Id = 3, TicketId = 1, ReqTaskId = 7, TaskType = taskType, StateId = 0 };
            WfReqTask firstReqTask = CreateBundledReqTask(7, implTask);
            WfReqTask secondReqTask = CreateBundledReqTask(8);
            firstReqTask.TaskType = taskType;
            secondReqTask.TaskType = taskType;
            firstReqTask.SetAddInfo(AdditionalInfoKeys.FlowBundleId, "bundle-7-8");
            secondReqTask.SetAddInfo(AdditionalInfoKeys.FlowBundleId, "bundle-7-8");
            handler.TicketList.Add(new WfTicket { Id = 1, Tasks = { firstReqTask, secondReqTask } });

            await handler.StartWorkOnImplTask(implTask, ObjAction.implement);

            Assert.Multiple(() =>
            {
                Assert.That(firstReqTask.StateId, Is.EqualTo(2));
                Assert.That(secondReqTask.StateId, Is.EqualTo(2));
                Assert.That(handler.ActTicket.StateId, Is.EqualTo(2));
            });
        }

        [Test]
        public async Task StartWorkOnImplTask_InReadOnlyMode_OpensPhaseViewWithoutWriting()
        {
            const string taskType = "access";
            StateMatrix matrix = new()
            {
                LowestInputState = 0,
                LowestStartedState = 2,
                LowestEndState = 5,
                PhaseActive = new() { { WorkflowPhases.planning, false } }
            };
            matrix.Matrix[0] = [2];
            WfHandler handler = new() { Phase = WorkflowPhases.implementation, ReadOnlyMode = true };
            SetMatrix(handler, taskType, matrix);
            WfImplTask implTask = new() { Id = 3, TicketId = 1, ReqTaskId = 7, TaskType = taskType, StateId = 0 };
            WfReqTask reqTask = CreateBundledReqTask(7, implTask);
            reqTask.TaskType = taskType;
            handler.TicketList.Add(new WfTicket { Id = 1, Tasks = { reqTask } });

            await handler.StartWorkOnImplTask(implTask, ObjAction.implement);

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActImplTask.StateId, Is.EqualTo(0));
                Assert.That(handler.ActImplTask.CurrentHandler, Is.Null);
                Assert.That(reqTask.StateId, Is.EqualTo(0));
                Assert.That(handler.ImplementImplTaskMode, Is.True);
            });
        }

        [Test]
        public async Task ContinueImplPhase_InReadOnlyMode_KeepsCurrentHandler()
        {
            const string taskType = "access";
            WfHandler handler = new() { Phase = WorkflowPhases.review, ReadOnlyMode = true };
            SetMatrix(handler, taskType, new StateMatrix { LowestInputState = 0, LowestStartedState = 2, LowestEndState = 5 });
            UiUser previousHandler = new() { Dn = "cn=old", DbId = 9 };
            WfImplTask implTask = new() { Id = 3, TicketId = 1, ReqTaskId = 7, TaskType = taskType, StateId = 2, CurrentHandler = previousHandler };
            handler.TicketList.Add(new WfTicket { Id = 1 });
            handler.SetContinueEnv(ObjAction.review);

            await handler.ContinueImplPhase(implTask);

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActImplTask.CurrentHandler, Is.SameAs(previousHandler));
                Assert.That(handler.ReviewImplTaskMode, Is.True);
            });
        }

        [Test]
        public async Task AutoPromote_TicketScope_UsesProvidedState()
        {
            WfHandler handler = new();
            handler.MasterStateMatrix = new StateMatrix
            {
                MinTicketCompleted = 99,
                LowestEndState = 10,
                PhaseActive = new() { { WorkflowPhases.planning, false } }
            };
            WfTicket ticket = new() { Id = 1, StateId = 0 };
            handler.TicketList.Add(ticket);

            await handler.AutoPromote(ticket, WfObjectScopes.Ticket, 3);

            Assert.That(handler.ActTicket.StateId, Is.EqualTo(3));
            Assert.That(handler.DisplayTicketMode, Is.False);
            Assert.That(handler.EditTicketMode, Is.False);
        }

        [Test]
        public async Task AutoPromote_RequestTaskScope_UsesFirstAllowedStateAsFallback()
        {
            StateMatrix matrix = new()
            {
                LowestInputState = 0,
                LowestStartedState = 2,
                LowestEndState = 5,
                Matrix = new() { [0] = [2] }
            };
            WfReqTask reqTask = new()
            {
                Id = 7,
                TicketId = 1,
                TaskType = WfTaskType.access.ToString(),
                StateId = 0
            };
            WfTicket ticket = new() { Id = 1, Tasks = [reqTask] };
            WfHandler handler = new()
            {
                ActTicket = ticket,
                MasterStateMatrix = matrix,
                ActStateMatrix = matrix
            };
            handler.TicketList.Add(ticket);
            SetMatrix(handler, WfTaskType.access.ToString(), matrix);

            await handler.AutoPromote(reqTask, WfObjectScopes.RequestTask, null);

            Assert.That(handler.ActReqTask.StateId, Is.EqualTo(2));
        }

        [Test]
        public async Task AutoPromote_RequestTaskScope_SkipsFallbackWhenNoTransitionIsAllowed()
        {
            StateMatrix matrix = new()
            {
                LowestInputState = 0,
                LowestStartedState = 2,
                LowestEndState = 5
            };
            WfReqTask reqTask = new()
            {
                Id = 8,
                TicketId = 1,
                TaskType = WfTaskType.access.ToString(),
                StateId = 0
            };
            WfTicket ticket = new() { Id = 1, Tasks = [reqTask] };
            WfHandler handler = new()
            {
                ActTicket = ticket,
                MasterStateMatrix = matrix,
                ActStateMatrix = matrix
            };
            handler.TicketList.Add(ticket);
            SetMatrix(handler, WfTaskType.access.ToString(), matrix);

            await handler.AutoPromote(reqTask, WfObjectScopes.RequestTask, null);

            Assert.That(handler.ActReqTask.StateId, Is.EqualTo(0));
        }

        [Test]
        public async Task AutoPromote_RequestTaskScope_UpdatesStateAndHandler()
        {
            WfHandler handler = new();
            StateMatrix matrix = new()
            {
                LowestInputState = 0,
                LowestStartedState = 2,
                LowestEndState = 5
            };
            SetMatrix(handler, WfTaskType.access.ToString(), matrix);

            WfReqTask reqTask = new()
            {
                Id = 7,
                TicketId = 1,
                TaskType = WfTaskType.access.ToString(),
                StateId = 0,
                CurrentHandler = new FWO.Data.UiUser { DbId = 99 }
            };
            handler.TicketList.Add(new WfTicket { Id = 1, Tasks = { reqTask } });

            await handler.AutoPromote(reqTask, WfObjectScopes.RequestTask, 3);

            Assert.That(handler.ActReqTask.StateId, Is.EqualTo(3));
            Assert.That(handler.ActReqTask.CurrentHandler?.DbId, Is.EqualTo(99));
            Assert.That(handler.ActTicket.Tasks[0].StateId, Is.EqualTo(3));
            Assert.That(handler.ActTicket.StateId, Is.EqualTo(3));
        }

        [Test]
        public async Task AutoPromote_RequestTaskScope_PromotesAllLaggingBundledTasks()
        {
            StateMatrix matrix = new()
            {
                LowestInputState = 0,
                LowestStartedState = 2,
                LowestEndState = 5
            };
            WfReqTask firstTask = new()
            {
                Id = 7,
                TicketId = 1,
                TaskType = WfTaskType.access.ToString(),
                StateId = 0
            };
            WfReqTask secondTask = new()
            {
                Id = 8,
                TicketId = 1,
                TaskType = WfTaskType.access.ToString(),
                StateId = 0
            };
            firstTask.SetAddInfo(AdditionalInfoKeys.FlowBundleId, "bundle-7-8");
            secondTask.SetAddInfo(AdditionalInfoKeys.FlowBundleId, "bundle-7-8");
            WfTicket ticket = new() { Id = 1, Tasks = [firstTask, secondTask] };
            WfHandler handler = new()
            {
                ActTicket = ticket,
                userConfig = new SimulatedUserConfig { ReqConsiderBundling = true },
                MasterStateMatrix = matrix
            };
            handler.TicketList.Add(ticket);
            SetMatrix(handler, WfTaskType.access.ToString(), matrix);

            await handler.AutoPromote(firstTask, WfObjectScopes.RequestTask, 2);

            Assert.That(ticket.Tasks.Select(task => task.StateId), Is.EqualTo(kPromotedTaskStates));
        }

        [Test]
        public async Task AutoPromote_RequestTaskScope_PersistsLaggingBundledTask()
        {
            StateMatrix matrix = new()
            {
                LowestInputState = 0,
                LowestStartedState = 2,
                LowestEndState = 5
            };
            WfReqTask firstTask = new()
            {
                Id = 17,
                TicketId = 11,
                TaskType = WfTaskType.access.ToString(),
                StateId = 0
            };
            WfReqTask secondTask = new()
            {
                Id = 18,
                TicketId = 11,
                TaskType = WfTaskType.access.ToString(),
                StateId = 0
            };
            firstTask.SetAddInfo(AdditionalInfoKeys.FlowBundleId, "bundle-17-18");
            secondTask.SetAddInfo(AdditionalInfoKeys.FlowBundleId, "bundle-17-18");
            WfTicket ticket = new() { Id = 11, Tasks = [firstTask, secondTask] };
            MonitoringStateChangeApiConn apiConnection = new();
            WfHandler handler = new()
            {
                ActTicket = ticket,
                userConfig = new SimulatedUserConfig { ReqConsiderBundling = true },
                MasterStateMatrix = matrix
            };
            handler.TicketList.Add(ticket);
            SetMatrix(handler, WfTaskType.access.ToString(), matrix);
            SetDbAccess(handler, apiConnection);

            await handler.AutoPromote(firstTask, WfObjectScopes.RequestTask, 2);

            Assert.Multiple(() =>
            {
                Assert.That(ticket.Tasks.Select(task => task.StateId), Is.EqualTo(kPromotedTaskStates));
                Assert.That(apiConnection.UpdateReqTaskStateCallCount, Is.EqualTo(2));
            });
        }

        [TestCase(PromotionMode.Ticket, true, false)]
        [TestCase(PromotionMode.Task, false, true)]
        [TestCase(PromotionMode.Both, true, true)]
        [TestCase(PromotionMode.ActionButtonsOnly, false, false)]
        public void PromotionMode_ControlsAvailablePromotionScopes(PromotionMode mode, bool ticketVisible, bool taskVisible)
        {
            WfHandler handler = new()
            {
                Phase = WorkflowPhases.planning,
                MasterStateMatrix = new StateMatrix { PromotionMode = mode }
            };

            Assert.Multiple(() =>
            {
                Assert.That(handler.CanPromoteTicketInCurrentPhase(), Is.EqualTo(ticketVisible));
                Assert.That(handler.CanPromoteTaskInCurrentPhase(), Is.EqualTo(taskVisible));
            });
        }

        [Test]
        public void RequestPhase_AlwaysUsesTicketPromotion()
        {
            WfHandler handler = new()
            {
                Phase = WorkflowPhases.request,
                MasterStateMatrix = new StateMatrix { PromotionMode = PromotionMode.Task }
            };

            Assert.Multiple(() =>
            {
                Assert.That(handler.CanPromoteTicketInCurrentPhase(), Is.True);
                Assert.That(handler.CanPromoteTaskInCurrentPhase(), Is.False);
            });
        }

        [Test]
        public async Task StartWorkOnReqTask_PromotesAllBundledTasks()
        {
            StateMatrix matrix = new()
            {
                LowestInputState = 0,
                LowestStartedState = 2,
                LowestEndState = 5,
                Matrix = new Dictionary<int, List<int>> { [0] = [2] }
            };
            WfReqTask firstTask = new()
            {
                Id = 7,
                TicketId = 1,
                TaskType = WfTaskType.access.ToString(),
                StateId = 0
            };
            WfReqTask secondTask = new()
            {
                Id = 8,
                TicketId = 1,
                TaskType = WfTaskType.access.ToString(),
                StateId = 0
            };
            firstTask.SetAddInfo(AdditionalInfoKeys.FlowBundleId, "bundle-7-8");
            secondTask.SetAddInfo(AdditionalInfoKeys.FlowBundleId, "bundle-7-8");
            WfTicket ticket = new() { Id = 1, Tasks = [firstTask, secondTask] };
            WfHandler handler = new()
            {
                ActTicket = ticket,
                ActStateMatrix = matrix,
                MasterStateMatrix = matrix,
                Phase = WorkflowPhases.planning,
                userConfig = new SimulatedUserConfig { ReqConsiderBundling = true }
            };
            SetMatrix(handler, WfTaskType.access.ToString(), matrix);
            handler.TicketList.Add(ticket);

            await handler.StartWorkOnReqTask(firstTask, ObjAction.plan);

            Assert.Multiple(() =>
            {
                Assert.That(ticket.Tasks.Select(task => task.StateId), Is.EqualTo(kPromotedTaskStates));
                Assert.That(ticket.Tasks.All(task => task.Start != null), Is.True);
                Assert.That(ticket.Tasks.All(task => task.CurrentHandler == handler.userConfig.User), Is.True);
            });
        }

        [Test]
        public async Task AutoPromote_ImplTaskScope_UpdatesStateAndHandler()
        {
            WfHandler handler = new();
            StateMatrix matrix = new()
            {
                LowestInputState = 0,
                LowestStartedState = 2,
                LowestEndState = 5
            };
            SetMatrix(handler, WfTaskType.access.ToString(), matrix);

            WfImplTask implTask = new()
            {
                Id = 3,
                TicketId = 1,
                ReqTaskId = 7,
                TaskType = WfTaskType.access.ToString(),
                StateId = 0,
                CurrentHandler = new FWO.Data.UiUser { DbId = 42 }
            };
            WfReqTask reqTask = new()
            {
                Id = 7,
                TicketId = 1,
                TaskType = WfTaskType.access.ToString(),
                ImplementationTasks = { implTask }
            };
            handler.TicketList.Add(new WfTicket { Id = 1, Tasks = { reqTask } });

            await handler.AutoPromote(implTask, WfObjectScopes.ImplementationTask, 4);

            Assert.That(handler.ActImplTask.StateId, Is.EqualTo(4));
            Assert.That(handler.ActImplTask.CurrentHandler?.DbId, Is.EqualTo(42));
            Assert.That(handler.ActReqTask.ImplementationTasks[0].StateId, Is.EqualTo(4));
        }

        private const int kApprovalPendingState = 60;
        private const int kApprovedState = 99;
        private const int kImplementedState = 249;
        private const int kRejectedState = 610;

        /// <summary>
        /// Implementation phase matrix shaped like the default configuration: its end state and the rejection state
        /// only have transitions to themselves.
        /// </summary>
        private static StateMatrix CreateImplementationPhaseMatrix()
        {
            return new()
            {
                Matrix = new()
                {
                    [kApprovedState] = [210],
                    [210] = [210, kImplementedState, kRejectedState],
                    [kImplementedState] = [kImplementedState],
                    [kRejectedState] = [kRejectedState]
                },
                LowestInputState = kApprovedState,
                LowestStartedState = 210,
                LowestEndState = kImplementedState,
                ApprovalLowestEndState = kApprovedState,
                ApprovalEndStates = [kApprovedState, kRejectedState],
                PhaseActive = new() { { WorkflowPhases.approval, true } }
            };
        }

        private static WfHandler CreateImplementationPhaseHandler(WfTicket ticket)
        {
            WfHandler handler = new()
            {
                Phase = WorkflowPhases.implementation,
                userConfig = new SimulatedUserConfig(),
                MasterStateMatrix = new StateMatrix
                {
                    LowestInputState = 0,
                    LowestStartedState = 49,
                    LowestEndState = kImplementedState,
                    MinTicketCompleted = kImplementedState
                }
            };
            SetMatrix(handler, WfTaskType.access.ToString(), CreateImplementationPhaseMatrix());
            handler.TicketList.Add(ticket);
            return handler;
        }

        [TestCase(kImplementedState, kApprovedState)]
        [TestCase(kRejectedState, kRejectedState)]
        public async Task AutoPromote_ImplTaskScope_CascadesToReqTaskApprovalAndTicket(int targetState, int expectedApprovalState)
        {
            WfImplTask implTask = new() { Id = 3, TicketId = 1, ReqTaskId = 7, TaskType = WfTaskType.access.ToString(), StateId = 49 };
            WfApproval approval = new() { Id = 12, TaskId = 7, StateId = kApprovalPendingState };
            WfReqTask reqTask = new()
            {
                Id = 7,
                TicketId = 1,
                TaskType = WfTaskType.access.ToString(),
                StateId = 49,
                Approvals = { approval },
                ImplementationTasks = { implTask }
            };
            WfTicket ticket = new() { Id = 1, StateId = 49, Tasks = { reqTask } };
            WfHandler handler = CreateImplementationPhaseHandler(ticket);

            bool promoted = await handler.AutoPromote(implTask, WfObjectScopes.ImplementationTask, targetState);

            Assert.Multiple(() =>
            {
                Assert.That(promoted, Is.True);
                Assert.That(handler.ActImplTask.StateId, Is.EqualTo(targetState));
                Assert.That(handler.ActReqTask.StateId, Is.EqualTo(targetState));
                Assert.That(handler.ActTicket.StateId, Is.EqualTo(targetState));
                Assert.That(approval.StateId, Is.EqualTo(expectedApprovalState));
                Assert.That(approval.ApprovalDate, Is.Not.Null);
            });
        }

        [Test]
        public async Task AutoPromote_ImplTaskScope_CascadesToBundledReqTasks()
        {
            WfImplTask implTask = new() { Id = 3, TicketId = 1, ReqTaskId = 7, TaskType = WfTaskType.access.ToString(), StateId = 210 };
            WfReqTask reqTask = new() { Id = 7, TicketId = 1, TaskType = WfTaskType.access.ToString(), StateId = 210, ImplementationTasks = { implTask } };
            WfReqTask bundledTask = new() { Id = 8, TicketId = 1, TaskType = WfTaskType.access.ToString(), StateId = 210 };
            reqTask.SetAddInfo(AdditionalInfoKeys.FlowBundleId, "bundle-7-8");
            bundledTask.SetAddInfo(AdditionalInfoKeys.FlowBundleId, "bundle-7-8");
            WfTicket ticket = new() { Id = 1, StateId = 210, Tasks = { reqTask, bundledTask } };
            WfHandler handler = CreateImplementationPhaseHandler(ticket);
            handler.userConfig = new SimulatedUserConfig { ReqConsiderBundling = true };

            await handler.AutoPromote(implTask, WfObjectScopes.ImplementationTask, kImplementedState);

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActTicket.Tasks.Select(task => task.StateId), Is.All.EqualTo(kImplementedState));
                Assert.That(handler.ActTicket.StateId, Is.EqualTo(kImplementedState));
            });
        }

        [Test]
        public async Task AutoPromote_ImplTaskScope_WithUnresolvedReqTask_OnlyUpdatesImplTask()
        {
            WfImplTask implTask = new() { Id = 3, TicketId = 1, ReqTaskId = 99, TaskType = WfTaskType.access.ToString(), StateId = 210 };
            WfReqTask otherReqTask = new() { Id = 7, TicketId = 1, TaskType = WfTaskType.access.ToString(), StateId = 210 };
            WfTicket ticket = new() { Id = 1, StateId = 210, Tasks = { otherReqTask } };
            WfHandler handler = CreateImplementationPhaseHandler(ticket);

            await handler.AutoPromote(implTask, WfObjectScopes.ImplementationTask, kImplementedState);

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActImplTask.StateId, Is.EqualTo(kImplementedState));
                Assert.That(otherReqTask.StateId, Is.EqualTo(210));
                Assert.That(ticket.StateId, Is.EqualTo(210));
            });
        }

        private const int kRequestedState = 49;

        /// <summary>
        /// Request phase matrix shaped like the default configuration, with an active approval phase.
        /// </summary>
        private static StateMatrix CreateRequestPhaseMatrix()
        {
            return new()
            {
                Matrix = new() { [0] = [0, kRequestedState, 620], [kRequestedState] = [kRequestedState, 620] },
                LowestInputState = 0,
                LowestStartedState = kRequestedState,
                LowestEndState = kRequestedState,
                ApprovalLowestEndState = kApprovedState,
                ApprovalEndStates = [kApprovedState, kRejectedState],
                PhaseActive = new() { { WorkflowPhases.approval, true } }
            };
        }

        private static (WfTicket Ticket, WfReqTask ReqTask, WfApproval Approval) CreateRequestedTicket()
        {
            WfApproval approval = new() { Id = 12, TaskId = 7, StateId = kRequestedState };
            WfReqTask reqTask = new()
            {
                Id = 7,
                TicketId = 1,
                TaskType = WfTaskType.access.ToString(),
                StateId = kRequestedState,
                Approvals = { approval }
            };
            WfTicket ticket = new() { Id = 1, StateId = kRequestedState, Tasks = { reqTask } };
            return (ticket, reqTask, approval);
        }

        private static WfHandler CreateRequestPhaseHandler(WfTicket ticket)
        {
            StateMatrix matrix = CreateRequestPhaseMatrix();
            WfHandler handler = new()
            {
                Phase = WorkflowPhases.request,
                userConfig = new SimulatedUserConfig(),
                MasterStateMatrix = matrix,
                ActStateMatrix = matrix,
                ActTicket = ticket
            };
            SetMatrix(handler, WfTaskType.access.ToString(), matrix);
            handler.TicketList.Add(ticket);
            return handler;
        }

        [Test]
        public async Task AutoPromote_TicketScopeInRequestPhase_RequestTasksAndApprovalsFollow()
        {
            (WfTicket ticket, WfReqTask reqTask, WfApproval approval) = CreateRequestedTicket();
            ticket.ResetStateChanged();
            WfHandler handler = CreateRequestPhaseHandler(ticket);

            bool promoted = await handler.AutoPromote(ticket, WfObjectScopes.Ticket, kApprovedState);

            Assert.Multiple(() =>
            {
                Assert.That(promoted, Is.True);
                Assert.That(handler.ActTicket.StateId, Is.EqualTo(kApprovedState));
                Assert.That(reqTask.StateId, Is.EqualTo(kApprovedState));
                Assert.That(approval.StateId, Is.EqualTo(kApprovedState));
                Assert.That(approval.ApprovalDate, Is.Not.Null);
            });
        }

        [Test]
        public async Task AutoPromote_TicketScopeInRequestPhase_DuringTicketCreation_OnlyPromotesTicket()
        {
            (WfTicket ticket, WfReqTask reqTask, WfApproval approval) = CreateRequestedTicket();
            ticket.MarkCreatedStateChanged(kRequestedState);
            WfHandler handler = CreateRequestPhaseHandler(ticket);

            bool promoted = await handler.AutoPromote(ticket, WfObjectScopes.Ticket, kApprovedState);

            Assert.Multiple(() =>
            {
                Assert.That(promoted, Is.True);
                Assert.That(handler.ActTicket.StateId, Is.EqualTo(kApprovedState));
                Assert.That(reqTask.StateId, Is.EqualTo(kRequestedState));
                Assert.That(approval.StateId, Is.EqualTo(kRequestedState));
            });
        }

        [Test]
        public async Task PromoteTicketAndTasks_TakesOverStatesAndApprovalsChangedByStateActions()
        {
            // in memory: ticket and request task before the promotion, without the approval added by a state action
            WfReqTask reqTask = new() { Id = 7, TicketId = 1, TaskType = WfTaskType.access.ToString(), StateId = 0 };
            WfTicket ticket = new() { Id = 1, StateId = 0, Tasks = { reqTask } };
            StoredTicketApiConn apiConnection = new(CreateTicketMovedByStateActions);
            WfHandler handler = CreateRequestPhaseHandler(ticket);
            SetDbAccess(handler, apiConnection);

            bool promoted = await handler.PromoteTicketAndTasks(new WfStatefulObject { StateId = kRequestedState });

            Assert.That(promoted, Is.True);
            AssertStoredStatesTakenOver(handler, apiConnection);
        }

        [Test]
        public async Task SaveTicket_InRequestPhase_TakesOverStatesAndApprovalsChangedByStateActions()
        {
            WfReqTask reqTask = new() { Id = 7, TicketId = 1, TaskType = WfTaskType.access.ToString(), StateId = 0 };
            WfTicket ticket = new() { Id = 1, StateId = 0, Tasks = { reqTask } };
            StoredTicketApiConn apiConnection = new(CreateTicketMovedByStateActions);
            WfHandler handler = CreateRequestPhaseHandler(ticket);
            SetDbAccess(handler, apiConnection);

            long savedTicketId = await handler.SaveTicket(new WfStatefulObject { StateId = kRequestedState });

            Assert.That(savedTicketId, Is.EqualTo(1));
            AssertStoredStatesTakenOver(handler, apiConnection);
        }

        /// <summary>
        /// Stored ticket after state actions have moved the ticket and its request task on and added a pending approval.
        /// </summary>
        private static WfTicket CreateTicketMovedByStateActions()
        {
            return new WfTicket
            {
                Id = 1,
                StateId = kApprovedState,
                Tasks =
                {
                    new WfReqTask
                    {
                        Id = 7,
                        TicketId = 1,
                        TaskType = WfTaskType.access.ToString(),
                        StateId = kApprovedState,
                        Approvals = { new WfApproval { Id = 12, TaskId = 7, StateId = kRequestedState } }
                    }
                }
            };
        }

        private static void AssertStoredStatesTakenOver(WfHandler handler, StoredTicketApiConn apiConnection)
        {
            WfReqTask actReqTask = handler.ActTicket.Tasks.Single();
            Assert.Multiple(() =>
            {
                Assert.That(handler.ActTicket.StateId, Is.EqualTo(kApprovedState));
                Assert.That(actReqTask.StateId, Is.EqualTo(kApprovedState));
                Assert.That(apiConnection.WrittenReqTaskStates, Is.Empty, "the request task must not be moved back");
                Assert.That(actReqTask.Approvals.Single().StateId, Is.EqualTo(kApprovedState));
                Assert.That(apiConnection.WrittenApprovalStates, Is.EqualTo(new List<int> { kApprovedState }));
            });
        }

        [Test]
        public async Task AutoPromote_ReqTaskScope_ToEndStateOfCurrentPhase_ApprovesPendingApproval()
        {
            WfApproval approval = new() { Id = 12, TaskId = 7, StateId = kApprovalPendingState };
            WfReqTask reqTask = new()
            {
                Id = 7,
                TicketId = 1,
                TaskType = WfTaskType.access.ToString(),
                StateId = 49,
                Approvals = { approval }
            };
            WfTicket ticket = new() { Id = 1, StateId = 49, Tasks = { reqTask } };
            WfHandler handler = CreateImplementationPhaseHandler(ticket);

            await handler.AutoPromote(reqTask, WfObjectScopes.RequestTask, kImplementedState);

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActReqTask.StateId, Is.EqualTo(kImplementedState));
                Assert.That(handler.ActReqTask.Approvals[0].StateId, Is.EqualTo(kApprovedState));
                Assert.That(handler.ActReqTask.Approvals[0].ApprovalDate, Is.Not.Null);
            });
        }

        [TestCase(WorkflowPhases.planning, 3)]
        [TestCase(WorkflowPhases.implementation, 2)]
        public async Task AutoPromote_TicketScope_UpgradesImplTasksOnlyInPlanning(WorkflowPhases phase, int expectedImplTaskState)
        {
            WfImplTask laggingImplTask = new() { Id = 31, TicketId = 21, ReqTaskId = 27, StateId = 2 };
            WfImplTask advancedImplTask = new() { Id = 32, TicketId = 21, ReqTaskId = 27, StateId = 4 };
            WfReqTask reqTask = CreatePlanningReqTask(27, 21, laggingImplTask, advancedImplTask);
            WfTicket ticket = new() { Id = 21, StateId = 2, Tasks = [reqTask] };
            ImplTaskStateApiConn apiConnection = new();
            WfHandler handler = CreatePlanningHandler(phase, ticket, apiConnection, considerBundling: false);

            await handler.AutoPromote(ticket, WfObjectScopes.Ticket, 3);

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActTicket.StateId, Is.EqualTo(3));
                Assert.That(reqTask.StateId, Is.EqualTo(3));
                Assert.That(laggingImplTask.StateId, Is.EqualTo(expectedImplTaskState));
                Assert.That(advancedImplTask.StateId, Is.EqualTo(4));
                Assert.That(apiConnection.UpdatedImplTaskIds, Has.Count.EqualTo(expectedImplTaskState == 3 ? 1 : 0));
                Assert.That(apiConnection.UpdatedImplTaskIds, Does.Not.Contain(32L));
            });
        }

        [TestCase(WorkflowPhases.planning, 3)]
        [TestCase(WorkflowPhases.implementation, 2)]
        public async Task PromoteTicketAndTasks_UpgradesImplTasksOnlyInPlanning(WorkflowPhases phase, int expectedImplTaskState)
        {
            WfImplTask laggingImplTask = new() { Id = 51, TicketId = 23, ReqTaskId = 47, StateId = 2 };
            WfImplTask advancedImplTask = new() { Id = 52, TicketId = 23, ReqTaskId = 47, StateId = 4 };
            WfReqTask reqTask = CreatePlanningReqTask(47, 23, laggingImplTask, advancedImplTask);
            WfTicket ticket = new() { Id = 23, StateId = 2, Tasks = [reqTask] };
            ImplTaskStateApiConn apiConnection = new();
            WfHandler handler = CreatePlanningHandler(phase, ticket, apiConnection, considerBundling: false);

            bool promoted = await handler.PromoteTicketAndTasks(new WfStatefulObject { StateId = 3 });

            Assert.Multiple(() =>
            {
                Assert.That(promoted, Is.True);
                Assert.That(reqTask.StateId, Is.EqualTo(3));
                Assert.That(laggingImplTask.StateId, Is.EqualTo(expectedImplTaskState));
                Assert.That(advancedImplTask.StateId, Is.EqualTo(4));
                Assert.That(apiConnection.UpdatedImplTaskIds, Has.Count.EqualTo(expectedImplTaskState == 3 ? 1 : 0));
                Assert.That(apiConnection.UpdatedImplTaskIds, Does.Not.Contain(52L));
            });
        }

        [TestCase(WorkflowPhases.planning, 3)]
        [TestCase(WorkflowPhases.implementation, 2)]
        public async Task AutoPromote_RequestTaskScope_UpgradesImplTasksOfBundleOnlyInPlanning(WorkflowPhases phase, int expectedImplTaskState)
        {
            WfImplTask firstImplTask = new() { Id = 41, TicketId = 22, ReqTaskId = 37, StateId = 2 };
            WfImplTask secondImplTask = new() { Id = 42, TicketId = 22, ReqTaskId = 38, StateId = 2 };
            WfReqTask firstTask = CreatePlanningReqTask(37, 22, firstImplTask);
            WfReqTask secondTask = CreatePlanningReqTask(38, 22, secondImplTask);
            firstTask.SetAddInfo(AdditionalInfoKeys.FlowBundleId, "bundle-37-38");
            secondTask.SetAddInfo(AdditionalInfoKeys.FlowBundleId, "bundle-37-38");
            WfTicket ticket = new() { Id = 22, StateId = 2, Tasks = [firstTask, secondTask] };
            ImplTaskStateApiConn apiConnection = new();
            WfHandler handler = CreatePlanningHandler(phase, ticket, apiConnection, considerBundling: true);

            await handler.AutoPromote(firstTask, WfObjectScopes.RequestTask, 3);

            Assert.Multiple(() =>
            {
                Assert.That(ticket.Tasks.Select(task => task.StateId), Is.All.EqualTo(3));
                Assert.That(firstImplTask.StateId, Is.EqualTo(expectedImplTaskState));
                Assert.That(secondImplTask.StateId, Is.EqualTo(expectedImplTaskState));
                Assert.That(apiConnection.UpdatedImplTaskIds, Has.Count.EqualTo(expectedImplTaskState == 3 ? 2 : 0));
            });
        }

        private static StateMatrix CreatePlanningMatrix()
        {
            return new StateMatrix
            {
                LowestInputState = 0,
                LowestStartedState = 2,
                LowestEndState = 5,
                MinTicketCompleted = 99,
                Matrix = new() { [2] = [3] }
            };
        }

        private static WfReqTask CreatePlanningReqTask(long id, long ticketId, params WfImplTask[] implTasks)
        {
            WfReqTask reqTask = new()
            {
                Id = id,
                TicketId = ticketId,
                TaskType = WfTaskType.access.ToString(),
                StateId = 2
            };
            reqTask.ImplementationTasks.AddRange(implTasks);
            return reqTask;
        }

        private static WfHandler CreatePlanningHandler(WorkflowPhases phase, WfTicket ticket, ApiConnection apiConnection, bool considerBundling)
        {
            WfHandler handler = new()
            {
                Phase = phase,
                ActTicket = ticket,
                userConfig = new SimulatedUserConfig { ReqConsiderBundling = considerBundling },
                MasterStateMatrix = CreatePlanningMatrix(),
                ActStateMatrix = CreatePlanningMatrix()
            };
            handler.TicketList.Add(ticket);
            SetMatrix(handler, WfTaskType.access.ToString(), CreatePlanningMatrix());
            SetDbAccess(handler, apiConnection);
            return handler;
        }

        private static WfHandler CreateImplementationHandler(bool considerBundling)
        {
            return new()
            {
                Phase = WorkflowPhases.implementation,
                userConfig = new SimulatedUserConfig { ReqConsiderBundling = considerBundling },
                MasterStateMatrix = new StateMatrix
                {
                    LowestInputState = 0,
                    LowestStartedState = 2,
                    LowestEndState = 5
                },
                ActStateMatrix = new StateMatrix
                {
                    LowestInputState = 0,
                    LowestStartedState = 2,
                    LowestEndState = 5
                }
            };
        }

        private static WfReqTask CreateBundledReqTask(long id, WfImplTask? implTask = null)
        {
            WfReqTask reqTask = new()
            {
                Id = id,
                TicketId = 1
            };
            if (implTask != null)
            {
                reqTask.ImplementationTasks.Add(implTask);
            }
            return reqTask;
        }

        [Test]
        public async Task AutoPromote_ApprovalScope_UpdatesApprovalAndReqTask()
        {
            WfHandler handler = new();
            StateMatrix matrix = new()
            {
                LowestInputState = 0,
                LowestStartedState = 2,
                LowestEndState = 5,
                ApprovalLowestEndState = 5
            };
            SetMatrix(handler, WfTaskType.access.ToString(), matrix);
            handler.MasterStateMatrix = new StateMatrix
            {
                LowestEndState = 10,
                MinTicketCompleted = 99,
                PhaseActive = new() { { WorkflowPhases.planning, false } }
            };

            WfApproval approval = new() { Id = 1, TaskId = 7, StateId = 1 };
            WfReqTask reqTask = new()
            {
                Id = 7,
                TicketId = 1,
                TaskType = WfTaskType.access.ToString(),
                Approvals = { approval }
            };
            handler.TicketList.Add(new WfTicket { Id = 1, Tasks = { reqTask } });

            await handler.AutoPromote(approval, WfObjectScopes.Approval, 5);

            Assert.That(handler.ActApproval.StateId, Is.EqualTo(5));
            Assert.That(handler.ActApproval.ApprovalDate, Is.Not.Null);
            Assert.That(handler.ActReqTask.StateId, Is.EqualTo(5));
        }

        [Test]
        public async Task AutoPromote_ApprovalScope_DoesNotOverwriteCompletedApproval()
        {
            StateMatrix matrix = new()
            {
                LowestStartedState = 2,
                LowestEndState = 5,
                ApprovalLowestEndState = 5
            };
            WfApproval storedApproval = new() { Id = 1, TaskId = 7, StateId = 5 };
            WfApproval laterApproval = new() { Id = 2, TaskId = 7, StateId = 1 };
            WfReqTask reqTask = new()
            {
                Id = 7,
                TicketId = 1,
                TaskType = WfTaskType.access.ToString(),
                Approvals = { storedApproval, laterApproval }
            };
            WfHandler handler = new()
            {
                ActStateMatrix = matrix,
                ActTicket = new WfTicket { Id = 1, Tasks = { reqTask } }
            };
            SetMatrix(handler, WfTaskType.access.ToString(), matrix);
            handler.TicketList.Add(handler.ActTicket);
            WfApproval lateAutoApproval = new() { Id = 1, TaskId = 7, StateId = 1 };

            await handler.AutoPromote(lateAutoApproval, WfObjectScopes.Approval, 5);

            Assert.Multiple(() =>
            {
                Assert.That(storedApproval.StateId, Is.EqualTo(5));
                Assert.That(laterApproval.StateId, Is.EqualTo(1));
                Assert.That(lateAutoApproval.StateId, Is.EqualTo(1));
            });
        }

        [Test]
        public async Task PromoteTasksAndTicket_AttachesCommentToImplicitApproval()
        {
            WfHandler handler = new();
            StateMatrix matrix = new()
            {
                LowestInputState = 0,
                LowestStartedState = 2,
                LowestEndState = 5,
                ApprovalLowestEndState = 5,
                PhaseActive = new()
                {
                    { WorkflowPhases.approval, true },
                    { WorkflowPhases.planning, false }
                },
                MinImplTasksNeeded = 99
            };
            SetMatrix(handler, WfTaskType.access.ToString(), matrix);
            handler.MasterStateMatrix = new StateMatrix
            {
                LowestEndState = 99,
                MinTicketCompleted = 299
            };
            WfApproval approval = new() { Id = 1, TaskId = 7, StateId = 1 };
            WfReqTask reqTask = new()
            {
                Id = 7,
                TicketId = 1,
                TaskType = WfTaskType.access.ToString(),
                StateId = 1,
                Approvals = { approval }
            };
            WfTicket ticket = new() { Id = 1, StateId = 6, Tasks = { reqTask } };
            ticket.SetOptComment("Approved by security review");
            handler.ActTicket = ticket;

            await handler.PromoteTasksAndTicket(ticket);

            Assert.Multiple(() =>
            {
                Assert.That(approval.StateId, Is.EqualTo(5));
                Assert.That(approval.Comments, Has.Count.EqualTo(1));
                Assert.That(approval.Comments[0].Comment.CommentText, Is.EqualTo("Approved by security review"));
            });
        }

        [Test]
        public async Task AddImplicitApprovalComment_UsesConfiguredText()
        {
            WfHandler handler = new()
            {
                userConfig = new SimulatedUserConfig { ReqImplicitApprovalComment = "Automatically approved" }
            };
            WfApproval approval = new() { Id = 1 };
            MethodInfo? method = typeof(WfHandler).GetMethod("AddImplicitApprovalComment", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.That(method, Is.Not.Null);

            await (Task)(method!.Invoke(handler, [approval]) ?? throw new InvalidOperationException("Method not found."));

            Assert.That(approval.Comments, Has.Count.EqualTo(1));
            Assert.That(approval.Comments[0].Comment.CommentText, Is.EqualTo("Automatically approved"));
            Assert.That(approval.Comments[0].Comment.Creator.Name, Is.EqualTo(FWO.Basics.GlobalConst.kSystemUser));
            Assert.That(approval.Comments[0].Comment.Creator.DbId, Is.EqualTo(0));
        }

        [Test]
        public void CurrentUserDn_UsesSystemForApiActionsWithoutUserIdentity()
        {
            WfHandler handler = new() { userConfig = new SimulatedUserConfig() };
            MethodInfo? method = typeof(WfHandler).GetMethod("CurrentUserDn", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.That(method, Is.Not.Null);

            string actorDn = (string)(method!.Invoke(handler, null) ?? "");

            Assert.That(actorDn, Is.EqualTo(FWO.Basics.GlobalConst.kSystemUser));
        }

        [Test]
        public async Task UpdateRequestTasksFromTicket_UpdatesApprovalStatesFromReqTask()
        {
            WfHandler handler = new();
            StateMatrix matrix = new()
            {
                LowestInputState = 0,
                LowestStartedState = 2,
                LowestEndState = 5,
                ApprovalLowestEndState = 5,
                PhaseActive = new()
                {
                    { WorkflowPhases.approval, true },
                    { WorkflowPhases.planning, false }
                },
                MinImplTasksNeeded = 99
            };
            SetMatrix(handler, WfTaskType.access.ToString(), matrix);
            handler.ActTicket = new WfTicket { Id = 1, StateId = 4 };
            WfReqTask reqTask = new()
            {
                Id = 7,
                TicketId = 1,
                TaskType = WfTaskType.access.ToString(),
                StateId = 1,
                Approvals =
                {
                    new WfApproval { Id = 1, TaskId = 7, StateId = 1 },
                    new WfApproval { Id = 2, TaskId = 7, StateId = 6 }
                }
            };
            handler.ActTicket.Tasks.Add(reqTask);

            MethodInfo? method = typeof(WfHandler).GetMethod("UpdateRequestTasksFromTicket", BindingFlags.NonPublic | BindingFlags.Instance);
            await (Task)(method?.Invoke(handler, kUpdateRequestTasksArguments) ?? throw new InvalidOperationException("Method not found."));

            Assert.That(reqTask.StateId, Is.EqualTo(4));
            Assert.That(reqTask.Approvals[0].StateId, Is.EqualTo(4));
            Assert.That(reqTask.Approvals[1].StateId, Is.EqualTo(6));
        }

        [Test]
        public async Task UpdateRequestTasksFromTicket_UsesTicketStateDirectlyForCompletedApprovalPhase()
        {
            WfHandler handler = new() { Phase = WorkflowPhases.approval };
            StateMatrix matrix = new()
            {
                LowestInputState = 0,
                LowestStartedState = 2,
                LowestEndState = 5,
                ApprovalLowestEndState = 5,
                PhaseActive = new() { { WorkflowPhases.approval, true } },
                MinImplTasksNeeded = 99
            };
            SetMatrix(handler, WfTaskType.access.ToString(), matrix);
            handler.ActTicket = new WfTicket { Id = 1, StateId = 6 };
            WfReqTask reqTask = new()
            {
                Id = 7,
                TicketId = 1,
                TaskType = WfTaskType.access.ToString(),
                StateId = 1,
                Approvals = { new WfApproval { Id = 1, TaskId = 7, StateId = 1 } }
            };
            handler.ActTicket.Tasks.Add(reqTask);

            MethodInfo? method = typeof(WfHandler).GetMethod("UpdateRequestTasksFromTicket", BindingFlags.NonPublic | BindingFlags.Instance);
            object[] arguments = [true, null!, null!, null!];
            await (Task)(method?.Invoke(handler, arguments) ?? throw new InvalidOperationException("Method not found."));

            Assert.That(reqTask.StateId, Is.EqualTo(6));
        }

        [Test]
        public async Task UpdateRequestTasksFromTicket_DoesNotUpdateApprovalsAtLowestEndState()
        {
            WfHandler handler = new();
            StateMatrix matrix = new()
            {
                LowestInputState = 0,
                LowestStartedState = 2,
                LowestEndState = 5,
                ApprovalLowestEndState = 5,
                PhaseActive = new()
                {
                    { WorkflowPhases.approval, true },
                    { WorkflowPhases.planning, false }
                },
                MinImplTasksNeeded = 99
            };
            SetMatrix(handler, WfTaskType.access.ToString(), matrix);
            handler.ActStateMatrix = matrix;
            handler.ActTicket = new WfTicket { Id = 1, StateId = 6 };
            WfReqTask reqTask = new()
            {
                Id = 7,
                TicketId = 1,
                TaskType = WfTaskType.access.ToString(),
                StateId = 1,
                Approvals =
                {
                    new WfApproval { Id = 1, TaskId = 7, StateId = 4 },
                    new WfApproval { Id = 2, TaskId = 7, StateId = 5 }
                }
            };
            handler.ActTicket.Tasks.Add(reqTask);

            MethodInfo? method = typeof(WfHandler).GetMethod("UpdateRequestTasksFromTicket", BindingFlags.NonPublic | BindingFlags.Instance);
            await (Task)(method?.Invoke(handler, kUpdateRequestTasksArguments) ?? throw new InvalidOperationException("Method not found."));

            Assert.That(reqTask.StateId, Is.EqualTo(6));
            Assert.That(reqTask.Approvals[0].StateId, Is.EqualTo(5));
            Assert.That(reqTask.Approvals[1].StateId, Is.EqualTo(5));
        }

        [Test]
        public async Task UpdateRequestTasksFromTicket_DoesNotDowngradeRequestTaskAndReturnsFalse()
        {
            WfHandler handler = new();
            StateMatrix matrix = new()
            {
                LowestInputState = 0,
                LowestStartedState = 2,
                LowestEndState = 5,
                ApprovalLowestEndState = 5,
                PhaseActive = new() { { WorkflowPhases.planning, false } },
                MinImplTasksNeeded = 99
            };
            SetMatrix(handler, WfTaskType.access.ToString(), matrix);
            handler.ActTicket = new WfTicket { Id = 1, StateId = 1 };
            WfReqTask reqTask = new()
            {
                Id = 7,
                TicketId = 1,
                TaskType = WfTaskType.access.ToString(),
                StateId = 4,
                Approvals =
                {
                    new WfApproval { Id = 1, TaskId = 7, StateId = 4 }
                }
            };
            handler.ActTicket.Tasks.Add(reqTask);

            MethodInfo? method = typeof(WfHandler).GetMethod("UpdateRequestTasksFromTicket", BindingFlags.NonPublic | BindingFlags.Instance);
            bool requestTaskActionsChangedState = await (Task<bool>)(method?.Invoke(handler, kUpdateRequestTasksArguments) ?? throw new InvalidOperationException("Method not found."));

            Assert.That(reqTask.StateId, Is.EqualTo(4));
            Assert.That(reqTask.Approvals[0].StateId, Is.EqualTo(4));
            Assert.That(requestTaskActionsChangedState, Is.False);
        }

        [Test]
        public async Task UpdateRequestTasksFromTicket_DoesNotChangeApprovalsWhenApprovalPhaseIsInactive()
        {
            WfHandler handler = new();
            StateMatrix matrix = new()
            {
                LowestInputState = 0,
                LowestStartedState = 2,
                LowestEndState = 5,
                ApprovalLowestEndState = 5,
                PhaseActive = new() { { WorkflowPhases.approval, false } },
                MinImplTasksNeeded = 99
            };
            SetMatrix(handler, WfTaskType.access.ToString(), matrix);
            handler.ActTicket = new WfTicket { Id = 1, StateId = 6 };
            WfReqTask reqTask = new()
            {
                Id = 7,
                TicketId = 1,
                TaskType = WfTaskType.access.ToString(),
                StateId = 1,
                Approvals = { new WfApproval { Id = 1, TaskId = 7, StateId = 1 } }
            };
            handler.ActTicket.Tasks.Add(reqTask);

            MethodInfo? method = typeof(WfHandler).GetMethod("UpdateRequestTasksFromTicket", BindingFlags.NonPublic | BindingFlags.Instance);
            await (Task)(method?.Invoke(handler, kUpdateRequestTasksArguments) ?? throw new InvalidOperationException("Method not found."));

            Assert.Multiple(() =>
            {
                Assert.That(reqTask.StateId, Is.EqualTo(6));
                Assert.That(reqTask.Approvals[0].StateId, Is.EqualTo(1));
            });
        }

        [Test]
        public void GetApprovalStateForRequestTask_PreservesConfiguredRejectionState()
        {
            StateMatrix matrix = new()
            {
                ApprovalLowestEndState = 5,
                ApprovalEndStates = [5, 610],
                // a terminal end state of the current phase is no rejection
                Matrix = new() { [610] = [610], [249] = [249] },
                LowestEndState = 249
            };
            MethodInfo? method = typeof(WfHandler).GetMethod("GetApprovalStateForRequestTask", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.That(method, Is.Not.Null);

            int rejectionState = (int)method!.Invoke(null, [610, matrix])!;
            int laterWorkflowState = (int)method.Invoke(null, [99, matrix])!;
            int phaseEndState = (int)method.Invoke(null, [249, matrix])!;
            int approvalPhaseState = (int)method.Invoke(null, [3, matrix])!;

            Assert.Multiple(() =>
            {
                Assert.That(rejectionState, Is.EqualTo(610));
                Assert.That(laterWorkflowState, Is.EqualTo(5));
                Assert.That(phaseEndState, Is.EqualTo(5));
                Assert.That(approvalPhaseState, Is.EqualTo(3));
            });
        }

        [Test]
        public void GetApprovalEndStates_ReturnsApprovalStatesFromLowestEndState()
        {
            StateMatrix approvalMatrix = new()
            {
                LowestEndState = 99,
                Matrix = new() { [49] = [60], [60] = [60, 99, 610], [99] = [99] }
            };

            HashSet<int> endStates = StateMatrix.GetApprovalEndStates(approvalMatrix);

            Assert.That(endStates, Is.EquivalentTo(kApprovalOutcomeStates));
        }

        [Test]
        public async Task UpdateRequestTasksFromTicket_ApprovesLowerTaskAndSetsApprovalMetadata()
        {
            WfHandler handler = new()
            {
                userConfig = new SimulatedUserConfig()
            };
            handler.userConfig.User.Dn = "uid=approver,dc=example";
            StateMatrix matrix = new()
            {
                LowestInputState = 0,
                LowestStartedState = 2,
                LowestEndState = 5,
                ApprovalLowestEndState = 5,
                PhaseActive = new()
                {
                    { WorkflowPhases.approval, true },
                    { WorkflowPhases.planning, false }
                },
                MinImplTasksNeeded = 99
            };
            SetMatrix(handler, WfTaskType.access.ToString(), matrix);
            handler.ActTicket = new WfTicket { Id = 1, StateId = 6 };
            WfReqTask reqTask = new()
            {
                Id = 7,
                TicketId = 1,
                TaskType = WfTaskType.access.ToString(),
                StateId = 1,
                Approvals =
                {
                    new WfApproval { Id = 1, TaskId = 7, StateId = 1 },
                    new WfApproval { Id = 2, TaskId = 7, StateId = 6 }
                }
            };
            handler.ActTicket.Tasks.Add(reqTask);

            MethodInfo? method = typeof(WfHandler).GetMethod("UpdateRequestTasksFromTicket", BindingFlags.NonPublic | BindingFlags.Instance);
            await (Task)(method?.Invoke(handler, kUpdateRequestTasksArguments) ?? throw new InvalidOperationException("Method not found."));

            Assert.That(reqTask.StateId, Is.EqualTo(6));
            Assert.That(reqTask.Approvals[0].StateId, Is.EqualTo(5));
            Assert.That(reqTask.Approvals[0].ApprovalDate, Is.Not.Null);
            Assert.That(reqTask.Approvals[0].ApproverDn, Is.EqualTo("uid=approver,dc=example"));
            Assert.That(reqTask.Approvals[1].StateId, Is.EqualTo(6));
        }

        [Test]
        public async Task UpdateRequestTasksFromTicket_SynchronizesMultipleTaskApprovalsIndependently()
        {
            WfHandler handler = new()
            {
                userConfig = new SimulatedUserConfig()
            };
            handler.userConfig.User.Dn = "uid=approver,dc=example";
            StateMatrix matrix = new()
            {
                LowestInputState = 0,
                LowestStartedState = 2,
                LowestEndState = 5,
                ApprovalLowestEndState = 5,
                PhaseActive = new()
                {
                    { WorkflowPhases.approval, true },
                    { WorkflowPhases.planning, false }
                },
                MinImplTasksNeeded = 99
            };
            SetMatrix(handler, WfTaskType.access.ToString(), matrix);
            handler.ActTicket = new WfTicket { Id = 1, StateId = 6 };

            WfReqTask firstTask = new()
            {
                Id = 7,
                TicketId = 1,
                TaskType = WfTaskType.access.ToString(),
                StateId = 1,
                Approvals =
                {
                    new WfApproval { Id = 1, TaskId = 7, StateId = 1 },
                    new WfApproval { Id = 2, TaskId = 7, StateId = 6 }
                }
            };
            WfReqTask secondTask = new()
            {
                Id = 8,
                TicketId = 1,
                TaskType = WfTaskType.access.ToString(),
                StateId = 4,
                Approvals =
                {
                    new WfApproval { Id = 3, TaskId = 8, StateId = 4 },
                    new WfApproval { Id = 4, TaskId = 8, StateId = 5 }
                }
            };
            handler.ActTicket.Tasks.Add(firstTask);
            handler.ActTicket.Tasks.Add(secondTask);

            MethodInfo? method = typeof(WfHandler).GetMethod("UpdateRequestTasksFromTicket", BindingFlags.NonPublic | BindingFlags.Instance);
            await (Task)(method?.Invoke(handler, kUpdateRequestTasksArguments) ?? throw new InvalidOperationException("Method not found."));

            Assert.Multiple(() =>
            {
                Assert.That(firstTask.StateId, Is.EqualTo(6));
                Assert.That(firstTask.Approvals[0].StateId, Is.EqualTo(5));
                Assert.That(firstTask.Approvals[0].ApproverDn, Is.EqualTo("uid=approver,dc=example"));
                Assert.That(firstTask.Approvals[1].StateId, Is.EqualTo(6));
                Assert.That(secondTask.StateId, Is.EqualTo(6));
                Assert.That(secondTask.Approvals[0].StateId, Is.EqualTo(5));
                Assert.That(secondTask.Approvals[1].StateId, Is.EqualTo(5));
            });
        }

        [Test]
        public async Task UpdateRequestTasksFromTicket_DoesNotCreateImplTasksForClosedStateAboveImplementationEntry()
        {
            WfHandler handler = new()
            {
                userConfig = new SimulatedUserConfig { ReqDeviceInput = ReqDeviceInputOptions.oneTaskForAllDevices }
            };
            StateMatrix matrix = new()
            {
                LowestInputState = 0,
                LowestStartedState = 1,
                LowestEndState = 49,
                ApprovalLowestEndState = 49,
                PhaseActive = new() { { WorkflowPhases.planning, false } },
                MinImplTasksNeeded = 49,
                MinTicketCompleted = 620
            };
            SetMatrix(handler, WfTaskType.access.ToString(), matrix);
            handler.ActTicket = new WfTicket { Id = 1, StateId = 630 };
            WfReqTask reqTask = new()
            {
                Id = 7,
                TicketId = 1,
                TaskType = WfTaskType.access.ToString(),
                StateId = 1,
                Title = "Access"
            };
            handler.ActTicket.Tasks.Add(reqTask);

            MethodInfo? method = typeof(WfHandler).GetMethod("UpdateRequestTasksFromTicket", BindingFlags.NonPublic | BindingFlags.Instance);
            await (Task)(method?.Invoke(handler, kUpdateRequestTasksArguments) ?? throw new InvalidOperationException("Method not found."));

            Assert.Multiple(() =>
            {
                Assert.That(reqTask.StateId, Is.EqualTo(630));
                Assert.That(reqTask.ImplementationTasks, Is.Empty);
            });
        }

        [Test]
        public async Task UpdateRequestTasksFromTicket_CreatesNoImplTasksWhenReachingImplementationRange()
        {
            WfHandler handler = new()
            {
                userConfig = new SimulatedUserConfig { ReqDeviceInput = ReqDeviceInputOptions.oneTaskForAllDevices }
            };
            StateMatrix matrix = new()
            {
                LowestInputState = 0,
                LowestStartedState = 1,
                LowestEndState = 49,
                ApprovalLowestEndState = 49,
                PhaseActive = new() { { WorkflowPhases.planning, false } },
                MinImplTasksNeeded = 49,
                MinTicketCompleted = 620
            };
            SetMatrix(handler, WfTaskType.access.ToString(), matrix);
            handler.ActTicket = new WfTicket { Id = 1, StateId = 60 };
            WfReqTask reqTask = new()
            {
                Id = 7,
                TicketId = 1,
                TaskType = WfTaskType.access.ToString(),
                StateId = 1,
                Title = "Access"
            };
            handler.ActTicket.Tasks.Add(reqTask);

            MethodInfo? method = typeof(WfHandler).GetMethod("UpdateRequestTasksFromTicket", BindingFlags.NonPublic | BindingFlags.Instance);
            await (Task)(method?.Invoke(handler, kUpdateRequestTasksArguments) ?? throw new InvalidOperationException("Method not found."));

            Assert.Multiple(() =>
            {
                Assert.That(reqTask.StateId, Is.EqualTo(60));
                Assert.That(reqTask.ImplementationTasks, Is.Empty, "only the action creates implementation tasks");
            });
        }

        [Test]
        public async Task UpdateActTicketStateFromReqTasks_CanDowngradeTicketFromRequestTasks()
        {
            WfHandler handler = new();
            handler.MasterStateMatrix = new StateMatrix
            {
                LowestInputState = 0,
                LowestStartedState = 2,
                LowestEndState = 5,
                MinTicketCompleted = 99,
                PhaseActive = new() { { WorkflowPhases.planning, false } }
            };
            handler.ActTicket = new WfTicket
            {
                Id = 1,
                StateId = 4,
                Tasks =
                {
                    new WfReqTask
                    {
                        Id = 7,
                        TaskType = WfTaskType.access.ToString(),
                        StateId = 1
                    }
                }
            };

            MethodInfo? method = typeof(WfHandler).GetMethod("UpdateActTicketStateFromReqTasks", BindingFlags.NonPublic | BindingFlags.Instance);
            await (Task)(method?.Invoke(handler, [true, true, null]) ?? throw new InvalidOperationException("Method not found."));

            Assert.That(handler.ActTicket.StateId, Is.EqualTo(1));
        }

        [Test]
        public async Task UpdateActTicketStateFromReqTasks_DoesNotDowngradeForMixedTaskPhases()
        {
            WfHandler handler = new();
            handler.MasterStateMatrix = new StateMatrix
            {
                LowestInputState = 0,
                LowestStartedState = 1,
                LowestEndState = 100,
                MinTicketCompleted = 299,
                PhaseActive = new() { { WorkflowPhases.planning, false } }
            };
            handler.ActTicket = new WfTicket
            {
                Id = 1,
                StateId = 49,
                Tasks =
                {
                    new WfReqTask { Id = 7, TaskType = WfTaskType.access.ToString(), StateId = 100 },
                    new WfReqTask { Id = 8, TaskType = WfTaskType.access.ToString(), StateId = 0 }
                }
            };

            MethodInfo? method = typeof(WfHandler).GetMethod("UpdateActTicketStateFromReqTasks", BindingFlags.NonPublic | BindingFlags.Instance);
            await (Task)(method?.Invoke(handler, [true, true, null]) ?? throw new InvalidOperationException("Method not found."));

            Assert.That(handler.ActTicket.StateId, Is.EqualTo(49));

            handler.ActTicket.Tasks[1].StateId = 100;
            await (Task)(method?.Invoke(handler, [true, true, null]) ?? throw new InvalidOperationException("Method not found."));

            Assert.That(handler.ActTicket.StateId, Is.EqualTo(100));
        }

        [Test]
        public async Task UpdateActTicketStateFromReqTasks_UsesPersistedTaskStates()
        {
            WfHandler handler = new();
            handler.MasterStateMatrix = new StateMatrix
            {
                LowestInputState = 0,
                LowestStartedState = 1,
                LowestEndState = 100,
                MinTicketCompleted = 299,
                PhaseActive = new() { { WorkflowPhases.planning, false } }
            };
            WfReqTask firstTask = new() { Id = 7, TicketId = 1, TaskType = WfTaskType.access.ToString(), StateId = 100 };
            WfReqTask secondTask = new() { Id = 8, TicketId = 1, TaskType = WfTaskType.access.ToString(), StateId = 0 };
            handler.ActTicket = new WfTicket { Id = 1, StateId = 49, Tasks = { firstTask, secondTask } };
            WfTicket persistedTicket = new()
            {
                Id = 1,
                StateId = 49,
                Tasks =
                {
                    new WfReqTask { Id = 7, TicketId = 1, TaskType = WfTaskType.access.ToString(), StateId = 100 },
                    new WfReqTask { Id = 8, TicketId = 1, TaskType = WfTaskType.access.ToString(), StateId = 100 }
                }
            };
            SetDbAccess(handler, new PersistedTicketStateApiConn(persistedTicket));

            MethodInfo? method = typeof(WfHandler).GetMethod("UpdateActTicketStateFromReqTasks", BindingFlags.NonPublic | BindingFlags.Instance);
            await (Task)(method?.Invoke(handler, [true, false, null]) ?? throw new InvalidOperationException("Method not found."));

            Assert.That(handler.ActTicket.StateId, Is.EqualTo(100));
        }

        [Test]
        public async Task ChangeTicketStateForMonitoring_LocalOnly_DoesNotTriggerActions()
        {
            WfHandler handler = new();
            SetDbAccess(handler, new MonitoringStateChangeApiConn());
            handler.MasterStateMatrix = new StateMatrix
            {
                LowestInputState = 0,
                LowestStartedState = 2,
                LowestEndState = 5,
                MinTicketCompleted = 99,
                PhaseActive = new() { { WorkflowPhases.planning, false } }
            };
            WfTicket ticket = new() { Id = 1, StateId = 1 };
            ticket.ResetStateChanged();

            await handler.ChangeTicketStateForMonitoring(ticket, 2, MonitoringStateChangeMode.LocalOnly);

            Assert.Multiple(() =>
            {
                Assert.That(ticket.StateId, Is.EqualTo(2));
                Assert.That(ticket.StateChanged(), Is.True);
            });
        }

        [Test]
        public async Task ChangeReqTaskStateForMonitoring_CascadeParents_DoesNotCreateImplTasks()
        {
            WfHandler handler = new()
            {
                MasterStateMatrix = new StateMatrix
                {
                    LowestEndState = 2,
                    MinTicketCompleted = 99,
                    PhaseActive = new() { { WorkflowPhases.planning, false } }
                }
            };
            SetMatrix(handler, WfTaskType.group_create.ToString(), new StateMatrix
            {
                MinImplTasksNeeded = 2,
                MinTicketCompleted = 99,
                PhaseActive = new() { { WorkflowPhases.planning, false } }
            });
            WfReqTask reqTask = new()
            {
                Id = 7,
                TicketId = 1,
                TaskType = WfTaskType.group_create.ToString(),
                StateId = 1
            };
            WfTicket ticket = new()
            {
                Id = 1,
                StateId = 1,
                Tasks = { reqTask }
            };

            await handler.ChangeReqTaskStateForMonitoring(ticket, reqTask, 2, MonitoringStateChangeMode.CascadeParents);

            WfReqTask syncedReqTask = handler.ActTicket.Tasks.Single(task => task.Id == reqTask.Id);
            Assert.Multiple(() =>
            {
                Assert.That(ticket.StateId, Is.EqualTo(2));
                Assert.That(handler.ActReqTask.StateId, Is.EqualTo(2));
                Assert.That(syncedReqTask.StateId, Is.EqualTo(2));
                Assert.That(handler.ActReqTask.ImplementationTasks, Is.Empty);
                Assert.That(syncedReqTask.ImplementationTasks, Is.Empty);
            });
        }

        [Test]
        public async Task ChangeImplTaskStateForMonitoring_LocalOnly_UpdatesImplementationTaskOnly()
        {
            WfHandler handler = new()
            {
                MasterStateMatrix = new StateMatrix
                {
                    LowestEndState = 10,
                    MinTicketCompleted = 99,
                    PhaseActive = new() { { WorkflowPhases.planning, false } }
                }
            };
            SetMatrix(handler, WfTaskType.access.ToString(), new StateMatrix
            {
                LowestEndState = 10,
                MinTicketCompleted = 99,
                PhaseActive = new() { { WorkflowPhases.planning, false } }
            });
            WfImplTask implTask = new() { Id = 9, ReqTaskId = 7, TicketId = 1, StateId = 1 };
            WfReqTask reqTask = new()
            {
                Id = 7,
                TicketId = 1,
                TaskType = WfTaskType.access.ToString(),
                StateId = 1,
                ImplementationTasks = [implTask]
            };
            WfTicket ticket = new() { Id = 1, StateId = 1, Tasks = [reqTask] };

            await handler.ChangeImplTaskStateForMonitoring(ticket, reqTask, implTask, 2, MonitoringStateChangeMode.LocalOnly);

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActImplTask.StateId, Is.EqualTo(2));
                Assert.That(handler.ActReqTask.StateId, Is.EqualTo(1));
                Assert.That(handler.ActTicket.StateId, Is.EqualTo(1));
            });
        }

        [Test]
        public async Task ChangeApprovalStateForMonitoring_LocalOnly_UpdatesApprovalOnly()
        {
            WfHandler handler = new()
            {
                MasterStateMatrix = new StateMatrix
                {
                    LowestEndState = 10,
                    MinTicketCompleted = 99,
                    PhaseActive = new() { { WorkflowPhases.approval, false } }
                }
            };
            SetMatrix(handler, WfTaskType.access.ToString(), new StateMatrix
            {
                LowestEndState = 10,
                MinTicketCompleted = 99,
                PhaseActive = new() { { WorkflowPhases.approval, false } }
            });
            WfApproval approval = new() { Id = 12, StateId = 1 };
            WfReqTask reqTask = new()
            {
                Id = 7,
                TicketId = 1,
                TaskType = WfTaskType.access.ToString(),
                StateId = 1,
                Approvals = [approval]
            };
            WfTicket ticket = new() { Id = 1, StateId = 1, Tasks = [reqTask] };

            await handler.ChangeApprovalStateForMonitoring(ticket, reqTask, approval, 2, MonitoringStateChangeMode.LocalOnly);

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActApproval.StateId, Is.EqualTo(2));
                Assert.That(handler.ActReqTask.StateId, Is.EqualTo(1));
                Assert.That(handler.ActTicket.StateId, Is.EqualTo(1));
            });
        }

        [Test]
        public async Task ChangeApprovalStateForMonitoring_NormalizesLaterStateAndSetsApprover()
        {
            WfHandler handler = new()
            {
                userConfig = new SimulatedUserConfig(),
                MasterStateMatrix = new StateMatrix
                {
                    LowestEndState = 10,
                    MinTicketCompleted = 99
                }
            };
            handler.userConfig.User.Dn = "uid=monitor,dc=example";
            SetMatrix(handler, WfTaskType.access.ToString(), new StateMatrix
            {
                ApprovalLowestEndState = 10,
                LowestEndState = 99,
                Matrix = new() { [10] = [10] },
                PhaseActive = new() { { WorkflowPhases.approval, true } }
            });
            WfApproval approval = new() { Id = 12, TaskId = 7, StateId = 1 };
            WfReqTask reqTask = new()
            {
                Id = 7,
                TicketId = 1,
                TaskType = WfTaskType.access.ToString(),
                StateId = 1,
                Approvals = [approval]
            };
            WfTicket ticket = new() { Id = 1, StateId = 1, Tasks = [reqTask] };

            await handler.ChangeApprovalStateForMonitoring(ticket, reqTask, approval, 99, MonitoringStateChangeMode.LocalOnly);

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActApproval.StateId, Is.EqualTo(10));
                Assert.That(handler.ActApproval.ApprovalDate, Is.Not.Null);
                Assert.That(handler.ActApproval.ApproverDn, Is.EqualTo("uid=monitor,dc=example"));
            });
        }

        [Test]
        [NonParallelizable]
        public async Task ChangeTicketStateForMonitoring_WritesWarningAuditLog()
        {
            WfHandler handler = new()
            {
                userConfig = new SimulatedUserConfig(),
                AuthUser = new ClaimsPrincipal(new ClaimsIdentity([new Claim("x-hasura-uuid", "admin-user")], "test")),
                MasterStateMatrix = new StateMatrix
                {
                    Matrix = new() { [1] = [2] },
                    MinTicketCompleted = 99,
                    PhaseActive = new() { { WorkflowPhases.planning, false } }
                }
            };
            WfTicket ticket = new() { Id = 42, StateId = 1 };
            ticket.ResetStateChanged();

            string logOutput = await ConsoleOutput.CaptureAsync(async () =>
                await handler.ChangeTicketStateForMonitoring(ticket, 2, MonitoringStateChangeMode.LocalOnly));

            Assert.Multiple(() =>
            {
                Assert.That(logOutput, Does.Contain("Warning - Workflow Monitoring"));
                Assert.That(logOutput, Does.Contain("admin-user"));
                Assert.That(logOutput, Does.Contain("Ticket 42"));
                Assert.That(logOutput, Does.Contain("from state 1 to 2"));
                Assert.That(logOutput, Does.Contain("LocalOnly"));
            });
        }

        [Test]
        [NonParallelizable]
        public async Task AutoCreateInitialImplTasksForMonitoring_WritesWarningAuditLogWhenTaskCreated()
        {
            WfHandler handler = new()
            {
                AuthUser = new ClaimsPrincipal(new ClaimsIdentity([new Claim("x-hasura-uuid", "admin-user")], "test")),
                userConfig = new SimulatedUserConfig
                {
                    ReqDeviceInput = ReqDeviceInputOptions.oneTaskForAllDevices,
                    ReqConsiderBundling = false
                }
            };
            SetMatrix(handler, WfTaskType.group_create.ToString(), new StateMatrix
            {
                MinImplTasksNeeded = 3,
                MinTicketCompleted = 99,
                PhaseActive = new() { { WorkflowPhases.planning, false } }
            });
            WfReqTask reqTask = new()
            {
                Id = 7,
                TicketId = 42,
                StateId = 4,
                TaskType = WfTaskType.group_create.ToString()
            };
            WfTicket ticket = new() { Id = 42, Tasks = [reqTask] };

            string logOutput = await ConsoleOutput.CaptureAsync(async () =>
                await handler.AutoCreateInitialImplTasksForMonitoring(ticket, reqTask));

            Assert.Multiple(() =>
            {
                Assert.That(logOutput, Does.Contain("Warning - Workflow Monitoring"));
                Assert.That(logOutput, Does.Contain("admin-user"));
                Assert.That(logOutput, Does.Contain("implementation task creation"));
                Assert.That(logOutput, Does.Contain("created 1 implementation task"));
                Assert.That(logOutput, Does.Contain("request task 7"));
                Assert.That(logOutput, Does.Contain("ticket 42"));
            });
        }

        private sealed class MonitoringStateChangeApiConn : SimulatedApiConnection
        {
            public int UpdateReqTaskStateCallCount { get; private set; }
            public List<object?> TicketStateWriteVariables { get; } = [];

            public override Task<T> SendQueryAsync<T>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                if (query == RequestQueries.updateTicketStateIfUnchanged)
                {
                    TicketStateWriteVariables.Add(variables);
                    return Task.FromResult((T)(object)new ReturnId { AffectedRows = 1 });
                }
                if (query == RequestQueries.updateRequestTaskState)
                {
                    UpdateReqTaskStateCallCount++;
                    long id = Convert.ToInt64(variables?.GetType().GetProperty("id")?.GetValue(variables));
                    return Task.FromResult((T)(object)new ReturnId { UpdatedIdLong = id });
                }

                throw new AssertionException($"Unexpected query: {query}");
            }
        }

        private sealed class ImplTaskStateApiConn : SimulatedApiConnection
        {
            public List<long> UpdatedImplTaskIds { get; } = [];

            public override Task<T> SendQueryAsync<T>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                if (query == RequestQueries.getTicketById && typeof(T) == typeof(WfTicket))
                {
                    // no stored snapshot: the change history is skipped, the state writes still happen
                    return Task.FromResult((T)(object)new WfTicket());
                }
                if (query == RequestQueries.updateTicketStateIfUnchanged)
                {
                    // the ticket is still in the state the handler read, so the guarded write succeeds
                    return Task.FromResult((T)(object)new ReturnId { AffectedRows = 1 });
                }
                if (query == RequestQueries.updateTicketState || query == RequestQueries.updateRequestTaskState
                    || query == RequestQueries.updateImplementationTaskState)
                {
                    long id = Convert.ToInt64(variables?.GetType().GetProperty("id")?.GetValue(variables));
                    if (query == RequestQueries.updateImplementationTaskState)
                    {
                        UpdatedImplTaskIds.Add(id);
                    }
                    return Task.FromResult((T)(object)new ReturnId { UpdatedIdLong = id });
                }

                throw new AssertionException($"Unexpected query: {query}");
            }
        }

        /// <summary>
        /// Serves a freshly built stored ticket on every read and records the request task and approval states written.
        /// </summary>
        private sealed class StoredTicketApiConn(Func<WfTicket> buildStoredTicket) : SimulatedApiConnection
        {
            public List<int> WrittenReqTaskStates { get; } = [];
            public List<int> WrittenApprovalStates { get; } = [];

            public override Task<T> SendQueryAsync<T>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                if (query == RequestQueries.getTicketById && typeof(T) == typeof(WfTicket))
                {
                    return Task.FromResult((T)(object)buildStoredTicket());
                }
                long id = Convert.ToInt64(variables?.GetType().GetProperty("id")?.GetValue(variables));
                int state = Convert.ToInt32(variables?.GetType().GetProperty("state")?.GetValue(variables));
                if (query == RequestQueries.updateTicketStateIfUnchanged)
                {
                    return Task.FromResult((T)(object)new ReturnId { AffectedRows = 1 });
                }
                if (query == RequestQueries.updateRequestTaskState)
                {
                    WrittenReqTaskStates.Add(state);
                    return Task.FromResult((T)(object)new ReturnId { UpdatedIdLong = id });
                }
                if (query == RequestQueries.updateApproval)
                {
                    WrittenApprovalStates.Add(state);
                    return Task.FromResult((T)(object)new ReturnId { UpdatedIdLong = id });
                }
                if (typeof(T) == typeof(ReturnId))
                {
                    // change history and other bookkeeping writes
                    return Task.FromResult((T)(object)new ReturnId { UpdatedIdLong = id, AffectedRows = 1 });
                }

                throw new AssertionException($"Unexpected query: {query}");
            }
        }

        private sealed class PersistedTicketStateApiConn(WfTicket persistedTicket) : SimulatedApiConnection
        {
            public override Task<T> SendQueryAsync<T>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                if (query == RequestQueries.getTicketById && typeof(T) == typeof(WfTicket))
                {
                    return Task.FromResult((T)(object)persistedTicket);
                }
                if (query == RequestQueries.updateTicketStateIfUnchanged && typeof(T) == typeof(ReturnId))
                {
                    return Task.FromResult((T)(object)new ReturnId { AffectedRows = 1 });
                }

                throw new AssertionException($"Unexpected query: {query}");
            }
        }
    }
}
