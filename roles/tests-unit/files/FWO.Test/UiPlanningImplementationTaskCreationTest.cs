using Bunit;
using AngleSharp.Dom;
using FWO.Api.Client;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Flow;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.RulePositioning.CheckPoint;
using FWO.Data.Workflow;
using FWO.Services;
using FWO.Services.Workflow;
using FWO.Ui.Pages.Request;
using FWO.Ui.Services;
using FWO.Ui.Shared;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using NUnit.Framework;
using System.Reflection;

namespace FWO.Test;

[TestFixture]
internal sealed class UiPlanningImplementationTaskCreationTest
{
    private static readonly object[] kNoArguments = [];

    private static BunitContext CreateContext()
    {
        BunitContext context = new();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig());
        context.Services.AddSingleton<DomEventService>();
        context.Services.AddSingleton<ApiConnection>(new SimulatedApiConnection());
        return context;
    }

    [Test]
    public static async Task PlanningImplementationTaskCreationView_ClosesAndResetsActions()
    {
        bool? displayChanged = null;
        WfHandler handler = new();

        await using BunitContext context = CreateContext();
        IRenderedComponent<PlanningImplementationTaskCreationView> cut = context.Render<PlanningImplementationTaskCreationView>(parameters => parameters
            .Add(parameter => parameter.Display, true)
            .Add(parameter => parameter.WfHandler, handler)
            .Add(parameter => parameter.DisplayChanged, value =>
            {
                displayChanged = value;
                return Task.CompletedTask;
            }));

        await cut.FindAll("button.btn-secondary")[^1].ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

        Assert.That(displayChanged, Is.False);
    }

    [Test]
    public static void PlanningImplementationTaskCreationView_TracksTheDisplayedTask()
    {
        WfImplTask implementationTask = new() { Id = 21, TaskType = WfTaskType.generic.ToString() };
        PlanningImplementationTaskCreationView component = new();
        UiRequestWorkflowTest.SetMember(component, nameof(PlanningImplementationTaskCreationView.Display), true);
        UiRequestWorkflowTest.SetMember(component, nameof(PlanningImplementationTaskCreationView.ImplementationTask), implementationTask);

        UiRequestWorkflowTest.GetPrivateMethod(typeof(PlanningImplementationTaskCreationView), "OnParametersSet")
            .Invoke(component, kNoArguments);

        List<WfImplTask> tasks = UiRequestWorkflowTest.GetMember<List<WfImplTask>>(component, "implementationTasks");
        Assert.That(tasks, Is.EqualTo(new List<WfImplTask> { implementationTask }));
    }

    [Test]
    public static void PlanningImplementationTaskCreationView_HandlesDisplayAndParameterGuards()
    {
        WfImplTask first = new() { Id = 21, TaskType = WfTaskType.generic.ToString() };
        WfImplTask second = new() { Id = 22, TaskType = WfTaskType.generic.ToString() };
        PlanningImplementationTaskCreationView component = new();
        UiRequestWorkflowTest.SetMember(component, nameof(PlanningImplementationTaskCreationView.ImplementationTask), first);

        UiRequestWorkflowTest.GetPrivateMethod(typeof(PlanningImplementationTaskCreationView), "OnParametersSet").Invoke(component, kNoArguments);
        Assert.That(UiRequestWorkflowTest.GetMember<List<WfImplTask>>(component, "implementationTasks"), Is.Empty);

        UiRequestWorkflowTest.SetMember(component, nameof(PlanningImplementationTaskCreationView.Display), true);
        UiRequestWorkflowTest.GetPrivateMethod(typeof(PlanningImplementationTaskCreationView), "OnParametersSet").Invoke(component, kNoArguments);
        UiRequestWorkflowTest.GetPrivateMethod(typeof(PlanningImplementationTaskCreationView), "OnParametersSet").Invoke(component, kNoArguments);
        Assert.That(UiRequestWorkflowTest.GetMember<List<WfImplTask>>(component, "implementationTasks"), Has.Count.EqualTo(1));

        UiRequestWorkflowTest.SetMember(component, nameof(PlanningImplementationTaskCreationView.ImplementationTask), second);
        UiRequestWorkflowTest.GetPrivateMethod(typeof(PlanningImplementationTaskCreationView), "OnParametersSet").Invoke(component, kNoArguments);
        Assert.That(UiRequestWorkflowTest.GetMember<List<WfImplTask>>(component, "implementationTasks").Single(), Is.SameAs(second));
    }

    [Test]
    public static async Task PlanningImplementationTaskCreationView_SavesTaskAndRefreshesParent()
    {
        WfReqTask requestTask = new() { Id = 11, TaskType = WfTaskType.generic.ToString() };
        WfHandler handler = UiRequestWorkflowTest.CreateWorkflowHandler(
            WorkflowPhases.planning,
            requestTask.TaskType,
            new WfTicket { Id = 7, Tasks = [requestTask] });
        handler.SelectReqTask(requestTask, ObjAction.display);
        WfImplTask implementationTask = new(requestTask, false) { TaskNumber = 1 };
        handler.SelectImplTask(implementationTask, ObjAction.add);
        bool? displayChanged = null;
        bool parentReset = false;

        await using BunitContext context = CreateContext();
        IRenderedComponent<PlanningImplementationTaskCreationView> cut = context.Render<PlanningImplementationTaskCreationView>(parameters => parameters
            .Add(parameter => parameter.Display, false)
            .Add(parameter => parameter.WfHandler, handler)
            .Add(parameter => parameter.DisplayChanged, value =>
            {
                displayChanged = value;
                return Task.CompletedTask;
            })
            .Add(parameter => parameter.ResetParent, () =>
            {
                parentReset = true;
                return Task.CompletedTask;
            }));

        await UiRequestWorkflowTest.InvokePrivateTask(cut.Instance, "Save");

        Assert.Multiple(() =>
        {
            Assert.That(requestTask.ImplementationTasks, Has.Count.EqualTo(1));
            Assert.That(displayChanged, Is.False);
            Assert.That(parentReset, Is.True);
        });
    }

    [Test]
    public static async Task PlanningImplementationTaskCreationView_CreatesOneTaskPerSelectedGateway()
    {
        string taskType = WfTaskType.access.ToString();
        Management management = new() { Id = 4, Name = "Management A" };
        Device first = new() { Id = 8, Name = "gw-a", Management = management };
        Device second = new() { Id = 9, Name = "gw-b", Management = management };
        WfReqTask requestTask = new() { Id = 11, TicketId = 7, TaskType = taskType, StateId = 1, ManagementId = management.Id };
        WfHandler handler = UiRequestWorkflowTest.CreateWorkflowHandler(WorkflowPhases.planning, taskType, new WfTicket { Id = 7, Tasks = [requestTask] });
        handler.Devices.AddRange([first, second]);
        handler.SelectReqTask(requestTask, ObjAction.display);
        handler.SelectImplTask(new WfImplTask(requestTask, false) { TaskNumber = 1 }, ObjAction.add);
        bool? displayChanged = null;

        await using BunitContext context = CreateContext();
        IRenderedComponent<PlanningImplementationTaskCreationView> cut = context.Render<PlanningImplementationTaskCreationView>(parameters => parameters
            .Add(parameter => parameter.Display, true)
            .Add(parameter => parameter.RequestTask, requestTask)
            .Add(parameter => parameter.ImplementationTask, handler.ActImplTask)
            .Add(parameter => parameter.WfHandler, handler)
            .Add(parameter => parameter.DisplayChanged, value =>
            {
                displayChanged = value;
                return Task.CompletedTask;
            }));
        PlanningImplementationTaskDetails details = cut.FindComponent<PlanningImplementationTaskDetails>().Instance;
        PlanningImplTaskEditor editor = (PlanningImplTaskEditor)typeof(PlanningImplementationTaskDetails)
            .GetProperty("Editor", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(details)!;

        await cut.InvokeAsync(() => UiRequestWorkflowTest.InvokePrivateTask(details, "ReplaceNewTasksByDevices", new List<Device> { first, second }));
        List<WfImplTask> newTasks = UiRequestWorkflowTest.GetMember<List<WfImplTask>>(cut.Instance, "implementationTasks");
        List<int?> newTaskDevices = [.. newTasks.Select(task => task.DeviceId)];
        await cut.InvokeAsync(() => UiRequestWorkflowTest.InvokePrivateTask(cut.Instance, "Save"));

        Assert.Multiple(() =>
        {
            Assert.That(editor.MultipleDevices, Is.True, "new access tasks are created for several gateways");
            Assert.That(newTaskDevices, Is.EqualTo(new List<int?> { 8, 9 }));
            Assert.That(requestTask.ImplementationTasks.Select(task => task.DeviceId), Is.EqualTo(new List<int?> { 8, 9 }));
            Assert.That(requestTask.ImplementationTasks.Select(task => task.TaskNumber), Is.EqualTo(new List<int> { 1, 2 }));
            Assert.That(requestTask.ImplementationTasks.All(task => task.ManagementId == management.Id), Is.True);
            Assert.That(displayChanged, Is.False);
        });
    }

    [Test]
    public static async Task PlanningImplementationTaskCreationView_GatewaysOfSeveralManagements_KeepTheirManagementAndDrafts()
    {
        string taskType = WfTaskType.access.ToString();
        Management managementA = new() { Id = 4, Name = "Management A" };
        Management managementB = new() { Id = 5, Name = "Management B" };
        Device gatewayA = new() { Id = 8, Name = "gw-a", Management = managementA };
        Device gatewayB = new() { Id = 9, Name = "gw-b", Management = managementB };
        Device gatewayC = new() { Id = 10, Name = "gw-c", Management = managementA };
        // the request task names no management, so gateways of every management are offered
        WfReqTask requestTask = new() { Id = 11, TicketId = 7, TaskType = taskType, StateId = 1 };
        WfHandler handler = UiRequestWorkflowTest.CreateWorkflowHandler(WorkflowPhases.planning, taskType, new WfTicket { Id = 7, Tasks = [requestTask] });
        handler.Devices.AddRange([gatewayA, gatewayB, gatewayC]);
        handler.SelectReqTask(requestTask, ObjAction.display);
        handler.SelectImplTask(new WfImplTask(requestTask, false) { TaskNumber = 1 }, ObjAction.add);

        await using BunitContext context = CreateContext();
        IRenderedComponent<PlanningImplementationTaskCreationView> cut = context.Render<PlanningImplementationTaskCreationView>(parameters => parameters
            .Add(parameter => parameter.Display, true)
            .Add(parameter => parameter.RequestTask, requestTask)
            .Add(parameter => parameter.ImplementationTask, handler.ActImplTask)
            .Add(parameter => parameter.WfHandler, handler)
            .Add(parameter => parameter.DisplayChanged, _ => Task.CompletedTask));
        PlanningImplementationTaskDetails details = cut.FindComponent<PlanningImplementationTaskDetails>().Instance;
        PlanningImplTaskEditor editor = (PlanningImplTaskEditor)typeof(PlanningImplementationTaskDetails)
            .GetProperty("Editor", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(details)!;

        await cut.InvokeAsync(() => UiRequestWorkflowTest.InvokePrivateTask(details, "ReplaceNewTasksByDevices", new List<Device> { gatewayA, gatewayB }));
        List<WfImplTask> drafts = UiRequestWorkflowTest.GetMember<List<WfImplTask>>(cut.Instance, "implementationTasks");
        drafts[1].FreeText = "edited B";
        // the gateways are selected again from the task of gateway A
        handler.SelectImplTask(drafts[0], ObjAction.edit);
        List<int> offeredAfterFirstSelection = [.. editor.AvailableDevices().Select(device => device.Id)];
        await cut.InvokeAsync(() => UiRequestWorkflowTest.InvokePrivateTask(details, "ReplaceNewTasksByDevices", new List<Device> { gatewayA, gatewayB, gatewayC }));
        await cut.InvokeAsync(() => UiRequestWorkflowTest.InvokePrivateTask(cut.Instance, "Save"));
        List<WfImplTask> saved = requestTask.ImplementationTasks;
        List<Device> gateways = [gatewayA, gatewayB, gatewayC];

        Assert.Multiple(() =>
        {
            Assert.That(offeredAfterFirstSelection, Is.EquivalentTo((List<int>)[8, 9, 10]));
            Assert.That(saved.Select(task => task.DeviceId), Is.EqualTo(new List<int?> { 8, 9, 10 }));
            Assert.That(saved.Select(task => task.ManagementId), Is.EqualTo(new List<int?> { 4, 5, 4 }));
            Assert.That(saved[1].FreeText, Is.EqualTo("edited B"), "the edits of a gateway still selected are kept");
            for (int index = 0; index < saved.Count; index++)
            {
                Assert.That(WfImplTaskTargetManagementResolver.TryResolveManagementId(requestTask, saved[index], gateways[index], out int managementId), Is.True);
                Assert.That(managementId, Is.EqualTo(gateways[index].Management.Id));
            }
        });
    }

    [Test]
    public static async Task PlanningImplementationTaskCreationView_ChangedManagementRestrictsTheGatewaysOfferedNext()
    {
        (PlanningImplTaskEditor editor, WfHandler handler, WfReqTask requestTask, List<WfImplTask> drafts, BunitContext context,
            IRenderedComponent<PlanningImplementationTaskCreationView> cut) = RenderUnrestrictedCreation();
        await using BunitContext disposedContext = context;

        await cut.InvokeAsync(() => editor.OpenManagement(drafts[0], requestTask));
        await cut.InvokeAsync(() => editor.SaveManagement(handler.Managements[0]));
        await cut.InvokeAsync(() => editor.OpenDevice(drafts[0], requestTask));
        List<int> offeredForFirst = OfferedDevices(editor);
        await cut.InvokeAsync(() => editor.SaveDevices([handler.Devices[0]]));

        await cut.InvokeAsync(() => editor.OpenManagement(drafts[0], requestTask));
        await cut.InvokeAsync(() => editor.SaveManagement(handler.Managements[1]));
        int? deviceAfterChange = drafts[0].DeviceId;
        await cut.InvokeAsync(() => editor.OpenDevice(drafts[0], requestTask));
        List<int> offeredForSecond = OfferedDevices(editor);
        await cut.InvokeAsync(() => editor.SaveDevices([]));
        int? managementAfterEmptySelection = drafts[0].ManagementId;

        await cut.InvokeAsync(() => editor.OpenManagement(drafts[0], requestTask));
        await cut.InvokeAsync(() => editor.SaveManagement(null));
        await cut.InvokeAsync(() => editor.OpenDevice(drafts[0], requestTask));
        List<int> offeredAfterClearing = OfferedDevices(editor);

        Assert.Multiple(() =>
        {
            Assert.That(offeredForFirst, Is.EquivalentTo((List<int>)[41, 42]));
            Assert.That(deviceAfterChange, Is.Null);
            Assert.That(offeredForSecond, Is.EquivalentTo((List<int>)[51]));
            Assert.That(managementAfterEmptySelection, Is.EqualTo(5), "the chosen management is not reset to the former one");
            Assert.That(offeredAfterClearing, Is.EquivalentTo((List<int>)[41, 42, 51]));
        });
    }

    [Test]
    public static async Task PlanningImplementationTaskCreationView_ManagementOfAGatewayDoesNotRestrictTheSelection()
    {
        (PlanningImplTaskEditor editor, WfHandler handler, WfReqTask requestTask, List<WfImplTask> drafts, BunitContext context,
            IRenderedComponent<PlanningImplementationTaskCreationView> cut) = RenderUnrestrictedCreation();
        await using BunitContext disposedContext = context;

        await cut.InvokeAsync(() => editor.OpenDevice(drafts[0], requestTask));
        await cut.InvokeAsync(() => editor.SaveDevices([handler.Devices[0], handler.Devices[1], handler.Devices[2]]));
        // saving the management the first task has from its gateway changes nothing
        await cut.InvokeAsync(() => editor.OpenManagement(drafts[0], requestTask));
        await cut.InvokeAsync(() => editor.SaveManagement(handler.Managements[0]));
        List<int> offeredAfterSameManagement = OfferedDevices(editor);
        // the third task moves to management 4, the first two stay there; then the first one moves away from the second
        await cut.InvokeAsync(() => editor.OpenManagement(drafts[2], requestTask));
        await cut.InvokeAsync(() => editor.SaveManagement(handler.Managements[0]));
        List<int> offeredOnOneManagement = OfferedDevices(editor);
        await cut.InvokeAsync(() => editor.OpenManagement(drafts[0], requestTask));
        await cut.InvokeAsync(() => editor.SaveManagement(handler.Managements[1]));
        List<int> offeredWithMixedDrafts = OfferedDevices(editor);

        Assert.Multiple(() =>
        {
            Assert.That(offeredAfterSameManagement, Is.EquivalentTo((List<int>)[41, 42, 51]));
            Assert.That(offeredOnOneManagement, Is.EquivalentTo((List<int>)[41, 42]));
            Assert.That(offeredWithMixedDrafts, Is.EquivalentTo((List<int>)[41, 42, 51]), "the draft on the other management is not dropped");
            Assert.That(drafts[1].DeviceId, Is.EqualTo(42));
        });
    }

    private static List<int> OfferedDevices(PlanningImplTaskEditor editor) => [.. editor.AvailableDevices().Select(device => device.Id)];

    /// <summary>
    /// Renders the creation dialog of an access request without management: gateways 41 and 42 belong to management 4,
    /// gateway 51 to management 5.
    /// </summary>
    private static (PlanningImplTaskEditor Editor, WfHandler Handler, WfReqTask RequestTask, List<WfImplTask> Drafts, BunitContext Context,
        IRenderedComponent<PlanningImplementationTaskCreationView> Cut) RenderUnrestrictedCreation()
    {
        string taskType = WfTaskType.access.ToString();
        Management managementA = new() { Id = 4, Name = "Management A" };
        Management managementB = new() { Id = 5, Name = "Management B" };
        WfReqTask requestTask = new() { Id = 11, TicketId = 7, TaskType = taskType, StateId = 1 };
        WfHandler handler = UiRequestWorkflowTest.CreateWorkflowHandler(WorkflowPhases.planning, taskType, new WfTicket { Id = 7, Tasks = [requestTask] });
        handler.Managements.AddRange([managementA, managementB]);
        handler.Devices.AddRange([
            new Device { Id = 41, Name = "gw-a1", Management = managementA },
            new Device { Id = 42, Name = "gw-a2", Management = managementA },
            new Device { Id = 51, Name = "gw-b", Management = managementB }]);
        handler.SelectReqTask(requestTask, ObjAction.display);
        handler.SelectImplTask(new WfImplTask(requestTask, false) { TaskNumber = 1 }, ObjAction.add);

        BunitContext context = CreateContext();
        IRenderedComponent<PlanningImplementationTaskCreationView> cut = context.Render<PlanningImplementationTaskCreationView>(parameters => parameters
            .Add(parameter => parameter.Display, true)
            .Add(parameter => parameter.RequestTask, requestTask)
            .Add(parameter => parameter.ImplementationTask, handler.ActImplTask)
            .Add(parameter => parameter.WfHandler, handler)
            .Add(parameter => parameter.DisplayChanged, _ => Task.CompletedTask));
        PlanningImplementationTaskDetails details = cut.FindComponent<PlanningImplementationTaskDetails>().Instance;
        PlanningImplTaskEditor editor = (PlanningImplTaskEditor)typeof(PlanningImplementationTaskDetails)
            .GetProperty("Editor", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(details)!;
        List<WfImplTask> drafts = UiRequestWorkflowTest.GetMember<List<WfImplTask>>(cut.Instance, "implementationTasks");
        return (editor, handler, requestTask, drafts, context, cut);
    }

    [Test]
    public static async Task PlanningImplementationTaskCreationView_KeepsUnsavedTasksOpen()
    {
        string taskType = WfTaskType.access.ToString();
        Management management = new() { Id = 4, Name = "Management A" };
        Device first = new() { Id = 8, Name = "gw-a", Management = management };
        // the request task is beyond the planning phase, so no task is saved
        WfReqTask requestTask = new() { Id = 11, TicketId = 7, TaskType = taskType, StateId = 1000, ManagementId = management.Id };
        WfHandler handler = UiRequestWorkflowTest.CreateWorkflowHandler(WorkflowPhases.planning, taskType, new WfTicket { Id = 7, Tasks = [requestTask] });
        handler.Devices.Add(first);
        handler.SelectReqTask(requestTask, ObjAction.display);
        handler.SelectImplTask(new WfImplTask(requestTask, false) { TaskNumber = 1, DeviceId = first.Id }, ObjAction.add);
        bool? displayChanged = null;
        bool parentReset = false;

        await using BunitContext context = CreateContext();
        IRenderedComponent<PlanningImplementationTaskCreationView> cut = context.Render<PlanningImplementationTaskCreationView>(parameters => parameters
            .Add(parameter => parameter.Display, true)
            .Add(parameter => parameter.RequestTask, requestTask)
            .Add(parameter => parameter.ImplementationTask, handler.ActImplTask)
            .Add(parameter => parameter.WfHandler, handler)
            .Add(parameter => parameter.DisplayChanged, value =>
            {
                displayChanged = value;
                return Task.CompletedTask;
            })
            .Add(parameter => parameter.ResetParent, () =>
            {
                parentReset = true;
                return Task.CompletedTask;
            }));

        await cut.InvokeAsync(() => UiRequestWorkflowTest.InvokePrivateTask(cut.Instance, "Save"));

        Assert.Multiple(() =>
        {
            Assert.That(requestTask.ImplementationTasks, Is.Empty);
            Assert.That(UiRequestWorkflowTest.GetMember<List<WfImplTask>>(cut.Instance, "implementationTasks"), Has.Count.EqualTo(1));
            Assert.That(displayChanged, Is.Null);
            Assert.That(parentReset, Is.False);
        });
    }

    [TestCase(true)]
    [TestCase(false)]
    public static async Task PlanningImplementationTaskCreationView_ReportsRefusedTargetAndStaysOpen(bool targetIgnored)
    {
        const int kRequestManagementId = 21;
        WfReqTask requestTask = new() { Id = 11, TaskType = WfTaskType.generic.ToString(), ManagementId = kRequestManagementId };
        WfHandler handler = UiRequestWorkflowTest.CreateWorkflowHandler(
            WorkflowPhases.planning,
            requestTask.TaskType,
            new WfTicket { Id = 7, Tasks = [requestTask] });
        handler.IgnoredInWorkflows = new WorkflowIgnoreList(targetIgnored ? [kRequestManagementId] : [], []);
        handler.SelectReqTask(requestTask, ObjAction.display);
        handler.SelectImplTask(new WfImplTask(requestTask, false) { TaskNumber = 1 }, ObjAction.add);
        bool? displayChanged = null;
        bool parentReset = false;
        Exception? reportedException = null;

        await using BunitContext context = CreateContext();
        string saveTitle = context.Services.GetRequiredService<UserConfig>().GetText("save_task");
        // the task details below report their own loading errors through the same callback; only saving is checked
        Action<Exception?, string, string, bool> displayMessage = (exception, title, _, _) =>
        {
            if (title == saveTitle)
            {
                reportedException = exception;
            }
        };
        IRenderedComponent<PlanningImplementationTaskCreationView> cut = context.Render<PlanningImplementationTaskCreationView>(parameters => parameters
            .AddCascadingValue(displayMessage)
            .Add(parameter => parameter.Display, true)
            .Add(parameter => parameter.RequestTask, requestTask)
            .Add(parameter => parameter.WfHandler, handler)
            .Add(parameter => parameter.DisplayChanged, value =>
            {
                displayChanged = value;
                return Task.CompletedTask;
            })
            .Add(parameter => parameter.ResetParent, () =>
            {
                parentReset = true;
                return Task.CompletedTask;
            }));

        await cut.Find("button.btn-primary").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

        using (Assert.EnterMultipleScope())
        {
            if (targetIgnored)
            {
                Assert.That(reportedException, Is.InstanceOf<InvalidOperationException>());
                Assert.That(reportedException?.Message, Is.EqualTo(handler.userConfig.GetText("E8020")));
                Assert.That(requestTask.ImplementationTasks, Is.Empty);
                Assert.That(displayChanged, Is.Null, "the dialog stays open to choose another target");
                Assert.That(parentReset, Is.False);
                Assert.That(cut.Find("button.btn-primary").HasAttribute("disabled"), Is.False);
            }
            else
            {
                Assert.That(reportedException, Is.Null);
                Assert.That(requestTask.ImplementationTasks, Has.Count.EqualTo(1));
                Assert.That(displayChanged, Is.False);
                Assert.That(parentReset, Is.True);
            }
        }
    }

    [Test]
    public static async Task PlanningImplementationTaskCreationView_IgnoresConcurrentSave()
    {
        string taskType = WfTaskType.access.ToString();
        WfReqTask requestTask = new() { Id = 11, TicketId = 7, TaskType = taskType, StateId = 1 };
        WfTicket ticket = new() { Id = 7, Tasks = [requestTask] };
        WfHandler handler = UiRequestWorkflowTest.CreateWorkflowHandler(WorkflowPhases.planning, taskType, ticket);
        WfImplTask implementationTask = new(requestTask, false) { TaskNumber = 1 };
        handler.SelectReqTask(requestTask, ObjAction.display);
        handler.SelectImplTask(implementationTask, ObjAction.add);

        TaskCompletionSource insertStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseInsert = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ImplTaskCreationApiConnection apiConnection = new(ticket)
        {
            InsertStarted = insertStarted,
            ReleaseInsert = releaseInsert
        };
        SetImplTaskCreationDbAccess(handler, apiConnection);

        await using BunitContext context = CreateContext();
        IRenderedComponent<PlanningImplementationTaskCreationView> cut = context.Render<PlanningImplementationTaskCreationView>(parameters => parameters
            .Add(parameter => parameter.Display, true)
            .Add(parameter => parameter.RequestTask, requestTask)
            .Add(parameter => parameter.ImplementationTask, implementationTask)
            .Add(parameter => parameter.WfHandler, handler));

        Task firstSave = await UiRequestWorkflowTest.StartPrivateTask(cut, "Save");
        await insertStarted.Task;
        Task secondSave = await UiRequestWorkflowTest.StartPrivateTask(cut, "Save");

        Assert.That(apiConnection.InsertCount, Is.EqualTo(1));
        Assert.That(requestTask.ImplementationTasks, Is.Empty);
        Assert.That(cut.Find("button.btn-primary").HasAttribute("disabled"), Is.True);
        Assert.That(cut.Markup, Does.Contain("spinner-border"));

        releaseInsert.SetResult();
        await Task.WhenAll(firstSave, secondSave);

        Assert.That(requestTask.ImplementationTasks, Has.Count.EqualTo(1));
        Assert.That(requestTask.ImplementationTasks.Single().StateId, Is.EqualTo(requestTask.StateId));
    }

    private static void SetImplTaskCreationDbAccess(WfHandler handler, SimulatedApiConnection apiConnection)
    {
        ActionHandler actionHandler = new(apiConnection, handler);
        WfDbAccess dbAccess = new(
            DefaultInit.DoNothing,
            new SimulatedUserConfig(),
            apiConnection,
            actionHandler,
            false,
            WorkflowPhases.planning);
        UiRequestWorkflowTest.SetMember(handler, "dbAcc", dbAccess);
    }

}
