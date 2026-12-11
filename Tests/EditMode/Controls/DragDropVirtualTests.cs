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
            "<Template name='Card'><Frame><Frame id='item' anchor='stretch' margin='2' drag='part'/></Frame></Template>";

        // 4 columns of 60x40, spacing 4, padding 4: item i sits at (4 + 64·(i % 4), 4 + 44·(i / 4)). The viewport is
        // 270x200, so a window is about seven rows; 400 items make 100 rows.
        private const float Pitch = 44f;

        private PromptUGUI.Application.Screen _screen;
        private ScrollList _list;
        private Frame _socket;
        private Subject<IReadOnlyList<string>> _feed;
        private readonly Dictionary<IControl, int> _binds = new();
        private bool _rootSource;

        private void OpenGrid(string template, bool rootSource = false, int count = 400)
        {
            _rootSource = rootSource;
            _screen = Open(
                "<ScrollList id='sl' anchor='top-left' size='270x200' itemTemplate='Card' virtualize='true' columns='4'" +
                " cellSize='60x40' spacing='4' padding='4'><Scrollbar overlay='true'/></ScrollList>" +
                "<Frame id='socket' anchor='top-left' size='100x100' margin='0,_,_,300' drop='part'/>", template);
            _list = _screen.Get<ScrollList>("sl");
            _socket = _screen.Get<Frame>("socket");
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

        [Test]
        public void Scrolling_the_source_row_out_of_the_window_keeps_the_drag()
        {
            OpenGrid(InnerCard);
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

        [Test]
        public void Scrolling_back_makes_the_pinned_row_its_items_row_again()
        {
            OpenGrid(InnerCard);
            var row = RowShowing("i5");
            Lift(Src(row));
            var binds = _binds[row];

            ScrollTo(50 * Pitch);
            ScrollTo(0f);

            Assert.IsTrue(UI.Drag.IsDragging);
            Assert.IsTrue(_list.Slots.Contains(row), "back among the window's rows");
            Assert.IsFalse(IgnoresLayout(Host(row)), "back in the layout");
            Assert.AreEqual(binds, _binds[row], "never bound again");
            AssertWindowOnItems();
        }

        [Test]
        public void Dropping_after_the_row_scrolled_away_hands_over_the_original_item()
        {
            OpenGrid(InnerCard);
            UseGeometricHits();
            using var rec = new Recorder();
            var row = RowShowing("i5");
            var src = Src(row);
            var e = Lift(src);

            ScrollTo(50 * Pitch);
            Tick();
            Move(SourceOf(src), e, ScreenOf(_socket));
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

        [TestCase(false)]
        [TestCase(true)]
        public void A_push_during_the_drag_cancels_it_and_leaves_the_list_clean(bool scrolledAway)
        {
            OpenGrid(InnerCard);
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

            DragOnto(src, _socket);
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
    }
}
