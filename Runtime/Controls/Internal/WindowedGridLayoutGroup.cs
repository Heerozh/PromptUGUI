using UnityEngine;
using UnityEngine.UI;

namespace PromptUGUI.Controls.Internal
{
    /// <summary>
    /// Content's layout group in a virtual grid <c>&lt;ScrollList&gt;</c> (spec 2026-11-30-scrolllist-grid-virtualization
    /// §5.3). Until the list windows (before its first push) it IS a <see cref="GridLayoutGroup"/> — the static
    /// placeholders lay out as they always did. Once the list hands it a window (<see cref="SetWindow"/>: the index of the
    /// window's first item and the item count), it sizes Content to the whole grid from the count and places child k
    /// (sibling order) at item <c>FirstIndex + k</c>'s cell.
    /// <para>Placed by index, not by a leading offset (spec §2-E): when a variant changes the column count or the cell
    /// size and the canvas lays Content out before the list's next sync, the realized cells already sit on the new grid,
    /// each at its own item's cell — nothing is laid out a whole window off.</para>
    /// <para>A hidden or <c>flow="false"</c> child is not placed but keeps its cell: the cells after it do not move up one,
    /// which would put the window's cells out of step with the items outside it (spec §5.3, GRID-D4).</para>
    /// <para>The list configures the grid itself (FixedColumnCount, UpperLeft, rows first — <c>ScrollList.ApplyLayoutMode</c>):
    /// the windowed placement assumes that shape, and the horizontal inputs stay the base class's.</para>
    /// </summary>
    internal sealed class WindowedGridLayoutGroup : GridLayoutGroup
    {
        private bool _windowing;
        private int _firstIndex;
        private int _itemCount;
        private RectTransform _held;

        internal bool Windowing => _windowing;

        /// <summary>
        /// A row root lifted by a drag (spec 2026-12-12-virtual-list-drag §5.3): it keeps its cell — every other cell is
        /// placed by its own index anyway — but the group does not move it; the drag does.
        /// </summary>
        internal RectTransform Held
        {
            get => _held;
            set
            {
                if (_held == value) return;
                _held = value;
                SetDirty();
            }
        }

        internal int FirstIndex => _firstIndex;

        internal int ItemCount => _itemCount;

        /// <summary>Lay out a window: child k is item <paramref name="firstIndex"/> + k of <paramref name="itemCount"/>.</summary>
        internal void SetWindow(int firstIndex, int itemCount)
        {
            if (_windowing && firstIndex == _firstIndex && itemCount == _itemCount) return;
            _windowing = true;
            _firstIndex = firstIndex;
            _itemCount = itemCount;
            SetDirty();
        }

        /// <summary>Back to a plain <see cref="GridLayoutGroup"/>.</summary>
        internal void ClearWindow()
        {
            if (!_windowing) return;
            _windowing = false;
            SetDirty();
        }

        private int Columns => Mathf.Max(1, constraintCount);

        public override void CalculateLayoutInputVertical()
        {
            if (!_windowing)
            {
                base.CalculateLayoutInputVertical();
                return;
            }
            var total = VirtualGridModel.TotalOf(_itemCount, Columns, cellSize.y, spacing.y, padding.top, padding.bottom);
#if UNITY_6000_7_OR_NEWER
            // uGUI in 6000.7 added a max size to the layout inputs; a grid has none (same as the base class).
            SetLayoutInputForAxis(total, LayoutUtility.DefaultMaxSize, total, -1, 1);
#else
            SetLayoutInputForAxis(total, total, -1, 1);
#endif
        }

        public override void SetLayoutHorizontal()
        {
            if (!_windowing)
            {
                base.SetLayoutHorizontal();
                return;
            }
            var columns = Columns;
            var step = cellSize.x + spacing.x;
            var children = rectChildren;
            for (var i = 0; i < children.Count; i++)
            {
                var rect = children[i];
                if (rect == _held) continue;
                var item = _firstIndex + rect.GetSiblingIndex();
                SetChildAlongAxis(rect, 0, padding.left + step * (item % columns), cellSize.x);
            }
        }

        public override void SetLayoutVertical()
        {
            if (!_windowing)
            {
                base.SetLayoutVertical();
                return;
            }
            var columns = Columns;
            var children = rectChildren;
            for (var i = 0; i < children.Count; i++)
            {
                var rect = children[i];
                if (rect == _held) continue;
                var item = _firstIndex + rect.GetSiblingIndex();
                var top = VirtualGridModel.RowTop(item / columns, cellSize.y, spacing.y, padding.top);
                SetChildAlongAxis(rect, 1, top, cellSize.y);
            }
        }
    }
}
