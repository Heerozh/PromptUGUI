using System;
using System.Collections.Generic;
using System.Globalization;
using PromptUGUI.Application;
using PromptUGUI.Controls.Internal;
using PromptUGUI.Parser;
using PromptUGUI.Registry;
using R3;
using UnityEngine;
using UnityEngine.UI;
using UnityImage = UnityEngine.UI.Image;

namespace PromptUGUI.Controls
{
    public sealed class ScrollList : ProceduralControl, IHugContent, IScrollbarHost, IScrollTickHost
    {
        private UnityImage _bg;

        // height="hug" on a list means "as tall as the rows", not "as tall as the viewport I already
        // am" — so the content node answers, not this rect. SelfReportsContentSize stays false: the
        // ScrollList root carries no ILayoutElement, so inside a stack a HugElement has to publish it
        // (FND §1.4.3).
        float IHugContent.ContentSize(int axis)
        {
            if (_content == null) return 0f;
            // Content's group is off while the rows lay out on their own (spec 2026-12-16-virtual-list-rows §3.2), and
            // LayoutUtility skips a disabled element: read what the list's own placing pass computed.
            if (RowsLayOutThemselves && _layoutGroup != null)
                return axis == 1
                    ? Mathf.Max(_layoutGroup.minHeight, _layoutGroup.preferredHeight)
                    : Mathf.Max(_layoutGroup.minWidth, _layoutGroup.preferredWidth);
            return LayoutUtility.GetPreferredSize(_content, axis);
        }

        private protected override GameObject SurfaceHost => GameObject;
        private UnityImage _frame;
        private CrossAxisMaskImage _maskImage;
        private bool _maskExplicit;
        private PuiScrollRect _scroll;
        private RectTransform _viewport;
        // Built the first time the list hugs, then only enabled / disabled (SyncViewportLink).
        private LayoutLink _viewportLink;
        private RectTransform _content;
        private LayoutGroup _layoutGroup;
        private string _direction = "vertical";
        // The one bar (spec 2026-09-12 §5.4): an authored <Scrollbar> child adopted at instantiation,
        // else a default one this control builds in its first OnAfterApply. Re-oriented in place
        // when direction flips — there is no second, lazily built bar any more.
        private Scrollbar _bar;
        private bool _ownsBar;
        private string _itemTemplate;
        // spacing 两轴分开存：单列只用得上 V、单行只用得上 H，网格两个都用。padding 同理存解析后的
        // 四段而不是原串 —— 换组之后新组件的 padding 是全零，必须能原样重放。
        private float _spacingV;
        private float _spacingH;
        private int _padT, _padR, _padB, _padL;
        private int _columns;              // 0 = 不用网格，走 direction 的单列 / 单行
        private Vector2? _cellSize;
        // The row templates itemTemplate lists (spec 2026-12-16-virtual-list-rows §3.1); null while it is unset. Each row is
        // built from one of them and remembered in _rowKind when there are several — a row with no entry is template 0.
        private RowTemplates _templates;
        private readonly Dictionary<IControl, int> _rowKind = new();
        private readonly List<IControl> _slots = new();
        // 建出当前 _slots 的 itemTemplate 名（规范成单空格的整串）：Rebuild / Sync 拿它判断模板换没换。比名字不比
        // _templates 对象——ItemTemplate 是 [UIAttr]，每次 ReSolve 重放都会解析出一份新的，按对象比会次次误判。
        private string _slotsTemplate;
        private bool _staticCollected;
        private bool _bound;

        // BindItems (spec 2026-09-29-scrolllist-virtualization §5.5): the binding that produced the current
        // rows, how many items its last push had, and a reusable newToOld buffer.
        private IItemBinding _binding;
        private int _itemCount;
        private int[] _remap = new int[16];
        private readonly List<IControl> _prevSlots = new();
        // Retired rows wait here until their deferred Destroy. Inactive, and it carries a DISABLED layout
        // group of Content's kind (a grid's for a grid): Control.ApplyCommon asks the parent for a LayoutGroup
        // (a disabled one counts), so a ReSolve that replays a row sitting here takes the branch it takes in
        // Content — on the free-positioning branch a width="stretch" row root would throw.
        private RectTransform _pool;
        private bool _disposed;

        // Table mode (spec 2026-12-09-scrolllist-table): a list with <Column> children. Fixed when the list is built
        // (PreConfigureContent), like virtualize.
        private ScrollListTable _table;

        // virtualize= (spec 2026-09-29 §4.1): asked for, and fixed, when the list is built
        // (PreConfigureContent); granted unless the list runs horizontally. Whether a virtual list is a grid
        // (columns ≥ 1, spec 2026-11-30-scrolllist-grid-virtualization) or one column is fixed at the same time.
        private bool _virtualAsked;
        private bool _virtual;
        private bool _virtualGrid;
        private bool _reuseItems = true;
        private HashSet<string> _warnedCodes;

        // Virtual mode (§5). _slots[j] shows item _slotIndex[j]: contiguous after a sync, possibly not after
        // a push to an inactive list until it shows again.
        private readonly VirtualLayoutModel _model = new();
        // A virtual grid's geometry (spec 2026-11-30 §5.1): exact, nothing measured.
        private readonly VirtualGridModel _grid = new();
        private readonly List<int> _slotIndex = new();
        private readonly List<IControl> _parked = new();
        // Scratch for one sync / push, kept to avoid allocating per frame.
        private readonly List<IControl> _leaving = new();
        private readonly List<IControl> _nextSlots = new();
        private readonly List<int> _nextIndex = new();
        private readonly List<int> _toBind = new();
        private readonly Dictionary<int, IControl> _keep = new();
        // A sync (or a non-virtual rebuild) is running; a push arriving meanwhile waits in _queuedPush (VIR-P7).
        private bool _inSync;
        private Action _queuedPush;
        // A sync is owed: an inactive list got a push, the heights went stale, the list was enabled.
        private bool _pending;
        private bool _pendingBindAll;
        private Anchor? _pendingAnchor;
        private Vector2 _lastViewport;

        // Sticky edges (spec §5.4, VIR-P5): remembered, not re-derived from the geometry at every sync — a row
        // growing under the viewport, or the scrollbar appearing and the rows rewrapping, moves the geometry
        // without the user having scrolled anywhere. Only the user's own motion re-reads them.
        private bool _stickToEnd;
        private bool _stuckToStart = true;
        private bool _stuckToEnd;
        private float _lastEndScroll;

        // The realized rows' heights may be stale (width change, ReSolve, a row changed from outside): the next
        // sync re-measures even if the window did not move (§5.11).
        private bool _remeasure;
        // The first real sync forces the owning screen's layout once when the list was built this frame — a
        // list in a stack has no size before the canvas lays it out (§5.10).
        private bool _settled;
        private int _bornFrame;
        // A bind that threw during a push: rethrown once the sync is consistent again (§5.6).
        private System.Runtime.ExceptionServices.ExceptionDispatchInfo _bindError;
        private bool _syncIsPush;

        // Scrolling from code and the end (spec §4.2). _atEnd is written after a sync, a tick or a ScrollTo* — never in
        // the middle of one, so a subscriber that pushes does not re-enter (VIR-P7); a ScrollTo* made mid-sync waits.
        private readonly ReactiveProperty<bool> _atEnd = new(true);
        private Action _queuedScroll;
        // A list that does not window (a plain one, or a virtual one before its first push): a ScrollTo* made while it
        // was hidden, and whether a push came since the last tick — the end moved, but nobody has laid it out yet.
        private ScrollIntent _pendingScroll;
        private int _pendingScrollIndex;
        private bool _stickPending;
        // The axis Content is anchored for (-1 before the first layout mode). Only a new axis re-anchors Content — the
        // direction / columns setters behind ApplyLayoutMode replay on every ReSolve, and the scroll must survive them.
        private int _contentAxis = -1;

        /// <summary>Test hook: how many window syncs have run.</summary>
        internal int SyncCount { get; private set; }

        // Drag-to-reorder (spec 2026-09-16-scrolllist-drag-reorder). The driver and the catcher are
        // built lazily the first time reorder= turns on and stay; the flag alone decides whether a
        // press starts a session. Parameters are plain fields the driver reads at press time —
        // attribute arrival order is not something a setter can depend on.
        private ReorderDriver _reorder;
        private HitCatcher _catcher;
        private bool _reorderOn;
        private float _reorderHold = -1f;          // < 0 = auto (mouse 0 / touch 0.4s)
        private string _reorderHandle;
        private float _reorderDuration = 0.15f;
        private readonly Subject<(int From, int To)> _reordered = new();

        // DSS-D4: ScrollList 视口默认值（避免 0x0 不可见）；实际项目几乎都会显式写 size。
        private const float DefaultMainAxisLength = 200f;
        private const float DefaultCrossAxisLength = 160f;

        public override Vector2? GetNativeSize()
        {
            // Grid mode: the cells are authoritative across, so the default viewport is exactly wide
            // enough to hold the columns it was asked for — a flat 160 would clip the 4th of four
            // 66-wide columns before the author ever saw the list. The main axis stays the plain
            // default: how many ROWS are visible is a viewport choice, not a content one.
            // Note the scrollbar is not counted in: unless <Scrollbar overlay="true"> it still takes
            // (thickness + spacing) out of the viewport once the content overflows.
            if (IsGrid && _cellSize.HasValue)
            {
                var w = _padL + _padR
                        + _columns * _cellSize.Value.x
                        + Mathf.Max(0, _columns - 1) * _spacingH;
                return new Vector2(w, DefaultMainAxisLength);
            }
            return _direction == "horizontal"
                ? new Vector2(DefaultMainAxisLength, DefaultCrossAxisLength)
                : new Vector2(DefaultCrossAxisLength, DefaultMainAxisLength);
        }

        public int SlotCount => _slots.Count;

        /// <summary>Items in the last <see cref="BindItems{T,TSlot}"/> push; 0 before the first one.</summary>
        public int ItemCount => _itemCount;

        /// <summary>The rows in sibling order — static placeholders or <see cref="BindItems{T,TSlot}"/> rows.</summary>
        internal IReadOnlyList<IControl> Slots => _slots;

        // Drag and drop (spec 2026-11-16-drag-drop): edge autoscroll over a list that holds targets, and a row's index.
        internal RectTransform ContentRect => _content;
        internal RectTransform ViewportRect => _viewport;

        /// <summary>The slot index of the row whose layout host is <paramref name="host"/>; -1 when it is not one of them.</summary>
        internal int IndexOfRowHost(Transform host)
        {
            for (var i = 0; i < _slots.Count; i++)
            {
                var row = _slots[i];
                var rt = row is Control c ? c.LayoutHost : row?.RectTransform;
                if (rt == host) return Windowing && i < _slotIndex.Count ? _slotIndex[i] : i;
            }
            // The dragged row while its item is out of the window (spec 2026-12-12-virtual-list-drag §5.1).
            if (_pinOut && _pinRow != null && HostOf(_pinRow) == host) return _pinIndex;
            return -1;
        }

        // ───── the dragged row stays (spec 2026-12-12-virtual-list-drag §5.1) ─────

        // The row a drag source was lifted from — one session at a time, so one row: never handed to another item, parked
        // or bound again while pinned. _pinOut: its item left the window — the row stays in Content, active, out of the
        // layout (ignoreLayout, the value it had kept in _pinPrevIgnore), after every window row (the sibling pinning in
        // Reconcile pushes whatever is not a window row to the end), and out of _slots — the window, the measuring, the
        // anchoring and the hidden-row warnings never see it.
        private IControl _pinRow;
        private int _pinIndex = -1;
        private bool _pinOut;
        private bool _pinPrevIgnore;
        // The pinned row is itself the drag source (spec §5.3): the window's group keeps its place but leaves its position
        // to the drag, and the anchoring does not read it.
        private RectTransform _held;

        /// <summary>
        /// Holds (or lets go of) the pinned row's root while a drag carries it: it is not taken out of the flow — a
        /// placeholder would shift the window's cells and <c>ignoreLayout</c> means a hidden row here — the group just stops
        /// moving it (spec 2026-12-12-virtual-list-drag §5.3). Only the pinned row can be held.
        /// </summary>
        internal bool HoldRow(RectTransform rowHost, bool hold)
        {
            var column = Windowed;
            var grid = WindowedGrid;
            if (column == null && grid == null) return false;
            if (hold && (_pinRow == null || HostOf(_pinRow) != rowHost)) return false;
            if (!hold && rowHost != _held) return false;
            _held = hold ? rowHost : null;
            if (column != null) column.Held = _held;
            if (grid != null) grid.Held = _held;
            // The group is off (spec 2026-12-16-virtual-list-rows §3.2): the released row goes back to its place now.
            if (!hold && RowsLayOutThemselves) LayOutRows(everyRow: false);
            return hold;
        }

        /// <summary>
        /// Keeps the row whose layout host is <paramref name="rowHost"/> realized and bound to its item until
        /// <see cref="UnpinRow"/> — a drag was lifted from it. Only a list that windows recycles its rows: false for any
        /// other, and for a host that is not one of the window's rows.
        /// </summary>
        internal bool PinRow(RectTransform rowHost)
        {
            if (!Windowing || rowHost == null) return false;
            for (var j = 0; j < _slots.Count; j++)
            {
                if (HostOf(_slots[j]) != rowHost) continue;
                DropPin();
                _pinRow = _slots[j];
                _pinIndex = _slotIndex[j];
                _pinOut = false;
                return true;
            }
            return false;
        }

        /// <summary>The drag is over: the pinned row is the list's again — out of the window it is parked, like any row that left it.</summary>
        internal void UnpinRow(RectTransform rowHost)
        {
            if (_pinRow != null && HostOf(_pinRow) == rowHost) DropPin();
        }

        /// <summary>Whether <paramref name="t"/> is, or is inside, the pinned row while that row is out of the window.</summary>
        internal bool IsPinnedOut(Transform t)
        {
            if (!_pinOut || _pinRow == null || t == null) return false;
            var host = HostOf(_pinRow);
            return host != null && t.IsChildOf(host);
        }

        private void DropPin()
        {
            if (_pinRow == null) return;
            var row = _pinRow;
            var wasOut = _pinOut;
            if (_held != null) HoldRow(_held, false);
            _pinRow = null;
            _pinIndex = -1;
            _pinOut = false;
            if (!wasOut) return;
            var host = HostOf(row);
            if (host == null) return;   // destroyed from outside
            var element = host.GetComponent<LayoutElement>();
            if (element != null) element.ignoreLayout = _pinPrevIgnore;
            Park(row);
        }

        /// <summary>The pinned row's item left the window: the row stays, out of the layout.</summary>
        private void PinOut(IControl row)
        {
            if (_pinOut) return;
            var host = HostOf(row);
            _pinOut = true;
            // No LayoutElement → one with all -1: the group then reads the row's own layout properties, so nothing about
            // its sizing changes (the drag's TakeOut does the same).
            var element = host.GetComponent<LayoutElement>();
            if (element == null) element = host.gameObject.AddComponent<LayoutElement>();
            _pinPrevIgnore = element.ignoreLayout;
            element.ignoreLayout = true;
        }

        /// <summary>The pinned row's item is back in the window: the row is its row again — still bound to it.</summary>
        private void PinIn(IControl row)
        {
            if (!_pinOut) return;
            _pinOut = false;
            var host = HostOf(row);
            var element = host != null ? host.GetComponent<LayoutElement>() : null;
            if (element != null) element.ignoreLayout = _pinPrevIgnore;
            // A table moves only the window's rows sideways (spec 2026-12-09 §5.6): catch up with the offset and the columns.
            _table?.SyncRow(row);
        }

        /// <summary>
        /// The viewport shows the end of the list, or the content fits (spec 2026-09-29-scrolllist-virtualization §4.2).
        /// Read from the current layout: a plain list that was just pushed to still reports the previous content until
        /// the canvas lays it out.
        /// </summary>
        public bool IsAtEnd => _content == null || AtEnd(MainAxis, MainScroll(MainAxis));

        /// <summary>
        /// <see cref="IsAtEnd"/> as a stream: the current value on subscribe, then only changes. Written after every
        /// window sync, every scroll tick and every <c>ScrollTo*</c> — never in the middle of one.
        /// </summary>
        public Observable<bool> OnAtEndChanged => _atEnd;

        /// <summary>Jumps to the start (a fling in progress stops).</summary>
        public void ScrollToStart() => ScrollTo(ScrollIntent.Start, 0);

        /// <summary>Jumps to the end (a fling in progress stops); with <c>stickToEnd</c> the list follows the end again.</summary>
        public void ScrollToEnd() => ScrollTo(ScrollIntent.End, 0);

        /// <summary>
        /// Jumps so that item <paramref name="index"/>'s start edge is at the viewport's start edge, clamped to what can
        /// be scrolled. A virtual list counts its <see cref="ItemCount"/> items; any other list its
        /// <see cref="SlotCount"/> rows — static rows included (VIR-P3). A hidden list jumps when it shows.
        /// </summary>
        public void ScrollToIndex(int index)
        {
            var count = Windowing ? _itemCount : _slots.Count;
            if (index < 0 || index >= count)
                throw new ArgumentOutOfRangeException(nameof(index), index,
                    $"<ScrollList id='{Id}'> has {count} {(Windowing ? "items" : "rows")}");
            ScrollTo(ScrollIntent.Index, index);
        }

        /// <summary>
        /// Scrolls the least that shows <paramref name="target"/> whole — any control inside this list's rows: a
        /// row, or something deeper, such as one row of the single <c>&lt;TabBar&gt;</c> slot a list may hold
        /// (which <see cref="ScrollToIndex"/> cannot reach). A target taller than the viewport gets its start edge
        /// aligned instead. Clamped to what can be scrolled; a fling in progress stops; a hidden list scrolls when
        /// it shows. A virtual list scrolls to a target in one of its realized rows.
        /// <para>The list then <b>keeps following the target</b> while its geometry moves — a row unfolding, the
        /// list hugging its growing content — and lets go once nothing has moved for
        /// <see cref="FollowSettleTicks"/> frames, when the user scrolls, or on the next <c>ScrollTo*</c> /
        /// <c>ScrollIntoView</c>. So a host can select a row and bring it into view in the same frame, before
        /// its <c>checked@</c> animation has unfolded it.</para>
        /// </summary>
        public void ScrollIntoView(IControl target)
        {
            if (target == null) throw new ArgumentNullException(nameof(target));
            var host = FollowRect(target);
            if (host == null || _content == null || host == _content || !host.IsChildOf(_content))
                throw new ArgumentException(
                    $"<ScrollList id='{Id}'>: {target.GetType().Name} '{target.Id}' is not inside this list's rows " +
                    (_virtual ? "(a virtual list can only scroll to its realized rows — ScrollToIndex reaches any item)" : ""),
                    nameof(target));
            if (_disposed) return;
            if (_inSync)
            {
                // From a bind callback: once the sync is done, and the latest request wins (VIR-P7).
                _queuedScroll = () => ScrollIntoView(target);
                return;
            }
            _scroll.StopMovement();
            // Like ScrollToIndex: neither edge is sticky — the target stays where it was put.
            _stuckToStart = false;
            _stuckToEnd = false;
            _pendingScroll = ScrollIntent.None;
            _follow = target;
            _followTicks = 0;
            _followStable = 0;
            // Hidden: nothing can be laid out — the first tick after the list shows does it.
            if (!GameObject.activeInHierarchy) return;
            FollowStep();
            PublishAtEnd();
        }

        /// <summary>Frames of unchanged geometry after which <see cref="ScrollIntoView"/> stops following.</summary>
        internal const int FollowSettleTicks = 3;

        // A follow ends after this many frames whatever happens (a target that never stops moving).
        private const int FollowMaxTicks = 600;

        // ScrollIntoView's target while it is followed (null otherwise), and the follow's bookkeeping: frames
        // followed, frames in a row with no change, and that frame's (start, end, viewport, content) extents.
        private IControl _follow;
        private int _followTicks;
        private int _followStable;
        private Vector4 _followLast;
        private readonly Vector3[] _corners = new Vector3[4];

        // The box a target occupies: its layout wrapper when it has one.
        private static RectTransform FollowRect(IControl target) =>
            target is Control c ? c.LayoutHost : target.RectTransform;

        /// <summary>
        /// One step of <see cref="ScrollIntoView"/>: lays Content out, puts the target in view, and counts towards
        /// the settle. Ends the follow when the target is gone, out of the list, or hidden.
        /// </summary>
        private void FollowStep()
        {
            var host = FollowRect(_follow);
            if (host == null || !host.IsChildOf(_content) || !host.gameObject.activeInHierarchy)
            {
                _follow = null;
                return;
            }
            EnsureSettled();
            // A virtual list lays Content out in its own sync; a plain one is laid out here, this frame's growth
            // included — and a hugging one together with the layout it sits in, so the viewport is the size the
            // content gives it now, not one canvas pass behind (a stale, shorter viewport puts Content past its
            // end, and the ScrollRect's elasticity pulls it back over the next frames).
            if (!Windowing) LayoutRebuilder.ForceRebuildLayoutImmediate(HugsContent ? LayoutChainRoot() : _content);

            var axis = MainAxis;
            ExtentInContent(host, axis, out var start, out var end);
            var view = _viewport.rect.size[axis];
            var s = MainScroll(axis);
            var target = end - start > view || start < s ? start
                       : end > s + view ? end - view
                       : s;
            var max = EndScroll(axis);
            target = Mathf.Clamp(target, 0f, max);
            if (Mathf.Abs(target - s) > 0.01f)
            {
                if (Windowing && TryRowAnchor(host, target, out var anchor)) Sync(_pendingBindAll, anchor);
                else ShiftMain(axis, target - s);
            }
            _lastEndScroll = EndScroll(axis);

            var now = new Vector4(start, end, view, _content.rect.size[axis]);
            if (_followTicks > 0 && (now - _followLast).sqrMagnitude < 0.0001f) _followStable++;
            else _followStable = 0;
            _followLast = now;
            if (_follow != null && (_followStable >= FollowSettleTicks || ++_followTicks >= FollowMaxTicks)) _follow = null;
        }

        /// <summary>A laid-out rect's extent along the list's axis, as distances from Content's start edge.</summary>
        private void ExtentInContent(RectTransform host, int axis, out float start, out float end)
        {
            host.GetWorldCorners(_corners);
            var min = _content.InverseTransformPoint(_corners[0]);   // bottom-left
            var max = _content.InverseTransformPoint(_corners[2]);   // top-right
            var rect = _content.rect;
            if (axis == 1)
            {
                start = rect.yMax - max.y;
                end = rect.yMax - min.y;
            }
            else
            {
                start = min.x - rect.xMin;
                end = max.x - rect.xMin;
            }
        }

        /// <summary>
        /// A virtual list moves through its window: the target's row, held at the place that puts the viewport at
        /// <paramref name="scroll"/>.
        /// </summary>
        private bool TryRowAnchor(RectTransform host, float scroll, out Anchor anchor)
        {
            var rowHost = host;
            while (rowHost.parent != null && rowHost.parent != _content) rowHost = (RectTransform)rowHost.parent;
            for (var j = 0; j < _slots.Count; j++)
            {
                if (HostOf(_slots[j]) != rowHost) continue;
                anchor = new Anchor { Kind = AnchorKind.Item, Index = _slotIndex[j], Delta = TopOf(rowHost) - scroll, Snap = true };
                return true;
            }
            anchor = default;
            return false;
        }

        internal bool IsHorizontal => !IsGrid && _direction == "horizontal";

        /// <summary>True when this list only realizes the rows near its viewport (<c>virtualize="true"</c> that was granted).</summary>
        internal bool IsVirtual => _virtual;

        // A virtual list's runtime counterpart of the CLI's PUI-SCROLL-VIRTUAL-* errors: said once per code, by
        // the control that had to ignore something (VIR-P1).
        // Once per list and code — or per key, for a code that can be about several things (a column's cell, a sort key).
        private void WarnOnce(string code, string message, string key = null)
        {
            if ((_warnedCodes ??= new HashSet<string>()).Add(key ?? code))
                UILog.Warn(this, $"[{code}] <ScrollList id='{Id}'>: {message}");
        }

        // ───── drag-to-reorder (spec 2026-09-16) ─────

        /// <summary>
        /// A row was dragged to a new place: <c>(From, To)</c> are slot indices, <c>To</c> being the
        /// insert index AFTER removal (<c>list.RemoveAt(From); list.Insert(To, x)</c>). The rows and
        /// <see cref="Slots"/> are already in the new order when this fires, so a host that applies
        /// the same move to its data and pushes synchronously rebinds with zero visual change; a host
        /// that pushes the unchanged list pulls the rows back — the model is the truth.
        /// </summary>
        public Observable<(int From, int To)> OnReordered => _reordered;

        /// <summary>True from lift to release (the settle tween afterwards does not count).</summary>
        public bool IsReordering => _reorder != null && _reorder.IsSessionActive;

        internal bool ReorderEnabled => _reorderOn;
        internal float ReorderHold => _reorderHold;
        internal string ReorderHandle => _reorderHandle;
        internal float ReorderDuration => _reorderDuration;

        [UIAttr, Preserve]
        public bool Reorder
        {
            set
            {
                if (value && _virtual)
                {
                    WarnOnce(PromptUGUI.Lint.ScrollListRules.VirtualReorderCode,
                        "reorder is not available on a virtual list — its rows only exist near the viewport. " +
                        "Drag-to-reorder stays off.");
                    value = false;
                }
                _reorderOn = value;
                if (value && _reorder == null)
                {
                    _reorder = _content.gameObject.AddComponent<ReorderDriver>();
                    _reorder.Init(this, _content, _viewport);
                    _catcher = _content.gameObject.AddComponent<HitCatcher>();
                }
                if (_catcher != null) _catcher.enabled = value;
                if (!value) _reorder?.Cancel();
            }
        }

        /// <summary><c>auto</c> (mouse 0 / touch 0.4s, both 0 with a handle) or a duration; see the spec §4.1.</summary>
        [UIAttr("reorderHold"), Preserve]
        public string ReorderHoldAttr
        {
            set
            {
                if (string.IsNullOrEmpty(value) || value.Trim() == "auto") { _reorderHold = -1f; return; }
                if (TryParseSeconds(value, out var s)) _reorderHold = Mathf.Max(0f, s);
                else UILog.Warn(this, $"<ScrollList reorderHold='{value}'> is not 'auto' or a duration (0.4s / 400ms / 0.4); keeping the previous value.");
            }
        }

        /// <summary>Id of the node inside each row a drag has to start on; unset = the whole row.</summary>
        [UIAttr("reorderHandle"), Preserve]
        public string ReorderHandleAttr
        {
            set => _reorderHandle = string.IsNullOrEmpty(value) ? null : value;
        }

        /// <summary>Squeeze / settle tween length; <c>0</c> = instant.</summary>
        [UIAttr("reorderDuration"), Preserve]
        public string ReorderDurationAttr
        {
            set
            {
                if (TryParseSeconds(value, out var s)) _reorderDuration = Mathf.Max(0f, s);
                else UILog.Warn(this, $"<ScrollList reorderDuration='{value}'> is not a duration (0.15s / 150ms / 0.15); keeping the previous value.");
            }
        }

        private static bool TryParseSeconds(string value, out float seconds)
        {
            try { seconds = AnimationSpec.ParseSeconds(value); return true; }
            catch (FormatException) { seconds = 0f; return false; }
            catch (ArgumentException) { seconds = 0f; return false; }
        }

        /// <summary>
        /// The driver committed a drop: keep <see cref="Slots"/> in step with the sibling order, and the binding's
        /// snapshot with the rows — a keyed push of the permuted list then finds every row on its own item.
        /// </summary>
        internal void PermuteSlots(int from, int to)
        {
            var row = _slots[from];
            _slots.RemoveAt(from);
            _slots.Insert(to, row);
            if (_binding != null && from < _binding.Count && to < _binding.Count) _binding.Move(from, to);
        }

        internal void RaiseReordered(int from, int to) => _reordered.OnNext((from, to));

        /// <summary>
        /// The driver lifted <paramref name="row"/>: fire its <c>lift</c> hooks. Returns whether the
        /// driver should apply its own default lift look — it does unless an authored <c>on="lift"</c>
        /// hook exists on the row, in which case the look is the author's alone (spec §4.3).
        /// </summary>
        internal bool NotifyLifted(IControl row)
        {
            var marker = MarkerOf(row);
            marker?.Lift();
            return marker == null || !marker.HasLiftHook;
        }

        internal void NotifyDropped(IControl row) => MarkerOf(row)?.Drop();

        /// <summary>
        /// A reorder cue for <paramref name="row"/> (spec 2026-11-23-ui-sfx-cues §7.12): its key looked up on the row's root,
        /// then on this list — where <c>reorder</c> is declared. Independent of any lift / drop hook.
        /// </summary>
        internal void RaiseReorderSfx(IControl row, string action)
        {
            if (row is Control c) c.RaiseSfx(action, this, kind: "reorder");
        }

        // The marker sits on the row's layout host (Content's direct child) — where the upward walk
        // in TriggerSourceResolver.FindLiftSource puts it. Null for a row nobody hooked.
        private static LiftMarker MarkerOf(IControl row)
        {
            var host = row is Control c ? c.LayoutHost : row?.RectTransform;
            return host != null ? host.GetComponent<LiftMarker>() : null;
        }

        // 静态 XML 子卡与 BindItems 建的卡都进 Content（同 Carousel 的 _strip）：挂在 ScrollList
        // 根上的子节点落在 Viewport 之外 —— 既不被裁剪、也不滚动、也不计入 Content 尺寸。
        protected internal override Transform ChildHostTransform => _content;

        public override void OnAttached()
        {
            _bornFrame = BornFrame.Capture();
            _bg = GameObject.GetComponent<UnityImage>() ?? GameObject.AddComponent<UnityImage>();
            _bg.color = ProceduralBuilders.DefaultContainerColor;
            ProceduralBuilders.ApplyDefaultInsetSprite(_bg);
            // The subclass adds the hooks a virtual list needs (spec 2026-09-29 §5.8) and behaves exactly like
            // ScrollRect otherwise.
            _scroll = GameObject.GetComponent<PuiScrollRect>() ?? GameObject.AddComponent<PuiScrollRect>();
            _scroll.Host = this;

            _viewport = ProceduralBuilders.AddChild(RectTransform, "Viewport");
            _viewport.pivot = new Vector2(0f, 1f);
            // The mask graphic goes on first, as our subclass: ApplyViewportMask reuses whatever Image
            // the node already carries, and this one also opens the cross-axis sides (§ApplyCrossAxisClip).
            _maskImage = _viewport.gameObject.AddComponent<CrossAxisMaskImage>();
            // Viewport mask 三态 + 默认 pugui_9slice_mask 圆角，见 ApplyViewportMask 注释 / spec §2.3。
            ProceduralBuilders.ApplyViewportMask(_viewport, null, ProceduralBuilders.SpriteMaskRoundedRect);
            _scroll.viewport = _viewport;

            _content = ProceduralBuilders.AddChild(_viewport, "Content");
            _scroll.content = _content;
            // Lets a lift / drop hook nested anywhere in a row find its row by walking up — the row is
            // the child of this node on the way. Always present: hooks bind while the row is still
            // being instantiated, before this list has even collected it (spec 2026-09-16 §4.2).
            _content.gameObject.AddComponent<ScrollListContentMarker>().Owner = this;

            _scroll.movementType = ScrollRect.MovementType.Elastic;
            _scroll.elasticity = 0.1f;
            _scroll.inertia = true;
            _scroll.decelerationRate = 0.135f;
            _scroll.scrollSensitivity = 1f;

            ApplyLayoutMode();
        }

        /// <summary>
        /// True when this list lays its items out as a grid: <c>columns</c> ≥ 1 and the direction is
        /// not horizontal. A row-major grid (<c>rows=</c>) is not in v1, so <c>direction="horizontal"</c>
        /// wins over <c>columns</c> here — the combination is a lint error
        /// (<c>PUI-SCROLL-COLUMNS-DIRECTION</c>) rather than a second layout to invent.
        /// </summary>
        internal bool IsGrid => _columns >= 1 && _direction != "horizontal";

        /// <summary>
        /// Configure the Content layout group from this node's own declaration BEFORE its children
        /// are instantiated into it. The apply pass is DFS post-order, so a child resolves its
        /// geometry against whatever group Content carries at instantiation time: without this, a
        /// grid list's children would measure against the boot <c>VerticalLayoutGroup</c> on the
        /// first pass and against the <c>GridLayoutGroup</c> on every <c>ReSolve</c> after, and a
        /// <c>&lt;Text scale=&gt;</c> cell would get the scale-host wrapper that <c>&lt;Grid&gt;</c>
        /// is excluded from. Idempotent — the ordinary setters still run in the apply pass.
        /// </summary>
        internal void PreConfigureContent(string direction, string columns, string virtualize = null, bool table = false)
        {
            // A table builds its header row now: its <Column> children are instantiated into it (spec 2026-12-09 §5.2).
            if (table && _table == null) _table = new ScrollListTable(this, RectTransform, _viewport, _scroll);
            _direction = string.IsNullOrEmpty(direction) ? "vertical" : direction;
            if (int.TryParse(columns, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n))
                _columns = Math.Max(0, n);

            // virtualize is decided here, once: it chooses Content's layout group before any child is built
            // into it, and switching mode later would mean rebuilding the group and the window (VIR-D10). So is
            // whether a virtual list is a grid or one column (spec 2026-11-30 §4.1, GRID-D5).
            _virtualAsked = bool.TryParse(virtualize, out var v) && v;
            _virtual = _virtualAsked && _direction != "horizontal";
            _virtualGrid = _virtual && _columns >= 1;
            if (_virtualAsked && !_virtual)
                WarnOnce(PromptUGUI.Lint.ScrollListRules.VirtualLayoutCode,
                    "virtualize needs a vertical list (one column or a grid); with direction=\"horizontal\" the list is " +
                    "not virtualized and lays out every row.");
            ApplyLayoutMode();
        }

        private void ApplyLayoutMode()
        {
            var wantGrid = IsGrid;
            var wantHorizontal = !wantGrid && _direction == "horizontal";
            var wantType = _virtual ? (_virtualGrid ? typeof(WindowedGridLayoutGroup) : typeof(WindowedVerticalLayoutGroup))
                         : wantGrid ? typeof(GridLayoutGroup)
                         : wantHorizontal ? typeof(HorizontalLayoutGroup)
                         : typeof(VerticalLayoutGroup);

            // Ensure Content carries the right LayoutGroup type, reusing it when unchanged. Object.Destroy is
            // deferred to end-of-frame in play mode, so a destroy-then-AddComponent in one frame collides with
            // the not-yet-removed group (LayoutGroup is [DisallowMultipleComponent]) — the add fails and the
            // deferred destroy then strands Content with no layout group (items collapse). Only swap on a real
            // type change, and DestroyImmediate so the slot is free before AddComponent (safe here: off the
            // app/ReSolve call stack, never a physics/animation/OnValidate callback). Mirrors TabBar.ApplyDirection.
            if (_layoutGroup == null || _layoutGroup.GetType() != wantType)
            {
                if (_layoutGroup != null)
                {
                    UnityEngine.Object.DestroyImmediate(_layoutGroup);
                    _layoutGroup = null;
                }
                if (_virtual && _virtualGrid) _layoutGroup = _content.gameObject.AddComponent<WindowedGridLayoutGroup>();
                else if (_virtual) _layoutGroup = _content.gameObject.AddComponent<WindowedVerticalLayoutGroup>();
                else if (wantGrid) _layoutGroup = _content.gameObject.AddComponent<GridLayoutGroup>();
                else if (wantHorizontal) _layoutGroup = _content.gameObject.AddComponent<HorizontalLayoutGroup>();
                else _layoutGroup = _content.gameObject.AddComponent<VerticalLayoutGroup>();
            }

            if (_layoutGroup is GridLayoutGroup grid)
            {
                // Column-major wrap from the top-left: rows grow downwards, which is the only
                // direction this mode scrolls.
                grid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
                grid.constraintCount = _columns;
                grid.startCorner = GridLayoutGroup.Corner.UpperLeft;
                grid.startAxis = GridLayoutGroup.Axis.Horizontal;
                grid.childAlignment = TextAnchor.UpperLeft;
            }
            else if (_layoutGroup is HorizontalOrVerticalLayoutGroup hv)
            {
                // Play mode's defaults, spelled out. AddComponent in edit mode (UIPreview, EditMode
                // tests) leaves childControl* OFF, and the group then lays rows out by their default
                // 100×100 rect instead of the LayoutElement ApplyCommon wrote — a <Frame height="30">
                // row previewed 100 tall and never stretched (spec 2026-09-16 §14.2). Same four values
                // Play mode has always had, so the runtime does not change; the editor now matches it.
                hv.childControlWidth = true;
                hv.childControlHeight = true;
                hv.childForceExpandWidth = true;
                hv.childForceExpandHeight = true;
            }

            var fitter = _content.GetComponent<ContentSizeFitter>()
                         ?? _content.gameObject.AddComponent<ContentSizeFitter>();

            _scroll.horizontal = wantHorizontal;
            _scroll.vertical = !wantHorizontal;
            fitter.horizontalFit = wantHorizontal ? ContentSizeFitter.FitMode.PreferredSize : ContentSizeFitter.FitMode.Unconstrained;
            fitter.verticalFit = wantHorizontal ? ContentSizeFitter.FitMode.Unconstrained : ContentSizeFitter.FitMode.PreferredSize;
            // Re-anchoring puts Content back at the start: only for a new axis. The setters that land here replay on every
            // ReSolve, and a list the user had scrolled (or that follows its end) must stay where it is.
            var axis = wantHorizontal ? 0 : 1;
            if (axis != _contentAxis)
            {
                _contentAxis = axis;
                if (wantHorizontal)
                {
                    // 左侧锚点：竖向铺满 viewport，水平方向由 ContentSizeFitter 撑开
                    _content.anchorMin = new Vector2(0f, 0f);
                    _content.anchorMax = new Vector2(0f, 1f);
                    _content.pivot = new Vector2(0f, 0.5f);
                }
                else
                {
                    // 顶部锚点：水平方向铺满 viewport，竖向由 ContentSizeFitter 撑开（网格模式共用这一支）
                    _content.anchorMin = new Vector2(0f, 1f);
                    _content.anchorMax = new Vector2(1f, 1f);
                    _content.pivot = new Vector2(0.5f, 1f);
                }
                _content.sizeDelta = Vector2.zero;
                _content.anchoredPosition = Vector2.zero;
                _scroll.MarkWritten();   // the list's own write, not the user's
            }
            ApplyGroupMetrics();
            ApplyCrossAxisClip();
            SyncContentDrive();

            // The bar follows the axis: not built here (an authored one may still be on its way —
            // children instantiate after PreConfigureContent), just pointed the right way if present.
            WireScrollbar();
        }

        /// <summary>
        /// A list scrolls along one axis, so the viewport clips along that axis only: a vertical list
        /// (and a grid) leaves its left / right open, a horizontal list its top / bottom. What that
        /// frees is a row's glow, its shadow, and the lift scale of a drag-to-reorder session — all of
        /// which the viewport used to cut at its edge. Rounded corners still clip (the stencil band
        /// stops at the sprite's 9-slice borders); a border-less custom mask keeps its whole shape.
        /// <para>Re-applied whenever the mask mode or the direction changes — both hands are idempotent.</para>
        /// </summary>
        private void ApplyCrossAxisClip()
        {
            if (_viewport == null) return;
            var open = IsHorizontal ? 1 : 0;   // the axis the band runs along = the one that stays open
            var rectMask = _viewport.GetComponent<RectMask2D>();
            if (rectMask != null)
            {
                // Clipping.FindCullAndClipWorldRect does xMin + padding.x / xMax - padding.z: a
                // negative padding pushes the clip rect out. Culling uses the same rect, so rows
                // scrolled out along the main axis are still culled.
                rectMask.padding = open == 0
                    ? new Vector4(-CrossAxisMaskImage.Reach, 0f, -CrossAxisMaskImage.Reach, 0f)
                    : new Vector4(0f, -CrossAxisMaskImage.Reach, 0f, -CrossAxisMaskImage.Reach);
            }
            if (_maskImage != null) _maskImage.SetBandAxis(open);
        }

        /// <summary>
        /// A hugging list (<c>hug</c> / <c>clamp(min, hug, max)</c>) is sized by the ClampFitter / HugElement on
        /// its root, from Content's preferred size — and the Viewport between them has no layout component, which
        /// breaks both uGUI walks: a row's dirty mark stops at Content, so the root never re-measures (a list bound
        /// after its first layout stays 0 tall, and rows added / hidden later never resize it). A
        /// <see cref="LayoutLink"/> on the Viewport carries the chain through, as on <see cref="Collapsible"/>'s
        /// body. Only while the list hugs: when its rows cannot change its size, Content stays a layout root of its
        /// own and a row change does not dirty the page above it.
        /// <para>Not while it windows either: its window dirties Content on every frame it moves, and a link would
        /// re-lay out the page above the list on every scrolled frame — several times over, as the ScrollRect
        /// re-lays out Content to place its bar. Its sync knows when the hug answer changes and hands only that up
        /// (<see cref="PublishHug"/>).</para>
        /// </summary>
        private void SyncViewportLink()
        {
            if (HugsContent && !Windowing)
            {
                _viewportLink ??= _viewport.gameObject.AddComponent<LayoutLink>();
                _viewportLink.enabled = true;
            }
            else if (_viewportLink != null)
            {
                _viewportLink.enabled = false;
            }
        }

        // Per axis, the hug size the last sync handed up; NaN = none yet.
        private Vector2 _publishedHug = new(float.NaN, float.NaN);

        /// <summary>
        /// A windowing list that hugs: after a sync, re-lay out the list's root (and the stack it sits in) when the
        /// size its hug resolves to has changed — a push, rows measured, a row hidden. A capped list scrolling at its
        /// cap resolves to the cap on every frame and dirties nothing above Content.
        /// </summary>
        private void PublishHug()
        {
            var changed = false;
            for (var axis = 0; axis < 2; axis++)
            {
                if (!TryResolveHug(axis, ((IHugContent)this).ContentSize(axis), out var size)) continue;
                var last = _publishedHug[axis];
                if (!float.IsNaN(last) && Mathf.Abs(size - last) <= 0.01f) continue;
                _publishedHug[axis] = size;
                changed = true;
            }
            if (changed) LayoutRebuilder.MarkLayoutForRebuild(RectTransform);
        }

        // ───── the ScrollRect's tick (IScrollTickHost, spec 2026-09-29 §5.8) ─────

        void IScrollTickHost.OnScrollLateUpdate()
        {
            if (_inSync || _disposed) return;
            // A column, the frozen count or the row width changed: place the header and the rows again first.
            _table?.Relayout();
            if (Windowing) WindowTick();
            else PlainTick();
            PublishAtEnd();
        }

        /// <summary>
        /// A list that does not window: a <c>ScrollTo*</c> made while it was hidden, and <c>stickToEnd</c> — the end
        /// moved (a push, a row that rewrapped, the viewport) while the list was stuck to it (§5.4, VIR-P5).
        /// </summary>
        private void PlainTick()
        {
            if (TickMotion()) RecomputeStuck();
            if (_pendingScroll != ScrollIntent.None)
            {
                var intent = _pendingScroll;
                _pendingScroll = ScrollIntent.None;
                _stickPending = false;
                ApplyScroll(intent, _pendingScrollIndex);
                return;
            }
            if (_follow != null)
            {
                FollowStep();
                _stickPending = false;
                return;
            }
            var axis = MainAxis;
            if (_stickToEnd && _stuckToEnd && !_scroll.IsDragging)
            {
                // Keep the distance to the end the list had at the last tick: 0 at rest, the pull of an elastic bounce
                // while it plays out. A push is not laid out yet — Content is laid out here, once per pushed frame.
                var fromEnd = MainScroll(axis) - _lastEndScroll;
                if (_stickPending)
                {
                    EnsureSettled();
                    LayoutRebuilder.ForceRebuildLayoutImmediate(_content);
                }
                var end = EndScroll(axis);
                if (_stickPending || end != _lastEndScroll)
                {
                    var target = end + fromEnd;
                    if (_scroll.velocity == Vector2.zero) target = Mathf.Clamp(target, 0f, end);
                    ShiftMain(axis, target - MainScroll(axis));
                }
            }
            _stickPending = false;
            _lastEndScroll = EndScroll(axis);
        }

        private void WindowTick()
        {
            var userMoved = TickMotion();
            if (userMoved) RecomputeStuck();
            WindowSync(userMoved);
            if (_follow != null && !_inSync) FollowStep();
        }

        /// <summary>
        /// Whether Content moved since the list last placed it, for the sticky edges. While a
        /// <see cref="ScrollIntoView"/> follows, only the user's own drag / wheel takes over; any other motion is
        /// the ScrollRect's elasticity or leftover inertia (a hugging list growing under the content, say), which
        /// is stopped — the follow puts Content where it belongs.
        /// </summary>
        private bool TickMotion()
        {
            var moved = _scroll.ConsumeUserMotion();
            var input = _scroll.ConsumeUserInput();
            if (_follow == null) return moved;
            if (input)
            {
                _follow = null;   // the user took over
                return moved;
            }
            if (moved) _scroll.StopMovement();
            return false;
        }

        private void WindowSync(bool userMoved)
        {
            var size = _viewport.rect.size;
            // A grid's cells are cellSize whatever the width, and nothing in one is measured (spec 2026-11-30 §5.7).
            if (!_virtualGrid && size.x != _lastViewport.x)
            {
                // Narrower or wider: every text rewraps.
                _model.InvalidateAll();
                _remeasure = true;
            }
            var resized = size != _lastViewport;
            if (!_virtualGrid && !_remeasure && !_pending && RealizedRowsChanged()) _remeasure = true;
            if (_pending || _remeasure || userMoved || resized) Sync(_pendingBindAll, _pendingAnchor ?? CaptureAnchor());
        }

        /// <summary>
        /// A realized row no longer matches the model — its text was changed from outside, it animated, it was
        /// hidden. Compared row by row over the window, not by the total, which float error and collapsed rows fool.
        /// </summary>
        private bool RealizedRowsChanged()
        {
            for (var j = 0; j < _slots.Count; j++)
            {
                var host = HostOf(_slots[j]);
                if (host == null) return true;
                var collapsed = IsCollapsedRow(host);
                if (collapsed != _model.IsCollapsed(_slotIndex[j])) return true;
                if (!collapsed && Mathf.Abs(host.rect.height - _model.HeightOf(_slotIndex[j])) > 0.01f) return true;
            }
            return false;
        }

        private static bool IsCollapsedRow(RectTransform host)
        {
            if (!host.gameObject.activeSelf) return true;
            var element = host.GetComponent<LayoutElement>();
            return element != null && element.ignoreLayout;
        }

        void IScrollTickHost.OnScrollEnabled()
        {
            if (Windowing) _pending = true;
        }

        // ───── scrolling from code (spec 2026-09-29 §4.2) ─────

        private enum ScrollIntent : byte
        {
            None,
            Start,
            End,
            Index,
        }

        // A pixel of slack for "at an edge": float error, a sub-pixel elastic rest.
        private const float EdgeSlop = 1f;

        /// <summary>The list realizes a window of its items: virtual and bound. Before its first push a virtual list is a plain one.</summary>
        private bool Windowing => _virtual && _binding != null;

        private int MainAxis => IsHorizontal ? 0 : 1;

        // How far the list is scrolled from its start along its axis, and the farthest it goes. A column's Content moves
        // up (+y) to scroll down; a row's moves left (−x) to scroll right.
        private float MainScroll(int axis) => axis == 1 ? _content.anchoredPosition.y : -_content.anchoredPosition.x;

        private float EndScroll(int axis) => Mathf.Max(0f, _content.rect.size[axis] - _viewport.rect.size[axis]);

        // At the end: within a pixel of it or past it (an elastic pull) — or the content fits, which is both ends at once.
        private bool AtEnd(int axis, float scroll)
        {
            var end = EndScroll(axis);
            return end <= EdgeSlop || scroll >= end - EdgeSlop;
        }

        private void ShiftMain(int axis, float delta) =>
            _scroll.ShiftContent(axis == 1 ? new Vector2(0f, delta) : new Vector2(-delta, 0f));

        private void PublishAtEnd()
        {
            if (!_disposed) _atEnd.Value = IsAtEnd;
        }

        private void ScrollTo(ScrollIntent intent, int index)
        {
            if (_disposed) return;
            if (_inSync)
            {
                // From a bind callback: once the sync is done, and the latest one wins (VIR-P7).
                _queuedScroll = () => ScrollTo(intent, index);
                return;
            }
            _follow = null;   // the latest request wins over a ScrollIntoView still following
            _scroll.StopMovement();
            // The sticky edges follow the request (§5.4): the start is sticky again; the end is, if it is sticky at all;
            // after an index neither is — the item stays where it was put.
            _stuckToStart = intent == ScrollIntent.Start;
            _stuckToEnd = intent == ScrollIntent.End && _stickToEnd;
            if (Windowing)
            {
                var anchor = intent == ScrollIntent.Start ? SnapTo(AnchorKind.Start)
                           : intent == ScrollIntent.End ? SnapTo(AnchorKind.End)
                           : new Anchor { Kind = AnchorKind.Item, Index = index, Snap = true };
                if (!GameObject.activeInHierarchy)
                {
                    // Kept like a push's anchor: carried through later pushes, honoured when the list shows (§5.9).
                    _pendingAnchor = anchor;
                    _pending = true;
                    return;
                }
                Sync(_pendingBindAll, anchor);   // publishes IsAtEnd
                return;
            }
            if (!GameObject.activeInHierarchy)
            {
                // Nothing can be laid out while hidden: the first tick after the list shows does it.
                _pendingScroll = intent;
                _pendingScrollIndex = index;
                return;
            }
            ApplyScroll(intent, index);
            PublishAtEnd();
        }

        /// <summary>A plain list jumps at once — after laying Content out, which a push this frame has not been yet.</summary>
        private void ApplyScroll(ScrollIntent intent, int index)
        {
            EnsureSettled();
            LayoutRebuilder.ForceRebuildLayoutImmediate(_content);
            var axis = MainAxis;
            var end = EndScroll(axis);
            var target = 0f;
            if (intent == ScrollIntent.End) target = end;
            else if (intent == ScrollIntent.Index && _slots.Count > 0)
                target = StartOf(HostOf(_slots[Mathf.Clamp(index, 0, _slots.Count - 1)]), axis);
            ShiftMain(axis, Mathf.Clamp(target, 0f, end) - MainScroll(axis));
            _lastEndScroll = end;
        }

        // Distance from Content's start edge to a laid-out row's start edge: its top in a column, its left in a row.
        private static float StartOf(RectTransform host, int axis) =>
            axis == 1 ? TopOf(host) : host.anchoredPosition.x - host.rect.width * host.pivot.x;

        // ───── the scrollbar (IScrollbarHost) ─────

        RectTransform IScrollbarHost.ScrollbarHost => RectTransform;

        void IScrollbarHost.AdoptScrollbar(Scrollbar bar)
        {
            if (_table != null)
            {
                // A table takes a bar per axis; which is which is known once the bars' axis= is applied (RouteBars).
                _table.AdoptBar(bar);
                bar.AttachHost(this);
                return;
            }
            if (_bar != null && _bar != bar)
            {
                UILog.Warn(bar,
                    $"[{PromptUGUI.Lint.ScrollbarRules.DuplicateCode}] <ScrollList id='{Id}'>: a second " +
                    $"<Scrollbar> (id='{bar.Id}') — a host takes one bar; the first in document order is " +
                    "used and this one is parked inactive.");
                bar.GameObject.SetActive(false);
                return;
            }
            _bar = bar;
            _ownsBar = false;
            bar.AttachHost(this);
            WireScrollbar();
        }

        void IScrollbarHost.OnScrollbarChanged(Scrollbar bar)
        {
            if (bar == _bar) ApplyScrollbarPolicy();
            _table?.OnBarChanged(bar);
        }

        Vector2 IScrollbarHost.ScrollbarInsets(Scrollbar bar) => _table != null ? _table.InsetsFor(bar) : Vector2.zero;

        /// <summary>The bar of the list's own axis (a table's vertical bar); null before the first apply.</summary>
        internal Scrollbar VerticalBar => _bar;

        // ───── sorting (spec 2026-12-09-scrolllist-table §4.2 / §5.7) ─────

        // Made on first use: a list that never sorts keeps no copy of the host's order.
        private ListSorter _sorter;

        private ListSorter Sorter => _sorter ??= new ListSorter();

        /// <summary>
        /// Registers (or replaces) the value column <paramref name="cell"/> sorts by — compared with
        /// <paramref name="comparer"/>, or <see cref="Comparer{T}.Default"/>. <typeparamref name="T"/> is the item type of
        /// <c>BindItems</c>; a push of another type throws <see cref="InvalidOperationException"/>. A list already sorted by
        /// <paramref name="cell"/> (<c>sortBy</c> comes before any key) shows the sort as soon as the key arrives.
        /// </summary>
        public void SortKey<T, TValue>(string cell, Func<T, TValue> value, IComparer<TValue> comparer = null)
        {
            var had = Sorter.HasKey(cell);
            _sorter.Register(cell, value, comparer);
            // Sorted by this column with no value until now: the list has shown the host's order — show the sort.
            if (!had && _sorter.State.Cell == cell) ShowSortChange();
        }

        /// <summary>Sorts by <paramref name="cell"/> in <paramref name="direction"/>. Scrolls to the start when the sort changes.</summary>
        public void SortBy(string cell, SortDirection direction) => ChangeSort(new ListSort(cell, direction));

        /// <summary>
        /// What a click on <paramref name="cell"/>'s header does: sorts by it in its column's <c>sort</c> direction (ascending
        /// for a cell with no sortable column), or the other way when it already sorts the list.
        /// </summary>
        public void SortBy(string cell)
        {
            if (string.IsNullOrEmpty(cell))
            {
                ClearSort();
                return;
            }
            if (Sorter.Toggle(cell, FirstDirectionOf(cell))) ShowSortChange();
        }

        /// <summary>Back to the order the host pushed. Scrolls to the start when the list was sorted.</summary>
        public void ClearSort()
        {
            if (_sorter != null) ChangeSort(ListSort.None);
        }

        /// <summary>The current sort; <see cref="ListSort.None"/> = the host's order.</summary>
        public ListSort Sort => _sorter?.State ?? ListSort.None;

        /// <summary>The current sort on subscribe, then every change (equal values are not repeated).</summary>
        public Observable<ListSort> OnSortChanged => Sorter.OnChanged;

        /// <summary>
        /// The column to sort by at first: a column's <c>cell</c>, in that column's <c>sort</c> direction. <b>Runtime-owned</b>
        /// (spec §4.1): once a header click or <see cref="SortBy(string)"/> / <see cref="ClearSort"/> changed the sort, a
        /// ReSolve does not put it back.
        /// </summary>
        [UIAttr("sortBy"), Preserve]
        public string SortByAttr
        {
            set
            {
                var cell = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
                if (cell == null) ClearSort();
                else ChangeSort(new ListSort(cell, FirstDirectionOf(cell)));
            }
        }

        // The sort as the runtime-state lock compares it (ControlAttributeApplier): "cell asc|desc", or "" for none.
        internal override string PeekRuntimeState()
        {
            var sort = Sort;
            return sort.IsSorted ? sort.Cell + (sort.Direction == SortDirection.Ascending ? " asc" : " desc") : "";
        }

        /// <summary>A header was clicked: a sortable column sorts the list (§5.7); any other click changes nothing.</summary>
        internal void OnHeaderClicked(Column column)
        {
            if (column == null || !column.Sortable || column.SortFirst is not SortDirection first) return;
            if (Sorter.Toggle(column.Cell, first)) ShowSortChange();
        }

        private void ChangeSort(ListSort sort)
        {
            if (Sorter.Set(sort)) ShowSortChange();
        }

        private SortDirection FirstDirectionOf(string cell)
        {
            if (_table != null)
                foreach (var c in _table.Columns)
                    if (c.Cell == cell && c.SortFirst is SortDirection first) return first;
            return SortDirection.Ascending;
        }

        /// <summary>The order shown changed: mark the header, re-push the host's last push in it, and go back to the start.</summary>
        private void ShowSortChange()
        {
            _table?.ShowSort(Sort);
            if (_binding == null) return;
            _binding.Resort(this);
            ScrollToStart();
        }

        /// <summary>Re-pushes <paramref name="binding"/>'s last push — the host's order, kept or (never sorted yet) as shown.</summary>
        internal void Resort<T, TSlot>(ItemBinding<T, TSlot> binding) where TSlot : class, IControl
        {
            if (!ReferenceEquals(binding, _binding)) return;
            OnPush(binding, binding.HostOrder ?? binding.Items);
        }

        private IReadOnlyList<T> SortPush<T, TSlot>(ItemBinding<T, TSlot> binding, IReadOnlyList<T> items)
            where TSlot : class, IControl
        {
            var host = binding.HostOrder ??= new List<T>();
            if (!ReferenceEquals(items, host))
            {
                // A copy: the host may edit the list it pushed, and a sort change re-pushes this order later.
                host.Clear();
                for (var i = 0; i < items.Count; i++) host.Add(items[i]);
            }
            var shown = _sorter.Apply(host, binding.SortBuffer ??= new List<T>(), out var missing);
            if (missing != null)
                WarnOnce(PromptUGUI.Lint.TableRules.SortKeyCode,
                    $"sorted by '{missing}', but no SortKey was registered for it — the list shows the host's order until one is.",
                    key: "sort-key:" + missing);
            return shown;
        }

        // ───── table mode (spec 2026-12-09-scrolllist-table) ─────

        /// <summary>True when the list is a table: it was built with <c>&lt;Column&gt;</c> children.</summary>
        internal bool IsTable => _table != null;

        internal ScrollListTable Table => _table;

        /// <summary>Where a <c>&lt;Column&gt;</c> child is instantiated: the header row. Null when the list is not a table.</summary>
        internal RectTransform ColumnHost => _table?.ColumnHost;

        /// <summary>Takes a <c>&lt;Column&gt;</c> child as the next column (document order).</summary>
        internal void AdoptColumn(Column column) => _table?.Adopt(column);

        /// <summary>The table's columns in document order; empty when the list is not a table.</summary>
        public IReadOnlyList<Column> TableColumns => _table != null ? _table.Columns : Array.Empty<Column>();

        internal int PadLeft => _padL;
        internal int PadRight => _padR;

        internal void WarnTableOnce(string code, string message, string key = null) => WarnOnce(code, message, key);

        /// <summary>
        /// The height of a table's header row (spec §4.1); the viewport and the vertical bar start below it. <c>0</c> = no
        /// header. Ignored by a list that is not a table.
        /// </summary>
        [UIAttr, Preserve]
        public float HeaderHeight
        {
            set { if (_table != null) _table.HeaderHeight = value; }
        }

        /// <summary>How many of a table's leading columns do not scroll sideways (spec §4.1). Ignored by a list that is not a table.</summary>
        [UIAttr, Preserve]
        public int FrozenColumns
        {
            set { if (_table != null) _table.Frozen = value; }
        }

        /// <summary>No <c>&lt;Scrollbar&gt;</c> was authored: build the stock one. Once.</summary>
        private void EnsureDefaultScrollbar()
        {
            if (_bar != null) return;
            var go = new GameObject(Scrollbar.NodeName, typeof(RectTransform));
            go.transform.SetParent(RectTransform, worldPositionStays: false);
            var bar = new Scrollbar();
            bar.AttachTo(go);
            _bar = bar;
            _ownsBar = true;
            bar.AttachHost(this);
            WireScrollbar();
        }

        /// <summary>
        /// Points the bar along the scrolling axis and hands it to the ScrollRect on that axis (the
        /// other axis is cleared — one bar, one axis). Idempotent; runs on every layout-mode change.
        /// </summary>
        private void WireScrollbar()
        {
            if (_bar == null || _scroll == null) return;
            var vertical = _direction != "horizontal";
            _bar.Orient(vertical);
            var bar = _bar.Bar;
            if (vertical)
            {
                if (_scroll.horizontalScrollbar == bar) _scroll.horizontalScrollbar = null;
                if (_scroll.verticalScrollbar != bar) _scroll.verticalScrollbar = bar;
            }
            else
            {
                if (_scroll.verticalScrollbar == bar) _scroll.verticalScrollbar = null;
                if (_scroll.horizontalScrollbar != bar) _scroll.horizontalScrollbar = bar;
            }
            ApplyScrollbarPolicy();
        }

        /// <summary>What lives on the ScrollRect side of the bar: overlay → visibility, spacing.</summary>
        private void ApplyScrollbarPolicy()
        {
            if (_bar == null || _scroll == null) return;
            // A table's viewport leaves room for its header, so the ScrollRect must not drive it: expand mode would stretch
            // it over the whole list (spec 2026-12-09 §5.6). The list makes the bar's room itself.
            var visibility = _bar.IsOverlay || _table != null
                ? ScrollRect.ScrollbarVisibility.AutoHide
                : ScrollRect.ScrollbarVisibility.AutoHideAndExpandViewport;
            _scroll.verticalScrollbarVisibility = visibility;
            _scroll.horizontalScrollbarVisibility = visibility;
            _scroll.verticalScrollbarSpacing = _bar.ResolvedSpacing;
            _scroll.horizontalScrollbarSpacing = _bar.ResolvedSpacing;
        }

        // 每次换组之后都要重放一遍：ControlAttributeApplier 遍历的是 HashSet，属性到达顺序不可依赖，
        // 所以 setter 只存值、这里统一下发到当前的 LayoutGroup 实例。LayoutGroup 的 setter 走
        // SetProperty（值相等就不 dirty），因此 ReSolve 里的空转重放不会引发多余的 layout rebuild。
        private void ApplyGroupMetrics()
        {
            if (_layoutGroup == null) return;
            switch (_layoutGroup)
            {
                // GridLayoutGroup.spacing 是 Vector2 (x = horizontal, y = vertical)
                case GridLayoutGroup g:
                    g.spacing = new Vector2(_spacingH, _spacingV);
                    if (_cellSize.HasValue) g.cellSize = _cellSize.Value;
                    break;
                case HorizontalLayoutGroup h: h.spacing = _spacingH; break;
                case VerticalLayoutGroup v: v.spacing = _spacingV; break;
            }
            _layoutGroup.padding = new RectOffset(_padL, _padR, _padT, _padB);
            // The group is off while the rows lay out on their own: its SetDirty does nothing. Place them again in the next
            // canvas update, and measure again at the next tick — the rest of a ReSolve may still be writing the rows.
            if (RowsLayOutThemselves)
            {
                _remeasure = true;
                RequestRowsLayout();
            }
        }

        // "X" | "V,H" —— 与 <Grid spacing> 和两段 padding 同序（竖向在前）。
        private static void ParseSpacing(string s, out float v, out float h)
        {
            v = h = 0f;
            if (string.IsNullOrEmpty(s)) return;
            var parts = s.Split(',');
            switch (parts.Length)
            {
                case 1: v = h = ParseSpacingPart(parts[0]); return;
                case 2: v = ParseSpacingPart(parts[0]); h = ParseSpacingPart(parts[1]); return;
                default:
                    throw new ArgumentException(
                    $"spacing '{s}' must be 1 or 2 numbers (a single gap, or \"V,H\")");
            }
        }

        private static float ParseSpacingPart(string p)
        {
            p = p.Trim();
            return (p.Length == 0 || p == "_")
                ? 0f
                : float.Parse(p, NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// One row template, or several separated by spaces (spec 2026-12-16-virtual-list-rows §3.1): <c>BindItems</c> with a
        /// template selector picks one per item, the first is the default.
        /// </summary>
        [UIAttr, Preserve]
        public string ItemTemplate
        {
            set
            {
                var names = PromptUGUI.Template.ItemTemplateNames.Split(value);
                var joined = string.Join(" ", names);
                // Resolved first: a list whose new value is rejected keeps the templates it had.
                _templates = ResolveTemplates(names, joined);
                _itemTemplate = joined;
            }
        }

        /// <summary>
        /// <c>false</c> = 每次推送整表销毁重建（2026-09-14 之前的行为）。给"宿主自己重排过行的兄弟序"、
        /// "行是自定义 Control、内部状态不经属性重置"这类场合。默认 <c>true</c>：行按位置复用（见 Rebuild）。
        /// </summary>
        [UIAttr, Preserve]
        public bool ReuseItems
        {
            get => _reuseItems;
            set
            {
                _reuseItems = value;
                if (!value && _virtual)
                    WarnOnce(PromptUGUI.Lint.ScrollListRules.VirtualReuseCode,
                        "reuseItems=\"false\" is ignored on a virtual list — it always recycles its rows.");
            }
        }

        /// <summary>
        /// Only realize the rows near the viewport (spec 2026-09-29-scrolllist-virtualization) — the cells of the rows
        /// near it, in a grid (spec 2026-11-30-scrolllist-grid-virtualization). Fixed when the list is built — it chooses
        /// Content's layout group — so a later change (a variant, a theme) is ignored with a warning. A vertical list only:
        /// with <c>direction="horizontal"</c> it is not granted.
        /// </summary>
        [UIAttr, Preserve]
        public bool Virtualize
        {
            set
            {
                if (value != _virtualAsked)
                    WarnOnce(PromptUGUI.Lint.ScrollListRules.VirtualVariantCode,
                        $"virtualize is fixed when the list is built; it stays {(_virtualAsked ? "on" : "off")} — " +
                        "a variant or theme cannot switch it.");
            }
        }

        /// <summary>
        /// While the viewport is at the end, pushes and size changes keep it there — a chat log. "At the end" is
        /// remembered, not re-measured: only the user scrolling away (or back) changes it, never a row growing under
        /// the viewport. With it on, the start is not sticky (loading older items at the top keeps the view on the
        /// item the user was reading).
        /// </summary>
        [UIAttr, Preserve]
        public bool StickToEnd
        {
            get => _stickToEnd;
            set
            {
                // Turned on: the list follows the end from here if it is at the end now (an empty one is).
                if (value && !_stickToEnd) _stuckToEnd = IsAtEnd;
                _stickToEnd = value;
                if (!value) _stuckToEnd = false;
            }
        }

        [UIAttr, Preserve]
        public string Direction
        {
            set
            {
                var direction = string.IsNullOrEmpty(value) ? "vertical" : value;
                // A virtual list is one vertical column for good; the field stays as is, since GetNativeSize,
                // the cross-axis clip and the scrollbar wiring all read it.
                if (_virtual && direction == "horizontal")
                {
                    WarnOnce(PromptUGUI.Lint.ScrollListRules.VirtualLayoutCode,
                        "direction=\"horizontal\" is ignored on a virtual list — it stays one vertical column.");
                    return;
                }
                _direction = direction;
                ApplyLayoutMode();
            }
        }

        /// <summary>
        /// Column count. <c>0</c> (the default) lays items out as the single column / row that
        /// <c>direction</c> describes; anything ≥ 1 switches Content to a <c>GridLayoutGroup</c> and
        /// makes <c>cellSize</c> required.
        /// <para>Spell <c>columns="0"</c> out when a variant has to LEAVE the grid — a variant that
        /// resolves to null is skipped rather than reverted (<c>ControlAttributeApplier</c> does
        /// <c>if (v == null) continue;</c>), so simply omitting the override would keep the grid.</para>
        /// <para>On a virtual list the shape is fixed when it is built (spec 2026-11-30-scrolllist-grid-virtualization §5.7): a
        /// virtual grid takes any new column count ≥ 1 (a variant with more columns in portrait) and ignores <c>0</c>; a virtual
        /// single column ignores <c>≥ 1</c>. Both warn once (<c>PUI-SCROLL-VIRTUAL-LAYOUT</c>).</para>
        /// </summary>
        [UIAttr, Preserve]
        public int Columns
        {
            set
            {
                var columns = Mathf.Max(0, value);
                if (_virtual && columns >= 1 != _virtualGrid)
                {
                    WarnOnce(PromptUGUI.Lint.ScrollListRules.VirtualLayoutCode, _virtualGrid
                        ? "columns=\"0\" is ignored on a virtual grid — whether a virtual list is a grid or one column is " +
                          "fixed when it is built; it stays a grid."
                        : "columns is ignored on a virtual single-column list — whether a virtual list is a grid or one " +
                          "column is fixed when it is built; it stays one column.");
                    return;
                }
                _columns = columns;
                ApplyLayoutMode();
            }
        }

        /// <summary>
        /// Uniform cell size <c>"WxH"</c> for grid mode; the children's own size is ignored there
        /// (<c>PUI-GRID-CHILD-SIZE</c>). Required whenever <c>columns</c> is set
        /// (<c>PUI-SCROLL-COLUMNS-CELLSIZE</c>) — without it every cell falls back to uGUI's 100×100.
        /// </summary>
        [UIAttr, Preserve]
        public string CellSize
        {
            set
            {
                var parsed = ParseCellSize(value);
                if (parsed.HasValue) _cellSize = parsed;
                ApplyGroupMetrics();
            }
        }

        // 格式错时告警并保留旧值（同 Carousel.DotSize）：一个笔误不该把整个 Screen 打不开。
        private Vector2? ParseCellSize(string value)
        {
            var x = value == null ? -1 : value.IndexOf('x');
            if (x > 0
                && float.TryParse(value.Substring(0, x), NumberStyles.Float, CultureInfo.InvariantCulture, out var w)
                && float.TryParse(value.Substring(x + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out var h))
                return new Vector2(w, h);
            if (!string.IsNullOrEmpty(value))
                UILog.Warn(this, $"<ScrollList cellSize='{value}'> is not 'WxH'; keeping the previous cell size.");
            return null;
        }

        /// <summary>
        /// Gap between items. One value = both axes; <c>"V,H"</c> = vertical, horizontal — the same
        /// written order as <c>&lt;Grid spacing&gt;</c> and the two-part <c>padding</c>. A single
        /// column only ever uses V and a single row only H; grid mode uses both.
        /// </summary>
        [UIAttr, Preserve]
        public string Spacing
        {
            set { ParseSpacing(value, out _spacingV, out _spacingH); ApplyGroupMetrics(); }
        }

        [UIAttr, Preserve]
        public string Padding
        {
            set
            {
                VStack.ParseTRBL(value, out _padT, out _padR, out _padB, out _padL);
                ApplyGroupMetrics();
                _table?.MarkDirty();   // the header lines up with the padded rows
            }
        }

        [UIAttr(IsColor = true), Preserve]
        public string Color
        {
            set
            {
                var spec = UI.Theme.ResolveSpec(value);
                Internal.ColorApplier.Apply(_bg, spec);
                Surface.SetFill(spec);
            }
        }

        [UIAttr, Preserve]
        public string Tint
        {
            set => ImageTint.Apply(_bg, value);
        }

        [UIAttr(IsSprite = true), Preserve]
        public string Sprite
        {
            set => _bg.sprite = UI.ResolveSprite(value);
        }

        [UIAttr(IsSprite = true), Preserve]
        public string Mask
        {
            set
            {
                _maskExplicit = true;
                ProceduralBuilders.ApplyViewportMask(
                    _viewport, value, ProceduralBuilders.SpriteMaskRoundedRect);
                ApplyCrossAxisClip();   // mask="" may have just added the RectMask2D
            }
        }

        private UnityImage EnsureFrame()
        {
            // 边框层：内容/滚动条之上、不被 mask（spec §2.1）。懒创建；层序由 OnAfterApply 钉住。
            _frame ??= ProceduralBuilders.AddImage(RectTransform, "Frame", raycast: false);
            return _frame;
        }

        [UIAttr(IsSprite = true), Preserve]
        public string Frame
        {
            set
            {
                var img = EnsureFrame();
                img.sprite = UI.ResolveSprite(value);
                ProceduralBuilders.AutoSlice(img);
            }
        }

        [UIAttr(IsColor = true), Preserve]
        public string FrameColor
        {
            set => Internal.ColorApplier.Apply(EnsureFrame(), UI.Theme.ResolveSpec(value));
        }

        internal override void OnBeforeApply()
        {
            base.OnBeforeApply();
            // An apply pass rewrites the rows' LayoutElement (flow= resets ignoreLayout) — a lifted
            // row would be pulled back into the layout under the finger. Structure changes and
            // gestures do not overlap: the session ends first, back at its origin (spec §5.7).
            _reorder?.Cancel();
            DragSession.BeforeStructureChange(_content);
            DropPin();
            // A virtual grid's pass may change its geometry (columns / cellSize / spacing per variant — a turn of the
            // screen): pin what the user looks at NOW, before anything is laid out on the new grid — the canvas may lay
            // the cells out at their new places before the list's next sync, and an anchor taken from there would
            // follow the cells instead of the view (spec 2026-11-30 §5.4). The sync that follows consumes it.
            if (_virtualGrid && Windowing && !_inSync && _pendingAnchor == null && GameObject.activeInHierarchy)
                _pendingAnchor = CaptureAnchor();
        }

        internal override void OnAfterApply()
        {
            base.OnAfterApply();
            // 首次 apply 把静态 XML 子卡收进 _slots —— apply 是 DFS 后序，到这里子节点已全部建好。
            // 只跑一次（_staticCollected），且 BindItems 调过之后（_bound）不再收：否则 ReSolve 会
            // 把已 Dispose 的旧引用收回来。同 CarouselView.SetStaticCards。
            if (!_staticCollected && !_bound)
            {
                _staticCollected = true;
                // The bar is chrome, not a slot — it lives beside the Viewport, never in Content.
                foreach (var c in Children)
                    if (c is not Scrollbar && c is not Column) _slots.Add(c);
            }
            // mask 未显式写时跟随 bg sprite：有图→圆角 stencil，sprite=""→直角 RectMask2D
            // （对齐 InputField 的 mask-tracks-border 先例；显式 mask= 一旦写过即 latch，跳过这里）。
            if (!_maskExplicit)
            {
                ProceduralBuilders.ApplyViewportMask(
                    _viewport, _bg != null && _bg.sprite != null ? null : "",
                    ProceduralBuilders.SpriteMaskRoundedRect);
                ApplyCrossAxisClip();
            }
            // A table routes its authored bars per axis now that their axis= is applied (spec 2026-12-09 §5.6).
            if (_table != null)
            {
                var vertical = _table.RouteBars();
                if (vertical != null && vertical != _bar)
                {
                    if (_ownsBar) _bar?.Dispose();
                    _bar = vertical;
                    _ownsBar = false;
                    WireScrollbar();
                }
            }
            // No authored <Scrollbar> arrived with the children — build the stock one now (children
            // instantiate before this apply, so by here the answer is final).
            EnsureDefaultScrollbar();
            if (_table != null)
            {
                _table.EnsureDefaultHorizontalBar();
                // Static placeholder rows are made over like bound ones, so a preview shows the table (spec 2026-12-09 §5.8).
                if (!_bound)
                    foreach (var row in _slots) _table.PrepareRow(row);
                _table.MarkDirty();
                _table.Relayout();
            }
            SyncViewportLink();
            // A ReSolve replays the static nodes (this one) BEFORE the rows, so the rows' new heights cannot be
            // measured here: mark them stale and let the next tick re-measure (§5.11).
            if (_virtual && _binding != null)
            {
                // A grid measures nothing: its sync reads the new metrics from the group (spec 2026-11-30 §5.7).
                if (!_virtualGrid)
                {
                    _model.InvalidateAll();
                    _remeasure = true;
                }
                _pending = true;
            }
            // The default bar may have just been appended after the frame —— 每轮 apply 后把 frame 钉回最顶。
            if (_frame != null) _frame.transform.SetAsLastSibling();
        }

        private RowTemplates ResolveTemplates(string[] names, string joined)
        {
            if (names.Length == 0) return null;
            var twice = PromptUGUI.Template.ItemTemplateNames.FirstDuplicate(names);
            if (twice != null)
                throw new ParseException($"<ScrollList itemTemplate='{joined}'>: '{twice}' is listed twice — list each row template once.");
            if (names.Length > 1 && _table != null)
                throw new ParseException(
                    $"<ScrollList itemTemplate='{joined}'>: a table takes one row template — its columns line up the cells " +
                    "of that one template's rows.");
            var factories = new Func<RectTransform, IControl>[names.Length];
            for (var i = 0; i < names.Length; i++) factories[i] = ResolveFactory(names[i]);
            return new RowTemplates(names, factories);
        }

        private Func<RectTransform, IControl> ResolveFactory(string tag)
        {
            if (string.IsNullOrEmpty(tag)) return null;
            // Template first, then a registered Control — one resolver shared with Carousel / TabBar /
            // Screen.Instantiate; only the not-found exception is ours (it is an attribute value error).
            var owner = PromptUGUI.Application.UI.OwnerScreenOf(this);
            if (PromptUGUI.Application.TemplateFactoryResolver.TryResolve(
                    owner, tag, $"itemTemplate='{tag}'", out var factory))
                return factory;
            throw new ParseException(
                $"<ScrollList itemTemplate='{tag}'>: tag is neither a registered Control nor a Template");
        }

        public IDisposable BindItems<T, TSlot>(
            Observable<IReadOnlyList<T>> source,
            Action<TSlot, T> bind)
            where TSlot : class, IControl =>
            Subscribe(source, new PositionalBinding<T, TSlot>(bind));

        public IDisposable BindItems<T>(
            Observable<IReadOnlyList<T>> source,
            Action<IControl, T> bind) =>
            BindItems<T, IControl>(source, bind);

        /// <summary>
        /// Rows follow their items by <paramref name="key"/> (spec 2026-09-29-scrolllist-virtualization §5.5):
        /// an append instantiates one row, a trim retires one, a reorder only moves siblings — every other row
        /// is reused, and every row is still re-bound on every push. The previous push is matched by key when it
        /// came from any keyed <c>BindItems</c> with the same key type, so a fresh
        /// <c>BindItems(Observable.Return(list), …, key)</c> per push works too. A null or duplicate key rejects
        /// the whole push (logged through R3; the list keeps showing the previous one).
        /// </summary>
        public IDisposable BindItems<T, TSlot, TKey>(
            Observable<IReadOnlyList<T>> source,
            Action<TSlot, T> bind,
            Func<T, TKey> key)
            where TSlot : class, IControl =>
            Subscribe(source, new KeyedBinding<T, TSlot, TKey>(bind, key ?? throw new ArgumentNullException(nameof(key))));

        public IDisposable BindItems<T, TKey>(
            Observable<IReadOnlyList<T>> source,
            Action<IControl, T> bind,
            Func<T, TKey> key) =>
            BindItems<T, IControl, TKey>(source, bind, key);

        /// <summary>
        /// Like <see cref="BindItems{T,TSlot}(Observable{IReadOnlyList{T}}, Action{TSlot,T})"/>, with a row template per item
        /// (spec 2026-12-16-virtual-list-rows §3.1): <paramref name="template"/> returns one of the names <c>itemTemplate</c>
        /// lists, or null for the first. A row only ever shows items of the template it was built from. A name the list does
        /// not list rejects the whole push (logged through R3; the list keeps showing the previous one).
        /// </summary>
        public IDisposable BindItems<T, TSlot>(
            Observable<IReadOnlyList<T>> source,
            Func<T, string> template,
            Action<TSlot, T> bind)
            where TSlot : class, IControl =>
            Subscribe(source, new PositionalBinding<T, TSlot>(bind, template ?? throw new ArgumentNullException(nameof(template))));

        public IDisposable BindItems<T>(
            Observable<IReadOnlyList<T>> source,
            Func<T, string> template,
            Action<IControl, T> bind) =>
            BindItems<T, IControl>(source, template, bind);

        /// <summary>Keyed, with a row template per item: rows follow their items by <paramref name="key"/> while the item keeps its template.</summary>
        public IDisposable BindItems<T, TSlot, TKey>(
            Observable<IReadOnlyList<T>> source,
            Func<T, string> template,
            Action<TSlot, T> bind,
            Func<T, TKey> key)
            where TSlot : class, IControl =>
            Subscribe(source, new KeyedBinding<T, TSlot, TKey>(bind, key ?? throw new ArgumentNullException(nameof(key)),
                                                              template ?? throw new ArgumentNullException(nameof(template))));

        public IDisposable BindItems<T, TKey>(
            Observable<IReadOnlyList<T>> source,
            Func<T, string> template,
            Action<IControl, T> bind,
            Func<T, TKey> key) =>
            BindItems<T, IControl, TKey>(source, template, bind, key);

        private IDisposable Subscribe<T, TSlot>(Observable<IReadOnlyList<T>> source, ItemBinding<T, TSlot> binding)
            where TSlot : class, IControl =>
            source.Subscribe(items => OnPush(binding, items ?? Array.Empty<T>()));

        private void OnPush<T, TSlot>(ItemBinding<T, TSlot> binding, IReadOnlyList<T> items)
            where TSlot : class, IControl
        {
            // A host that forgot .AddTo(screen): the list is gone, the stream is not.
            if (_disposed) return;
            if (_inSync)
            {
                // A push from inside a bind callback (or anything else running during a sync): the latest one
                // wins and runs as soon as this one is done — never in the middle of it (VIR-P7).
                _queuedPush = () => OnPush(binding, items);
                return;
            }
            if (_templates == null)
                throw new InvalidOperationException(
                    "ScrollList.itemTemplate must be set before BindItems is called");

            // A table places its rows for the current columns before any is bound (spec 2026-12-09 §5.3).
            _table?.Relayout();
            // A list that sorts shows the push in its sort; the host's order is kept for the next sort change (§5.7).
            if (_sorter != null) items = SortPush(binding, items);
            // Validation (null / duplicate key) throws here, before anything about the list has changed.
            binding.Accept(items, _binding, _itemCount, ref _remap, _templates);
            // Without keys row i may show another item after this push: no hold in the list may go on and confirm it
            // (spec 2026-12-13-btn-hold HOLD-D9). With keys, a row that keeps its item keeps its hold; one that loses it is
            // told in LoseAnchors.
            if (!binding.Keyed) HoldRegistry.CancelUnder(_content);
            var sameBinding = ReferenceEquals(binding, _binding);
            _binding = binding;
            _itemCount = items.Count;
            if (_virtual)
            {
                VirtualPush(items.Count, sameBinding);
                return;
            }

            var first = !_bound;
            _inSync = true;
            try { Rebuild(binding, items.Count); }
            catch
            {
                _queuedPush = null;
                _queuedScroll = null;
                throw;
            }
            finally { _inSync = false; }
            if (first)
            {
                // New rows open at the start — at the end with stickToEnd (§5.4 rule 3). Pushes never move a plain
                // list otherwise; the tick follows the end for a list stuck to it.
                _stuckToStart = true;
                _stuckToEnd = _stickToEnd;
            }
            _stickPending = true;
            RunQueued();
        }

        /// <summary>What a sync put off (VIR-P7): the latest push, then the latest <c>ScrollTo*</c>.</summary>
        private void RunQueued()
        {
            var push = _queuedPush;
            var scroll = _queuedScroll;
            _queuedPush = null;
            _queuedScroll = null;
            try { push?.Invoke(); }
            finally { scroll?.Invoke(); }
        }

        /// <summary>
        /// 复用（2026-09-14 scrolllist-row-reuse spec；2026-09-29 virtualization spec §5.5）：新第 j 项绑到
        /// <c>_remap[j]</c> 指的那一行 —— 无 key 时就是第 j 行（位置复用），有 key 时是那个 key 上一次所在的行。
        /// 复用的行不动 GO，只在再次 bind 之前释放上一次 bind 挂上的 <c>.AddTo(slot)</c> 订阅袋——把每个属性无条件
        /// 写一遍是 bind 回调的契约（SKILL）。整表重建只剩：静态占位卡在场的首次绑定（2026-09-10 spec 的规则）、
        /// <c>itemTemplate</c> 名变了、<c>reuseItems="false"</c>；被外部销毁的行只重建那一行。
        /// <para>先定结构、再 bind：没人要的旧行先退役（移出 Content 再销毁），兄弟序钉成数据序，然后才逐行 bind ——
        /// bind 回调看到的已是最终的列表。</para>
        /// </summary>
        private void Rebuild(IItemBinding binding, int count)
        {
            // A push mid-drag ends the session first (§5.7): Rebuild assumes row i is sibling i, which a
            // placeholder in Content would break, and the rows are about to be re-bound.
            _reorder?.Cancel();
            DragSession.BeforeStructureChange(_content);

            var full = !_bound || !ReuseItems || _slotsTemplate != _itemTemplate;
            if (full) ClearSlots();
            _slotsTemplate = _itemTemplate;

            _prevSlots.Clear();
            _prevSlots.AddRange(_slots);
            _slots.Clear();
            for (var j = 0; j < count; j++)
            {
                var from = full ? -1 : _remap[j];
                var kind = binding.KindOf(j);
                IControl row = null;
                // A row is reused only for an item of the template it was built from (spec 2026-12-16-virtual-list-rows §3.1).
                if (from >= 0 && from < _prevSlots.Count && _prevSlots[from] != null
                    && _prevSlots[from].GameObject != null && KindOfRow(_prevSlots[from]) == kind)
                {
                    row = _prevSlots[from];
                    _prevSlots[from] = null;
                    if (row is Control c) c.ReleaseSubscriptions();
                }
                // 新行（含被外部销毁的行重建）追加在 Content 末尾，下面按数据序钉回兄弟位。
                row ??= BuildRow(kind);
                _slots.Add(row);
            }
            foreach (var old in _prevSlots)
                if (old != null) Retire(old);
            _prevSlots.Clear();

            // Retired rows are out of Content, so its children are exactly _slots: pin data order.
            for (var j = 0; j < _slots.Count; j++)
            {
                var host = HostOf(_slots[j]);
                if (host.GetSiblingIndex() != j) host.SetSiblingIndex(j);
            }

            // A grid's new cells get their cell size before the callback sees them (spec 2026-11-30 §5.6, GRID-D6).
            var grid = IsGrid;
            for (var j = 0; j < count; j++)
            {
                if (grid) FitCell(HostOf(_slots[j]));
                _table?.SyncRow(_slots[j]);
                if (!binding.TryBind(_slots[j], j))
                    throw new InvalidCastException(
                        $"itemTemplate='{_templates.NameOf(KindOfRow(_slots[j]))}' instantiated {_slots[j].GetType().Name}, " +
                        $"but BindItems expected {binding.SlotType.Name}");
            }
        }

        /// <summary>Builds a row from row template <paramref name="kind"/> at the end of Content.</summary>
        private IControl BuildRow(int kind)
        {
            var made = _templates.FactoryOf(kind)(_content);
            if (_templates.Count > 1 && made != null) _rowKind[made] = kind;
            // A virtual column's row keeps its preferred height on its own (spec 2026-12-16-virtual-list-rows §3.2).
            if (_virtual && !_virtualGrid && made != null)
            {
                var host = HostOf(made);
                if (host != null) host.gameObject.AddComponent<VirtualRowFitter>().Owner = this;
            }
            _table?.PrepareRow(made);
            return made;
        }

        /// <summary>The row template <paramref name="row"/> was built from.</summary>
        private int KindOfRow(IControl row) =>
            _rowKind.Count > 0 && row != null && _rowKind.TryGetValue(row, out var kind) ? kind : 0;

        /// <summary>The row template item <paramref name="index"/> of the last accepted push is shown with.</summary>
        private int KindOfItem(int index) => _binding != null && index < _binding.Count ? _binding.KindOf(index) : 0;

        /// <summary>A virtual column estimates each unknown item from its own template's rows (spec 2026-12-16 §3.1).</summary>
        private void ApplyModelKinds(int count)
        {
            if (_virtualGrid || _templates == null || _templates.Count < 2) return;
            for (var j = 0; j < count; j++) _model.SetKind(j, KindOfItem(j));
        }

        // ───── rows lay out on their own (spec 2026-12-16-virtual-list-rows §3.2) ─────

        /// <summary>
        /// A windowing list places its rows itself: Content's group and fitter are off, so each row is its own layout root —
        /// a change inside one lays out that row alone — and a sync lays out only the rows it has just bound.
        /// </summary>
        internal bool RowsLayOutThemselves => Windowing;

        // The rows the current sync bound: laid out in full by the next placing pass; the others only move.
        private readonly HashSet<IControl> _freshRows = new();
        private readonly List<float> _widths = new();
        // Our own placing pass is running: a row fitter reporting from inside it reports to us.
        private bool _placingRows;
        private RowsPlacing _rowsPlacing;

        /// <summary>
        /// Content's group and fitter are on for a list that lays its rows out through uGUI, off while the rows lay out on
        /// their own. The group stays on Content either way: a row root still sees a layout-group parent (a disabled one counts,
        /// as in the pool), and its four layout methods are how the list places the rows.
        /// </summary>
        private void SyncContentDrive()
        {
            if (_layoutGroup == null || _content == null) return;
            var self = RowsLayOutThemselves;
            // The fitter first: the group's OnDisable marks Content for a rebuild, which an enabled fitter would make real.
            var fitter = _content.GetComponent<ContentSizeFitter>();
            if (fitter != null && fitter.enabled == self) fitter.enabled = !self;
            if (_layoutGroup.enabled == self) _layoutGroup.enabled = !self;
        }

        /// <summary>
        /// Places the rows with Content's group, without letting uGUI walk into them: across (each row's width), a full
        /// layout of the rows just bound and of those whose width changed — a row fitter sets each to its preferred height —
        /// then down (positions), and Content's height from the group's. <paramref name="everyRow"/> lays out every row (a
        /// remeasure after a resize or a ReSolve).
        /// </summary>
        internal void LayOutRows(bool everyRow)
        {
            var group = _layoutGroup;
            if (group == null || _content == null)
            {
                _freshRows.Clear();
                return;
            }
            var wasPlacing = _placingRows;
            _placingRows = true;
            try
            {
                var grid = group is GridLayoutGroup;
                PlaceAcross(group);
                // A grid's cells are cellSize: give them their height before their own layout fills it.
                if (grid) PlaceDown(group);
                var laidOut = false;
                for (var j = 0; j < _slots.Count; j++)
                {
                    var host = HostOf(_slots[j]);
                    if (host == null || !host.gameObject.activeInHierarchy) continue;
                    if (!everyRow && !_freshRows.Contains(_slots[j]) && !WidthChanged(j, host)) continue;
                    LayoutRebuilder.ForceRebuildLayoutImmediate(host);
                    laidOut = true;
                }
                // A row laid out for the first time may want to be wider than the column (its min width): across once more.
                if (laidOut && !grid && PlaceAcross(group))
                {
                    for (var j = 0; j < _slots.Count; j++)
                    {
                        var host = HostOf(_slots[j]);
                        if (host != null && host.gameObject.activeInHierarchy && WidthChanged(j, host))
                            LayoutRebuilder.ForceRebuildLayoutImmediate(host);
                    }
                }
                if (!grid) PlaceDown(group);
            }
            finally
            {
                _placingRows = wasPlacing;
                _freshRows.Clear();
            }
        }

        // Across: each row's width and x. Records the widths it found first; true when any row's width changed.
        private bool PlaceAcross(LayoutGroup group)
        {
            _widths.Clear();
            for (var j = 0; j < _slots.Count; j++)
            {
                var host = HostOf(_slots[j]);
                _widths.Add(host != null ? host.rect.width : 0f);
            }
            group.CalculateLayoutInputHorizontal();
            group.SetLayoutHorizontal();
            for (var j = 0; j < _slots.Count; j++)
            {
                var host = HostOf(_slots[j]);
                if (host != null && WidthChanged(j, host)) return true;
            }
            return false;
        }

        // Down: Content's height, then each row's place in it.
        private void PlaceDown(LayoutGroup group)
        {
            group.CalculateLayoutInputVertical();
            // Content takes the group's height first — as the ContentSizeFitter did, a self controller laid out before the
            // group: the group shares out Content's own height, and any other value would stretch or squash the rows.
            var height = Mathf.Max(group.minHeight, group.preferredHeight);
            if (Mathf.Abs(_content.rect.height - height) > 0.001f)
                _content.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, height);
            group.SetLayoutVertical();
        }

        private bool WidthChanged(int slot, RectTransform host) =>
            slot < _widths.Count && Mathf.Abs(host.rect.width - _widths[slot]) > 0.001f;

        /// <summary>A row fitter gave its row a new height while uGUI laid the row out on its own.</summary>
        internal void OnRowResized()
        {
            if (_placingRows || _inSync || _disposed || !RowsLayOutThemselves) return;
            _remeasure = true;   // the model catches up at the next tick, as it did when Content was laid out whole
            RequestRowsLayout();
        }

        /// <summary>A row was shown or hidden on its own (not with the list, not into the pool).</summary>
        internal void OnRowShownOrHidden(Transform row)
        {
            if (_placingRows || _inSync || _disposed || !RowsLayOutThemselves) return;
            if (row == null || row.parent != _content || !_content.gameObject.activeInHierarchy) return;
            _remeasure = true;
            RequestRowsLayout();
        }

        /// <summary>
        /// Places the rows again at the end of the next canvas update's layout — after uGUI has laid out whichever rows were
        /// dirty — so the rows after a row that changed height follow it in the same frame. Asking twice is one placing.
        /// </summary>
        private void RequestRowsLayout()
        {
            _rowsPlacing ??= new RowsPlacing(this);
            CanvasUpdateRegistry.RegisterCanvasElementForLayoutRebuild(_rowsPlacing);
        }

        /// <summary>Lays <paramref name="parent"/>'s children out now: through its list when that list's rows lay out on their own.</summary>
        internal static void RelayoutFlow(RectTransform parent)
        {
            if (parent == null) return;
            if (parent.TryGetComponent<ScrollListContentMarker>(out var marker) && marker.Owner != null
                && marker.Owner.RowsLayOutThemselves && !marker.Owner._disposed)
            {
                marker.Owner.LayOutRows(everyRow: false);
                return;
            }
            LayoutRebuilder.ForceRebuildLayoutImmediate(parent);
        }

        /// <summary>The list's place in the canvas update's layout queue: it acts at PostLayout, after every row's own layout.</summary>
        private sealed class RowsPlacing : ICanvasElement
        {
            private readonly ScrollList _list;

            internal RowsPlacing(ScrollList list) => _list = list;

            public Transform transform => _list._content;

            public void Rebuild(CanvasUpdate executing)
            {
                if (executing != CanvasUpdate.PostLayout) return;
                if (_list._disposed || _list._inSync || !_list.RowsLayOutThemselves) return;
                if (_list._content == null || !_list._content.gameObject.activeInHierarchy) return;
                _list.LayOutRows(everyRow: false);
            }

            public void LayoutComplete() { }

            public void GraphicUpdateComplete() { }

            public bool IsDestroyed() => _list._disposed || _list._content == null;
        }

        // ───── virtual mode (spec 2026-09-29-scrolllist-virtualization §5) ─────

        private enum AnchorKind : byte
        {
            Keep,    // leave the scroll position alone
            Start,
            End,
            Item,    // keep an item's top edge where it is in the viewport
        }

        /// <summary>What has to stay put across a sync (§5.4).</summary>
        private struct Anchor
        {
            public AnchorKind Kind;
            public int Index;     // Item: the item
            public float Delta;   // Item: its top edge minus the scroll position
            public bool Snap;     // first push: go straight to the target

            public static Anchor Keep => new Anchor { Kind = AnchorKind.Keep };
        }

        private WindowedVerticalLayoutGroup Windowed => _layoutGroup as WindowedVerticalLayoutGroup;

        private WindowedGridLayoutGroup WindowedGrid => _layoutGroup as WindowedGridLayoutGroup;

        /// <summary>
        /// Where the window's geometry comes from: measured and estimated rows for one column, exact cells for a grid
        /// (spec 2026-11-30-scrolllist-grid-virtualization §5.1). Anchoring and scrolling read it through this.
        /// </summary>
        private IVirtualGeometry Geometry => _virtualGrid ? _grid : _model;

        /// <summary>Distance from Content's top edge to the viewport's top edge.</summary>
        private float ScrollY => _content.anchoredPosition.y;

        /// <summary>What the ScrollRect's tick does once the user has moved the content — for EditMode tests.</summary>
        internal void RefreshWindow()
        {
            if (!Windowing || _inSync) return;
            if (_scroll.ConsumeUserMotion()) RecomputeStuck();
            Sync(bindAll: false, _pendingAnchor ?? CaptureAnchor());
        }

        /// <summary>
        /// The user moved the content: re-read the sticky edges from where it is now (VIR-P5). Past an edge counts (an
        /// elastic pull); content that fits is at both. The distance to the end is measured against this geometry from
        /// here on.
        /// </summary>
        private void RecomputeStuck()
        {
            var axis = MainAxis;
            var s = MainScroll(axis);
            var end = EndScroll(axis);
            _stuckToStart = end <= EdgeSlop || s <= EdgeSlop;
            _stuckToEnd = _stickToEnd && AtEnd(axis, s);
            _lastEndScroll = end;
        }

        private void VirtualPush(int count, bool sameBinding)
        {
            // Before anything moves (spec 2026-12-12-virtual-list-drag §5.5): a drag carrying something from here ends, and
            // the row it pinned is the list's again — the rows are about to follow their items or be bound again.
            DragSession.BeforeStructureChange(_content);
            DropPin();
            SyncViewportLink();   // windowing from the first push on
            SyncContentDrive();   // and the rows lay out on their own
            Anchor anchor;
            if (!_bound || _slotsTemplate != _itemTemplate)
            {
                // First push (the static placeholders go) or a new template: nothing realized survives.
                ClearSlots();
                if (_virtualGrid) _grid.Reset(count);
                else _model.Reset(count);
                anchor = FirstPushAnchor();
            }
            else
            {
                // A push from another BindItems call is a new data source: it is anchored like a first push
                // (VIR-P4) — equal keys of a different kind of item must not drag the view to an unrelated row.
                // The rows are still reused by key.
                anchor = sameBinding ? _pendingAnchor ?? CaptureAnchor() : FirstPushAnchor();
                if (_virtualGrid) _grid.Remap(count);
                else _model.Remap(_remap, count);
                RemapRealized(count);
                anchor = RemapAnchor(anchor, count);
            }
            ApplyModelKinds(count);
            _slotsTemplate = _itemTemplate;
            _pendingAnchor = null;

            if (!GameObject.activeInHierarchy)
            {
                // A hidden list only keeps the data; it realizes and binds when it shows (§5.9).
                _pendingAnchor = anchor;
                _pending = _pendingBindAll = true;
                return;
            }
            Sync(bindAll: true, anchor);
        }

        private static Anchor SnapTo(AnchorKind kind) => new Anchor { Kind = kind, Snap = true };

        /// <summary>A first push (or a new data source) opens at the start — at the end with stickToEnd.</summary>
        private Anchor FirstPushAnchor()
        {
            _stuckToStart = true;
            _stuckToEnd = _stickToEnd;
            return SnapTo(_stickToEnd ? AnchorKind.End : AnchorKind.Start);
        }

        /// <summary>
        /// What must stay put across the next sync (§5.4): the sticky edge the list is on; otherwise the first
        /// realized row the viewport shows, at its current place on screen; with no realized row in view (a jump
        /// past the window) the item the model puts at the viewport's top.
        /// </summary>
        private Anchor CaptureAnchor()
        {
            if (_stickToEnd && _stuckToEnd)
                return new Anchor { Kind = AnchorKind.End, Delta = ScrollY - _lastEndScroll };
            if (!_stickToEnd && _stuckToStart) return Anchor.Keep;   // at the start, S simply stays

            var s = ScrollY;
            var view = _viewport.rect.height;
            for (var j = 0; j < _slots.Count; j++)
            {
                var host = HostOf(_slots[j]);
                if (host == null || !host.gameObject.activeSelf) continue;
                if (host == _held) continue;   // where the pointer is, not its place (spec 2026-12-12 §5.3)
                var top = TopOf(host);
                if (top + host.rect.height > s && top < s + view)
                    return new Anchor { Kind = AnchorKind.Item, Index = _slotIndex[j], Delta = top - s };
            }
            var geometry = Geometry;
            if (geometry.Count == 0) return Anchor.Keep;
            var k = geometry.IndexAt(s);
            return new Anchor { Kind = AnchorKind.Item, Index = k, Delta = geometry.OffsetOf(k) - s };
        }

        // Distance from Content's top edge to a row's top edge, for a row the Content group has laid out.
        private static float TopOf(RectTransform host) =>
            -host.anchoredPosition.y - host.rect.height * (1f - host.pivot.y);

        /// <summary>
        /// A push moved the items: each realized row follows its item to the item's new index; a row whose item is
        /// gone is parked straight away — it is not bound again.
        /// </summary>
        private void RemapRealized(int newCount)
        {
            if (_slots.Count == 0) return;
            _keep.Clear();
            for (var k = 0; k < _slots.Count; k++) _keep[_slotIndex[k]] = _slots[k];
            _nextSlots.Clear();
            _nextIndex.Clear();
            for (var j = 0; j < newCount && _keep.Count > 0; j++)
            {
                var from = _remap[j];
                if (from < 0 || !_keep.TryGetValue(from, out var row)) continue;
                _keep.Remove(from);
                _nextSlots.Add(row);
                _nextIndex.Add(j);
            }
            foreach (var gone in _keep.Values) Park(gone);
            _keep.Clear();
            _slots.Clear();
            _slots.AddRange(_nextSlots);
            _slotIndex.Clear();
            _slotIndex.AddRange(_nextIndex);
        }

        private Anchor RemapAnchor(Anchor anchor, int newCount)
        {
            if (anchor.Kind != AnchorKind.Item) return anchor;
            int after = -1, before = -1, afterFrom = int.MaxValue, beforeFrom = int.MinValue;
            for (var j = 0; j < newCount; j++)
            {
                var from = _remap[j];
                if (from < 0) continue;
                if (from == anchor.Index)
                {
                    anchor.Index = j;
                    return anchor;
                }
                if (from > anchor.Index && from < afterFrom) { afterFrom = from; after = j; }
                if (from < anchor.Index && from > beforeFrom) { beforeFrom = from; before = j; }
            }
            // The anchor item is gone: the next item that survives takes its place, else the one before it.
            if (after >= 0) { anchor.Index = after; return anchor; }
            if (before >= 0) { anchor.Index = before; return anchor; }
            return SnapTo(_stickToEnd ? AnchorKind.End : AnchorKind.Start);
        }

        /// <summary>
        /// Realizes the rows for the items near the viewport, measures them and positions the window (§5.6). A
        /// push rebinds every realized row (<paramref name="bindAll"/>); a scroll binds only the rows that enter.
        /// </summary>
        private void Sync(bool bindAll, Anchor anchor)
        {
            var column = Windowed;
            var grid = WindowedGrid;
            if ((column == null && grid == null) || _inSync) return;
            if (bindAll && _pinRow != null)
            {
                // Every row is about to be bound again (spec 2026-12-12-virtual-list-drag §5.5).
                DragSession.BeforeStructureChange(_content);
                DropPin();
            }
            var isPush = bindAll;
            var remeasure = _remeasure;
            _remeasure = false;
            _inSync = true;
            _syncIsPush = isPush;
            SyncCount++;
            try
            {
                EnsureSettled();
                if (_slotsTemplate != _itemTemplate)
                {
                    // The template changed without a push (a variant): the realized rows came from the old one.
                    ClearSlots();
                    _model.InvalidateAll();
                    _slotsTemplate = _itemTemplate;
                    // Each item's template is read again against the new list; there is no push to reject (spec §3.1).
                    var unlisted = _binding?.ResolveKinds(_templates);
                    if (unlisted != null)
                        WarnOnce("row-template",
                            $"BindItems template: an item asks for '{unlisted}', which itemTemplate does not list now " +
                            $"({_templates?.Describe()}) — it is shown with the first template.");
                    ApplyModelKinds(_virtualGrid ? 0 : _model.Count);
                    bindAll = true;
                }
                var view = _viewport.rect.height;
                if (grid != null) SyncGridWindow(grid, anchor, view, bindAll, isPush);
                else SyncColumnWindow(column, anchor, view, bindAll, remeasure, isPush);
                ApplyAnchor(anchor, view, isPush);
                _pending = _pendingBindAll = false;
                _pendingAnchor = null;
                _lastViewport = _viewport.rect.size;
                _lastEndScroll = Mathf.Max(0f, Geometry.Total - view);
                PublishHug();
            }
            catch
            {
                _queuedPush = null;
                _queuedScroll = null;
                _bindError = null;
                throw;
            }
            finally
            {
                _inSync = false;
            }
            var bindError = _bindError;
            _bindError = null;
            if (bindError != null)
            {
                _queuedPush = null;
                _queuedScroll = null;
                PublishAtEnd();
                bindError.Throw();   // through R3's unhandled-exception handler: logged, the list is consistent
            }
            RunQueued();
            PublishAtEnd();
        }

        /// <summary>
        /// One column (spec 2026-09-29 §5.6): rows are measured as they appear and estimated before, so the window settles
        /// over a few passes — each measurement can move the estimate and with it the window.
        /// </summary>
        private void SyncColumnWindow(WindowedVerticalLayoutGroup group, Anchor anchor, float view, bool bindAll,
                                      bool remeasure, bool isPush)
        {
            // The group is rewritten on every ReSolve in attribute order: read it, never cache it (VIR-P9).
            _model.SetMetrics(group.spacing, group.padding.top, group.padding.bottom);
            if (_model.Count == 0)
            {
                ParkAll();
                group.Leading = group.Trailing = 0f;
                LayOutRows(everyRow: false);
                return;
            }
            if (!_model.HasEstimate)
            {
                // Nothing measured yet: realize one row where the view will be; it sets the estimate.
                var seed = SeedIndex(anchor);
                Reconcile(seed, seed, bindAll: true);
                group.Leading = _model.ExtentBefore(seed);
                group.Trailing = _model.ExtentAfter(seed);
                LayOutRows(everyRow: remeasure);
                MeasureWindow();
            }
            var realizedFirst = _slotIndex.Count > 0 ? _slotIndex[0] : -1;
            var realizedLast = _slotIndex.Count > 0 ? _slotIndex[_slotIndex.Count - 1] : -1;
            var contiguous = realizedLast - realizedFirst + 1 == _slotIndex.Count;
            // Measuring changes the estimate, which moves the window: a few passes settle it. The rows'
            // own heights do not depend on Leading, so after the first pass only positions change.
            for (var pass = 0; pass < 4; pass++)
            {
                // Where the viewport will END UP, clamp included: a window cut around an unclamped target would
                // leave the rows between the clamped position and that target unrealized.
                var s = ResolveScroll(anchor, view, isPush);
                var margin = Mathf.Max(1f, _model.Estimate);
                _model.TryWindow(s - margin, s + view + margin, out var first, out var last);
                var leading = _model.ExtentBefore(first);
                var trailing = _model.ExtentAfter(last);
                var sameWindow = contiguous && first == realizedFirst && last == realizedLast;
                if (sameWindow && !bindAll && !remeasure
                    && leading == group.Leading && trailing == group.Trailing) break;
                var realize = !sameWindow || bindAll;
                if (realize) Reconcile(first, last, bindAll);
                group.Leading = leading;
                group.Trailing = trailing;
                // Only the rows just bound (or resized across) are laid out; the others only move (spec 2026-12-16 §3.2).
                LayOutRows(everyRow: remeasure);
                if (realize || remeasure) MeasureWindow();
                realizedFirst = first;
                realizedLast = last;
                contiguous = true;
                bindAll = false;
                remeasure = false;
            }
        }

        /// <summary>
        /// A grid (spec 2026-11-30-scrolllist-grid-virtualization §5): every cell is cellSize, so the geometry is exact and
        /// one pass settles the window — cut by whole rows around where the viewport will end up, then handed to the
        /// group as (first item, item count); the group places each cell at its item's cell.
        /// </summary>
        private void SyncGridWindow(WindowedGridLayoutGroup group, Anchor anchor, float view, bool bindAll, bool isPush)
        {
            // Read from the live group every time, as for one column (VIR-P9): a variant may have changed any of it.
            _grid.SetMetrics(group.constraintCount, group.cellSize.y, group.spacing.y, group.padding.top, group.padding.bottom);
            if (_grid.Count == 0)
            {
                ParkAll();
                group.SetWindow(0, 0);
                LayOutRows(everyRow: false);
                return;
            }
            var s = ResolveScroll(anchor, view, isPush);
            var margin = Mathf.Max(1f, _grid.Pitch);
            _grid.TryWindow(s - margin, s + view + margin, out var first, out var last);
            var realizedFirst = _slotIndex.Count > 0 ? _slotIndex[0] : -1;
            var realizedLast = _slotIndex.Count > 0 ? _slotIndex[_slotIndex.Count - 1] : -1;
            var contiguous = realizedLast - realizedFirst + 1 == _slotIndex.Count;
            var sameWindow = contiguous && first == realizedFirst && last == realizedLast;
            if (sameWindow && !bindAll && group.Windowing && group.FirstIndex == first && group.ItemCount == _grid.Count)
                return;   // scrolled within the rows already realized: nothing to lay out
            if (!sameWindow || bindAll)
            {
                Reconcile(first, last, bindAll);
                WarnHiddenCells();
            }
            group.SetWindow(first, _grid.Count);
            LayOutRows(everyRow: false);
        }

        /// <summary>
        /// A grid keeps a hidden cell's place (the cells after it do not move up, spec 2026-11-30 §5.3, GRID-D4) — which is not
        /// what a bind callback hiding rows to filter them expects. Said once, like the single column's collapsed row.
        /// </summary>
        private void WarnHiddenCells()
        {
            foreach (var row in _slots)
            {
                var host = HostOf(row);
                if (host == null || !IsCollapsedRow(host)) continue;
                WarnOnce("hidden-row",
                    "a cell hidden by its bind callback (Hidden = true or flow=\"false\") leaves its cell empty in a virtual " +
                    "grid — the cells after it do not move up. Filter the items instead of hiding cells.");
                return;
            }
        }

        /// <summary>
        /// Once, before the first real sync: a list built this frame (or with no size yet) gets the layout it sits
        /// in done first, so the window is cut and the rows are measured at the final size (§5.10). A list on a
        /// page shown later was laid out when its screen opened.
        /// <para>The rebuild starts at the top of the chain of layout groups the list belongs to — the same root
        /// <c>LayoutRebuilder.MarkLayoutForRebuild</c> would pick. Rebuilding the screen root instead does nothing:
        /// the rebuilder skips every subtree whose root has no layout controller.</para>
        /// </summary>
        private void EnsureSettled()
        {
            if (_settled) return;
            _settled = true;
            if (!BornFrame.IsCurrent(_bornFrame) && _viewport.rect.height > 0f) return;
            LayoutRebuilder.ForceRebuildLayoutImmediate(LayoutChainRoot());
        }

        /// <summary>The top of the chain of layout groups the list belongs to — the root a dirty mark on it reaches.</summary>
        private RectTransform LayoutChainRoot()
        {
            var root = LayoutHost;
            while (root.parent is RectTransform parent)
            {
                var group = parent.GetComponent<LayoutGroup>();
                if (group == null || !group.enabled) break;
                root = parent;
            }
            return root;
        }

        private int SeedIndex(Anchor anchor)
        {
            var count = _model.Count;
            switch (anchor.Kind)
            {
                case AnchorKind.Item: return Mathf.Clamp(anchor.Index, 0, count - 1);
                case AnchorKind.End: return count - 1;
                case AnchorKind.Start: return 0;
                default: return Mathf.Clamp(_model.IndexAt(ScrollY), 0, count - 1);
            }
        }

        private float TargetScroll(Anchor anchor, float view)
        {
            var geometry = Geometry;
            switch (anchor.Kind)
            {
                case AnchorKind.Start: return 0f;
                // Delta keeps an elastic pull past the end as it was (0 when resting on the end).
                case AnchorKind.End: return Mathf.Max(0f, geometry.Total - view) + anchor.Delta;
                case AnchorKind.Item:
                    // An empty list has no item to anchor on (a ScrollToIndex queued behind a push that emptied it).
                    if (geometry.Count == 0) return 0f;
                    return geometry.OffsetOf(Mathf.Clamp(anchor.Index, 0, geometry.Count - 1)) - anchor.Delta;
                default: return ScrollY;
            }
        }

        /// <summary>
        /// Where the anchor puts the viewport (VIR-P6). On the scroll path that is only ever the anchor's own place — an
        /// elastic pull past either end plays out instead of being snapped away every frame. A push lands on a valid
        /// position once the list is at rest (not dragging, no inertia); a snap (a first push, a <c>ScrollTo*</c>) always does.
        /// </summary>
        private float ResolveScroll(Anchor anchor, float view, bool isPush)
        {
            var target = TargetScroll(anchor, view);
            if (anchor.Snap || (isPush && !_scroll.IsDragging && _scroll.velocity == Vector2.zero))
                target = Mathf.Clamp(target, 0f, Mathf.Max(0f, Geometry.Total - view));
            return target;
        }

        /// <summary>Puts the anchor back — a shift of the content, never a jump the ScrollRect would read as motion.</summary>
        private void ApplyAnchor(Anchor anchor, float view, bool isPush)
        {
            // Even a zero shift goes through: the bar is written from the new bounds every sync. A bar left at its
            // stale value is read BACK by the ScrollRect on its next layout pass and drags the content with it (a
            // fresh list's bar sits at 0 = the end).
            _scroll.ShiftContentY(ResolveScroll(anchor, view, isPush) - ScrollY);
        }

        /// <summary>
        /// Makes <c>_slots</c> the rows for items <paramref name="first"/>..<paramref name="last"/>, in sibling order.
        /// A row leaving the window is handed to an entering item first (it stays in Content — only its sibling index
        /// and its binding change); what is left over is parked; what is still missing comes from the pool, then the
        /// factory (always into Content: a lift / drop hook finds its list by walking up during its first apply).
        /// </summary>
        private void Reconcile(int first, int last, bool bindAll)
        {
            _keep.Clear();
            _leaving.Clear();
            for (var k = 0; k < _slots.Count; k++)
            {
                var index = _slotIndex[k];
                var row = _slots[k];
                // After a push an item may ask for another template than its row's (spec 2026-12-16 §3.1): that row leaves.
                if (index >= first && index <= last && !_keep.ContainsKey(index)
                    && (!bindAll || KindOfRow(row) == KindOfItem(index))) _keep[index] = row;
                // The dragged row is neither handed over nor parked: it waits out of the window (spec 2026-12-12 §5.1).
                else if (ReferenceEquals(row, _pinRow) && HostOf(row) != null) PinOut(row);
                else _leaving.Add(row);
            }
            _nextSlots.Clear();
            _nextIndex.Clear();
            _toBind.Clear();
            for (var index = first; index <= last; index++)
            {
                if (_keep.TryGetValue(index, out var row))
                {
                    if (bindAll) _toBind.Add(_nextSlots.Count);
                }
                else if (_pinOut && index == _pinIndex)
                {
                    row = _pinRow;
                    PinIn(row);
                    if (bindAll) _toBind.Add(_nextSlots.Count);
                }
                else
                {
                    row = TakeRow(KindOfItem(index));
                    _toBind.Add(_nextSlots.Count);
                }
                _nextSlots.Add(row);
                _nextIndex.Add(index);
            }
            foreach (var spare in _leaving) Park(spare);
            _leaving.Clear();
            _keep.Clear();
            _slots.Clear();
            _slots.AddRange(_nextSlots);
            _slotIndex.Clear();
            _slotIndex.AddRange(_nextIndex);

            // Parked rows are out of Content, so its children are exactly _slots: pin the window order.
            for (var j = 0; j < _slots.Count; j++)
            {
                var host = HostOf(_slots[j]);
                if (host.GetSiblingIndex() != j) host.SetSiblingIndex(j);
            }
            foreach (var j in _toBind)
            {
                // Bound now: laid out in full by the sync's placing pass (spec 2026-12-16-virtual-list-rows §3.2).
                _freshRows.Add(_slots[j]);
                try
                {
                    if (_virtualGrid) FitCell(HostOf(_slots[j]));
                    BindRow(_slots[j], _slotIndex[j]);
                }
                catch (Exception e)
                {
                    // Keep going: the window must stay consistent. A push reports the first failure once the sync
                    // is done; a scroll has no caller to report to.
                    if (_syncIsPush) _bindError ??= System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e);
                    else UILog.Error(this, $"<ScrollList id='{Id}'>: bind threw for item {_slotIndex[j]} while scrolling: {e}");
                }
            }
        }

        /// <summary>A row of row template <paramref name="kind"/>: one leaving the window, else a parked one, else a new one.</summary>
        private IControl TakeRow(int kind)
        {
            for (var i = _leaving.Count - 1; i >= 0; i--)
            {
                var row = _leaving[i];
                if (KindOfRow(row) != kind) continue;
                _leaving.RemoveAt(i);
                LoseAnchors(HostOf(row));   // handed to another item
                return row;
            }
            for (var i = _parked.Count - 1; i >= 0; i--)
            {
                var row = _parked[i];
                var host = HostOf(row);
                if (host == null)
                {
                    // destroyed from outside while parked
                    _parked.RemoveAt(i);
                    _rowKind.Remove(row);
                    continue;
                }
                if (KindOfRow(row) != kind) continue;
                _parked.RemoveAt(i);
                host.SetParent(_content, worldPositionStays: false);
                return row;
            }
            return BuildRow(kind);
        }

        private void BindRow(IControl row, int index)
        {
            // Whatever a drag left moving in it lands before it shows this item (spec 2026-12-12-virtual-list-drag §5.6).
            DragSession.BeforeRowRecycled(HostOf(row));
            _table?.SyncRow(row);
            if (row is Control c) c.ReleaseSubscriptions();
            if (!_binding.TryBind(row, index))
                throw new InvalidCastException(
                    $"itemTemplate='{_templates.NameOf(KindOfRow(row))}' instantiated {row.GetType().Name}, " +
                    $"but BindItems expected {_binding.SlotType.Name}");
        }

        /// <summary>Reads the laid-out height of every realized row back into the model.</summary>
        private void MeasureWindow()
        {
            for (var j = 0; j < _slots.Count; j++)
            {
                var host = HostOf(_slots[j]);
                if (IsCollapsedRow(host))
                {
                    // The group leaves it out — no height, no gap (VIR-P9).
                    _model.SetCollapsed(_slotIndex[j]);
                    WarnOnce("hidden-row",
                        "a row hidden by its bind callback (Hidden = true or flow=\"false\") takes no space in a " +
                        "virtual list — filter the items instead of hiding rows.");
                    continue;
                }
                _model.SetMeasured(_slotIndex[j], host.rect.height);
            }
        }

        /// <summary>Moves a row into the inactive pool; its subscriptions are released now, not at its next bind.</summary>
        private void Park(IControl row)
        {
            var host = HostOf(row);
            if (host == null) return;   // destroyed from outside
            DragSession.BeforeRowRecycled(host);   // landed and lowered while still active (spec 2026-12-12 §5.6, VP11)
            LoseAnchors(host);
            if (row is Control c) c.ReleaseSubscriptions();
            host.SetParent(EnsurePool(), worldPositionStays: false);
            _parked.Add(row);
        }

        private void ParkAll()
        {
            foreach (var row in _slots) Park(row);
            _slots.Clear();
            _slotIndex.Clear();
        }

        private void ReleaseParked()
        {
            foreach (var row in _parked)
            {
                _rowKind.Remove(row);
                row.Dispose();
            }
            _parked.Clear();
        }

        private static RectTransform HostOf(IControl row) => row is Control c ? c.LayoutHost : row.RectTransform;

        /// <summary>
        /// A grid cell about to be bound is given its cell size now (spec 2026-11-30 §5.6, GRID-D6): the grid group only sizes
        /// it at the next canvas layout, and a bind callback that measures the cell — to pick an image resolution — would see
        /// uGUI's default 100×100 instead. A cell already that size (handed over from another item) is left alone.
        /// </summary>
        private void FitCell(RectTransform host)
        {
            if (host == null || _layoutGroup is not GridLayoutGroup grid) return;
            var cell = grid.cellSize;
            var size = host.rect.size;
            if (Mathf.Abs(size.x - cell.x) > 0.01f) host.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, cell.x);
            if (Mathf.Abs(size.y - cell.y) > 0.01f) host.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, cell.y);
        }

        private RectTransform EnsurePool()
        {
            if (_pool != null) return _pool;
            _pool = ProceduralBuilders.AddChild(RectTransform, "Pool");
            // The disabled group is of Content's kind: a ReSolve replaying a parked row takes the branch it takes in
            // Content — a grid cell the grid one (no LayoutElement, no fitter; spec 2026-11-30 §5.5).
            LayoutGroup disabled = IsGrid
                ? _pool.gameObject.AddComponent<GridLayoutGroup>()
                : _pool.gameObject.AddComponent<VerticalLayoutGroup>();
            disabled.enabled = false;
            _pool.gameObject.SetActive(false);
            return _pool;
        }

        /// <summary>
        /// Takes a row out of Content, then disposes it. In Play mode <c>Destroy</c> waits for the end of the
        /// frame; until then the row would still be laid out (a trimmed first row would shift the whole list
        /// for a frame) and still hold a sibling index (ReorderDriver relies on slot i being sibling i).
        /// </summary>
        private void Retire(IControl row)
        {
            if (row != null) _rowKind.Remove(row);
            var host = HostOf(row);
            if (host != null)
            {
                LoseAnchors(host);
                host.SetParent(EnsurePool(), worldPositionStays: false);
            }
            row.Dispose();
        }

        /// <summary>
        /// A row that stops showing its item — retired, parked, or handed to another item — closes the popovers
        /// anchored in it as <see cref="PopupCloseReason.AnchorLost"/> (spec 2026-10-19 §5.5). A row that keeps
        /// its item is re-bound on every push and closes nothing. The close handlers run under the sync guard: a
        /// push they make waits for the one in progress (some of these paths run outside a sync).
        /// </summary>
        private void LoseAnchors(RectTransform host)
        {
            // A hold on the row must not confirm the next item it shows (spec 2026-12-13-btn-hold §6).
            HoldRegistry.CancelUnder(host);
            if (PopupChain.Count == 0) return;
            var wasInSync = _inSync;
            _inSync = true;
            try { PopupChain.DismissUnder(host, PopupCloseReason.AnchorLost); }
            finally { _inSync = wasInSync; }
        }

        private void ClearSlots()
        {
            // 标记已动态绑定：之后 ReSolve 的静态收集不再执行。静态卡在这里被退役，
            // Screen.ReSolve 靠 `control.GameObject == null` 跳过它们的 ElementNode。
            _reorder?.Cancel();
            DragSession.BeforeStructureChange(_content);
            DropPin();
            _bound = true;
            foreach (var s in _slots)
            {
                Retire(s);
            }
            _slots.Clear();
            _slotIndex.Clear();
            ReleaseParked();
        }

        public override void Dispose()
        {
            _disposed = true;
            _reorder?.Cancel();
            DragSession.BeforeStructureChange(_content);
            DropPin();   // a pinned row out of the window goes to the pool, disposed below with the others
            // The whole list goes away: no need to move the rows out of Content first.
            foreach (var s in _slots)
            {
                s.Dispose();
            }
            _slots.Clear();
            _slotIndex.Clear();
            foreach (var p in _parked) p.Dispose();
            _parked.Clear();
            _rowKind.Clear();
            // An adopted bar is a Screen-owned node and is disposed with the rest of _nodeMap; the
            // default one is ours.
            if (_ownsBar) _bar?.Dispose();
            _table?.Dispose();
            _sorter?.Dispose();
            _reordered.Dispose();
            _atEnd.Dispose();
            base.Dispose();
        }
    }
}
