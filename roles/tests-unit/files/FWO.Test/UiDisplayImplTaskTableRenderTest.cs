using Bunit;
using Bunit.TestDoubles;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Workflow;
using FWO.Middleware.Client;
using FWO.Services.Workflow;
using FWO.Ui.Pages.Request;
using FWO.Ui.Services;
using FWO.Ui.Shared;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace FWO.Test;

/// <summary>
/// Renders the implementation task table and uses its buttons: the planning actions on the request task, the row actions of
/// planners, implementers and read-only users, and the check of the implementation tasks against the path analysis. The
/// dialogs the table hosts are stubbed.
/// </summary>
[TestFixture]
internal sealed class UiDisplayImplTaskTableRenderTest
{
    private const long kTicketId = 10;
    private const long kReqTaskId = 20;
    private const int kNotStarted = 1;
    private const int kStarted = 2;
    private const int kCoveredDeviceId = 55;
    private const int kOtherDeviceId = 56;

    /// <summary>Returns the gateways on the path; other reads are empty, updates return the updated id.</summary>
    private sealed class TableApiConnection : SimulatedApiConnection
    {
        public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null,
            QueryChunkingOptions? chunkingOptions = null)
        {
            Type type = typeof(QueryResponseType);
            if (query == PathAnalysisQueries.pathAnalysis)
            {
                return Task.FromResult((QueryResponseType)(object)new List<Device>
                {
                    new() { Id = kCoveredDeviceId, Name = "gw-55" },
                    new() { Id = kOtherDeviceId, Name = "gw-56" }
                });
            }
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>))
            {
                return Task.FromResult((QueryResponseType)Activator.CreateInstance(type)!);
            }
            return Task.FromResult(type.GetConstructor(Type.EmptyTypes) != null ? (QueryResponseType)Activator.CreateInstance(type)! : default!);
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
        context.Services.AddSingleton<ApiConnection>(new TableApiConnection());
        context.Services.AddSingleton(new MiddlewareClient("http://localhost/"));
        context.Services.AddScoped<DomEventService>();
        context.ComponentFactories.AddStub<DisplayImplementationTask>();
        context.ComponentFactories.AddStub<AssignObject>();
        context.ComponentFactories.AddStub<DeleteObject>();
        context.ComponentFactories.AddStub<DisplayApprovals>();
        return context;
    }

    /// <summary>
    /// A handler with a ticket holding an owned access task with a not started and a started implementation task.
    /// </summary>
    private static WfHandler CreateHandler(UiRequestCoverageTest.RequestCoverageUserConfig userConfig, WorkflowPhases phase,
        bool readOnly, bool planningActive = true)
    {
        WfHandler handler = UiRequestCoverageTest.CreateHandler(new TableApiConnection(), userConfig, phase);
        handler.InitDone = true;
        handler.ReadOnlyMode = readOnly;
        handler.MasterStateMatrix.LowestInputState = 1;
        handler.MasterStateMatrix.LowestEndState = 10;
        handler.MasterStateMatrix.PromotionMode = PromotionMode.Task;
        StateMatrix matrix = UiRequestCoverageTest.CreateMatrix();
        matrix.PhaseActive[WorkflowPhases.planning] = planningActive;
        UiRequestCoverageTest.SetMatrix(handler, WfTaskType.access.ToString(), matrix);
        string taskType = WfTaskType.access.ToString();
        WfReqTask reqTask = new()
        {
            Id = kReqTaskId,
            TicketId = kTicketId,
            Title = "access",
            TaskType = taskType,
            StateId = kStarted,
            Owners = [new FwoOwnerDataHelper { Owner = new FwoOwner { Id = 3, Name = "Application A" } }],
            Elements =
            [
                new WfReqElement { Field = ElemFieldType.source.ToString(), Cidr = new Cidr("10.0.0.1/32") },
                new WfReqElement { Field = ElemFieldType.destination.ToString(), Cidr = new Cidr("10.0.1.1/32") }
            ]
        };
        reqTask.ImplementationTasks =
        [
            new WfImplTask { Id = 1, Title = "first", TaskNumber = 1, TaskType = taskType, StateId = kNotStarted, TicketId = kTicketId, ReqTaskId = kReqTaskId, DeviceId = kCoveredDeviceId },
            new WfImplTask { Id = 2, Title = "second", TaskNumber = 2, TaskType = taskType, StateId = kStarted, TicketId = kTicketId, ReqTaskId = kReqTaskId, DeviceId = kCoveredDeviceId }
        ];
        WfTicket ticket = new() { Id = kTicketId, Title = "ticket", StateId = kStarted, Editable = true, Tasks = [reqTask] };
        handler.ActReqTask = reqTask;
        handler.ActTicket = ticket;
        handler.TicketList = [ticket];
        handler.Devices = [new Device { Id = kCoveredDeviceId, Name = "gw-55" }, new Device { Id = kOtherDeviceId, Name = "gw-56" }];
        return handler;
    }

    private static IRenderedComponent<DisplayImplTaskTable> RenderTable(BunitContext context, WfHandler handler, WorkflowPhases phase,
        bool implTaskView, Func<WfImplTask, Task>? startImplPhase = null, Func<Task>? resetParent = null)
    {
        return context.Render<DisplayImplTaskTable>(parameters => parameters
            .Add(parameter => parameter.Phase, phase)
            .Add(parameter => parameter.States, new WfStateDict())
            .Add(parameter => parameter.WfHandler, handler)
            .Add(parameter => parameter.AllImplTasks, handler.ActReqTask.ImplementationTasks)
            .Add(parameter => parameter.ImplTaskView, implTaskView)
            .Add(parameter => parameter.StartImplPhase, startImplPhase ?? (_ => Task.CompletedTask))
            .Add(parameter => parameter.ResetParent, resetParent ?? (() => Task.CompletedTask)));
    }

    private static List<AngleSharp.Dom.IElement> Buttons(IRenderedComponent<DisplayImplTaskTable> table, UserConfig userConfig, string key) =>
        [.. table.FindAll("button").Where(button => button.TextContent.Trim() == userConfig.GetText(key))];

    private static async Task Click(IRenderedComponent<DisplayImplTaskTable> table, UserConfig userConfig, string key, int index = 0)
    {
        await Buttons(table, userConfig, key)[index].ClickAsync(new());
    }

    [Test]
    public async Task DisplayImplTaskTable_ShowsNothingBeforeTheInitialization()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Planner);
        await using BunitContext context = CreateContext(userConfig, Roles.Planner);
        WfHandler handler = CreateHandler(userConfig, WorkflowPhases.planning, readOnly: false);
        handler.InitDone = false;

        IRenderedComponent<DisplayImplTaskTable> table = RenderTable(context, handler, WorkflowPhases.planning, implTaskView: false);

        Assert.That(table.FindAll("table"), Is.Empty);
    }

    [Test]
    public async Task DisplayImplTaskTable_OffersThePlannerTheActionsOnTheRequestTaskAndItsImplementationTasks()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Planner);
        userConfig.ReqActivatePathAnalysis = true;
        userConfig.ReqOwnerBased = true;
        await using BunitContext context = CreateContext(userConfig, Roles.Planner);
        WfHandler handler = CreateHandler(userConfig, WorkflowPhases.planning, readOnly: false);
        handler.PlanReqTaskMode = true;
        IRenderedComponent<DisplayImplTaskTable> table = RenderTable(context, handler, WorkflowPhases.planning, implTaskView: false);

        bool cleanupEnabled = !Buttons(table, userConfig, "cleanup_impltasks").Single().HasAttribute("disabled");
        bool showsOwner = table.Markup.Contains("Application A");
        await Click(table, userConfig, "details");
        bool details = handler.DisplayImplTaskMode;
        await Click(table, userConfig, "edit");
        bool edit = handler.EditImplTaskMode;
        await Click(table, userConfig, "delete");
        bool delete = handler.DisplayDeleteImplTaskMode;
        await Click(table, userConfig, "cleanup_impltasks");
        bool cleanup = handler.DisplayCleanupMode;
        await Click(table, userConfig, "create_implementation");

        Assert.Multiple(() =>
        {
            Assert.That(cleanupEnabled, Is.True);
            Assert.That(showsOwner, Is.True);
            Assert.That(details, Is.True);
            Assert.That(edit, Is.True);
            Assert.That(delete, Is.True);
            Assert.That(cleanup, Is.True);
            Assert.That(handler.AddImplTaskMode, Is.True);
            Assert.That(handler.ActImplTask.Title, Is.EqualTo("access: gw-55"));
        });
    }

    [Test]
    public async Task DisplayImplTaskTable_ChecksTheImplementationTasksAgainstTheGatewaysOnThePath()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Planner);
        userConfig.ReqActivatePathAnalysis = true;
        await using BunitContext context = CreateContext(userConfig, Roles.Planner);
        WfHandler handler = CreateHandler(userConfig, WorkflowPhases.planning, readOnly: false);
        handler.PlanReqTaskMode = true;
        IRenderedComponent<DisplayImplTaskTable> table = RenderTable(context, handler, WorkflowPhases.planning, implTaskView: false);

        await Click(table, userConfig, "check_impltasks");
        List<KeyValuePair<string, bool>> deviceCheck = UiRequestWorkflowTest.GetMember<List<KeyValuePair<string, bool>>>(table.Instance, "deviceCheck");
        string markup = table.Markup;
        await Click(table, userConfig, "ok");
        bool closedByOk = !UiRequestWorkflowTest.GetMember<bool>(table.Instance, "DisplayInfo");
        await Click(table, userConfig, "check_impltasks");
        await table.Find("button.popup-close").ClickAsync(new());

        Assert.Multiple(() =>
        {
            Assert.That(deviceCheck, Is.EqualTo(new List<KeyValuePair<string, bool>> { new("gw-55", true), new("gw-56", false) }));
            Assert.That(markup, Does.Contain("gw-56"));
            Assert.That(markup, Does.Not.Contain(userConfig.GetText("no_gws_found")));
            Assert.That(closedByOk, Is.True);
            Assert.That(UiRequestWorkflowTest.GetMember<bool>(table.Instance, "DisplayInfo"), Is.False);
        });
    }

    [Test]
    public async Task DisplayImplTaskTable_TellsIfNoGatewayIsOnThePath()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Planner);
        userConfig.ReqActivatePathAnalysis = true;
        await using BunitContext context = CreateContext(userConfig, Roles.Planner);
        WfHandler handler = CreateHandler(userConfig, WorkflowPhases.planning, readOnly: false);
        handler.PlanReqTaskMode = true;
        // without addresses there is no path
        handler.ActReqTask.Elements = [];
        IRenderedComponent<DisplayImplTaskTable> table = RenderTable(context, handler, WorkflowPhases.planning, implTaskView: false);

        await Click(table, userConfig, "check_impltasks");

        Assert.That(table.Markup, Does.Contain(userConfig.GetText("no_gws_found")));
    }

    [Test]
    public async Task DisplayImplTaskTable_CreatesTheMissingImplementationTasksFromThePathAnalysis()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Planner);
        userConfig.ReqActivatePathAnalysis = true;
        await using BunitContext context = CreateContext(userConfig, Roles.Planner);
        WfHandler handler = CreateHandler(userConfig, WorkflowPhases.planning, readOnly: false);
        handler.PlanReqTaskMode = true;
        IRenderedComponent<DisplayImplTaskTable> table = RenderTable(context, handler, WorkflowPhases.planning, implTaskView: false);

        await Click(table, userConfig, "auto_create_impltasks");

        Assert.That(handler.ActReqTask.ImplementationTasks.Select(task => task.DeviceId), Does.Contain(kOtherDeviceId));
    }

    [Test]
    public async Task DisplayImplTaskTable_ReadOnlyPlannerOpensTheEditDialog()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Auditor);
        await using BunitContext context = CreateContext(userConfig, Roles.Auditor);
        WfHandler handler = CreateHandler(userConfig, WorkflowPhases.planning, readOnly: true);
        handler.PlanReqTaskMode = true;
        IRenderedComponent<DisplayImplTaskTable> table = RenderTable(context, handler, WorkflowPhases.planning, implTaskView: false);

        await Click(table, userConfig, "edit");

        Assert.That(handler.EditImplTaskMode, Is.True);
    }

    [Test]
    public async Task DisplayImplTaskTable_OffersTheImplementerStartContinueAssignAndApprovals()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Implementer);
        await using BunitContext context = CreateContext(userConfig, Roles.Implementer);
        WfHandler handler = CreateHandler(userConfig, WorkflowPhases.implementation, readOnly: false, planningActive: false);
        WfImplTask? started = null;
        IRenderedComponent<DisplayImplTaskTable> table = RenderTable(context, handler, WorkflowPhases.implementation, implTaskView: true,
            startImplPhase: task => { started = task; return Task.CompletedTask; });

        List<string> cells = [.. table.FindAll("td").Select(cell => cell.TextContent.Trim())];
        await Click(table, userConfig, "approvals");
        bool approvals = handler.DisplayApprovalImplMode;
        await Click(table, userConfig, "start_implementation");
        await Click(table, userConfig, "assign1");
        bool assign = handler.DisplayAssignImplTaskMode;
        await Click(table, userConfig, "continue_implementation");

        Assert.Multiple(() =>
        {
            Assert.That(cells, Does.Contain("ticket").And.Contain("access"));
            Assert.That(approvals, Is.True);
            Assert.That(started?.Id, Is.EqualTo(1));
            Assert.That(assign, Is.True);
            Assert.That(handler.ActImplTask.Id, Is.EqualTo(2));
            Assert.That(handler.ActImplTask.CurrentHandler?.DbId, Is.EqualTo(userConfig.User.DbId));
        });
    }

    [Test]
    public async Task DisplayImplTaskTable_OffersNoPathAnalysisIfItIsNotActivated()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Planner);
        await using BunitContext context = CreateContext(userConfig, Roles.Planner);
        userConfig.ReqActivatePathAnalysis = false;
        WfHandler handler = CreateHandler(userConfig, WorkflowPhases.planning, readOnly: false);
        handler.PlanReqTaskMode = true;
        handler.ActReqTask.ImplementationTasks = [];

        IRenderedComponent<DisplayImplTaskTable> table = RenderTable(context, handler, WorkflowPhases.planning, implTaskView: false);

        Assert.Multiple(() =>
        {
            Assert.That(Buttons(table, userConfig, "create_implementation"), Has.Count.EqualTo(1));
            Assert.That(Buttons(table, userConfig, "check_impltasks"), Is.Empty);
            Assert.That(table.FindAll("table"), Is.Empty);
        });
    }

    [Test]
    public async Task DisplayImplTaskTable_ShowsTasksWithoutTicketOrRequestTaskWithoutReferencesOrActions()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Implementer);
        userConfig.ReqOwnerBased = true;
        await using BunitContext context = CreateContext(userConfig, Roles.Implementer);
        WfHandler handler = CreateHandler(userConfig, WorkflowPhases.implementation, readOnly: false);
        handler.ActReqTask.ImplementationTasks =
        [
            new WfImplTask { Id = 3, Title = "detached", TaskNumber = 3, TaskType = WfTaskType.access.ToString(), StateId = kStarted }
        ];

        IRenderedComponent<DisplayImplTaskTable> table = RenderTable(context, handler, WorkflowPhases.implementation, implTaskView: true);
        List<string> cells = [.. table.FindAll("tbody td").Select(cell => cell.TextContent.Trim())];

        Assert.Multiple(() =>
        {
            // neither ticket, request task nor owner, the type column shows "access"
            Assert.That(cells.Count(cell => cell == "access"), Is.EqualTo(1));
            Assert.That(cells, Does.Not.Contain("ticket").And.Not.Contain("Application A"));
            // an owner based workflow only offers tasks of editable tickets
            Assert.That(Buttons(table, userConfig, "continue_implementation"), Is.Empty);
            Assert.That(Buttons(table, userConfig, "assign1"), Is.Empty);
            Assert.That(Buttons(table, userConfig, "details"), Has.Count.EqualTo(1));
        });
    }

    /// <summary>
    /// An open implementation task the provisioning writes to the firewall itself is labelled as such for the admin, who
    /// still sees it in the implementation phase (#6040).
    /// </summary>
    /// <summary>
    /// The open task the provisioning writes itself is labelled for every role, as it is shown to the implementers as
    /// well (#6040).
    /// </summary>
    [TestCase(Roles.Admin)]
    [TestCase(Roles.Implementer)]
    public async Task DisplayImplTaskTable_LabelsTheTaskTheProvisioningWritesItself(string role)
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(role);
        await using BunitContext context = CreateContext(userConfig, role);
        WfHandler handler = CreateHandler(userConfig, WorkflowPhases.implementation, readOnly: false, planningActive: false);
        StateMatrix matrix = UiRequestCoverageTest.CreateMatrix();
        matrix.ImplementationLowestEndState = 10;
        UiRequestCoverageTest.SetMatrix(handler, WfTaskType.access.ToString(), matrix);
        handler.ActReqTask.ImplementationTasks[0].SetImplementedAutomatically(true);
        handler.ActReqTask.ImplementationTasks[0].ProvisioningRunning = true;

        IRenderedComponent<DisplayImplTaskTable> table = RenderTable(context, handler, WorkflowPhases.implementation, implTaskView: true);

        List<AngleSharp.Dom.IElement> badges = [.. table.FindAll("span.badge")];
        Assert.Multiple(() =>
        {
            Assert.That(badges, Has.Count.EqualTo(1), "only the task written automatically");
            Assert.That(badges[0].TextContent.Trim(), Is.EqualTo(userConfig.GetText("implemented_automatically")));
            Assert.That(badges[0].ClassList, Does.Contain(TaskListHelper.ImplementedAutomaticallyBadge(userConfig).CssClass));
            Assert.That(badges[0].GetAttribute("title"), Is.EqualTo(userConfig.PureLine("C8000")));
            Assert.That(badges[0].Closest("tr")?.QuerySelectorAll("td").Select(cell => cell.TextContent.Trim()), Does.Contain("1"), "the row of the first task");
        });
    }

    [Test]
    public async Task DisplayImplTaskTable_ResetsTheHandlerAndTheParentWhenADialogCloses()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(Roles.Planner);
        await using BunitContext context = CreateContext(userConfig, Roles.Planner);
        WfHandler handler = CreateHandler(userConfig, WorkflowPhases.planning, readOnly: false);
        int resets = 0;
        IRenderedComponent<DisplayImplTaskTable> table = RenderTable(context, handler, WorkflowPhases.planning, implTaskView: false,
            resetParent: () => { resets++; return Task.CompletedTask; });
        handler.DisplayDeleteImplTaskMode = true;

        Func<Task> reset = table.FindComponents<Stub<DeleteObject>>()[0].Instance.Parameters.Get(dialog => dialog.ResetParent);
        await table.InvokeAsync(reset);

        Assert.Multiple(() =>
        {
            Assert.That(resets, Is.EqualTo(1));
            Assert.That(handler.DisplayDeleteImplTaskMode, Is.False);
        });
    }
}
