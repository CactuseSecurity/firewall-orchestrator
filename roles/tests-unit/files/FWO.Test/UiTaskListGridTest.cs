using FWO.Api.Client;
using Bunit;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Workflow;
using FWO.Ui.Pages.Request;
using FWO.Ui.Services;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using SoPro.FancyTable.Components;

namespace FWO.Test;

[TestFixture]
internal sealed class UiTaskListGridTest
{
    /// <summary>A row of the rendered test table.</summary>
    internal sealed record GridRow(long Id, string Source, string Service);

    private static readonly List<GridRow> kRows = [new(1, "client", "https")];

    private static readonly List<FancyColumn<GridRow>> kColumns =
    [
        new() { Key = ApprovalTaskListRowBuilder.kId, Title = "id", ValueSelector = row => row.Id, Reorderable = false },
        new() { Key = ApprovalTaskListRowBuilder.kSource, Title = "source", ValueSelector = row => row.Source, Hideable = true },
        new() { Key = ApprovalTaskListRowBuilder.kService, Title = "service", ValueSelector = row => row.Service, Hideable = true }
    ];

    private RecordingSettingsApiConn configConnection = new();
    private UserConfig userConfig = null!;

    [SetUp]
    public void SetUp()
    {
        configConnection = new RecordingSettingsApiConn();
        userConfig = new UserConfig(new SimulatedGlobalConfig(), configConnection, new UiUser { DbId = 42, Language = "English" });
    }

    [TearDown]
    public void TearDown()
    {
        userConfig.Dispose();
    }

    private BunitContext CreateContext()
    {
        BunitContext context = new();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddSingleton(userConfig);
        context.Services.AddSingleton<ApiConnection>(configConnection);
        return context;
    }

    private static IRenderedComponent<TaskListGrid<GridRow>> RenderGrid(BunitContext context)
    {
        return context.Render<TaskListGrid<GridRow>>(parameters => parameters
            .Add(p => p.Table, TaskListTable.Access)
            .Add(p => p.Phase, WorkflowPhases.approval)
            .Add(p => p.Items, kRows)
            .Add(p => p.Columns, kColumns));
    }

    private static readonly List<FancyColumnLayout> kMovedLayout =
    [
        new(ApprovalTaskListRowBuilder.kId),
        new(ApprovalTaskListRowBuilder.kService, 150),
        new(ApprovalTaskListRowBuilder.kSource) { Hidden = true }
    ];

    private static readonly List<string> kMovedKeys =
        [ApprovalTaskListRowBuilder.kId, ApprovalTaskListRowBuilder.kService, ApprovalTaskListRowBuilder.kSource];

    private static readonly List<FancyColumnLayout> kPlanningLayout = [new(ApprovalTaskListRowBuilder.kId), new(ApprovalTaskListRowBuilder.kSource)];

    // the zone column was not shown when the layout was saved, e.g. in the view of the implementation tasks only
    private static readonly List<FancyColumn<GridRow>> kColumnsWithZone =
    [
        kColumns[0],
        new() { Key = ApprovalTaskListRowBuilder.kZone, Title = "zone", ValueSelector = row => row.Source, Hideable = true },
        kColumns[1],
        kColumns[2]
    ];

    private static readonly List<FancyColumnLayout> kLayoutWithZone =
    [
        new(ApprovalTaskListRowBuilder.kId),
        new(ApprovalTaskListRowBuilder.kZone),
        new(ApprovalTaskListRowBuilder.kService, 150),
        new(ApprovalTaskListRowBuilder.kSource) { Hidden = true }
    ];

    private static readonly List<string> kShownKeysWithZone =
        [ApprovalTaskListRowBuilder.kId, ApprovalTaskListRowBuilder.kZone, ApprovalTaskListRowBuilder.kService];

    [Test]
    public async Task Grid_SavesAMovedColumnAndKeepsTheTable()
    {
        await using BunitContext context = CreateContext();
        IRenderedComponent<TaskListGrid<GridRow>> grid = RenderGrid(context);
        FancyTable<GridRow> initialTable = grid.FindComponent<FancyTable<GridRow>>().Instance;

        await grid.InvokeAsync(() => initialTable.ColumnLayoutChanged.InvokeAsync(kMovedLayout));
        grid.Render(parameters => parameters.Add(p => p.Columns, kColumns));

        Assert.Multiple(() =>
        {
            Assert.That(initialTable.EnableColumnReordering, Is.True);
            Assert.That(grid.FindComponent<FancyTable<GridRow>>().Instance, Is.SameAs(initialTable));
            Assert.That(configConnection.UpsertConfigCallCount, Is.EqualTo(1));
            Assert.That(configConnection.LastUpsertConfigItems.Single().Key, Is.EqualTo("reqTaskListUserColumnLayouts"));
            Assert.That(configConnection.LastUpsertConfigItems.Single().User, Is.EqualTo(42));
            Assert.That(TaskListUserColumnLayout.Get(userConfig.ReqTaskListUserColumnLayouts, WorkflowPhases.approval, TaskListTable.Access),
                Is.EqualTo(kMovedLayout));
        });
    }

    [Test]
    public async Task Grid_RestoresTheSavedLayoutOfItsPhase()
    {
        userConfig.ReqTaskListUserColumnLayouts = TaskListUserColumnLayout.Update(
            TaskListUserColumnLayout.Update("", WorkflowPhases.approval, TaskListTable.Access, kMovedLayout),
            WorkflowPhases.planning, TaskListTable.Access, kPlanningLayout);
        await using BunitContext context = CreateContext();

        IRenderedComponent<TaskListGrid<GridRow>> grid = RenderGrid(context);
        FancyTable<GridRow> table = grid.FindComponent<FancyTable<GridRow>>().Instance;

        Assert.Multiple(() =>
        {
            Assert.That(table.Columns.Select(column => column.Key), Is.EqualTo(kMovedKeys));
            Assert.That(table.InitialColumnLayout, Is.EqualTo(kMovedLayout));
            Assert.That(grid.FindAll($"th[data-column-key='{ApprovalTaskListRowBuilder.kSource}']"), Is.Empty);
            Assert.That(grid.FindAll($"th[data-column-key='{ApprovalTaskListRowBuilder.kService}']"), Has.Count.EqualTo(1));
        });
    }

    [Test]
    public async Task Grid_ShowsAColumnMissingInTheSavedLayoutAtItsDefaultPosition()
    {
        userConfig.ReqTaskListUserColumnLayouts = TaskListUserColumnLayout.Update("", WorkflowPhases.approval, TaskListTable.Access, kMovedLayout);
        await using BunitContext context = CreateContext();

        IRenderedComponent<TaskListGrid<GridRow>> grid = context.Render<TaskListGrid<GridRow>>(parameters => parameters
            .Add(p => p.Table, TaskListTable.Access)
            .Add(p => p.Phase, WorkflowPhases.approval)
            .Add(p => p.Items, kRows)
            .Add(p => p.Columns, kColumnsWithZone));
        FancyTable<GridRow> table = grid.FindComponent<FancyTable<GridRow>>().Instance;

        Assert.Multiple(() =>
        {
            Assert.That(table.InitialColumnLayout, Is.EqualTo(kLayoutWithZone));
            Assert.That(grid.FindAll("th[data-column-key]").Select(header => header.GetAttribute("data-column-key")), Is.EqualTo(kShownKeysWithZone));
        });
    }

    [Test]
    public async Task Grid_RecreatesTheTableForAnotherOrder()
    {
        await using BunitContext context = CreateContext();
        IRenderedComponent<TaskListGrid<GridRow>> grid = RenderGrid(context);
        FancyTable<GridRow> initialTable = grid.FindComponent<FancyTable<GridRow>>().Instance;

        grid.Render(parameters => parameters.Add(p => p.Columns, [kColumns[0], kColumns[2], kColumns[1]]));

        Assert.That(grid.FindComponent<FancyTable<GridRow>>().Instance, Is.Not.SameAs(initialTable));
    }
}
