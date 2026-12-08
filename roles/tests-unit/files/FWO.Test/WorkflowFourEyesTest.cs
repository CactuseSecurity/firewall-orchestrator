using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Data;
using FWO.Data.Middleware;
using FWO.Data.Workflow;
using FWO.Middleware.Server.Controllers;
using FWO.Services.Workflow;
using FWO.Ui.Services;
using NUnit.Framework;
using System.Reflection;

namespace FWO.Test
{
    /// <summary>The four eyes principle of the review phase: the planner of a ticket may look at it, but not review it.</summary>
    [TestFixture]
    internal sealed class WorkflowFourEyesTest
    {
        private const int kUserId = 10;
        private const int kApproverId = 99;
        private const int kStateInPhase = 3;
        private const int kActionId = 77;
        // the dn of the user of the handler, see UiRequestWorkflowTest.CreateWorkflowHandler
        private const string kUserDn = "cn=current";
        private const string kOtherPlannerDn = "cn=otherplanner";

        /// <summary>
        /// Creates a handler with a ticket whose request task was planned by the user, or by another user. The current handler
        /// of the request task is the approver, as the planning views do not take the request task over.
        /// </summary>
        private static WfHandler CreateHandler(bool fourEyes = true, WorkflowPhases phase = WorkflowPhases.review, bool plannedByUser = true,
            bool planningActive = true)
        {
            string taskType = WfTaskType.access.ToString();
            WfImplTask implTask = new() { Id = 21, TicketId = 7, ReqTaskId = 11, TaskType = taskType, StateId = kStateInPhase };
            WfReqTask reqTask = new()
            {
                Id = 11,
                TicketId = 7,
                TaskType = taskType,
                StateId = kStateInPhase,
                CurrentHandler = new UiUser { DbId = kApproverId },
                ImplementationTasks = [implTask]
            };
            reqTask.SetAddInfo(AdditionalInfoKeys.Planner, plannedByUser ? kUserDn : kOtherPlannerDn);
            WfHandler handler = UiRequestWorkflowTest.CreateWorkflowHandler(phase, taskType, new WfTicket { Id = 7, StateId = kStateInPhase, Tasks = [reqTask] });
            handler.userConfig.ReqReviewFourEyes = fourEyes;
            handler.MasterStateMatrix.PhaseActive[WorkflowPhases.planning] = planningActive;
            return handler;
        }

        /// <summary>Creates a handler in the planning phase with a request task nobody planned yet.</summary>
        private static WfHandler CreatePlanningHandler()
        {
            WfHandler handler = CreateHandler(phase: WorkflowPhases.planning);
            handler.ActTicket.Tasks[0].AdditionalInfo = null;
            return handler;
        }

        private static WfImplTask ImplTask(WfHandler handler) => handler.ActTicket.Tasks[0].ImplementationTasks[0];

        private static string Planner(WfReqTask reqTask) => reqTask.GetAddInfoValue(AdditionalInfoKeys.Planner);

        private static List<string> CaptureMessages(WfHandler handler)
        {
            List<string> messages = [];
            UiRequestWorkflowTest.SetMember(handler, "DisplayMessageInUi", (Action<Exception?, string, string, bool>)((_, _, message, _) => messages.Add(message)));
            return messages;
        }

        [Test]
        public void IsBlockedByFourEyes_BlocksThePlannerOfTheTicketInTheReview()
        {
            WfHandler handler = CreateHandler();

            Assert.Multiple(() =>
            {
                Assert.That(handler.IsBlockedByFourEyes(handler.ActTicket), Is.True);
                Assert.That(handler.IsBlockedByFourEyes(ImplTask(handler)), Is.True);
                Assert.That(handler.CanChangeActTicket(), Is.False);
            });
        }

        [Test]
        public void IsBlockedByFourEyes_IgnoresTheCurrentHandlerOfTheRequestTask()
        {
            WfHandler handler = CreateHandler(plannedByUser: false);
            // e.g. the approver, who started the request task in the approval phase
            handler.ActTicket.Tasks[0].CurrentHandler = new UiUser { DbId = kUserId, Dn = kUserDn };

            Assert.That(handler.IsBlockedByFourEyes(handler.ActTicket), Is.False);
        }

        [Test]
        public void IsBlockedByFourEyes_FindsTheTicketOfAnImplementationTaskWithoutTicketId()
        {
            WfHandler handler = CreateHandler();
            WfImplTask implTask = new(ImplTask(handler)) { TicketId = 0 };
            WfImplTask implTaskWithoutReqTask = new(ImplTask(handler)) { TicketId = 0, ReqTaskId = 0 };
            WfTicket ticket = handler.ActTicket;

            handler.ActTicket = new WfTicket();
            bool blockedFromTicketList = handler.IsBlockedByFourEyes(implTask);
            handler.ActTicket = ticket;
            bool blockedFromActTicket = handler.IsBlockedByFourEyes(implTaskWithoutReqTask);

            Assert.Multiple(() =>
            {
                Assert.That(blockedFromTicketList, Is.True);
                Assert.That(blockedFromActTicket, Is.True);
            });
        }

        [TestCase(false, WorkflowPhases.review, true, true, TestName = "Setting inactive")]
        [TestCase(true, WorkflowPhases.implementation, true, true, TestName = "Other phase")]
        [TestCase(true, WorkflowPhases.review, false, true, TestName = "Other planner")]
        [TestCase(true, WorkflowPhases.review, true, false, TestName = "Planning phase inactive")]
        public void IsBlockedByFourEyes_DoesNotBlockOtherwise(bool fourEyes, WorkflowPhases phase, bool plannedByUser, bool planningActive)
        {
            WfHandler handler = CreateHandler(fourEyes, phase, plannedByUser, planningActive);

            Assert.Multiple(() =>
            {
                Assert.That(handler.IsBlockedByFourEyes(handler.ActTicket), Is.False);
                Assert.That(handler.CanChangeActTicket(), Is.True);
            });
        }

        [Test]
        public void IsBlockedByFourEyes_NeverBlocksTheEngine()
        {
            WfHandler handler = new() { Phase = WorkflowPhases.review, SystemContext = true };
            handler.userConfig.ReqReviewFourEyes = true;
            handler.userConfig.User.Dn = kUserDn;
            handler.MasterStateMatrix.PhaseActive[WorkflowPhases.planning] = true;
            WfReqTask reqTask = new();
            reqTask.SetAddInfo(AdditionalInfoKeys.Planner, kUserDn);
            WfTicket ticket = new() { Tasks = [reqTask] };

            Assert.That(handler.IsBlockedByFourEyes(ticket), Is.False);
        }

        [Test]
        public async Task StartWorkOnImplTask_OnlyDisplaysTheTaskToThePlanner()
        {
            WfHandler handler = CreateHandler();
            List<string> messages = CaptureMessages(handler);
            WfImplTask implTask = ImplTask(handler);

            await handler.StartWorkOnImplTask(implTask, ObjAction.review);

            Assert.Multiple(() =>
            {
                Assert.That(handler.DisplayImplTaskMode, Is.True);
                Assert.That(handler.ReviewImplTaskMode, Is.False);
                Assert.That(handler.ActImplTask.CurrentHandler, Is.Null);
                Assert.That(implTask.StateId, Is.EqualTo(kStateInPhase));
                Assert.That(messages, Is.EqualTo(new List<string> { handler.userConfig.GetText("E5115") }));
            });
        }

        [Test]
        public async Task ContinueImplPhase_DoesNotLetThePlannerTakeTheTaskOver()
        {
            WfHandler handler = CreateHandler();
            WfImplTask implTask = ImplTask(handler);

            await handler.ContinueImplPhase(implTask);

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActImplTask.CurrentHandler, Is.Null);
                Assert.That(handler.ReviewImplTaskMode, Is.False);
                Assert.That(handler.DisplayImplTaskMode, Is.True);
            });
        }

        [Test]
        public async Task PromoteImplTask_DoesNotChangeTheStateForThePlanner()
        {
            WfHandler handler = CreateHandler();
            handler.SelectImplTask(ImplTask(handler), ObjAction.display);

            await handler.PromoteImplTask(new WfImplTask { StateId = kStateInPhase + 1 });

            Assert.That(handler.ActImplTask.StateId, Is.EqualTo(kStateInPhase));
        }

        [Test]
        public async Task PromoteTasksAndTicket_DoesNotLetThePlannerPromoteTheTicket()
        {
            WfHandler handler = CreateHandler();
            List<string> messages = CaptureMessages(handler);

            bool promoted = await handler.PromoteTasksAndTicket(new WfTicket { Id = 7, StateId = kStateInPhase + 1 });

            Assert.Multiple(() =>
            {
                Assert.That(promoted, Is.False);
                Assert.That(handler.ActTicket.StateId, Is.EqualTo(kStateInPhase));
                Assert.That(handler.ActTicket.Tasks[0].StateId, Is.EqualTo(kStateInPhase));
                Assert.That(messages, Is.EqualTo(new List<string> { handler.userConfig.GetText("E5115") }));
            });
        }

        [Test]
        public async Task PromoteReqTask_DoesNotLetThePlannerPromoteTheRequestTask()
        {
            WfHandler handler = CreateHandler();
            List<string> messages = CaptureMessages(handler);
            handler.ActReqTask = handler.ActTicket.Tasks[0];

            await handler.PromoteReqTask(new WfReqTask { StateId = kStateInPhase + 1 });

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActTicket.Tasks[0].StateId, Is.EqualTo(kStateInPhase));
                Assert.That(handler.ActTicket.StateId, Is.EqualTo(kStateInPhase));
                Assert.That(messages, Is.EqualTo(new List<string> { handler.userConfig.GetText("E5115") }));
            });
        }

        /// <summary>The changes of a ticket, e.g. of the owner of a request task, tell the planner why they are refused.</summary>
        [Test]
        public async Task ChangeOwner_TellsThePlannerThatTheFourEyesPrincipleRefusesIt()
        {
            WfHandler handler = CreateHandler();
            List<string> messages = CaptureMessages(handler);
            handler.ActReqTask = handler.ActTicket.Tasks[0];

            await handler.ChangeOwner();

            Assert.That(messages, Is.EqualTo(new List<string> { handler.userConfig.GetText("E5115") }));
        }

        /// <summary>
        /// The workflow API runs its handler in the system context, but on behalf of its caller: the caller is still kept from
        /// reviewing a ticket they planned, while the engine's own work is not.
        /// </summary>
        [Test]
        public void IsUserBlockedByFourEyes_AlsoBlocksThePlannerInTheSystemContext()
        {
            WfHandler handler = CreateHandler();
            typeof(WfHandler).GetProperty(nameof(WfHandler.SystemContext))!.SetValue(handler, true);

            Assert.Multiple(() =>
            {
                Assert.That(handler.IsUserBlockedByFourEyes(handler.ActTicket), Is.True);
                Assert.That(handler.IsBlockedByFourEyes(handler.ActTicket), Is.False);
            });
        }

        [Test]
        public async Task ChangeImplTask_MakesThePlannerHandlerAndRecordsThem()
        {
            WfHandler handler = CreatePlanningHandler();
            WfReqTask ticketInstance = handler.ActTicket.Tasks[0];
            // the planning views work on copies of the request and implementation tasks, without starting the request task
            handler.ActReqTask = new WfReqTask(ticketInstance) { Id = ticketInstance.Id, ImplementationTasks = [ImplTask(handler)] };
            handler.ActImplTask = new WfImplTask(ImplTask(handler)) { Title = "changed" };

            await handler.ChangeImplTask();

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActReqTask.ImplementationTasks[0].Title, Is.EqualTo("changed"));
                Assert.That(handler.ActReqTask.CurrentHandler?.DbId, Is.EqualTo(kUserId));
                Assert.That(Planner(handler.ActReqTask), Is.EqualTo(kUserDn));
                // the ticket holds the saved request task
                Assert.That(handler.ActTicket.Tasks[0], Is.SameAs(handler.ActReqTask));
            });
        }

        [Test]
        public async Task ChangeImplTask_RecordsThePlannerInTheTicketAlsoForTheHandler()
        {
            WfHandler handler = CreatePlanningHandler();
            WfReqTask ticketInstance = handler.ActTicket.Tasks[0];
            ticketInstance.CurrentHandler = handler.userConfig.User;
            handler.ActReqTask = new WfReqTask(ticketInstance) { Id = ticketInstance.Id, ImplementationTasks = [ImplTask(handler)] };
            handler.ActImplTask = new WfImplTask(ImplTask(handler)) { Title = "changed" };

            await handler.ChangeImplTask();

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActTicket.Tasks[0], Is.SameAs(ticketInstance));
                Assert.That(Planner(ticketInstance), Is.EqualTo(kUserDn));
            });
        }

        [Test]
        public async Task PromoteTasksAndTicket_RecordsThePlannerOfThePromotedRequestTasks()
        {
            WfHandler handler = CreatePlanningHandler();

            await handler.PromoteTasksAndTicket(new WfTicket { Id = 7, StateId = kStateInPhase + 1 });

            Assert.That(Planner(handler.ActTicket.Tasks[0]), Is.EqualTo(kUserDn));
        }

        [TestCase(WorkflowPhases.planning, true, false, TestName = "Engine")]
        [TestCase(WorkflowPhases.planning, false, true, TestName = "Read-only user")]
        [TestCase(WorkflowPhases.implementation, false, false, TestName = "Other phase")]
        public async Task RecordPlanner_RecordsNobodyOutsideThePlanningWorkOfAUser(WorkflowPhases phase, bool systemContext, bool readOnly)
        {
            WfHandler handler = CreatePlanningHandler();
            handler.Phase = phase;
            // init only, as the engine gets a handler of its own
            typeof(WfHandler).GetProperty(nameof(WfHandler.SystemContext))!.SetValue(handler, systemContext);
            handler.ReadOnlyMode = readOnly;
            MethodInfo method = typeof(WfHandler).GetMethod("RecordPlanner", BindingFlags.NonPublic | BindingFlags.Instance, [typeof(WfReqTask)])!;

            await (Task)method.Invoke(handler, [handler.ActTicket.Tasks[0]])!;

            Assert.That(Planner(handler.ActTicket.Tasks[0]), Is.Empty);
        }

        /// <summary>Counts the reads of the stored ticket; updates return the updated id, other writes an empty result.</summary>
        private sealed class TicketReadCountingApiConnection(WfTicket storedTicket) : SimulatedApiConnection
        {
            public int TicketReads { get; private set; }
            public int AdditionalInfoUpdates { get; private set; }

            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null,
                FWO.Api.Client.QueryChunkingOptions? chunkingOptions = null)
            {
                if (query == RequestQueries.getTicketById)
                {
                    TicketReads++;
                    return Task.FromResult((QueryResponseType)(object)storedTicket);
                }
                if (query == RequestQueries.updateRequestTaskAdditionalInfo)
                {
                    AdditionalInfoUpdates++;
                    long id = Convert.ToInt64(variables!.GetType().GetProperty("id")!.GetValue(variables));
                    return Task.FromResult((QueryResponseType)(object)new ReturnId { UpdatedIdLong = id });
                }
                Type type = typeof(QueryResponseType);
                return Task.FromResult(type.GetConstructor(Type.EmptyTypes) != null ? (QueryResponseType)Activator.CreateInstance(type)! : default!);
            }
        }

        [Test]
        public async Task RecordPlanner_ReadsTheStoredTicketOnceForAllNewlyPlannedTasks()
        {
            WfHandler handler = CreatePlanningHandler();
            WfReqTask plannedTask = new() { Id = 13, TicketId = 7, TaskType = WfTaskType.access.ToString(), StateId = kStateInPhase };
            plannedTask.SetAddInfo(AdditionalInfoKeys.Planner, kUserDn);
            handler.ActTicket.Tasks.Add(new WfReqTask { Id = 12, TicketId = 7, TaskType = WfTaskType.access.ToString(), StateId = kStateInPhase });
            handler.ActTicket.Tasks.Add(plannedTask);
            TicketReadCountingApiConnection apiConnection = new(new WfTicket { Id = 7, Tasks = [.. handler.ActTicket.Tasks.Select(task => new WfReqTask(task))] });
            typeof(WfHandler).GetField("dbAcc", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(handler,
                new WfDbAccess(FWO.Services.DefaultInit.DoNothing, handler.userConfig, apiConnection, new ActionHandler(apiConnection, handler), false, WorkflowPhases.planning));
            List<WfReqTask> copies = [.. handler.ActTicket.Tasks.Select(task => new WfReqTask(task))];
            MethodInfo method = typeof(WfHandler).GetMethod("RecordPlanner", BindingFlags.NonPublic | BindingFlags.Instance, [typeof(IEnumerable<WfReqTask>)])!;

            await (Task)method.Invoke(handler, [copies])!;

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.TicketReads, Is.EqualTo(1));
                // the task already planned by the user is not written again
                Assert.That(apiConnection.AdditionalInfoUpdates, Is.EqualTo(2));
                Assert.That(handler.ActTicket.Tasks.Select(Planner), Is.All.EqualTo(kUserDn));
            });
        }

        [Test]
        public void ReviewView_OffersThePlannerNoStateChanges()
        {
            WfHandler blocked = CreateHandler();
            WfHandler allowed = CreateHandler(plannedByUser: false);

            Assert.Multiple(() =>
            {
                Assert.That(WorkflowTaskActions.CanActOnImplementationTaskInPhase(blocked, ImplTask(blocked)), Is.False);
                Assert.That(WorkflowTaskActions.CanActOnImplementationTaskInPhase(allowed, ImplTask(allowed)), Is.True);
            });
        }

        [TestCase(true, StateActionTypes.DoNothing, true)]
        [TestCase(true, StateActionTypes.TrafficPathAnalysis, false)]
        [TestCase(false, StateActionTypes.DoNothing, false)]
        public async Task WorkflowApi_RefusesStateChangesOfThePlanner(bool planner, StateActionTypes actionType, bool expected)
        {
            WfHandler handler = CreateHandler(plannedByUser: planner);
            handler.ActionHandler = new ActionHandler(new SimulatedApiConnection(), handler);
            await handler.ActionHandler.Init(
            [
                new WfState
                {
                    Id = kStateInPhase,
                    Actions =
                    [
                        new WfStateActionDataHelper
                        {
                            Action = new WfStateAction
                            {
                                Id = kActionId,
                                Event = StateActionEvents.OfferButton.ToString(),
                                ActionType = actionType.ToString(),
                                Scope = WfObjectScopes.ImplementationTask.ToString()
                            }
                        }
                    ]
                }
            ]);
            MethodInfo method = typeof(WorkflowController).GetMethod("IsRefusedByFourEyes", BindingFlags.NonPublic | BindingFlags.Static)!;

            bool refused = (bool)method.Invoke(null, [handler, new WorkflowActionParameters { ActionId = kActionId }, WfObjectScopes.ImplementationTask,
                WorkflowPhases.review, ImplTask(handler), handler.ActTicket])!;
            bool refusedWithoutAction = (bool)method.Invoke(null, [handler, new WorkflowActionParameters(), WfObjectScopes.ImplementationTask,
                WorkflowPhases.review, ImplTask(handler), handler.ActTicket])!;

            Assert.Multiple(() =>
            {
                Assert.That(refused, Is.EqualTo(expected));
                // the actions of a persisted state change are refused as well
                Assert.That(refusedWithoutAction, Is.EqualTo(planner));
            });
        }
    }
}
