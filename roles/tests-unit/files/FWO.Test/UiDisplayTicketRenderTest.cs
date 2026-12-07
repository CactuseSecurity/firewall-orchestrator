using Bunit;
using Bunit.TestDoubles;
using FWO.Api.Client;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Workflow;
using FWO.Middleware.Client;
using FWO.Services;
using FWO.Services.EventMediator;
using FWO.Services.EventMediator.Interfaces;
using FWO.Services.Workflow;
using FWO.Ui.Pages.Request;
using FWO.Ui.Services;
using FWO.Ui.Shared;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using System.Reflection;
using System.Security.Claims;

namespace FWO.Test;

/// <summary>
/// Renders the ticket dialog in the phases and display modes: which task view it hosts, which header fields may be edited
/// and which footer buttons are offered, and uses these buttons. The task views and popups it hosts are stubbed.
/// </summary>
[TestFixture]
internal sealed class UiDisplayTicketRenderTest
{
    private const int kStateInPhase = 2;
    private const int kNextState = 3;

    /// <summary>Returns empty reads; updates return an empty result.</summary>
    private sealed class TicketApiConnection : SimulatedApiConnection
    {
        public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null,
            QueryChunkingOptions? chunkingOptions = null)
        {
            Type type = typeof(QueryResponseType);
            object? response = type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>)
                ? Activator.CreateInstance(type)
                : type.GetConstructor(Type.EmptyTypes) != null ? Activator.CreateInstance(type) : null;
            return Task.FromResult((QueryResponseType)response!);
        }
    }

    private static UiRequestCoverageTest.RequestCoverageUserConfig CreateUserConfig(string role)
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = UiRequestCoverageTest.CreateUserConfig(role);
        userConfig.ModIconify = false;
        return userConfig;
    }

    private static BunitContext CreateContext(UserConfig userConfig, string role)
    {
        BunitContext context = new();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        BunitAuthorizationContext authorization = context.AddAuthorization();
        authorization.SetAuthorized("current");
        authorization.SetRoles(role);
        context.Services.AddLocalization();
        context.Services.AddSingleton(userConfig);
        context.Services.AddSingleton<ApiConnection>(new TicketApiConnection());
        context.Services.AddSingleton(new MiddlewareClient("http://localhost/"));
        context.Services.AddScoped<DomEventService>();
        context.Services.AddSingleton<IEventMediator>(new EventMediator());
        context.ComponentFactories.AddStub<ApprovalTaskDetailsView>();
        context.ComponentFactories.AddStub<PlanningDetailsView>();
        context.ComponentFactories.AddStub<DisplayReqTaskTable>();
        context.ComponentFactories.AddStub<DisplayImplTaskTable>();
        context.ComponentFactories.AddStub<PromoteObject>();
        context.ComponentFactories.AddStub<CommentObject>();
        context.ComponentFactories.AddStub<ConfiguredTaskActions>();
        return context;
    }

    /// <summary>
    /// A handler editing a ticket of the phase; the ticket may be promoted by the ticket from <see cref="kStateInPhase"/> to
    /// <see cref="kNextState"/>.
    /// </summary>
    private static WfHandler CreateHandler(UiRequestCoverageTest.RequestCoverageUserConfig userConfig, WorkflowPhases phase,
        bool edit = true, params WfReqTask[] tasks)
    {
        return CreateHandler(userConfig, phase, new MiddlewareClient("http://localhost/"), edit, tasks);
    }

    /// <param name="middlewareClient">The middleware client the actions are delegated to; null to perform them in the UI.</param>
    private static WfHandler CreateHandler(UiRequestCoverageTest.RequestCoverageUserConfig userConfig, WorkflowPhases phase,
        MiddlewareClient? middlewareClient, bool edit = true, params WfReqTask[] tasks)
    {
        WfHandler handler = new(DefaultInit.DoNothing, userConfig, new ClaimsPrincipal(), new TicketApiConnection(),
            middlewareClient!, phase);
        handler.MasterStateMatrix.LowestInputState = 0;
        handler.MasterStateMatrix.LowestStartedState = 1;
        handler.MasterStateMatrix.LowestEndState = 10;
        handler.MasterStateMatrix.PromotionMode = PromotionMode.Ticket;
        handler.MasterStateMatrix.Matrix = new() { [kStateInPhase] = [kStateInPhase, kNextState] };
        handler.ActTicket = new WfTicket { Id = 7, Title = "ticket", StateId = kStateInPhase, Editable = true, Tasks = [.. tasks] };
        handler.TicketList = [handler.ActTicket];
        handler.SetTicketOpt(edit ? ObjAction.edit : ObjAction.display);
        return handler;
    }

    private static IRenderedComponent<DisplayTicket> RenderTicket(BunitContext context, WfHandler handler, WorkflowPhases phase,
        bool openTaskDetails = false, List<string>? messages = null, Func<Task>? resetParent = null)
    {
        Action<Exception?, string, string, bool> displayMessage = (_, title, _, _) => messages?.Add(title);
        return context.Render<CascadingValue<Action<Exception?, string, string, bool>>>(parameters => parameters
            .Add(parameter => parameter.Value, displayMessage)
            .AddChildContent<DisplayTicket>(dialog => dialog
                .Add(parameter => parameter.Phase, phase)
                .Add(parameter => parameter.States, new WfStateDict())
                .Add(parameter => parameter.WfHandler, handler)
                .Add(parameter => parameter.OpenApprovalTaskDetails, openTaskDetails)
                .Add(parameter => parameter.ResetParent, resetParent ?? (() => Task.CompletedTask))))
            .FindComponent<DisplayTicket>();
    }

    private static List<AngleSharp.Dom.IElement> Buttons(IRenderedComponent<DisplayTicket> dialog, UserConfig userConfig, string key) =>
        [.. dialog.FindAll("button").Where(button => button.TextContent.Trim() == userConfig.GetText(key))];

    private static T Invoke<T>(DisplayTicket dialog, string methodName) =>
        (T)typeof(DisplayTicket).GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(dialog, null)!;

    [Test]
    public async Task RequestPhase_RequesterEditsThePriorityAndSavesATicketWithoutTasks()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Requester);
        await using BunitContext context = CreateContext(userConfig, Roles.Requester);
        WfHandler handler = CreateHandler(userConfig, WorkflowPhases.request);
        handler.PrioList = [new WfPriority { NumPrio = 1, Name = "high" }, new WfPriority { NumPrio = 2, Name = "low" }];
        handler.ActTicket.Priority = 1;
        int resets = 0;
        IRenderedComponent<DisplayTicket> dialog = RenderTicket(context, handler, WorkflowPhases.request, resetParent: () => { resets++; return Task.CompletedTask; });

        bool priorityEditable = dialog.FindComponents<Dropdown<WfPriority>>().Count == 1;
        AngleSharp.Dom.IElement save = Buttons(dialog, userConfig, "save_promote").Single();
        bool saveEnabled = !save.HasAttribute("disabled");
        await save.ClickAsync(new());

        Assert.Multiple(() =>
        {
            Assert.That(priorityEditable, Is.True);
            Assert.That(dialog.Markup, Does.Contain("high"));
            Assert.That(saveEnabled, Is.True);
            Assert.That(handler.ActTicket.Priority, Is.EqualTo(1));
            Assert.That(resets, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task RequestPhase_CancellingANewTicketWithTasksAsksForConfirmation()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Requester);
        await using BunitContext context = CreateContext(userConfig, Roles.Requester);
        WfHandler handler = CreateHandler(userConfig, WorkflowPhases.request, true, new WfReqTask { Id = 0, Title = "task" });
        handler.ActTicket.Id = 0;
        int resets = 0;
        IRenderedComponent<DisplayTicket> dialog = RenderTicket(context, handler, WorkflowPhases.request, resetParent: () => { resets++; return Task.CompletedTask; });

        await Buttons(dialog, userConfig, "cancel").Single().ClickAsync(new());
        string confirmation = dialog.Markup;
        await Buttons(dialog, userConfig, "back_to_ticket").Single().ClickAsync(new());
        bool backToTicket = !UiRequestWorkflowTest.GetMember<bool>(dialog.Instance, "ConfirmCancelMode") && resets == 0;
        await Buttons(dialog, userConfig, "cancel").Single().ClickAsync(new());
        // the ok button of the confirmation comes after the one of the ticket
        await Buttons(dialog, userConfig, "ok").Last().ClickAsync(new());

        Assert.Multiple(() =>
        {
            Assert.That(confirmation, Does.Contain(userConfig.GetText("U8003")));
            Assert.That(backToTicket, Is.True);
            Assert.That(UiRequestWorkflowTest.GetMember<bool>(dialog.Instance, "ConfirmCancelMode"), Is.False);
            Assert.That(resets, Is.EqualTo(1));
        });
    }

    [TestCase(Roles.Approver, false)]
    [TestCase(Roles.Auditor, true)]
    public async Task ApprovalTaskView_OffersTheTicketPromotionToWorkflowUsers(string role, bool disabled)
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(role);
        userConfig.ReqApprovalEditMode = ApprovalEditMode.AccessTaskView;
        await using BunitContext context = CreateContext(userConfig, role);
        WfHandler handler = CreateHandler(userConfig, WorkflowPhases.approval);
        handler.PrioList = [new WfPriority { NumPrio = 1, Name = "high" }];
        IRenderedComponent<DisplayTicket> dialog = RenderTicket(context, handler, WorkflowPhases.approval, openTaskDetails: true);

        AngleSharp.Dom.IElement promote = Buttons(dialog, userConfig, "change_state").Single();
        bool promoteDisabled = promote.HasAttribute("disabled");
        if (!disabled)
        {
            await promote.ClickAsync(new());
        }

        Assert.Multiple(() =>
        {
            Assert.That(dialog.FindComponent<Stub<ApprovalTaskDetailsView>>().Instance.Parameters.Get(view => view.Display), Is.True);
            Assert.That(dialog.FindComponent<Stub<DisplayReqTaskTable>>().Instance.Parameters.Get(table => table.ReadOnlyDisplay), Is.True);
            // the task view edits the fields, the header stays read-only
            Assert.That(dialog.FindComponents<Dropdown<WfPriority>>(), Is.Empty);
            Assert.That(promoteDisabled, Is.EqualTo(disabled));
            Assert.That(handler.DisplayPromoteTicketMode, Is.EqualTo(!disabled));
            Assert.That(Buttons(dialog, userConfig, "cancel"), Has.Count.EqualTo(1));
        });
    }

    [TestCase(Roles.Approver, false)]
    [TestCase(Roles.Requester, true)]
    public async Task ClassicApproval_ApproverSavesTheTicketFieldsAllowedToApprovers(string role, bool disabled)
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(role);
        userConfig.ReqAllowedChangesByApprover = $"{{\"TicketFields\":[\"{WorkflowEditableFieldKeys.Priority}\"]}}";
        await using BunitContext context = CreateContext(userConfig, role);
        WfHandler handler = CreateHandler(userConfig, WorkflowPhases.approval);
        handler.PrioList = [new WfPriority { NumPrio = 1, Name = "high" }];
        int resets = 0;
        IRenderedComponent<DisplayTicket> dialog = RenderTicket(context, handler, WorkflowPhases.approval, resetParent: () => { resets++; return Task.CompletedTask; });

        bool priorityEditable = dialog.FindComponents<Dropdown<WfPriority>>().Count == 1;
        bool reasonReadOnly = dialog.Find("textarea").HasAttribute("readonly");
        AngleSharp.Dom.IElement save = Buttons(dialog, userConfig, "save_promote").Single();
        bool saveDisabled = save.HasAttribute("disabled");
        if (!disabled)
        {
            await save.ClickAsync(new());
        }

        Assert.Multiple(() =>
        {
            Assert.That(priorityEditable, Is.True);
            Assert.That(reasonReadOnly, Is.True);
            Assert.That(saveDisabled, Is.EqualTo(disabled));
            Assert.That(Buttons(dialog, userConfig, "change_state"), Is.Empty);
            Assert.That(resets, Is.EqualTo(disabled ? 0 : 1));
        });
    }

    [Test]
    public async Task ClassicApproval_ApproverPromotesTheTicketWithoutAllowedTicketFields()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Approver);
        await using BunitContext context = CreateContext(userConfig, Roles.Approver);
        WfHandler handler = CreateHandler(userConfig, WorkflowPhases.approval);
        handler.PrioList = [new WfPriority { NumPrio = 1, Name = "high" }];

        IRenderedComponent<DisplayTicket> dialog = RenderTicket(context, handler, WorkflowPhases.approval);

        Assert.Multiple(() =>
        {
            Assert.That(dialog.FindComponents<Dropdown<WfPriority>>(), Is.Empty);
            Assert.That(dialog.Find("textarea").HasAttribute("readonly"), Is.True);
            Assert.That(Buttons(dialog, userConfig, "save_promote"), Is.Empty);
            Assert.That(Buttons(dialog, userConfig, "change_state").Single().HasAttribute("disabled"), Is.False);
        });
    }

    [TestCase(WorkflowPhases.planning, Roles.Planner, true)]
    [TestCase(WorkflowPhases.implementation, Roles.Implementer, false)]
    [TestCase(WorkflowPhases.review, Roles.Reviewer, false)]
    public async Task LaterPhases_OnlyPromoteAndCommentTheTicket(WorkflowPhases phase, string role, bool commentInTicket)
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(role);
        userConfig.ReqTicketFieldVisibility = "{\"comments\":true}";
        await using BunitContext context = CreateContext(userConfig, role);
        WfHandler handler = CreateHandler(userConfig, phase);
        handler.PrioList = [new WfPriority { NumPrio = 1, Name = "high" }];
        IRenderedComponent<DisplayTicket> dialog = RenderTicket(context, handler, phase);

        bool titleReadOnly = dialog.Find("#ticketTitle").HasAttribute("readonly");
        bool deadlineReadOnly = dialog.FindAll("input[type=date]").Count == 0;
        AngleSharp.Dom.IElement promote = Buttons(dialog, userConfig, "change_state").Single();
        bool promoteEnabled = !promote.HasAttribute("disabled");
        await promote.ClickAsync(new());

        Assert.Multiple(() =>
        {
            Assert.That(titleReadOnly, Is.True);
            Assert.That(dialog.FindComponents<Dropdown<WfPriority>>(), Is.Empty);
            Assert.That(deadlineReadOnly, Is.True);
            Assert.That(dialog.Find("textarea").HasAttribute("readonly"), Is.True);
            Assert.That(Buttons(dialog, userConfig, "save_promote"), Is.Empty);
            Assert.That(promoteEnabled, Is.True);
            Assert.That(handler.DisplayPromoteTicketMode, Is.True);
            Assert.That(Buttons(dialog, userConfig, "add_comment"), Has.Count.EqualTo(commentInTicket ? 1 : 0));
        });
    }

    [Test]
    public async Task PlanningPhase_HostsThePlanningView()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Planner);
        userConfig.ReqPlannerEditMode = PlannerEditMode.ListView;
        userConfig.ReqPlannerListWithRequestTasks = false;
        await using BunitContext context = CreateContext(userConfig, Roles.Planner);
        WfHandler handler = CreateHandler(userConfig, WorkflowPhases.planning);

        IRenderedComponent<DisplayTicket> dialog = RenderTicket(context, handler, WorkflowPhases.planning, openTaskDetails: true);
        IRenderedComponent<Stub<PlanningDetailsView>> view = dialog.FindComponent<Stub<PlanningDetailsView>>();

        Assert.Multiple(() =>
        {
            Assert.That(view.Instance.Parameters.Get(planning => planning.ListView), Is.True);
            Assert.That(view.Instance.Parameters.Get(planning => planning.Phase), Is.EqualTo(WorkflowPhases.planning));
            Assert.That(view.Instance.Parameters.Get(planning => planning.ListStartsWithRequestTasks), Is.False);
            Assert.That(dialog.FindComponents<Stub<DisplayReqTaskTable>>(), Is.Empty);
        });
    }

    [TestCase(WorkflowPhases.implementation, true)]
    [TestCase(WorkflowPhases.implementation, false)]
    [TestCase(WorkflowPhases.review, true)]
    [TestCase(WorkflowPhases.review, false)]
    public async Task ImplementationAndReview_StartTheListWithTheTasksConfiguredForThePhase(WorkflowPhases phase, bool withRequestTasks)
    {
        string role = phase == WorkflowPhases.review ? Roles.Reviewer : Roles.Implementer;
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(role);
        userConfig.ReqImplementerEditMode = ImplementerEditMode.ListView;
        userConfig.ReqReviewerEditMode = ReviewerEditMode.ListView;
        // the setting of the other phase must not count
        userConfig.ReqImplementerListWithRequestTasks = phase == WorkflowPhases.implementation ? withRequestTasks : !withRequestTasks;
        userConfig.ReqReviewerListWithRequestTasks = phase == WorkflowPhases.review ? withRequestTasks : !withRequestTasks;
        await using BunitContext context = CreateContext(userConfig, role);
        WfHandler handler = CreateHandler(userConfig, phase);

        IRenderedComponent<DisplayTicket> dialog = RenderTicket(context, handler, phase);

        Assert.That(dialog.FindComponent<Stub<PlanningDetailsView>>().Instance.Parameters.Get(view => view.ListStartsWithRequestTasks),
            Is.EqualTo(withRequestTasks));
    }

    [TestCase(ImplementerEditMode.Classic)]
    [TestCase(ImplementerEditMode.CardView)]
    public async Task ImplementationPhase_HostsTheImplementationTaskTableOrTheConfiguredView(ImplementerEditMode mode)
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Implementer);
        userConfig.ReqImplementerEditMode = mode;
        await using BunitContext context = CreateContext(userConfig, Roles.Implementer);
        WfHandler handler = CreateHandler(userConfig, WorkflowPhases.implementation);

        IRenderedComponent<DisplayTicket> dialog = RenderTicket(context, handler, WorkflowPhases.implementation);
        bool classic = mode == ImplementerEditMode.Classic;

        Assert.Multiple(() =>
        {
            Assert.That(dialog.Markup, Does.Contain(userConfig.GetText("implementation_tasks")));
            Assert.That(dialog.FindComponents<Stub<DisplayImplTaskTable>>(), Has.Count.EqualTo(classic ? 1 : 0));
            Assert.That(dialog.FindComponents<Stub<PlanningDetailsView>>().Select(view => view.Instance.Parameters.Get(planning => planning.ReadOnlyContent)),
                classic ? Is.Empty : Is.EqualTo(new List<bool> { true }));
        });
    }

    [Test]
    public async Task ReviewPhase_TellsThePlannerThatTheFourEyesPrincipleForbidsTheReview()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Reviewer);
        userConfig.ReqReviewFourEyes = true;
        await using BunitContext context = CreateContext(userConfig, Roles.Reviewer);
        WfReqTask plannedTask = new() { Id = 11, Title = "task" };
        plannedTask.SetAddInfo(AdditionalInfoKeys.Planner, userConfig.User.Dn);
        WfHandler handler = CreateHandler(userConfig, WorkflowPhases.review, true, plannedTask);
        handler.MasterStateMatrix.PhaseActive[WorkflowPhases.planning] = true;

        IRenderedComponent<DisplayTicket> dialog = RenderTicket(context, handler, WorkflowPhases.review);

        Assert.Multiple(() =>
        {
            Assert.That(dialog.FindAll(".review-four-eyes-hint"), Has.Count.EqualTo(1));
            Assert.That(Buttons(dialog, userConfig, "change_state"), Is.Empty);
        });
    }

    [Test]
    public async Task Dialog_ShowsTheRequesterNameOfTheTicketAndClosesByTheCloseButton()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Requester);
        await using BunitContext context = CreateContext(userConfig, Roles.Requester);
        WfReqTask task = new() { Id = 11, Title = "task" };
        // without a requester in the ticket the one of its tasks is shown
        task.SetAddInfo(AdditionalInfoKeys.RequestorName, "Jane Doe");
        WfHandler handler = CreateHandler(userConfig, WorkflowPhases.request, false, task);
        int resets = 0;
        IRenderedComponent<DisplayTicket> dialog = RenderTicket(context, handler, WorkflowPhases.request, resetParent: () => { resets++; return Task.CompletedTask; });

        string requester = handler.ActTicket.RequesterDisplayName;
        string markup = dialog.Markup;
        await dialog.Find("button.popup-close").ClickAsync(new());

        Assert.Multiple(() =>
        {
            Assert.That(requester, Is.EqualTo("Jane Doe"));
            Assert.That(markup, Does.Contain("Jane Doe"));
            Assert.That(resets, Is.EqualTo(1));
        });
    }

    [TestCase(false, TestName = "Performed in the UI")]
    [TestCase(true, TestName = "Delegation to an unreachable middleware")]
    public async Task Dialog_PerformsTheConfiguredTicketActionsAndReportsFailures(bool delegated)
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Approver);
        await using BunitContext context = CreateContext(userConfig, Roles.Approver);
        // nothing listens on port 1, so the delegation fails at once
        WfHandler handler = CreateHandler(userConfig, WorkflowPhases.approval, delegated ? new MiddlewareClient("http://127.0.0.1:1/") : null);
        handler.ActionHandler = new ActionHandler(new TicketApiConnection(), handler);
        List<string> messages = [];
        IRenderedComponent<DisplayTicket> dialog = RenderTicket(context, handler, WorkflowPhases.approval, messages: messages);
        WfStateAction action = new() { ActionType = StateActionTypes.DoNothing.ToString(), Scope = WfObjectScopes.Ticket.ToString() };

        Func<WfStateAction, Task> perform = dialog.FindComponent<Stub<ConfiguredTaskActions>>().Instance.Parameters.Get(actions => actions.ActionRequested)!;
        await dialog.InvokeAsync(() => perform(action));

        Assert.Multiple(() =>
        {
            Assert.That(messages, delegated ? Is.EqualTo(new List<string> { userConfig.GetText("action") }) : Is.Empty);
            Assert.That(UiRequestWorkflowTest.GetMember<bool>(dialog.Instance, "WorkInProgress"), Is.False);
        });
    }

    [Test]
    public async Task Dialog_ReportsAFailingReset()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Requester);
        await using BunitContext context = CreateContext(userConfig, Roles.Requester);
        WfHandler handler = CreateHandler(userConfig, WorkflowPhases.request);
        handler.PrioList = null!;
        List<string> messages = [];

        RenderTicket(context, handler, WorkflowPhases.request, messages: messages);

        Assert.That(messages, Does.Contain(userConfig.GetText("init_environment")));
    }

    [Test]
    public async Task CheckPromoteTicket_RefusesWithoutTicketPromotionOrOutsideTheStartedStates()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Approver);
        await using BunitContext context = CreateContext(userConfig, Roles.Approver);
        WfHandler handler = CreateHandler(userConfig, WorkflowPhases.approval);
        IRenderedComponent<DisplayTicket> dialog = RenderTicket(context, handler, WorkflowPhases.approval);

        bool promotable = Invoke<bool>(dialog.Instance, "CheckPromoteTicket");
        handler.MasterStateMatrix.PromotionMode = PromotionMode.Task;
        bool withTaskPromotion = Invoke<bool>(dialog.Instance, "CheckPromoteTicket");
        handler.MasterStateMatrix.PromotionMode = PromotionMode.Ticket;
        handler.ActTicket.StateId = 0;
        bool notStarted = Invoke<bool>(dialog.Instance, "CheckPromoteTicket");

        Assert.Multiple(() =>
        {
            Assert.That(promotable, Is.True);
            Assert.That(withTaskPromotion, Is.False);
            Assert.That(notStarted, Is.False);
        });
    }
}
