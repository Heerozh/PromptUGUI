using NUnit.Framework;
using PromptUGUI.Controls.Internal;
using Col = PromptUGUI.Controls.Internal.TableLayoutModel.ColumnInput;

namespace PromptUGUI.Tests.EditMode.Controls
{
    /// <summary>
    /// The column geometry of a table (spec 2026-12-09-scrolllist-table §5.1): frozen columns from the row's left edge,
    /// the others from the scrolled strip's left edge; extra width to the columns that grow; never a shrink.
    /// </summary>
    public class TableLayoutModelTests
    {
        private static TableLayoutModel Solve(int frozen, float available, params Col[] columns)
        {
            var model = new TableLayoutModel();
            model.Solve(columns, frozen, available);
            return model;
        }

        [Test]
        public void Frozen_columns_start_at_the_row_and_the_others_at_the_strip()
        {
            var m = Solve(1, 400f, new Col(80f), new Col(40f), new Col(60f));
            Assert.IsTrue(m.Places[0].Frozen);
            Assert.AreEqual(0f, m.Places[0].X);
            Assert.AreEqual(80f, m.Places[0].Width);
            Assert.IsFalse(m.Places[1].Frozen);
            Assert.AreEqual(0f, m.Places[1].X);
            Assert.AreEqual(40f, m.Places[2].X);
            Assert.AreEqual(80f, m.FrozenWidth);
            Assert.AreEqual(100f, m.ScrollWidth);
        }

        [Test]
        public void Without_a_growing_column_the_extra_width_stays_empty()
        {
            var m = Solve(1, 400f, new Col(80f), new Col(40f), new Col(60f));
            Assert.AreEqual(80f, m.Places[0].Width);
            Assert.AreEqual(40f, m.Places[1].Width);
            Assert.AreEqual(60f, m.Places[2].Width);
            Assert.AreEqual(320f, m.ScrollViewWidth);
            Assert.AreEqual(0f, m.MaxOffset);
        }

        [Test]
        public void The_extra_width_goes_to_the_growing_columns_in_proportion()
        {
            // 400 − (80 + 40 + 60) = 220 → 55 to the first, 165 to the third.
            var m = Solve(1, 400f, new Col(80f, grow: 1f), new Col(40f), new Col(60f, grow: 3f));
            Assert.AreEqual(135f, m.Places[0].Width, 0.001f);
            Assert.AreEqual(40f, m.Places[1].Width, 0.001f);
            Assert.AreEqual(225f, m.Places[2].Width, 0.001f);
            Assert.AreEqual(135f, m.FrozenWidth, 0.001f);
            Assert.AreEqual(40f, m.Places[2].X, 0.001f);
            Assert.AreEqual(265f, m.ScrollWidth, 0.001f);
            Assert.AreEqual(0f, m.MaxOffset, 0.001f);
        }

        [Test]
        public void A_narrow_row_does_not_shrink_the_columns_it_scrolls_them()
        {
            var m = Solve(1, 150f, new Col(80f, grow: 1f), new Col(40f), new Col(60f));
            Assert.AreEqual(80f, m.Places[0].Width);
            Assert.AreEqual(70f, m.ScrollViewWidth);
            Assert.AreEqual(30f, m.MaxOffset);   // 100 of scrolled columns in 70
        }

        [Test]
        public void No_frozen_column_scrolls_everything()
        {
            var m = Solve(0, 100f, new Col(80f), new Col(40f));
            Assert.AreEqual(0f, m.FrozenWidth);
            Assert.IsFalse(m.Places[0].Frozen);
            Assert.AreEqual(0f, m.Places[0].X);
            Assert.AreEqual(80f, m.Places[1].X);
            Assert.AreEqual(120f, m.ScrollWidth);
            Assert.AreEqual(20f, m.MaxOffset);
        }

        [Test]
        public void All_columns_frozen_leaves_nothing_to_scroll()
        {
            var m = Solve(2, 100f, new Col(80f), new Col(40f));
            Assert.AreEqual(120f, m.FrozenWidth);
            Assert.AreEqual(0f, m.ScrollWidth);
            Assert.AreEqual(0f, m.MaxOffset);
        }

        [Test]
        public void More_frozen_than_columns_is_clamped()
        {
            var m = Solve(5, 300f, new Col(80f), new Col(40f));
            Assert.AreEqual(2, m.Frozen);
            Assert.IsTrue(m.Places[1].Frozen);
            Assert.AreEqual(80f, m.Places[1].X);
        }

        [Test]
        public void A_hidden_column_takes_no_width_and_no_share_of_the_extra()
        {
            var m = Solve(1, 300f, new Col(80f), new Col(40f, grow: 1f, hidden: true), new Col(60f, grow: 1f));
            Assert.AreEqual(0f, m.Places[1].Width);
            Assert.AreEqual(0f, m.Places[1].X);
            // 300 − (80 + 60) = 160, all to the visible growing column.
            Assert.AreEqual(220f, m.Places[2].Width, 0.001f);
            Assert.AreEqual(0f, m.Places[2].X);
        }

        [Test]
        public void A_hidden_column_still_counts_towards_frozen()
        {
            var m = Solve(2, 300f, new Col(80f), new Col(40f, hidden: true), new Col(60f));
            Assert.IsTrue(m.Places[1].Frozen);
            Assert.AreEqual(80f, m.FrozenWidth);
            Assert.IsFalse(m.Places[2].Frozen);
        }

        [Test]
        public void Frozen_columns_wider_than_the_row_leave_the_strip_no_room()
        {
            var m = Solve(1, 60f, new Col(80f), new Col(40f));
            Assert.AreEqual(0f, m.ScrollViewWidth);
            Assert.AreEqual(40f, m.MaxOffset);
        }

        [Test]
        public void No_columns_is_an_empty_table()
        {
            var m = Solve(1, 100f);
            Assert.AreEqual(0, m.Places.Count);
            Assert.AreEqual(0, m.Frozen);
            Assert.AreEqual(0f, m.FrozenWidth);
            Assert.AreEqual(0f, m.ScrollWidth);
        }

        [Test]
        public void Solving_again_replaces_the_previous_answer()
        {
            var m = new TableLayoutModel();
            m.Solve(new[] { new Col(80f), new Col(40f) }, 1, 300f);
            m.Solve(new[] { new Col(50f) }, 0, 300f);
            Assert.AreEqual(1, m.Places.Count);
            Assert.AreEqual(0f, m.FrozenWidth);
            Assert.AreEqual(50f, m.ScrollWidth);
        }
    }
}
