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
/// Renders the implementation task dialog in its edit, implement and display modes for the different task types, and saves,
/// comments, promotes and reassigns through it. Child dialogs and selectors with own data access are stubbed.
/// </summary>
[TestFixture]
internal sealed class UiDisplayImplementationTaskRenderTest
{
    private const long kTicketId = 7;
    private const long kReqTaskId = 11;
    private const long kImplTaskId = 21;
    private const int kStateInPhase = 1;

    /// <summary>Returns a rule action, a tracking and the ticket; other reads are empty, updates return the updated id.</summary>
    private sealed class DialogApiConnection(WfTicket? ticket = null) : SimulatedApiConnection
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
                _ when type == typeof(ReturnId) => new ReturnId
                {
                    UpdatedId = (int)Convert.ToInt64(variables?.GetType().GetProperty("id")?.GetValue(variables) ?? 0L),
                    UpdatedIdLong = Convert.ToInt64(variables?.GetType().GetProperty("id")?.GetValue(variables) ?? 0L)
                },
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
        context.Services.AddSingleton(apiConnection ?? new DialogApiConnection());
        context.Services.AddSingleton(new MiddlewareClient("http://localhost/"));
        context.Services.AddScoped<DomEventService>();
        context.Services.AddSingleton<IEventMediator>(new EventMediator());
        context.ComponentFactories.AddStub<SelectOwner>();
        context.ComponentFactories.AddStub<DisplayObjectTaskElement>();
        context.ComponentFactories.AddStub<IpSelector>();
        context.ComponentFactories.AddStub<ServiceSelector>();
        context.ComponentFactories.AddStub<EditConnPopup>();
        context.ComponentFactories.AddStub<PromoteObject>();
        context.ComponentFactories.AddStub<CommentObject>();
        context.ComponentFactories.AddStub<Confirm>();
        return context;
    }

    /// <summary>A handler showing an implementation task of the given type in the given mode, in a ticket of the phase.</summary>
    private static WfHandler CreateHandler(UiRequestCoverageTest.RequestCoverageUserConfig userConfig, string taskType, ObjAction mode,
        ApiConnection? apiConnection = null)
    {
        apiConnection ??= new DialogApiConnection();
        WfHandler handler = new(DefaultInit.DoNothing, userConfig, new ClaimsPrincipal(), apiConnection, new MiddlewareClient("http://localhost/"),
            WorkflowPhases.implementation);
        handler.MasterStateMatrix.PromotionMode = PromotionMode.Task;
        UiRequestCoverageTest.SetMatrix(handler, taskType, UiRequestCoverageTest.CreateMatrix());
        WfReqTask reqTask = new()
        {
            Id = kReqTaskId,
            TicketId = kTicketId,
            TaskNumber = 1,
            Title = "request",
            TaskType = taskType,
            StateId = kStateInPhase,
            Owners = [new FwoOwnerDataHelper { Owner = new FwoOwner { Id = 3, Name = "Application A" } }]
        };
        WfImplTask implTask = new()
        {
            Id = kImplTaskId,
            ReqTaskId = kReqTaskId,
            TicketId = kTicketId,
            TaskNumber = 1,
            Title = "impl",
            TaskType = taskType,
            StateId = kStateInPhase,
            DeviceId = 55,
            RuleAction = 1,
            Tracking = 1
        };
        reqTask.ImplementationTasks = [implTask];
        handler.ActTicket = new WfTicket { Id = kTicketId, StateId = kStateInPhase, Tasks = [reqTask] };
        handler.TicketList = [handler.ActTicket];
        handler.ActReqTask = reqTask;
        handler.Devices = [new Device { Id = 55, Name = "gw-55", Management = new Management { Id = 4 } }];
        handler.SelectImplTask(implTask, mode);
        return handler;
    }

    private static IRenderedComponent<DisplayImplementationTask> RenderDialog(BunitContext context, WfHandler handler,
        bool includePopups = false, List<string>? messages = null, Func<Task>? resetParent = null)
    {
        Action<Exception?, string, string, bool> displayMessage = (_, title, _, _) => messages?.Add(title);
        return context.Render<CascadingValue<Action<Exception?, string, string, bool>>>(parameters => parameters
            .Add(parameter => parameter.Value, displayMessage)
            .AddChildContent<DisplayImplementationTask>(dialog => dialog
                .Add(parameter => parameter.Phase, WorkflowPhases.implementation)
                .Add(parameter => parameter.States, new WfStateDict())
                .Add(parameter => parameter.WfHandler, handler)
                .Add(parameter => parameter.ResetParent, resetParent ?? (() => Task.CompletedTask))
                .Add(parameter => parameter.StateMatrix, new StateMatrix())
                .Add(parameter => parameter.IncludePopups, includePopups)))
            .FindComponent<DisplayImplementationTask>();
    }

    private static AngleSharp.Dom.IElement Button(IRenderedComponent<DisplayImplementationTask> dialog, UserConfig userConfig, string key) =>
        dialog.FindAll("button").Single(button => button.TextContent.Trim() == userConfig.GetText(key));

    // edit mode and saving

    [Test]
    public async Task EditMode_OffersTheSelectionsAndSavesTheTaskOnTheGatewayOfItsManagement()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Planner);
        await using BunitContext context = CreateContext(userConfig, Roles.Planner);
        WfHandler handler = CreateHandler(userConfig, WfTaskType.access.ToString(), ObjAction.edit);
        List<string> messages = [];
        IRenderedComponent<DisplayImplementationTask> dialog = RenderDialog(context, handler, messages: messages);

        string markup = dialog.Markup;
        await Button(dialog, userConfig, "save").ClickAsync(new());

        Assert.Multiple(() =>
        {
            Assert.That(markup, Does.Contain("gw-55").And.Contain("accept").And.Contain("log"));
            Assert.That(messages, Is.Empty);
            Assert.That(handler.ActImplTask.ManagementId, Is.EqualTo(4));
            Assert.That(handler.DisplayImplTaskMode, Is.False);
        });
    }

    [Test]
    public async Task EditMode_AddsANewTask()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Planner);
        await using BunitContext context = CreateContext(userConfig, Roles.Planner);
        WfHandler handler = CreateHandler(userConfig, WfTaskType.access.ToString(), ObjAction.add);
        WfImplTask newTask = handler.ActImplTask;
        handler.ActReqTask.ImplementationTasks = [];
        IRenderedComponent<DisplayImplementationTask> dialog = RenderDialog(context, handler);

        await Button(dialog, userConfig, "save").ClickAsync(new());

        Assert.Multiple(() =>
        {
            Assert.That(handler.ActReqTask.ImplementationTasks.Select(task => task.Title), Does.Contain(newTask.Title));
            Assert.That(handler.DisplayImplTaskMode, Is.False);
        });
    }

    [Test]
    public async Task EditMode_SavesARuleDeleteTaskAsDeletion()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Planner);
        await using BunitContext context = CreateContext(userConfig, Roles.Planner);
        WfHandler handler = CreateHandler(userConfig, WfTaskType.rule_delete.ToString(), ObjAction.edit);
        handler.ActImplTask.ImplElements = [new WfImplElement { Field = ElemFieldType.rule.ToString(), RuleUid = "uid-1" }];
        IRenderedComponent<DisplayImplementationTask> dialog = RenderDialog(context, handler);

        bool showsRule = dialog.FindAll("input").Any(input => input.GetAttribute("value") == "uid-1");
        await Button(dialog, userConfig, "save").ClickAsync(new());

        Assert.Multiple(() =>
        {
            Assert.That(showsRule, Is.True);
            Assert.That(handler.ActImplTask.ImplAction, Is.EqualTo(RequestAction.delete.ToString()));
            Assert.That(handler.ActImplTask.ImplElements.Single().ImplAction, Is.EqualTo(RequestAction.delete.ToString()));
        });
    }

    [Test]
    public async Task EditMode_ReportsAShortenedTitle()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Planner);
        await using BunitContext context = CreateContext(userConfig, Roles.Planner);
        WfHandler handler = CreateHandler(userConfig, WfTaskType.access.ToString(), ObjAction.edit);
        handler.ActImplTask.Title = "impl  ";
        List<string> messages = [];
        IRenderedComponent<DisplayImplementationTask> dialog = RenderDialog(context, handler, messages: messages);

        await Button(dialog, userConfig, "save").ClickAsync(new());

        Assert.Multiple(() =>
        {
            Assert.That(messages, Is.EqualTo(new List<string> { userConfig.GetText("save_task") }));
            Assert.That(handler.DisplayImplTaskMode, Is.False);
        });
    }

    [Test]
    public async Task EditMode_KeepsTheDialogOpenForInvalidTargetDates()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Planner);
        await using BunitContext context = CreateContext(userConfig, Roles.Planner);
        WfHandler handler = CreateHandler(userConfig, WfTaskType.access.ToString(), ObjAction.edit);
        handler.ActImplTask.TargetBeginDate = new DateTime(2026, 2, 1);
        handler.ActImplTask.TargetEndDate = new DateTime(2026, 1, 1);
        List<string> messages = [];
        IRenderedComponent<DisplayImplementationTask> dialog = RenderDialog(context, handler, messages: messages);

        await Button(dialog, userConfig, "save").ClickAsync(new());

        Assert.Multiple(() =>
        {
            Assert.That(messages, Is.EqualTo(new List<string> { userConfig.GetText("save_task") }));
            Assert.That(handler.DisplayImplTaskMode, Is.True);
        });
    }

    [Test]
    public async Task EditMode_ReportsAFailingSave()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Planner);
        await using BunitContext context = CreateContext(userConfig, Roles.Planner);
        WfHandler handler = CreateHandler(userConfig, WfTaskType.access.ToString(), ObjAction.edit);
        List<string> messages = [];
        IRenderedComponent<DisplayImplementationTask> dialog = RenderDialog(context, handler, messages: messages);
        handler.ActImplTask.ImplElements = null!;

        await Button(dialog, userConfig, "save").ClickAsync(new());

        Assert.Multiple(() =>
        {
            Assert.That(messages, Is.EqualTo(new List<string> { userConfig.GetText("save_task") }));
            Assert.That(handler.DisplayImplTaskMode, Is.True);
        });
    }

    [TestCase(WfTaskType.group_create, true)]
    [TestCase(WfTaskType.group_modify, false)]
    public async Task EditMode_EditsTheAddressesOrServicesOfAGroupTask(WfTaskType taskType, bool withAddresses)
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Planner);
        await using BunitContext context = CreateContext(userConfig, Roles.Planner);
        WfHandler handler = CreateHandler(userConfig, taskType.ToString(), ObjAction.edit);
        handler.ActImplTask.ImplElements = withAddresses
            ? [new WfImplElement { Id = 1, Field = ElemFieldType.source.ToString(), IpString = "10.0.0.1" }]
            : [new WfImplElement { Id = 2, Field = ElemFieldType.service.ToString(), Port = 443, ProtoId = 6 }];

        IRenderedComponent<DisplayImplementationTask> dialog = RenderDialog(context, handler);

        Assert.Multiple(() =>
        {
            Assert.That(dialog.FindComponents<Stub<IpSelector>>(), Has.Count.EqualTo(withAddresses ? 1 : 0));
            Assert.That(dialog.FindComponents<Stub<ServiceSelector>>(), Has.Count.EqualTo(withAddresses ? 0 : 1));
        });
    }

    // other task types and modes

    [Test]
    public async Task ObjectTask_ShowsTheRequestedObject()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Implementer);
        await using BunitContext context = CreateContext(userConfig, Roles.Implementer);
        WfHandler handler = CreateHandler(userConfig, WfTaskType.object_modify.ToString(), ObjAction.implement);

        IRenderedComponent<DisplayImplementationTask> dialog = RenderDialog(context, handler);
        IRenderedComponent<Stub<DisplayObjectTaskElement>> element = dialog.FindComponent<Stub<DisplayObjectTaskElement>>();

        Assert.Multiple(() =>
        {
            Assert.That(element.Instance.Parameters.Get(parameter => parameter.IsModify), Is.True);
            Assert.That(element.Instance.Parameters.Get(parameter => parameter.EditMode), Is.False);
        });
    }

    [TestCase(WfTaskType.group_create, true)]
    [TestCase(WfTaskType.group_modify, true)]
    [TestCase(WfTaskType.group_delete, true)]
    [TestCase(WfTaskType.object_create, false)]
    public async Task ManagementObjectTask_ShowsTheGroupNameOfGroupTasksBesidesTheManagement(WfTaskType taskType, bool expectedName)
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Implementer);
        await using BunitContext context = CreateContext(userConfig, Roles.Implementer);
        WfHandler handler = CreateHandler(userConfig, taskType.ToString(), ObjAction.display);
        handler.ActReqTask.ManagementId = 4;
        handler.Managements.Add(new Management { Id = 4, Name = "Management A" });
        handler.ActReqTask.SetAddInfo(AdditionalInfoKeys.GrpName, "AR-Group");

        IRenderedComponent<DisplayImplementationTask> dialog = RenderDialog(context, handler);
        List<string> labels = [.. dialog.FindAll("label.bg-secondary").Select(label => label.TextContent.Trim())];

        Assert.Multiple(() =>
        {
            Assert.That(labels, Does.Contain("Management A"));
            Assert.That(labels.Contains("AR-Group"), Is.EqualTo(expectedName));
        });
    }

    [Test]
    public async Task GroupDeleteTask_ShowsTheGroupOfItsElements()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Implementer);
        await using BunitContext context = CreateContext(userConfig, Roles.Implementer);
        WfHandler handler = CreateHandler(userConfig, WfTaskType.group_delete.ToString(), ObjAction.display);
        handler.ActImplTask.ImplElements = [new WfImplElement { Field = ElemFieldType.source.ToString(), Name = "host-a", GroupName = "AR-Old" }];

        IRenderedComponent<DisplayImplementationTask> dialog = RenderDialog(context, handler);

        Assert.That(dialog.FindAll("label.bg-secondary").Select(label => label.TextContent.Trim()), Does.Contain("AR-Old"));
    }

    [Test]
    public async Task NewInterface_ShowsTheOwnerAndTheRequestingOwner()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Implementer);
        await using BunitContext context = CreateContext(userConfig, Roles.Implementer);
        WfHandler handler = CreateHandler(userConfig, WfTaskType.new_interface.ToString(), ObjAction.display);
        handler.ActReqTask.SetAddInfo(AdditionalInfoKeys.ReqOwner, "5");
        handler.AllOwners = [new FwoOwner { Id = 5, Name = "Requesting App" }];

        IRenderedComponent<DisplayImplementationTask> dialog = RenderDialog(context, handler);

        Assert.Multiple(() =>
        {
            Assert.That(dialog.Markup, Does.Contain(userConfig.GetText("requesting_owner")));
            Assert.That(dialog.Markup, Does.Contain("Application A"));
            Assert.That(dialog.FindComponents<Stub<SelectOwner>>(), Is.Empty);
        });
    }

    [Test]
    public async Task NewInterface_ImplementerAssignsAnotherOwnerAfterConfirmation()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Implementer);
        await using BunitContext context = CreateContext(userConfig, Roles.Implementer);
        WfHandler handler = CreateHandler(userConfig, WfTaskType.new_interface.ToString(), ObjAction.implement);
        FwoOwner newOwner = new() { Id = 6, Name = "Application B" };
        IRenderedComponent<DisplayImplementationTask> dialog = RenderDialog(context, handler, includePopups: true);

        bool selectsOwner = dialog.FindComponents<Stub<SelectOwner>>().Count == 1;
        UiRequestWorkflowTest.SetMember(dialog.Instance, "actOwner", newOwner);
        dialog.Render();
        await Button(dialog, userConfig, "assign_owner").ClickAsync(new());
        bool confirmationRequested = UiRequestWorkflowTest.GetMember<bool>(dialog.Instance, "assignOwnerMode");
        Func<Task> confirm = dialog.FindComponent<Stub<Confirm>>().Instance.Parameters.Get(parameter => parameter.PerformAction);
        await dialog.InvokeAsync(confirm);

        Assert.Multiple(() =>
        {
            Assert.That(selectsOwner, Is.True);
            Assert.That(confirmationRequested, Is.True);
            Assert.That(handler.ActReqTask.NewOwners, Does.Contain(newOwner));
            Assert.That(UiRequestWorkflowTest.GetMember<bool>(dialog.Instance, "newOwnerAssigned"), Is.True);
            Assert.That(UiRequestWorkflowTest.GetMember<bool>(dialog.Instance, "assignOwnerMode"), Is.False);
        });
    }

    [Test]
    public async Task ImplementMode_OffersCommentAndPromotion()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Implementer);
        await using BunitContext context = CreateContext(userConfig, Roles.Implementer);
        WfHandler handler = CreateHandler(userConfig, WfTaskType.access.ToString(), ObjAction.implement);
        handler.ActionHandler = new ActionHandler(new DialogApiConnection(), handler);
        IRenderedComponent<DisplayImplementationTask> dialog = RenderDialog(context, handler, includePopups: true);

        bool editsConnections = dialog.FindComponents<Stub<EditConnPopup>>().Count == 1;
        await Button(dialog, userConfig, "add_comment").ClickAsync(new());
        bool comment = handler.DisplayImplTaskCommentMode;
        await Button(dialog, userConfig, "change_state").ClickAsync(new());

        Assert.Multiple(() =>
        {
            Assert.That(editsConnections, Is.True);
            Assert.That(comment, Is.True);
            Assert.That(handler.DisplayPromoteImplTaskMode, Is.True);
        });
    }

    [Test]
    public async Task Dialog_ClosesAndResetsTheParent()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Implementer);
        await using BunitContext context = CreateContext(userConfig, Roles.Implementer);
        WfHandler handler = CreateHandler(userConfig, WfTaskType.access.ToString(), ObjAction.display);
        int resets = 0;
        IRenderedComponent<DisplayImplementationTask> dialog = RenderDialog(context, handler, resetParent: () => { resets++; return Task.CompletedTask; });

        await dialog.Find("button.popup-close").ClickAsync(new());

        Assert.Multiple(() =>
        {
            Assert.That(resets, Is.EqualTo(1));
            Assert.That(handler.DisplayImplTaskMode, Is.False);
        });
    }

    [Test]
    public async Task Dialog_ReportsAFailingInitializationOfTheTask()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Implementer);
        await using BunitContext context = CreateContext(userConfig, Roles.Implementer);
        WfHandler handler = CreateHandler(userConfig, WfTaskType.access.ToString(), ObjAction.display);
        handler.Devices = null!;
        List<string> messages = [];

        RenderDialog(context, handler, messages: messages);

        Assert.That(messages, Does.Contain(userConfig.GetText("init_environment")));
    }

    [Test]
    public async Task AfterConfiguredAction_ShowsTheReloadedTask()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Implementer);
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
                    TaskType = WfTaskType.access.ToString(),
                    ImplementationTasks =
                    [
                        new WfImplTask
                        {
                            Id = kImplTaskId,
                            ReqTaskId = kReqTaskId,
                            TicketId = kTicketId,
                            TaskType = WfTaskType.access.ToString(),
                            StateId = kStateInPhase,
                            Comments = [new WfCommentDataHelper(new WfComment { CommentText = "after the action" })]
                        }
                    ]
                }
            ]
        };
        DialogApiConnection apiConnection = new(storedTicket);
        await using BunitContext context = CreateContext(userConfig, Roles.Implementer, apiConnection);
        WfHandler handler = CreateHandler(userConfig, WfTaskType.access.ToString(), ObjAction.implement, apiConnection);
        ActionHandler actionHandler = new(apiConnection, handler);
        UiRequestWorkflowTest.SetMember(handler, "dbAcc", new WfDbAccess(DefaultInit.DoNothing, userConfig, apiConnection, actionHandler, false,
            WorkflowPhases.implementation));
        IRenderedComponent<DisplayImplementationTask> dialog = RenderDialog(context, handler);

        await dialog.InvokeAsync(() => UiRequestCoverageTest.InvokePrivateTask(typeof(DisplayImplementationTask), dialog.Instance, "AfterConfiguredAction"));

        Assert.That(UiRequestWorkflowTest.GetMember<string>(dialog.Instance, "allComments"), Does.Contain("after the action"));
    }

    // element display

    [Test]
    public void DisplayElements_UseTheNameOrTheAddressAndService()
    {
        DisplayImplementationTask dialog = new();
        UiRequestWorkflowTest.SetMember(dialog, "displayIpProtos", new List<IpProtocol> { new() { Id = 6, Name = "TCP" } });
        System.Reflection.MethodInfo displayObject = typeof(DisplayImplementationTask).GetMethod("DisplayObjectElement",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        System.Reflection.MethodInfo displayService = typeof(DisplayImplementationTask).GetMethod("DisplayServiceElement",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;

        string named = (string)displayObject.Invoke(dialog, [new NwObjectElement { Name = "host-a" }])!;
        string address = (string)displayObject.Invoke(dialog, [new NwObjectElement { IpString = "10.0.0.1", IpEndString = "10.0.0.1" }])!;
        string namedService = (string)displayService.Invoke(dialog, [new NwServiceElement { Name = "https" }])!;
        string service = (string)displayService.Invoke(dialog, [new NwServiceElement { Port = 443, ProtoId = 6 }])!;

        Assert.Multiple(() =>
        {
            Assert.That(named, Is.EqualTo("host-a"));
            Assert.That(address, Does.Contain("10.0.0.1"));
            Assert.That(namedService, Is.EqualTo("https"));
            Assert.That(service, Does.Contain("443"));
        });
    }
}
