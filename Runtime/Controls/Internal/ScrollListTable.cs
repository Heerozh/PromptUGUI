using System;
using System.Collections.Generic;
using PromptUGUI.Application;
using R3;
using UnityEngine;
using UnityEngine.UI;

namespace PromptUGUI.Controls.Internal
{
    /// <summary>
    /// The table mode of a <see cref="ScrollList"/> (spec 2026-12-09-scrolllist-table §3): a header row above the viewport,
    /// every row's cells in per-column slots — the frozen columns' slots fixed, the others in a strip that clips them right of
    /// the frozen columns and moves sideways — and a second, invisible ScrollRect for the horizontal axis.
    /// <code>
    /// ScrollList root (PuiScrollRect: vertical only)
    /// ├─ Viewport (top inset = header height) ─ Content ─ row ─ [decorations] TableStrip(RectMask2D) ─ TableInner ─ slots
    /// │                                                          [frozen slots]
    /// ├─ Header ─ HeaderStrip(RectMask2D) ─ HeaderInner ─ scrolled columns;  frozen columns
    /// ├─ HScroll (PuiScrollRect: horizontal only, no graphic) ─ HContent (as wide as the scrolled columns)
    /// └─ Scrollbar (vertical, below the header)   Scrollbar axis="horizontal" (right of the frozen columns)
    /// </code>
    /// <para>Rows stay rows of the list: realized, recycled, parked, anchored exactly as before. The table makes a row over
    /// once, before its first bind (<see cref="PrepareRow"/>), places it again only when the layout changed since
    /// (<see cref="SyncRow"/>, by version), and keeps its strip at the horizontal offset.</para>
    /// <para>The horizontal offset is the one number <c>HContent.anchoredPosition.x</c>. <c>HScroll</c> has no graphic, so no
    /// event reaches it directly: the list's own ScrollRect locks each drag to the axis it starts along and hands the
    /// horizontal ones over (<see cref="PuiScrollRect.AxisPartner"/>), so inertia, elasticity and the bar are uGUI's own on
    /// both axes (spec §5.4, TBL-D5).</para>
    /// </summary>
    internal sealed class ScrollListTable : IScrollTickHost, IDisposable
    {
        internal const string HeaderName = "Header";
        internal const string StripName = "TableStrip";
        internal const string InnerName = "TableInner";
        internal const string HScrollName = "HScroll";

        internal const float DefaultHeaderHeight = 32f;
        // How far a row strip's clip reaches above and below the row: past any viewport, which then sets the vertical edge.
        private const float StripVerticalReach = 100000f;

        private readonly ScrollList _list;
        private readonly RectTransform _root;
        private readonly RectTransform _viewport;
        private readonly RectTransform _header;
        private readonly RectTransform _headerStrip;
        private readonly RectTransform _headerInner;
        private readonly RectTransform _hScrollRect;
        private readonly RectTransform _hContent;
        private readonly PuiScrollRect _hScroll;
        private readonly List<Column> _columns = new();
        private readonly List<TableLayoutModel.ColumnInput> _inputs = new();
        private readonly TableLayoutModel _model = new();
        private readonly List<IDisposable> _clicks = new();

        // The <Scrollbar> children in document order; routed per axis on every apply (RouteBars).
        private readonly List<Scrollbar> _bars = new();
        private Scrollbar _hBar;
        private bool _ownsHBar;
        private HashSet<Scrollbar> _parkedBars;

        private float _headerHeight = DefaultHeaderHeight;
        private int _frozen;
        private int _version;
        private bool _dirty = true;
        private float _solvedFor = float.NaN;
        private float _vRoom, _hRoom;   // the room the non-overlay bars take, as last placed
        private bool _disposed;

        public ScrollListTable(ScrollList list, RectTransform root, RectTransform viewport, PuiScrollRect vertical)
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

            _hScrollRect = ProceduralBuilders.AddChild(root, HScrollName);
            _hContent = ProceduralBuilders.AddChild(_hScrollRect, "HContent");
            _hContent.anchorMin = new Vector2(0f, 0f);
            _hContent.anchorMax = new Vector2(0f, 1f);
            _hContent.pivot = new Vector2(0f, 0.5f);
            _hScroll = _hScrollRect.gameObject.AddComponent<PuiScrollRect>();
            _hScroll.viewport = _hScrollRect;
            _hScroll.content = _hContent;
            _hScroll.horizontal = true;
            _hScroll.vertical = false;
            _hScroll.movementType = vertical.movementType;
            _hScroll.elasticity = vertical.elasticity;
            _hScroll.inertia = vertical.inertia;
            _hScroll.decelerationRate = vertical.decelerationRate;
            _hScroll.scrollSensitivity = vertical.scrollSensitivity;
            _hScroll.horizontalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;
            _hScroll.onValueChanged.AddListener(_ => ApplyOffset());
            _hScroll.Host = this;
            vertical.AxisPartner = _hScroll;

            LayoutChrome();
        }

        /// <summary>Where a <c>&lt;Column&gt;</c> is instantiated (the list adopts it right after).</summary>
        public RectTransform ColumnHost => _header;

        public IReadOnlyList<Column> Columns => _columns;

        public TableLayoutModel Model => _model;

        internal RectTransform Header => _header;
        internal RectTransform HeaderInner => _headerInner;
        internal PuiScrollRect HorizontalScroll => _hScroll;
        internal Scrollbar HorizontalBar => _hBar;

        public void Adopt(Column column)
        {
            if (column == null || _columns.Contains(column)) return;
            _columns.Add(column);
            column.LayoutChanged = MarkDirty;
            // A header click sorts through the list, which tells every column (ShowSort); OnClick itself fires for any click.
            _clicks.Add(column.OnClick.Subscribe(_ => _list.OnHeaderClicked(column)));
            var sort = _list.Sort;
            column.SetSortState(column.Cell != null && column.Cell == sort.Cell, sort.Direction);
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

        // The room a bar takes out of the viewport: none when it draws over the content (overlay) or is hidden (AutoHide).
        private static float RoomOf(Scrollbar bar) =>
            bar != null && !bar.IsOverlay && bar.GameObject != null && bar.GameObject.activeSelf
                ? Mathf.Max(0f, bar.CurrentThickness + bar.ResolvedSpacing)
                : 0f;

        /// <summary>
        /// Solves the columns again when something they depend on changed — a column, the frozen count, the header height,
        /// the padding, a bar showing or hiding, the row width — and places the header, the viewport, the horizontal
        /// scroller, the bars and every realized row. Cheap when nothing did.
        /// </summary>
        public void Relayout(bool force = false)
        {
            if (_disposed) return;
            var vRoom = RoomOf(_list.VerticalBar);
            var hRoom = RoomOf(_hBar);
            if (!Mathf.Approximately(vRoom, _vRoom) || !Mathf.Approximately(hRoom, _hRoom))
            {
                _vRoom = vRoom;
                _hRoom = hRoom;
                _dirty = true;
                // The rooms move the viewport (its rect is live at once), so the row width read below is the new one.
                LayoutChrome();
            }
            var width = RowWidth();
            if (!force && !_dirty && Mathf.Approximately(width, _solvedFor)) return;
            _dirty = false;
            _solvedFor = width;

            _inputs.Clear();
            foreach (var c in _columns)
                _inputs.Add(new TableLayoutModel.ColumnInput(c.DeclaredWidth ?? 0f, c.Grow, c.Hidden));
            _model.Solve(_inputs, _frozen, width);
            _version++;
            ShowSort(_list.Sort);   // a column's cell may have changed with a variant

            LayoutChrome();
            LayoutHeader();
            LayoutHorizontal();
            _list.VerticalBar?.RefreshGeometry();
            _hBar?.RefreshGeometry();
            foreach (var row in _list.Slots) SyncRow(row);
        }

        /// <summary>The header row above the viewport, and the viewport below it, with the bars' room taken out.</summary>
        private void LayoutChrome()
        {
            var padL = _list.PadLeft;
            var padR = _list.PadRight;
            var h = _headerHeight;
            _header.gameObject.SetActive(h > 0f);
            _header.offsetMin = new Vector2(padL, -h);
            _header.offsetMax = new Vector2(-(padR + _vRoom), 0f);

            // The ScrollRect does not drive the viewport in table mode (its bars are AutoHide): the list does.
            _viewport.anchorMin = Vector2.zero;
            _viewport.anchorMax = Vector2.one;
            _viewport.offsetMin = new Vector2(0f, _hRoom);
            _viewport.offsetMax = new Vector2(-_vRoom, -h);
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
            // Frozen header cells draw over the strip, as in the rows.
            _headerStrip.SetAsFirstSibling();
        }

        /// <summary>The horizontal scroller covers the scrolled part of the body; its content is as wide as the scrolled columns.</summary>
        private void LayoutHorizontal()
        {
            _hScrollRect.anchorMin = Vector2.zero;
            _hScrollRect.anchorMax = Vector2.one;
            _hScrollRect.offsetMin = new Vector2(_list.PadLeft + _model.FrozenWidth, _hRoom);
            _hScrollRect.offsetMax = new Vector2(-(_list.PadRight + _vRoom), -_headerHeight);
            _hContent.sizeDelta = new Vector2(_model.ScrollWidth, 0f);
            // Narrower than before: snap back into range rather than spring back (spec §5.4).
            var max = _model.MaxOffset;
            var offset = HorizontalOffset;
            if (offset > max) ShiftOffset(max - offset);
            else if (offset < 0f) ShiftOffset(-offset);
            ApplyOffset();
        }

        // ───── the horizontal offset ─────

        /// <summary>How far the scrolled columns are moved left, ≥ 0. Setting it jumps there (clamped) and stops a fling.</summary>
        internal float HorizontalOffset
        {
            get => -_hContent.anchoredPosition.x;
            set
            {
                var target = Mathf.Clamp(value, 0f, _model.MaxOffset);
                _hScroll.StopMovement();
                ShiftOffset(target - HorizontalOffset);
                ApplyOffset();
            }
        }

        private void ShiftOffset(float delta)
        {
            if (Mathf.Abs(delta) > 0.0001f) _hScroll.ShiftContent(new Vector2(-delta, 0f));
        }

        /// <summary>Moves the header's strip and every realized row's strip to the current offset.</summary>
        private void ApplyOffset()
        {
            if (_disposed) return;
            var x = _hContent.anchoredPosition.x;
            SetX(_headerInner, x);
            foreach (var row in _list.Slots)
                if (row is Control rc && rc.GameObject != null && rc.GameObject.TryGetComponent<TableRowParts>(out var parts))
                    SetX(parts.Inner, x);
        }

        private static void SetX(RectTransform rt, float x)
        {
            var p = rt.anchoredPosition;
            if (!Mathf.Approximately(p.x, x)) rt.anchoredPosition = new Vector2(x, p.y);
        }

        void IScrollTickHost.OnScrollLateUpdate() => Relayout();   // the horizontal bar may have shown or hidden

        void IScrollTickHost.OnScrollEnabled() { }

        // ───── bars ─────

        /// <summary>A <c>&lt;Scrollbar&gt;</c> child; which axis it serves is decided once its <c>axis</c> is known (<see cref="RouteBars"/>).</summary>
        public void AdoptBar(Scrollbar bar)
        {
            if (bar != null && !_bars.Contains(bar)) _bars.Add(bar);
        }

        /// <summary>
        /// Gives each axis its bar (spec §5.6): the first bar not declared horizontal is the vertical one (returned for the list
        /// to wire), the first declared horizontal is this table's; any other is parked with a warning. Runs on every apply —
        /// after the bars' own, so their <c>axis</c> is known.
        /// </summary>
        public Scrollbar RouteBars()
        {
            Scrollbar vertical = null, horizontal = null;
            foreach (var bar in _bars)
            {
                if (bar == null || bar.GameObject == null || (_parkedBars != null && _parkedBars.Contains(bar))) continue;
                if (bar.DeclaredHorizontal == true)
                {
                    if (horizontal == null) horizontal = bar;
                    else Park(bar);
                }
                else
                {
                    if (vertical == null) vertical = bar;
                    else Park(bar);
                }
            }
            if (horizontal != null && horizontal != _hBar)
            {
                if (_ownsHBar) _hBar?.Dispose();
                _ownsHBar = false;
                WireHorizontal(horizontal);
            }
            return vertical;
        }

        private void Park(Scrollbar bar)
        {
            (_parkedBars ??= new HashSet<Scrollbar>()).Add(bar);
            UILog.Warn(bar,
                $"[{PromptUGUI.Lint.ScrollbarRules.DuplicateCode}] <ScrollList id='{_list.Id}'>: a second <Scrollbar> for the " +
                $"same axis (id='{bar.Id}') — a table takes one vertical and one horizontal bar; the first of each in document " +
                "order is used and this one is parked inactive.");
            bar.GameObject.SetActive(false);
        }

        /// <summary>No horizontal <c>&lt;Scrollbar&gt;</c> was authored: build the stock one. Once.</summary>
        public void EnsureDefaultHorizontalBar()
        {
            if (_hBar != null) return;
            var go = new GameObject(Scrollbar.NodeName, typeof(RectTransform));
            go.transform.SetParent(_root, worldPositionStays: false);
            var bar = new Scrollbar();
            bar.AttachTo(go);
            bar.AttachHost(_list);
            _ownsHBar = true;
            WireHorizontal(bar);
        }

        private void WireHorizontal(Scrollbar bar)
        {
            _hBar = bar;
            bar.Orient(vertical: false);
            _hScroll.horizontalScrollbar = bar.Bar;
            ApplyHorizontalBarPolicy();
            MarkDirty();
        }

        /// <summary>A bar's own attributes changed: re-read what lives on the ScrollRect side, and place things again.</summary>
        public void OnBarChanged(Scrollbar bar)
        {
            if (bar == _hBar) ApplyHorizontalBarPolicy();
            MarkDirty();
        }

        private void ApplyHorizontalBarPolicy()
        {
            if (_hBar == null) return;
            _hScroll.horizontalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;
            _hScroll.horizontalScrollbarSpacing = _hBar.ResolvedSpacing;
        }

        /// <summary>Where a bar stops short of the list's edges (spec §5.6): the vertical one below the header (and above a
        /// horizontal bar that takes room), the horizontal one right of the frozen columns (and left of a vertical bar that does).</summary>
        public Vector2 InsetsFor(Scrollbar bar)
        {
            if (bar == null) return Vector2.zero;
            if (bar == _hBar) return new Vector2(_list.PadLeft + _model.FrozenWidth, _list.PadRight + _vRoom);
            if (bar == _list.VerticalBar) return new Vector2(_headerHeight, _hRoom);
            return Vector2.zero;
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
            var host = (RectTransform)rc.ChildHostTransform;
            if (host.TryGetComponent<LayoutGroup>(out _))
            {
                // Its layout group would lay the strip and the slots out as children: leave the row as it is.
                _list.WarnTableOnce(PromptUGUI.Lint.TableRules.RowLayoutCode,
                    $"the row's root is a layout group ({rc.GetType().Name}) — a table moves each cell out of the root " +
                    "into its column, so the root must position its children freely: use a <Frame> (or a <Btn>). The rows " +
                    "are shown as they are, without columns.");
                return;
            }
            var parts = rc.GameObject.AddComponent<TableRowParts>();
            parts.Host = host;

            parts.Strip = ProceduralBuilders.AddChild(host, StripName);
            // The strip clips sideways only (at the frozen edge and at the row's end) and leaves the top and the bottom to
            // the viewport. uGUI batches graphics under different RectMask2Ds only when their clip rects are equal: with
            // every row's strip clipping to the same rect, the scrolled cells of all the rows share draw calls.
            var stripMask = parts.Strip.gameObject.AddComponent<RectMask2D>();
            stripMask.padding = new Vector4(0f, -StripVerticalReach, 0f, -StripVerticalReach);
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
                    _list.WarnTableOnce(PromptUGUI.Lint.TableRules.CellCode,
                        $"no cell for column '{cellName}' — the row template's root has no direct child with id='{cellName}'; " +
                        "the column stays empty in that row.",
                        key: "cell:" + cellName);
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

        /// <summary>
        /// Brings a made-over row up to date: placed for the current layout when it was placed for an older one (or never), and
        /// its strip at the current horizontal offset — a row entering the window, or coming back from the pool, joins the others.
        /// </summary>
        public void SyncRow(IControl row)
        {
            if (_disposed || row is not Control rc || rc.GameObject == null) return;
            if (!rc.GameObject.TryGetComponent<TableRowParts>(out var parts)) return;
            if (parts.Version != _version)
            {
                parts.Version = _version;
                PlaceRow(parts);
            }
            SetX(parts.Inner, _hContent.anchoredPosition.x);
        }

        private void PlaceRow(TableRowParts parts)
        {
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

        /// <summary>Marks the column that sorts the list (selected, its caret, sort-* blocks); clears the others.</summary>
        public void ShowSort(ListSort sort)
        {
            foreach (var c in _columns)
                c.SetSortState(c.Cell != null && c.Cell == sort.Cell, sort.Direction);
        }

        public void Dispose()
        {
            _disposed = true;
            foreach (var c in _columns) c.LayoutChanged = null;
            foreach (var d in _clicks) d.Dispose();
            _clicks.Clear();
            if (_ownsHBar) _hBar?.Dispose();
            _hScroll.Host = null;
        }
    }
}
