using System.Collections.Generic;
using NUnit.Framework;
using PromptUGUI.Controls.Internal;
using UnityEngine;
using UnityEngine.UI;

namespace PromptUGUI.Tests.EditMode.Controls
{
    /// <summary>
    /// <c>WindowedGridLayoutGroup</c>（2026-11-30 scrolllist-grid-virtualization spec §5.3）：未窗口化时就是 GridLayoutGroup；窗口化时
    /// Content 高 = 整个网格（按 ItemCount 算），第 k 个子节点（兄弟序）放在第 FirstIndex + k 项的格位上，隐藏 / 出流的子节点
    /// 留着格位，换列数后立刻按新列数放。裸 RectTransform 搭，不经 ScrollList。
    /// </summary>
    public class WindowedGridLayoutGroupTests
    {
        private readonly List<GameObject> _objects = new();

        [TearDown]
        public void TearDown()
        {
            foreach (var go in _objects)
                if (go != null) Object.DestroyImmediate(go);
            _objects.Clear();
        }

        // 4 columns of 60x80, spacing 4, padding 4 all round — cell (col, row) starts at (4 + 64·col, 4 + 84·row).
        private (RectTransform content, WindowedGridLayoutGroup group) Build(int children)
        {
            var canvas = new GameObject("Canvas", typeof(RectTransform), typeof(Canvas));
            _objects.Add(canvas);
            var root = new GameObject("Root", typeof(RectTransform)).GetComponent<RectTransform>();
            root.SetParent(canvas.transform, false);
            root.sizeDelta = new Vector2(270f, 360f);
            var content = new GameObject("Content", typeof(RectTransform)).GetComponent<RectTransform>();
            content.SetParent(root, false);
            content.anchorMin = new Vector2(0f, 1f);
            content.anchorMax = new Vector2(1f, 1f);
            content.pivot = new Vector2(0.5f, 1f);
            content.sizeDelta = Vector2.zero;
            var group = content.gameObject.AddComponent<WindowedGridLayoutGroup>();
            group.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
            group.constraintCount = 4;
            group.startCorner = GridLayoutGroup.Corner.UpperLeft;
            group.startAxis = GridLayoutGroup.Axis.Horizontal;
            group.childAlignment = TextAnchor.UpperLeft;
            group.cellSize = new Vector2(60f, 80f);
            group.spacing = new Vector2(4f, 4f);
            group.padding = new RectOffset(4, 4, 4, 4);
            content.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            for (var i = 0; i < children; i++)
                new GameObject($"Cell{i}", typeof(RectTransform)).transform.SetParent(content, false);
            return (content, group);
        }

        private static RectTransform Child(RectTransform content, int i) => (RectTransform)content.GetChild(i);

        private static float Left(RectTransform rt) => rt.anchoredPosition.x - rt.rect.width * rt.pivot.x;

        private static float Top(RectTransform rt) => -rt.anchoredPosition.y - rt.rect.height * (1f - rt.pivot.y);

        private static void AssertCell(RectTransform content, int child, int col, int row, string why = null)
        {
            var rt = Child(content, child);
            Assert.AreEqual(4f + 64f * col, Left(rt), 0.01f, $"child {child} column {col} {why}");
            Assert.AreEqual(4f + 84f * row, Top(rt), 0.01f, $"child {child} row {row} {why}");
            Assert.AreEqual(new Vector2(60f, 80f), rt.rect.size, $"child {child} is cellSize {why}");
        }

        [Test]
        public void Without_a_window_it_lays_out_like_a_GridLayoutGroup()
        {
            var (content, _) = Build(6);
            LayoutRebuilder.ForceRebuildLayoutImmediate(content);
            AssertCell(content, 0, 0, 0);
            AssertCell(content, 5, 1, 1);
            Assert.AreEqual(8f + 2 * 80f + 4f, content.rect.height, 0.01f, "two rows");
        }

        [Test]
        public void A_window_places_child_k_at_item_FirstIndex_plus_k()
        {
            var (content, group) = Build(8);
            group.SetWindow(40, 1000);
            LayoutRebuilder.ForceRebuildLayoutImmediate(content);
            AssertCell(content, 0, 0, 10, "(item 40)");
            AssertCell(content, 5, 1, 11, "(item 45)");
            Assert.AreEqual(8f + 250 * 80f + 249 * 4f, content.rect.height, 0.01f, "Content is the whole 1000-item grid");
        }

        [Test]
        public void A_hidden_child_keeps_its_cell_and_the_rest_stay_put()
        {
            var (content, group) = Build(8);
            Child(content, 2).gameObject.SetActive(false);
            group.SetWindow(0, 8);
            LayoutRebuilder.ForceRebuildLayoutImmediate(content);
            AssertCell(content, 3, 3, 0, "after a hidden cell");
            AssertCell(content, 4, 0, 1);
        }

        [Test]
        public void A_child_out_of_the_flow_keeps_its_cell_too()
        {
            var (content, group) = Build(8);
            Child(content, 2).gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
            group.SetWindow(0, 8);
            LayoutRebuilder.ForceRebuildLayoutImmediate(content);
            AssertCell(content, 3, 3, 0, "after a cell out of the flow");
        }

        [Test]
        public void A_new_column_count_places_the_window_on_the_new_grid_at_once()
        {
            var (content, group) = Build(8);
            group.SetWindow(40, 1000);
            LayoutRebuilder.ForceRebuildLayoutImmediate(content);

            group.constraintCount = 6;
            LayoutRebuilder.ForceRebuildLayoutImmediate(content);
            AssertCell(content, 0, 4, 6, "(item 40 in 6 columns)");
            AssertCell(content, 2, 0, 7, "(item 42)");
            Assert.AreEqual(8f + 167 * 80f + 166 * 4f, content.rect.height, 0.01f, "1000 items in 6 columns");
        }

        [Test]
        public void ClearWindow_goes_back_to_the_plain_grid()
        {
            var (content, group) = Build(6);
            group.SetWindow(40, 1000);
            LayoutRebuilder.ForceRebuildLayoutImmediate(content);
            group.ClearWindow();
            LayoutRebuilder.ForceRebuildLayoutImmediate(content);
            AssertCell(content, 5, 1, 1);
            Assert.AreEqual(8f + 2 * 80f + 4f, content.rect.height, 0.01f);
        }

        [Test]
        public void An_empty_window_is_just_the_padding()
        {
            var (content, group) = Build(0);
            group.SetWindow(0, 0);
            LayoutRebuilder.ForceRebuildLayoutImmediate(content);
            Assert.AreEqual(8f, content.rect.height, 0.01f);
        }
    }
}
