using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Workflow;
using FWO.Ui.Services;
using NUnit.Framework;

namespace FWO.Test;

[TestFixture]
internal sealed class TaskListColumnLayoutTest
{
    private const string kAccess = nameof(TaskListTable.Access);
    private const WorkflowPhases kPlanning = WorkflowPhases.planning;

    private static readonly List<TaskListColumn> kColumns =
    [
        new(ApprovalTaskListRowBuilder.kId, "id"),
        new(ApprovalTaskListRowBuilder.kSource, "source"),
        new(ApprovalTaskListRowBuilder.kDestination, "destination"),
        new(ApprovalTaskListRowBuilder.kService, "service"),
        new(ApprovalTaskListRowBuilder.kOwner, "owner"),
        new(ApprovalTaskListRowBuilder.kState, "state")
    ];

    /// <summary>The rule columns only rule implementation tasks have, which only the access table holds.</summary>
    private static readonly string[] kRuleImplementationColumns =
    [
        ApprovalTaskListRowBuilder.kRuleAction, ApprovalTaskListRowBuilder.kTrack, PlanningTaskListRowBuilder.kDevice,
        PlanningTaskListRowBuilder.kRulePosition, PlanningTaskListRowBuilder.kImplementedRuleUids
    ];

    private static List<string> Keys(IEnumerable<TaskListColumn> columns) => [.. columns.Select(column => column.Key)];

    private static TaskListColumnConfig Config(List<string> order, List<string>? hidden = null, WorkflowPhases phase = kPlanning) =>
        new()
        {
            Phases =
            {
                [phase.ToString()] = new TaskListPhaseColumnConfig
                {
                    Tables = { [kAccess] = new TaskListTableColumnConfig { Order = order, HiddenInImplementationView = hidden } }
                }
            }
        };

    [Test]
    public void ApplyOrder_RearrangesOrderedItemsAndKeepsTheOthersAndTheIdInPlace()
    {
        List<string> ordered = TaskListColumnLayout.ApplyOrder(Keys(kColumns), key => key,
            [ApprovalTaskListRowBuilder.kState, ApprovalTaskListRowBuilder.kId, ApprovalTaskListRowBuilder.kService, ApprovalTaskListRowBuilder.kSource, "unknown"]);

        Assert.That(ordered, Is.EqualTo(new List<string>
        {
            ApprovalTaskListRowBuilder.kId, ApprovalTaskListRowBuilder.kState, ApprovalTaskListRowBuilder.kDestination,
            ApprovalTaskListRowBuilder.kService, ApprovalTaskListRowBuilder.kOwner, ApprovalTaskListRowBuilder.kSource
        }));
    }

    [Test]
    public void Arrange_OrdersByTheAdminOrderOfThePhase()
    {
        TaskListColumnConfig admin = Config([ApprovalTaskListRowBuilder.kService, ApprovalTaskListRowBuilder.kSource]);

        List<string> planning = Keys(TaskListColumnLayout.Arrange(kPlanning, TaskListTable.Access, kColumns, false, admin));
        List<string> review = Keys(TaskListColumnLayout.Arrange(WorkflowPhases.review, TaskListTable.Access, kColumns, false, admin));

        Assert.Multiple(() =>
        {
            // service and source swap their positions, all other columns stay
            Assert.That(planning[0], Is.EqualTo(ApprovalTaskListRowBuilder.kId));
            Assert.That(planning[1], Is.EqualTo(ApprovalTaskListRowBuilder.kService));
            Assert.That(planning[3], Is.EqualTo(ApprovalTaskListRowBuilder.kSource));
            // the review has no layout of its own
            Assert.That(review, Is.EqualTo(Keys(kColumns)));
        });
    }

    [Test]
    public void Arrange_HidesConfiguredColumnsOnlyInTheImplementationView()
    {
        TaskListColumnConfig admin = Config([], [ApprovalTaskListRowBuilder.kOwner, ApprovalTaskListRowBuilder.kId]);

        List<string> allTasks = Keys(TaskListColumnLayout.Arrange(kPlanning, TaskListTable.Access, kColumns, false, admin));
        List<string> implementationTasks = Keys(TaskListColumnLayout.Arrange(kPlanning, TaskListTable.Access, kColumns, true, admin));
        List<string> otherTable = Keys(TaskListColumnLayout.Arrange(kPlanning, TaskListTable.Address, kColumns, true, admin));

        Assert.Multiple(() =>
        {
            Assert.That(allTasks, Is.EqualTo(Keys(kColumns)));
            Assert.That(implementationTasks, Does.Not.Contain(ApprovalTaskListRowBuilder.kOwner));
            Assert.That(implementationTasks, Does.Contain(ApprovalTaskListRowBuilder.kId));
            Assert.That(otherTable, Is.EqualTo(Keys(kColumns)));
        });
    }

    [Test]
    public void AllColumns_CollectTheColumnsOfBothModesWithoutTheId()
    {
        List<string> access = Keys(TaskListColumnLayout.AllColumns(kPlanning, TaskListTable.Access));
        List<string> address = Keys(TaskListColumnLayout.AllColumns(kPlanning, TaskListTable.Address));

        Assert.Multiple(() =>
        {
            Assert.That(access, Does.Not.Contain(ApprovalTaskListRowBuilder.kId));
            Assert.That(access, Is.Unique);
            Assert.That(access, Does.Contain(PlanningTaskListRowBuilder.kLevel).And.Contain(PlanningTaskListRowBuilder.kRequestTask));
            Assert.That(access, Does.Contain(PlanningTaskListRowBuilder.kDevice).And.Contain(ApprovalTaskListRowBuilder.kRuleAction));
            // both share the second position: level with all tasks, request task with implementation tasks only
            Assert.That(Math.Abs(access.IndexOf(PlanningTaskListRowBuilder.kRequestTask) - access.IndexOf(PlanningTaskListRowBuilder.kLevel)), Is.EqualTo(1));
            Assert.That(address, Does.Contain(ApprovalTaskListRowBuilder.kZone).And.Contain(ApprovalTaskListRowBuilder.kContent));
        });
    }

    [Test]
    public void AllColumns_OfferRuleColumnsOnlyForAccessTasks()
    {
        Assert.Multiple(() =>
        {
            foreach (TaskListTable table in new[] { TaskListTable.Address, TaskListTable.Service, TaskListTable.Other })
            {
                List<string> columns = Keys(TaskListColumnLayout.AllColumns(WorkflowPhases.review, table));
                foreach (string ruleColumn in kRuleImplementationColumns)
                {
                    Assert.That(columns, Does.Not.Contain(ruleColumn), $"{table}: {ruleColumn}");
                }
                Assert.That(columns, Does.Not.Contain(ApprovalTaskListRowBuilder.kSource), table.ToString());
            }
            Assert.That(Keys(TaskListColumnLayout.AllColumns(WorkflowPhases.review, TaskListTable.Access)), Is.SupersetOf(kRuleImplementationColumns));
            Assert.That(Keys(TaskListColumnLayout.AllColumns(WorkflowPhases.review, TaskListTable.Other)), Does.Contain(ApprovalTaskListRowBuilder.kTimeRestriction));
            Assert.That(Keys(TaskListColumnLayout.AllColumns(WorkflowPhases.review, TaskListTable.Service)), Does.Not.Contain(ApprovalTaskListRowBuilder.kTimeRestriction));
        });
    }

    [Test]
    public void AllColumns_FollowTheListViewOfThePhase()
    {
        List<string> approval = Keys(TaskListColumnLayout.AllColumns(WorkflowPhases.approval, TaskListTable.Access));
        List<string> planning = Keys(TaskListColumnLayout.AllColumns(kPlanning, TaskListTable.Access));
        List<string> review = Keys(TaskListColumnLayout.AllColumns(WorkflowPhases.review, TaskListTable.Access));

        Assert.Multiple(() =>
        {
            Assert.That(approval, Does.Contain(ApprovalTaskListRowBuilder.kCompliance));
            Assert.That(approval, Does.Not.Contain(PlanningTaskListRowBuilder.kLevel).And.Not.Contain(PlanningTaskListRowBuilder.kDevice));
            Assert.That(planning, Does.Not.Contain(ApprovalTaskListRowBuilder.kCompliance));
            Assert.That(planning, Does.Not.Contain(PlanningTaskListRowBuilder.kImplementedRuleUids));
            Assert.That(review, Does.Contain(PlanningTaskListRowBuilder.kImplementedRuleUids));
        });
    }

    [Test]
    public void AlwaysHiddenInImplementationView_HoldsTheColumnsWithRequestInformationOnly()
    {
        HashSet<string> access = TaskListColumnLayout.AlwaysHiddenInImplementationView(kPlanning, TaskListTable.Access);
        HashSet<string> address = TaskListColumnLayout.AlwaysHiddenInImplementationView(kPlanning, TaskListTable.Address);

        Assert.Multiple(() =>
        {
            Assert.That(access, Is.SupersetOf(new[] { ApprovalTaskListRowBuilder.kSourceZone, ApprovalTaskListRowBuilder.kDestinationZone,
                ApprovalTaskListRowBuilder.kReason, PlanningTaskListRowBuilder.kLevel }));
            Assert.That(access, Does.Not.Contain(ApprovalTaskListRowBuilder.kSource));
            Assert.That(access, Does.Not.Contain(ApprovalTaskListRowBuilder.kFreeText));
            Assert.That(access, Does.Not.Contain(PlanningTaskListRowBuilder.kRequestTask));
            Assert.That(address, Does.Contain(ApprovalTaskListRowBuilder.kZone));
            Assert.That(TaskListColumnLayout.AlwaysHiddenInImplementationView(WorkflowPhases.approval, TaskListTable.Access), Is.Empty);
            Assert.That(TaskListColumnLayout.HasImplementationView(WorkflowPhases.approval), Is.False);
            Assert.That(TaskListColumnLayout.HasImplementationView(WorkflowPhases.implementation), Is.True);
        });
    }

    [Test]
    public void TaskListColumnConfig_ParsesRoundTripsAndFallsBackToEmpty()
    {
        TaskListColumnConfig config = Config([ApprovalTaskListRowBuilder.kSource], [ApprovalTaskListRowBuilder.kOwner]);

        TaskListColumnConfig parsed = TaskListColumnConfig.Parse(config.ToConfigValue());

        Assert.Multiple(() =>
        {
            Assert.That(parsed.ForPhase(kPlanning).ForTable(kAccess).Order, Is.EqualTo(new List<string> { ApprovalTaskListRowBuilder.kSource }));
            Assert.That(parsed.ForPhase(kPlanning).ForTable(kAccess).HiddenInImplementationView, Is.EqualTo(new List<string> { ApprovalTaskListRowBuilder.kOwner }));
            Assert.That(parsed.ForPhase(kPlanning).ForTable(nameof(TaskListTable.Other)).Order, Is.Empty);
            Assert.That(parsed.ForPhase(kPlanning).ForTable(nameof(TaskListTable.Other)).HiddenInImplementationView, Is.Null);
            Assert.That(parsed.ForPhase(WorkflowPhases.implementation).Tables, Is.Empty);
            Assert.That(TaskListColumnConfig.Parse("").Phases, Is.Empty);
            Assert.That(TaskListColumnConfig.Parse("{invalid").Phases, Is.Empty);
        });
    }

    [TestCase("null")]
    [TestCase("{\"phases\":null}")]
    [TestCase("{\"phases\":{\"planning\":null}}")]
    [TestCase("{\"phases\":{\"planning\":{\"tables\":null}}}")]
    [TestCase("{\"phases\":{\"planning\":{\"tables\":{\"Access\":null}}}}")]
    [TestCase("{\"phases\":{\"planning\":{\"tables\":{\"Access\":{\"order\":null}}}}}")]
    [TestCase("{\"phases\":{\"planning\":{\"tables\":{\"Access\":{\"order\":[null],\"hidden_in_implementation_view\":[null]}}}}}")]
    public void TaskListColumnConfig_DropsNullValues(string serializedConfig)
    {
        TaskListColumnConfig parsed = TaskListColumnConfig.Parse(serializedConfig);

        List<string> arranged = Keys(TaskListColumnLayout.Arrange(kPlanning, TaskListTable.Access, kColumns, true, parsed));

        Assert.Multiple(() =>
        {
            Assert.That(parsed.ForPhase(kPlanning).ForTable(kAccess).Order, Is.Empty);
            Assert.That(TaskListColumnLayout.HiddenInImplementationView(kPlanning, TaskListTable.Access, parsed), Is.Empty);
            Assert.That(arranged, Is.EqualTo(Keys(kColumns)));
        });
    }

    [Test]
    public void Arrange_ReflectsAChangedConfigValue()
    {
        using UserConfig userConfig = new(new SimulatedGlobalConfig(), new RecordingSettingsApiConn(), new UiUser { DbId = 42, Language = "English" });
        userConfig.ReqTaskListColumns = Config([ApprovalTaskListRowBuilder.kService, ApprovalTaskListRowBuilder.kSource], phase: WorkflowPhases.approval).ToConfigValue();
        List<string> first = Keys(TaskListColumnLayout.Arrange(WorkflowPhases.approval, TaskListTable.Access, kColumns, false, userConfig));

        userConfig.ReqTaskListColumns = Config([ApprovalTaskListRowBuilder.kOwner, ApprovalTaskListRowBuilder.kSource], phase: WorkflowPhases.approval).ToConfigValue();
        List<string> second = Keys(TaskListColumnLayout.Arrange(WorkflowPhases.approval, TaskListTable.Access, kColumns, false, userConfig));
        List<string> planning = Keys(TaskListColumnLayout.Arrange(kPlanning, TaskListTable.Access, kColumns, false, userConfig));

        Assert.Multiple(() =>
        {
            Assert.That(first.IndexOf(ApprovalTaskListRowBuilder.kService), Is.LessThan(first.IndexOf(ApprovalTaskListRowBuilder.kSource)));
            Assert.That(second.IndexOf(ApprovalTaskListRowBuilder.kOwner), Is.LessThan(second.IndexOf(ApprovalTaskListRowBuilder.kSource)));
            Assert.That(planning, Is.EqualTo(Keys(kColumns)));
        });
    }
}
