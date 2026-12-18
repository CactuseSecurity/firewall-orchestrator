using AngleSharp.Dom;
using Bunit;

namespace FWO.Test;

/// <summary>
/// Drags rows of a ReorderableRows list in bUnit tests, with the events a browser sends.
/// </summary>
internal static class RowDragSimulation
{
    /// <summary>
    /// Drags the row at one position onto the row at another position and drops it there. The rows are searched again
    /// before every event, because each event renders the list again.
    /// </summary>
    /// <param name="rows">Finds the current rows.</param>
    /// <param name="fromIndex">Position of the dragged row.</param>
    /// <param name="toIndex">Position of the row it is dropped onto.</param>
    public static void DragRow(Func<IReadOnlyList<IElement>> rows, int fromIndex, int toIndex)
    {
        rows()[fromIndex].DragStart();
        rows()[toIndex].DragEnter();
        rows()[toIndex].Drop();
        // the browser ends the drag on the dragged row, which is at the target position after the drop
        rows()[toIndex].DragEnd();
    }
}
