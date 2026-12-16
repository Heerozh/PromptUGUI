using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using PromptUGUI.Application;
using PromptUGUI.Controls;
using PromptUGUI.Controls.Internal;
using R3;
using TMPro;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Text = PromptUGUI.Controls.Text;

namespace PromptUGUI.Tests.EditMode.Controls
{
    /// <summary>
    /// 虚拟网格（2026-11-30 scrolllist-grid-virtualization spec §5 / §8）：<c>virtualize="true"</c> + <c>columns</c> 只为视口附近的
    /// 整行实现格子；Content 是整个网格的高；第 k 个格子落在它那一项的格位上；滚动按行回收；变体改列数 / 格高时锚项留在原来的高度。
    /// EditMode 不跑 LateUpdate —— 滚动后显式 <c>RefreshWindow()</c> / tick。
    /// </summary>
    public class ScrollListVirtualGridTests
    {
        [SetUp] public void SetUp() => UI.ResetForTests();
        [TearDown] public void TearDown() => UI.ResetForTests();

        private const string CellTemplate = "<Template name='Cell'><Frame><Text id='label'>x</Text></Frame></Template>";

        // 4 columns of 60x40, spacing 4, padding 4: item i sits at (4 + 64·(i % 4), 4 + 44·(i / 4)).
        private const float Pitch = 44f;

        private PromptUGUI.Application.Screen _screen;

        private ScrollList Open(string attrs = "", string children = "")
        {
            var xml = "<?xml version='1.0' encoding='utf-8'?>\n<PromptUGUI version='1'>" + CellTemplate
                    + "<Screen name='S'><Frame id='box' anchor='top-left' width='400' height='600'>"
                    + "<ScrollList id='sl' width='270' height='200' itemTemplate='Cell' virtualize='true' columns='4'"
                    + $" cellSize='60x40' spacing='4' padding='4' {attrs}><Scrollbar overlay='true'/>{children}</ScrollList>"
                    + "</Frame></Screen></PromptUGUI>";
            UI.LoadDocument("test", xml);
            _screen = UI.Open("S");
            Canvas.ForceUpdateCanvases();
            return _screen.Get<ScrollList>("sl");
        }

        private static RectTransform ContentOf(ScrollList sl) =>
            (RectTransform)sl.GameObject.transform.Find("Viewport/Content");

        private static RectTransform ViewportOf(ScrollList sl) =>
            (RectTransform)sl.GameObject.transform.Find("Viewport");

        private static RectTransform PoolOf(ScrollList sl) =>
            (RectTransform)sl.GameObject.transform.Find("Pool");

        private static RectTransform HostOf(IControl c) => (c as Control)?.LayoutHost ?? c.RectTransform;

        private static float TopOf(RectTransform h) => -h.anchoredPosition.y - h.rect.height * (1f - h.pivot.y);

        private static float LeftOf(RectTransform h) => h.anchoredPosition.x - h.rect.width * h.pivot.x;

        private static float S(ScrollList sl) => ContentOf(sl).anchoredPosition.y;

        private static void ScrollTo(ScrollList sl, float s)
        {
            var content = ContentOf(sl);
            content.anchoredPosition = new Vector2(content.anchoredPosition.x, s);
            sl.RefreshWindow();
        }

        private static void Tick(ScrollList list) => ((IScrollTickHost)list).OnScrollLateUpdate();

        private static string LabelOf(IControl row) =>
            row.Get<Text>("label").GameObject.GetComponent<TMP_Text>().text;

        // "i123" → 123: the item a cell shows, for lists whose labels are their indices.
        private static int NumberOf(IControl row) => int.Parse(LabelOf(row).Substring(1));

        private static string[] Items(int count, string prefix = "i")
        {
            var items = new string[count];
            for (var i = 0; i < count; i++) items[i] = prefix + i;
            return items;
        }

        private static IControl RowShowing(ScrollList list, string label) =>
            list.Slots.FirstOrDefault(row => LabelOf(row) == label);

        private static (string label, float delta) FirstVisible(ScrollList list)
        {
            var s = S(list);
            foreach (var row in list.Slots)
            {
                var host = HostOf(row);
                if (TopOf(host) + host.rect.height > s) return (LabelOf(row), TopOf(host) - s);
            }
            return (null, 0f);
        }

        /// <summary>Every realized cell sits at the cell of the item it shows (labels are indices, shifted by <paramref name="shift"/>).</summary>
        private static void AssertCellsOnTheirItems(ScrollList list, int columns = 4, float cellW = 60f, float cellH = 40f,
                                                    int shift = 0)
        {
            foreach (var row in list.Slots)
            {
                var host = HostOf(row);
                if (!host.gameObject.activeSelf) continue;
                var i = NumberOf(row) - shift;
                Assert.AreEqual(4f + (cellW + 4f) * (i % columns), LeftOf(host), 0.5f, $"item {i}: column");
                Assert.AreEqual(4f + (cellH + 4f) * (i / columns), TopOf(host), 0.5f, $"item {i}: row");
            }
        }

        private static void AssertWindowCovers(ScrollList list)
        {
            var s = S(list);
            var view = ViewportOf(list).rect.height;
            var first = HostOf(list.Slots[0]);
            var last = HostOf(list.Slots[list.Slots.Count - 1]);
            Assert.LessOrEqual(TopOf(first), s + 0.5f, "cells cover the top of the viewport");
            Assert.GreaterOrEqual(TopOf(last) + last.rect.height, Mathf.Min(s + view, ContentOf(list).rect.height - 4f) - 0.5f,
                "cells cover the bottom of the viewport");
        }

        /// <summary>Binds through one Subject so later pushes come from the same binding; counts binds, records bound sizes.</summary>
        private sealed class Feed
        {
            public readonly Subject<IReadOnlyList<string>> Subject = new();
            public int Binds;
            public readonly List<Vector2> BoundSizes = new();

            public Feed(ScrollList list, bool keyed = false)
            {
                if (keyed)
                    list.BindItems(Subject, (IControl row, string s) => Bind(row, s), key: s => s);
                else
                    list.BindItems(Subject, (IControl row, string s) => Bind(row, s));
            }

            private void Bind(IControl row, string s)
            {
                Binds++;
                BoundSizes.Add(HostOf(row).rect.size);
                row.Get<Text>("label").TextValue = s;
            }

            public void Push(params string[] items) => Subject.OnNext(items);
        }

        // ───── the window ─────

        [Test]
        public void Push_1000_realizes_a_window_of_whole_rows()
        {
            var list = Open();
            new Feed(list).Push(Items(1000));

            var view = ViewportOf(list).rect.height;
            Assert.IsTrue(list.IsVirtual);
            Assert.IsInstanceOf<WindowedGridLayoutGroup>(ContentOf(list).GetComponent<LayoutGroup>());
            Assert.LessOrEqual(list.SlotCount, (Mathf.CeilToInt(view / Pitch) + 3) * 4, "cells ≈ the viewport's rows, not the list");
            Assert.AreEqual(0, list.SlotCount % 4, "whole rows");
            Assert.AreEqual(list.SlotCount, ContentOf(list).childCount, "Content holds the window and nothing else");
            Assert.AreEqual(1000, list.ItemCount);
            Assert.AreEqual("i0", LabelOf(list.Slots[0]));
        }

        [Test]
        public void Content_is_the_whole_grid()
        {
            var list = Open();
            new Feed(list).Push(Items(1000));
            Assert.AreEqual(8f + 250f * 40f + 249f * 4f, ContentOf(list).rect.height, 0.5f, "250 rows of 40, 4 apart, padding 4");
        }

        [Test]
        public void Cells_sit_on_their_items_cells()
        {
            var list = Open();
            new Feed(list).Push(Items(1000));
            AssertCellsOnTheirItems(list);
        }

        [Test]
        public void Scrolling_moves_the_window_by_rows_and_reuses_cells()
        {
            var list = Open();
            new Feed(list).Push(Items(1000));
            // At the start the window has no margin row above it: let it grow to its full height first.
            ScrollTo(list, 4f + Pitch * 50f);
            var before = new HashSet<IControl>(list.Slots);

            ScrollTo(list, 4f + Pitch * 120f);

            Assert.AreEqual(0, NumberOf(list.Slots[0]) % 4, "the window starts a row");
            AssertCellsOnTheirItems(list);
            AssertWindowCovers(list);
            foreach (var row in list.Slots) Assert.IsTrue(before.Contains(row), "no new cells: the old ones were reused");
        }

        [Test]
        public void Scrolling_one_row_binds_only_the_row_that_enters()
        {
            var list = Open();
            var feed = new Feed(list);
            feed.Push(Items(1000));
            ScrollTo(list, 4f + Pitch * 100f);
            var binds = feed.Binds;

            ScrollTo(list, 4f + Pitch * 101f);

            Assert.AreEqual(4, feed.Binds - binds, "one row of four entered");
        }

        [Test]
        public void A_push_rebinds_every_realized_cell()
        {
            var list = Open();
            var feed = new Feed(list);
            feed.Push(Items(1000));
            var binds = feed.Binds;

            feed.Push(Items(1000));

            Assert.AreEqual(list.SlotCount, feed.Binds - binds);
        }

        [Test]
        public void Cells_are_cellSize_when_they_are_bound()
        {
            var list = Open();
            var feed = new Feed(list);
            feed.Push(Items(1000));      // new cells
            ScrollTo(list, 4f + Pitch * 300f);   // reused ones
            feed.Push(Items(1000));      // rebound in place

            Assert.Greater(feed.BoundSizes.Count, 0);
            foreach (var size in feed.BoundSizes)
                Assert.AreEqual(new Vector2(60f, 40f), size, "the bind callback measures the real cell, not uGUI's 100x100");
        }

        // ───── keys and anchoring ─────

        [Test]
        public void Keyed_trim_of_a_row_keeps_the_anchor_item_where_it_was()
        {
            var list = Open();
            var feed = new Feed(list, keyed: true);
            var items = Items(1000);
            feed.Push(items);
            ScrollTo(list, 4f + Pitch * 100f + 10f);
            var (label, delta) = FirstVisible(list);
            var cell = RowShowing(list, label);

            feed.Push(items.Skip(4).ToArray());   // one whole row trimmed off the front

            var after = RowShowing(list, label);
            Assert.AreSame(cell, after, "the cell followed its key");
            Assert.AreEqual(delta, TopOf(HostOf(after)) - S(list), 0.5f, "the anchor item did not move on screen");
            AssertCellsOnTheirItems(list, shift: 4);
        }

        [Test]
        public void A_push_that_replaces_every_item_goes_back_to_the_start()
        {
            var list = Open();
            var feed = new Feed(list, keyed: true);
            feed.Push(Items(1000));
            ScrollTo(list, 4f + Pitch * 100f);

            feed.Push(Items(1000, "j"));

            Assert.AreEqual(0f, S(list), 0.5f, "no item survived: the anchor goes to the start");
            Assert.AreEqual("j0", LabelOf(list.Slots[0]));
        }

        [Test]
        public void A_columns_variant_regrids_the_window_and_keeps_the_anchor_item_in_place()
        {
            var list = Open("columns.alt='6' cellSize.alt='40x30'");
            new Feed(list, keyed: true).Push(Items(1000));
            ScrollTo(list, 4f + Pitch * 100f + 10f);
            var (label, delta) = FirstVisible(list);

            UI.Variants.Set("alt", true);   // ReSolve: 6 columns of 40x30
            Canvas.ForceUpdateCanvases();   // the canvas may lay the grid out before the list's next tick
            Tick(list);

            var anchor = RowShowing(list, label);
            Assert.IsNotNull(anchor, "the anchor item is still realized");
            Assert.AreEqual(delta, TopOf(HostOf(anchor)) - S(list), 0.5f, "the item the user looked at stayed where it was");
            AssertCellsOnTheirItems(list, columns: 6, cellW: 40f, cellH: 30f);
            AssertWindowCovers(list);
            Assert.AreEqual(8f + 167f * 30f + 166f * 4f, ContentOf(list).rect.height, 0.5f, "1000 items in 6 columns of 30");
        }

        [Test]
        public void A_layout_before_the_next_sync_already_puts_the_cells_on_the_new_grid()
        {
            var list = Open("columns.alt='6' cellSize.alt='40x30'");
            new Feed(list).Push(Items(1000));
            ScrollTo(list, 4f + Pitch * 100f);

            UI.Variants.Set("alt", true);
            // No tick yet: the canvas update places the cells — the list's own placing pass, since its cells lay out on
            // their own (spec 2026-12-16-virtual-list-rows §3.2).
            Canvas.ForceUpdateCanvases();

            AssertCellsOnTheirItems(list, columns: 6, cellW: 40f, cellH: 30f);
        }

        [Test]
        public void A_columns_variant_of_zero_is_ignored_and_warns()
        {
            var list = Open("columns.alt='0'");
            new Feed(list).Push(Items(100));

            LogAssert.Expect(LogType.Warning, new Regex("PUI-SCROLL-VIRTUAL-LAYOUT"));
            UI.Variants.Set("alt", true);

            Assert.IsTrue(list.IsGrid, "a virtual grid stays a grid");
            Assert.IsInstanceOf<WindowedGridLayoutGroup>(ContentOf(list).GetComponent<LayoutGroup>());
        }

        // ───── scrolling from code ─────

        [Test]
        public void ScrollToIndex_puts_the_items_row_at_the_top()
        {
            var list = Open();
            new Feed(list).Push(Items(1000));

            list.ScrollToIndex(502);
            Assert.AreEqual(4f + Pitch * 125f, S(list), 0.5f, "item 502 is in row 125");
            Assert.IsNotNull(RowShowing(list, "i502"));

            list.ScrollToEnd();
            Assert.AreEqual(ContentOf(list).rect.height - ViewportOf(list).rect.height, S(list), 0.5f);
            Assert.IsTrue(list.IsAtEnd);
            Assert.IsNotNull(RowShowing(list, "i999"));

            list.ScrollToStart();
            Assert.AreEqual(0f, S(list), 0.5f);
        }

        // ───── cells the bind callback hides; the pool ─────

        [Test]
        public void A_cell_hidden_by_bind_keeps_its_cell_empty_and_warns()
        {
            var list = Open();
            var subject = new Subject<IReadOnlyList<string>>();
            list.BindItems(subject, (IControl row, string s) =>
            {
                row.Get<Text>("label").TextValue = s;
                row.Hidden = s == "i2";
            });

            LogAssert.Expect(LogType.Warning, new Regex("leaves its cell empty"));
            subject.OnNext(Items(100));

            var cell3 = HostOf(RowShowing(list, "i3"));
            Assert.AreEqual(4f + 64f * 3f, LeftOf(cell3), 0.5f, "item 3 keeps column 3");
            Assert.AreEqual(4f, TopOf(cell3), 0.5f);
            Assert.AreEqual(8f + 25f * 40f + 24f * 4f, ContentOf(list).rect.height, 0.5f, "the grid did not lose a cell");
        }

        [Test]
        public void Shrinking_parks_cells_in_a_pool_with_a_disabled_grid_group()
        {
            var list = Open();
            var feed = new Feed(list);
            feed.Push(Items(1000));
            var realized = list.SlotCount;

            feed.Push(Items(8));

            var pool = PoolOf(list);
            Assert.AreEqual(8, list.SlotCount);
            Assert.AreEqual(realized - 8, pool.childCount);
            var group = pool.GetComponent<LayoutGroup>();
            Assert.IsInstanceOf<GridLayoutGroup>(group, "parked cells sit under a grid, like in Content");
            Assert.IsFalse(group.enabled);

            feed.Push(Items(1000));
            Assert.AreEqual(0, pool.childCount, "growing takes them back");
        }

        [Test]
        public void A_parked_cell_replays_on_the_grid_branch()
        {
            var list = Open();
            var feed = new Feed(list);
            feed.Push(Items(1000));
            Assume.That(HostOf(list.Slots[0]).GetComponent<LayoutElement>(), Is.Null, "a grid cell carries no LayoutElement");
            feed.Push(Items(8));
            var pool = PoolOf(list);
            Assume.That(pool.childCount, Is.GreaterThan(0));

            _screen.ReSolve();

            foreach (Transform parked in pool)
                Assert.IsNull(parked.GetComponent<LayoutElement>(), "replayed as a grid cell, not as a stack row");
        }

        // ───── an inactive list; static placeholders; a bind that throws ─────

        [Test]
        public void A_push_to_an_inactive_grid_binds_nothing_until_it_shows()
        {
            var list = Open();
            var wrap = list.RectTransform.parent.gameObject;   // the 'box' Frame
            wrap.SetActive(false);
            var feed = new Feed(list);

            feed.Push(Items(1000));
            Assert.AreEqual(0, feed.Binds, "a hidden list only keeps the data");

            wrap.SetActive(true);   // PuiScrollRect.OnEnable → the list owes a sync
            Tick(list);

            Assert.Greater(feed.Binds, 0);
            Assert.AreEqual("i0", LabelOf(list.Slots[0]));
            AssertCellsOnTheirItems(list);
        }

        [Test]
        public void Static_placeholders_lay_out_as_a_plain_grid_until_the_first_push()
        {
            var list = Open("", "<Cell id='a'/><Cell id='b'/><Cell id='c'/><Cell id='d'/><Cell id='e'/>");
            var content = ContentOf(list);
            var group = (WindowedGridLayoutGroup)content.GetComponent<LayoutGroup>();
            Assert.IsFalse(group.Windowing);
            var e = (RectTransform)content.Find("e");
            Assert.AreEqual(4f, LeftOf(e), 0.5f, "the fifth placeholder starts row 1");
            Assert.AreEqual(4f + Pitch, TopOf(e), 0.5f);

            new Feed(list).Push(Items(10));

            Assert.IsNull(content.Find("e"), "the first push destroyed the placeholders");
            Assert.IsTrue(group.Windowing);
        }

        [Test]
        public void Bind_exception_on_push_is_logged_and_the_window_stays_consistent()
        {
            var list = Open();
            var subject = new Subject<IReadOnlyList<string>>();
            list.BindItems(subject, (IControl row, string s) =>
            {
                row.Get<Text>("label").TextValue = s;
                if (s == "i3") throw new System.InvalidOperationException("boom");
            });

            LogAssert.Expect(LogType.Exception, new Regex("boom"));
            subject.OnNext(Items(1000));

            Assert.AreEqual(list.SlotCount, ContentOf(list).childCount);
            Assert.AreEqual("i4", LabelOf(list.Slots[4]), "the cells after the failing one were still bound");
            AssertCellsOnTheirItems(list);
        }
    }
}
