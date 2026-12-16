using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using PromptUGUI.Application;
using PromptUGUI.Controls;
using PromptUGUI.Controls.Internal;
using R3;
using UnityEngine;
using UnityEngine.UI;

namespace PromptUGUI.Tests.EditMode.Controls
{
    /// <summary>
    /// Drag sources in the rows of a virtual list (spec 2026-12-12-virtual-list-drag): the row a source is lifted from stays
    /// realized and bound to its item for the whole session (§5.1), whatever the list does meanwhile; a structure change ends
    /// the drag first and leaves the list clean (§5.5). EditMode runs no LateUpdate: a scroll is Content moved by hand plus
    /// <see cref="ScrollList.RefreshWindow"/>, the session's frame is <see cref="DragDropTestBase.Tick"/>.
    /// </summary>
    public class DragDropVirtualTests : DragDropTestBase
    {
        // The source is a node inside the cell.
        private const string InnerCard =
            "<Template name='Card'><Frame><Frame id='item' anchor='stretch' margin='2' drag='item'/></Frame></Template>";

        // The source is a node inside the cell, and a picture of its icon follows it (spec 2026-12-12-drag-ghost).
        private const string GhostCard =
            "<Template name='Card'><Frame><Frame id='item' anchor='stretch' margin='2' drag='item' dragGhost='icon'>" +
            "<Image id='icon' anchor='stretch' margin='4'/></Frame></Frame></Template>";

        // The source is the cell itself (spec §5.3) — a plain one, and a clickable card.
        private const string RootCard = "<Template name='Card'><Frame drag='item'/></Template>";
        private const string BtnCard = "<Template name='Card'><Btn drag='item'/></Template>";

        // One column of 50-tall rows, no spacing, no padding: item k's top is 50·k.
        private const string LineRow = "<Template name='Line'><Frame height='50' drag='item'/></Template>";

        private const string Slot = "<Frame id='slot' anchor='top-left' size='100x100' margin='0,_,_,300' drop='item'/>";

        // 4 columns of 60x40, spacing 4, padding 4: item i sits at (4 + 64·(i % 4), 4 + 44·(i / 4)). The viewport is
        // 270x200, so a window is about seven rows; 400 items make 100 rows.
        private const float Pitch = 44f;

        private PromptUGUI.Application.Screen _screen;
        private ScrollList _list;
        private Frame _slot;
        private Subject<IReadOnlyList<string>> _feed;
        private readonly Dictionary<IControl, int> _binds = new();
        private bool _rootSource;

        private void OpenGrid(string template, bool rootSource = false, int count = 400) =>
            OpenList("<ScrollList id='sl' anchor='top-left' size='270x200' itemTemplate='Card' virtualize='true' columns='4'" +
                     " cellSize='60x40' spacing='4' padding='4'><Scrollbar overlay='true'/></ScrollList>", template, rootSource,
                count);

        private void OpenColumn(int count = 100) =>
            OpenList("<ScrollList id='sl' anchor='top-left' size='270x200' itemTemplate='Line' virtualize='true' spacing='0'" +
                     " padding='0'>" +
                     "<Scrollbar overlay='true'/></ScrollList>", LineRow, rootSource: true, count);

        private void OpenList(string list, string template, bool rootSource, int count)
        {
            _rootSource = rootSource;
            _screen = Open(list + Slot, template);
            _list = _screen.Get<ScrollList>("sl");
            _slot = _screen.Get<Frame>("slot");
            _feed = new Subject<IReadOnlyList<string>>();
            _binds.Clear();
            _list.BindItems(_feed, (IControl row, string s) =>
            {
                Src(row).DragData = s;
                _binds[row] = _binds.TryGetValue(row, out var n) ? n + 1 : 1;
            }, key: s => s);
            _feed.OnNext(Items(count));
            Canvas.ForceUpdateCanvases();
        }

        /// <summary>Warnings logged while it is alive.</summary>
        private sealed class Warnings : System.IDisposable
        {
            public readonly List<string> Logged = new();

            public Warnings() => UnityEngine.Application.logMessageReceived += OnLog;

            private void OnLog(string message, string stack, LogType type)
            {
                if (type == LogType.Warning) Logged.Add(message);
            }

            public void Dispose() => UnityEngine.Application.logMessageReceived -= OnLog;
        }

        private static List<string> Items(int count, int from = 0)
        {
            var items = new List<string>(count);
            for (var i = 0; i < count; i++) items.Add("i" + (from + i));
            return items;
        }

        /// <summary>The drag source of a row: the row itself, or the node inside it.</summary>
        private IControl Src(IControl row) => _rootSource ? row : row.Get("item");

        private RectTransform Content => (RectTransform)_list.GameObject.transform.Find("Viewport/Content");

        private void ScrollTo(float s)
        {
            var content = Content;
            content.anchoredPosition = new Vector2(content.anchoredPosition.x, s);
            _list.RefreshWindow();
        }

        private IControl RowShowing(string item) => _list.Slots.FirstOrDefault(r => (string)Src(r).DragData == item);

        private static float TopOf(RectTransform h) => -h.anchoredPosition.y - h.rect.height * (1f - h.pivot.y);

        private static float LeftOf(RectTransform h) => h.anchoredPosition.x - h.rect.width * h.pivot.x;

        private static bool IgnoresLayout(RectTransform h)
        {
            var le = h.GetComponent<LayoutElement>();
            return le != null && le.ignoreLayout;
        }

        /// <summary>Every row of the window shows its own item, once, at that item's cell (labels "iN", shifted by <paramref name="shift"/>).</summary>
        private void AssertWindowOnItems(int shift = 0, RectTransform skip = null)
        {
            var seen = new HashSet<string>();
            foreach (var row in _list.Slots)
            {
                var item = (string)Src(row).DragData;
                Assert.IsTrue(seen.Add(item), $"{item} shows in one row only");
                var host = Host(row);
                if (host == skip) continue;
                var i = int.Parse(item.Substring(1)) - shift;
                Assert.AreEqual(4f + 64f * (i % 4), LeftOf(host), 0.5f, $"{item}: column");
                Assert.AreEqual(4f + 44f * (i / 4), TopOf(host), 0.5f, $"{item}: row");
            }
        }

        /// <summary>Nothing of a drag left in the list (spec §5.5): Content holds exactly the window's rows, none lifted or out of flow.</summary>
        private void AssertListClean()
        {
            var content = Content;
            Assert.AreEqual(_list.SlotCount, content.childCount, "Content holds exactly the window's rows");
            foreach (var row in _list.Slots) AssertRowClean(row);
            Assert.IsEmpty(content.GetComponentsInChildren<Canvas>(true), "no lift canvas left in Content");
            var pool = _list.GameObject.transform.Find("Pool");
            if (pool != null) Assert.IsEmpty(pool.GetComponentsInChildren<Canvas>(true), "nor in the pool");
        }

        private void AssertRowClean(IControl row)
        {
            var host = Host(row);
            Assert.IsTrue(host.gameObject.activeInHierarchy, $"{host.name}: active");
            Assert.IsFalse(IgnoresLayout(host), $"{host.name}: in the layout");
            Assert.AreEqual(Vector3.one, host.localScale, $"{host.name}: scale");
            var src = Src(row);
            Assert.AreEqual(Vector3.one, Host(src).localScale, "the source's scale");
            Assert.IsNull(Placeholder(src), "no placeholder");
            Assert.IsNull(LiftCanvasOf(src), "no lift canvas");
        }

        // ───── lifting ─────

        [Test]
        public void A_source_in_a_virtual_row_lifts_with_the_item_it_shows()
        {
            OpenGrid(InnerCard);
            ScrollTo(10 * Pitch);
            var row = RowShowing("i41");
            Assert.IsNotNull(row, "guard: item 41 is realized");

            Lift(Src(row));

            Assert.IsTrue(UI.Drag.IsDragging);
            Assert.AreEqual("i41", UI.Drag.Current.Data);
            Assert.AreEqual(41, UI.Drag.Current.SourceIndex, "the item's index, not the row's place in the window");
        }

        // ───── scrolling while dragging (§5.1) ─────

        [TestCase(false)]
        [TestCase(true)]
        public void Scrolling_the_source_row_out_of_the_window_keeps_the_drag(bool rowRoot)
        {
            OpenGrid(rowRoot ? RootCard : InnerCard, rowRoot);
            var row = RowShowing("i5");
            var src = Src(row);
            var e = Lift(src);
            var binds = _binds[row];

            ScrollTo(50 * Pitch);
            Tick();

            Assert.IsTrue(UI.Drag.IsDragging, "the drag goes on");
            Assert.IsTrue(src.GameObject.activeInHierarchy, "the source is still there");
            Assert.AreEqual("i5", src.DragData, "and still carries its item");
            Assert.AreEqual(binds, _binds[row], "its row was not bound again");
            Assert.IsFalse(_list.Slots.Contains(row), "it is not one of the window's rows");
            Assert.IsTrue(IgnoresLayout(Host(row)), "out of Content's layout");
            Assert.AreEqual(Content.childCount - 1, Host(row).GetSiblingIndex(), "after every window row");
            Assert.AreEqual(5, _list.IndexOfRowHost(Host(row)), "the list still knows its item");
            AssertWindowOnItems();
            var under = ScreenOf(src);
            Assert.AreEqual(e.position.x, under.x, 0.5f, "under the pointer");
            Assert.AreEqual(e.position.y, under.y, 0.5f, "under the pointer");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void Scrolling_back_makes_the_pinned_row_its_items_row_again(bool rowRoot)
        {
            OpenGrid(rowRoot ? RootCard : InnerCard, rowRoot);
            var row = RowShowing("i5");
            Lift(Src(row));
            var binds = _binds[row];

            ScrollTo(50 * Pitch);
            ScrollTo(0f);

            Assert.IsTrue(UI.Drag.IsDragging);
            Assert.IsTrue(_list.Slots.Contains(row), "back among the window's rows");
            Assert.IsFalse(IgnoresLayout(Host(row)), "back in the layout");
            Assert.AreEqual(binds, _binds[row], "never bound again");
            // A lifted row root is where the pointer is; its cell is kept for it.
            AssertWindowOnItems(skip: rowRoot ? Host(row) : null);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void Dropping_after_the_row_scrolled_away_hands_over_the_original_item(bool rowRoot)
        {
            OpenGrid(rowRoot ? RootCard : InnerCard, rowRoot);
            UseGeometricHits();
            using var rec = new Recorder();
            var row = RowShowing("i5");
            var src = Src(row);
            var e = Lift(src);

            ScrollTo(50 * Pitch);
            Tick();
            Move(SourceOf(src), e, ScreenOf(_slot));
            Tick();
            End(SourceOf(src), e);

            Assert.AreEqual(1, rec.Drops.Count);
            Assert.AreEqual("i5", rec.Drops[0].Data);
            Assert.AreEqual(5, rec.Drops[0].SourceIndex);
            Assert.AreEqual(DragResult.Dropped, rec.Ends.Single().Result);
            Assert.IsFalse(Host(row).gameObject.activeInHierarchy, "out of the window: parked once the drag is over");
            AssertListClean();

            ScrollTo(0f);
            var back = RowShowing("i5");
            Assert.IsNotNull(back, "item 5 is shown again");
            AssertRowClean(back);
            AssertWindowOnItems();
        }

        // ───── pushes and other structure changes (§5.5) ─────

        [TestCase(false, false)]
        [TestCase(false, true)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public void A_push_during_the_drag_cancels_it_and_leaves_the_list_clean(bool rowRoot, bool scrolledAway)
        {
            OpenGrid(rowRoot ? RootCard : InnerCard, rowRoot);
            using var rec = new Recorder();
            Lift(Src(RowShowing("i5")));
            if (scrolledAway)
            {
                ScrollTo(50 * Pitch);
                Tick();
            }
            Assert.IsTrue(UI.Drag.IsDragging, "guard: still dragging before the push");

            _feed.OnNext(Items(400, from: 8));
            Canvas.ForceUpdateCanvases();

            Assert.IsFalse(UI.Drag.IsDragging);
            Assert.IsEmpty(rec.Drops, "a cancel drops nothing");
            Assert.AreEqual(DragResult.Cancelled, rec.Ends.Single().Result);
            AssertListClean();
            AssertWindowOnItems(shift: 8);

            Lift(Src(_list.Slots[0]));
            Assert.IsTrue(UI.Drag.IsDragging, "a new drag starts as usual");
        }

        [Test]
        public void A_ReSolve_with_the_row_scrolled_away_cancels_and_leaves_the_list_clean()
        {
            OpenGrid(InnerCard);
            using var rec = new Recorder();
            Lift(Src(RowShowing("i5")));
            ScrollTo(50 * Pitch);
            Tick();
            Assert.IsTrue(UI.Drag.IsDragging, "guard");

            _screen.ReSolve();
            Canvas.ForceUpdateCanvases();

            Assert.AreEqual(DragResult.Cancelled, rec.Ends.Single().Result);
            AssertListClean();
            AssertWindowOnItems();
        }

        [Test]
        public void A_deferred_drop_keeps_its_row_while_the_list_scrolls()
        {
            OpenGrid(InnerCard);
            UseGeometricHits();
            using var rec = new Recorder();
            DropEvent pending = null;
            using var sub = UI.Drag.OnDrop.Subscribe(d =>
            {
                pending = d;
                d.Defer();
            });
            var src = Src(RowShowing("i5"));

            DragOnto(src, _slot);
            Assert.IsTrue(UI.Drag.IsPending, "guard: waiting");
            ScrollTo(50 * Pitch);
            Tick();

            Assert.IsTrue(src.GameObject.activeInHierarchy, "the parked source stays");
            Assert.IsNotNull(LiftCanvasOf(src), "still lifted over the target");

            pending.Accept(() => _feed.OnNext(Items(400).Where(s => s != "i5").ToList()));
            Canvas.ForceUpdateCanvases();

            Assert.AreEqual(DragResult.Dropped, rec.Ends.Single().Result);
            AssertListClean();
        }

        // ───── touch (§5.7) ─────

        [Test]
        public void A_finger_held_still_on_a_virtual_row_lifts_after_the_hold()
        {
            OpenGrid(InnerCard);
            var card = Src(RowShowing("i5"));
            var src = SourceOf(card);

            Press(src, ScreenOf(card), pointerId: 0);
            src.TickForTests(0.2f);
            Assert.IsFalse(UI.Drag.IsDragging, "still counting");
            src.TickForTests(0.3f);

            Assert.IsTrue(UI.Drag.IsDragging);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void A_finger_moving_along_a_virtual_list_scrolls_it_to_the_end_of_the_gesture(bool rowRoot)
        {
            OpenGrid(rowRoot ? BtnCard : InnerCard, rowRoot);
            var card = Src(RowShowing("i5"));
            var src = SourceOf(card);
            var before = Content.anchoredPosition;

            var e = Press(src, ScreenOf(card), pointerId: 0);
            e.position = Offset(Content, e.pressPosition, 0f, 30f);
            Begin(src, e);

            Assert.IsFalse(UI.Drag.IsDragging, "a scroll, not a lift");
            Assert.AreSame(_list.GameObject, e.pointerDrag,
                "the list's ScrollRect takes the rest of the gesture straight from the input module — the row may be parked");
            Move(src, e, Offset(Content, e.pressPosition, 0f, 80f));
            Assert.AreNotEqual(before, Content.anchoredPosition, "the list scrolled");
        }

        [Test]
        public void A_finger_moving_across_a_virtual_list_lifts_at_once()
        {
            OpenGrid(InnerCard);
            var card = Src(RowShowing("i5"));
            var src = SourceOf(card);

            var e = Press(src, ScreenOf(card), pointerId: 0);
            e.position = Offset(Content, e.pressPosition, 40f, 5f);
            Begin(src, e);

            Assert.IsTrue(UI.Drag.IsDragging);
        }

        // ───── no flight to a place out of sight (§5.4) ─────

        private const string PlainRow =
            "<Template name='Row'><Frame height='50'><Frame id='item' anchor='stretch' margin='2' drag='item'/></Frame></Template>";

        private readonly List<RectTransform> _flown = new();

        private void RecordFlights()
        {
            _flown.Clear();
            SettleFlight.FlownForTests = _flown.Add;
        }

        /// <summary>Carry <paramref name="src"/> to an empty spot below the slot and let go there.</summary>
        private void LetGoOverNothing(IControl src, UnityEngine.EventSystems.PointerEventData e)
        {
            Move(SourceOf(src), e, ScreenOf(_slot) + new Vector2(0f, -150f));
            Tick();
            End(SourceOf(src), e);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void Let_go_over_nothing_with_its_place_scrolled_away_it_goes_home_without_a_flight(bool rowRoot)
        {
            OpenGrid(rowRoot ? RootCard : InnerCard, rowRoot);
            UseGeometricHits();
            RecordFlights();
            using var rec = new Recorder();
            var src = Src(RowShowing("i5"));
            var e = Lift(src);
            ScrollTo(50 * Pitch);
            Tick();

            LetGoOverNothing(src, e);

            Assert.AreEqual(DragResult.Returned, rec.Ends.Single().Result, "guard: nothing under it");
            CollectionAssert.DoesNotContain(_flown, Host(src), "no flight to a place out of sight");
            AssertListClean();
        }

        [Test]
        public void Let_go_over_nothing_in_view_it_flies_home()
        {
            OpenGrid(InnerCard);
            UseGeometricHits();
            RecordFlights();
            var src = Src(RowShowing("i5"));

            LetGoOverNothing(src, Lift(src));

            CollectionAssert.Contains(_flown, Host(src), "its place is in view: it flies back");
        }

        [Test]
        public void In_a_plain_list_a_source_scrolled_out_of_view_goes_home_without_a_flight()
        {
            OpenList("<ScrollList id='sl' anchor='top-left' size='270x200' itemTemplate='Row' spacing='0' padding='0'/>",
                PlainRow, rootSource: false, 30);
            UseGeometricHits();
            RecordFlights();
            var src = Src(RowShowing("i1"));
            var e = Lift(src);
            Content.anchoredPosition = new Vector2(Content.anchoredPosition.x, 600f);   // row 1 (50..100) far above the view
            Tick();

            LetGoOverNothing(src, e);

            CollectionAssert.DoesNotContain(_flown, Host(src), "no flight to a place out of sight");
        }

        [Test]
        public void A_flight_asked_for_into_a_row_scrolled_away_does_not_fly()
        {
            OpenGrid(InnerCard);
            UseGeometricHits();
            RecordFlights();
            using var sub = UI.Drag.OnDrop.Subscribe(d => d.Fly(d.Source, from: d.Target));   // a swap's displaced item
            var src = Src(RowShowing("i5"));
            var e = Lift(src);
            ScrollTo(50 * Pitch);
            Tick();
            Move(SourceOf(src), e, ScreenOf(_slot));
            Tick();
            End(SourceOf(src), e);

            CollectionAssert.DoesNotContain(_flown, Host(src), "its row is out of the window: no flight into it");
            AssertListClean();
        }

        // ───── the row root as the source (§5.3) ─────

        [TestCase(false)]
        [TestCase(true)]
        public void A_lifted_row_root_leaves_the_other_cells_in_place(bool button)
        {
            OpenGrid(button ? BtnCard : RootCard, rootSource: true);
            var row = RowShowing("i5");
            var e = Lift(row);
            Move(SourceOf(row), e, Offset(Content, e.pressPosition, 30f, -100f));
            var carried = Host(row).anchoredPosition;
            ScrollList.RelayoutFlow(Content);   // a layout pass over the window (the list places its rows itself)

            Assert.IsNull(Content.Find(DragSession.PlaceholderName), "no placeholder among the window's rows");
            Assert.AreEqual(_list.SlotCount, Content.childCount, "Content holds exactly the window's rows");
            Assert.IsFalse(IgnoresLayout(Host(row)), "a lifted row root is no hidden row");
            AssertWindowOnItems(skip: Host(row));
            Assert.AreEqual(carried, Host(row).anchoredPosition, "the layout pass did not take it from the pointer");
        }

        [Test]
        public void A_lifted_row_root_keeps_its_place_in_a_single_column()
        {
            OpenColumn();
            var before = TopOf(Host(RowShowing("i1")));
            var after = TopOf(Host(RowShowing("i3")));
            var row = RowShowing("i2");
            var e = Lift(row);
            Move(SourceOf(row), e, Offset(Content, e.pressPosition, 0f, -60f));
            ScrollList.RelayoutFlow(Content);   // a layout pass over the window (the list places its rows itself)

            Assert.IsNull(Content.Find(DragSession.PlaceholderName), "no placeholder");
            Assert.AreEqual(after, TopOf(Host(RowShowing("i3"))), 0.5f, "the row after it did not move up");
            Assert.AreEqual(before, TopOf(Host(RowShowing("i1"))), 0.5f, "nor did the one before it move");
        }

        [Test]
        public void A_lifted_row_root_is_not_reported_as_a_hidden_row_in_a_single_column()
        {
            using var warnings = new Warnings();
            OpenColumn();
            Lift(RowShowing("i2"));
            ScrollTo(20f);
            Tick();

            Assert.IsFalse(warnings.Logged.Any(w => w.Contains("hidden")), string.Join("\n", warnings.Logged));
        }

        [Test]
        public void A_lifted_row_root_is_not_reported_as_a_hidden_cell_in_a_grid()
        {
            using var warnings = new Warnings();
            OpenGrid(RootCard, rootSource: true);
            Lift(RowShowing("i5"));
            ScrollTo(2 * Pitch);   // the window moves one row on: re-cut with the lifted cell in it
            Tick();

            Assert.IsFalse(warnings.Logged.Any(w => w.Contains("hidden")), string.Join("\n", warnings.Logged));
        }

        [Test]
        public void A_lifted_row_root_is_not_the_scroll_anchor()
        {
            OpenColumn();
            ScrollTo(100f);   // item 2 at the top: no longer stuck to the start
            var row = RowShowing("i2");
            var e = Lift(row);
            Move(SourceOf(row), e, Offset(Content, e.pressPosition, 0f, -60f));   // it follows the pointer 60 down

            ScrollTo(110f);

            Assert.AreEqual(110f, Content.anchoredPosition.y, 0.01f, "the list stays where it was scrolled");
        }

        [Test]
        public void A_keyed_push_in_OnDrop_leaves_a_row_root_where_the_layout_puts_it()
        {
            OpenGrid(RootCard, rootSource: true);
            UseGeometricHits();
            var moved = new List<string> { "i5" };
            moved.AddRange(Items(400).Where(s => s != "i5"));
            using var sub = UI.Drag.OnDrop.Subscribe(_ => _feed.OnNext(moved));
            var row = RowShowing("i5");

            DragOnto(row, _slot);

            Assert.AreSame(row, RowShowing("i5"), "guard: the key kept the row on its item");
            var at = Host(row).anchoredPosition;
            ScrollList.RelayoutFlow(Content);   // a layout pass over the window (the list places its rows itself)
            Assert.AreEqual(at, Host(row).anchoredPosition, "it already sits where the layout puts it (item 0's cell)");
            AssertListClean();
        }

        [Test]
        public void In_a_plain_keyed_list_a_push_in_OnDrop_leaves_the_row_root_where_the_layout_puts_it()
        {
            OpenList("<ScrollList id='sl' anchor='top-left' size='270x400' itemTemplate='Line'/>", LineRow, rootSource: true, 6);
            UseGeometricHits();
            using var sub = UI.Drag.OnDrop.Subscribe(_ => _feed.OnNext(new List<string> { "i4", "i0", "i1", "i2", "i3", "i5" }));
            var row = RowShowing("i4");

            DragOnto(row, _slot);

            var at = Host(row).anchoredPosition;
            ScrollList.RelayoutFlow(Content);   // a layout pass over the window (the list places its rows itself)
            Assert.AreEqual(at, Host(row).anchoredPosition, "it already sits where the layout puts it (the first row)");
        }

        [Test]
        public void A_picture_outlives_its_row_scrolling_away_and_the_drop_carries_the_data_of_the_lift()
        {
            OpenGrid(GhostCard);
            UseGeometricHits();
            var src = SourceOf(Src(RowShowing("i1")));
            var e = Lift(Src(RowShowing("i1")));
            Assert.IsNotNull(DragSession.Ghost);

            ScrollTo(Pitch * 50f);
            Tick();
            Assert.IsTrue(UI.Drag.IsDragging, "the row scrolled away; the drag goes on");
            Assert.IsNotNull(DragSession.Ghost.Rt, "the picture does not belong to the row");
            ScrollTo(0f);
            Tick();

            object data = null;
            using var sub = UI.Drag.OnDrop.Subscribe(d => data = d.Data);
            Move(src, e, ScreenOf(_slot));
            Tick();
            End(src, e);

            Assert.AreEqual("i1", data);
            Assert.AreEqual(0, DragGhost.LiveCount, "landed — in EditMode at once");
        }
    }
}
