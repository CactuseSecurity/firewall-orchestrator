using Bunit;
using Bunit.TestDoubles;
using FWO.Api.Client;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Workflow;
using FWO.Middleware.Client;
using FWO.Services.Workflow;
using FWO.Ui.Pages.Request;
using FWO.Ui.Services;
using FWO.Ui.Shared;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace FWO.Test;

/// <summary>
/// Renders the implementation, review, ticket and ticket overview pages with their real initialization against a simulated
/// api; the tables and dialogs they host are stubbed, so the tests see which of them a page shows and with which parameters.
/// </summary>
/// <remarks>Not parallelizable, as the pages create their state matrices with the static <see cref="GlobalStateMatrix.Factory"/>.</remarks>
[TestFixture]
[NonParallelizable]
internal sealed class UiRequestPagesRenderTest
{
    private const long kTicketId = 7;
    private const int kStateInPhase = 5;
    private const int kLowestEndState = 100;
    private const int kOtherHandlerId = 99;

    private Func<GlobalStateMatrix> originalFactory = GlobalStateMatrix.Factory;

    [SetUp]
    public void SetUp()
    {
        originalFactory = GlobalStateMatrix.Factory;
        GlobalStateMatrix.Factory = () => new PageGlobalStateMatrix();
    }

    [TearDown]
    public void TearDown()
    {
        GlobalStateMatrix.Factory = originalFactory;
    }

    /// <summary>All phases are active with the same states, so a ticket in state <see cref="kStateInPhase"/> is open in each.</summary>
    private sealed class PageGlobalStateMatrix : GlobalStateMatrix
    {
        public override Task Init(ApiConnection apiConnection, WfTaskType taskType = WfTaskType.master)
        {
            GlobalMatrix = Enum.GetValues<WorkflowPhases>().ToDictionary(phase => phase, _ => new StateMatrix
            {
                Active = true,
                LowestInputState = 0,
                LowestStartedState = 1,
                LowestEndState = kLowestEndState,
                Matrix = []
            });
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// Returns the ticket for ticket queries and empty results for all other reads; writes return an empty result object.
    /// </summary>
    private sealed class PageApiConnection(WfTicket? ticket = null, bool failing = false) : SimulatedApiConnection
    {
        public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null,
            QueryChunkingOptions? chunkingOptions = null)
        {
            if (failing)
            {
                throw new InvalidOperationException("api not available");
            }
            Type type = typeof(QueryResponseType);
            if (type == typeof(WfTicket))
            {
                return Task.FromResult((QueryResponseType)(object)(ticket ?? new WfTicket()));
            }
            if (type == typeof(List<WfTicket>))
            {
                return Task.FromResult((QueryResponseType)(object)(ticket == null ? new List<WfTicket>() : [ticket]));
            }
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>))
            {
                return Task.FromResult((QueryResponseType)Activator.CreateInstance(type)!);
            }
            if (type == typeof(ReturnId))
            {
                // an update returns the id of the updated object
                long id = Convert.ToInt64(variables?.GetType().GetProperty("id")?.GetValue(variables) ?? 0L);
                return Task.FromResult((QueryResponseType)(object)new ReturnId { UpdatedId = (int)id, UpdatedIdLong = id });
            }
            return Task.FromResult(type.GetConstructor(Type.EmptyTypes) != null ? (QueryResponseType)Activator.CreateInstance(type)! : default!);
        }
    }

    /// <summary>A ticket of the phase with an access task and its implementation task, handled by another user.</summary>
    private static WfTicket CreateTicket()
    {
        string taskType = WfTaskType.access.ToString();
        WfImplTask implementationTask = new()
        {
            Id = 21,
            ReqTaskId = 11,
            TicketId = kTicketId,
            TaskNumber = 1,
            Title = "impl access",
            StateId = kStateInPhase,
            TaskType = taskType,
            CurrentHandler = new UiUser { DbId = kOtherHandlerId }
        };
        WfReqTask requestTask = new()
        {
            Id = 11,
            TicketId = kTicketId,
            TaskNumber = 1,
            Title = "access",
            StateId = kStateInPhase,
            TaskType = taskType,
            ImplementationTasks = [implementationTask]
        };
        return new WfTicket { Id = kTicketId, Title = "ticket", StateId = kStateInPhase, Tasks = [requestTask] };
    }

    private static BunitContext CreateContext(UiRequestCoverageTest.RequestCoverageUserConfig userConfig, ApiConnection apiConnection)
    {
        BunitContext context = new();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        BunitAuthorizationContext authorization = context.AddAuthorization();
        authorization.SetAuthorized("tester");
        authorization.SetRoles([.. userConfig.User.Roles]);
        context.Services.AddSingleton<UserConfig>(userConfig);
        context.Services.AddSingleton(apiConnection);
        context.Services.AddSingleton(new MiddlewareClient("http://localhost/"));
        context.ComponentFactories.AddStub<ImplOptSelection>();
        context.ComponentFactories.AddStub<DisplayTicketTable>();
        context.ComponentFactories.AddStub<TicketOverviewList>();
        context.ComponentFactories.AddStub<DisplayImplTaskTable>();
        context.ComponentFactories.AddStub<DisplayTicket>();
        context.ComponentFactories.AddStub<Loading>();
        return context;
    }

    private static UiRequestCoverageTest.RequestCoverageUserConfig CreateUserConfig(string role)
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = UiRequestCoverageTest.CreateUserConfig(role);
        userConfig.ReqPriorities = "[]";
        return userConfig;
    }

    /// <summary>Renders a page inside a cascading message handler collecting the error messages.</summary>
    /// <param name="configure">Sets the parameters of the page, e.g. the ticket id of a direct link.</param>
    private static IRenderedComponent<TPage> RenderPage<TPage>(BunitContext context, List<string> messages,
        Action<ComponentParameterCollectionBuilder<TPage>>? configure = null)
        where TPage : IComponent
    {
        Action<Exception?, string, string, bool> displayMessage = (_, title, _, _) => messages.Add(title);
        IRenderedComponent<CascadingValue<Action<Exception?, string, string, bool>>> host =
            context.Render<CascadingValue<Action<Exception?, string, string, bool>>>(parameters => parameters
                .Add(parameter => parameter.Value, displayMessage)
                .AddChildContent(configure ?? (_ => { })));
        return host.FindComponent<TPage>();
    }

    private static WfHandler Handler(IComponent page) => UiRequestWorkflowTest.GetMember<WfHandler>(page, "wfHandler");

    private static async Task ShowView<TPage>(IRenderedComponent<TPage> page, ImplTaskPageView view) where TPage : IComponent
    {
        await page.InvokeAsync(() => UiRequestCoverageTest.InvokePrivateTask(typeof(TPage), page.Instance, "SelectView", view));
    }

    private static Task InvokeOnPage<TPage>(IRenderedComponent<TPage> page, string methodName, params object[] args) where TPage : IComponent
    {
        return page.InvokeAsync(() => UiRequestCoverageTest.InvokePrivateTask(typeof(TPage), page.Instance, methodName, args));
    }

    // implementation page

    [TestCase(ImplementerEditMode.Classic)]
    [TestCase(ImplementerEditMode.CardView)]
    public async Task RequestImplementations_ShowsTheTicketsAndTheImplementationTasksInTheConfiguredView(ImplementerEditMode mode)
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Implementer);
        userConfig.ReqImplementerEditMode = mode;
        List<string> messages = [];
        await using BunitContext context = CreateContext(userConfig, new PageApiConnection(CreateTicket()));

        IRenderedComponent<RequestImplementations> page = RenderPage<RequestImplementations>(context, messages);
        await ShowView(page, ImplTaskPageView.Tickets);
        bool ticketsShown = page.FindComponents<Stub<DisplayTicketTable>>().Count == 1;
        await ShowView(page, ImplTaskPageView.ImplementationTasks);
        IRenderedComponent<Stub<DisplayImplTaskTable>> taskTable = page.FindComponent<Stub<DisplayImplTaskTable>>();

        Assert.Multiple(() =>
        {
            Assert.That(messages, Is.Empty);
            Assert.That(page.Markup, Does.Contain("<h3>implementations</h3>"));
            Assert.That(page.FindComponents<Stub<ImplOptSelection>>(), Has.Count.EqualTo(1));
            Assert.That(ticketsShown, Is.True);
            Assert.That(page.FindComponents<Stub<DisplayTicketTable>>(), Is.Empty);
            Assert.That(taskTable.Instance.Parameters.Get(table => table.ContinueImplPhaseInView), mode == ImplementerEditMode.Classic ? Is.Null : Is.Not.Null);
            Assert.That(page.FindComponents<Stub<DisplayTicket>>(), Has.Count.EqualTo(mode == ImplementerEditMode.Classic ? 0 : 1));
        });
    }

    [Test]
    public async Task RequestImplementations_ShowsTheLoadingIndicatorIfTheInitializationFails()
    {
        List<string> messages = [];
        await using BunitContext context = CreateContext(CreateUserConfig(Roles.Implementer), new PageApiConnection(failing: true));

        IRenderedComponent<RequestImplementations> page = RenderPage<RequestImplementations>(context, messages);

        Assert.Multiple(() =>
        {
            Assert.That(page.FindComponents<Stub<Loading>>(), Has.Count.EqualTo(1));
            Assert.That(page.FindComponents<Stub<ImplOptSelection>>(), Is.Empty);
            Assert.That(messages, Is.Not.Empty);
        });
    }

    [Test]
    public async Task RequestImplementations_OpensTheTicketOfADirectLinkInTheImplementationView()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Implementer);
        userConfig.ReqImplementerEditMode = ImplementerEditMode.ListView;
        List<string> messages = [];
        await using BunitContext context = CreateContext(userConfig, new PageApiConnection(CreateTicket()));

        IRenderedComponent<RequestImplementations> page = RenderPage<RequestImplementations>(context, messages, page => page.Add(p => p.TicketId, kTicketId.ToString()));
        WfHandler handler = Handler(page.Instance);

        Assert.Multiple(() =>
        {
            Assert.That(messages, Is.Empty);
            Assert.That(UiRequestWorkflowTest.GetMember<bool>(page.Instance, "openImplementationView"), Is.True);
            Assert.That(handler.EditTicketMode, Is.True);
            Assert.That(handler.DisplayImplTaskMode, Is.False);
            Assert.That(handler.ActImplTask.CurrentHandler?.DbId, Is.EqualTo(userConfig.User.DbId));
        });
    }

    [TestCase(Roles.Admin, false)]
    [TestCase(Roles.Implementer, true)]
    public async Task RequestImplementations_OpensTheFirstImplementationTaskOfADirectLinkInTheClassicDialog(string role, bool takesOver)
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(role);
        List<string> messages = [];
        await using BunitContext context = CreateContext(userConfig, new PageApiConnection(CreateTicket()));

        IRenderedComponent<RequestImplementations> page = RenderPage<RequestImplementations>(context, messages, page => page.Add(p => p.TicketId, kTicketId.ToString()));
        WfHandler handler = Handler(page.Instance);

        Assert.Multiple(() =>
        {
            Assert.That(messages, Is.Empty);
            Assert.That(UiRequestWorkflowTest.GetMember<bool>(page.Instance, "openImplementationView"), Is.False);
            Assert.That(handler.DisplayImplTaskMode, Is.True);
            Assert.That(handler.ImplementImplTaskMode, Is.EqualTo(takesOver));
            Assert.That(handler.ActImplTask.CurrentHandler?.DbId, Is.EqualTo(takesOver ? userConfig.User.DbId : kOtherHandlerId));
        });
    }

    [Test]
    public async Task RequestImplementations_StartingATaskOfTheTaskListOpensItsTicketInTheImplementationView()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Implementer);
        userConfig.ReqImplementerEditMode = ImplementerEditMode.CardView;
        WfTicket ticket = CreateTicket();
        List<string> messages = [];
        await using BunitContext context = CreateContext(userConfig, new PageApiConnection(ticket));
        IRenderedComponent<RequestImplementations> page = RenderPage<RequestImplementations>(context, messages);
        await ShowView(page, ImplTaskPageView.ImplementationTasks);

        await InvokeOnPage(page, "StartImplementTask", ticket.Tasks[0].ImplementationTasks[0]);
        WfHandler handler = Handler(page.Instance);

        Assert.Multiple(() =>
        {
            Assert.That(messages, Is.Empty);
            Assert.That(UiRequestWorkflowTest.GetMember<bool>(page.Instance, "openImplementationView"), Is.True);
            Assert.That(handler.EditTicketMode, Is.True);
            Assert.That(handler.DisplayImplTaskMode, Is.False);
            Assert.That(page.FindComponent<Stub<DisplayTicket>>().Instance.Parameters.Get(dialog => dialog.OpenApprovalTaskDetails), Is.True);
        });
    }

    [Test]
    public async Task RequestImplementations_ContinuingATaskOfTheTaskListOpensItsTicketInTheImplementationView()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Implementer);
        userConfig.ReqImplementerEditMode = ImplementerEditMode.ListView;
        WfTicket ticket = CreateTicket();
        List<string> messages = [];
        await using BunitContext context = CreateContext(userConfig, new PageApiConnection(ticket));
        IRenderedComponent<RequestImplementations> page = RenderPage<RequestImplementations>(context, messages);
        await ShowView(page, ImplTaskPageView.ImplementationTasks);

        await InvokeOnPage(page, "ContinueImplementTask", ticket.Tasks[0].ImplementationTasks[0]);

        Assert.Multiple(() =>
        {
            Assert.That(messages, Is.Empty);
            Assert.That(UiRequestWorkflowTest.GetMember<bool>(page.Instance, "openImplementationView"), Is.True);
            Assert.That(Handler(page.Instance).ActImplTask.CurrentHandler?.DbId, Is.EqualTo(userConfig.User.DbId));
        });
    }

    [Test]
    public async Task RequestImplementations_ReportsAFailingContinuation()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Implementer);
        userConfig.ReqImplementerEditMode = ImplementerEditMode.CardView;
        List<string> messages = [];
        await using BunitContext context = CreateContext(userConfig, new PageApiConnection(CreateTicket()));
        IRenderedComponent<RequestImplementations> page = RenderPage<RequestImplementations>(context, messages);
        UiRequestWorkflowTest.SetMember(page.Instance, "wfHandler", null!);

        await InvokeOnPage(page, "ContinueImplementTask", new WfImplTask());

        Assert.That(messages, Is.EqualTo(new List<string> { "start_work" }));
    }

    // review page

    [TestCase(ReviewerEditMode.Classic)]
    [TestCase(ReviewerEditMode.ListView)]
    public async Task RequestReviews_ShowsTheTicketsAndTheImplementationTasksInTheConfiguredView(ReviewerEditMode mode)
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Reviewer);
        userConfig.ReqReviewerEditMode = mode;
        List<string> messages = [];
        await using BunitContext context = CreateContext(userConfig, new PageApiConnection(CreateTicket()));

        IRenderedComponent<RequestReviews> page = RenderPage<RequestReviews>(context, messages);
        await ShowView(page, ImplTaskPageView.Tickets);
        bool ticketsShown = page.FindComponents<Stub<DisplayTicketTable>>().Count == 1;
        await ShowView(page, ImplTaskPageView.ImplementationTasks);
        IRenderedComponent<Stub<DisplayImplTaskTable>> taskTable = page.FindComponent<Stub<DisplayImplTaskTable>>();

        Assert.Multiple(() =>
        {
            Assert.That(messages, Is.Empty);
            Assert.That(page.Markup, Does.Contain("<h3>reviews</h3>"));
            Assert.That(page.FindComponents<Stub<ImplOptSelection>>(), Has.Count.EqualTo(1));
            Assert.That(ticketsShown, Is.True);
            Assert.That(page.FindComponents<Stub<DisplayTicketTable>>(), Is.Empty);
            Assert.That(taskTable.Instance.Parameters.Get(table => table.ContinueImplPhaseInView), mode == ReviewerEditMode.Classic ? Is.Null : Is.Not.Null);
            Assert.That(page.FindComponents<Stub<DisplayTicket>>(), Has.Count.EqualTo(mode == ReviewerEditMode.Classic ? 0 : 1));
        });
    }

    [Test]
    public async Task RequestReviews_ShowsTheLoadingIndicatorIfTheInitializationFails()
    {
        List<string> messages = [];
        await using BunitContext context = CreateContext(CreateUserConfig(Roles.Reviewer), new PageApiConnection(failing: true));

        IRenderedComponent<RequestReviews> page = RenderPage<RequestReviews>(context, messages);

        Assert.Multiple(() =>
        {
            Assert.That(page.FindComponents<Stub<Loading>>(), Has.Count.EqualTo(1));
            Assert.That(messages, Is.Not.Empty);
        });
    }

    [TestCase(false, true)]
    [TestCase(true, false)]
    public async Task RequestReviews_StartingATaskOfTheTaskListOpensItsTicketInTheReviewViewExceptForThePlanner(bool planner, bool expectedEdit)
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Reviewer);
        userConfig.ReqReviewerEditMode = ReviewerEditMode.CardView;
        userConfig.ReqReviewFourEyes = true;
        WfTicket ticket = CreateTicket();
        ticket.Tasks[0].SetAddInfo(AdditionalInfoKeys.Planner, planner ? userConfig.User.Dn : "cn=other");
        List<string> messages = [];
        await using BunitContext context = CreateContext(userConfig, new PageApiConnection(ticket));
        IRenderedComponent<RequestReviews> page = RenderPage<RequestReviews>(context, messages);
        await ShowView(page, ImplTaskPageView.ImplementationTasks);

        await InvokeOnPage(page, "StartReviewTask", ticket.Tasks[0].ImplementationTasks[0]);
        WfHandler handler = Handler(page.Instance);

        Assert.Multiple(() =>
        {
            Assert.That(UiRequestWorkflowTest.GetMember<bool>(page.Instance, "openReviewView"), Is.True);
            Assert.That(handler.DisplayTicketMode, Is.True);
            Assert.That(handler.EditTicketMode, Is.EqualTo(expectedEdit));
            Assert.That(handler.DisplayImplTaskMode, Is.False);
        });
    }

    [Test]
    public async Task RequestReviews_ContinuingATaskOfTheTaskListOpensItsTicketInTheReviewView()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Reviewer);
        userConfig.ReqReviewerEditMode = ReviewerEditMode.ListView;
        WfTicket ticket = CreateTicket();
        List<string> messages = [];
        await using BunitContext context = CreateContext(userConfig, new PageApiConnection(ticket));
        IRenderedComponent<RequestReviews> page = RenderPage<RequestReviews>(context, messages);
        await ShowView(page, ImplTaskPageView.ImplementationTasks);

        await InvokeOnPage(page, "ContinueReviewTask", ticket.Tasks[0].ImplementationTasks[0]);

        Assert.Multiple(() =>
        {
            Assert.That(messages, Is.Empty);
            Assert.That(UiRequestWorkflowTest.GetMember<bool>(page.Instance, "openReviewView"), Is.True);
            Assert.That(Handler(page.Instance).EditTicketMode, Is.True);
        });
    }

    [Test]
    public async Task RequestReviews_ReportsAFailingContinuation()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Reviewer);
        userConfig.ReqReviewerEditMode = ReviewerEditMode.CardView;
        List<string> messages = [];
        await using BunitContext context = CreateContext(userConfig, new PageApiConnection(CreateTicket()));
        IRenderedComponent<RequestReviews> page = RenderPage<RequestReviews>(context, messages);
        UiRequestWorkflowTest.SetMember(page.Instance, "wfHandler", null!);

        await InvokeOnPage(page, "ContinueReviewTask", new WfImplTask());

        Assert.That(messages, Is.EqualTo(new List<string> { "start_work" }));
    }

    [Test]
    public async Task RequestReviews_OpensTheTicketOfADirectLinkInTheReviewView()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Reviewer);
        userConfig.ReqReviewerEditMode = ReviewerEditMode.CardView;
        List<string> messages = [];
        await using BunitContext context = CreateContext(userConfig, new PageApiConnection(CreateTicket()));

        IRenderedComponent<RequestReviews> page = RenderPage<RequestReviews>(context, messages, page => page.Add(p => p.TicketId, kTicketId.ToString()));

        Assert.Multiple(() =>
        {
            Assert.That(messages, Is.Empty);
            Assert.That(UiRequestWorkflowTest.GetMember<bool>(page.Instance, "openReviewView"), Is.True);
            Assert.That(Handler(page.Instance).EditTicketMode, Is.True);
        });
    }

    // ticket page

    [TestCase(Roles.Admin)]
    [TestCase(Roles.Requester)]
    public async Task RequestTickets_ShowsTheTicketTable(string role)
    {
        List<string> messages = [];
        await using BunitContext context = CreateContext(CreateUserConfig(role), new PageApiConnection(CreateTicket()));

        IRenderedComponent<RequestTickets> page = RenderPage<RequestTickets>(context, messages);
        IRenderedComponent<Stub<DisplayTicketTable>> table = page.FindComponent<Stub<DisplayTicketTable>>();

        Assert.Multiple(() =>
        {
            Assert.That(messages, Is.Empty);
            Assert.That(page.Markup, Does.Contain("<h3>create_ticket</h3>"));
            Assert.That(table.Instance.Parameters.Get(ticketTable => ticketTable.Phase), Is.EqualTo(WorkflowPhases.request));
            Assert.That(page.FindComponents<Stub<Loading>>(), Is.Empty);
            // only admins change all tickets, other users those of their apps
            Assert.That(UiRequestWorkflowTest.GetMember<List<int>?>(page.Instance, "OwnerIds"), role == Roles.Admin ? Is.Null : Is.Empty);
        });
    }

    [Test]
    public async Task RequestTickets_ResetReloadsTheTicketsWithTheInitialization()
    {
        List<string> messages = [];
        await using BunitContext context = CreateContext(CreateUserConfig(Roles.Admin), new PageApiConnection(CreateTicket()));
        IRenderedComponent<RequestTickets> page = RenderPage<RequestTickets>(context, messages);
        WfHandler handler = Handler(page.Instance);
        handler.TicketList = [];

        await InvokeOnPage(page, "Reset");

        Assert.Multiple(() =>
        {
            Assert.That(messages, Is.Empty);
            Assert.That(handler.InitDone, Is.True);
            Assert.That(handler.TicketList.ConvertAll(ticket => ticket.Id), Is.EqualTo(new List<long> { kTicketId }));
        });
    }

    [Test]
    public async Task RequestTickets_ShowsTheLoadingIndicatorIfTheInitializationFails()
    {
        List<string> messages = [];
        await using BunitContext context = CreateContext(CreateUserConfig(Roles.Requester), new PageApiConnection(failing: true));

        IRenderedComponent<RequestTickets> page = RenderPage<RequestTickets>(context, messages);

        Assert.Multiple(() =>
        {
            Assert.That(page.FindComponents<Stub<Loading>>(), Has.Count.EqualTo(1));
            Assert.That(page.FindComponents<Stub<DisplayTicketTable>>(), Is.Empty);
            Assert.That(messages, Is.Not.Empty);
        });
    }

    // ticket overview

    [TestCase(Roles.Admin)]
    [TestCase(Roles.Requester)]
    [TestCase(Roles.Auditor)]
    public async Task RequestTicketsOverview_ShowsAllTicketsReadOnly(string role)
    {
        List<string> messages = [];
        await using BunitContext context = CreateContext(CreateUserConfig(role), new PageApiConnection(CreateTicket()));

        IRenderedComponent<RequestTicketsOverview> page = RenderPage<RequestTicketsOverview>(context, messages);
        IRenderedComponent<Stub<TicketOverviewList>> list = page.FindComponent<Stub<TicketOverviewList>>();

        Assert.Multiple(() =>
        {
            Assert.That(messages, Is.Empty);
            Assert.That(page.Markup, Does.Contain("<h3>all_readonly</h3>"));
            Assert.That(list.Instance.Parameters.Get(ticketList => ticketList.WfHandler), Is.SameAs(Handler(page.Instance)));
            Assert.That(page.FindComponents<Stub<DisplayTicketTable>>(), Is.Empty);
            Assert.That(Handler(page.Instance).ReadOnlyMode, Is.True);
            // the overview loads its tickets page by page, never the whole ticket list
            Assert.That(Handler(page.Instance).TicketList, Is.Empty);
            Assert.That(UiRequestWorkflowTest.GetMember<List<int>?>(page.Instance, "OwnerIds"), role == Roles.Admin ? Is.Null : Is.Empty);
        });
    }

    [Test]
    public async Task RequestTicketsOverview_ShowsNothingToUsersWithoutAccess()
    {
        List<string> messages = [];
        await using BunitContext context = CreateContext(CreateUserConfig(Roles.Reviewer), new PageApiConnection(CreateTicket()));

        IRenderedComponent<RequestTicketsOverview> page = RenderPage<RequestTicketsOverview>(context, messages);

        Assert.Multiple(() =>
        {
            Assert.That(messages, Is.Empty);
            Assert.That(page.FindComponents<Stub<TicketOverviewList>>(), Is.Empty);
            Assert.That(page.FindComponents<Stub<Loading>>(), Is.Empty);
            Assert.That(UiRequestWorkflowTest.GetMember<bool>(page.Instance, "InitComplete"), Is.True);
        });
    }

    [Test]
    public async Task RequestTicketsOverview_ShowsTheLoadingIndicatorIfTheInitializationFails()
    {
        List<string> messages = [];
        await using BunitContext context = CreateContext(CreateUserConfig(Roles.Requester), new PageApiConnection(failing: true));

        IRenderedComponent<RequestTicketsOverview> page = RenderPage<RequestTicketsOverview>(context, messages);

        Assert.Multiple(() =>
        {
            Assert.That(page.FindComponents<Stub<Loading>>(), Has.Count.EqualTo(1));
            Assert.That(messages, Is.Not.Empty);
        });
    }
}
