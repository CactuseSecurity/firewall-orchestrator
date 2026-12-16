using FWO.Ui.Data;
using NUnit.Framework;

namespace FWO.Test;

[TestFixture]
internal sealed class RowReorderDragTest
{
    private static List<string> Rows() => ["a", "b", "c", "d"];

    [Test]
    public void Drop_MovesTheRowDownAndShiftsTheRowsInBetweenUp()
    {
        List<string> rows = Rows();
        RowReorderDrag<string> drag = new();

        drag.Start(0, rows.Count);
        drag.Enter(2, rows.Count);
        RowReorderMove? move = drag.Drop(rows);

        Assert.Multiple(() =>
        {
            Assert.That(rows, Is.EqualTo(new List<string> { "b", "c", "a", "d" }));
            Assert.That(move, Is.EqualTo(new RowReorderMove(0, 2)));
            Assert.That(move!.FirstChangedIndex, Is.EqualTo(0));
            Assert.That(move.LastChangedIndex, Is.EqualTo(2));
            Assert.That(drag.IsDragging, Is.False);
        });
    }

    [Test]
    public void Drop_MovesTheRowUpAndShiftsTheRowsInBetweenDown()
    {
        List<string> rows = Rows();
        RowReorderDrag<string> drag = new();

        drag.Start(3, rows.Count);
        drag.Enter(1, rows.Count);
        RowReorderMove? move = drag.Drop(rows);

        Assert.Multiple(() =>
        {
            Assert.That(rows, Is.EqualTo(new List<string> { "a", "d", "b", "c" }));
            Assert.That(move, Is.EqualTo(new RowReorderMove(3, 1)));
            Assert.That(move!.FirstChangedIndex, Is.EqualTo(1));
            Assert.That(move.LastChangedIndex, Is.EqualTo(3));
        });
    }

    [Test]
    public void Drop_UsesTheLastEnteredRow()
    {
        List<string> rows = Rows();
        RowReorderDrag<string> drag = new();

        drag.Start(1, rows.Count);
        drag.Enter(3, rows.Count);
        drag.Enter(0, rows.Count);
        drag.Drop(rows);

        Assert.That(rows, Is.EqualTo(new List<string> { "b", "a", "c", "d" }));
    }

    [Test]
    public void Drop_OntoTheDraggedRowChangesNothing()
    {
        List<string> rows = Rows();
        RowReorderDrag<string> drag = new();

        drag.Start(2, rows.Count);
        drag.Enter(3, rows.Count);
        drag.Enter(2, rows.Count);
        RowReorderMove? move = drag.Drop(rows);

        Assert.Multiple(() =>
        {
            Assert.That(move, Is.Null);
            Assert.That(rows, Is.EqualTo(Rows()));
        });
    }

    [Test]
    public void Drop_WithoutDragChangesNothing()
    {
        List<string> rows = Rows();
        RowReorderDrag<string> drag = new();

        drag.Enter(2, rows.Count);
        RowReorderMove? move = drag.Drop(rows);

        Assert.Multiple(() =>
        {
            Assert.That(move, Is.Null);
            Assert.That(rows, Is.EqualTo(Rows()));
        });
    }

    [Test]
    public void Drop_IgnoresAListThatShrankDuringTheDrag()
    {
        List<string> rows = Rows();
        RowReorderDrag<string> drag = new();

        drag.Start(0, rows.Count);
        drag.Enter(3, rows.Count);
        rows.RemoveAt(3);
        RowReorderMove? move = drag.Drop(rows);

        Assert.Multiple(() =>
        {
            Assert.That(move, Is.Null);
            Assert.That(rows, Is.EqualTo(new List<string> { "a", "b", "c" }));
        });
    }

    [Test]
    public void Cancel_EndsTheDragWithoutChangingTheOrder()
    {
        List<string> rows = Rows();
        RowReorderDrag<string> drag = new();

        drag.Start(0, rows.Count);
        drag.Enter(3, rows.Count);
        bool wasDragging = drag.Cancel();
        RowReorderMove? move = drag.Drop(rows);

        Assert.Multiple(() =>
        {
            Assert.That(wasDragging, Is.True);
            Assert.That(drag.Cancel(), Is.False);
            Assert.That(move, Is.Null);
            Assert.That(rows, Is.EqualTo(Rows()));
        });
    }

    [Test]
    public void Start_RejectsPositionsOutsideTheList()
    {
        RowReorderDrag<string> drag = new();

        Assert.Multiple(() =>
        {
            Assert.That(drag.Start(-1, 4), Is.False);
            Assert.That(drag.Start(4, 4), Is.False);
            Assert.That(drag.IsDragging, Is.False);
        });
    }

    [Test]
    public void Enter_RejectsPositionsOutsideTheListAndRepeatedTargets()
    {
        RowReorderDrag<string> drag = new();
        drag.Start(1, 4);

        Assert.Multiple(() =>
        {
            Assert.That(drag.Enter(-1, 4), Is.False);
            Assert.That(drag.Enter(4, 4), Is.False);
            Assert.That(drag.Enter(1, 4), Is.False);
            Assert.That(drag.Enter(2, 4), Is.True);
            Assert.That(drag.Enter(2, 4), Is.False);
        });
    }

    [Test]
    public void MarkerAt_ShowsWhereTheRowWouldLand()
    {
        RowReorderDrag<string> drag = new();

        Assert.That(drag.MarkerAt(0), Is.EqualTo(RowDropMarker.None));

        drag.Start(1, 4);
        Assert.Multiple(() =>
        {
            Assert.That(drag.IsDragged(1), Is.True);
            Assert.That(drag.IsDragged(0), Is.False);
            Assert.That(drag.MarkerAt(1), Is.EqualTo(RowDropMarker.None));
        });

        drag.Enter(3, 4);
        Assert.Multiple(() =>
        {
            Assert.That(drag.MarkerAt(3), Is.EqualTo(RowDropMarker.Below));
            Assert.That(drag.MarkerAt(2), Is.EqualTo(RowDropMarker.None));
        });

        drag.Enter(0, 4);
        Assert.Multiple(() =>
        {
            Assert.That(drag.MarkerAt(0), Is.EqualTo(RowDropMarker.Above));
            Assert.That(drag.MarkerAt(3), Is.EqualTo(RowDropMarker.None));
        });
    }
}
