using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using PromptUGUI.Application;
using PromptUGUI.Controls;
using PromptUGUI.Parser;
using R3;
using UnityEngine;
using UnityEngine.TestTools;

namespace PromptUGUI.Tests.EditMode.Controls
{
    /// <summary>
    /// <c>itemTemplate</c> lists several templates and <c>BindItems</c> picks one per item (spec
    /// 2026-12-16-virtual-list-rows §3.1): a row is only ever handed to an item of the template it was built from.
    /// </summary>
    public class ScrollListRowTemplatesTests
    {
        [SetUp] public void SetUp() => UI.ResetForTests();
        [TearDown] public void TearDown() => UI.ResetForTests();

        // Each template's root id is the template's name in lower case: a row says which template it came from.
        private const string Templates =
            "<Template name='Head'><Frame id='head' height='20'/></Template>"
            + "<Template name='Card'><Frame id='card' height='60'/></Template>"
            + "<Template name='Line'><Frame id='line' height='30'/></Template>";

        private static ScrollList Open(string attrs = "virtualize='true'", string itemTemplate = "Head Card Line",
                                       string children = "", string extra = "")
        {
            var xml = "<?xml version='1.0' encoding='utf-8'?>\n<PromptUGUI version='1'>" + Templates
                    + "<Screen name='S'><Frame anchor='top-left' width='400' height='600'>"
                    + $"<ScrollList id='sl' width='150' height='200' itemTemplate='{itemTemplate}' {extra} spacing='2' {attrs}>"
                    + children + "</ScrollList></Frame></Screen></PromptUGUI>";
            UI.LoadDocument("test", xml);
            var screen = UI.Open("S");
            Canvas.ForceUpdateCanvases();
            return screen.Get<ScrollList>("sl");
        }

        private static RectTransform ContentOf(ScrollList sl) =>
            (RectTransform)sl.GameObject.transform.Find("Viewport/Content");

        private static void ScrollTo(ScrollList sl, float s)
        {
            var content = ContentOf(sl);
            content.anchoredPosition = new Vector2(content.anchoredPosition.x, s);
            sl.RefreshWindow();
        }

        private static string RootIdOf(string kind) => (kind ?? "Head").ToLowerInvariant();

        /// <summary>A head, then a run of cards and lines, repeating unevenly: a window always holds several templates.</summary>
        private static (string Kind, int Id)[] Mixed(int count)
        {
            var items = new (string, int)[count];
            for (var i = 0; i < count; i++) items[i] = (i % 7 == 0 ? "Head" : i % 3 == 0 ? "Line" : "Card", i);
            return items;
        }

        private sealed class Feed
        {
            public readonly Subject<IReadOnlyList<(string Kind, int Id)>> Subject = new();
            public readonly List<string> Mismatches = new();
            public readonly HashSet<IControl> Rows = new();
            public int Binds;

            public Feed(ScrollList list, bool keyed = true)
            {
                if (keyed)
                    list.BindItems(Subject, it => it.Kind, (IControl row, (string Kind, int Id) it) => Bind(row, it), it => it.Id);
                else
                    list.BindItems(Subject, it => it.Kind, (IControl row, (string Kind, int Id) it) => Bind(row, it));
            }

            private void Bind(IControl row, (string Kind, int Id) it)
            {
                Binds++;
                Rows.Add(row);
                if (row.Id != RootIdOf(it.Kind)) Mismatches.Add($"item {it.Id} ({it.Kind}) was bound onto a '{row.Id}' row");
            }

            public void Push(params (string Kind, int Id)[] items) => Subject.OnNext(items);
        }

        // ───── a virtual column ─────

        [Test]
        public void Each_row_is_an_instance_of_the_template_its_item_asks_for()
        {
            var list = Open();
            var feed = new Feed(list);

            feed.Push(Mixed(200));

            Assert.Greater(feed.Binds, 0);
            CollectionAssert.IsEmpty(feed.Mismatches);
        }

        [Test]
        public void Scrolling_hands_a_row_only_to_an_item_of_its_template()
        {
            var list = Open();
            var feed = new Feed(list);
            feed.Push(Mixed(300));

            for (var s = 0f; s < 4000f; s += 37f) ScrollTo(list, s);
            for (var s = 4000f; s > 0f; s -= 53f) ScrollTo(list, s);

            Assert.Greater(feed.Binds, 3 * feed.Rows.Count, "guard: the window really moved, and rows were handed on");
            CollectionAssert.IsEmpty(feed.Mismatches);
            Assert.LessOrEqual(feed.Rows.Count, 3 * (list.SlotCount + 3), "rows are reused within their template");
        }

        [Test]
        public void An_unlisted_template_rejects_the_push_and_the_list_keeps_the_last_one()
        {
            var list = Open();
            var feed = new Feed(list);
            feed.Push(("Head", 0), ("Card", 1));
            var rows = list.Slots.ToArray();

            LogAssert.Expect(LogType.Exception, new Regex("does not list"));
            feed.Push(("Head", 0), ("Nope", 1));

            Assert.AreEqual(2, list.ItemCount);
            CollectionAssert.AreEqual(rows, list.Slots);
        }

        [Test]
        public void Null_asks_for_the_first_template()
        {
            var list = Open();
            var feed = new Feed(list);

            feed.Push((null, 0), ("Card", 1));

            CollectionAssert.IsEmpty(feed.Mismatches);
            Assert.AreEqual("head", list.Slots[0].Id);
        }

        [Test]
        public void Without_a_selector_every_item_uses_the_first_template()
        {
            var list = Open();
            var ids = new List<string>();

            list.BindItems(Observable.Return<IReadOnlyList<int>>(new[] { 0, 1, 2 }), (IControl row, int _) => ids.Add(row.Id));

            Assert.GreaterOrEqual(ids.Count, 3);
            CollectionAssert.AreEquivalent(new[] { "head" }, ids.Distinct());
        }

        [Test]
        public void A_keyed_item_that_changes_template_gets_a_row_of_the_new_one()
        {
            var list = Open();
            var feed = new Feed(list);
            feed.Push(("Head", 0), ("Card", 1));
            var headRow = list.Slots[0];
            var cardRow = list.Slots[1];

            feed.Push(("Card", 0), ("Card", 1));

            CollectionAssert.IsEmpty(feed.Mismatches);
            Assert.AreSame(cardRow, list.Slots[1], "the item that kept its template keeps its row");
            Assert.AreNotSame(headRow, list.Slots[0]);
            Assert.AreEqual("card", list.Slots[0].Id);
            Assert.AreEqual(2, ContentOf(list).childCount, "the head row left the window");
        }

        [Test]
        public void A_variant_that_drops_a_template_falls_back_to_the_first_and_warns()
        {
            var list = Open(itemTemplate: "Head Card", extra: "itemTemplate.portrait='Card'");
            var feed = new Feed(list);
            feed.Push(("Head", 0), ("Card", 1));

            LogAssert.Expect(LogType.Warning, new Regex("does not list"));
            UI.Variants.Set("portrait", true);
            list.RefreshWindow();

            Assert.AreEqual("card", list.Slots[0].Id, "the head item is shown with the first template left");
            Assert.AreEqual("card", list.Slots[1].Id);
        }

        // ───── a virtual grid, a plain list ─────

        [Test]
        public void A_virtual_grid_builds_its_cells_per_template()
        {
            var list = Open(attrs: "virtualize='true' columns='2' cellSize='60x40'");
            var feed = new Feed(list);
            feed.Push(Mixed(200));

            for (var s = 0f; s < 2000f; s += 41f) ScrollTo(list, s);

            Assert.Greater(feed.Binds, 100, "guard: the window really moved");
            CollectionAssert.IsEmpty(feed.Mismatches);
        }

        [Test]
        public void A_plain_list_reuses_a_row_only_for_its_template()
        {
            var list = Open(attrs: "");
            var feed = new Feed(list, keyed: false);
            feed.Push(("Head", 0), ("Card", 1));
            var first = list.Slots[0];
            var second = list.Slots[1];

            feed.Push(("Card", 0), ("Card", 1));

            CollectionAssert.IsEmpty(feed.Mismatches);
            Assert.AreSame(second, list.Slots[1]);
            Assert.AreNotSame(first, list.Slots[0]);
            Assert.AreEqual(2, ContentOf(list).childCount);
        }

        // ───── errors ─────

        [Test]
        public void A_template_listed_twice_is_an_error()
        {
            var ex = Assert.Throws<ParseException>(() => Open(itemTemplate: "Head Card Head"));
            StringAssert.Contains("Head", ex.Message);
        }

        [Test]
        public void A_table_takes_one_template()
        {
            var ex = Assert.Throws<ParseException>(() => Open(itemTemplate: "Head Card",
                children: "<Column id='c' cell='x' width='60'>X</Column>"));
            StringAssert.Contains("one", ex.Message);
        }
    }
}
