using FWO.Data;
using FWO.Data.Workflow;
using FWO.Services.Workflow;
using FWO.Ui.Services;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class TicketHandlerDisplayTest
    {
        [Test]
        public void Names_WithoutHandlerDisplay_IsEmpty()
        {
            WfTicket ticket = new() { Tasks = [new WfReqTask { StateId = 1, CurrentHandler = new UiUser { DbId = 1, Name = "alice" } }] };

            Assert.That(TicketHandlerDisplay.Names(ticket, WorkflowPhases.request, TicketHandlerDisplayMode.None, new WfHandler()), Is.Empty);
        }

        [Test]
        public void Names_AllActiveTasks_ListsEachHandlerOnceWithoutCompletedTasks()
        {
            WfHandler handler = new() { MasterStateMatrix = new StateMatrix { MinTicketCompleted = 600 } };
            UiUser alice = new() { DbId = 1, Name = "alice" };
            WfTicket ticket = new()
            {
                Tasks =
                [
                    new WfReqTask { StateId = 100, CurrentHandler = alice, ImplementationTasks = [new WfImplTask { CurrentHandler = new UiUser { Dn = "cn=bob", Name = "bob" } }] },
                    new WfReqTask { StateId = 200, CurrentHandler = new UiUser { DbId = 1, Name = "alice again" } },
                    new WfReqTask { StateId = 600, CurrentHandler = new UiUser { DbId = 3, Name = "carol" } },
                    new WfReqTask { StateId = 300, CurrentHandler = new UiUser { DbId = 4, Name = " " } }
                ]
            };

            Assert.That(TicketHandlerDisplay.Names(ticket, WorkflowPhases.request, TicketHandlerDisplayMode.AllActiveTasks, handler), Is.EqualTo("alice, bob"));
        }
    }
}
