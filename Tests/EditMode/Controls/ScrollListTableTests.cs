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

        // Name 60 (frozen) | Level 40 | Score 50 | Region 70: F = 60, S = 160.
        private const string Columns =
            "<Column id='cName' cell='name' width='60'>Name</Column>"
            + "<Column id='cLevel' cell='level' width='40' sort='desc'>Level</Column>"
            + "<Column id='cScore' cell='score' width='50' sort='desc'>Score</Column>"
            + "<Column id='cRegion' cell='region' width='70'>Region</Column>";

        private PromptUGUI.Application.Screen _screen;

        private ScrollList Open(string attrs = "", string children = "", string columns = Columns, string width = "200",
                                string header = "16")
        {
            var xml = "<?xml version='1.0' encoding='utf-8'?>\n<PromptUGUI version='1'>" + RowTemplate
                    + "<Screen name='S'><Frame id='box' anchor='top-left' width='600' height='400'>"
                    + $"<ScrollList id='sl' anchor='top-left' width='{width}' height='200' itemTemplate='Row' headerHeight='{header}'"
                    + $" frozenColumns='1' {attrs}>{columns}<Scrollbar overlay='true'/>{children}</ScrollList>"
                    + "</Frame></Screen></PromptUGUI>";
            UI.LoadDocument("test", xml);
            _screen = UI.Open("S");
            Canvas.ForceUpdateCanvases();
            var list = _screen.Get<ScrollList>("sl");
            Tick(list);
            return list;
        }

        private static void Tick(ScrollList list) => ((IScrollTickHost)list).OnScrollLateUpdate();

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
    }
}
