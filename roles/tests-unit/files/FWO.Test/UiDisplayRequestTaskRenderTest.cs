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
using FWO.Ui.Pages.NetworkModelling;
using FWO.Ui.Pages.Request;
using FWO.Ui.Services;
using FWO.Ui.Shared;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using System.Security.Claims;

namespace FWO.Test;

/// <summary>
/// Renders the request task dialog in its edit, add, plan and approve modes and uses its footer buttons: saving, adding,
/// promoting, approving and saving the changes of an approver. The metadata and element editors are rendered, the other
/// tables and popups are stubbed.
/// </summary>
[TestFixture]
internal sealed class UiDisplayRequestTaskRenderTest
{
    private const long kTicketId = 7;
    private const long kReqTaskId = 11;
    private const int kStateInPhase = 1;

    /// <summary>Returns a rule action, a tracking and the ticket; other reads are empty, writes return an empty result.</summary>
    private sealed class TaskApiConnection(WfTicket? ticket = null) : SimulatedApiConnection
    {
        public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null,
            QueryChunkingOptions? chunkingOptions = null)
        {
            Type type = typeof(QueryResponseType);
            object? response = type switch
            {
                _ when type == typeof(List<RuleAction>) => new List<RuleAction> { new() { Id = 1, Name = "accept" } },
                _ when type == typeof(List<Tracking>) => new List<Tracking> { new() { Id = 1, Name = "log" } },
                _ when type == typeof(WfTicket) => ticket ?? new WfTicket(),
                _ when type == typeof(List<WfTicket>) => ticket == null ? new List<WfTicket>() : [ticket],
                _ when type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>) => Activator.CreateInstance(type),
                _ => type.GetConstructor(Type.EmptyTypes) != null ? Activator.CreateInstance(type) : null
            };
            return Task.FromResult((QueryResponseType)response!);
        }
    }

    private static UiRequestCoverageTest.RequestCoverageUserConfig CreateUserConfig(string role)
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = UiRequestCoverageTest.CreateUserConfig(role);
        userConfig.ModIconify = false;
        userConfig.ReqAvailableTaskTypes = "[1,2]";
        return userConfig;
    }

    private static BunitContext CreateContext(UserConfig userConfig, string role, ApiConnection? apiConnection = null)
    {
        BunitContext context = new();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        BunitAuthorizationContext authorization = context.AddAuthorization();
        authorization.SetAuthorized("current");
        authorization.SetRoles(role);
        context.Services.AddLocalization();
        context.Services.AddSingleton(userConfig);
        context.Services.AddSingleton(apiConnection ?? new TaskApiConnection());
        context.Services.AddSingleton(new MiddlewareClient("http://localhost/"));
        context.Services.AddScoped<DomEventService>();
        context.Services.AddSingleton<IEventMediator>(new EventMediator());
        context.ComponentFactories.AddStub<DisplayImplTaskTable>();
        context.ComponentFactories.AddStub<DisplayApprovals>();
        context.ComponentFactories.AddStub<PromoteObject>();
        context.ComponentFactories.AddStub<CommentObject>();
        context.ComponentFactories.AddStub<DisplayPathAnalysis>();
        context.ComponentFactories.AddStub<EditConnPopup>();
        context.ComponentFactories.AddStub<ConfiguredTaskActions>();
        return context;
    }

    /// <summary>A handler showing an owned request task of the given type in the given mode, without middleware.</summary>
    private static WfHandler CreateHandler(UiRequestCoverageTest.RequestCoverageUserConfig userConfig, WorkflowPhases phase,
        WfTaskType taskType, ObjAction mode, ApiConnection? apiConnection = null)
    {
        apiConnection ??= new TaskApiConnection();
        WfHandler handler = new(DefaultInit.DoNothing, userConfig, new ClaimsPrincipal(), apiConnection, null!, phase);
        handler.MasterStateMatrix.PromotionMode = PromotionMode.Task;
        handler.PrioList = [];
        UiRequestCoverageTest.SetMatrix(handler, taskType.ToString(), UiRequestCoverageTest.CreateMatrix(0, 1, 10));
        WfReqTask reqTask = new()
        {
            Id = kReqTaskId,
            TicketId = kTicketId,
            TaskNumber = 1,
            Title = "request",
            TaskType = taskType.ToString(),
            StateId = kStateInPhase,
            RuleAction = 1,
            Tracking = 1,
            Owners = [new FwoOwnerDataHelper { Owner = new FwoOwner { Id = 3, Name = "Application A" } }]
        };
        handler.ActTicket = new WfTicket { Id = kTicketId, Title = "ticket", StateId = kStateInPhase, Editable = true, Tasks = [reqTask] };
        handler.TicketList = [handler.ActTicket];
        handler.SetReqTaskEnv(reqTask);
        handler.SetReqTaskMode(mode);
        return handler;
    }

    private static IRenderedComponent<DisplayRequestTask> RenderTask(BunitContext context, WfHandler handler, WorkflowPhases phase,
        List<string>? messages = null, Func<Task>? resetParent = null)
    {
        Action<Exception?, string, string, bool> displayMessage = (_, title, _, _) => messages?.Add(title);
        return context.Render<CascadingValue<Action<Exception?, string, string, bool>>>(parameters => parameters
            .Add(parameter => parameter.Value, displayMessage)
            .AddChildContent<DisplayRequestTask>(dialog => dialog
                .Add(parameter => parameter.Phase, phase)
                .Add(parameter => parameter.States, new WfStateDict())
                .Add(parameter => parameter.WfHandler, handler)
                .Add(parameter => parameter.ResetParent, resetParent ?? (() => Task.CompletedTask))))
            .FindComponent<DisplayRequestTask>();
    }

    /// <summary>Returns the buttons with the text of the key in the footer of the dialog.</summary>
    private static List<AngleSharp.Dom.IElement> Buttons(IRenderedComponent<DisplayRequestTask> dialog, UserConfig userConfig, string key) =>
        [.. dialog.FindAll(".custom-modal-footer button").Where(button => button.TextContent.Trim() == userConfig.GetText(key))];

    [Test]
    public async Task EditMode_OffersRuleActionAndTrackingOfAnAccessTask()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Requester);
        await using BunitContext context = CreateContext(userConfig, Roles.Requester);
        WfHandler handler = CreateHandler(userConfig, WorkflowPhases.request, WfTaskType.access, ObjAction.edit);

        IRenderedComponent<DisplayRequestTask> dialog = RenderTask(context, handler, WorkflowPhases.request);

        Assert.Multiple(() =>
        {
            Assert.That(dialog.FindComponents<Dropdown<RuleAction>>(), Has.Count.EqualTo(1));
            Assert.That(dialog.FindComponents<Dropdown<Tracking>>(), Has.Count.EqualTo(1));
            Assert.That(dialog.Markup, Does.Contain("accept").And.Contain("log"));
            Assert.That(UiRequestWorkflowTest.GetMember<FwoOwner?>(dialog.Instance, "oldOwner")?.Name, Is.EqualTo("Application A"));
        });
    }

    [Test]
    public async Task EditMode_SavesTheChangedTask()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Requester);
        await using BunitContext context = CreateContext(userConfig, Roles.Requester);
        WfHandler handler = CreateHandler(userConfig, WorkflowPhases.request, WfTaskType.generic, ObjAction.edit);
        handler.ActReqTask.Title = "changed";
        List<string> messages = [];
        int resets = 0;
        IRenderedComponent<DisplayRequestTask> dialog = RenderTask(context, handler, WorkflowPhases.request, messages, () => { resets++; return Task.CompletedTask; });

        await Buttons(dialog, userConfig, "save").Single().ClickAsync(new());

        Assert.Multiple(() =>
        {
            Assert.That(messages, Is.Empty);
            Assert.That(handler.ActTicket.Tasks.Single().Title, Is.EqualTo("changed"));
            Assert.That(resets, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task EditMode_ReportsAShortenedTitle()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Requester);
        await using BunitContext context = CreateContext(userConfig, Roles.Requester);
        WfHandler handler = CreateHandler(userConfig, WorkflowPhases.request, WfTaskType.generic, ObjAction.edit);
        handler.ActReqTask.Title = "request  ";
        List<string> messages = [];
        IRenderedComponent<DisplayRequestTask> dialog = RenderTask(context, handler, WorkflowPhases.request, messages);

        await Buttons(dialog, userConfig, "save").Single().ClickAsync(new());

        Assert.That(messages, Does.Contain(userConfig.GetText("save_task")));
    }

    [Test]
    public async Task AddMode_AddsTheTaskAsNextOfTheTicket()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Requester);
        // a new task gets the last offered type
        userConfig.ReqAvailableTaskTypes = "[1]";
        await using BunitContext context = CreateContext(userConfig, Roles.Requester);
        WfHandler handler = CreateHandler(userConfig, WorkflowPhases.request, WfTaskType.generic, ObjAction.add);
        // the task is added to a new ticket, which is stored with its tasks later
        handler.ActTicket.Id = 0;
        handler.ActReqTask = new WfReqTask { Title = "added", Reason = "needed", TaskType = WfTaskType.generic.ToString() };
        int resets = 0;
        List<string> messages = [];
        IRenderedComponent<DisplayRequestTask> dialog = RenderTask(context, handler, WorkflowPhases.request, messages, () => { resets++; return Task.CompletedTask; });
        // entered in the dialog, which prepares the new task when it opens
        handler.ActReqTask.Title = "added";
        handler.ActReqTask.Reason = "needed";

        await Buttons(dialog, userConfig, "add").Single().ClickAsync(new());

        Assert.Multiple(() =>
        {
            Assert.That(messages, Is.Empty);
            Assert.That(handler.ActTicket.Tasks.Select(task => task.Title), Does.Contain("added"));
            Assert.That(handler.ActReqTask.TaskNumber, Is.EqualTo(2));
            Assert.That(resets, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task AddMode_ReportsAFailingSave()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Requester);
        userConfig.ReqAvailableTaskTypes = "[1]";
        await using BunitContext context = CreateContext(userConfig, Roles.Requester);
        WfHandler handler = CreateHandler(userConfig, WorkflowPhases.request, WfTaskType.generic, ObjAction.add);
        List<string> messages = [];
        IRenderedComponent<DisplayRequestTask> dialog = RenderTask(context, handler, WorkflowPhases.request, messages);
        handler.ActReqTask.Title = "added";
        handler.ActReqTask.Reason = "needed";
        // the approval of the new task takes its deadline from the priorities
        handler.PrioList = null!;

        await Buttons(dialog, userConfig, "add").Single().ClickAsync(new());

        Assert.That(messages, Does.Contain(userConfig.GetText("save_task")));
    }

    [Test]
    public async Task PlanMode_OffersThePlannerThePromotion()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Planner);
        await using BunitContext context = CreateContext(userConfig, Roles.Planner);
        WfHandler handler = CreateHandler(userConfig, WorkflowPhases.planning, WfTaskType.generic, ObjAction.plan);
        IRenderedComponent<DisplayRequestTask> dialog = RenderTask(context, handler, WorkflowPhases.planning);

        await Buttons(dialog, userConfig, "change_state").Single().ClickAsync(new());

        Assert.That(handler.DisplayPromoteReqTaskMode, Is.True);
    }

    [TestCase(Roles.Approver, false)]
    [TestCase(Roles.Planner, true)]
    public async Task ApproveMode_SavesTheAllowedChangesOfTheApprover(string role, bool disabled)
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(role);
        userConfig.ReqApprovalEditMode = ApprovalEditMode.AccessTaskView;
        userConfig.ReqAllowedChangesByApprover = "{\"TaskTypeFields\":{\"generic\":[\"title\"]}}";
        await using BunitContext context = CreateContext(userConfig, role);
        WfHandler handler = CreateHandler(userConfig, WorkflowPhases.approval, WfTaskType.generic, ObjAction.approve);
        int resets = 0;
        IRenderedComponent<DisplayRequestTask> dialog = RenderTask(context, handler, WorkflowPhases.approval, resetParent: () => { resets++; return Task.CompletedTask; });

        AngleSharp.Dom.IElement save = Buttons(dialog, userConfig, "save").Single();
        bool saveDisabled = save.HasAttribute("disabled");
        if (!disabled)
        {
            await save.ClickAsync(new());
        }

        Assert.Multiple(() =>
        {
            Assert.That(saveDisabled, Is.EqualTo(disabled));
            Assert.That(resets, Is.EqualTo(disabled ? 0 : 1));
        });
    }

    [TestCase(Roles.Approver, false)]
    [TestCase(Roles.Planner, true)]
    public async Task ApproveMode_OffersTheApprovalWithoutAllowedChanges(string role, bool disabled)
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(role);
        userConfig.ReqApprovalEditMode = ApprovalEditMode.AccessTaskView;
        await using BunitContext context = CreateContext(userConfig, role);
        WfHandler handler = CreateHandler(userConfig, WorkflowPhases.approval, WfTaskType.generic, ObjAction.approve);
        IRenderedComponent<DisplayRequestTask> dialog = RenderTask(context, handler, WorkflowPhases.approval);

        AngleSharp.Dom.IElement approve = Buttons(dialog, userConfig, "approve").Single();
        bool approveDisabled = approve.HasAttribute("disabled");
        if (!disabled)
        {
            await approve.ClickAsync(new());
        }

        Assert.Multiple(() =>
        {
            Assert.That(approveDisabled, Is.EqualTo(disabled));
            Assert.That(handler.DisplayApproveMode, Is.EqualTo(!disabled));
        });
    }

    [Test]
    public async Task ApproveMode_SavesTheAllowedChangesWhenApproving()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Approver);
        userConfig.ReqApprovalEditMode = ApprovalEditMode.AccessTaskView;
        userConfig.ReqAllowedChangesByApprover = "{\"TaskTypeFields\":{\"generic\":[\"title\"]}}";
        await using BunitContext context = CreateContext(userConfig, Roles.Approver);
        WfHandler handler = CreateHandler(userConfig, WorkflowPhases.approval, WfTaskType.generic, ObjAction.approve);
        handler.ActReqTask.Title = "approved title";
        handler.ActApproval = new WfApproval { Id = 5, StateId = kStateInPhase };
        IRenderedComponent<DisplayRequestTask> dialog = RenderTask(context, handler, WorkflowPhases.approval);

        Func<WfStatefulObject, Task> approve = dialog.FindComponents<Stub<PromoteObject>>()[1].Instance.Parameters.Get(promote => promote.Save);
        await dialog.InvokeAsync(() => approve(new WfStatefulObject { StateId = 2 }));

        Assert.That(handler.ActTicket.Tasks.Single().Title, Is.EqualTo("approved title"));
    }

    [Test]
    public async Task ApproveMode_KeepsTheApprovalForInvalidTargetDates()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Approver);
        userConfig.ReqApprovalEditMode = ApprovalEditMode.AccessTaskView;
        userConfig.ReqAllowedChangesByApprover = "{\"TaskTypeFields\":{\"generic\":[\"title\"]}}";
        await using BunitContext context = CreateContext(userConfig, Roles.Approver);
        WfHandler handler = CreateHandler(userConfig, WorkflowPhases.approval, WfTaskType.generic, ObjAction.approve);
        WfApproval approval = new() { Id = 5, StateId = kStateInPhase };
        handler.ActApproval = approval;
        List<string> messages = [];
        IRenderedComponent<DisplayRequestTask> dialog = RenderTask(context, handler, WorkflowPhases.approval, messages);
        handler.ActReqTask.TargetBeginDate = new DateTime(2026, 2, 1);
        handler.ActReqTask.TargetEndDate = new DateTime(2026, 1, 1);

        Func<WfStatefulObject, Task> approve = dialog.FindComponents<Stub<PromoteObject>>()[1].Instance.Parameters.Get(promote => promote.Save);
        await dialog.InvokeAsync(() => approve(new WfStatefulObject { StateId = 2 }));

        Assert.Multiple(() =>
        {
            Assert.That(messages, Is.EqualTo(new List<string> { userConfig.GetText("save_task") }));
            Assert.That(handler.ActApproval.StateId, Is.EqualTo(kStateInPhase));
        });
    }

    [Test]
    public async Task AfterConfiguredAction_ShowsTheReloadedTask()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Planner);
        WfTicket storedTicket = new()
        {
            Id = kTicketId,
            StateId = kStateInPhase,
            Tasks =
            [
                new WfReqTask
                {
                    Id = kReqTaskId,
                    TicketId = kTicketId,
                    Title = "reloaded",
                    TaskType = WfTaskType.generic.ToString(),
                    StateId = kStateInPhase,
                    Comments = [new WfCommentDataHelper(new WfComment { CommentText = "after the action" })]
                }
            ]
        };
        TaskApiConnection apiConnection = new(storedTicket);
        await using BunitContext context = CreateContext(userConfig, Roles.Planner, apiConnection);
        WfHandler handler = CreateHandler(userConfig, WorkflowPhases.planning, WfTaskType.generic, ObjAction.plan, apiConnection);
        UiRequestWorkflowTest.SetMember(handler, "dbAcc", new WfDbAccess(DefaultInit.DoNothing, userConfig, apiConnection,
            new ActionHandler(apiConnection, handler), false, WorkflowPhases.planning));
        IRenderedComponent<DisplayRequestTask> dialog = RenderTask(context, handler, WorkflowPhases.planning);

        await dialog.InvokeAsync(() => UiRequestCoverageTest.InvokePrivateTask(typeof(DisplayRequestTask), dialog.Instance, "AfterConfiguredAction"));

        Assert.Multiple(() =>
        {
            Assert.That(handler.ActReqTask.Title, Is.EqualTo("reloaded"));
            Assert.That(UiRequestWorkflowTest.GetMember<string>(dialog.Instance, "allComments"), Does.Contain("after the action"));
        });
    }

    [Test]
    public async Task Dialog_ReportsAFailingInitializationOfTheTask()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Requester);
        await using BunitContext context = CreateContext(userConfig, Roles.Requester);
        WfHandler handler = CreateHandler(userConfig, WorkflowPhases.request, WfTaskType.generic, ObjAction.display);
        handler.ActReqTask.Comments = null!;
        List<string> messages = [];

        RenderTask(context, handler, WorkflowPhases.request, messages);

        Assert.That(messages, Does.Contain(userConfig.GetText("init_environment")));
    }

    [Test]
    public async Task Dialog_ClosesByTheCloseButton()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Requester);
        await using BunitContext context = CreateContext(userConfig, Roles.Requester);
        WfHandler handler = CreateHandler(userConfig, WorkflowPhases.request, WfTaskType.generic, ObjAction.display);
        int resets = 0;
        IRenderedComponent<DisplayRequestTask> dialog = RenderTask(context, handler, WorkflowPhases.request, resetParent: () => { resets++; return Task.CompletedTask; });

        await dialog.Find("button.popup-close").ClickAsync(new());

        Assert.That(resets, Is.EqualTo(1));
    }
}
