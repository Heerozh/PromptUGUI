using NUnit.Framework;
using PromptUGUI.Controls.Internal;

namespace PromptUGUI.Tests.EditMode.Controls
{
    /// <summary>
    /// <c>VirtualGridModel</c>（2026-11-30 scrolllist-grid-virtualization spec §5.1）：虚拟网格的几何 —— 格子等高，第 i 项在第
    /// ⌊i / C⌋ 行，行顶 = padTop + 行 × (h + g)，总高 = padding + R × h + (R − 1) × g；窗口按整行切、至少一行。纯数学。
    /// </summary>
    public class VirtualGridModelTests
    {
        // Four 80-tall columns, 4 apart, padding 4 on top and 6 below: row r spans [4 + 84r, 84 + 84r).
        private static VirtualGridModel Model(int count, int columns = 4)
        {
            var m = new VirtualGridModel();
            m.Reset(count);
            m.SetMetrics(columns, 80f, 4f, 4f, 6f);
            return m;
        }

        [Test]
        public void Offsets_are_the_tops_of_the_items_rows()
        {
            var m = Model(10);
            Assert.AreEqual(4f, m.OffsetOf(0), 1e-4);
            Assert.AreEqual(4f, m.OffsetOf(3), 1e-4, "the same row as item 0");
            Assert.AreEqual(88f, m.OffsetOf(4), 1e-4);
            Assert.AreEqual(172f, m.OffsetOf(9), 1e-4);
        }

        [Test]
        public void Total_is_padding_plus_rows_and_the_gaps_between_them()
        {
            Assert.AreEqual(4f + 6f + 3 * 80f + 2 * 4f, Model(10).Total, 1e-4, "10 items in 4 columns = 3 rows");
            Assert.AreEqual(4f + 6f + 3 * 80f + 2 * 4f, Model(9).Total, 1e-4, "a short last row is still a row");
            Assert.AreEqual(4f + 6f + 80f, Model(2).Total, 1e-4, "more columns than items: one row");
        }

        [Test]
        public void Total_matches_GridLayoutGroups_own_formula()
        {
            // GridLayoutGroup (FixedColumnCount): padding.vertical + (cell + spacing) · rows − spacing.
            foreach (var n in new[] { 1, 4, 5, 999, 1000 })
            {
                var rows = (n + 3) / 4;
                Assert.AreEqual(10f + 84f * rows - 4f, Model(n).Total, 1e-3, $"N = {n}");
            }
        }

        [Test]
        public void An_empty_model_is_just_its_padding()
        {
            var m = Model(0);
            Assert.AreEqual(10f, m.Total, 1e-4);
            Assert.IsFalse(m.TryWindow(0f, 100f, out _, out _));
            Assert.AreEqual(-1, m.IndexAt(50f));
        }

        [Test]
        public void The_window_is_cut_by_whole_rows()
        {
            var m = Model(100);
            Assert.IsTrue(m.TryWindow(100f, 300f, out var first, out var last));
            // Row 1 [88, 168) is the first whose bottom is below 100; row 3 [256, 336) the last whose top is above 300.
            Assert.AreEqual(4, first, "first item of row 1");
            Assert.AreEqual(15, last, "last item of row 3");
        }

        [Test]
        public void Touching_a_row_does_not_count()
        {
            var m = Model(100);
            // From row 1's bottom edge (168) to row 3's top edge (256): only row 2 [172, 252) is inside.
            m.TryWindow(168f, 256f, out var first, out var last);
            Assert.AreEqual(8, first);
            Assert.AreEqual(11, last);
        }

        [Test]
        public void A_short_last_row_ends_the_window_at_the_last_item()
        {
            var m = Model(9);
            m.TryWindow(0f, 1000f, out var first, out var last);
            Assert.AreEqual(0, first);
            Assert.AreEqual(8, last);
        }

        [Test]
        public void A_range_in_a_gap_or_outside_the_grid_still_gets_one_row()
        {
            var m = Model(100);
            m.TryWindow(85f, 87f, out var first, out var last);   // the gap between row 0 and row 1
            Assert.AreEqual(1, (last - first + 1) / 4, "one whole row");

            m.TryWindow(10000f, 10100f, out first, out last);   // past the end
            Assert.AreEqual(96, first, "the last row");
            Assert.AreEqual(99, last);

            m.TryWindow(-500f, -100f, out first, out last);   // before the start
            Assert.AreEqual(0, first, "the first row");
            Assert.AreEqual(3, last);
        }

        [Test]
        public void IndexAt_is_the_first_item_of_the_row_holding_y()
        {
            var m = Model(100);
            Assert.AreEqual(0, m.IndexAt(0f), "in the top padding: the first row");
            Assert.AreEqual(0, m.IndexAt(87.9f), "row 0 holds its gap");
            Assert.AreEqual(4, m.IndexAt(88f));
            Assert.AreEqual(96, m.IndexAt(1e6f), "past the end: the last row");
            Assert.AreEqual(0, m.IndexAt(-5f));
        }

        [Test]
        public void New_metrics_move_every_row()
        {
            var m = Model(100);
            m.SetMetrics(6, 70f, 2f, 4f, 6f);
            Assert.AreEqual(17, m.RowCount, "100 items in 6 columns");
            Assert.AreEqual(4f + 2 * 72f, m.OffsetOf(12), 1e-4, "item 12 is in row 2 now");
            Assert.AreEqual(4f + 6f + 17 * 70f + 16 * 2f, m.Total, 1e-3);
            Assert.AreEqual(72f, m.Pitch, 1e-4);
        }

        [Test]
        public void Remap_only_changes_the_count()
        {
            var m = Model(100);
            m.Remap(37);
            Assert.AreEqual(37, m.Count);
            Assert.AreEqual(10, m.RowCount);
        }

        [Test]
        public void A_zero_pitch_does_not_hang_and_stays_in_range()
        {
            var m = new VirtualGridModel();
            m.Reset(50);
            m.SetMetrics(4, 0f, 0f, 0f, 0f);
            Assert.IsTrue(m.TryWindow(0f, 100f, out var first, out var last));
            Assert.That(first, Is.InRange(0, 49));
            Assert.That(last, Is.InRange(first, 49));
            Assert.That(m.IndexAt(10f), Is.InRange(0, 49));
        }
    }
}
