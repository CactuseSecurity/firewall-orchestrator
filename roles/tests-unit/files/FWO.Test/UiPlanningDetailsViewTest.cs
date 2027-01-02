using Bunit;
using AngleSharp.Dom;
using FWO.Api.Client;
using FWO.Config.Api;
using FWO.Data.Workflow;
using FWO.Services.Workflow;
using FWO.Ui.Pages.Request;
using FWO.Ui.Services;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace FWO.Test;

[TestFixture]
internal sealed class UiPlanningDetailsViewTest
{
    private static readonly object[] kNoArguments = [];
    private static readonly List<string> kTitlesInExpectedOrder = ["first access", "second access", "generic first by id", "object task"];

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
    public static void PlanningDetailsView_FiltersReadOnlyAndStateChangingActions()
    {
        WfHandler handler = new()
        {
            ReadOnlyMode = true,
            ActTicket = new WfTicket { Editable = true }
        };
        PlanningDetailsView component = new();
        UiRequestWorkflowTest.SetMember(component, nameof(PlanningDetailsView.WfHandler), handler);
        WfStateAction readOnlyAction = new()
        {
            ActionType = StateActionTypes.TrafficPathAnalysis.ToString()
        };
        WfStateAction changingAction = new()
        {
            ActionType = StateActionTypes.SetAlert.ToString()
        };

        bool readOnlyVisible = UiRequestWorkflowTest.InvokePrivateBool(component, "CanShowOfferedAction", readOnlyAction);
        bool changingVisible = UiRequestWorkflowTest.InvokePrivateBool(component, "CanShowOfferedAction", changingAction);

        Assert.Multiple(() =>
        {
            Assert.That(readOnlyVisible, Is.True);
            Assert.That(changingVisible, Is.False);
        });
    }

    [Test]
    public static void PlanningDetailsView_InitializesRequestDetailsCollapsedAndTogglesIndependently()
    {
        WfReqTask first = new() { Id = 11, TaskType = WfTaskType.access.ToString() };
        WfReqTask second = new() { Id = 12, TaskType = WfTaskType.generic.ToString() };
        PlanningDetailsView component = new();
        UiRequestWorkflowTest.SetMember(component, nameof(PlanningDetailsView.Display), true);
        UiRequestWorkflowTest.SetMember(component, nameof(PlanningDetailsView.WfHandler), new WfHandler
        {
            ActTicket = new WfTicket { Id = 7, Tasks = [first, second] }
        });

        UiRequestWorkflowTest.GetPrivateMethod(typeof(PlanningDetailsView), "OnParametersSet").Invoke(component, kNoArguments);

        Assert.Multiple(() =>
        {
            Assert.That(UiRequestWorkflowTest.InvokePrivateBool(component, "RequestTaskDetailsExpanded", first), Is.False);
            Assert.That(UiRequestWorkflowTest.InvokePrivateBool(component, "RequestTaskDetailsExpanded", second), Is.False);
        });

        object[] firstTaskArgument = [first];
        UiRequestWorkflowTest.GetPrivateMethod(typeof(PlanningDetailsView), "ToggleRequestTaskDetails").Invoke(component, firstTaskArgument);

        Assert.Multiple(() =>
        {
            Assert.That(UiRequestWorkflowTest.InvokePrivateBool(component, "RequestTaskDetailsExpanded", first), Is.True);
            Assert.That(UiRequestWorkflowTest.InvokePrivateBool(component, "RequestTaskDetailsExpanded", second), Is.False);
        });
    }

    [Test]
    public static async Task PlanningDetailsView_PreparesImplementationCreationAndDeleteActions()
    {
        WfImplTask existing = new() { Id = 21, TaskNumber = 3, TaskType = WfTaskType.access.ToString() };
        WfReqTask requestTask = new()
        {
            Id = 11,
            TaskType = WfTaskType.access.ToString(),
            ManagementId = 4,
            ImplementationTasks = [existing]
        };
        WfHandler handler = UiRequestWorkflowTest.CreateWorkflowHandler(
            WorkflowPhases.planning,
            requestTask.TaskType,
            new WfTicket { Id = 7, Tasks = [requestTask] });
        await using BunitContext context = CreateContext();
        IRenderedComponent<PlanningDetailsView> rendered = context.Render<PlanningDetailsView>(parameters => parameters
            .Add(parameter => parameter.Display, false)
            .Add(parameter => parameter.WfHandler, handler));
        PlanningDetailsView component = rendered.Instance;

        await UiRequestWorkflowTest.InvokePrivateTask(component, "OpenImplementationTaskCreation", requestTask);
        Assert.Multiple(() =>
        {
            Assert.That(UiRequestWorkflowTest.GetMember<bool>(component, "displayImplementationTaskCreation"), Is.True);
            Assert.That(handler.ActImplTask.TaskNumber, Is.EqualTo(4));
            Assert.That(handler.ActImplTask.ManagementId, Is.EqualTo(4));
        });

        await UiRequestWorkflowTest.InvokePrivateTask(component, "OpenDeleteConfirmation", existing);
        Assert.That(handler.DisplayDeleteImplTaskMode, Is.True);
    }

    [Test]
    public static async Task PlanningDetailsView_PollsTheRulePositionsOfAllItsImplementationTasksWhileShown()
    {
        WfImplTask pending = new() { Id = 21, RulePositioningStatus = FWO.Data.RulePositioning.RulePositioningTaskStatus.kPending };
        WfImplTask other = new() { Id = 22 };
        WfReqTask first = new() { Id = 11, TaskType = WfTaskType.access.ToString(), ImplementationTasks = [pending] };
        WfReqTask second = new() { Id = 12, TaskType = WfTaskType.access.ToString(), ImplementationTasks = [other] };
        WfHandler handler = UiRequestWorkflowTest.CreateWorkflowHandler(
            WorkflowPhases.planning,
            first.TaskType,
            new WfTicket { Id = 7, Tasks = [first, second] });
        await using BunitContext context = CreateContext();
        IRenderedComponent<PlanningDetailsView> rendered = context.Render<PlanningDetailsView>(parameters => parameters
            .Add(parameter => parameter.Display, false)
            .Add(parameter => parameter.WfHandler, handler));

        RulePositionPolling polling = rendered.FindComponent<RulePositionPolling>().Instance;
        await rendered.InvokeAsync(polling.Changed);

        Assert.Multiple(() =>
        {
            Assert.That(polling.Active, Is.False);
            Assert.That(polling.IsPolling, Is.False, "nothing is read while the view is hidden");
            Assert.That(polling.ImplementationTasks, Is.EqualTo(new[] { pending, other }));
        });
    }

    [Test]
    public static async Task PlanningDetailsView_HidesMutationActionsOutsideActionableStates()
    {
        string taskType = WfTaskType.access.ToString();
        WfImplTask implementationTask = new() { Id = 21, TaskType = taskType, StateId = 1 };
        WfReqTask requestTask = new()
        {
            Id = 11,
            TaskType = taskType,
            StateId = 1,
            ImplementationTasks = [implementationTask]
        };
        WfHandler handler = UiRequestWorkflowTest.CreateWorkflowHandler(
            WorkflowPhases.planning,
            taskType,
            new WfTicket { Id = 7, Tasks = [requestTask] });

        await using BunitContext context = CreateContext();
        IRenderedComponent<PlanningDetailsView> rendered = context.Render<PlanningDetailsView>(parameters => parameters
            .Add(parameter => parameter.Display, false)
            .Add(parameter => parameter.WfHandler, handler));
        PlanningDetailsView component = rendered.Instance;

        Assert.Multiple(() =>
        {
            Assert.That(UiRequestWorkflowTest.InvokePrivateBool(component, "CanMutateRequestTask", requestTask), Is.True);
            Assert.That(UiRequestWorkflowTest.InvokePrivateBool(component, "CanMutateImplementationTask", implementationTask), Is.True);
        });

        requestTask.StateId = 10;
        Assert.That(UiRequestWorkflowTest.InvokePrivateBool(component, "CanMutateRequestTask", requestTask), Is.False);

        requestTask.StateId = 1;
        implementationTask.StateId = 10;
        Assert.That(UiRequestWorkflowTest.InvokePrivateBool(component, "CanMutateImplementationTask", implementationTask), Is.False);
    }

    [Test]
    public static async Task PlanningDetailsView_CardViewTogglesElementDisplayOfImplementationTasks()
    {
        string taskType = WfTaskType.access.ToString();
        WfReqTask requestTask = new()
        {
            Id = 11,
            TaskType = taskType,
            StateId = 1,
            ImplementationTasks = [new WfImplTask { Id = 21, ReqTaskId = 11, TaskType = taskType, StateId = 1 }]
        };
        WfHandler handler = UiRequestWorkflowTest.CreateWorkflowHandler(WorkflowPhases.planning, taskType,
            new WfTicket { Id = 7, Tasks = [requestTask] });
        await using BunitContext context = CreateContext();
        IRenderedComponent<PlanningDetailsView> cut = context.Render<PlanningDetailsView>(parameters => parameters
            .Add(parameter => parameter.Display, true)
            .Add(parameter => parameter.WfHandler, handler));

        Assert.Multiple(() =>
        {
            Assert.That(cut.FindAll("button.planning-task-display-toggle"), Has.Count.EqualTo(1));
            Assert.That(cut.Find("button.planning-task-display-toggle").InnerHtml, Does.Contain("technical_view"));
            Assert.That(cut.FindComponent<PlanningImplementationTaskDetails>().Instance.ElementDisplayMode,
                Is.EqualTo(ApprovalTaskElementDisplayMode.Resolved));
        });

        cut.Find("button.planning-task-display-toggle").Click();

        Assert.Multiple(() =>
        {
            Assert.That(cut.Find("button.planning-task-display-toggle").InnerHtml, Does.Contain("unresolved_groups_view"));
            Assert.That(cut.FindComponent<PlanningImplementationTaskDetails>().Instance.ElementDisplayMode,
                Is.EqualTo(ApprovalTaskElementDisplayMode.Technical));
        });
    }

    [Test]
    public static async Task PlanningDetailsView_CardViewOffersElementDisplayToggleForRuleTasks()
    {
        string taskType = WfTaskType.rule_modify.ToString();
        WfReqTask requestTask = new() { Id = 11, TaskType = taskType, StateId = 1 };
        WfHandler handler = UiRequestWorkflowTest.CreateWorkflowHandler(WorkflowPhases.planning, taskType,
            new WfTicket { Id = 7, Tasks = [requestTask] });
        await using BunitContext context = CreateContext();

        IRenderedComponent<PlanningDetailsView> cut = context.Render<PlanningDetailsView>(parameters => parameters
            .Add(parameter => parameter.Display, true)
            .Add(parameter => parameter.WfHandler, handler));

        Assert.That(cut.FindAll("button.planning-task-display-toggle"), Has.Count.EqualTo(1));
    }

    [Test]
    public static async Task PlanningDetailsView_CardViewOffersNoElementDisplayToggleWithoutAccessTasks()
    {
        string taskType = WfTaskType.generic.ToString();
        WfReqTask requestTask = new() { Id = 11, TaskType = taskType, StateId = 1 };
        WfHandler handler = UiRequestWorkflowTest.CreateWorkflowHandler(WorkflowPhases.planning, taskType,
            new WfTicket { Id = 7, Tasks = [requestTask] });
        await using BunitContext context = CreateContext();

        IRenderedComponent<PlanningDetailsView> cut = context.Render<PlanningDetailsView>(parameters => parameters
            .Add(parameter => parameter.Display, true)
            .Add(parameter => parameter.WfHandler, handler));

        Assert.That(cut.FindAll("button.planning-task-display-toggle"), Is.Empty);
    }

    [Test]
    public static void PlanningDetailsView_HeaderUsesTicketMetadata()
    {
        WfReqTask task = new() { Id = 11, Title = "Allow web", StateId = 2, TaskType = WfTaskType.access.ToString() };
        PlanningDetailsView component = new();
        SimulatedUserConfig userConfig = new();
        UiRequestWorkflowTest.SetMember(component, "userConfig", userConfig);
        UiRequestWorkflowTest.SetMember(component, nameof(PlanningDetailsView.States), new WfStateDict());
        WfHandler handler = new()
        {
            ActTicket = new WfTicket { Id = 7, Title = "Firewall change", Tasks = [task] }
        };
        UiRequestWorkflowTest.SetMember(component, nameof(PlanningDetailsView.WfHandler), handler);

        string planningTitle = UiRequestWorkflowTest.GetMember<string>(component, "PlanningViewTitle");

        Assert.Multiple(() =>
        {
            Assert.That(planningTitle, Does.Contain("7"));
            Assert.That(planningTitle, Does.Contain("Firewall change"));
        });
    }

    [Test]
    public static async Task PlanningDetailsView_RendersRequestAndImplementationHeadersWithDetailsCollapsed()
    {
        WfReqTask requestTask = new()
        {
            Id = 11,
            Title = "Allow web",
            TaskType = WfTaskType.generic.ToString(),
            ImplementationTasks =
            [
                new WfImplTask { Id = 21, TaskType = WfTaskType.generic.ToString(), FreeText = "implementation" }
            ]
        };
        WfHandler handler = new()
        {
            ActTicket = new WfTicket { Id = 7, Title = "Firewall change", Tasks = [requestTask] }
        };

        await using BunitContext context = CreateContext();
        IRenderedComponent<PlanningDetailsView> cut = context.Render<PlanningDetailsView>(parameters => parameters
            .Add(parameter => parameter.Display, true)
            .Add(parameter => parameter.WfHandler, handler));

        Assert.Multiple(() =>
        {
            Assert.That(cut.Markup, Does.Contain("Allow web"));
            Assert.That(cut.Markup, Does.Contain("implementation"));
            Assert.That(cut.Markup, Does.Contain("btn-light"));
        });
    }

    [Test]
    public static async Task PlanningDetailsView_ShowsAccessTasksFirst()
    {
        WfHandler handler = new()
        {
            ActTicket = new WfTicket
            {
                Id = 7,
                Tasks =
                [
                    new WfReqTask { Id = 3, Title = "generic first by id", TaskType = WfTaskType.generic.ToString() },
                    new WfReqTask { Id = 8, Title = "second access", TaskType = WfTaskType.access.ToString() },
                    new WfReqTask { Id = 5, Title = "object task", TaskType = WfTaskType.object_create.ToString() },
                    new WfReqTask { Id = 6, Title = "first access", TaskType = WfTaskType.access.ToString() }
                ]
            }
        };

        await using BunitContext context = CreateContext();
        IRenderedComponent<PlanningDetailsView> cut = context.Render<PlanningDetailsView>(parameters => parameters
            .Add(parameter => parameter.Display, true)
            .Add(parameter => parameter.WfHandler, handler));

        string markup = cut.Markup;
        List<int> positions = [.. kTitlesInExpectedOrder.Select(title => markup.IndexOf(title, StringComparison.Ordinal))];
        Assert.Multiple(() =>
        {
            Assert.That(positions, Has.All.GreaterThanOrEqualTo(0));
            Assert.That(positions, Is.Ordered);
        });
    }

    [Test]
    public static async Task PlanningDetailsView_ShowsBundleAsOneCardWithImplementationTasksOfAllItsTasks()
    {
        string taskType = WfTaskType.access.ToString();
        WfReqTask first = new()
        {
            Id = 11,
            Title = "bundled access",
            StateId = 1,
            TaskType = taskType,
            Elements = [new WfReqElement { Field = ElemFieldType.source.ToString(), Name = "client-a", IpString = "10.0.0.1" }],
            ImplementationTasks = [new WfImplTask { Id = 21, ReqTaskId = 11, StateId = 1, TaskType = taskType }]
        };
        WfReqTask second = new()
        {
            Id = 13,
            Title = "bundled access 2",
            StateId = 1,
            TaskType = taskType,
            Elements = [new WfReqElement { Field = ElemFieldType.source.ToString(), Name = "client-b", IpString = "10.0.0.2" }],
            ImplementationTasks = [new WfImplTask { Id = 23, ReqTaskId = 13, StateId = 1, TaskType = taskType }]
        };
        first.SetAddInfo(AdditionalInfoKeys.FlowBundleId, "bundle-1");
        second.SetAddInfo(AdditionalInfoKeys.FlowBundleId, "bundle-1");
        WfHandler handler = UiRequestWorkflowTest.CreateWorkflowHandler(WorkflowPhases.planning, taskType,
            new WfTicket { Id = 7, Tasks = [first, second] });

        await using BunitContext context = CreateContext();
        SimulatedUserConfig userConfig = (SimulatedUserConfig)context.Services.GetRequiredService<UserConfig>();
        userConfig.ReqConsiderBundling = true;
        userConfig.ReqDisplayBundledTasksAsOne = true;
        IRenderedComponent<PlanningDetailsView> cut = context.Render<PlanningDetailsView>(parameters => parameters
            .Add(parameter => parameter.Display, true)
            .Add(parameter => parameter.WfHandler, handler));

        Assert.Multiple(() =>
        {
            Assert.That(cut.Markup, Does.Contain(": 11, 13"));
            Assert.That(cut.Markup, Does.Contain(": 21<"));
            Assert.That(cut.Markup, Does.Contain(": 23<"));
            Assert.That(cut.Markup, Does.Not.Contain("bundled access 2"));
            Assert.That(cut.FindAll("span.badge-secondary").Select(badge => badge.TextContent), Does.Contain("2"));
            Assert.That(cut.FindComponents<PlanningImplementationTaskDetails>(), Has.Count.EqualTo(2));
        });

        IElement addButton = cut.Find("button.btn-success.ml-2");
        addButton.Click();

        WfReqTask creationRequestTask = UiRequestWorkflowTest.GetMember<WfReqTask>(cut.Instance, "creationRequestTask");
        Assert.Multiple(() =>
        {
            Assert.That(UiRequestWorkflowTest.GetMember<bool>(cut.Instance, "displayImplementationTaskCreation"), Is.True);
            Assert.That(creationRequestTask.Id, Is.EqualTo(first.Id));
            Assert.That(creationRequestTask.Elements, Has.Count.EqualTo(2));
            Assert.That(handler.ActImplTask.ReqTaskId, Is.EqualTo(first.Id));
            Assert.That(handler.ActImplTask.TaskNumber, Is.EqualTo(1));
        });
    }

    [Test]
    public static async Task PlanningDetailsView_RendersAllRequestTaskBodyVariantsAfterExpansion()
    {
        List<WfReqTask> tasks =
        [
            new WfReqTask { Id = 1, Title = "access task", TaskType = WfTaskType.access.ToString() },
            new WfReqTask { Id = 2, Title = "group task", TaskType = WfTaskType.group_create.ToString() },
            new WfReqTask { Id = 3, Title = "generic task", TaskType = WfTaskType.generic.ToString() },
            new WfReqTask { Id = 4, Title = "interface task", TaskType = WfTaskType.new_interface.ToString() },
            new WfReqTask { Id = 5, Title = "object task", TaskType = WfTaskType.object_create.ToString() }
        ];
        WfHandler handler = new()
        {
            ActTicket = new WfTicket { Id = 7, Title = "Firewall change", Tasks = tasks }
        };

        await using BunitContext context = CreateContext();
        IRenderedComponent<PlanningDetailsView> cut = context.Render<PlanningDetailsView>(parameters => parameters
            .Add(parameter => parameter.Display, true)
            .Add(parameter => parameter.WfHandler, handler));

        foreach (WfReqTask task in tasks)
        {
            object[] taskArguments = [task];
            UiRequestWorkflowTest.GetPrivateMethod(typeof(PlanningDetailsView), "ToggleRequestTaskDetails")
                .Invoke(cut.Instance, taskArguments);
        }
        cut.Render();

        Assert.Multiple(() =>
        {
            Assert.That(cut.Markup, Does.Contain("access task"));
            Assert.That(cut.Markup, Does.Contain("group task"));
            Assert.That(cut.Markup, Does.Contain("generic task"));
            Assert.That(cut.Markup, Does.Contain("interface task"));
            Assert.That(cut.Markup, Does.Contain("object task"));
        });
    }

    [Test]
    public static async Task PlanningDetailsView_CloseInvokesBothParentCallbacks()
    {
        bool? displayChanged = null;
        bool closed = false;
        await using BunitContext context = CreateContext();
        IRenderedComponent<PlanningDetailsView> cut = context.Render<PlanningDetailsView>(parameters => parameters
            .Add(parameter => parameter.Display, true)
            .Add(parameter => parameter.DisplayChanged, value =>
            {
                displayChanged = value;
                return Task.CompletedTask;
            })
            .Add(parameter => parameter.Closed, () =>
            {
                closed = true;
                return Task.CompletedTask;
            }));

        await cut.Find("button.btn-primary").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

        Assert.Multiple(() =>
        {
            Assert.That(displayChanged, Is.False);
            Assert.That(closed, Is.True);
        });
    }

    [Test]
    public static async Task PlanningDetailsView_ResetClearsImplementationActionsAndRefreshesParent()
    {
        WfHandler handler = new()
        {
            DisplayImplTaskMode = true,
            EditImplTaskMode = true,
            AddImplTaskMode = true,
            DisplayDeleteImplTaskMode = true
        };
        bool parentReset = false;
        PlanningDetailsView component = new();
        UiRequestWorkflowTest.SetMember(component, nameof(PlanningDetailsView.WfHandler), handler);
        UiRequestWorkflowTest.SetMember(component, nameof(PlanningDetailsView.ResetParent), () =>
        {
            parentReset = true;
            return Task.CompletedTask;
        });

        await UiRequestWorkflowTest.InvokePrivateTask(component, "Reset");

        Assert.Multiple(() =>
        {
            Assert.That(handler.DisplayImplTaskMode, Is.False);
            Assert.That(handler.EditImplTaskMode, Is.False);
            Assert.That(handler.AddImplTaskMode, Is.False);
            Assert.That(handler.DisplayDeleteImplTaskMode, Is.False);
            Assert.That(parentReset, Is.True);
        });
    }

}
