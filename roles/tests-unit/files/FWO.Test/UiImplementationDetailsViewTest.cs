using Bunit;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Workflow;
using FWO.Services.Workflow;
using FWO.Ui.Pages.Request;
using FWO.Ui.Services;
using NUnit.Framework;
using System.Reflection;

namespace FWO.Test;

/// <summary>
/// The card and list views of the implementation phase: like the review views read-only with the configured actions, but
/// without the uids of the implemented rules and without the four eyes principle.
/// </summary>
[TestFixture]
internal sealed class UiImplementationDetailsViewTest
{
    private const string kAccessTable = UiReviewDetailsViewTest.kAccessTable;
    private const int kStateInPhase = UiReviewDetailsViewTest.kStateInPhase;
    private const int kStateAfterPhase = UiReviewDetailsViewTest.kStateAfterPhase;

    private static IRenderedComponent<PlanningDetailsView> RenderImplementationView(BunitContext context, WfHandler handler, bool listView)
    {
        return UiReviewDetailsViewTest.RenderView(context, handler, listView, readOnlyContent: true, showImplementedRules: false);
    }

    [Test]
    public async Task ImplementationCardView_ShowsNoImplementedRuleUidsAndNoEditing()
    {
        await using BunitContext context = UiReviewDetailsViewTest.CreateContext();
        WfHandler handler = UiReviewDetailsViewTest.CreateHandler(WorkflowPhases.implementation, kStateInPhase, "uid-1");

        IRenderedComponent<PlanningDetailsView> cut = RenderImplementationView(context, handler, listView: false);

        Assert.Multiple(() =>
        {
            Assert.That(cut.Markup, Does.Not.Contain("implemented_rule_uids"));
            Assert.That(cut.Markup, Does.Not.Contain("uid-1"));
            Assert.That(cut.FindAll("button.btn-danger"), Is.Empty);
            Assert.That(cut.FindAll("button.btn-success"), Is.Empty);
            Assert.That(cut.FindAll(".card-body button.btn-secondary"), Is.Empty);
        });
    }

    [Test]
    public async Task ImplementationCardView_OffersImplementationTaskActionsAlthoughTheRequestTaskLeftThePhase()
    {
        await using BunitContext context = UiReviewDetailsViewTest.CreateContext();
        WfHandler handler = UiReviewDetailsViewTest.CreateHandler(WorkflowPhases.implementation, kStateAfterPhase);
        await UiReviewDetailsViewTest.AddImplementationTaskAction(handler);

        IRenderedComponent<PlanningDetailsView> cut = RenderImplementationView(context, handler, listView: false);

        Assert.That(UiReviewDetailsViewTest.ButtonsWithText(cut, UiReviewDetailsViewTest.kImplementationActionText), Has.Count.EqualTo(1));
    }

    [Test]
    public async Task ImplementationListView_StartsWithTheImplementationTasksWithoutImplementedRuleUidsAndEditing()
    {
        await using BunitContext context = UiReviewDetailsViewTest.CreateContext();
        WfHandler handler = UiReviewDetailsViewTest.CreateHandler(WorkflowPhases.implementation, kStateInPhase, "uid-1");
        await UiReviewDetailsViewTest.AddImplementationTaskAction(handler);

        IRenderedComponent<PlanningDetailsView> cut = RenderImplementationView(context, handler, listView: true);
        PlanningTaskListView listView = cut.FindComponent<PlanningTaskListView>().Instance;

        Assert.Multiple(() =>
        {
            Assert.That(UiRequestWorkflowTest.GetMember<PlanningTaskListMode>(listView, "mode"), Is.EqualTo(PlanningTaskListMode.ImplementationTasks));
            Assert.That(cut.FindAll($"{kAccessTable} th[data-column-key=\"{PlanningTaskListRowBuilder.kImplementedRuleUids}\"]"), Is.Empty);
            Assert.That(cut.Find(kAccessTable).TextContent, Does.Not.Contain("uid-1"));
            Assert.That(cut.FindAll("button.planning-task-list-add"), Is.Empty);
            Assert.That(cut.FindAll("button.planning-task-list-delete"), Is.Empty);
            Assert.That(cut.FindAll("button.task-list-edit"), Is.Empty);
            Assert.That(UiReviewDetailsViewTest.ButtonsWithText(cut, UiReviewDetailsViewTest.kImplementationActionText), Has.Count.EqualTo(1));
        });
    }

    [Test]
    public void WorkflowTaskActions_ImplementationTaskOnlyNeedsItsOwnStateInTheImplementationPhase()
    {
        WfHandler handler = UiReviewDetailsViewTest.CreateHandler(WorkflowPhases.implementation, kStateAfterPhase);
        WfReqTask requestTask = handler.ActTicket.Tasks[0];
        WfImplTask implementationTask = requestTask.ImplementationTasks[0];

        Assert.Multiple(() =>
        {
            Assert.That(WorkflowTaskActions.CanActOnImplementationTaskInPhase(handler, implementationTask), Is.True);
            Assert.That(WorkflowTaskActions.CanChangeImplementationTask(handler, implementationTask, requestTask), Is.False);
        });
    }

    [TestCase(WorkflowPhases.implementation, ImplementerEditMode.CardView, true, true)]
    [TestCase(WorkflowPhases.implementation, ImplementerEditMode.ListView, true, true)]
    [TestCase(WorkflowPhases.implementation, ImplementerEditMode.Classic, true, false)]
    [TestCase(WorkflowPhases.implementation, ImplementerEditMode.CardView, false, false)]
    [TestCase(WorkflowPhases.review, ImplementerEditMode.CardView, true, false)]
    public void DisplayTicket_UsesImplementationDetailsViewOnlyForEditedImplementationTicketsOutsideClassicMode(WorkflowPhases phase,
        ImplementerEditMode mode, bool editTicketMode, bool expected)
    {
        UiRequestWorkflowTest.RequestWorkflowUserConfig userConfig = new() { ReqImplementerEditMode = mode };
        WfHandler handler = new() { ActTicket = new WfTicket { Editable = true }, EditTicketMode = editTicketMode };
        DisplayTicket component = UiRequestWorkflowTest.CreateDisplayTicket(handler, phase, userConfig: userConfig);

        Assert.Multiple(() =>
        {
            Assert.That(UiRequestWorkflowTest.GetMember<bool>(component, "UseImplementationDetailsView"), Is.EqualTo(expected));
            Assert.That(UiRequestWorkflowTest.GetMember<bool>(component, "UseTaskDetailsView"), Is.EqualTo(expected));
        });
    }

    [TestCase(WorkflowPhases.implementation, ImplementerEditMode.ListView, ReviewerEditMode.CardView, true)]
    [TestCase(WorkflowPhases.implementation, ImplementerEditMode.CardView, ReviewerEditMode.ListView, false)]
    [TestCase(WorkflowPhases.review, ImplementerEditMode.CardView, ReviewerEditMode.ListView, true)]
    [TestCase(WorkflowPhases.review, ImplementerEditMode.ListView, ReviewerEditMode.CardView, false)]
    public void DisplayTicket_TakesTheListViewFromTheSettingOfThePhase(WorkflowPhases phase, ImplementerEditMode implementerMode,
        ReviewerEditMode reviewerMode, bool expected)
    {
        UiRequestWorkflowTest.RequestWorkflowUserConfig userConfig = new()
        {
            ReqImplementerEditMode = implementerMode,
            ReqReviewerEditMode = reviewerMode
        };
        WfHandler handler = new() { ActTicket = new WfTicket { Editable = true }, EditTicketMode = true };
        DisplayTicket component = UiRequestWorkflowTest.CreateDisplayTicket(handler, phase, userConfig: userConfig);

        Assert.That(UiRequestWorkflowTest.GetMember<bool>(component, "ImplementationListView"), Is.EqualTo(expected));
    }

    [TestCase(ImplementerEditMode.CardView, true)]
    [TestCase(ImplementerEditMode.ListView, true)]
    [TestCase(ImplementerEditMode.Classic, false)]
    public void DisplayTicketTable_OpensTheTaskDetailsViewForImplementationTicketsOutsideClassicMode(ImplementerEditMode mode, bool expected)
    {
        DisplayTicketTable component = UiRequestWorkflowTest.CreateTicketTable(new WfHandler(), WorkflowPhases.implementation);
        UiRequestWorkflowTest.SetMember(component, "userConfig", new UiRequestWorkflowTest.RequestWorkflowUserConfig { ReqImplementerEditMode = mode });

        Assert.That(UiRequestWorkflowTest.GetMember<bool>(component, "UseTaskDetailsView"), Is.EqualTo(expected));
    }

    [TestCase(ImplementerEditMode.CardView, false, true)]
    [TestCase(ImplementerEditMode.ListView, false, true)]
    [TestCase(ImplementerEditMode.Classic, false, false)]
    [TestCase(ImplementerEditMode.CardView, true, false)]
    public void RequestImplementations_OpensTicketsOfTheTaskListInTheImplementationViewOutsideClassicMode(ImplementerEditMode mode,
        bool readOnly, bool expected)
    {
        RequestImplementations component = CreateImplementationPage(mode,
            UiReviewDetailsViewTest.CreateHandler(WorkflowPhases.implementation, kStateInPhase));
        UiRequestWorkflowTest.GetMember<WfHandler>(component, "wfHandler").ReadOnlyMode = readOnly;

        Assert.That(UiRequestWorkflowTest.GetMember<bool>(component, "UseImplementationView"), Is.EqualTo(expected));
    }

    [Test]
    public async Task RequestImplementations_ContinueImplementTaskOpensItsTicketInTheImplementationView()
    {
        WfHandler handler = UiReviewDetailsViewTest.CreateHandler(WorkflowPhases.implementation, kStateInPhase);
        WfImplTask implementationTask = handler.ActTicket.Tasks[0].ImplementationTasks[0];
        implementationTask.CurrentHandler = handler.userConfig.User;
        handler.ActTicket = new WfTicket();
        RequestImplementations component = CreateImplementationPage(ImplementerEditMode.CardView, handler);

        await UiRequestCoverageTest.InvokePrivateTask(typeof(RequestImplementations), component, "ContinueImplementTask", implementationTask);

        Assert.Multiple(() =>
        {
            Assert.That(UiRequestWorkflowTest.GetMember<bool>(component, "openImplementationView"), Is.True);
            Assert.That(handler.DisplayImplTaskMode, Is.False);
            Assert.That(handler.ActTicket.Id, Is.EqualTo(7));
            Assert.That(handler.EditTicketMode, Is.True);
        });
    }

    [Test]
    public async Task RequestImplementations_OpensTheTicketForEditingAlsoForThePlanner()
    {
        WfHandler handler = UiReviewDetailsViewTest.CreateHandler(WorkflowPhases.implementation, kStateInPhase);
        handler.userConfig.ReqReviewFourEyes = true;
        handler.userConfig.User.Dn = "uid=planner,ou=users,dc=fworch,dc=internal";
        handler.ActTicket.Tasks[0].SetAddInfo(AdditionalInfoKeys.Planner, handler.userConfig.User.Dn);
        RequestImplementations component = CreateImplementationPage(ImplementerEditMode.CardView, handler);

        await UiRequestCoverageTest.InvokePrivateTask(typeof(RequestImplementations), component, "OpenTicketInImplementationView",
            handler.ActTicket.Tasks[0].ImplementationTasks[0]);

        Assert.Multiple(() =>
        {
            Assert.That(UiRequestWorkflowTest.GetMember<bool>(component, "openImplementationView"), Is.True);
            Assert.That(handler.EditTicketMode, Is.True);
            Assert.That(handler.IsBlockedByFourEyes(handler.ActTicket), Is.False);
        });
    }

    [Test]
    public async Task RequestImplementations_OpensNoTicketForATaskWithoutVisibleTicket()
    {
        WfHandler handler = UiReviewDetailsViewTest.CreateHandler(WorkflowPhases.implementation, kStateInPhase);
        handler.DisplayImplTaskMode = true;
        RequestImplementations component = CreateImplementationPage(ImplementerEditMode.ListView, handler);

        await UiRequestCoverageTest.InvokePrivateTask(typeof(RequestImplementations), component, "OpenTicketInImplementationView",
            new WfImplTask { TicketId = 99 });

        Assert.Multiple(() =>
        {
            Assert.That(UiRequestWorkflowTest.GetMember<bool>(component, "openImplementationView"), Is.False);
            Assert.That(handler.DisplayImplTaskMode, Is.False);
            Assert.That(handler.EditTicketMode, Is.False);
        });
    }

    [Test]
    public async Task RequestImplementations_ResetImplementationTicketClosesTheTicket()
    {
        WfHandler handler = UiReviewDetailsViewTest.CreateHandler(WorkflowPhases.implementation, kStateInPhase);
        handler.EditTicketMode = true;
        RequestImplementations component = CreateImplementationPage(ImplementerEditMode.CardView, handler);
        UiRequestWorkflowTest.SetMember(component, "openImplementationView", true);

        await UiRequestCoverageTest.InvokePrivateTask(typeof(RequestImplementations), component, "ResetImplementationTicket");

        Assert.Multiple(() =>
        {
            Assert.That(UiRequestWorkflowTest.GetMember<bool>(component, "openImplementationView"), Is.False);
            Assert.That(handler.EditTicketMode, Is.False);
        });
    }

    [TestCase(WorkflowPhases.implementation, true, false, true, TestName = "Linked implementation ticket")]
    [TestCase(WorkflowPhases.review, true, false, true, TestName = "Linked review ticket")]
    [TestCase(WorkflowPhases.planning, true, false, true, TestName = "Linked planning ticket")]
    [TestCase(WorkflowPhases.implementation, false, false, false, TestName = "No linked ticket")]
    [TestCase(WorkflowPhases.implementation, true, true, false, TestName = "Ticket overview")]
    public void DisplayTicketTable_OpensATicketOfADirectLinkInTheTaskDetailsView(WorkflowPhases phase, bool editTicketMode, bool overview,
        bool expected)
    {
        DisplayTicketTable component = UiRequestWorkflowTest.CreateTicketTable(new WfHandler { EditTicketMode = editTicketMode }, phase);
        UiRequestWorkflowTest.SetMember(component, "userConfig", new UiRequestWorkflowTest.RequestWorkflowUserConfig
        {
            ReqPlannerEditMode = PlannerEditMode.ListView,
            ReqImplementerEditMode = ImplementerEditMode.CardView,
            ReqReviewerEditMode = ReviewerEditMode.CardView
        });
        UiRequestWorkflowTest.SetMember(component, nameof(DisplayTicketTable.Overview), overview);

        typeof(DisplayTicketTable).GetMethod("OnInitialized", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(component, null);

        Assert.That(UiRequestWorkflowTest.GetMember<bool>(component, "openApprovalTaskDetails"), Is.EqualTo(expected));
    }

    [Test]
    public void DisplayTicketTable_OpensATicketOfADirectLinkClassicallyInClassicMode()
    {
        DisplayTicketTable component = UiRequestWorkflowTest.CreateTicketTable(new WfHandler { EditTicketMode = true }, WorkflowPhases.implementation);
        UiRequestWorkflowTest.SetMember(component, "userConfig", new UiRequestWorkflowTest.RequestWorkflowUserConfig());

        typeof(DisplayTicketTable).GetMethod("OnInitialized", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(component, null);

        Assert.That(UiRequestWorkflowTest.GetMember<bool>(component, "openApprovalTaskDetails"), Is.False);
    }

    [TestCase(Roles.Implementer, true)]
    [TestCase(Roles.Admin, false)]
    public async Task RequestImplementations_OpensATicketOfADirectLinkInTheImplementationView(string role, bool takesOver)
    {
        WfHandler handler = UiReviewDetailsViewTest.CreateHandler(WorkflowPhases.implementation, kStateInPhase);
        WfImplTask implementationTask = handler.ActTicket.Tasks[0].ImplementationTasks[0];
        implementationTask.CurrentHandler = new UiUser { DbId = 99 };
        handler.EditTicketMode = true;
        RequestImplementations component = CreateImplementationPage(ImplementerEditMode.ListView, handler);
        UiRequestWorkflowTest.GetMember<UserConfig>(component, "userConfig").User.Roles = [role];

        await UiRequestCoverageTest.InvokePrivateTask(typeof(RequestImplementations), component, "OpenLinkedTicketInImplementationView",
            implementationTask);

        Assert.Multiple(() =>
        {
            Assert.That(UiRequestWorkflowTest.GetMember<bool>(component, "openImplementationView"), Is.True);
            Assert.That(handler.DisplayImplTaskMode, Is.False);
            Assert.That(handler.EditTicketMode, Is.True);
            Assert.That(handler.ActImplTask.CurrentHandler?.DbId, takesOver ? Is.EqualTo(handler.userConfig.User.DbId) : Is.Not.EqualTo(handler.userConfig.User.DbId));
        });
    }

    private static RequestImplementations CreateImplementationPage(ImplementerEditMode mode, WfHandler handler)
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = UiRequestCoverageTest.CreateUserConfig(Roles.Implementer);
        userConfig.ReqImplementerEditMode = mode;
        RequestImplementations component = new();
        UiRequestWorkflowTest.SetMember(component, "userConfig", userConfig);
        UiRequestWorkflowTest.SetMember(component, "wfHandler", handler);
        UiRequestWorkflowTest.SetMember(component, "view", ImplTaskPageView.ImplementationTasks);
        return component;
    }
}
