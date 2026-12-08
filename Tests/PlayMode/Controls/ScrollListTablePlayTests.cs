using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using PromptUGUI.Application;
using PromptUGUI.Controls;
using PromptUGUI.Controls.Internal;
using R3;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.TestTools;
using Text = PromptUGUI.Controls.Text;

namespace PromptUGUI.Tests.PlayMode.Controls
{
    /// <summary>
    /// A table in Play mode (spec 2026-12-09-scrolllist-table §8): the horizontal axis has uGUI's own inertia and
    /// elasticity, the rows that enter the window while the list flings carry the header's offset in every frame, and a
    /// drag keeps to the axis it started along. <c>LateUpdate</c> — where both ScrollRects move — only runs in Play mode.
    /// </summary>
    public class ScrollListTablePlayTests
    {
        [SetUp] public void SetUp() => UI.ResetForTests();
        [TearDown] public void TearDown() => UI.ResetForTests();

        // Frozen A (60) | B C D (100 each): 300 of scrolled columns in 140 of view — 160 to scroll sideways.
        private const string Doc =
            "<?xml version='1.0' encoding='utf-8'?>\n<PromptUGUI version='1'>"
            + "<Template name='Row'><Frame width='stretch' height='30'>"
            + "<Text id='a' anchor='stretch'>a</Text><Text id='b' anchor='stretch'>b</Text>"
            + "<Text id='c' anchor='stretch'>c</Text><Text id='d' anchor='stretch'>d</Text>"
            + "</Frame></Template>"
            + "<Screen name='S'><Frame id='box' anchor='top-left' width='400' height='600'>"
            + "<ScrollList id='sl' anchor='top-left' width='200' height='230' itemTemplate='Row' virtualize='true'"
            + " headerHeight='30' frozenColumns='1'>"
            + "<Column cell='a' width='60'>A</Column><Column cell='b' width='100'>B</Column>"
            + "<Column cell='c' width='100'>C</Column><Column cell='d' width='100'>D</Column>"
            + "<Scrollbar overlay='true'/><Scrollbar axis='horizontal' overlay='true'/>"
            + "</ScrollList></Frame></Screen></PromptUGUI>";

        private static ScrollList Open(int rows)
        {
            UI.LoadDocument("t", Doc);
            var list = UI.Open("S").Get<ScrollList>("sl");
            IReadOnlyList<string> items = Enumerable.Range(0, rows).Select(i => "r" + i).ToArray();
            list.BindItems(Observable.Return(items), (IControl row, string s) => row.Get<Text>("a").TextValue = s, key: s => s);
            return list;
        }

        private static PuiScrollRect Vertical(ScrollList list) => list.GameObject.GetComponent<PuiScrollRect>();

        private static float InnerX(IControl row) => row.GameObject.GetComponent<TableRowParts>().Inner.anchoredPosition.x;

        private static IEnumerator Frames(float seconds)
        {
            var until = Time.realtimeSinceStartup + seconds;
            while (Time.realtimeSinceStartup < until) yield return null;
        }

        [UnityTest]
        public IEnumerator A_sideways_fling_glides_overshoots_and_springs_back()
        {
            var list = Open(50);
            yield return null;
            yield return null;
            var table = list.Table;
            var max = table.Model.MaxOffset;
            Assert.AreEqual(160f, max, 0.5f);

            table.HorizontalScroll.velocity = new Vector2(-2500f, 0f);   // content left: further right
            var furthest = 0f;
            var frames = 0;
            var until = Time.realtimeSinceStartup + 2.5f;
            while (Time.realtimeSinceStartup < until)
            {
                yield return null;
                frames++;
                furthest = Mathf.Max(furthest, table.HorizontalOffset);
                Assert.AreEqual(table.HeaderInner.anchoredPosition.x, InnerX(list.Slots[0]), 0.01f,
                    $"frame {frames}: the rows move with the header");
            }
            Assert.Greater(furthest, max + 1f, "it ran past the end (elastic)");
            Assert.AreEqual(max, table.HorizontalOffset, 0.5f, "and sprang back to it");
        }

        [UnityTest]
        public IEnumerator Rows_entering_the_window_carry_the_header_offset_in_every_frame()
        {
            var list = Open(1000);
            yield return null;
            yield return null;
            var table = list.Table;
            table.HorizontalOffset = 70f;

            // Both axes at once: rows enter the window while the offset changes.
            Vertical(list).velocity = new Vector2(0f, 8000f);
            table.HorizontalScroll.velocity = new Vector2(-300f, 0f);
            var seen = new HashSet<IControl>(list.Slots);
            var entered = 0;
            for (var frame = 0; frame < 60; frame++)
            {
                yield return null;
                var header = table.HeaderInner.anchoredPosition.x;
                foreach (var row in list.Slots)
                {
                    if (seen.Add(row)) entered++;
                    Assert.AreEqual(header, InnerX(row), 0.01f, $"frame {frame}: a row is off the header's offset");
                }
            }
            Assert.Greater(entered, 0, "rows entered the window during the fling");
        }

        private static PointerEventData PressAtCentre(ScrollList list)
        {
            var rt = list.ViewportRect;
            var at = RectTransformUtility.WorldToScreenPoint(null, rt.TransformPoint(rt.rect.center));
            return new PointerEventData(EventSystem.current)
            {
                position = at,
                pressPosition = at,
                button = PointerEventData.InputButton.Left,
            };
        }

        // A drag that starts along `start` from the press, then wanders along `then`, a few frames per step.
        private static IEnumerator Drag(PuiScrollRect scroll, PointerEventData e, Vector2 start, Vector2 then)
        {
            scroll.OnInitializePotentialDrag(e);
            yield return null;
            e.position = e.pressPosition + start;
            scroll.OnBeginDrag(e);
            for (var i = 1; i <= 8; i++)
            {
                e.position = e.pressPosition + start + then * (i / 8f);
                scroll.OnDrag(e);
                yield return null;
            }
            scroll.OnEndDrag(e);
        }

        [UnityTest]
        public IEnumerator A_drag_that_starts_sideways_stays_sideways()
        {
            var list = Open(100);
            yield return null;
            yield return null;
            var y = list.ContentRect.anchoredPosition.y;
            yield return Drag(Vertical(list), PressAtCentre(list), new Vector2(-12f, 3f), new Vector2(-40f, 90f));
            yield return Frames(0.5f);
            Assert.Greater(list.Table.HorizontalOffset, 10f, "it went sideways");
            Assert.AreEqual(y, list.ContentRect.anchoredPosition.y, 0.01f, "and never up or down");
        }

        [UnityTest]
        public IEnumerator A_drag_that_starts_up_stays_up_or_down()
        {
            var list = Open(100);
            yield return null;
            yield return null;
            yield return Drag(Vertical(list), PressAtCentre(list), new Vector2(3f, 12f), new Vector2(-90f, 40f));
            yield return Frames(0.5f);
            Assert.Greater(list.ContentRect.anchoredPosition.y, 10f, "it went down the list");
            Assert.AreEqual(0f, list.Table.HorizontalOffset, 0.01f, "and never sideways");
        }
    }
}
