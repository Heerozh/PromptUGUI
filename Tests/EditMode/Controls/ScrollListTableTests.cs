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
                                string header = "16", string bars = OverlayBars, string template = "Row")
        {
            var xml = "<?xml version='1.0' encoding='utf-8'?>\n<PromptUGUI version='1'>" + RowTemplate + BtnRowTemplate
                    + "<Screen name='S'><Frame id='box' anchor='top-left' width='600' height='400'>"
                    + $"<ScrollList id='sl' anchor='top-left' width='{width}' height='200' itemTemplate='{template}' headerHeight='{header}'"
                    + $" frozenColumns='1' {attrs}>{columns}{bars}{children}</ScrollList>"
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
                Name = "m" + i, Level = i % 4, Score = (i * 37) % 100, Region = "r" + (i % 3),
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
    }
}
