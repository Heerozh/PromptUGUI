using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using PromptUGUI.Application;
using PromptUGUI.Lint;
using PromptUGUI.Parser;

namespace PromptUGUI.Tests.EditMode.Lint
{
    /// <summary>
    /// The table mode's lint (spec 2026-12-09-scrolllist-table §4.3): PUI-TABLE-*, PUI-SCROLLBAR-AXIS, and the sort-* and
    /// state-* trigger sources a <c>&lt;Column&gt;</c> provides. The per-node and placement rules run through
    /// <see cref="IRWalker"/>; the two that need the row template's body (ROW-LAYOUT, CELL) through the expanded pass of
    /// <see cref="DocumentLinter"/>.
    /// </summary>
    public class TableRulesTests
    {
        [SetUp] public void SetUp() => UI.ResetForTests();
        [TearDown] public void TearDown() => UI.ResetForTests();

        private const string Row =
            "<Template name='R'><Frame width='stretch' height='20'>"
            + "<Frame id='bg' anchor='stretch'/><Text id='name'>n</Text><Text id='level'>1</Text>"
            + "<Frame id='deep'><Text id='nested'>x</Text></Frame>"
            + "</Frame></Template>";

        private const string Columns =
            "<Column cell='name' width='60'>Name</Column><Column cell='level' width='40' sort='desc'>Level</Column>";

        private static string Table(string attrs = "", string columns = Columns, string children = "", string height = "200")
            => $"<ScrollList id='l' height='{height}' itemTemplate='R' {attrs}>{columns}{children}</ScrollList>";

        private static string Doc(string body, string extra = "")
            => "<?xml version='1.0' encoding='utf-8'?><PromptUGUI version='1'>" + Row + extra
               + "<Screen name='S'>" + body + "</Screen></PromptUGUI>";

        private static List<LintIssue> Walk(string body, string extra = "")
            => IRWalker.Walk(UIDocumentParser.Parse(Doc(body, extra))).ToList();

        private static List<LintIssue> Lint(string body, string extra = "")
            => DocumentLinter.Walk(UIDocumentParser.Parse(Doc(body, extra))).ToList();

        private static bool Has(List<LintIssue> issues, string code) => issues.Any(i => i.Code == code);
        private static int Count(List<LintIssue> issues, string code) => issues.Count(i => i.Code == code);

        [Test]
        public void A_well_formed_table_has_nothing_to_say()
        {
            var issues = Lint(Table("sortBy='level' frozenColumns='1'",
                children: "<Scrollbar overlay='true'/><Scrollbar axis='horizontal' overlay='true'/>"));
            var table = issues.Where(i => i.Code.StartsWith("PUI-TABLE") || i.Code.StartsWith("PUI-SCROLLBAR")
                                          || i.Code.StartsWith("PUI-LAYOUT")).ToList();
            CollectionAssert.IsEmpty(table, string.Join("\n", table.Select(i => i.Code + ": " + i.Message)));
        }

        // ── OUTSIDE ──

        [Test]
        public void A_column_outside_a_scrolllist_is_reported()
            => Assert.IsTrue(Has(Walk("<Frame id='f'><Column cell='a' width='10'/></Frame>"), TableRules.OutsideCode));

        [Test]
        public void A_column_in_a_scrolllist_is_not_outside()
            => Assert.IsFalse(Has(Walk(Table()), TableRules.OutsideCode));

        // ── MODE ──

        [TestCase("columns='2' cellSize='40x40'", "200")]
        [TestCase("direction='horizontal'", "200")]
        [TestCase("reorder='true'", "200")]
        [TestCase("", "hug")]
        [TestCase("direction.portrait='horizontal'", "200")]
        public void A_table_cannot_be_a_grid_horizontal_sortable_or_hugged(string attrs, string height)
            => Assert.IsTrue(Has(Walk(Table(attrs, height: height)), TableRules.ModeCode));

        [Test]
        public void A_grid_through_a_class_is_seen_too()
            => Assert.IsTrue(Has(Walk(Table("class='grid'"), "<Style name='grid' columns='3' cellSize='40x40'/>"),
                                 TableRules.ModeCode));

        [Test]
        public void A_plain_list_may_be_a_grid()
            => Assert.IsFalse(Has(Walk("<ScrollList id='l' columns='2' cellSize='40x40'/>"), TableRules.ModeCode));

        // ── TEMPLATE ──

        [Test]
        public void A_table_needs_an_item_template()
            => Assert.IsTrue(Has(Walk("<ScrollList id='l' height='200'>" + Columns + "</ScrollList>"),
                                 TableRules.TemplateCode));

        [Test]
        public void A_table_with_an_item_template_is_fine()
            => Assert.IsFalse(Has(Walk(Table()), TableRules.TemplateCode));

        [Test]
        public void A_table_takes_one_row_template()
            => Assert.IsTrue(Has(Walk("<ScrollList id='l' height='200' itemTemplate='RowA RowB'>" + Columns + "</ScrollList>"),
                                 TableRules.TemplateCode));

        // ── COLUMN ──

        [TestCase("<Column width='60'/>", "cell")]
        [TestCase("<Column cell='name'/>", "width")]
        [TestCase("<Column cell='name' width='stretch'/>", "width")]
        [TestCase("<Column cell='name' width='60' grow='-1'/>", "grow")]
        [TestCase("<Column cell='name' width='60' sort='up'/>", "sort")]
        [TestCase("<Column cell='name' width='60' align='middle'/>", "align")]
        public void A_column_declaration_is_checked(string column, string word)
        {
            var issues = Walk(Table(columns: column));
            Assert.IsTrue(Has(issues, TableRules.ColumnCode));
            StringAssert.Contains(word, issues.First(i => i.Code == TableRules.ColumnCode).Message);
        }

        [Test]
        public void Two_columns_with_one_cell_are_reported()
            => Assert.AreEqual(1, Count(Walk(Table(columns: Columns + "<Column cell='name' width='30'/>")), TableRules.ColumnCode));

        [Test]
        public void A_good_column_declaration_is_fine()
            => Assert.IsFalse(Has(Walk(Table(columns: "<Column cell='name' width='60' grow='1' sort='asc' align='right'/>")),
                                  TableRules.ColumnCode));

        // ── COLUMN-LAYOUT ──

        [TestCase("anchor='left'")]
        [TestCase("margin='4'")]
        [TestCase("size='60x20'")]
        [TestCase("height='20'")]
        public void A_column_does_not_take_layout_attributes(string attr)
        {
            var issues = Walk(Table(columns: $"<Column cell='name' width='60' {attr}/>"));
            Assert.IsTrue(Has(issues, TableRules.ColumnLayoutCode));
            Assert.IsFalse(Has(issues, LayoutGroupChildRules.AnchorCode), "the table's own rule says it");
            Assert.IsFalse(Has(issues, LayoutGroupChildRules.MarginCode));
        }

        // ── FROZEN ──

        [TestCase("frozenColumns='-1'")]
        [TestCase("frozenColumns='one'")]
        [TestCase("frozenColumns='3'")]
        [TestCase("frozenColumns.portrait='5'")]
        public void FrozenColumns_must_be_a_count_of_columns(string attrs)
            => Assert.IsTrue(Has(Walk(Table(attrs)), TableRules.FrozenCode));

        [TestCase("frozenColumns='0'")]
        [TestCase("frozenColumns='2'")]
        public void FrozenColumns_within_the_columns_is_fine(string attrs)
            => Assert.IsFalse(Has(Walk(Table(attrs)), TableRules.FrozenCode));

        // ── SORTBY ──

        [Test]
        public void SortBy_must_name_a_column()
            => Assert.IsTrue(Has(Walk(Table("sortBy='score'")), TableRules.SortByCode));

        [Test]
        public void SortBy_must_name_a_sortable_column()
            => Assert.IsTrue(Has(Walk(Table("sortBy='name'")), TableRules.SortByCode));

        [Test]
        public void SortBy_a_sortable_column_is_fine()
            => Assert.IsFalse(Has(Walk(Table("sortBy='level'")), TableRules.SortByCode));

        // ── ROW-LAYOUT / CELL (expanded pass) ──

        [Test]
        public void A_row_template_whose_root_is_a_layout_group_is_reported()
        {
            var issues = Lint(Table().Replace("itemTemplate='R'", "itemTemplate='H'"),
                              "<Template name='H'><HStack height='20'><Text id='name'>n</Text><Text id='level'>1</Text></HStack></Template>");
            Assert.IsTrue(Has(issues, TableRules.RowLayoutCode));
        }

        [Test]
        public void A_column_whose_cell_is_not_a_direct_child_of_the_row_root_is_reported()
        {
            var issues = Lint(Table(columns: Columns + "<Column cell='nested' width='30'/><Column cell='nope' width='30'/>"));
            Assert.AreEqual(2, Count(issues, TableRules.CellCode));
        }

        [Test]
        public void Cells_that_are_there_are_fine()
            => Assert.IsFalse(Has(Lint(Table()), TableRules.CellCode));

        // ── PUI-SCROLLBAR-AXIS ──

        [Test]
        public void An_unknown_axis_is_reported()
            => Assert.IsTrue(Has(Walk(Table(children: "<Scrollbar axis='diagonal'/>")), ScrollbarRules.AxisCode));

        [Test]
        public void A_horizontal_bar_needs_a_table()
            => Assert.IsTrue(Has(Walk("<ScrollList id='l'><Scrollbar axis='horizontal'/></ScrollList>"), ScrollbarRules.AxisCode));

        [Test]
        public void A_table_takes_one_bar_per_axis()
        {
            var both = Walk(Table(children: "<Scrollbar/><Scrollbar axis='horizontal'/>"));
            Assert.IsFalse(Has(both, ScrollbarRules.AxisCode));
            Assert.IsFalse(Has(both, ScrollbarRules.DuplicateCode));

            var twice = Walk(Table(children: "<Scrollbar axis='horizontal'/><Scrollbar axis='horizontal'/>"));
            Assert.AreEqual(1, Count(twice, ScrollbarRules.DuplicateCode));
        }

        // ── trigger sources ──

        [Test]
        public void A_bare_sort_block_needs_a_column_around_it()
            => Assert.IsTrue(Has(Walk("<Frame id='f'><Show on='sort-asc'><Frame/></Show></Frame>"),
                                 StateTriggerRules.NoColumnCode));

        [Test]
        public void A_sort_block_in_a_column_or_with_an_id_is_fine()
        {
            var issues = Walk(Table(columns: "<Column cell='level' width='40' sort='desc'><Show on='sort-desc'><Frame/></Show></Column>")
                              + "<Show on='sort-asc@l'><Frame/></Show>");
            Assert.IsFalse(Has(issues, StateTriggerRules.NoColumnCode));
        }

        [Test]
        public void State_blocks_in_a_column_have_their_source()
            => Assert.IsFalse(Has(Walk(Table(columns: "<Column cell='level' width='40'><Show on='state-hover'><Frame/></Show></Column>")),
                                  StateTriggerRules.NoSourceCode));
    }
}
