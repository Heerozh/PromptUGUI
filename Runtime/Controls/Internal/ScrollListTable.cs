using System;
using System.Collections.Generic;
using PromptUGUI.Application;
using UnityEngine;
using UnityEngine.UI;

namespace PromptUGUI.Controls.Internal
{
    /// <summary>
    /// The table mode of a <see cref="ScrollList"/> (spec 2026-12-09-scrolllist-table §3): a header row above the viewport,
    /// and in every row the cells moved into per-column slots — the frozen columns' slots fixed, the others in a strip that
    /// clips them right of the frozen columns and moves sideways.
    /// <code>
    /// ScrollList root
    /// ├─ Viewport (top inset = header height) ─ Content ─ row ─ [decorations] TableStrip(RectMask2D) ─ TableInner ─ slots
    /// │                                                          [frozen slots]
    /// └─ Header ─ HeaderStrip(RectMask2D) ─ HeaderInner ─ scrolled columns;  frozen columns
    /// </code>
    /// <para>Rows stay rows of the list: realized, recycled, parked, anchored exactly as before. The table makes a row over
    /// once, before its first bind (<see cref="PrepareRow"/>), and places it again only when the layout changed since
    /// (<see cref="SyncRow"/>, by version).</para>
    /// </summary>
    internal sealed class ScrollListTable : IDisposable
    {
        internal const string HeaderName = "Header";
        internal const string StripName = "TableStrip";
        internal const string InnerName = "TableInner";

        private readonly ScrollList _list;
        private readonly RectTransform _root;
        private readonly RectTransform _viewport;
        private readonly RectTransform _header;
        private readonly RectTransform _headerStrip;
        private readonly RectTransform _headerInner;
        private readonly List<Column> _columns = new();
        private readonly List<TableLayoutModel.ColumnInput> _inputs = new();
        private readonly TableLayoutModel _model = new();

        private float _headerHeight = DefaultHeaderHeight;
        private int _frozen;
        private int _version;
        private bool _dirty = true;
        private float _solvedFor = float.NaN;
        private bool _disposed;

        internal const float DefaultHeaderHeight = 32f;

        public ScrollListTable(ScrollList list, RectTransform root, RectTransform viewport)
        {
            _list = list;
            _root = root;
            _viewport = viewport;

            _header = ProceduralBuilders.AddChild(root, HeaderName);
            _header.anchorMin = new Vector2(0f, 1f);
            _header.anchorMax = new Vector2(1f, 1f);
            _header.pivot = new Vector2(0f, 1f);
            _headerStrip = ProceduralBuilders.AddChild(_header, "HeaderStrip");
            _headerStrip.gameObject.AddComponent<RectMask2D>();
            _headerInner = ProceduralBuilders.AddChild(_headerStrip, "HeaderInner");
            _headerInner.anchorMin = new Vector2(0f, 0f);
            _headerInner.anchorMax = new Vector2(0f, 1f);
            _headerInner.pivot = new Vector2(0f, 0.5f);
            LayoutChrome();
        }

        /// <summary>Where a <c>&lt;Column&gt;</c> is instantiated (the list adopts it right after).</summary>
        public RectTransform ColumnHost => _header;

        public IReadOnlyList<Column> Columns => _columns;

        public TableLayoutModel Model => _model;

        /// <summary>The header row (for tests).</summary>
        internal RectTransform Header => _header;

        internal RectTransform HeaderInner => _headerInner;

        public void Adopt(Column column)
        {
            if (column == null || _columns.Contains(column)) return;
            _columns.Add(column);
            column.LayoutChanged = MarkDirty;
            MarkDirty();
        }

        public float HeaderHeight
        {
            get => _headerHeight;
            set
            {
                var h = Mathf.Max(0f, value);
                if (Mathf.Approximately(h, _headerHeight)) return;
                _headerHeight = h;
                MarkDirty();
            }
        }

        public int Frozen
        {
            get => _frozen;
            set
            {
                var n = Math.Max(0, value);
                if (n == _frozen) return;
                _frozen = n;
                MarkDirty();
            }
        }

        public void MarkDirty() => _dirty = true;

        // ───── layout ─────

        /// <summary>The width the columns share: a row's width — the viewport's, less the list's left and right padding.</summary>
        private float RowWidth() => Mathf.Max(0f, _viewport.rect.width - _list.PadLeft - _list.PadRight);

        /// <summary>
        /// Solves the columns again when something they depend on changed — a column, the frozen count, the header height,
        /// the padding, the row width — and places the header, the viewport and every realized row. Cheap when nothing did.
        /// </summary>
        public void Relayout(bool force = false)
        {
            if (_disposed) return;
            var width = RowWidth();
            if (!force && !_dirty && Mathf.Approximately(width, _solvedFor)) return;
            _dirty = false;
            _solvedFor = width;

            _inputs.Clear();
            foreach (var c in _columns)
                _inputs.Add(new TableLayoutModel.ColumnInput(c.DeclaredWidth ?? 0f, c.Grow, c.Hidden));
            _model.Solve(_inputs, _frozen, width);
            _version++;

            LayoutChrome();
            LayoutHeader();
            foreach (var row in _list.Slots) SyncRow(row);
        }

        /// <summary>The header row above the viewport, and the viewport below it.</summary>
        private void LayoutChrome()
        {
            var padL = _list.PadLeft;
            var padR = _list.PadRight;
            var h = _headerHeight;
            _header.gameObject.SetActive(h > 0f);
            _header.offsetMin = new Vector2(padL, -h);
            _header.offsetMax = new Vector2(-padR, 0f);

            // The ScrollRect no longer drives the viewport in table mode (its bars are AutoHide): the list does.
            _viewport.anchorMin = Vector2.zero;
            _viewport.anchorMax = Vector2.one;
            _viewport.offsetMin = Vector2.zero;
            _viewport.offsetMax = new Vector2(0f, -h);
        }

        private void LayoutHeader()
        {
            _headerStrip.offsetMin = new Vector2(_model.FrozenWidth, 0f);
            _headerStrip.offsetMax = Vector2.zero;
            _headerInner.sizeDelta = new Vector2(_model.ScrollWidth, 0f);
            for (var i = 0; i < _columns.Count && i < _model.Places.Count; i++)
            {
                var column = _columns[i];
                var place = _model.Places[i];
                var parent = place.Frozen ? _header : _headerInner;
                if (column.RectTransform.parent != parent) column.RectTransform.SetParent(parent, worldPositionStays: false);
                column.Place(place.X, place.Width);
            }
            // Frozen header cells draw over the strip (they never overlap it, but keep the order the rows have).
            _headerStrip.SetAsFirstSibling();
        }

        // ───── rows ─────

        /// <summary>
        /// Makes a row over (spec §5.3), once: a strip and a slot per column under the row root's child host, and each
        /// column's cell — the root's direct child whose id is the column's <c>cell</c> — moved into its slot. The cell's
        /// own anchors and offsets were relative to the root; they are now relative to the slot, which is what the author wrote
        /// them for. Rows that are not template instances, or that already were made over, are left alone.
        /// </summary>
        public void PrepareRow(IControl row)
        {
            if (_disposed || row is not Control rc || rc.GameObject == null) return;
            if (rc.GameObject.TryGetComponent<TableRowParts>(out _)) return;
            var parts = rc.GameObject.AddComponent<TableRowParts>();
            var host = (RectTransform)rc.ChildHostTransform;
            parts.Host = host;

            parts.Strip = ProceduralBuilders.AddChild(host, StripName);
            parts.Strip.gameObject.AddComponent<RectMask2D>();
            parts.Inner = ProceduralBuilders.AddChild(parts.Strip, InnerName);
            parts.Inner.anchorMin = new Vector2(0f, 0f);
            parts.Inner.anchorMax = new Vector2(0f, 1f);
            parts.Inner.pivot = new Vector2(0f, 0.5f);

            parts.Slots = new RectTransform[_columns.Count];
            for (var i = 0; i < _columns.Count; i++)
            {
                var cellName = _columns[i].Cell;
                var slot = ProceduralBuilders.AddChild(parts.Inner, "Cell:" + (cellName ?? i.ToString()));
                slot.anchorMin = new Vector2(0f, 0f);
                slot.anchorMax = new Vector2(0f, 1f);
                slot.pivot = new Vector2(0f, 0.5f);
                parts.Slots[i] = slot;

                var cell = FindCell(rc, cellName);
                if (cell == null)
                {
                    _list.WarnTableOnce("table-cell:" + cellName,
                        $"no cell for column '{cellName}' — the row template's root has no direct child with id='{cellName}'; " +
                        "the column stays empty in that row.");
                    continue;
                }
                cell.LayoutHost.SetParent(slot, worldPositionStays: false);
            }
            SyncRow(row);
        }

        // A column's cell: the row root's direct child (in the description tree) with that id.
        private static Control FindCell(Control row, string cell)
        {
            if (string.IsNullOrEmpty(cell)) return null;
            if (!row.ScopedIds.TryGetValue(cell, out var found) || found is not Control c) return null;
            return c.Parent == row ? c : null;
        }

        /// <summary>Places a made-over row for the current layout when it was placed for an older one (or never).</summary>
        public void SyncRow(IControl row)
        {
            if (_disposed || row is not Control rc || rc.GameObject == null) return;
            if (!rc.GameObject.TryGetComponent<TableRowParts>(out var parts)) return;
            if (parts.Version == _version) return;
            parts.Version = _version;

            parts.Strip.anchorMin = Vector2.zero;
            parts.Strip.anchorMax = Vector2.one;
            parts.Strip.offsetMin = new Vector2(_model.FrozenWidth, 0f);
            parts.Strip.offsetMax = Vector2.zero;
            parts.Inner.sizeDelta = new Vector2(_model.ScrollWidth, 0f);

            var count = Math.Min(parts.Slots.Length, _model.Places.Count);
            for (var i = 0; i < count; i++)
            {
                var slot = parts.Slots[i];
                if (slot == null) continue;
                var place = _model.Places[i];
                var parent = place.Frozen ? parts.Host : parts.Inner;
                if (slot.parent != parent) slot.SetParent(parent, worldPositionStays: false);
                slot.sizeDelta = new Vector2(place.Width, 0f);
                slot.anchoredPosition = new Vector2(place.X, 0f);
                var visible = !_columns[i].Hidden;
                if (slot.gameObject.activeSelf != visible) slot.gameObject.SetActive(visible);
            }
            // The strip and the frozen slots go last, over the author's decorations (row background, rules).
            parts.Strip.SetAsLastSibling();
            for (var i = 0; i < count; i++)
                if (parts.Slots[i] != null && parts.Slots[i].parent == parts.Host) parts.Slots[i].SetAsLastSibling();
        }

        public void Dispose()
        {
            _disposed = true;
            foreach (var c in _columns) c.LayoutChanged = null;
        }
    }
}
