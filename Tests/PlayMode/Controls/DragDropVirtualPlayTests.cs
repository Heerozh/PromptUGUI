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
using UnityEngine.UI;

namespace PromptUGUI.Tests.PlayMode.Controls
{
    /// <summary>
    /// A drag from a virtual list with real flights (spec 2026-12-12-virtual-list-drag §5.6): what a drag leaves moving in a
    /// row — the flight home, the default look easing back — lands the moment the list recycles that row, so nothing of
    /// it shows on the next item.
    /// </summary>
    public class DragDropVirtualPlayTests
    {
        private const float Pitch = 44f;   // 4 columns of 60x40, spacing 4, padding 4
        private GameObject _ownEs;

        [SetUp]
        public void SetUp()
        {
            UI.ResetForTests();
            // The hover is a real raycast: an EventSystem, no input module (see DragDropPlayTests).
            if (EventSystem.current == null) _ownEs = new GameObject("EventSystem", typeof(EventSystem));
        }

        [TearDown]
        public void TearDown()
        {
            UI.ResetForTests();
            if (_ownEs != null) Object.DestroyImmediate(_ownEs);
            _ownEs = null;
        }

        private static ScrollList OpenGrid()
        {
            UI.LoadDocument("doc-V",
                "<?xml version='1.0' encoding='utf-8'?><PromptUGUI version='1'>" +
                "<Template name='Card'><Frame><Frame id='item' anchor='stretch' margin='2' color='#888' drag='item' dragDuration='0.5s'/></Frame></Template>" +
                "<Screen name='V'><ScrollList id='sl' anchor='top-left' size='270x200' itemTemplate='Card' virtualize='true'" +
                " columns='4' cellSize='60x40' spacing='4' padding='4'/></Screen></PromptUGUI>");
            var list = UI.Open("V").Get<ScrollList>("sl");
            var feed = new Subject<IReadOnlyList<string>>();
            list.BindItems(feed, (IControl row, string s) => row.Get("item").DragData = s, key: s => s);
            var items = new List<string>();
            for (var i = 0; i < 400; i++) items.Add("i" + i);
            feed.OnNext(items);
            return list;
        }

        private static RectTransform Host(IControl c) => (c as Control)?.LayoutHost ?? c.RectTransform;

        private static Vector2 ScreenOf(IControl c)
        {
            var rt = Host(c);
            return RectTransformUtility.WorldToScreenPoint(null, rt.TransformPoint(rt.rect.center));
        }

        private static DragSource SourceOf(IControl c) => c.GameObject.GetComponent<DragSource>();

        private static PointerEventData Lift(IControl c)
        {
            var src = SourceOf(c);
            var p = ScreenOf(c);
            var e = new PointerEventData(EventSystem.current)
            {
                position = p,
                pressPosition = p,
                button = PointerEventData.InputButton.Left,
                pointerId = -1,
                pointerDrag = src.gameObject,
                eligibleForClick = true,
            };
            ((IInitializePotentialDragHandler)src).OnInitializePotentialDrag(e);
            ((IBeginDragHandler)src).OnBeginDrag(e);
            return e;
        }

        private static void MoveTo(IControl c, PointerEventData e, Vector2 screen)
        {
            e.delta = screen - e.position;
            e.position = screen;
            ((IDragHandler)SourceOf(c)).OnDrag(e);
        }

        private static void ScrollFar(ScrollList list)
        {
            var content = (RectTransform)list.GameObject.transform.Find("Viewport/Content");
            content.anchoredPosition = new Vector2(content.anchoredPosition.x, 50 * Pitch);
            list.RefreshWindow();
        }

        /// <summary>Item 0's card, lifted, carried a little off and let go over nothing: it starts flying home.</summary>
        private static IEnumerator LetGoOfFirstCard(ScrollList list, System.Action<IControl, Vector2> started)
        {
            yield return null;   // laid out
            var item = list.Slots.First(r => (string)r.Get("item").DragData == "i0").Get("item");
            var rest = Host(item).anchoredPosition;
            var e = Lift(item);
            MoveTo(item, e, e.position + new Vector2(90f, -70f));
            // Lifted until the default look has fully grown (0.12s): the flight home then starts at that scale.
            var host = Host(item);
            for (var frames = 0; frames < 120 && host.localScale.x < LiftLook.Scale - 0.0001f; frames++) yield return null;
            Assert.AreEqual(LiftLook.Scale, host.localScale.x, 0.0001f, "guard: the look has grown");
            ((IEndDragHandler)SourceOf(item)).OnEndDrag(e);
            Assert.IsTrue(SettleFlight.IsFlying(Host(item)), "guard: flying home");
            started(item, rest);
        }

        private static void AssertLanded(IControl item, Vector2 rest)
        {
            var host = Host(item);
            Assert.IsFalse(SettleFlight.IsFlying(host), "its flight landed when the row was recycled");
            Assert.AreEqual(rest.x, host.anchoredPosition.x, 0.01f, "at rest in its cell");
            Assert.AreEqual(rest.y, host.anchoredPosition.y, 0.01f, "at rest in its cell");
            Assert.AreEqual(Vector3.one, host.localScale, "the default look is undone");
            Assert.IsNull(host.GetComponent<Canvas>(), "no lift canvas left");
        }

        [UnityTest]
        public IEnumerator A_row_recycled_the_frame_its_source_is_let_go_comes_back_clean()
        {
            var list = OpenGrid();
            IControl item = null;
            var rest = Vector2.zero;
            yield return LetGoOfFirstCard(list, (i, r) => (item, rest) = (i, r));

            ScrollFar(list);   // the same frame: the row is handed to another item, or parked
            yield return null;

            AssertLanded(item, rest);
            if (!Host(item).gameObject.activeInHierarchy) yield break;
            var graphic = Host(item).GetComponent<Graphic>();
            Assert.AreNotEqual(-1, graphic.canvasRenderer.absoluteDepth, "in use again, it draws like the others");
        }

        [UnityTest]
        public IEnumerator A_row_recycled_after_the_look_eased_back_but_before_the_landing_keeps_its_scale()
        {
            var list = OpenGrid();
            IControl item = null;
            var rest = Vector2.zero;
            yield return LetGoOfFirstCard(list, (i, r) => (item, rest) = (i, r));
            var host = Host(item);

            // The look eases back in 0.12s, the flight takes 0.5s: wait for the gap between the two. Until the look's tween
            // has ended it is settled with the row, which writes its own end scale and would hide a stale one.
            for (var frames = 0; frames < 120 && LiftLook.EasingCount > 0; frames++) yield return null;
            if (LiftLook.EasingCount > 0 || !SettleFlight.IsFlying(host))
                Assert.Inconclusive("the frames did not land between the end of the look and the end of the flight");
            Assert.AreEqual(Vector3.one, host.localScale, "guard: the look is back");

            ScrollFar(list);
            yield return null;

            AssertLanded(item, rest);
        }
    }
}
