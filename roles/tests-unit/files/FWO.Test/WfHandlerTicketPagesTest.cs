using FWO.Basics;
using FWO.Data;
using FWO.Data.Workflow;
using FWO.Middleware.Client;
using FWO.Services.Workflow;
using NUnit.Framework;
using System.Reflection;
using System.Security.Claims;

namespace FWO.Test
{
    [TestFixture]
    internal class WfHandlerTicketPagesTest
    {
        private const int kRequesterId = 5;
        private static readonly Dictionary<string, object> kWhere = new() { ["state_id"] = new Dictionary<string, object> { ["_lt"] = 600 } };
        private static readonly List<Dictionary<string, object>> kOrder = [new() { ["id"] = "desc" }];

        [TestCase(Roles.Admin, false, true)]
        [TestCase(Roles.Auditor, false, true)]
        [TestCase(Roles.Requester, false, false)]
        [TestCase(Roles.Admin, true, false)]
        public void TicketPagesAreUnfiltered_OnlyForAdminsAndAuditorsWithoutVisibilityGroups(string role, bool visibilityBased, bool expected)
        {
            SimulatedUserConfig userConfig = CreateUserConfig(role);
            userConfig.ReqVisibilityBased = visibilityBased;
            WfHandler handler = CreateHandler(new WfDbAccessTicketPagesTest.TicketPageApiConnection([]), userConfig, [], restrict: true);

            Assert.That(handler.TicketPagesAreUnfiltered, Is.EqualTo(expected));
        }

        [Test]
        public async Task LoadTicketPage_BeforeInitialization_ReturnsAnEmptyPageWithoutLoading()
        {
            WfDbAccessTicketPagesTest.TicketPageApiConnection apiConnection = new(WfDbAccessTicketPagesTest.CreateTickets(3));
            WfHandler handler = CreateHandler(apiConnection, CreateUserConfig(Roles.Admin), [], restrict: true);
            handler.InitDone = false;

            WfTicketPage page = await handler.LoadTicketPage(new WfTicketPageQuery(kWhere, kOrder, 4, 10));

            Assert.Multiple(() =>
            {
                Assert.That(page.Tickets, Is.Empty);
                Assert.That(page.NextOffset, Is.EqualTo(4));
                Assert.That(apiConnection.PageQueries, Is.Empty);
            });
        }

        [Test]
        public async Task LoadTicketPage_Requester_ShowsOnlyOwnTicketsAndKeepsThemAsTicketList()
        {
            List<WfTicket> tickets = WfDbAccessTicketPagesTest.CreateTickets(6);
            tickets.Single(ticket => ticket.Id == 5).Requester = new UiUser { DbId = kRequesterId };
            tickets.Single(ticket => ticket.Id == 2).Requester = new UiUser { DbId = kRequesterId };
            WfDbAccessTicketPagesTest.TicketPageApiConnection apiConnection = new(tickets);
            WfHandler handler = CreateHandler(apiConnection, CreateUserConfig(Roles.Requester), [], restrict: true);

            WfTicketPage page = await handler.LoadTicketPage(new WfTicketPageQuery(kWhere, kOrder, 0, 10));

            Assert.Multiple(() =>
            {
                Assert.That(page.Tickets.Select(ticket => ticket.Id), Is.EqualTo(new long[] { 5, 2 }));
                Assert.That(page.HasMore, Is.False);
                Assert.That(handler.TicketList.Select(ticket => ticket.Id), Is.EqualTo(new long[] { 5, 2 }));
                Assert.That(handler.TicketList, Is.Not.SameAs(page.Tickets));
            });
        }

        [Test]
        public async Task LoadTicketPage_Admin_ShowsAllTickets()
        {
            WfDbAccessTicketPagesTest.TicketPageApiConnection apiConnection = new(WfDbAccessTicketPagesTest.CreateTickets(6));
            WfHandler handler = CreateHandler(apiConnection, CreateUserConfig(Roles.Admin), [], restrict: true);

            WfTicketPage page = await handler.LoadTicketPage(new WfTicketPageQuery(kWhere, kOrder, 0, 4));

            Assert.Multiple(() =>
            {
                Assert.That(page.Tickets.Select(ticket => ticket.Id), Is.EqualTo(new long[] { 6, 5, 4, 3 }));
                Assert.That(page.HasMore, Is.True);
            });
        }

        [Test]
        public async Task LoadTicketPage_Cancelled_LoadsNoTickets()
        {
            WfDbAccessTicketPagesTest.TicketPageApiConnection apiConnection = new(WfDbAccessTicketPagesTest.CreateTickets(6));
            WfHandler handler = CreateHandler(apiConnection, CreateUserConfig(Roles.Admin), [], restrict: true);

            WfTicketPage page = await handler.LoadTicketPage(new WfTicketPageQuery(kWhere, kOrder, 0, 4), new CancellationToken(true));

            Assert.Multiple(() =>
            {
                Assert.That(page.Tickets, Is.Empty);
                Assert.That(apiConnection.PageQueries, Is.Empty);
            });
        }

        [Test]
        public async Task LoadTicketPage_WithoutAuthenticatedUser_ReportsTheFailure()
        {
            List<string> messages = [];
            WfDbAccessTicketPagesTest.TicketPageApiConnection apiConnection = new(WfDbAccessTicketPagesTest.CreateTickets(3));
            WfHandler handler = CreateHandler(apiConnection, CreateUserConfig(Roles.Admin), messages, restrict: true);
            handler.AuthUser = null;

            WfTicketPage page = await handler.LoadTicketPage(new WfTicketPageQuery(kWhere, kOrder, 0, 4));

            Assert.Multiple(() =>
            {
                Assert.That(page.Tickets, Is.Empty);
                Assert.That(messages, Has.Count.EqualTo(1));
            });
        }

        [Test]
        public async Task CountTickets_Admin_CountsTheTickets()
        {
            WfDbAccessTicketPagesTest.TicketPageApiConnection apiConnection = new([]) { Count = 5000 };
            WfHandler handler = CreateHandler(apiConnection, CreateUserConfig(Roles.Admin), [], restrict: true);

            int? count = await handler.CountTickets(kWhere);

            Assert.Multiple(() =>
            {
                Assert.That(count, Is.EqualTo(5000));
                Assert.That(apiConnection.CountWhere, Is.SameAs(kWhere));
            });
        }

        [Test]
        public async Task CountTickets_Requester_DoesNotCount()
        {
            WfDbAccessTicketPagesTest.TicketPageApiConnection apiConnection = new([]) { Count = 5000 };
            WfHandler handler = CreateHandler(apiConnection, CreateUserConfig(Roles.Requester), [], restrict: true);

            int? count = await handler.CountTickets(kWhere);

            Assert.Multiple(() =>
            {
                Assert.That(count, Is.Null);
                Assert.That(apiConnection.CountWhere, Is.Null);
            });
        }

        [Test]
        public async Task CountTickets_ApiFailure_ReportsAndReturnsNoCount()
        {
            List<string> messages = [];
            WfDbAccessTicketPagesTest.TicketPageApiConnection apiConnection = new([]) { Failing = true };
            WfHandler handler = CreateHandler(apiConnection, CreateUserConfig(Roles.Auditor), messages, restrict: true);

            int? count = await handler.CountTickets(kWhere);

            Assert.Multiple(() =>
            {
                Assert.That(count, Is.Null);
                Assert.That(messages, Has.Count.EqualTo(1));
            });
        }

        private static SimulatedUserConfig CreateUserConfig(string role)
        {
            SimulatedUserConfig userConfig = new();
            userConfig.User.Roles = [role];
            userConfig.User.DbId = kRequesterId;
            return userConfig;
        }

        private static WfHandler CreateHandler(WfDbAccessTicketPagesTest.TicketPageApiConnection apiConnection, SimulatedUserConfig userConfig,
            List<string> messages, bool restrict)
        {
            ClaimsPrincipal user = new(new ClaimsIdentity(userConfig.User.Roles.Select(role => new Claim(ClaimTypes.Role, role)), "Test"));
            void display(Exception? exception, string title, string message, bool isError) => messages.Add(title);
            WfHandler handler = new(display, userConfig, user, apiConnection, new MiddlewareClient("http://localhost/"), WorkflowPhases.request)
            {
                RestrictToResponsibleRequests = restrict
            };
            bool asAdmin = userConfig.User.Roles.Contains(Roles.Admin) || userConfig.User.Roles.Contains(Roles.Auditor);
            WfDbAccess dbAccess = new(display, userConfig, apiConnection, new ActionHandler(apiConnection, handler), asAdmin, WorkflowPhases.request);
            typeof(WfHandler).GetField("dbAcc", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(handler, dbAccess);
            handler.InitDone = true;
            return handler;
        }
    }
}
