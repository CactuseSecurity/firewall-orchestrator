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
        new() { Key = ApprovalTaskListRowBuilder.kSource, Title = "source", ValueSelector = row => row.Source },
        new() { Key = ApprovalTaskListRowBuilder.kService, Title = "service", ValueSelector = row => row.Service }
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
        return context;
    }

    private static IRenderedComponent<TaskListGrid<GridRow>> RenderGrid(BunitContext context)
    {
        return context.Render<TaskListGrid<GridRow>>(parameters => parameters
            .Add(p => p.Table, TaskListTable.Access)
            .Add(p => p.Items, kRows)
            .Add(p => p.Columns, kColumns));
    }

    private static List<FancyColumnLayout> Layout(params string[] keys) => [.. keys.Select(key => new FancyColumnLayout(key, null))];

    [Test]
    public async Task Grid_KeepsAMovedColumnWithoutSavingIt()
    {
        await using BunitContext context = CreateContext();
        IRenderedComponent<TaskListGrid<GridRow>> grid = RenderGrid(context);
        FancyTable<GridRow> initialTable = grid.FindComponent<FancyTable<GridRow>>().Instance;

        await grid.InvokeAsync(() => initialTable.ColumnLayoutChanged.InvokeAsync(
            Layout(ApprovalTaskListRowBuilder.kId, ApprovalTaskListRowBuilder.kService, ApprovalTaskListRowBuilder.kSource)));
        grid.Render(parameters => parameters.Add(p => p.Columns, kColumns));

        Assert.Multiple(() =>
        {
            Assert.That(initialTable.EnableColumnReordering, Is.True);
            Assert.That(grid.FindComponent<FancyTable<GridRow>>().Instance, Is.SameAs(initialTable));
            Assert.That(configConnection.UpsertConfigCallCount, Is.EqualTo(0));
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
