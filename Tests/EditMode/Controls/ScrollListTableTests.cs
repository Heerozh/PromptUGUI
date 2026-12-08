using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using PromptUGUI.Application;
using PromptUGUI.Controls;
using PromptUGUI.Controls.Internal;
using PromptUGUI.Parser;
using R3;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Scrollbar = PromptUGUI.Controls.Scrollbar;
using Text = PromptUGUI.Controls.Text;

namespace PromptUGUI.Tests.EditMode.Controls
{
    /// <summary>
    /// A <c>&lt;ScrollList&gt;</c> with <c>&lt;Column&gt;</c> children is a table (spec 2026-12-09-scrolllist-table): a header row
    /// above the viewport, every row's cells in per-column slots — frozen ones fixed, the others in a clipping strip.
    /// EditMode runs no LateUpdate: the list's tick is called by hand.
    /// </summary>
    public class ScrollListTableTests
    {
        [SetUp] public void SetUp() { UI.ResetForTests(); StateTintReactor.TestForceInstant = true; }
        [TearDown] public void TearDown() { UI.ResetForTests(); StateTintReactor.TestForceInstant = false; }

        // A row: a decoration (bg) and four cells. Every cell fills its slot less 4 on each side.
        private const string RowTemplate =
            "<Template name='Row'>"
            + "<Param name='name' default=''/><Param name='level' default=''/><Param name='score' default=''/><Param name='region' default=''/>"
            + "<Frame width='stretch' height='20'>"
            + "<Frame id='bg' anchor='stretch' color='#102030'/>"
            + "<Text id='name' anchor='stretch' margin='0,4'>{{name}}</Text>"
            + "<Text id='level' anchor='stretch' margin='0,4'>{{level}}</Text>"
            + "<Text id='score' anchor='stretch' margin='0,4'>{{score}}</Text>"
            + "<Text id='region' anchor='stretch' margin='0,4'>{{region}}</Text>"
            + "</Frame></Template>";

        // A row that is a button with a press offset (its children live in the offset holder). The frozen name cell has a
        // button on its left 20; the level cell is a button; the other cells are text, which lets the click through to the row.
        private const string BtnRowTemplate =
            "<Template name='BtnRow'><Param name='name' default=''/>"
            + "<Btn width='stretch' height='20' pressedOffset='0,-2'>"
            + "<Frame id='name' anchor='stretch'><Btn id='who' anchor='stretch' margin='0,40,0,0'>{{name}}</Btn></Frame>"
            + "<Frame id='level' anchor='stretch'><Btn id='act' anchor='stretch'>Go</Btn></Frame>"
            + "<Text id='score' anchor='stretch'>s</Text>"
            + "<Text id='region' anchor='stretch'>r</Text>"
            + "</Btn></Template>";

        // Name 60 (frozen) | Level 40 | Score 50 | Region 70: F = 60, S = 160.
        private const string Columns =
            "<Column id='cName' cell='name' width='60'>Name</Column>"
            + "<Column id='cLevel' cell='level' width='40' sort='desc'>Level</Column>"
            + "<Column id='cScore' cell='score' width='50' sort='desc'>Score</Column>"
            + "<Column id='cRegion' cell='region' width='70'>Region</Column>";

        private const string OverlayBars = "<Scrollbar overlay='true'/><Scrollbar axis='horizontal' overlay='true'/>";

        private PromptUGUI.Application.Screen _screen;

        private ScrollList Open(string attrs = "", string children = "", string columns = Columns, string width = "200",
                                string header = "16", string bars = OverlayBars, string template = "Row",
                                string outside = "")
        {
            var xml = "<?xml version='1.0' encoding='utf-8'?>\n<PromptUGUI version='1'>" + RowTemplate + BtnRowTemplate
                    + "<Screen name='S'><Frame id='box' anchor='top-left' width='600' height='400'>"
                    + $"<ScrollList id='sl' anchor='top-left' width='{width}' height='200' itemTemplate='{template}' headerHeight='{header}'"
                    + $" frozenColumns='1' {attrs}>{columns}{bars}{children}</ScrollList>" + outside
                    + "</Frame></Screen></PromptUGUI>";
            UI.LoadDocument("test", xml);
            _screen = UI.Open("S");
            Canvas.ForceUpdateCanvases();
            var list = _screen.Get<ScrollList>("sl");
            Tick(list);
            return list;
        }

        private static void Tick(ScrollList list) => ((IScrollTickHost)list).OnScrollLateUpdate();

        // A frame as a later drag sees it: the list's tick, then the canvas's layout pass (Content gets its height).
        private static void Settle(ScrollList list)
        {
            Tick(list);
            Canvas.ForceUpdateCanvases();
        }

        private sealed class Member
        {
            public string Name;
            public int Level;
            public long Score;
            public string Region;
        }

        private static Member[] Members(int count) =>
            Enumerable.Range(0, count).Select(i => new Member
            {
                Name = "m" + i,
                Level = i % 4,
                Score = (i * 37) % 100,
                Region = "r" + (i % 3),
            }).ToArray();

        private static void Bind(ScrollList list, IReadOnlyList<Member> members) =>
            list.BindItems(Observable.Return(members), (IControl row, Member m) =>
            {
                row.Get<Text>("name").TextValue = m.Name;
                row.Get<Text>("level").TextValue = m.Level.ToString();
                row.Get<Text>("score").TextValue = m.Score.ToString();
                row.Get<Text>("region").TextValue = m.Region;
            }, key: m => m.Name);

        private Column Col(string id) => _screen.Get<Column>(id);

        private static TableRowParts PartsOf(IControl row) => row.GameObject.GetComponent<TableRowParts>();

        private static RectTransform CellHost(IControl row, string cell) => ((Control)row.Get(cell)).LayoutHost;

        // ───── 1. structure ─────

        [Test]
        public void The_header_row_sits_above_the_viewport()
        {
            var list = Open();
            var header = list.Table.Header;
            Assert.IsTrue(header.gameObject.activeSelf);
            Assert.AreEqual(16f, header.rect.height, 0.01f);
            Assert.AreEqual(200f, header.rect.width, 0.01f);
            var viewport = list.ViewportRect;
            Assert.AreEqual(184f, viewport.rect.height, 0.01f, "the viewport starts below the header");
            Assert.AreEqual(-16f, viewport.offsetMax.y, 0.01f);
        }

        [Test]
        public void Frozen_columns_stay_in_the_header_and_the_others_go_to_its_strip()
        {
            var list = Open();
            Assert.AreEqual(4, list.TableColumns.Count);
            Assert.AreSame(list.Table.Header, Col("cName").RectTransform.parent);
            Assert.AreSame(list.Table.HeaderInner, Col("cLevel").RectTransform.parent);
            Assert.AreEqual(0f, Col("cName").RectTransform.anchoredPosition.x, 0.01f);
            Assert.AreEqual(60f, Col("cName").RectTransform.rect.width, 0.01f);
            Assert.AreEqual(0f, Col("cLevel").RectTransform.anchoredPosition.x, 0.01f);
            Assert.AreEqual(40f, Col("cScore").RectTransform.anchoredPosition.x, 0.01f);
            Assert.AreEqual(90f, Col("cRegion").RectTransform.anchoredPosition.x, 0.01f);
            Assert.AreEqual(16f, Col("cRegion").RectTransform.rect.height, 0.01f, "a header cell is as tall as the header");
        }

        [Test]
        public void HeaderHeight_zero_has_no_header()
        {
            var list = Open(header: "0");
            Assert.IsFalse(list.Table.Header.gameObject.activeSelf);
            Assert.AreEqual(200f, list.ViewportRect.rect.height, 0.01f);
        }

        // ───── 2. rows ─────

        [Test]
        public void Bound_rows_have_their_cells_in_column_slots()
        {
            var list = Open();
            Bind(list, Members(5));
            Tick(list);
            Assert.AreEqual(5, list.SlotCount);
            foreach (var row in list.Slots)
            {
                var parts = PartsOf(row);
                Assert.IsNotNull(parts, "made over");
                Assert.IsNotNull(parts.Strip.GetComponent<RectMask2D>(), "the strip clips");
                Assert.AreEqual(60f, parts.Strip.offsetMin.x, 0.01f, "the strip starts after the frozen columns");

                var name = CellHost(row, "name");
                Assert.AreSame(parts.Slots[0], name.parent, "frozen cell in its slot");
                Assert.AreSame(parts.Host, parts.Slots[0].parent, "a frozen slot is on the row, not in the strip");
                Assert.AreEqual(60f, parts.Slots[0].rect.width, 0.01f);

                Assert.AreSame(parts.Inner, parts.Slots[1].parent, "a scrolled slot is in the strip");
                Assert.AreSame(parts.Slots[2], CellHost(row, "score").parent);
                Assert.AreEqual(40f, parts.Slots[2].anchoredPosition.x, 0.01f);
                Assert.AreEqual(50f, parts.Slots[2].rect.width, 0.01f);

                // The cell's own geometry now reads against the slot: it fills it less 4 each side.
                Assert.AreEqual(4f, name.offsetMin.x, 0.01f);
                Assert.AreEqual(52f, name.rect.width, 0.01f);

                Assert.AreSame(row.RectTransform, CellHost(row, "bg").parent, "a decoration stays on the row");
            }
        }

        [Test]
        public void Static_placeholder_rows_are_made_over_too()
        {
            var list = Open(children: "<Row name='p1' level='3'/><Row name='p2' level='1'/>");
            Assert.AreEqual(2, list.SlotCount);
            foreach (var row in list.Slots)
            {
                var parts = PartsOf(row);
                Assert.IsNotNull(parts);
                Assert.AreSame(parts.Slots[0], CellHost(row, "name").parent);
            }
        }

        [Test]
        public void A_reused_row_is_made_over_once()
        {
            var list = Open();
            var members = Members(5);
            Bind(list, members);
            Bind(list, members.Reverse().ToArray());
            Tick(list);
            foreach (var row in list.Slots)
            {
                var strips = row.GameObject.GetComponentsInChildren<Transform>(true)
                    .Count(t => t.name == ScrollListTable.StripName);
                Assert.AreEqual(1, strips);
            }
        }

        [Test]
        public void Virtual_rows_are_made_over_when_they_are_built_and_keep_it_through_the_pool()
        {
            var list = Open("virtualize='true'");
            Bind(list, Members(200));
            Tick(list);
            var content = list.ContentRect;
            content.anchoredPosition = new Vector2(content.anchoredPosition.x, 1500f);
            list.RefreshWindow();
            Tick(list);
            Assert.Less(list.SlotCount, 30, "only a window is realized");
            foreach (var row in list.Slots)
            {
                var parts = PartsOf(row);
                Assert.IsNotNull(parts);
                Assert.AreSame(parts.Slots[3], CellHost(row, "region").parent);
                Assert.AreEqual(90f, parts.Slots[3].anchoredPosition.x, 0.01f);
            }
        }

        [Test]
        public void A_column_whose_cell_is_missing_stays_empty_and_warns_once()
        {
            var columns = Columns + "<Column id='cMissing' cell='nope' width='30'/>";
            LogAssert.Expect(LogType.Warning, new Regex("'nope'"));
            var list = Open(columns: columns);
            Bind(list, Members(3));
            Tick(list);
            var parts = PartsOf(list.Slots[0]);
            Assert.AreEqual(5, parts.Slots.Length);
            Assert.AreEqual(0, parts.Slots[4].childCount);
        }

        // ───── 7. variants and runtime changes ─────

        [Test]
        public void A_frozenColumns_variant_moves_columns_between_the_row_and_the_strip()
        {
            var list = Open("frozenColumns.portrait='2'");
            Bind(list, Members(3));
            UI.Variants.Set("portrait", true);
            Tick(list);
            Assert.AreSame(list.Table.Header, Col("cLevel").RectTransform.parent);
            var parts = PartsOf(list.Slots[0]);
            Assert.AreSame(parts.Host, parts.Slots[1].parent, "level is frozen now");
            Assert.AreEqual(60f, parts.Slots[1].anchoredPosition.x, 0.01f);
            Assert.AreEqual(100f, parts.Strip.offsetMin.x, 0.01f);
            Assert.AreEqual(0f, parts.Slots[2].anchoredPosition.x, 0.01f, "score is the first scrolled column");

            UI.Variants.Set("portrait", false);
            Tick(list);
            Assert.AreSame(parts.Inner, parts.Slots[1].parent);
        }

        [Test]
        public void A_width_variant_places_the_rows_again()
        {
            var columns = Columns.Replace("cell='name' width='60'", "cell='name' width='60' width.portrait='80'");
            var list = Open(columns: columns);
            Bind(list, Members(3));
            UI.Variants.Set("portrait", true);
            Tick(list);
            Assert.AreEqual(80f, Col("cName").RectTransform.rect.width, 0.01f);
            foreach (var row in list.Slots)
            {
                Assert.AreEqual(80f, PartsOf(row).Slots[0].rect.width, 0.01f);
                Assert.AreEqual(80f, PartsOf(row).Strip.offsetMin.x, 0.01f);
            }
        }

        [Test]
        public void A_hidden_column_takes_no_width_and_hides_its_cells()
        {
            var list = Open();
            Bind(list, Members(3));
            Col("cScore").Hidden = true;
            Tick(list);
            Assert.AreEqual(40f, Col("cRegion").RectTransform.anchoredPosition.x, 0.01f);
            foreach (var row in list.Slots)
            {
                Assert.IsFalse(PartsOf(row).Slots[2].gameObject.activeSelf);
                Assert.AreEqual(40f, PartsOf(row).Slots[3].anchoredPosition.x, 0.01f);
            }
        }

        [Test]
        public void A_growing_column_takes_the_spare_width_of_a_wide_list()
        {
            var columns = Columns.Replace("cell='name' width='60'", "cell='name' width='60' grow='1'");
            var list = Open(columns: columns, width: "400");
            Bind(list, Members(2));
            Tick(list);
            // 400 − (60 + 40 + 50 + 70) = 180 → name 240.
            Assert.AreEqual(240f, Col("cName").RectTransform.rect.width, 0.01f);
            Assert.AreEqual(240f, PartsOf(list.Slots[0]).Strip.offsetMin.x, 0.01f);
        }

        [Test]
        public void A_headerHeight_variant_moves_the_viewport_and_the_vertical_bar()
        {
            var list = Open("headerHeight.portrait='30'");
            UI.Variants.Set("portrait", true);
            Tick(list);
            Assert.AreEqual(30f, list.Table.Header.rect.height, 0.01f);
            Assert.AreEqual(-30f, list.ViewportRect.offsetMax.y, 0.01f);
            Assert.AreEqual(-30f, list.VerticalBar.RectTransform.anchoredPosition.y, 0.01f, "the bar starts below it");
        }

        [Test]
        public void A_parked_row_is_placed_for_the_layout_made_while_it_was_away()
        {
            var list = Open("virtualize='true'");
            Bind(list, Members(200));
            Tick(list);
            var content = list.ContentRect;
            content.anchoredPosition = new Vector2(content.anchoredPosition.x, 1500f);   // the top rows go to the pool
            list.RefreshWindow();
            Tick(list);
            Col("cName").Hidden = true;   // the frozen column goes: F = 0
            Tick(list);
            content.anchoredPosition = new Vector2(content.anchoredPosition.x, 0f);       // and they come back
            list.RefreshWindow();
            Tick(list);
            foreach (var row in list.Slots)
            {
                var parts = PartsOf(row);
                Assert.IsFalse(parts.Slots[0].gameObject.activeSelf);
                Assert.AreEqual(0f, parts.Strip.offsetMin.x, 0.01f);
            }
        }

        [Test]
        public void A_cells_attributes_replayed_by_a_ReSolve_still_read_against_its_slot()
        {
            var list = Open(children: "<Row name='p1' level='3'/><Row name='p2' level='1'/>");
            UI.Variants.Set("portrait", true);   // a ReSolve replays the static rows' attributes
            Tick(list);
            foreach (var row in list.Slots)
            {
                var name = CellHost(row, "name");
                Assert.AreSame(PartsOf(row).Slots[0], name.parent);
                Assert.AreEqual(4f, name.offsetMin.x, 0.01f);
                Assert.AreEqual(52f, name.rect.width, 0.01f);
            }
        }

        // ───── 9. virtualization ─────

        [Test]
        public void A_thousand_row_table_builds_a_window_and_keeps_its_place_on_a_keyed_push()
        {
            var list = Open("virtualize='true'");
            var members = Members(1000);
            // One feed: a push from another BindItems call is a new data source and starts over (VIR-P4).
            var feed = new Subject<IReadOnlyList<Member>>();
            list.BindItems(feed, (IControl row, Member m) => row.Get<Text>("name").TextValue = m.Name, key: m => m.Name);
            feed.OnNext(members);
            Tick(list);
            var content = list.ContentRect;
            content.anchoredPosition = new Vector2(content.anchoredPosition.x, 20f * 500f);   // the middle
            list.RefreshWindow();
            Tick(list);
            Assert.Less(list.SlotCount, 30, "a window, not the list");
            var y = content.anchoredPosition.y;
            var shown = Shown(list);
            feed.OnNext(members);   // the same items again, keyed
            Tick(list);
            Assert.AreEqual(y, content.anchoredPosition.y, 0.5f, "the view stays where it was");
            CollectionAssert.AreEqual(shown, Shown(list));
        }

        // ───── 3. the horizontal offset ─────

        [Test]
        public void The_horizontal_offset_moves_the_header_strip_and_every_row_strip()
        {
            var list = Open();   // 200 wide: 60 frozen + 140 of view for 160 of scrolled columns → 20 to scroll
            Bind(list, Members(5));
            Tick(list);
            Assert.AreEqual(20f, list.Table.Model.MaxOffset, 0.01f);

            list.Table.HorizontalOffset = 15f;
            Assert.AreEqual(-15f, list.Table.HeaderInner.anchoredPosition.x, 0.01f);
            foreach (var row in list.Slots)
            {
                var parts = PartsOf(row);
                Assert.AreEqual(-15f, parts.Inner.anchoredPosition.x, 0.01f);
                Assert.AreEqual(0f, parts.Slots[0].anchoredPosition.x, 0.01f, "the frozen cell does not move");
            }
            Assert.AreEqual(0f, Col("cName").RectTransform.anchoredPosition.x, 0.01f, "nor its header");

            list.Table.HorizontalOffset = 500f;
            Assert.AreEqual(20f, list.Table.HorizontalOffset, 0.01f, "clamped to what can be scrolled");
        }

        [Test]
        public void A_row_that_enters_the_window_takes_the_current_offset()
        {
            var list = Open("virtualize='true'");
            Bind(list, Members(200));
            Tick(list);
            list.Table.HorizontalOffset = 10f;
            var content = list.ContentRect;
            content.anchoredPosition = new Vector2(content.anchoredPosition.x, 2400f);
            list.RefreshWindow();
            Tick(list);
            foreach (var row in list.Slots)
                Assert.AreEqual(-10f, PartsOf(row).Inner.anchoredPosition.x, 0.01f);
        }

        [Test]
        public void A_wider_list_snaps_the_offset_back_into_range()
        {
            var list = Open();
            Bind(list, Members(3));
            Tick(list);
            list.Table.HorizontalOffset = 20f;
            list.RectTransform.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, 400f);
            Canvas.ForceUpdateCanvases();
            Tick(list);
            Assert.AreEqual(0f, list.Table.Model.MaxOffset, 0.01f);
            Assert.AreEqual(0f, list.Table.HorizontalOffset, 0.01f);
            Assert.AreEqual(0f, PartsOf(list.Slots[0]).Inner.anchoredPosition.x, 0.01f);
        }

        // ───── 4. one axis per drag ─────

        private static PointerEventData PointerAt(Vector2 at) => new(EventSystem.current)
        {
            button = PointerEventData.InputButton.Left,
            pressPosition = at,
            position = at,
        };

        private static void Drag(PuiScrollRect scroll, Vector2 from, Vector2 by)
        {
            var e = PointerAt(from);
            scroll.OnInitializePotentialDrag(e);
            e.position = from + by * 0.5f;
            scroll.OnBeginDrag(e);
            e.position = from + by;
            scroll.OnDrag(e);
            scroll.OnEndDrag(e);
        }

        [Test]
        public void A_drag_that_starts_sideways_scrolls_sideways_only()
        {
            var list = Open();
            Bind(list, Members(30));   // 600 of rows in 184: both axes can scroll
            Settle(list);
            var vertical = list.GameObject.GetComponent<PuiScrollRect>();
            var horizontal = list.Table.HorizontalScroll;
            var y0 = list.ContentRect.anchoredPosition.y;

            Drag(vertical, new Vector2(500f, 500f), new Vector2(-40f, 6f));
            Assert.Less(horizontal.content.anchoredPosition.x, -0.5f, "moved left");
            Assert.AreEqual(y0, list.ContentRect.anchoredPosition.y, 0.01f, "not up or down");
            Assert.IsFalse(vertical.IsDragging, "the list did not see a drag of its own");
        }

        [Test]
        public void A_drag_that_starts_up_or_down_scrolls_up_or_down_only()
        {
            var list = Open();
            Bind(list, Members(30));
            Settle(list);
            var vertical = list.GameObject.GetComponent<PuiScrollRect>();
            var x0 = list.Table.HorizontalScroll.content.anchoredPosition.x;

            Drag(vertical, new Vector2(500f, 500f), new Vector2(-6f, 40f));
            Assert.Greater(list.ContentRect.anchoredPosition.y, 0.5f, "moved up: further down the list");
            Assert.AreEqual(x0, list.Table.HorizontalScroll.content.anchoredPosition.x, 0.01f, "not sideways");
        }

        [Test]
        public void Without_rows_to_scroll_every_drag_is_sideways()
        {
            var list = Open();
            Bind(list, Members(3));   // fits: nothing to scroll up or down
            Settle(list);
            var vertical = list.GameObject.GetComponent<PuiScrollRect>();
            Drag(vertical, new Vector2(500f, 500f), new Vector2(-10f, 40f));
            Assert.Less(list.Table.HorizontalScroll.content.anchoredPosition.x, -0.5f);
        }

        [Test]
        public void A_sideways_wheel_scrolls_sideways_and_a_plain_one_up_or_down()
        {
            var list = Open();
            Bind(list, Members(30));
            Settle(list);
            var vertical = list.GameObject.GetComponent<PuiScrollRect>();
            var horizontal = list.Table.HorizontalScroll;

            var e = PointerAt(new Vector2(500f, 500f));
            e.scrollDelta = new Vector2(-8f, 1f);
            vertical.OnScroll(e);
            Assert.AreNotEqual(0f, horizontal.content.anchoredPosition.x, "sideways");
            Assert.AreEqual(new Vector2(-8f, 1f), e.scrollDelta, "the event is given back as it came");

            var x = horizontal.content.anchoredPosition.x;
            e.scrollDelta = new Vector2(0f, -1f);
            vertical.OnScroll(e);
            Assert.Greater(list.ContentRect.anchoredPosition.y, 0f, "a plain wheel scrolls the rows");
            Assert.AreEqual(x, horizontal.content.anchoredPosition.x, 0.01f);
        }

        // ───── 5. clipping and hits ─────

        [Test]
        public void A_cell_scrolled_under_the_frozen_columns_cannot_be_hit()
        {
            var list = Open();
            Bind(list, Members(3));
            Tick(list);
            list.Table.HorizontalOffset = 20f;
            var parts = PartsOf(list.Slots[0]);
            var mask = parts.Strip.GetComponent<RectMask2D>();
            var overFrozen = RectTransformUtility.WorldToScreenPoint(null, parts.Slots[0].TransformPoint(parts.Slots[0].rect.center));
            var overStrip = RectTransformUtility.WorldToScreenPoint(null, parts.Strip.TransformPoint(parts.Strip.rect.center));
            Assert.IsFalse(mask.IsRaycastLocationValid(overFrozen, null), "the strip ends where the frozen columns begin");
            Assert.IsTrue(mask.IsRaycastLocationValid(overStrip, null));
        }

        [Test]
        public void Every_rows_strip_clips_to_the_same_rect()
        {
            // uGUI batches graphics under different RectMask2Ds only when their clip rects are equal: a strip clips sideways
            // only and leaves the top and bottom to a rectangular viewport (mask=""), so the scrolled cells of all the rows
            // can share draw calls.
            var list = Open("virtualize='true' mask=''");
            Assert.IsNotNull(list.ViewportRect.GetComponent<RectMask2D>(), "a rectangular viewport");
            Bind(list, Members(20));
            Tick(list);
            list.Table.HorizontalOffset = 20f;
            var clippers = new List<RectMask2D>();
            var rects = new HashSet<Rect>();
            foreach (var row in list.Slots)
            {
                clippers.Clear();
                MaskUtilities.GetRectMasksForClip(PartsOf(row).Strip.GetComponent<RectMask2D>(), clippers);
                rects.Add(Clipping.FindCullAndClipWorldRect(clippers, out _));
            }
            Assert.Greater(list.SlotCount, 3);
            Assert.AreEqual(1, rects.Count, string.Join(" ", rects));
        }

        // ───── 8. bars ─────

        [Test]
        public void The_vertical_bar_starts_below_the_header_and_the_horizontal_one_right_of_the_frozen_columns()
        {
            var list = Open();
            var vbar = list.VerticalBar;
            var hbar = list.Table.HorizontalBar;
            Assert.IsTrue(vbar.IsVertical);
            Assert.IsFalse(hbar.IsVertical);
            Assert.AreEqual(-16f, vbar.RectTransform.anchoredPosition.y, 0.01f);
            Assert.AreEqual(184f, vbar.RectTransform.rect.height, 0.01f);
            Assert.AreEqual(60f, hbar.RectTransform.anchoredPosition.x, 0.01f);
            Assert.AreEqual(140f, hbar.RectTransform.rect.width, 0.01f);
        }

        [Test]
        public void A_bar_that_is_not_overlay_takes_its_room_while_it_shows()
        {
            var bars = "<Scrollbar thickness='10' spacing='0'/><Scrollbar axis='horizontal' thickness='8' spacing='0'/>";
            var list = Open(bars: bars);
            Assert.AreEqual(-10f, list.ViewportRect.offsetMax.x, 0.01f, "the vertical bar's room");
            Assert.AreEqual(8f, list.ViewportRect.offsetMin.y, 0.01f, "the horizontal bar's room");
            Assert.AreEqual(190f, list.Table.Header.rect.width, 0.01f, "the header stops where the rows do");

            list.VerticalBar.GameObject.SetActive(false);
            list.Table.HorizontalBar.GameObject.SetActive(false);
            Tick(list);
            Assert.AreEqual(0f, list.ViewportRect.offsetMax.x, 0.01f);
            Assert.AreEqual(0f, list.ViewportRect.offsetMin.y, 0.01f);
            Assert.AreEqual(200f, list.Table.Header.rect.width, 0.01f);
        }

        [Test]
        public void Without_authored_bars_a_table_builds_one_per_axis()
        {
            var list = Open(bars: "");
            Assert.IsNotNull(list.VerticalBar);
            Assert.IsNotNull(list.Table.HorizontalBar);
            Assert.AreNotSame(list.VerticalBar, list.Table.HorizontalBar);
        }

        [Test]
        public void A_second_bar_for_the_same_axis_is_parked()
        {
            LogAssert.Expect(LogType.Warning, new Regex("PUI-SCROLLBAR"));
            var list = Open(bars: "<Scrollbar id='v1' overlay='true'/><Scrollbar id='v2' overlay='true'/>");
            Assert.AreSame(_screen.Get<Scrollbar>("v1"), list.VerticalBar);
            Assert.IsFalse(_screen.Get<Scrollbar>("v2").GameObject.activeSelf);
        }

        // ───── rows that are buttons (2, 5) ─────

        private const string ButtonRows = "<BtnRow name='a'/><BtnRow name='b'/><BtnRow name='c'/>";

        [Test]
        public void A_row_root_with_a_press_offset_keeps_its_slots_in_the_offset_holder()
        {
            var list = Open(template: "BtnRow", children: ButtonRows);
            foreach (var row in list.Slots)
            {
                var parts = PartsOf(row);
                var holder = ((Control)row).ChildHostTransform;
                Assert.AreNotSame(row.RectTransform, holder, "the press offset made a holder");
                Assert.AreSame(holder, parts.Host);
                Assert.AreSame(holder, parts.Strip.parent);
                Assert.AreSame(holder, parts.Slots[0].parent);
                Assert.AreSame(parts.Slots[0], CellHost(row, "name").parent);
            }
        }

        // What a click at a point of a row goes to: the last graphic in draw order (depth-first) that takes the pointer
        // there — what GraphicRaycaster picks, without a rendered frame — then the click handler up from it.
        private static GameObject ClickTargetAt(IControl row, float x)
        {
            var rt = row.RectTransform;
            var r = rt.rect;
            var at = RectTransformUtility.WorldToScreenPoint(null, rt.TransformPoint(new Vector3(r.xMin + x, r.center.y)));
            var root = rt.GetComponentInParent<Canvas>().rootCanvas.transform;
            GameObject top = null;
            foreach (var g in root.GetComponentsInChildren<Graphic>())
                if (g.raycastTarget && g.isActiveAndEnabled
                    && RectTransformUtility.RectangleContainsScreenPoint(g.rectTransform, at, null, g.raycastPadding)
                    && g.Raycast(at, null))
                    top = g.gameObject;
            return top == null ? null : ExecuteEvents.GetEventHandler<IPointerClickHandler>(top);
        }

        [Test]
        public void A_button_in_a_frozen_cell_and_the_row_button_each_take_their_clicks()
        {
            var list = Open(template: "BtnRow", children: ButtonRows);
            list.Table.HorizontalOffset = 20f;
            var row = list.Slots[1];
            Assert.AreSame(row.Get("who").GameObject, ClickTargetAt(row, 10f), "the frozen cell's button");
            Assert.AreSame(row.GameObject, ClickTargetAt(row, 150f), "text lets the click through to the row");
            Assert.AreSame(row.Get("act").GameObject, ClickTargetAt(row, 70f), "a scrolled cell's button, in view");
        }

        [Test]
        public void A_button_scrolled_under_the_frozen_columns_does_not_take_the_click()
        {
            var list = Open(template: "BtnRow", children: ButtonRows);
            var row = list.Slots[0];
            list.Table.HorizontalOffset = 0f;
            Assert.AreSame(row.Get("act").GameObject, ClickTargetAt(row, 70f));
            // Offset 20: the level column (the button) spans 40..80 of the row, half of it under the frozen name column.
            list.Table.HorizontalOffset = 20f;
            Assert.AreSame(row.GameObject, ClickTargetAt(row, 50f), "clipped: the row gets it, not the hidden button");
            Assert.AreSame(row.Get("act").GameObject, ClickTargetAt(row, 70f), "the part still in view does");
        }

        // ───── 4. more of the axis rules ─────

        [Test]
        public void Without_a_horizontal_range_every_drag_is_up_or_down()
        {
            var list = Open(width: "400");   // 60 + 160 fit in 400
            Bind(list, Members(30));
            Settle(list);
            Assert.AreEqual(0f, list.Table.Model.MaxOffset, 0.01f);
            var vertical = list.GameObject.GetComponent<PuiScrollRect>();
            Drag(vertical, new Vector2(500f, 500f), new Vector2(-40f, 6f));
            Assert.Greater(list.ContentRect.anchoredPosition.y, 0.5f, "the list took it");
            Assert.AreEqual(0f, list.Table.HorizontalOffset, 0.01f);
        }

        [Test]
        public void Shift_turns_the_wheel_sideways()
        {
            var list = Open();
            Bind(list, Members(30));
            Settle(list);
            var vertical = list.GameObject.GetComponent<PuiScrollRect>();
            var e = PointerAt(new Vector2(500f, 500f));
            e.scrollDelta = new Vector2(0f, -1f);
            PuiScrollRect.ShiftHeldForTests = true;
            try { vertical.OnScroll(e); }
            finally { PuiScrollRect.ShiftHeldForTests = null; }
            Assert.Greater(list.Table.HorizontalOffset, 0f, "wheel down + Shift = further right");
            Assert.AreEqual(0f, list.ContentRect.anchoredPosition.y, 0.01f, "not up or down");
        }

        // ───── 6. sorting ─────

        private static string[] Shown(ScrollList list) =>
            list.Slots.Select(r => ((Control)r.Get("name")).GameObject.GetComponentInChildren<TMP_Text>(true).text).ToArray();

        private static string[] Names(IEnumerable<Member> members) => members.Select(m => m.Name).ToArray();

        private static void Keys(ScrollList list)
        {
            list.SortKey<Member, int>("level", m => m.Level);
            list.SortKey<Member, long>("score", m => m.Score);
        }

        [Test]
        public void Clicking_a_sortable_header_sorts_the_rows_and_marks_the_column()
        {
            var list = Open();
            Keys(list);
            var members = Members(12);
            Bind(list, members);
            Tick(list);
            var seen = new List<ListSort>();
            using var sub = list.OnSortChanged.Subscribe(seen.Add);

            Col("cLevel").SimulateClick();
            Tick(list);
            CollectionAssert.AreEqual(Names(members.OrderByDescending(m => m.Level)), Shown(list),
                "level's first direction is desc; equal levels keep the host's order");
            Assert.AreEqual(new ListSort("level", SortDirection.Descending), list.Sort);
            CollectionAssert.AreEqual(new[] { ListSort.None, new ListSort("level", SortDirection.Descending) }, seen);
            Assert.IsTrue(Col("cLevel").IsSorted);
            Assert.AreEqual(SortDirection.Descending, Col("cLevel").Direction);
            Assert.IsFalse(Col("cScore").IsSorted);
            Assert.IsTrue(Col("cLevel").CaretImage.gameObject.activeSelf);

            Col("cLevel").SimulateClick();
            Tick(list);
            CollectionAssert.AreEqual(Names(members.OrderBy(m => m.Level)), Shown(list), "again: the other way");
            Assert.AreEqual(SortDirection.Ascending, list.Sort.Direction);

            Col("cScore").SimulateClick();
            Tick(list);
            CollectionAssert.AreEqual(Names(members.OrderByDescending(m => m.Score)), Shown(list));
            Assert.IsFalse(Col("cLevel").IsSorted, "one sorting column at a time");
            Assert.IsTrue(Col("cScore").IsSorted);
        }

        [Test]
        public void A_header_without_sort_does_not_sort_but_still_reports_the_click()
        {
            var list = Open();
            Keys(list);
            var members = Members(6);
            Bind(list, members);
            var clicks = 0;
            using var sub = Col("cName").OnClick.Subscribe(_ => clicks++);
            Col("cName").SimulateClick();
            Tick(list);
            Assert.AreEqual(1, clicks);
            Assert.IsFalse(list.Sort.IsSorted);
            CollectionAssert.AreEqual(Names(members), Shown(list));
        }

        [Test]
        public void Keyed_rows_follow_their_items_when_the_sort_changes()
        {
            var list = Open();
            Keys(list);
            var members = Members(10);
            Bind(list, members);
            Tick(list);
            var before = Shown(list);
            var rowOf = new Dictionary<string, IControl>();
            for (var i = 0; i < before.Length; i++) rowOf[before[i]] = list.Slots[i];
            Col("cScore").SimulateClick();
            Tick(list);
            Assert.AreEqual(10, list.SlotCount);
            var shown = Shown(list);
            for (var i = 0; i < shown.Length; i++)
                Assert.AreSame(rowOf[shown[i]], list.Slots[i], $"{shown[i]} kept its row");
        }

        [Test]
        public void A_sort_change_scrolls_back_to_the_start()
        {
            var list = Open();
            Keys(list);
            Bind(list, Members(30));
            Settle(list);
            list.ContentRect.anchoredPosition = new Vector2(list.ContentRect.anchoredPosition.x, 200f);
            list.Table.HorizontalOffset = 10f;
            Col("cLevel").SimulateClick();
            Settle(list);
            Assert.AreEqual(0f, list.ContentRect.anchoredPosition.y, 0.5f);
            Assert.AreEqual(10f, list.Table.HorizontalOffset, 0.01f, "sideways stays where it was");
        }

        [Test]
        public void SortBy_in_xml_sorts_from_the_first_push()
        {
            var list = Open("sortBy='score'");
            Keys(list);
            var members = Members(12);
            Bind(list, members);
            Tick(list);
            CollectionAssert.AreEqual(Names(members.OrderByDescending(m => m.Score)), Shown(list));
            Assert.IsTrue(Col("cScore").IsSorted);
            Assert.AreEqual(SortDirection.Descending, Col("cScore").Direction, "the column's own sort direction");
        }

        [Test]
        public void A_sort_without_its_key_shows_the_host_order_and_warns_once_until_the_key_arrives()
        {
            var list = Open("sortBy='score'");
            var members = Members(12);
            LogAssert.Expect(LogType.Warning, new Regex("'score'.*no SortKey"));
            Bind(list, members);
            Bind(list, members);   // once
            Tick(list);
            CollectionAssert.AreEqual(Names(members), Shown(list));
            Assert.IsTrue(Col("cScore").IsSorted, "the header shows the sort all the same");

            Keys(list);
            Tick(list);
            CollectionAssert.AreEqual(Names(members.OrderByDescending(m => m.Score)), Shown(list), "sorted as the key arrives");
        }

        [Test]
        public void A_ReSolve_does_not_put_sortBy_back_after_a_click()
        {
            var list = Open("sortBy='score'");
            Keys(list);
            var members = Members(12);
            Bind(list, members);
            Col("cLevel").SimulateClick();
            UI.Variants.Set("portrait", true);   // a ReSolve
            Tick(list);
            Assert.AreEqual(new ListSort("level", SortDirection.Descending), list.Sort);
            CollectionAssert.AreEqual(Names(members.OrderByDescending(m => m.Level)), Shown(list));
        }

        [Test]
        public void A_sortBy_variant_applies_while_nobody_changed_the_sort()
        {
            var list = Open("sortBy='score' sortBy.portrait='level'");
            Keys(list);
            var members = Members(12);
            Bind(list, members);
            UI.Variants.Set("portrait", true);
            Tick(list);
            Assert.AreEqual(new ListSort("level", SortDirection.Descending), list.Sort);
            CollectionAssert.AreEqual(Names(members.OrderByDescending(m => m.Level)), Shown(list));
        }

        [Test]
        public void A_plain_list_sorts_from_code()
        {
            var list = Open(columns: "");
            Assert.IsFalse(list.IsTable);
            Keys(list);
            var members = Members(9);
            Bind(list, members);
            list.SortBy("level", SortDirection.Descending);
            CollectionAssert.AreEqual(Names(members.OrderByDescending(m => m.Level)), Shown(list));
            list.SortBy("level");   // the sorting cell: the other way
            CollectionAssert.AreEqual(Names(members.OrderBy(m => m.Level)), Shown(list));
            list.SortBy("score");   // a new cell with no column: ascending
            CollectionAssert.AreEqual(Names(members.OrderBy(m => m.Score)), Shown(list));
            list.ClearSort();
            CollectionAssert.AreEqual(Names(members), Shown(list), "the host's order");
        }

        [Test]
        public void A_new_push_is_shown_in_the_current_sort()
        {
            var list = Open();
            Keys(list);
            Bind(list, Members(8));
            Col("cScore").SimulateClick();
            var next = Members(14).Reverse().ToArray();
            Bind(list, next);
            Tick(list);
            CollectionAssert.AreEqual(Names(next.OrderByDescending(m => m.Score)), Shown(list));
        }

        // ───── sort-* (spec §5.10) ─────

        // The level column draws its own direction: one block per state, and a trigger on desc.
        private const string LevelWithBlocks =
            "<Column id='cName' cell='name' width='60'>Name</Column>"
            + "<Column id='cLevel' cell='level' width='40' sort='desc' text='Level'>"
            + "<Show id='up' on='sort-asc'><Frame/></Show>"
            + "<Show id='down' on='sort-desc'><Frame/></Show>"
            + "<Show id='flat' on='sort-none'><Frame/></Show>"
            + "<Trigger id='t' on='sort-desc'/>"
            + "</Column>"
            + "<Column id='cScore' cell='score' width='50' sort='desc'>Score</Column>"
            + "<Column id='cRegion' cell='region' width='70'>Region</Column>";

        private bool Shows(string id) => _screen.Get<Show>(id).GameObject.activeSelf;

        [Test]
        public void Sort_Show_blocks_follow_the_direction_and_replace_the_caret()
        {
            var list = Open(columns: LevelWithBlocks, outside: "<Show id='far' on='sort-desc@cLevel'><Frame/></Show>");
            Keys(list);
            Bind(list, Members(6));
            var level = Col("cLevel");
            Assert.IsTrue(level.CaretImage == null || !level.CaretImage.gameObject.activeSelf, "no default caret");
            Assert.IsTrue(Shows("flat"));
            Assert.IsFalse(Shows("up"));
            Assert.IsFalse(Shows("down"));
            Assert.IsFalse(Shows("far"));

            level.SimulateClick();
            Assert.IsTrue(Shows("down"));
            Assert.IsFalse(Shows("flat"));
            Assert.IsTrue(Shows("far"), "@id from outside the column");
            Assert.IsTrue(level.CaretImage == null || !level.CaretImage.gameObject.activeSelf, "still none while sorted");

            level.SimulateClick();
            Assert.IsTrue(Shows("up"));
            Assert.IsFalse(Shows("down"));

            Col("cScore").SimulateClick();
            Assert.IsTrue(Shows("flat"), "another column sorts the list");
            Assert.IsTrue(Col("cScore").CaretImage.gameObject.activeSelf, "a column without blocks keeps its caret");
        }

        [Test]
        public void A_sort_Trigger_fires_each_time_its_direction_comes()
        {
            var list = Open("sortBy='level'", columns: LevelWithBlocks);
            Keys(list);
            Bind(list, Members(6));
            Assert.IsTrue(Shows("down"), "sortBy shows from the start");
            var fired = 0;
            using var sub = _screen.Get<Trigger>("t").OnFire.Subscribe(_ => fired++);
            Col("cLevel").SimulateClick();   // asc
            Assert.AreEqual(0, fired);
            Col("cLevel").SimulateClick();   // desc
            Assert.AreEqual(1, fired);
            Col("cScore").SimulateClick();   // none
            Col("cLevel").SimulateClick();   // desc
            Assert.AreEqual(2, fired);
        }

        [Test]
        public void A_bare_sort_block_outside_a_column_fails_to_open()
        {
            var ex = Assert.Throws<ParseException>(() => Open(outside: "<Show on='sort-asc'><Frame/></Show>"));
            StringAssert.Contains("no <Column> ancestor", ex.Message);
        }

        // The kind is passed by name: TriggerKind is internal, and a public test method cannot take it.
        [TestCase("sort-asc", "SortAsc", null)]
        [TestCase("sort-desc", "SortDesc", null)]
        [TestCase("sort-none", "SortNone", null)]
        [TestCase("sort-desc@cLevel", "SortDesc", "cLevel")]
        public void The_sort_events_parse(string on, string kindName, string id)
        {
            var kind = (TriggerKind)System.Enum.Parse(typeof(TriggerKind), kindName);
            var spec = TriggerSpec.Parse(on);
            Assert.AreEqual(kind, spec.Kind);
            Assert.AreEqual(id, spec.SourceId);
            Assert.AreEqual(kind, TriggerSpec.ParseReverseOn(on).Kind, "reverse-on takes them too");
        }
    }
}
