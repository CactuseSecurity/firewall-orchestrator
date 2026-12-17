using Bunit;
using FWO.Basics;
using FWO.Api.Client;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Workflow;
using FWO.Services.Workflow;
using FWO.Ui.Pages.Request;
using FWO.Ui.Services;
using FWO.Ui.Shared;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace FWO.Test;

[TestFixture]
internal sealed class UiReviewDetailsViewTest
{
    internal const string kAccessTable = ".planning-task-list[data-table=\"Access\"]";
    internal const string kImplementationActionText = "Review done";
    internal const int kStateInPhase = 1;
    internal const int kStateAfterPhase = 20;

    internal static BunitContext CreateContext()
    {
        BunitContext context = new();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig());
        context.Services.AddSingleton<DomEventService>();
        context.Services.AddSingleton<ApiConnection>(new SimulatedApiConnection());
        return context;
    }

    /// <summary>Creates a ticket with an access task and its implementation task in the given phase.</summary>
    /// <param name="phase">The phase of the handler.</param>
    /// <param name="requestStateId">The state of the request task; the implementation task is always within the phase.</param>
    /// <param name="ruleUids">The uids of the implemented rules.</param>
    internal static WfHandler CreateHandler(WorkflowPhases phase, int requestStateId, params string[] ruleUids)
    {
        string taskType = WfTaskType.access.ToString();
        Management management = new() { Id = 4, Name = "Management A" };
        WfImplTask implementationTask = new()
        {
            Id = 21,
            ReqTaskId = 11,
            TicketId = 7,
            Title = "impl access",
            StateId = kStateInPhase,
            TaskType = taskType,
            ManagementId = management.Id,
            ImplElements = [new WfImplElement { Field = ElemFieldType.source.ToString(), Name = "impl-client", IpString = "10.0.0.5" }]
        };
        implementationTask.SetImplementedRuleUids(ruleUids);
        WfReqTask accessTask = new()
        {
            Id = 11,
            Title = "review access",
            StateId = requestStateId,
            TaskType = taskType,
            Elements = [new WfReqElement { Field = ElemFieldType.source.ToString(), Name = "client-a", IpString = "10.0.0.1" }],
            ImplementationTasks = [implementationTask]
        };
        WfHandler handler = UiRequestWorkflowTest.CreateWorkflowHandler(phase, taskType, new WfTicket { Id = 7, Tasks = [accessTask] });
        handler.Managements.Add(management);
        return handler;
    }

    internal static async Task AddImplementationTaskAction(WfHandler handler)
    {
        handler.ActionHandler = new ActionHandler(new SimulatedApiConnection(), handler);
        await handler.ActionHandler.Init(
        [
            new WfState
            {
                Id = kStateInPhase,
                Actions =
                [
                    new WfStateActionDataHelper
                    {
                        Action = new WfStateAction
                        {
                            Event = StateActionEvents.OfferButton.ToString(),
                            ActionType = StateActionTypes.DoNothing.ToString(),
                            Scope = WfObjectScopes.ImplementationTask.ToString(),
                            ButtonText = kImplementationActionText
                        }
                    }
                ]
            }
        ]);
    }

    /// <summary>Renders the view; the review shows read-only content with the implemented rules.</summary>
    /// <param name="listStartsWithRequestTasks">Whether the list view starts with all tasks; by default as configured by
    /// default: the planning with all tasks, the implementation and the review with the implementation tasks only.</param>
    internal static IRenderedComponent<PlanningDetailsView> RenderView(BunitContext context, WfHandler handler, bool listView,
        bool readOnlyContent, bool showImplementedRules, bool? listStartsWithRequestTasks = null)
    {
        return context.Render<PlanningDetailsView>(parameters => parameters
            .Add(parameter => parameter.Display, true)
            .Add(parameter => parameter.ListView, listView)
            .Add(parameter => parameter.ReadOnlyContent, readOnlyContent)
            .Add(parameter => parameter.ListStartsWithRequestTasks, listStartsWithRequestTasks ?? !readOnlyContent)
            .Add(parameter => parameter.ShowImplementedRules, showImplementedRules)
            .Add(parameter => parameter.Phase, handler.Phase)
            .Add(parameter => parameter.WfHandler, handler)
            .Add(parameter => parameter.States, new WfStateDict { Name = { [kStateInPhase] = "Review" } }));
    }

    internal static List<AngleSharp.Dom.IElement> ButtonsWithText(IRenderedComponent<PlanningDetailsView> cut, string text) =>
        [.. cut.FindAll("button").Where(button => button.TextContent.Trim() == text)];

    [Test]
    public async Task ReviewCardView_ShowsImplementedRuleUidsAndNoEditing()
    {
        await using BunitContext context = CreateContext();
        WfHandler handler = CreateHandler(WorkflowPhases.review, kStateInPhase, "uid-1", "uid-2");

        IRenderedComponent<PlanningDetailsView> cut = RenderView(context, handler, listView: false, readOnlyContent: true, showImplementedRules: true);

        Assert.Multiple(() =>
        {
            Assert.That(cut.Markup, Does.Contain("implemented_rule_uids"));
            Assert.That(cut.Markup, Does.Contain("uid-1, uid-2"));
            Assert.That(cut.FindAll("button.btn-danger"), Is.Empty);
            Assert.That(cut.FindAll("button.btn-success"), Is.Empty);
            Assert.That(cut.FindAll(".card-body button.btn-secondary"), Is.Empty);
        });
    }

    [Test]
    public async Task PlanningCardView_OffersEditingButNoImplementedRuleUids()
    {
        await using BunitContext context = CreateContext();
        WfHandler handler = CreateHandler(WorkflowPhases.planning, kStateInPhase, "uid-1");

        IRenderedComponent<PlanningDetailsView> cut = RenderView(context, handler, listView: false, readOnlyContent: false, showImplementedRules: false);

        Assert.Multiple(() =>
        {
            Assert.That(cut.Markup, Does.Not.Contain("implemented_rule_uids"));
            Assert.That(cut.FindAll("button.btn-danger"), Is.Not.Empty);
            Assert.That(cut.FindAll("button.btn-success"), Is.Not.Empty);
            Assert.That(cut.FindAll(".card-body button.btn-secondary"), Is.Not.Empty);
        });
    }

    [Test]
    public async Task ReviewCardView_OffersImplementationTaskActionsAlthoughTheRequestTaskLeftThePhase()
    {
        await using BunitContext context = CreateContext();
        WfHandler reviewHandler = CreateHandler(WorkflowPhases.review, kStateAfterPhase);
        await AddImplementationTaskAction(reviewHandler);
        WfHandler planningHandler = CreateHandler(WorkflowPhases.planning, kStateAfterPhase);
        await AddImplementationTaskAction(planningHandler);

        IRenderedComponent<PlanningDetailsView> review = RenderView(context, reviewHandler, listView: false, readOnlyContent: true, showImplementedRules: true);
        IRenderedComponent<PlanningDetailsView> planning = RenderView(context, planningHandler, listView: false, readOnlyContent: false, showImplementedRules: false);

        Assert.Multiple(() =>
        {
            Assert.That(ButtonsWithText(review, kImplementationActionText), Has.Count.EqualTo(1));
            Assert.That(ButtonsWithText(planning, kImplementationActionText), Is.Empty);
        });
    }

    [Test]
    public async Task ReviewListView_ShowsImplementedRuleUidsColumnAndNoEditing()
    {
        await using BunitContext context = CreateContext();
        WfHandler handler = CreateHandler(WorkflowPhases.review, kStateInPhase, "uid-1", "uid-2");
        await AddImplementationTaskAction(handler);

        IRenderedComponent<PlanningDetailsView> cut = RenderView(context, handler, listView: true, readOnlyContent: true, showImplementedRules: true);

        Assert.Multiple(() =>
        {
            Assert.That(cut.FindAll($"{kAccessTable} th[data-column-key=\"{PlanningTaskListRowBuilder.kImplementedRuleUids}\"]"), Has.Count.EqualTo(1));
            // the review list shows only the implementation tasks, so its rows are not marked as implementation task rows
            Assert.That(cut.Find(kAccessTable).TextContent, Does.Contain("uid-1").And.Contain("uid-2"));
            Assert.That(cut.FindAll("button.planning-task-list-add"), Is.Empty);
            Assert.That(cut.FindAll("button.planning-task-list-delete"), Is.Empty);
            Assert.That(cut.FindAll("button.task-list-edit"), Is.Empty);
            Assert.That(ButtonsWithText(cut, kImplementationActionText), Has.Count.EqualTo(1));
        });
    }

    [TestCase(WorkflowPhases.review, false, PlanningTaskListMode.ImplementationTasks)]
    [TestCase(WorkflowPhases.review, true, PlanningTaskListMode.AllTasks)]
    [TestCase(WorkflowPhases.planning, true, PlanningTaskListMode.AllTasks)]
    [TestCase(WorkflowPhases.planning, false, PlanningTaskListMode.ImplementationTasks)]
    public async Task ListView_StartsWithTheTasksConfiguredForThePhase(WorkflowPhases phase, bool withRequestTasks, PlanningTaskListMode expectedMode)
    {
        await using BunitContext context = CreateContext();
        WfHandler handler = CreateHandler(phase, kStateInPhase);
        bool review = phase == WorkflowPhases.review;

        IRenderedComponent<PlanningDetailsView> cut = RenderView(context, handler, listView: true, review, review, withRequestTasks);
        PlanningTaskListView listView = cut.FindComponent<PlanningTaskListView>().Instance;

        Assert.Multiple(() =>
        {
            Assert.That(UiRequestWorkflowTest.GetMember<PlanningTaskListMode>(listView, "mode"), Is.EqualTo(expectedMode));
            Assert.That(cut.FindAll($"{kAccessTable} tr.planning-task-list-impl-row"), withRequestTasks ? Is.Not.Empty : Is.Empty);
        });
    }

    [Test]
    public async Task PlanningListView_HasNoImplementedRuleUidsColumn()
    {
        await using BunitContext context = CreateContext();
        WfHandler handler = CreateHandler(WorkflowPhases.planning, kStateInPhase, "uid-1");

        IRenderedComponent<PlanningDetailsView> cut = RenderView(context, handler, listView: true, readOnlyContent: false, showImplementedRules: false);

        Assert.Multiple(() =>
        {
            Assert.That(cut.FindAll($"{kAccessTable} th[data-column-key=\"{PlanningTaskListRowBuilder.kImplementedRuleUids}\"]"), Is.Empty);
            Assert.That(cut.FindAll("button.planning-task-list-add"), Is.Not.Empty);
        });
    }

    [Test]
    public async Task ReviewView_IgnoresCreationAndDeletionOfImplementationTasks()
    {
        await using BunitContext context = CreateContext();
        WfHandler handler = CreateHandler(WorkflowPhases.review, kStateInPhase);
        IRenderedComponent<PlanningDetailsView> cut = RenderView(context, handler, listView: false, readOnlyContent: true, showImplementedRules: true);
        WfReqTask requestTask = handler.ActTicket.Tasks[0];

        await cut.InvokeAsync(() => UiRequestWorkflowTest.InvokePrivateTask(cut.Instance, "OpenImplementationTaskCreation", requestTask));
        await cut.InvokeAsync(() => UiRequestWorkflowTest.InvokePrivateTask(cut.Instance, "OpenDeleteConfirmation", requestTask.ImplementationTasks[0]));

        Assert.Multiple(() =>
        {
            Assert.That(UiRequestWorkflowTest.GetMember<bool>(cut.Instance, "displayImplementationTaskCreation"), Is.False);
            Assert.That(handler.DisplayDeleteImplTaskMode, Is.False);
        });
    }

    [Test]
    public async Task ReviewViews_EncodeImplementedRuleUids()
    {
        const string payload = "<b class=\"injected\">x</b>'\"";
        await using BunitContext context = CreateContext();

        IRenderedComponent<PlanningDetailsView> card = RenderView(context, CreateHandler(WorkflowPhases.review, kStateInPhase, payload),
            listView: false, readOnlyContent: true, showImplementedRules: true);
        IRenderedComponent<PlanningDetailsView> list = RenderView(context, CreateHandler(WorkflowPhases.review, kStateInPhase, payload),
            listView: true, readOnlyContent: true, showImplementedRules: true);

        Assert.Multiple(() =>
        {
            Assert.That(card.FindAll("b.injected"), Is.Empty);
            Assert.That(card.Markup, Does.Contain("&lt;b class="));
            Assert.That(card.Find(".card-body").TextContent, Does.Contain(payload));
            Assert.That(list.FindAll("b.injected"), Is.Empty);
            Assert.That(list.Find(kAccessTable).TextContent, Does.Contain(payload));
        });
    }

    [TestCase(WorkflowPhases.review, ReviewerEditMode.CardView, true, true)]
    [TestCase(WorkflowPhases.review, ReviewerEditMode.ListView, true, true)]
    [TestCase(WorkflowPhases.review, ReviewerEditMode.Classic, true, false)]
    [TestCase(WorkflowPhases.review, ReviewerEditMode.CardView, false, false)]
    [TestCase(WorkflowPhases.implementation, ReviewerEditMode.CardView, true, false)]
    public void DisplayTicket_UsesReviewDetailsViewOnlyForEditedReviewTicketsOutsideClassicMode(WorkflowPhases phase,
        ReviewerEditMode mode, bool editTicketMode, bool expected)
    {
        UiRequestWorkflowTest.RequestWorkflowUserConfig userConfig = new() { ReqReviewerEditMode = mode };
        WfHandler handler = new() { ActTicket = new WfTicket { Editable = true }, EditTicketMode = editTicketMode };
        DisplayTicket component = UiRequestWorkflowTest.CreateDisplayTicket(handler, phase, userConfig: userConfig);

        Assert.Multiple(() =>
        {
            Assert.That(UiRequestWorkflowTest.GetMember<bool>(component, "UseReviewDetailsView"), Is.EqualTo(expected));
            Assert.That(UiRequestWorkflowTest.GetMember<bool>(component, "UseTaskDetailsView"), Is.EqualTo(expected));
        });
    }

    [TestCase(ReviewerEditMode.CardView, true)]
    [TestCase(ReviewerEditMode.ListView, true)]
    [TestCase(ReviewerEditMode.Classic, false)]
    public void DisplayTicketTable_OpensTheTaskDetailsViewForReviewTicketsOutsideClassicMode(ReviewerEditMode mode, bool expected)
    {
        DisplayTicketTable component = UiRequestWorkflowTest.CreateTicketTable(new WfHandler(), WorkflowPhases.review);
        UiRequestWorkflowTest.SetMember(component, "userConfig", new UiRequestWorkflowTest.RequestWorkflowUserConfig { ReqReviewerEditMode = mode });

        Assert.That(UiRequestWorkflowTest.GetMember<bool>(component, "UseTaskDetailsView"), Is.EqualTo(expected));
    }

    [TestCase(ReviewerEditMode.CardView, false, true)]
    [TestCase(ReviewerEditMode.ListView, false, true)]
    [TestCase(ReviewerEditMode.Classic, false, false)]
    [TestCase(ReviewerEditMode.CardView, true, false)]
    public void RequestReviews_OpensTicketsOfTheTaskListInTheReviewViewOutsideClassicMode(ReviewerEditMode mode, bool readOnly, bool expected)
    {
        RequestReviews component = CreateReviewPage(mode, CreateHandler(WorkflowPhases.review, kStateInPhase));
        UiRequestWorkflowTest.GetMember<WfHandler>(component, "wfHandler").ReadOnlyMode = readOnly;

        Assert.That(UiRequestWorkflowTest.GetMember<bool>(component, "UseReviewView"), Is.EqualTo(expected));
    }

    [Test]
    public async Task RequestReviews_ContinueReviewTaskOpensItsTicketInTheReviewView()
    {
        WfHandler handler = CreateHandler(WorkflowPhases.review, kStateInPhase);
        WfImplTask implementationTask = handler.ActTicket.Tasks[0].ImplementationTasks[0];
        implementationTask.CurrentHandler = handler.userConfig.User;
        handler.ActTicket = new WfTicket();
        RequestReviews component = CreateReviewPage(ReviewerEditMode.CardView, handler);

        await UiRequestCoverageTest.InvokePrivateTask(typeof(RequestReviews), component, "ContinueReviewTask", implementationTask);

        Assert.Multiple(() =>
        {
            Assert.That(UiRequestWorkflowTest.GetMember<bool>(component, "openReviewView"), Is.True);
            Assert.That(handler.DisplayImplTaskMode, Is.False);
            Assert.That(handler.ActTicket.Id, Is.EqualTo(7));
            Assert.That(handler.EditTicketMode, Is.True);
        });
    }

    [Test]
    public async Task RequestReviews_OpensNoTicketForATaskWithoutVisibleTicket()
    {
        WfHandler handler = CreateHandler(WorkflowPhases.review, kStateInPhase);
        handler.DisplayImplTaskMode = true;
        RequestReviews component = CreateReviewPage(ReviewerEditMode.ListView, handler);

        await UiRequestCoverageTest.InvokePrivateTask(typeof(RequestReviews), component, "OpenTicketInReviewView",
            new WfImplTask { TicketId = 99 });

        Assert.Multiple(() =>
        {
            Assert.That(UiRequestWorkflowTest.GetMember<bool>(component, "openReviewView"), Is.False);
            Assert.That(handler.DisplayImplTaskMode, Is.False);
            Assert.That(handler.EditTicketMode, Is.False);
        });
    }

    [Test]
    public async Task RequestReviews_ResetReviewTicketClosesTheTicket()
    {
        WfHandler handler = CreateHandler(WorkflowPhases.review, kStateInPhase);
        handler.EditTicketMode = true;
        RequestReviews component = CreateReviewPage(ReviewerEditMode.CardView, handler);
        UiRequestWorkflowTest.SetMember(component, "openReviewView", true);

        await UiRequestCoverageTest.InvokePrivateTask(typeof(RequestReviews), component, "ResetReviewTicket");

        Assert.Multiple(() =>
        {
            Assert.That(UiRequestWorkflowTest.GetMember<bool>(component, "openReviewView"), Is.False);
            Assert.That(handler.EditTicketMode, Is.False);
        });
    }

    [TestCase(ReviewerEditMode.CardView, false, true, false)]
    [TestCase(ReviewerEditMode.CardView, true, false, true)]
    [TestCase(ReviewerEditMode.Classic, false, false, false)]
    public async Task RequestReviews_OpensATicketOfADirectLinkInTheReviewViewExceptForThePlanner(ReviewerEditMode mode, bool planner,
        bool expectedView, bool expectedDisplayOnly)
    {
        const string userDn = "uid=reviewer,ou=users,dc=fworch,dc=internal";
        WfHandler handler = CreateHandler(WorkflowPhases.review, kStateInPhase);
        handler.userConfig.ReqReviewFourEyes = true;
        handler.userConfig.User.Dn = userDn;
        handler.MasterStateMatrix.PhaseActive[WorkflowPhases.planning] = true;
        handler.ActTicket.Tasks[0].SetAddInfo(AdditionalInfoKeys.Planner, planner ? userDn : "uid=other,ou=users,dc=fworch,dc=internal");
        // as selected for editing by the direct link
        handler.SetTicketOpt(ObjAction.edit);
        RequestReviews component = CreateReviewPage(mode, handler);

        await UiRequestCoverageTest.InvokePrivateTask(typeof(RequestReviews), component, "OpenLinkedTicketInReviewView");

        Assert.Multiple(() =>
        {
            Assert.That(UiRequestWorkflowTest.GetMember<bool>(component, "openReviewView"), Is.EqualTo(expectedView));
            Assert.That(handler.EditTicketMode, Is.EqualTo(!expectedDisplayOnly));
            Assert.That(handler.DisplayTicketMode, Is.True);
        });
    }

    private static RequestReviews CreateReviewPage(ReviewerEditMode mode, WfHandler handler)
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = UiRequestCoverageTest.CreateUserConfig(Roles.Reviewer);
        userConfig.ReqReviewerEditMode = mode;
        RequestReviews component = new();
        UiRequestWorkflowTest.SetMember(component, "userConfig", userConfig);
        UiRequestWorkflowTest.SetMember(component, "wfHandler", handler);
        UiRequestWorkflowTest.SetMember(component, "view", ImplTaskPageView.ImplementationTasks);
        return component;
    }

    [Test]
    public void WorkflowTaskActions_ReviewedImplementationTaskOnlyNeedsItsOwnStateInThePhase()
    {
        WfHandler handler = CreateHandler(WorkflowPhases.review, kStateAfterPhase);
        WfReqTask requestTask = handler.ActTicket.Tasks[0];
        WfImplTask implementationTask = requestTask.ImplementationTasks[0];
        WfImplTask finishedTask = new() { TaskType = WfTaskType.access.ToString(), StateId = kStateAfterPhase };

        bool canActOnReviewedTask = WorkflowTaskActions.CanActOnImplementationTaskInPhase(handler, implementationTask);
        bool canChangeTask = WorkflowTaskActions.CanChangeImplementationTask(handler, implementationTask, requestTask);
        bool canActOnFinishedTask = WorkflowTaskActions.CanActOnImplementationTaskInPhase(handler, finishedTask);
        handler.ReadOnlyMode = true;
        bool canActReadOnly = WorkflowTaskActions.CanActOnImplementationTaskInPhase(handler, implementationTask);

        Assert.Multiple(() =>
        {
            Assert.That(canActOnReviewedTask, Is.True);
            Assert.That(canChangeTask, Is.False);
            Assert.That(canActOnFinishedTask, Is.False);
            Assert.That(canActReadOnly, Is.False);
        });
    }

    [Test]
    public void PlanningImplTaskDisplayLogic_JoinsImplementedRuleUidsWithoutBlanks()
    {
        WfImplTask implementationTask = new();
        implementationTask.SetImplementedRuleUids(["uid-1", "", " ", "uid-2"]);

        Assert.Multiple(() =>
        {
            Assert.That(PlanningImplTaskDisplayLogic.ImplementedRuleUids(implementationTask), Is.EqualTo("uid-1, uid-2"));
            Assert.That(PlanningImplTaskDisplayLogic.ImplementedRuleUids(new WfImplTask()), Is.Empty);
        });
    }

    [Test]
    public void WfImplTask_CopyKeepsImplementedRuleUids()
    {
        WfImplTask implementationTask = new();
        implementationTask.SetImplementedRuleUids(["uid-1"]);

        WfImplTask copy = new(implementationTask);

        Assert.That(copy.GetImplementedRuleUids(), Is.EqualTo(new List<string> { "uid-1" }));
    }
}
