using Bunit;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Workflow;
using FWO.Middleware.Client;
using FWO.Services;
using FWO.Services.Workflow;
using FWO.Ui.Pages.Request;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FWO.Test
{
    [TestFixture]
    internal class UiTicketOverviewListTest
    {
        private const int kClosedFromState = 600;

        [Test]
        public async Task TicketOverviewList_LoadsTheFirstPageOfOpenTicketsNewestFirst()
        {
            WfDbAccessTicketPagesTest.TicketPageApiConnection apiConnection = new(WfDbAccessTicketPagesTest.CreateTickets(30)) { Count = 30 };
            await using BunitContext context = CreateContext(Roles.Admin, out UiRequestCoverageTest.RequestCoverageUserConfig userConfig);

            IRenderedComponent<TicketOverviewList> list = RenderList(context, CreateHandler(apiConnection, userConfig));

            list.WaitForAssertion(() => Assert.That(list.Markup, Does.Contain("ticket 30")));
            Assert.Multiple(() =>
            {
                Assert.That(list.Markup, Does.Contain("ticket 6"));
                Assert.That(list.Markup, Does.Not.Contain("ticket 5"));
                Assert.That(apiConnection.PageQueries, Has.Count.EqualTo(1));
                Assert.That(apiConnection.PageQueries[0].Offset, Is.Zero);
                Assert.That(apiConnection.PageQueries[0].Limit, Is.EqualTo(26));
                Assert.That(JsonSerializer.Serialize(apiConnection.PageQueries[0].Where), Is.EqualTo("""{"_and":[{"state_id":{"_lt":600}}]}"""));
                Assert.That(JsonSerializer.Serialize(apiConnection.PageQueries[0].OrderBy), Is.EqualTo("""[{"id":"desc"}]"""));
                Assert.That(apiConnection.CountWhere, Is.Not.Null);
            });
        }

        [Test]
        public async Task TicketOverviewList_ShowsTheIconOfTheTicketState()
        {
            List<WfTicket> tickets = WfDbAccessTicketPagesTest.CreateTickets(1);
            WfStateIconResolver stateIcons = new([new WfState { Id = tickets[0].StateId, IconType = nameof(WfStateIconType.Rejected) }], [],
                new Dictionary<string, Dictionary<WorkflowPhases, StateMatrix>>());
            await using BunitContext context = CreateContext(Roles.Admin, out UiRequestCoverageTest.RequestCoverageUserConfig userConfig);

            IRenderedComponent<TicketOverviewList> list = context.Render<TicketOverviewList>(parameters => parameters
                .Add(p => p.WfHandler, CreateHandler(new WfDbAccessTicketPagesTest.TicketPageApiConnection(tickets), userConfig))
                .Add(p => p.StateIcons, stateIcons));

            list.WaitForAssertion(() => Assert.That(list.FindAll("tbody i.text-danger"), Has.Count.EqualTo(1)));
        }

        [Test]
        public async Task TicketOverviewList_ShowClosedTickets_LoadsAllStates()
        {
            WfDbAccessTicketPagesTest.TicketPageApiConnection apiConnection = new(WfDbAccessTicketPagesTest.CreateTickets(3));
            await using BunitContext context = CreateContext(Roles.Requester, out UiRequestCoverageTest.RequestCoverageUserConfig userConfig);
            IRenderedComponent<TicketOverviewList> list = RenderList(context, CreateHandler(apiConnection, userConfig));
            list.WaitForAssertion(() => Assert.That(apiConnection.PageQueries, Has.Count.EqualTo(1)));

            list.Find("#cbx_show_closed_tickets").Change(true);

            list.WaitForAssertion(() => Assert.That(apiConnection.PageQueries, Has.Count.EqualTo(2)));
            Assert.Multiple(() =>
            {
                Assert.That(JsonNode.Parse(JsonSerializer.Serialize(apiConnection.PageQueries[1].Where))!["_and"]!.AsArray(), Is.Empty);
                // a requester's tickets are filtered after loading, so they are not counted
                Assert.That(apiConnection.CountWhere, Is.Null);
            });
        }

        [Test]
        public async Task TicketOverviewList_RefreshReloadsTheCurrentPage()
        {
            WfDbAccessTicketPagesTest.TicketPageApiConnection apiConnection = new(WfDbAccessTicketPagesTest.CreateTickets(3));
            await using BunitContext context = CreateContext(Roles.Admin, out UiRequestCoverageTest.RequestCoverageUserConfig userConfig);
            IRenderedComponent<TicketOverviewList> list = RenderList(context, CreateHandler(apiConnection, userConfig));
            list.WaitForAssertion(() => Assert.That(apiConnection.PageQueries, Has.Count.EqualTo(1)));

            list.Find("div.gap-3 > button.btn-primary").Click();

            list.WaitForAssertion(() => Assert.That(apiConnection.PageQueries, Has.Count.EqualTo(2)));
        }

        [Test]
        public async Task TicketOverviewList_DetailsOpenTheTicket()
        {
            WfDbAccessTicketPagesTest.TicketPageApiConnection apiConnection = new(WfDbAccessTicketPagesTest.CreateTickets(3));
            await using BunitContext context = CreateContext(Roles.Auditor, out UiRequestCoverageTest.RequestCoverageUserConfig userConfig);
            WfHandler handler = CreateHandler(apiConnection, userConfig);
            IRenderedComponent<TicketOverviewList> list = RenderList(context, handler);
            list.WaitForAssertion(() => Assert.That(list.FindAll("td button.btn-primary"), Has.Count.EqualTo(3)));

            list.FindAll("td button.btn-primary")[1].Click();

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActTicket.Id, Is.EqualTo(2));
                Assert.That(handler.DisplayTicketMode, Is.True);
                Assert.That(handler.EditTicketMode, Is.False);
            });
        }

        [Test]
        public async Task TicketOverviewList_ShowsTheConfiguredTicketFields()
        {
            WfTicket ticket = new()
            {
                Id = 7,
                Title = "firewall change",
                StateId = 500,
                Priority = 2,
                Requester = new UiUser { DbId = 3, Name = "alice" },
                PreWorkflowTicketReference = "INC-1",
                Tasks = [new WfReqTask { Id = 1, StateId = 500, CurrentHandler = new UiUser { DbId = 9, Name = "bob" } }]
            };
            WfDbAccessTicketPagesTest.TicketPageApiConnection apiConnection = new([ticket]);
            await using BunitContext context = CreateContext(Roles.Admin, out UiRequestCoverageTest.RequestCoverageUserConfig userConfig);
            userConfig.ReqPreWorkflowTicketReferenceLabel = "Old ticket";
            userConfig.ReqTicketPrefix = "CHG";
            userConfig.ReqTicketFieldVisibility = new TicketFieldVisibilityConfig
            {
                ShowRequester = true,
                ShowPriority = true,
                ShowDeadline = true,
                HandlerDisplayMode = TicketHandlerDisplayMode.AllActiveTasks
            }.ToConfigValue();
            WfHandler handler = CreateHandler(apiConnection, userConfig);
            handler.PrioList = [new WfPriority { NumPrio = 2, Name = "High" }];

            IRenderedComponent<TicketOverviewList> list = RenderList(context, handler);

            list.WaitForAssertion(() => Assert.That(list.Markup, Does.Contain("firewall change")));
            Assert.Multiple(() =>
            {
                Assert.That(list.FindAll("td").Select(cell => cell.TextContent.Trim()), Does.Contain("CHG7"));
                Assert.That(list.Markup, Does.Contain("Old ticket"));
                Assert.That(list.Markup, Does.Contain("INC-1"));
                Assert.That(list.Markup, Does.Contain("alice"));
                Assert.That(list.Markup, Does.Contain("High"));
                Assert.That(list.Markup, Does.Contain("bob"));
                Assert.That(list.Markup, Does.Contain("current_handlers"));
                Assert.That(list.Markup, Does.Contain("deadline"));
            });
        }

        [Test]
        public async Task TicketOverviewList_EncodesTicketValues()
        {
            const string kPayload = "<img src=x onerror=\"alert(1)\">'quoted'";
            WfTicket ticket = new() { Id = 7, Title = kPayload, StateId = 500, Requester = new UiUser { DbId = 3, Name = kPayload } };
            WfDbAccessTicketPagesTest.TicketPageApiConnection apiConnection = new([ticket]);
            await using BunitContext context = CreateContext(Roles.Admin, out UiRequestCoverageTest.RequestCoverageUserConfig userConfig);
            userConfig.ReqTicketFieldVisibility = new TicketFieldVisibilityConfig { ShowRequester = true }.ToConfigValue();

            IRenderedComponent<TicketOverviewList> list = RenderList(context, CreateHandler(apiConnection, userConfig));

            list.WaitForAssertion(() => Assert.That(list.FindAll("td"), Is.Not.Empty));
            Assert.Multiple(() =>
            {
                Assert.That(list.FindAll("img"), Is.Empty);
                Assert.That(list.Markup, Does.Not.Contain("<img src=x"));
                Assert.That(list.FindAll("td").Count(cell => cell.TextContent.Contains(kPayload)), Is.EqualTo(2));
            });
        }

        [Test]
        public async Task TicketOverviewList_LoadingFailure_IsReported()
        {
            List<string> messages = [];
            WfDbAccessTicketPagesTest.TicketPageApiConnection apiConnection = new([]);
            await using BunitContext context = CreateContext(Roles.Admin, out UiRequestCoverageTest.RequestCoverageUserConfig userConfig);
            WfHandler handler = CreateHandler(apiConnection, userConfig);
            // without a master state matrix the overview does not know which tickets are closed
            handler.MasterStateMatrix = null!;

            IRenderedComponent<TicketOverviewList> list = context.Render<TicketOverviewList>(parameters => parameters
                .AddCascadingValue<Action<Exception?, string, string, bool>>((_, title, _, _) => messages.Add(title))
                .Add(p => p.WfHandler, handler)
                .Add(p => p.States, new WfStateDict()));

            list.WaitForAssertion(() => Assert.That(messages, Is.EqualTo((List<string>)["fetch_requests"])));
            Assert.That(apiConnection.PageQueries, Is.Empty);
        }

        [Test]
        public async Task TicketOverviewList_ResetReinitializesTheParentAndReloads()
        {
            WfDbAccessTicketPagesTest.TicketPageApiConnection apiConnection = new(WfDbAccessTicketPagesTest.CreateTickets(3));
            await using BunitContext context = CreateContext(Roles.Admin, out UiRequestCoverageTest.RequestCoverageUserConfig userConfig);
            int resets = 0;
            IRenderedComponent<TicketOverviewList> list = context.Render<TicketOverviewList>(parameters => parameters
                .Add(p => p.WfHandler, CreateHandler(apiConnection, userConfig))
                .Add(p => p.States, new WfStateDict())
                .Add(p => p.ResetParent, () =>
                {
                    resets++;
                    return Task.CompletedTask;
                }));
            list.WaitForAssertion(() => Assert.That(apiConnection.PageQueries, Has.Count.EqualTo(1)));

            MethodInfo reset = typeof(TicketOverviewList).GetMethod("Reset", BindingFlags.NonPublic | BindingFlags.Instance)!;
            await list.InvokeAsync(() => (Task)reset.Invoke(list.Instance, null)!);

            list.WaitForAssertion(() => Assert.That(apiConnection.PageQueries, Has.Count.EqualTo(2)));
            Assert.That(resets, Is.EqualTo(1));
        }

        private static BunitContext CreateContext(string role, out UiRequestCoverageTest.RequestCoverageUserConfig userConfig)
        {
            BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            userConfig = UiRequestCoverageTest.CreateUserConfig(role);
            context.Services.AddSingleton<UserConfig>(userConfig);
            context.ComponentFactories.AddStub<DisplayTicket>();
            return context;
        }

        private static IRenderedComponent<TicketOverviewList> RenderList(BunitContext context, WfHandler handler)
        {
            return context.Render<TicketOverviewList>(parameters => parameters
                .Add(p => p.WfHandler, handler)
                .Add(p => p.States, new WfStateDict()));
        }

        private static WfHandler CreateHandler(WfDbAccessTicketPagesTest.TicketPageApiConnection apiConnection, UiRequestCoverageTest.RequestCoverageUserConfig userConfig)
        {
            ClaimsPrincipal user = new(new ClaimsIdentity(userConfig.User.Roles.Select(role => new Claim(ClaimTypes.Role, role)), "Test"));
            WfHandler handler = new(DefaultInit.DoNothing, userConfig, user, apiConnection, new MiddlewareClient("http://localhost/"), WorkflowPhases.request)
            {
                RestrictToResponsibleRequests = true,
                ReadOnlyMode = true,
                MasterStateMatrix = new StateMatrix { MinTicketCompleted = kClosedFromState }
            };
            bool asAdmin = userConfig.User.Roles.Contains(Roles.Admin) || userConfig.User.Roles.Contains(Roles.Auditor);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConnection, new ActionHandler(apiConnection, handler), asAdmin, WorkflowPhases.request);
            typeof(WfHandler).GetField("dbAcc", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(handler, dbAccess);
            handler.InitDone = true;
            return handler;
        }
    }
}
