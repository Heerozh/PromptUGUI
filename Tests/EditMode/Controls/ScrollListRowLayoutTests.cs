using System.Collections.Generic;
using NUnit.Framework;
using PromptUGUI.Application;
using PromptUGUI.Controls;
using R3;
using UnityEngine;
using UnityEngine.UI;
using Text = PromptUGUI.Controls.Text;

namespace PromptUGUI.Tests.EditMode.Controls
{
    /// <summary>
    /// In a virtual list each row is its own layout root and the list places the rows itself (spec
    /// 2026-12-16-virtual-list-rows §3.2): a sync lays out only the rows it has just bound; a change inside a row lays out
    /// that row, and the rows after it follow in the same canvas update.
    /// </summary>
    public class ScrollListRowLayoutTests
    {
        [SetUp]
        public void SetUp()
        {
            UI.ResetForTests();
            _bound.Clear();
        }
        [TearDown] public void TearDown() => UI.ResetForTests();

        // A row whose height follows its text.
        private const string WrapTemplate =
            "<Template name='Wrap'><HStack width='stretch'><Text id='label' width='stretch' wrap='true' fontSize='20'/></HStack></Template>";

        private const string CellTemplate =
            "<Template name='Cell'><VStack><Text id='label' fontSize='14'/></VStack></Template>";

        /// <summary>Counts the layout passes that reach the row it sits on; changes nothing about the layout.</summary>
        private sealed class LayoutProbe : MonoBehaviour, ILayoutElement
        {
            public int Passes;
            public void CalculateLayoutInputHorizontal() => Passes++;
            public void CalculateLayoutInputVertical() { }
            public float minWidth => -1f;
            public float preferredWidth => -1f;
            public float flexibleWidth => -1f;
            public float minHeight => -1f;
            public float preferredHeight => -1f;
            public float flexibleHeight => -1f;
#if UNITY_6000_7_OR_NEWER
            public float maxWidth => -1f;
            public float maxHeight => -1f;
#endif
            public int layoutPriority => -1;
        }

        private static ScrollList Open(string attrs, string template, string itemTemplate)
        {
            var xml = "<?xml version='1.0' encoding='utf-8'?>\n<PromptUGUI version='1'>" + template
                    + "<Screen name='S'><Frame anchor='top-left' width='400' height='600'>"
                    + $"<ScrollList id='sl' width='150' height='200' itemTemplate='{itemTemplate}' virtualize='true' {attrs}/>"
                    + "</Frame></Screen></PromptUGUI>";
            UI.LoadDocument("test", xml);
            var screen = UI.Open("S");
            Canvas.ForceUpdateCanvases();
            return screen.Get<ScrollList>("sl");
        }

        private static ScrollList OpenColumn() => Open("spacing='2' padding='4'", WrapTemplate, "Wrap");

        private static RectTransform ContentOf(ScrollList sl) =>
            (RectTransform)sl.GameObject.transform.Find("Viewport/Content");

        private static RectTransform HostOf(IControl c) => (c as Control)?.LayoutHost ?? c.RectTransform;

        private static float TopOf(IControl row)
        {
            var h = HostOf(row);
            return -h.anchoredPosition.y - h.rect.height * (1f - h.pivot.y);
        }

        private static float BottomOf(IControl row) => TopOf(row) + HostOf(row).rect.height;

        private static void ScrollTo(ScrollList sl, float s)
        {
            var content = ContentOf(sl);
            content.anchoredPosition = new Vector2(content.anchoredPosition.x, s);
            sl.RefreshWindow();
        }

        // The item each row was last bound to.
        private readonly Dictionary<IControl, string> _bound = new();

        private void Push(ScrollList list, int count)
        {
            var items = new string[count];
            for (var i = 0; i < count; i++) items[i] = "item " + i;
            list.BindItems(Observable.Return<IReadOnlyList<string>>(items), (IControl row, string s) =>
            {
                _bound[row] = s;
                row.Get<Text>("label").TextValue = s;
            });
        }

        /// <summary>The rows that show the same item as in <paramref name="before"/>.</summary>
        private List<IControl> KeptRows(ScrollList list, Dictionary<IControl, string> before)
        {
            var kept = new List<IControl>();
            foreach (var row in list.Slots)
                if (before.TryGetValue(row, out var item) && _bound[row] == item) kept.Add(row);
            return kept;
        }

        private static Dictionary<IControl, LayoutProbe> ProbeRows(ScrollList list)
        {
            var probes = new Dictionary<IControl, LayoutProbe>();
            foreach (var row in list.Slots) probes[row] = HostOf(row).gameObject.AddComponent<LayoutProbe>();
            Canvas.ForceUpdateCanvases();   // whatever adding them queued
            foreach (var p in probes.Values) p.Passes = 0;
            return probes;
        }

        [Test]
        public void After_a_push_the_content_group_and_fitter_are_off_and_the_rows_still_line_up()
        {
            var list = OpenColumn();
            Push(list, 100);
            Canvas.ForceUpdateCanvases();

            var content = ContentOf(list);
            Assert.IsFalse(content.GetComponent<VerticalLayoutGroup>().enabled, "rows are their own layout roots");
            Assert.IsFalse(content.GetComponent<ContentSizeFitter>().enabled);
            var rows = list.Slots;
            Assert.Greater(rows.Count, 2);
            for (var k = 1; k < rows.Count; k++)
                Assert.AreEqual(BottomOf(rows[k - 1]) + 2f, TopOf(rows[k]), 0.5f, $"row {k} follows row {k - 1}");
            Assert.Greater(content.rect.height, 100f * 20f, "Content still spans the whole list");
        }

        [Test]
        public void A_scroll_step_lays_out_only_the_rows_that_enter()
        {
            var list = OpenColumn();
            Push(list, 100);
            Canvas.ForceUpdateCanvases();
            var probes = ProbeRows(list);
            var before = new Dictionary<IControl, string>(_bound);

            ScrollTo(list, 120f);
            Canvas.ForceUpdateCanvases();

            var kept = KeptRows(list, before);
            Assert.Greater(kept.Count, 0, "guard: some rows kept their items");
            Assert.Less(kept.Count, list.Slots.Count, "guard: some rows entered");
            foreach (var row in kept)
                Assert.AreEqual(0, probes[row].Passes, $"'{_bound[row]}' kept its item: it is moved, not laid out again");
        }

        [Test]
        public void A_row_that_grows_from_outside_pushes_the_rows_after_it_in_the_same_canvas_update()
        {
            var list = OpenColumn();
            Push(list, 100);
            Canvas.ForceUpdateCanvases();
            var rows = list.Slots;
            var oldHeight = HostOf(rows[0]).rect.height;

            rows[0].Get<Text>("label").TextValue = "a much longer label that wraps onto several lines in a narrow list";
            Canvas.ForceUpdateCanvases();

            Assert.Greater(HostOf(rows[0]).rect.height, oldHeight + 10f, "the row took its new height");
            Assert.AreEqual(BottomOf(rows[0]) + 2f, TopOf(rows[1]), 0.5f, "the next row moved down with it");
        }

        [Test]
        public void A_row_hidden_from_outside_closes_its_gap_in_the_same_canvas_update()
        {
            var list = OpenColumn();
            Push(list, 100);
            Canvas.ForceUpdateCanvases();
            var rows = new List<IControl>(list.Slots);

            rows[1].Hidden = true;
            Canvas.ForceUpdateCanvases();

            Assert.AreEqual(BottomOf(rows[0]) + 2f, TopOf(rows[2]), 0.5f);
        }

        [Test]
        public void A_grid_scroll_step_lays_out_only_the_cells_that_enter()
        {
            var list = Open("columns='3' cellSize='40x30' spacing='2'", CellTemplate, "Cell");
            Push(list, 300);
            Canvas.ForceUpdateCanvases();
            Assert.IsFalse(ContentOf(list).GetComponent<GridLayoutGroup>().enabled);
            var probes = ProbeRows(list);
            var before = new Dictionary<IControl, string>(_bound);

            ScrollTo(list, 64f);
            Canvas.ForceUpdateCanvases();

            var kept = KeptRows(list, before);
            Assert.Greater(kept.Count, 0, "guard: some cells kept their items");
            Assert.Less(kept.Count, list.Slots.Count, "guard: some cells entered");
            foreach (var cell in kept)
                Assert.AreEqual(0, probes[cell].Passes, $"'{_bound[cell]}' kept its item: it is moved, not laid out again");
        }
    }
}
