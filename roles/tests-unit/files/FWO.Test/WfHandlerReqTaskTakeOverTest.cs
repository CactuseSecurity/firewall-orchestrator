using FWO.Basics;
using FWO.Data;
using FWO.Data.Workflow;
using FWO.Services.Workflow;
using NUnit.Framework;
using System.Reflection;

namespace FWO.Test
{
    /// <summary>
    /// The handler of a request task stays current: the user working on it becomes its handler, also without starting it,
    /// e.g. in the card and list views or by promoting it or its ticket. Not so in the request phase, for the engine and for
    /// read-only users.
    /// </summary>
    [TestFixture]
    internal sealed class WfHandlerReqTaskTakeOverTest
    {
        // the user of the handler, see UiRequestWorkflowTest.CreateWorkflowHandler
        private const int kUserId = 10;
        private const int kOtherHandlerId = 99;
        private const int kStateInPhase = 3;
        private const int kStateBeyondTarget = 6;

        private static WfReqTask CreateReqTask(long id, int stateId)
        {
            return new WfReqTask
            {
                Id = id,
                TicketId = 7,
                TaskNumber = (int)id,
                TaskType = WfTaskType.access.ToString(),
                StateId = stateId,
                Start = DateTime.Now,
                CurrentHandler = new UiUser { DbId = kOtherHandlerId }
            };
        }

        private static WfHandler CreateHandler(WorkflowPhases phase, params WfReqTask[] reqTasks)
        {
            WfHandler handler = UiRequestWorkflowTest.CreateWorkflowHandler(phase, WfTaskType.access.ToString(),
                new WfTicket { Id = 7, StateId = kStateInPhase, Tasks = [.. reqTasks] });
            handler.ActReqTask = handler.ActTicket.Tasks[0];
            return handler;
        }

        private static int? HandlerId(WfReqTask reqTask) => reqTask.CurrentHandler?.DbId;

        [Test]
        public async Task PromoteReqTask_MakesThePromotingUserHandlerOfATaskStartedBySomeoneElse()
        {
            WfHandler handler = CreateHandler(WorkflowPhases.approval, CreateReqTask(11, kStateInPhase));

            await handler.PromoteReqTask(new WfReqTask { StateId = kStateInPhase + 1 });

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActReqTask.StateId, Is.EqualTo(kStateInPhase + 1));
                Assert.That(HandlerId(handler.ActReqTask), Is.EqualTo(kUserId));
            });
        }

        [Test]
        public async Task PromoteTasksAndTicket_MakesThePromotingUserHandlerOfThePromotedTasksOnly()
        {
            WfHandler handler = CreateHandler(WorkflowPhases.planning, CreateReqTask(11, kStateInPhase), CreateReqTask(12, kStateBeyondTarget));

            await handler.PromoteTasksAndTicket(new WfTicket { Id = 7, StateId = kStateInPhase + 1 });

            Assert.Multiple(() =>
            {
                Assert.That(HandlerId(handler.ActTicket.Tasks[0]), Is.EqualTo(kUserId));
                Assert.That(HandlerId(handler.ActTicket.Tasks[1]), Is.EqualTo(kOtherHandlerId));
            });
        }

        [Test]
        public async Task ChangeReqTask_MakesTheEditingUserHandler()
        {
            WfHandler handler = CreateHandler(WorkflowPhases.approval, CreateReqTask(11, kStateInPhase));
            handler.ActReqTask = new WfReqTask(handler.ActTicket.Tasks[0]) { Id = 11, Title = "changed" };

            await handler.ChangeReqTask();

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActTicket.Tasks[0].Title, Is.EqualTo("changed"));
                Assert.That(HandlerId(handler.ActTicket.Tasks[0]), Is.EqualTo(kUserId));
            });
        }

        [TestCase(WorkflowPhases.planning, false, false, 11, true, TestName = "Work of a user")]
        [TestCase(WorkflowPhases.request, false, false, 11, false, TestName = "Request phase")]
        [TestCase(WorkflowPhases.planning, true, false, 11, false, TestName = "Engine")]
        [TestCase(WorkflowPhases.planning, false, true, 11, false, TestName = "Read-only user")]
        [TestCase(WorkflowPhases.planning, false, false, 0, false, TestName = "Unsaved request task")]
        public async Task TakeOverReqTask_MakesOnlyUsersWorkingOnStoredTasksHandler(WorkflowPhases phase, bool systemContext, bool readOnly,
            long reqTaskId, bool expected)
        {
            WfHandler handler = CreateHandler(phase, CreateReqTask(reqTaskId, kStateInPhase));
            // init only, as the engine gets a handler of its own
            typeof(WfHandler).GetProperty(nameof(WfHandler.SystemContext))!.SetValue(handler, systemContext);
            handler.ReadOnlyMode = readOnly;
            MethodInfo method = typeof(WfHandler).GetMethod("TakeOverReqTask", BindingFlags.NonPublic | BindingFlags.Instance)!;

            await (Task)method.Invoke(handler, [handler.ActReqTask])!;

            Assert.That(HandlerId(handler.ActReqTask), Is.EqualTo(expected ? kUserId : kOtherHandlerId));
        }
    }
}
