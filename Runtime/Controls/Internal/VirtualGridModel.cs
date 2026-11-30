using System;

namespace PromptUGUI.Controls.Internal
{
    /// <summary>
    /// The geometry of a virtual grid (spec 2026-11-30-scrolllist-grid-virtualization §5.1) — plain arithmetic, no Unity
    /// types. Every cell is <c>cellSize</c>, so nothing is measured or estimated: item i sits in row ⌊i / C⌋, column
    /// i mod C; row r's top is <c>padTop + r · (h + g)</c>; the grid is <c>padTop + padBottom + R · h + (R − 1) · g</c>
    /// tall — the formula <c>GridLayoutGroup</c> uses itself, so a windowed grid and a plain one are the same height.
    /// <para>The metrics are handed in at every sync from the live layout group (as with <see cref="VirtualLayoutModel"/>:
    /// the group is rewritten on every ReSolve in attribute order), and <see cref="WindowedGridLayoutGroup"/> places
    /// its cells with the same <see cref="RowTop"/> / <see cref="TotalOf"/>, so the two never disagree.</para>
    /// </summary>
    internal sealed class VirtualGridModel : IVirtualGeometry
    {
        // A row pitch at or below zero would make "which row holds y" a division by zero; the rows then overlap
        // anyway, and any window covers all of them.
        private const double MinPitch = 0.01;

        private int _count;
        private int _columns = 1;
        private float _cellHeight;
        private float _spacing;
        private float _padTop;
        private float _padBottom;

        public int Count => _count;

        public int Columns => _columns;

        public int RowCount => RowsOf(_count, _columns);

        /// <summary>A row and the gap below it — the window's margin.</summary>
        public float Pitch => _cellHeight + _spacing;

        public void SetMetrics(int columns, float cellHeight, float spacing, float padTop, float padBottom)
        {
            _columns = Math.Max(1, columns);
            _cellHeight = cellHeight;
            _spacing = spacing;
            _padTop = padTop;
            _padBottom = padBottom;
        }

        public void Reset(int count) => _count = Math.Max(0, count);

        /// <summary>A push: the cells carry no per-item state, only the count changes.</summary>
        public void Remap(int newCount) => Reset(newCount);

        public float Total => TotalOf(_count, _columns, _cellHeight, _spacing, _padTop, _padBottom);

        /// <summary>Distance from the content's top edge to the top of item <paramref name="i"/>'s row.</summary>
        public float OffsetOf(int i) => RowTop(i / _columns, _cellHeight, _spacing, _padTop);

        /// <summary>
        /// The first item of the row whose extent (the row and the gap below it) holds <paramref name="y"/>, clamped to
        /// the first / last row; −1 when empty.
        /// </summary>
        public int IndexAt(float y)
        {
            if (_count == 0) return -1;
            var row = (int)Math.Floor((y - _padTop) / SafePitch);
            return Clamp(row, 0, RowCount - 1) * _columns;
        }

        /// <summary>
        /// The items of the rows that intersect <c>(top, bottom)</c> — touching does not count — as whole rows: the first
        /// item of the first such row to the last item of the last one. There is always at least one row while the model
        /// is not empty (the nearest one when the range falls in padding, in a gap or outside the grid).
        /// </summary>
        public bool TryWindow(float top, float bottom, out int first, out int last)
        {
            first = last = -1;
            if (_count == 0) return false;
            var rows = RowCount;
            var pitch = SafePitch;
            // First row: the smallest r whose bottom edge, padTop + r·p + h, is below top.
            var firstRow = (int)Math.Floor((top - _padTop - _cellHeight) / pitch) + 1;
            // Last row: the largest r whose top edge, padTop + r·p, is above bottom.
            var lastRow = (int)Math.Ceiling((bottom - _padTop) / pitch) - 1;
            firstRow = Clamp(firstRow, 0, rows - 1);
            lastRow = Clamp(lastRow, 0, rows - 1);
            if (firstRow > lastRow) firstRow = lastRow;
            first = firstRow * _columns;
            last = Math.Min(_count, (lastRow + 1) * _columns) - 1;
            return true;
        }

        private double SafePitch => Math.Max(MinPitch, (double)_cellHeight + _spacing);

        // ───── shared with WindowedGridLayoutGroup ─────

        public static int RowsOf(int count, int columns) => count <= 0 ? 0 : (count + Math.Max(1, columns) - 1) / Math.Max(1, columns);

        /// <summary>Distance from the content's top edge to row <paramref name="row"/>'s top edge.</summary>
        public static float RowTop(int row, float cellHeight, float spacing, float padTop) =>
            (float)(padTop + row * ((double)cellHeight + spacing));

        /// <summary>The whole grid's height: padding, the rows and the gaps between them (an empty grid is its padding).</summary>
        public static float TotalOf(int count, int columns, float cellHeight, float spacing, float padTop, float padBottom)
        {
            var rows = RowsOf(count, columns);
            var body = rows > 0 ? rows * (double)cellHeight + (rows - 1) * (double)spacing : 0.0;
            return (float)(padTop + body + padBottom);
        }

        private static int Clamp(int v, int min, int max) => v < min ? min : v > max ? max : v;
    }
}
