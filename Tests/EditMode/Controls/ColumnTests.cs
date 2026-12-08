using System.Collections.Generic;
using System.Text.RegularExpressions;
using NUnit.Framework;
using PromptUGUI.Application;
using PromptUGUI.Controls;
using PromptUGUI.Controls.Internal;
using R3;
using TMPro;
using UnityEngine;
using UnityEngine.TestTools;
using UnityImage = UnityEngine.UI.Image;

namespace PromptUGUI.Tests.EditMode.Controls
{
    /// <summary>
    /// The header cell of a table column (spec 2026-12-09-scrolllist-table §4.1 / §5.10), on its own: its declaration
    /// (cell, width, grow, sort, align), its label and default caret, and the Tab-like Selected that marks the sorting column.
    /// The table that lays columns out is covered in <c>ScrollListTableTests</c>.
    /// </summary>
    public class ColumnTests
    {
        [SetUp] public void SetUp() { UI.ResetForTests(); StateTintReactor.TestForceInstant = true; }
        [TearDown] public void TearDown() { UI.ResetForTests(); StateTintReactor.TestForceInstant = false; }

        private int _screens;

        // A fresh screen per call: a test may open several.
        private Column Open(string attrs, string body = "Score")
        {
            var name = "S" + ++_screens;
            var xml = $"<?xml version='1.0' encoding='utf-8'?>\n<PromptUGUI version='1'><Screen name='{name}'>"
                    + "<Frame id='box' anchor='top-left' width='300' height='40'>"
                    + $"<Column id='c' cell='score' width='88' {attrs}>{body}</Column>"
                    + "</Frame></Screen></PromptUGUI>";
            UI.LoadDocument(name, xml);
            var screen = UI.Open(name);
            Canvas.ForceUpdateCanvases();
            return screen.Get<Column>("box/c");
        }

        private static Color Hex(string h)
        {
            ColorUtility.TryParseHtmlString(h, out var c);
            return c;
        }

        [Test]
        public void Text_content_is_the_label_and_align_places_it()
        {
            var left = Open("");
            Assert.AreEqual("Score", left.LabelText.text);
            Assert.AreEqual(TextAlignmentOptions.Left, left.LabelText.alignment, "left by default");

            var right = Open("align='right'");
            Assert.AreEqual(TextAlignmentOptions.Right, right.LabelText.alignment);
        }

        [Test]
        public void Cell_width_and_grow_are_read_as_declared()
        {
            var c = Open("grow='2'");
            Assert.AreEqual("score", c.Cell);
            Assert.AreEqual(88f, c.DeclaredWidth);
            Assert.AreEqual(2f, c.Grow);
        }

        [Test]
        public void Sort_is_none_asc_or_desc()
        {
            Assert.IsNull(Open("").SortFirst);
            Assert.AreEqual(SortDirection.Ascending, Open("sort='asc'").SortFirst);
            Assert.AreEqual(SortDirection.Descending, Open("sort='desc'").SortFirst);
            LogAssert.Expect(LogType.Warning, new Regex("sort='up'"));
            Assert.IsNull(Open("sort='up'").SortFirst);
        }

        [Test]
        public void A_sorting_column_shows_its_caret_only_while_it_sorts()
        {
            var c = Open("sort='desc'");
            Assert.IsNotNull(c.CaretImage);
            Assert.IsFalse(c.CaretImage.gameObject.activeSelf, "not sorting yet");

            c.SetSortState(true, SortDirection.Descending);
            Assert.IsTrue(c.CaretImage.gameObject.activeSelf);
            Assert.AreEqual(0f, c.CaretImage.rectTransform.localEulerAngles.z, 0.01f, "descending: the stock caret, down");

            c.SetSortState(true, SortDirection.Ascending);
            Assert.AreEqual(180f, c.CaretImage.rectTransform.localEulerAngles.z, 0.01f, "ascending: turned over");

            c.SetSortState(false, SortDirection.Ascending);
            Assert.IsFalse(c.CaretImage.gameObject.activeSelf);
        }

        [Test]
        public void A_column_that_does_not_sort_has_no_caret()
        {
            Assert.IsNull(Open("").CaretImage);
        }

        [Test]
        public void The_label_keeps_the_carets_room_whether_or_not_it_sorts()
        {
            var c = Open("sort='desc'");
            var before = c.LabelText.rectTransform.offsetMax.x;
            Assert.Less(before, 0f, "room on the right for the caret");
            c.SetSortState(true, SortDirection.Descending);
            Assert.AreEqual(before, c.LabelText.rectTransform.offsetMax.x, 0.001f, "the text does not move");

            var plain = Open("");
            Assert.Greater(plain.LabelText.rectTransform.offsetMax.x, before, "a column that never sorts keeps no room");
        }

        [Test]
        public void Sorting_reads_as_Selected_at_rest()
        {
            var c = Open("sort='desc'");
            var states = new List<InteractState>();
            using var sub = c.OnState.Subscribe(states.Add);
            c.SetSortState(true, SortDirection.Descending);
            Assert.AreEqual(InteractState.Selected, states[states.Count - 1]);
            Assert.IsTrue(c.IsSorted);
            c.SetSortState(false, SortDirection.Descending);
            Assert.AreEqual(InteractState.Normal, states[states.Count - 1]);
        }

        [Test]
        public void SelectedColor_marks_the_sorting_column()
        {
            var c = Open("sort='desc' color='#202020' selectedColor='#076DD7'");
            var bg = c.GameObject.GetComponent<UnityImage>();
            Assert.AreEqual(Hex("#202020").r, bg.color.r, 0.001f);
            c.SetSortState(true, SortDirection.Descending);
            Assert.AreEqual(Hex("#076DD7").b, bg.color.b, 0.001f);
            c.SetSortState(false, SortDirection.Descending);
            Assert.AreEqual(Hex("#202020").b, bg.color.b, 0.001f);
        }

        [Test]
        public void A_click_is_reported_unless_the_column_is_not_interactable()
        {
            var c = Open("sort='desc'");
            var clicks = 0;
            using var sub = c.OnClick.Subscribe(_ => clicks++);
            c.SimulateClick();
            Assert.AreEqual(1, clicks);
            c.Interactable = false;
            c.SimulateClick();
            Assert.AreEqual(1, clicks);
        }
    }
}
