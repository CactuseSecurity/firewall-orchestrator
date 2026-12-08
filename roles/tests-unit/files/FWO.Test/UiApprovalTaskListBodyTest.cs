using Bunit;
using FWO.Api.Client;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Workflow;
using FWO.Services.Workflow;
using FWO.Ui.Pages.Request;
using FWO.Ui.Services;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using System.Reflection;
using static FWO.Test.ApprovalComplianceTestHelper;
using static FWO.Test.UiRequestWorkflowTest;

namespace FWO.Test;

[TestFixture]
internal class UiApprovalTaskListBodyTest : UiSharedEditorTestBase
{
    [Test]
    public async Task ApprovalTaskDetailsView_ListViewRendersOneRowPerTask()
    {
        await using BunitContext context = CreateListContext();
        WfHandler handler = CreateHandler();

        IRenderedComponent<ApprovalTaskDetailsView> cut = RenderListView(context, handler);

        int sourceZonePosition = ColumnPosition(cut.Markup, "source_zone");
        int sourcePosition = ColumnPosition(cut.Markup, "source");
        Assert.Multiple(() =>
        {
            Assert.That(cut.FindAll(".card"), Is.Empty);
            Assert.That(cut.FindAll(".approval-task-list tbody tr"), Has.Count.EqualTo(2));
            Assert.That(cut.Markup, Does.Contain("list access"));
            Assert.That(cut.Markup, Does.Contain("list generic"));
            Assert.That(cut.Markup, Does.Contain("client-a"));
            Assert.That(sourceZonePosition, Is.GreaterThanOrEqualTo(0));
            Assert.That(sourceZonePosition, Is.LessThan(sourcePosition));
            Assert.That(cut.FindAll("button.approval-task-display-toggle"), Has.Count.EqualTo(1));
            Assert.That(cut.FindAll(".approval-task-list[data-table=\"Access\"] .fancy-table-topbar .task-list-header-buttons button.approval-task-display-toggle"),
                Has.Count.EqualTo(1));
            Assert.That(cut.FindAll(".approval-task-list[data-table=\"Other\"] .task-list-header-buttons"), Is.Empty);
            Assert.That(cut.FindAll(".approval-task-list[data-table=\"Access\"]"), Has.Count.EqualTo(1));
            Assert.That(cut.FindAll(".approval-task-list[data-table=\"Other\"]"), Has.Count.EqualTo(1));
            Assert.That(cut.FindAll(".approval-task-list[data-table=\"Address\"]"), Is.Empty);
            Assert.That(cut.FindAll(".approval-task-list[data-table=\"Service\"]"), Is.Empty);
            Assert.That(cut.Find(".approval-task-list[data-table=\"Access\"] .fancy-table-topbar .task-list-title").TextContent,
                Is.EqualTo("approval_list_access_tasks"));
        });
    }

    [Test]
    public async Task ApprovalTaskDetailsView_ListViewOpensEditorOnClickOfEditableCell()
    {
        await using BunitContext context = CreateListContext();
        SimulatedUserConfig userConfig = (SimulatedUserConfig)context.Services.GetRequiredService<UserConfig>();
        ApproverAllowedChangesConfig allowedChanges = new();
        allowedChanges.SetTaskField(WfTaskType.access, WorkflowEditableFieldKeys.Title, true);
        userConfig.ReqAllowedChangesByApprover = allowedChanges.ToConfigValue();
        WfHandler handler = CreateHandler();
        StateMatrixDict matrices = new();
        matrices.Matrices[WfTaskType.access.ToString()] = new StateMatrix { LowestInputState = 1, LowestEndState = 10 };
        matrices.Matrices[WfTaskType.generic.ToString()] = new StateMatrix { LowestInputState = 1, LowestEndState = 10 };
        SetMember(handler, "stateMatrixDict", matrices);

        IRenderedComponent<ApprovalTaskDetailsView> cut = RenderListView(context, handler);
        Assert.That(cut.FindAll("button.task-list-edit"), Has.Count.EqualTo(1));

        cut.Find("button.task-list-edit").Click();

        Assert.Multiple(() =>
        {
            Assert.That(GetMember<bool>(cut.Instance, "displayTextEditor"), Is.True);
            Assert.That(GetMember<string>(cut.Instance, "textEditorKey"), Is.EqualTo(WorkflowEditableFieldKeys.Title));
            Assert.That(GetMember<string>(cut.Instance, "textEditorValue"), Is.EqualTo("list access"));
        });
    }

    [Test]
    public async Task ApprovalTaskDetailsView_ListViewRendersMemberBadgesAtValueEnd()
    {
        await using BunitContext context = CreateListContext();
        WfReqTask groupTask = new()
        {
            Id = 73,
            StateId = 2,
            Title = "modify group",
            TaskType = WfTaskType.group_modify.ToString(),
            Elements =
            [
                new WfReqElement
                {
                    Field = ElemFieldType.source.ToString(),
                    Name = "removed-member",
                    GroupName = "grp",
                    IpString = "10.0.0.5",
                    RequestAction = RequestAction.delete.ToString()
                }
            ]
        };
        WfHandler handler = new() { ActTicket = new WfTicket { Id = 701, Tasks = [groupTask] } };

        IRenderedComponent<ApprovalTaskDetailsView> cut = RenderListView(context, handler);

        AngleSharp.Dom.IElement value = cut.Find(".approval-task-list[data-table=\"Address\"] .task-list-badge").ParentElement!;
        Assert.Multiple(() =>
        {
            Assert.That(value.Children, Has.Length.EqualTo(2));
            Assert.That(value.Children[0].TextContent, Does.StartWith("removed-member"));
            Assert.That(value.Children[1].ClassList, Does.Contain("task-list-badge").And.Contain("text-bg-danger"));
            Assert.That(value.Children[1].TextContent, Is.EqualTo("remove_member"));
        });
    }

    [Test]
    public async Task ApprovalTaskDetailsView_ListViewOffersNoEditorsWithoutAllowedChanges()
    {
        await using BunitContext context = CreateListContext();

        IRenderedComponent<ApprovalTaskDetailsView> cut = RenderListView(context, CreateHandler());

        Assert.Multiple(() =>
        {
            Assert.That(cut.FindAll("button.task-list-edit"), Is.Empty);
            Assert.That(cut.FindAll("button.btn-warning"), Is.Empty);
        });
    }

    [TestCase(PromotionMode.Task, true)]
    [TestCase(PromotionMode.Both, true)]
    [TestCase(PromotionMode.Ticket, false)]
    [TestCase(PromotionMode.ActionButtonsOnly, false)]
    public async Task ApprovalTaskDetailsView_ListViewShowsActionsColumnOnlyForTaskPromotion(PromotionMode mode, bool expected)
    {
        await using BunitContext context = CreateListContext();
        WfHandler handler = CreateHandler();
        handler.Phase = WorkflowPhases.approval;
        handler.MasterStateMatrix = new StateMatrix { PromotionMode = mode };

        IRenderedComponent<ApprovalTaskDetailsView> cut = RenderListView(context, handler);

        bool actionsShown = ColumnPosition(cut.Markup, "actions") >= 0;
        Assert.That(actionsShown, Is.EqualTo(expected));
    }

    [Test]
    public void DisplayTicket_UsesApprovalTaskDetailsViewForListView()
    {
        RequestWorkflowUserConfig userConfig = new() { ReqApprovalEditMode = ApprovalEditMode.ListView };
        DisplayTicket component = CreateDisplayTicket(new WfHandler(), WorkflowPhases.approval, userConfig: userConfig);

        Assert.That(GetMember<bool>(component, "UseApprovalTaskDetailsView"), Is.True);
    }

    [Test]
    public async Task ApprovalTaskDetailsView_ListViewShowsComplianceStatusWithReasons()
    {
        await using BunitContext context = CreateListContext();
        WfReqTask compliantTask = CheckableAccessTask(81, "allowed access");
        WfReqTask violatingTask = CheckableAccessTask(82, "forbidden access");
        WfHandler handler = new() { ActTicket = new WfTicket { Id = 801, Tasks = [compliantTask, violatingTask] } };
        Dictionary<long, RequestTaskComplianceResult> results = new()
        {
            [81] = new(81, true, NoReasons),
            [82] = new(82, false, kViolationReasons)
        };
        await AttachPolicyCheck(handler, context.Services.GetRequiredService<ApiConnection>(), new FixedResultPolicyChecker(results));

        IRenderedComponent<ApprovalTaskDetailsView> cut = RenderListView(context, handler);

        cut.WaitForAssertion(() => Assert.That(cut.FindAll(".approval-task-list-compliance"), Has.Count.EqualTo(2)));
        AngleSharp.Dom.IElement ok = cut.Find("span.approval-task-list-compliance");
        AngleSharp.Dom.IElement notAllowed = cut.Find("button.approval-task-list-compliance");
        Assert.Multiple(() =>
        {
            Assert.That(ColumnPosition(cut.Markup, "id"), Is.LessThan(ColumnPosition(cut.Markup, "compliance")));
            Assert.That(ColumnPosition(cut.Markup, "compliance"), Is.LessThan(ColumnPosition(cut.Markup, "task_type")));
            Assert.That(ok.ClassList, Does.Contain("btn-success"));
            Assert.That(ok.TextContent.Trim(), Is.EqualTo("approval_compliance_ok"));
            Assert.That(notAllowed.ClassList, Does.Contain("btn-danger"));
            Assert.That(notAllowed.TextContent.Trim(), Is.EqualTo("approval_compliance_not_allowed"));
            Assert.That(notAllowed.GetAttribute("title"), Is.EqualTo("forbidden service\nzone violation"));
            Assert.That(cut.FindAll(".approval-compliance-reasons"), Is.Empty);
        });

        notAllowed.Click();

        Assert.That(cut.FindAll(".approval-compliance-reasons li").Select(item => item.TextContent), Is.EqualTo(kViolationReasons));
    }

    [Test]
    public async Task ApprovalTaskDetailsView_ListViewShowsLaterAddedComplianceColumnAfterId()
    {
        await using BunitContext context = CreateListContext();
        WfReqTask task = CheckableAccessTask(83, "later checked access");
        WfHandler handler = new() { ActTicket = new WfTicket { Id = 802, Tasks = [task] } };
        IRenderedComponent<ApprovalTaskDetailsView> cut = RenderListView(context, handler);
        Assert.That(ColumnPosition(cut.Markup, "compliance"), Is.EqualTo(-1));

        Dictionary<long, RequestTaskComplianceResult> results = new() { [83] = new(83, true, NoReasons) };
        await AttachPolicyCheck(handler, context.Services.GetRequiredService<ApiConnection>(), new FixedResultPolicyChecker(results));
        handler.ActTicket = new WfTicket { Id = 803, Tasks = [task] };
        cut.Render(parameters => parameters.Add(p => p.WfHandler, handler));

        cut.WaitForAssertion(() => Assert.That(cut.FindAll(".approval-task-list-compliance"), Has.Count.EqualTo(1)));
        Assert.Multiple(() =>
        {
            Assert.That(ColumnPosition(cut.Markup, "id"), Is.LessThan(ColumnPosition(cut.Markup, "compliance")));
            Assert.That(ColumnPosition(cut.Markup, "compliance"), Is.LessThan(ColumnPosition(cut.Markup, "task_type")));
        });
    }

    [Test]
    public async Task ApprovalTaskDetailsView_CardViewShowsComplianceAtEndOfAccessTaskHeader()
    {
        await using BunitContext context = CreateListContext();
        WfReqTask violatingTask = CheckableAccessTask(84, "forbidden access");
        WfReqTask genericTask = new() { Id = 85, StateId = 2, Title = "generic", TaskType = WfTaskType.generic.ToString() };
        WfHandler handler = new() { ActTicket = new WfTicket { Id = 804, Tasks = [violatingTask, genericTask] } };
        Dictionary<long, RequestTaskComplianceResult> results = new() { [84] = new(84, false, kViolationReasons) };
        await AttachPolicyCheck(handler, context.Services.GetRequiredService<ApiConnection>(), new FixedResultPolicyChecker(results));

        IRenderedComponent<ApprovalTaskDetailsView> cut = context.Render<ApprovalTaskDetailsView>(parameters => parameters
            .Add(p => p.Display, true)
            .Add(p => p.WfHandler, handler)
            .Add(p => p.States, new WfStateDict { Name = { [2] = "Approval" } }));

        cut.WaitForAssertion(() => Assert.That(cut.FindAll("button.approval-compliance-button"), Has.Count.EqualTo(1)));
        AngleSharp.Dom.IElement button = cut.Find("button.approval-compliance-button");
        Assert.Multiple(() =>
        {
            Assert.That(button.ClassList, Does.Contain("btn-danger").And.Contain("btn-sm"));
            Assert.That(button.ParentElement!.LastElementChild!.ClassList, Does.Contain("approval-compliance-button"));
            Assert.That(button.ParentElement.TextContent, Does.Contain("forbidden access"));
        });

        button.Click();

        Assert.That(cut.FindAll(".approval-compliance-reasons li").Select(item => item.TextContent), Is.EqualTo(kViolationReasons));
    }

    [Test]
    public async Task ApprovalTaskDetailsView_ListViewHidesComplianceWithoutConditionalPolicyCheck()
    {
        await using BunitContext context = CreateListContext();
        WfHandler handler = CreateHandler();

        IRenderedComponent<ApprovalTaskDetailsView> cut = RenderListView(context, handler);

        Assert.Multiple(() =>
        {
            Assert.That(ColumnPosition(cut.Markup, "compliance"), Is.EqualTo(-1));
            Assert.That(cut.FindAll(".approval-task-list-compliance"), Is.Empty);
            Assert.That(cut.FindAll(".approval-compliance-recheck"), Is.Empty);
        });
    }

    [Test]
    public async Task ApprovalTaskDetailsView_ListViewRecheckChecksStoredOkAgainAndStoresTheChange()
    {
        await using BunitContext context = CreateListContext();
        WfReqTask task = CheckableAccessTask(86, "stored ok access");
        task.TicketId = 806;
        task.SetAddInfo(AdditionalInfoKeys.ComplianceOk, "true");
        WfHandler handler = new() { ActTicket = new WfTicket { Id = 806, Tasks = [task] } };
        FixedResultPolicyChecker checker = new(new Dictionary<long, RequestTaskComplianceResult> { [86] = new(86, false, kViolationReasons) });
        await AttachPolicyCheck(handler, context.Services.GetRequiredService<ApiConnection>(), checker);

        IRenderedComponent<ApprovalTaskDetailsView> cut = RenderListView(context, handler);

        cut.WaitForAssertion(() => Assert.That(cut.FindAll("span.approval-task-list-compliance.btn-success"), Has.Count.EqualTo(1)));
        Assert.That(checker.CheckCount, Is.Zero);

        cut.Find(".approval-task-list[data-table=\"Access\"] .fancy-table-topbar .task-list-header-buttons button.approval-compliance-recheck").Click();

        cut.WaitForAssertion(() => Assert.That(cut.FindAll("button.approval-task-list-compliance.btn-danger"), Has.Count.EqualTo(1)));
        Assert.Multiple(() =>
        {
            Assert.That(checker.CheckCount, Is.EqualTo(1));
            Assert.That(task.GetAddInfoValue(AdditionalInfoKeys.ComplianceOk), Is.EqualTo("false"));
        });
    }

    [Test]
    public async Task ApprovalTaskDetailsView_CardViewOffersRecheck()
    {
        await using BunitContext context = CreateListContext();
        WfReqTask task = CheckableAccessTask(87, "access");
        WfHandler handler = new() { ActTicket = new WfTicket { Id = 807, Tasks = [task] } };
        FixedResultPolicyChecker checker = new(new Dictionary<long, RequestTaskComplianceResult> { [87] = new(87, true, NoReasons) });
        await AttachPolicyCheck(handler, context.Services.GetRequiredService<ApiConnection>(), checker);

        IRenderedComponent<ApprovalTaskDetailsView> cut = context.Render<ApprovalTaskDetailsView>(parameters => parameters
            .Add(p => p.Display, true)
            .Add(p => p.WfHandler, handler)
            .Add(p => p.States, new WfStateDict { Name = { [2] = "Approval" } }));

        cut.WaitForAssertion(() => Assert.That(cut.FindAll("button.approval-compliance-recheck"), Has.Count.EqualTo(1)));
        cut.Find("button.approval-compliance-recheck").Click();

        cut.WaitForAssertion(() => Assert.That(checker.CheckCount, Is.EqualTo(2)));
    }

    [Test]
    public async Task ApprovalTaskDetailsView_ListViewFilterShowsOnlyNotAllowedAccessTasks()
    {
        await using BunitContext context = CreateListContext();
        WfHandler handler = await CreateFilterHandler(context, 808);

        IRenderedComponent<ApprovalTaskDetailsView> cut = RenderListView(context, handler);

        cut.WaitForAssertion(() => Assert.That(cut.FindAll(".approval-task-list-compliance"), Has.Count.EqualTo(2)));
        Assert.That(cut.Find("button.approval-compliance-filter").ClassList, Does.Contain("btn-outline-danger"));

        cut.Find(".approval-task-list[data-table=\"Access\"] .task-list-header-buttons button.approval-compliance-filter").Click();

        Assert.Multiple(() =>
        {
            Assert.That(cut.FindAll(".approval-task-list[data-table=\"Access\"] tbody tr"), Has.Count.EqualTo(1));
            Assert.That(cut.Markup, Does.Contain("forbidden access"));
            Assert.That(cut.Markup, Does.Not.Contain("allowed access</"));
            Assert.That(cut.Markup, Does.Contain("filter generic"));
            Assert.That(cut.Find("button.approval-compliance-filter").ClassList, Does.Contain("btn-danger"));
            Assert.That(cut.Find("button.approval-compliance-filter").GetAttribute("aria-pressed"), Is.EqualTo("true"));
        });

        cut.Find("button.approval-compliance-filter").Click();

        Assert.That(cut.FindAll(".approval-task-list[data-table=\"Access\"] tbody tr"), Has.Count.EqualTo(2));
    }

    [Test]
    public async Task ApprovalTaskDetailsView_ListViewFilterKeepsAccessTableWhenAllTasksAreAllowed()
    {
        await using BunitContext context = CreateListContext();
        WfReqTask task = CheckableAccessTask(91, "allowed access");
        WfHandler handler = new() { ActTicket = new WfTicket { Id = 809, Tasks = [task] } };
        await AttachPolicyCheck(handler, context.Services.GetRequiredService<ApiConnection>(),
            new FixedResultPolicyChecker(new Dictionary<long, RequestTaskComplianceResult> { [91] = new(91, true, NoReasons) }));

        IRenderedComponent<ApprovalTaskDetailsView> cut = RenderListView(context, handler);

        cut.WaitForAssertion(() => Assert.That(cut.FindAll(".approval-task-list-compliance"), Has.Count.EqualTo(1)));
        cut.Find("button.approval-compliance-filter").Click();

        Assert.Multiple(() =>
        {
            Assert.That(cut.Find(".approval-task-list[data-table=\"Access\"]").TextContent, Does.Not.Contain("allowed access"));
            Assert.That(cut.FindAll(".approval-task-list-compliance"), Is.Empty);
            Assert.That(cut.FindAll("button.approval-compliance-filter"), Has.Count.EqualTo(1));
        });
    }

    [Test]
    public async Task ApprovalTaskDetailsView_CardViewFilterShowsOnlyNotAllowedAccessTasks()
    {
        await using BunitContext context = CreateListContext();
        WfHandler handler = await CreateFilterHandler(context, 810);

        IRenderedComponent<ApprovalTaskDetailsView> cut = context.Render<ApprovalTaskDetailsView>(parameters => parameters
            .Add(p => p.Display, true)
            .Add(p => p.WfHandler, handler)
            .Add(p => p.States, new WfStateDict { Name = { [2] = "Approval" } }));

        cut.WaitForAssertion(() => Assert.That(cut.FindAll("button.approval-compliance-filter"), Has.Count.EqualTo(1)));
        Assert.That(cut.FindAll(".card"), Has.Count.EqualTo(3));

        cut.Find("button.approval-compliance-filter").Click();

        Assert.Multiple(() =>
        {
            Assert.That(cut.FindAll(".card"), Has.Count.EqualTo(2));
            Assert.That(cut.Markup, Does.Contain("forbidden access"));
            Assert.That(cut.Markup, Does.Contain("filter generic"));
            Assert.That(cut.FindAll("button.approval-compliance-filter"), Has.Count.EqualTo(1));
        });
    }

    [Test]
    public async Task ApprovalTaskDetailsView_FilterIsResetWhenReopenedForTicketWithoutPolicyCheck()
    {
        await using BunitContext context = CreateListContext();
        WfHandler configuredHandler = await CreateFilterHandler(context, 811);
        IRenderedComponent<ApprovalTaskDetailsView> cut = RenderListView(context, configuredHandler);
        cut.WaitForAssertion(() => Assert.That(cut.FindAll(".approval-task-list-compliance"), Has.Count.EqualTo(2)));
        cut.Find("button.approval-compliance-filter").Click();
        Assert.That(GetMember<bool>(cut.Instance, "showOnlyNotAllowed"), Is.True);

        cut.Render(parameters => parameters.Add(p => p.Display, false));
        cut.Render(parameters => parameters
            .Add(p => p.Display, true)
            .Add(p => p.WfHandler, CreateHandler()));

        Assert.Multiple(() =>
        {
            Assert.That(GetMember<bool>(cut.Instance, "showOnlyNotAllowed"), Is.False);
            Assert.That(cut.FindAll(".approval-compliance-filter"), Is.Empty);
            Assert.That(cut.Find(".approval-task-list[data-table=\"Access\"]").TextContent, Does.Contain("list access"));
        });
    }

    [Test]
    public async Task ApprovalTaskDetailsView_ActiveFilterHidesNothingWithoutPolicyCheck()
    {
        await using BunitContext context = CreateListContext();
        IRenderedComponent<ApprovalTaskDetailsView> cut = RenderListView(context, CreateHandler());

        SetMember(cut.Instance, "showOnlyNotAllowed", true);
        cut.Render();

        Assert.That(cut.Find(".approval-task-list[data-table=\"Access\"]").TextContent, Does.Contain("list access"));
    }

    [Test]
    public async Task ApprovalTaskDetailsView_HidesFilterWithoutConditionalPolicyCheck()
    {
        await using BunitContext context = CreateListContext();

        IRenderedComponent<ApprovalTaskDetailsView> cut = RenderListView(context, CreateHandler());

        Assert.That(cut.FindAll(".approval-compliance-filter"), Is.Empty);
    }

    [TestCase(false, "approval_compliance_ok", "approval_compliance_not_allowed")]
    [TestCase(true, "approval_compliance_check_failed", "approval_compliance_check_failed")]
    public async Task ApprovalTaskDetailsView_ListViewSearchesAndSortsByComplianceText(bool checkFails, string compliantText, string violatingText)
    {
        await using BunitContext context = CreateListContext();
        WfReqTask compliantTask = CheckableAccessTask(8211, "allowed access");
        WfReqTask violatingTask = CheckableAccessTask(8212, "forbidden access");
        WfHandler handler = new() { ActTicket = new WfTicket { Id = 821, Tasks = [compliantTask, violatingTask] } };
        Dictionary<long, RequestTaskComplianceResult> results = new()
        {
            [compliantTask.Id] = new(compliantTask.Id, true, NoReasons),
            [violatingTask.Id] = new(violatingTask.Id, false, kViolationReasons)
        };
        await AttachPolicyCheck(handler, context.Services.GetRequiredService<ApiConnection>(), new FixedResultPolicyChecker(results) { Fail = checkFails });

        IRenderedComponent<ApprovalTaskDetailsView> cut = RenderListView(context, handler);

        cut.WaitForAssertion(() => Assert.That(ComplianceTexts(cut), Is.EqualTo(new Dictionary<long, string>
        {
            [compliantTask.Id] = compliantText,
            [violatingTask.Id] = violatingText
        })));
    }

    /// <summary>Returns the compliance text of every list row, as used to search and sort the compliance column.</summary>
    private static Dictionary<long, string> ComplianceTexts(IRenderedComponent<ApprovalTaskDetailsView> cut)
    {
        MethodInfo complianceText = GetPrivateMethod(typeof(ApprovalTaskListBody), "ComplianceText");
        Dictionary<long, string> texts = [];
        foreach (IRenderedComponent<ApprovalTaskListBody> body in cut.FindComponents<ApprovalTaskListBody>())
        {
            foreach (ApprovalTaskListRow row in GetMember<IReadOnlyList<ApprovalTaskListRow>>(body.Instance, "rows"))
            {
                object?[] arguments = [row];
                texts[row.Task.Id] = (string)complianceText.Invoke(body.Instance, arguments)!;
            }
        }
        return texts;
    }

    private static async Task<WfHandler> CreateFilterHandler(BunitContext context, long ticketId)
    {
        WfReqTask compliantTask = CheckableAccessTask(ticketId * 10 + 1, "allowed access");
        WfReqTask violatingTask = CheckableAccessTask(ticketId * 10 + 2, "forbidden access");
        WfReqTask genericTask = new() { Id = ticketId * 10 + 3, StateId = 2, Title = "filter generic", TaskType = WfTaskType.generic.ToString() };
        WfHandler handler = new() { ActTicket = new WfTicket { Id = ticketId, Tasks = [compliantTask, violatingTask, genericTask] } };
        Dictionary<long, RequestTaskComplianceResult> results = new()
        {
            [compliantTask.Id] = new(compliantTask.Id, true, NoReasons),
            [violatingTask.Id] = new(violatingTask.Id, false, kViolationReasons)
        };
        await AttachPolicyCheck(handler, context.Services.GetRequiredService<ApiConnection>(), new FixedResultPolicyChecker(results));
        return handler;
    }

    private static readonly List<string> kViolationReasons = ["forbidden service", "zone violation"];

    [Test]
    public async Task ApprovalTaskDetailsView_ListViewObjectVisibilityKeepsColumnsOfOtherTaskTypes()
    {
        await using BunitContext context = CreateListContext();
        SimulatedUserConfig userConfig = (SimulatedUserConfig)context.Services.GetRequiredService<UserConfig>();
        userConfig.ReqTicketFieldVisibility = new TicketFieldVisibilityConfig
        {
            ObjectTask = new ObjectTaskFieldVisibilityConfig { ShowHandler = false, ShowReason = false }
        }.ToConfigValue();
        WfReqTask networkObjectTask = new() { Id = 81, StateId = 2, Title = "network object", Reason = "network reason", TaskType = WfTaskType.object_create.ToString() };
        networkObjectTask.Elements.Add(new WfReqElement { Field = ElemFieldType.source.ToString(), RequestAction = RequestAction.create.ToString(), Name = "srv_web01", IpString = "10.1.1.5" });
        WfReqTask timeObjectTask = new() { Id = 82, StateId = 2, Title = "time object", Reason = "time reason", TaskType = WfTaskType.object_create.ToString() };
        timeObjectTask.Elements.Add(new WfReqElement
        {
            Field = ElemFieldType.time.ToString(),
            RequestAction = RequestAction.create.ToString(),
            Name = "maintenance",
            StartTime = new DateTime(2026, 8, 1, 8, 0, 0),
            EndTime = new DateTime(2026, 8, 1, 17, 0, 0)
        });
        WfReqTask genericTask = new() { Id = 83, StateId = 2, Title = "generic", Reason = "generic reason", TaskType = WfTaskType.generic.ToString() };
        WfReqTask interfaceTask = new() { Id = 84, StateId = 2, Title = "interface", Reason = "interface reason", TaskType = WfTaskType.new_interface.ToString() };
        WfHandler handler = new() { ActTicket = new WfTicket { Id = 8, Tasks = [networkObjectTask, timeObjectTask, genericTask, interfaceTask] } };

        IRenderedComponent<ApprovalTaskDetailsView> cut = RenderListView(context, handler);

        string addressTable = cut.Find(".approval-task-list[data-table=\"Address\"]").OuterHtml;
        string otherTable = cut.Find(".approval-task-list[data-table=\"Other\"]").OuterHtml;
        Assert.Multiple(() =>
        {
            Assert.That(ColumnPosition(addressTable, "handler"), Is.Negative);
            Assert.That(ColumnPosition(addressTable, "reason"), Is.Negative);
            Assert.That(addressTable, Does.Not.Contain("network reason"));
            Assert.That(ColumnPosition(otherTable, "handler"), Is.GreaterThanOrEqualTo(0));
            Assert.That(ColumnPosition(otherTable, "reason"), Is.GreaterThanOrEqualTo(0));
            Assert.That(otherTable, Does.Contain("generic reason"));
            Assert.That(otherTable, Does.Contain("interface reason"));
            Assert.That(otherTable, Does.Not.Contain("time reason"));
        });
    }

    [Test]
    public async Task ApprovalTaskDetailsView_ListViewShowsRuleTasksInAccessTable()
    {
        await using BunitContext context = CreateListContext();
        WfHandler handler = CreateHandler();
        handler.ActTicket.Tasks.Add(new WfReqTask
        {
            Id = 73,
            StateId = 2,
            Title = "list rule delete",
            TaskType = WfTaskType.rule_delete.ToString(),
            Elements = [new WfReqElement { Field = ElemFieldType.rule.ToString(), RuleUid = "rule-73" }]
        });
        handler.ActTicket.Tasks.Add(new WfReqTask { Id = 74, StateId = 2, Title = "list rule modify", TaskType = WfTaskType.rule_modify.ToString() });

        IRenderedComponent<ApprovalTaskDetailsView> listView = RenderListView(context, handler);
        string accessTable = listView.Find(".approval-task-list[data-table=\"Access\"]").OuterHtml;
        string otherTable = listView.Find(".approval-task-list[data-table=\"Other\"]").OuterHtml;

        Assert.Multiple(() =>
        {
            Assert.That(listView.FindAll(".approval-task-list[data-table=\"Access\"] tbody tr"), Has.Count.EqualTo(3));
            Assert.That(accessTable, Does.Contain("list rule delete"));
            Assert.That(accessTable, Does.Contain("list rule modify"));
            Assert.That(accessTable, Does.Contain("rule-73"));
            Assert.That(ColumnPosition(accessTable, FWO.Ui.Services.ApprovalTaskListRowBuilder.kRuleUid), Is.GreaterThanOrEqualTo(0));
            Assert.That(otherTable, Does.Not.Contain("list rule"));
        });
    }

    [Test]
    public async Task ApprovalTaskDetailsView_CardViewShowsRuleTasksReadOnlyWithRuleUidAndDevice()
    {
        await using BunitContext context = CreateListContext();
        WfReqTask ruleDelete = new()
        {
            Id = 81,
            StateId = 2,
            Title = "card rule delete",
            TaskType = WfTaskType.rule_delete.ToString(),
            Elements = [new WfReqElement { Field = ElemFieldType.rule.ToString(), RuleUid = "rule-81", DeviceId = 5 }]
        };
        WfReqTask ruleModify = new()
        {
            Id = 82,
            StateId = 2,
            Title = "card rule modify",
            TaskType = WfTaskType.rule_modify.ToString(),
            Elements =
            [
                new WfReqElement { Field = ElemFieldType.rule.ToString(), RuleUid = "rule-82", DeviceId = 6 },
                new WfReqElement { Field = ElemFieldType.source.ToString(), Name = "modified-client", IpString = "10.0.0.8" }
            ]
        };
        WfHandler handler = new() { ActTicket = new WfTicket { Id = 800, Tasks = [ruleDelete, ruleModify] } };
        handler.Devices.Add(new Device { Id = 5, Name = "fw-five" });

        IRenderedComponent<ApprovalTaskDetailsView> cardView = context.Render<ApprovalTaskDetailsView>(parameters => parameters
            .Add(p => p.Display, true)
            .Add(p => p.WfHandler, handler)
            .Add(p => p.States, new WfStateDict { Name = { [2] = "Approval" } }));

        Assert.Multiple(() =>
        {
            Assert.That(cardView.Markup, Does.Contain("card rule delete"));
            Assert.That(cardView.Markup, Does.Contain("card rule modify"));
            Assert.That(cardView.FindAll(".approval-task-rule-row"), Has.Count.EqualTo(2));
            Assert.That(cardView.Markup, Does.Contain("rule-81"));
            Assert.That(cardView.Markup, Does.Contain("rule-82"));
            // the device name if known, otherwise its id
            Assert.That(cardView.Markup, Does.Contain("fw-five"));
            Assert.That(cardView.FindAll(".approval-task-rule-row")[1].TextContent, Does.Contain("6"));
            // only the rule modify task shows rule content: its source and destination tables
            Assert.That(cardView.FindAll("table.approval-task-network-table"), Has.Count.EqualTo(2));
            Assert.That(cardView.Markup, Does.Contain("modified-client"));
            Assert.That(cardView.FindAll("button.approval-task-display-toggle"), Has.Count.EqualTo(1));
        });
    }

    private static int ColumnPosition(string markup, string columnKey)
    {
        return markup.IndexOf($"data-column-key=\"{columnKey}\"", StringComparison.Ordinal);
    }

    private static BunitContext CreateListContext()
    {
        BunitContext context = CreateContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        return context;
    }

    private static IRenderedComponent<ApprovalTaskDetailsView> RenderListView(BunitContext context, WfHandler handler)
    {
        return context.Render<ApprovalTaskDetailsView>(parameters => parameters
            .Add(p => p.Display, true)
            .Add(p => p.ListView, true)
            .Add(p => p.WfHandler, handler)
            .Add(p => p.States, new WfStateDict { Name = { [2] = "Approval" } }));
    }

    private static WfHandler CreateHandler()
    {
        WfReqTask accessTask = new()
        {
            Id = 71,
            StateId = 2,
            Title = "list access",
            TaskType = WfTaskType.access.ToString(),
            Elements = [new WfReqElement { Field = ElemFieldType.source.ToString(), Name = "client-a", IpString = "10.0.0.1" }]
        };
        WfReqTask genericTask = new()
        {
            Id = 72,
            StateId = 2,
            Title = "list generic",
            TaskType = WfTaskType.generic.ToString()
        };
        return new WfHandler { ActTicket = new WfTicket { Id = 700, Tasks = [accessTask, genericTask] } };
    }
}
