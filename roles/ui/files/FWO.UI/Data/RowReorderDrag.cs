namespace FWO.Ui.Data
{
    /// <summary>
    /// A finished drag of one row to another position in an ordered list.
    /// </summary>
    /// <param name="FromIndex">Position of the row before the drag.</param>
    /// <param name="ToIndex">Position of the row after the drop.</param>
    public sealed record RowReorderMove(int FromIndex, int ToIndex)
    {
        /// <summary>First position whose row changed.</summary>
        public int FirstChangedIndex => Math.Min(FromIndex, ToIndex);

        /// <summary>Last position whose row changed.</summary>
        public int LastChangedIndex => Math.Max(FromIndex, ToIndex);
    }

    /// <summary>
    /// One row of a reorderable list, as handed to the row template.
    /// </summary>
    /// <param name="Item">The row's item.</param>
    /// <param name="Index">The row's current position, counted from 0.</param>
    public sealed record ReorderableRow<TItem>(TItem Item, int Index);

    /// <summary>
    /// Where a dragged row would land, relative to the row the pointer is over.
    /// </summary>
    public enum RowDropMarker
    {
        /// <summary>The row is not a drop target.</summary>
        None,
        /// <summary>The dragged row would land above this row.</summary>
        Above,
        /// <summary>The dragged row would land below this row.</summary>
        Below
    }

    /// <summary>
    /// State of reordering a list by dragging one of its rows. While dragging, the row the pointer is over is the target:
    /// the dragged row takes its position, and the rows in between shift by one. The list itself only changes on the drop,
    /// so the rows stay where they are while the browser drags them. A drag that ends without a drop (Escape, released
    /// outside the list) leaves the order unchanged.
    /// </summary>
    /// <typeparam name="TItem">Type of the rows.</typeparam>
    public sealed class RowReorderDrag<TItem>
    {
        private int sourceIndex = -1;
        private int targetIndex = -1;

        /// <summary>True while a row is dragged.</summary>
        public bool IsDragging => sourceIndex >= 0;

        /// <summary>
        /// True if the row at the given position is the one being dragged.
        /// </summary>
        public bool IsDragged(int index)
        {
            return IsDragging && index == sourceIndex;
        }

        /// <summary>
        /// Tells where the dragged row would land, if dropped now, relative to the row at the given position.
        /// </summary>
        public RowDropMarker MarkerAt(int index)
        {
            if (!IsDragging || index != targetIndex || targetIndex == sourceIndex)
            {
                return RowDropMarker.None;
            }

            return targetIndex < sourceIndex ? RowDropMarker.Above : RowDropMarker.Below;
        }

        /// <summary>
        /// Starts dragging the row at the given position of a list with the given number of rows.
        /// </summary>
        /// <returns>False if the position is outside the list, nothing is dragged then.</returns>
        public bool Start(int index, int count)
        {
            Cancel();
            if (index < 0 || index >= count)
            {
                return false;
            }

            sourceIndex = index;
            targetIndex = index;
            return true;
        }

        /// <summary>
        /// Makes the row at the given position the drop target.
        /// </summary>
        /// <returns>True if the target changed, so the drop marker has to be redrawn.</returns>
        public bool Enter(int index, int count)
        {
            if (!IsDragging || index < 0 || index >= count || index == targetIndex)
            {
                return false;
            }

            targetIndex = index;
            return true;
        }

        /// <summary>
        /// Ends the drag with a drop and moves the dragged row to the target position.
        /// </summary>
        /// <returns>The move, or null if nothing was dragged or the row was dropped onto its own position.</returns>
        public RowReorderMove? Drop(List<TItem> items)
        {
            int fromIndex = sourceIndex;
            int toIndex = targetIndex;
            Cancel();
            if (fromIndex < 0 || fromIndex >= items.Count || toIndex < 0 || toIndex >= items.Count || fromIndex == toIndex)
            {
                return null;
            }

            TItem movedItem = items[fromIndex];
            items.RemoveAt(fromIndex);
            items.Insert(toIndex, movedItem);
            return new RowReorderMove(fromIndex, toIndex);
        }

        /// <summary>
        /// Ends the drag without changing the order. Browsers report the end of a drag also after a drop, so this is
        /// harmless then.
        /// </summary>
        /// <returns>True if a drag was going on.</returns>
        public bool Cancel()
        {
            bool wasDragging = IsDragging;
            sourceIndex = -1;
            targetIndex = -1;
            return wasDragging;
        }
    }
}
