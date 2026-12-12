using System.Collections;
using NUnit.Framework;
using PromptUGUI.Application;
using PromptUGUI.Controls;
using PromptUGUI.Controls.Internal;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.TestTools;

namespace PromptUGUI.Tests.PlayMode.Controls
{
    /// <summary>
    /// The <c>dragGhost</c> picture with real time and real raycasts (spec 2026-12-12-drag-ghost §5.3, §5.4): it slides from
    /// the node to the pointer, a finger's hover is a raycast at the picture's centre, and a landing or a fade plays out over
    /// <c>dragDuration</c> and leaves nothing behind.
    /// </summary>
    public class DragGhostPlayTests
    {
        private GameObject _ownEs;
        private Texture2D _tex;
        private Sprite _sprite;

        [SetUp]
        public void SetUp()
        {
            UI.ResetForTests();
            // Borrow an EventSystem a fixture before us left, or bring a bare one and remove exactly that one (see
            // DragDropPlayTests: never disable someone else's input module).
            if (EventSystem.current == null) _ownEs = new GameObject("EventSystem", typeof(EventSystem));
            _tex = new Texture2D(8, 8);
            _sprite = Sprite.Create(_tex, new Rect(0, 0, 8, 8), new Vector2(0.5f, 0.5f));
            UI.SpriteResolver = _ => _sprite;
            DragGhost.DpiForTests = 254f;   // 5mm = 50 px
        }

        [TearDown]
        public void TearDown()
        {
            DragGhost.DpiForTests = 0f;
            UI.ResetForTests();
            if (_ownEs != null) Object.DestroyImmediate(_ownEs);
            _ownEs = null;
            Object.DestroyImmediate(_sprite);
            Object.DestroyImmediate(_tex);
        }

        // The icon sits in the card's top-left corner: a lift at the card's centre is 20 units away from it.
        private const string Board =
            "<Frame id='card' anchor='top-left' size='100x100' margin='40,_,_,40' color='#444' drag='item' dragGhost='icon'" +
            " dragDuration='0.3s'>" +
            "  <Image id='icon' anchor='top-left' size='40x40' margin='10,_,_,10'/>" +
            "</Frame>" +
            "<Frame id='slot' anchor='top-left' size='100x100' margin='40,_,_,300' color='#222' drop='item'>" +
            "  <Frame id='equipped' anchor='stretch' margin='10' drag='item'/>" +
            "</Frame>";

        private static PromptUGUI.Application.Screen Open()
        {
            UI.LoadDocument("doc-ghost",
                "<?xml version='1.0' encoding='utf-8'?><PromptUGUI version='1'><Screen name='G'>" + Board +
                "</Screen></PromptUGUI>");
            return UI.Open("G");
        }

        private static RectTransform Host(IControl c) => (c as Control)?.LayoutHost ?? c.RectTransform;

        private static Vector2 ScreenOf(IControl c)
        {
            var rt = Host(c);
            return RectTransformUtility.WorldToScreenPoint(null, rt.TransformPoint(rt.rect.center));
        }

        private static DragSource SourceOf(IControl c) => c.GameObject.GetComponent<DragSource>();

        private static PointerEventData Lift(IControl c, int pointerId = -1)
        {
            var src = SourceOf(c);
            var p = ScreenOf(c);
            var e = new PointerEventData(EventSystem.current)
            {
                position = p,
                pressPosition = p,
                button = PointerEventData.InputButton.Left,
                pointerId = pointerId,
                pointerDrag = src.gameObject,
                eligibleForClick = true,
            };
            ((IInitializePotentialDragHandler)src).OnInitializePotentialDrag(e);
            ((IBeginDragHandler)src).OnBeginDrag(e);
            return e;
        }

        private static void MoveTo(IControl source, PointerEventData e, Vector2 screen)
        {
            e.delta = screen - e.position;
            e.position = screen;
            ((IDragHandler)SourceOf(source)).OnDrag(e);
        }

        private static void Release(IControl source, PointerEventData e) => ((IEndDragHandler)SourceOf(source)).OnEndDrag(e);

        [UnityTest]
        public IEnumerator The_picture_slides_from_the_icon_to_the_pointer()
        {
            var s = Open();
            yield return null;
            var card = s.Get<Frame>("card");
            var icon = ScreenOf(s.Get<Image>("icon"));

            var e = Lift(card);
            var ghost = DragSession.Ghost;
            Assert.IsNotNull(ghost);
            Assert.AreEqual(icon.x, ghost.ScreenRect().center.x, 0.5f, "it starts where the icon is");
            Assert.AreEqual(icon.y, ghost.ScreenRect().center.y, 0.5f);
            Assert.Greater((ghost.ScreenRect().center - e.position).magnitude, 5f, "guard: the pointer is elsewhere");

            yield return new WaitForSecondsRealtime(0.25f);

            Assert.AreEqual(e.position.x, ghost.ScreenRect().center.x, 0.5f, "and catches up with the pointer");
            Assert.AreEqual(e.position.y, ghost.ScreenRect().center.y, 0.5f);
            Release(card, e);
        }

        [UnityTest]
        public IEnumerator A_finger_hovers_the_target_under_the_picture_through_a_real_raycast()
        {
            var s = Open();
            yield return null;
            var card = s.Get<Frame>("card");
            var slot = s.Get<Frame>("slot");
            var e = Lift(card, pointerId: 0);
            Assert.IsTrue(UI.Drag.IsDragging, "not in a scroller: a finger lifts at once");
            var above = DragSession.Ghost.ScreenRect().height / 2f + 50f;

            MoveTo(card, e, ScreenOf(slot) - new Vector2(0f, above));
            yield return null;

            Assert.AreSame(slot, UI.Drag.Current.Target, "the picture is over the slot; the finger is below it");
            Release(card, e);
        }

        [UnityTest]
        public IEnumerator Taken_the_picture_grows_into_the_card_that_shows_it_over_the_duration_then_is_gone()
        {
            var s = Open();
            yield return null;
            var card = s.Get<Frame>("card");
            var e = Lift(card);
            MoveTo(card, e, ScreenOf(s.Get<Frame>("slot")));
            yield return new WaitForSecondsRealtime(0.2f);   // caught up with the pointer
            var ghost = DragSession.Ghost;
            var go = ghost.Rt.gameObject;

            Release(card, e);
            yield return new WaitForSecondsRealtime(0.1f);

            Assert.IsTrue(go != null, "still landing");
            var mid = ghost.Rt.localScale.x;
            Assert.Greater(mid, 1.01f, "growing into the 80x80 card");
            Assert.Less(mid, 1.99f, "not there yet");

            yield return new WaitForSecondsRealtime(0.4f);

            Assert.IsTrue(go == null, "landed and gone");
            Assert.AreEqual(0, DragGhost.LiveCount);
            Assert.IsNull(Host(s.Get<Frame>("equipped")).GetComponent<Canvas>(), "the card it landed in never flew");
        }

        [UnityTest]
        public IEnumerator Let_go_over_nothing_the_picture_fades_where_it_is_then_is_gone()
        {
            var s = Open();
            yield return null;
            var card = s.Get<Frame>("card");
            var e = Lift(card);
            var away = ScreenOf(card) + new Vector2(0f, -200f);
            MoveTo(card, e, away);
            yield return new WaitForSecondsRealtime(0.2f);
            var ghost = DragSession.Ghost;
            var go = ghost.Rt.gameObject;
            var group = go.GetComponent<CanvasGroup>();

            Release(card, e);
            yield return new WaitForSecondsRealtime(0.1f);

            Assert.IsTrue(go != null, "still fading");
            Assert.Less(group.alpha, 0.95f);
            Assert.Greater(group.alpha, 0.05f);
            Assert.AreEqual(away.x, ghost.ScreenRect().center.x, 0.5f, "where it was let go — it does not fly back");
            Assert.AreEqual(away.y, ghost.ScreenRect().center.y, 0.5f);

            yield return new WaitForSecondsRealtime(0.4f);

            Assert.IsTrue(go == null, "faded and gone");
            Assert.AreEqual(0, DragGhost.LiveCount);
        }
    }
}
