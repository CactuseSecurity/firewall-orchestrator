using FWO.Data.Workflow;
using FWO.Services;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Ticket, request task and implementation task placeholders of workflow action emails.
    /// </summary>
    [TestFixture]
    internal class NotificationPlaceholderWorkflowIdsTest
    {
        private const string kTemplate =
            "T=@@TICKET_ID@@|TT=@@TICKET_TITLE@@|R=@@REQTASK_ID@@|RT=@@REQTASK_TITLE@@|I=@@IMPLTASK_ID@@|IT=@@IMPLTASK_TITLE@@";

        [Test]
        public void TicketAction_FillsTheTicketAndLeavesTheTaskPlaceholdersEmpty()
        {
            WfTicket ticket = CreateTicket();

            string text = NotificationPlaceholderResolver.ReplaceWorkflowPlaceholders(kTemplate, ticket, null);

            Assert.That(text, Is.EqualTo("T=7|TT=Firewall change|R=|RT=|I=|IT="));
        }

        [Test]
        public void TicketId_IsShownWithTheTicketPrefixOfTheFormat()
        {
            WfTicket ticket = CreateTicket();
            NotificationPlaceholderResolver.WorkflowPlaceholderFormat format = new(TicketIdPrefix: "FWOT");

            string text = NotificationPlaceholderResolver.ReplaceWorkflowPlaceholders(kTemplate, ticket, null, format: format,
                triggeringObject: ticket.Tasks[1]);
            string html = NotificationPlaceholderResolver.ReplaceWorkflowPlaceholders("@@TICKET_ID@@", ticket, null, isHtmlBody: true,
                format: new(TicketIdPrefix: "<b>"));

            Assert.Multiple(() =>
            {
                Assert.That(text, Is.EqualTo("T=FWOT7|TT=Firewall change|R=102|RT=Open port 443|I=|IT="), "only the ticket id gets the prefix");
                Assert.That(html, Is.EqualTo("b7"), "a prefix keeps only letters, digits, - and _");
            });
        }

        [Test]
        public void RequestTaskAction_FillsTicketAndRequestTask()
        {
            WfTicket ticket = CreateTicket();

            string text = NotificationPlaceholderResolver.ReplaceWorkflowPlaceholders(kTemplate, ticket, null,
                triggeringObject: ticket.Tasks[1]);

            Assert.That(text, Is.EqualTo("T=7|TT=Firewall change|R=102|RT=Open port 443|I=|IT="));
        }

        [Test]
        public void RequestTaskAction_WithoutTicketContext_TakesTheTicketIdFromTheTask()
        {
            WfReqTask reqTask = CreateTicket().Tasks[0];

            string text = NotificationPlaceholderResolver.ReplaceWorkflowPlaceholders(kTemplate, reqTask, null);

            Assert.That(text, Is.EqualTo("T=7|TT=|R=101|RT=Open port 22|I=|IT="));
        }

        [Test]
        public void ImplementationTaskAction_FillsAllLevelsFromTheTicket()
        {
            WfTicket ticket = CreateTicket();
            WfImplTask implTask = new() { Id = 30, Title = "Rule on gateway A", ReqTaskId = 102, TicketId = 7 };

            string text = NotificationPlaceholderResolver.ReplaceWorkflowPlaceholders(kTemplate, ticket, null,
                triggeringObject: implTask);

            Assert.That(text, Is.EqualTo("T=7|TT=Firewall change|R=102|RT=Open port 443|I=30|IT=Rule on gateway A"));
        }

        [Test]
        public void ImplementationTaskAction_WithoutTicketContext_FillsTheIdsOfTheImplementationTask()
        {
            WfImplTask implTask = new() { Id = 30, Title = "Rule on gateway A", ReqTaskId = 102, TicketId = 7 };

            string text = NotificationPlaceholderResolver.ReplaceWorkflowPlaceholders(kTemplate, implTask, null);

            Assert.That(text, Is.EqualTo("T=7|TT=|R=102|RT=|I=30|IT=Rule on gateway A"));
        }

        [Test]
        public void ApprovalAction_FillsTheRequestTaskOfTheApproval()
        {
            WfTicket ticket = CreateTicket();
            WfApproval approval = new() { Id = 55, TaskId = 101 };

            string text = NotificationPlaceholderResolver.ReplaceWorkflowPlaceholders(kTemplate, ticket, null,
                triggeringObject: approval);

            Assert.That(text, Is.EqualTo("T=7|TT=Firewall change|R=101|RT=Open port 22|I=|IT="));
        }

        [Test]
        public void HtmlBody_EncodesTheTitles()
        {
            WfTicket ticket = CreateTicket();
            ticket.Title = "<b>urgent</b> & more";

            string text = NotificationPlaceholderResolver.ReplaceWorkflowPlaceholders("@@TICKET_TITLE@@", ticket, null, isHtmlBody: true);

            Assert.That(text, Does.Not.Contain("<b>"));
            Assert.That(text, Does.Contain("&lt;b&gt;urgent&lt;/b&gt; &amp; more"));
        }

        private static WfTicket CreateTicket()
        {
            WfTicket ticket = new() { Id = 7, Title = "Firewall change" };
            ticket.Tasks.Add(new WfReqTask { Id = 101, TicketId = 7, TaskNumber = 1, Title = "Open port 22" });
            ticket.Tasks.Add(new WfReqTask { Id = 102, TicketId = 7, TaskNumber = 2, Title = "Open port 443" });
            return ticket;
        }
    }
}
