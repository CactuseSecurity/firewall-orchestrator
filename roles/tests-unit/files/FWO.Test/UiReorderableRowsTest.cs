using AngleSharp.Dom;
using Bunit;
using FWO.Config.Api;
using FWO.Ui.Data;
using FWO.Ui.Shared;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace FWO.Test;

[TestFixture]
internal sealed class UiReorderableRowsTest
{
    private readonly SimulatedUserConfig userConfig = new();
    private List<string> items = [];
    private List<RowReorderMove> moves = [];

    [SetUp]
    public void SetUp()
    {
        items = ["a", "b", "c"];
        moves = [];
    }

    private BunitContext CreateContext()
    {
        BunitContext context = new();
        context.Services.AddSingleton<UserConfig>(userConfig);
        return context;
    }

    private IRenderedComponent<ReorderableRows<string>> RenderRows(BunitContext context, bool tableRows = false, bool disabled = false)
    {
        return context.Render<ReorderableRows<string>>(parameters => parameters
            .Add(p => p.Items, items)
            .Add(p => p.TableRows, tableRows)
            .Add(p => p.Disabled, disabled)
            .Add(p => p.RowClass, "my-row")
            .Add(p => p.OnReordered, EventCallback.Factory.Create<RowReorderMove>(this, move => moves.Add(move)))
            .Add(p => p.RowTemplate, row => tableRows ? $"<td>{row.Index + 1}:{row.Item}</td>" : $"<span>{row.Index + 1}:{row.Item}</span>"));
    }

    private static IReadOnlyList<IElement> Rows(IRenderedComponent<ReorderableRows<string>> rows) => rows.FindAll(".my-row");

    private static List<string> Texts(IRenderedComponent<ReorderableRows<string>> rows) => [.. Rows(rows).Select(row => row.TextContent.Trim())];

    [Test]
    public async Task RendersDraggableDivRowsWithIndexAndHint()
    {
        await using BunitContext context = CreateContext();

        IRenderedComponent<ReorderableRows<string>> rows = RenderRows(context);

        Assert.Multiple(() =>
        {
            Assert.That(Texts(rows), Is.EqualTo(new List<string> { "1:a", "2:b", "3:c" }));
            Assert.That(Rows(rows).Select(row => row.TagName), Is.All.EqualTo("DIV"));
            Assert.That(Rows(rows).Select(row => row.GetAttribute("draggable")), Is.All.EqualTo("true"));
            Assert.That(Rows(rows).Select(row => row.ClassList.Contains("reorderable-row")), Is.All.True);
            Assert.That(Rows(rows)[0].GetAttribute("title"), Is.EqualTo(userConfig.GetText("drag_to_reorder")));
        });
    }

    [Test]
    public async Task RowsCancelDragEnterAndDragOverSoTheBrowserAcceptsTheDrop()
    {
        await using BunitContext context = CreateContext();

        IRenderedComponent<ReorderableRows<string>> rows = RenderRows(context, tableRows: true);

        Assert.Multiple(() =>
        {
            Assert.That(Rows(rows).Select(row => row.HasAttribute("blazor:ondragenter:preventdefault")), Is.All.True);
            Assert.That(Rows(rows).Select(row => row.HasAttribute("blazor:ondragover:preventdefault")), Is.All.True);
            Assert.That(Rows(rows).Select(row => row.HasAttribute("blazor:ondrop:preventdefault")), Is.All.True);
        });
    }

    [Test]
    public async Task RendersTableRows()
    {
        await using BunitContext context = CreateContext();

        IRenderedComponent<ReorderableRows<string>> rows = RenderRows(context, tableRows: true);

        Assert.That(Rows(rows).Select(row => row.TagName), Is.All.EqualTo("TR"));
    }

    [Test]
    public async Task DropMovesTheRowAndReportsTheMove()
    {
        await using BunitContext context = CreateContext();
        IRenderedComponent<ReorderableRows<string>> rows = RenderRows(context, tableRows: true);

        RowDragSimulation.DragRow(() => Rows(rows), 2, 0);

        Assert.Multiple(() =>
        {
            Assert.That(items, Is.EqualTo(new List<string> { "c", "a", "b" }));
            Assert.That(Texts(rows), Is.EqualTo(new List<string> { "1:c", "2:a", "3:b" }));
            Assert.That(moves, Is.EqualTo(new List<RowReorderMove> { new(2, 0) }));
            Assert.That(Rows(rows).Any(row => row.ClassList.Contains("reorderable-row-dragged")), Is.False);
        });
    }

    [Test]
    public async Task MarksTheDraggedRowAndTheDropPosition()
    {
        await using BunitContext context = CreateContext();
        IRenderedComponent<ReorderableRows<string>> rows = RenderRows(context);

        Rows(rows)[1].DragStart();
        Rows(rows)[2].DragEnter();
        IReadOnlyList<IElement> whileDraggingDown = Rows(rows);
        bool draggedMarked = whileDraggingDown[1].ClassList.Contains("reorderable-row-dragged");
        bool belowMarked = whileDraggingDown[2].ClassList.Contains("reorderable-row-drop-below");
        Rows(rows)[0].DragEnter();
        bool aboveMarked = Rows(rows)[0].ClassList.Contains("reorderable-row-drop-above");
        bool belowCleared = !Rows(rows)[2].ClassList.Contains("reorderable-row-drop-below");

        Assert.Multiple(() =>
        {
            Assert.That(draggedMarked, Is.True);
            Assert.That(belowMarked, Is.True);
            Assert.That(aboveMarked, Is.True);
            Assert.That(belowCleared, Is.True);
        });
    }

    [Test]
    public async Task DragEndWithoutDropKeepsTheOrder()
    {
        await using BunitContext context = CreateContext();
        IRenderedComponent<ReorderableRows<string>> rows = RenderRows(context);

        Rows(rows)[0].DragStart();
        Rows(rows)[2].DragEnter();
        Rows(rows)[0].DragEnd();

        Assert.Multiple(() =>
        {
            Assert.That(items, Is.EqualTo(new List<string> { "a", "b", "c" }));
            Assert.That(moves, Is.Empty);
            Assert.That(Rows(rows).Any(row => row.ClassList.Contains("reorderable-row-drop-below")), Is.False);
        });
    }

    [Test]
    public async Task DisabledRowsCannotBeDragged()
    {
        await using BunitContext context = CreateContext();
        IRenderedComponent<ReorderableRows<string>> rows = RenderRows(context, disabled: true);

        RowDragSimulation.DragRow(() => Rows(rows), 0, 2);

        Assert.Multiple(() =>
        {
            Assert.That(items, Is.EqualTo(new List<string> { "a", "b", "c" }));
            Assert.That(moves, Is.Empty);
            Assert.That(Rows(rows).Select(row => row.GetAttribute("draggable")), Is.All.EqualTo("false"));
            Assert.That(Rows(rows).Any(row => row.ClassList.Contains("reorderable-row")), Is.False);
            Assert.That(Rows(rows)[0].HasAttribute("title"), Is.False);
        });
    }
}
