using NUnit.Framework;
using PromptUGUI.Application;
using PromptUGUI.Controls;
using PromptUGUI.Controls.Internal;
using R3;
using UnityEngine;
using UnityEngine.EventSystems;

namespace PromptUGUI.Tests.EditMode.Controls
{
    /// <summary>A hold button keeps its gesture inside a drag source or a reorder row (spec 2026-12-13-btn-hold HOLD-D22).</summary>
    public class BtnHoldDragTests : DragDropTestBase
    {
        private static PointerEventData PressOn(DragSource s, Vector2 screen, GameObject pressed)
        {
            var e = new PointerEventData(EventSystem.current)
            {
                position = screen,
                pressPosition = screen,
                button = PointerEventData.InputButton.Left,
                pointerId = -1,
                pointerDrag = s.gameObject,
                pointerPress = pressed,
                eligibleForClick = true,
            };
            ((IInitializePotentialDragHandler)s).OnInitializePotentialDrag(e);
            return e;
        }

        [Test]
        public void A_press_on_a_hold_button_inside_a_drag_source_does_not_lift_it()
        {
            var s = Open("<Frame id='a' anchor='top-left' size='100x100' drag='unit'>" +
                         "<Btn id='b' hold='0.5' anchor='stretch'>Go</Btn></Frame>");
            var a = s.Get<Frame>("a");
            var b = s.Get<Btn>("b");

            var e = PressOn(SourceOf(a), ScreenOf(a), b.GameObject);
            Begin(SourceOf(a), e);
            Assert.IsFalse(UI.Drag.IsDragging, "the hold button keeps its gesture");
            End(SourceOf(a), e);

            e = PressOn(SourceOf(a), ScreenOf(a), null);
            Begin(SourceOf(a), e);
            Assert.IsTrue(UI.Drag.IsDragging, "elsewhere on the source the lift works as before");
            End(SourceOf(a), e);
        }

        [Test]
        public void A_press_on_a_long_press_button_inside_a_drag_source_does_not_lift_it()
        {
            // spec 2026-12-22-btn-long-press LP-D11: the same courtesy as a hold button
            var s = Open("<Frame id='a' anchor='top-left' size='100x100' drag='unit'>" +
                         "<Btn id='b' longPress='0.5' anchor='stretch'>Go</Btn></Frame>");
            var a = s.Get<Frame>("a");
            var b = s.Get<Btn>("b");

            var e = PressOn(SourceOf(a), ScreenOf(a), b.GameObject);
            Begin(SourceOf(a), e);
            Assert.IsFalse(UI.Drag.IsDragging, "the long-press button keeps its gesture");
            End(SourceOf(a), e);
        }

        [Test]
        public void A_plain_button_inside_a_drag_source_still_lets_it_lift()
        {
            var s = Open("<Frame id='a' anchor='top-left' size='100x100' drag='unit'>" +
                         "<Btn id='b' anchor='stretch'>Go</Btn></Frame>");
            var a = s.Get<Frame>("a");
            var e = PressOn(SourceOf(a), ScreenOf(a), s.Get<Btn>("b").GameObject);
            Begin(SourceOf(a), e);
            Assert.IsTrue(UI.Drag.IsDragging);
            End(SourceOf(a), e);
        }

        [Test]
        public void A_press_on_a_hold_button_in_a_reorder_row_does_not_lift_the_row()
        {
            var xml = "<?xml version='1.0' encoding='utf-8'?>\n<PromptUGUI version='1'>" +
                      "<Template name='Row'><Frame height='40'><Btn id='go' hold='0.5' anchor='center-right' size='80x30'>Go</Btn></Frame></Template>" +
                      "<Screen name='S'><ScrollList id='list' anchor='top-left' size='300x400' itemTemplate='Row' reorder='true'/></Screen>" +
                      "</PromptUGUI>";
            UI.LoadDocument("hold-reorder", xml);
            var s = UI.Open("S");
            var list = s.Get<ScrollList>("list");
            IControl first = null;
            System.Collections.Generic.IReadOnlyList<string> items = new[] { "a", "b", "c" };
            list.BindItems(Observable.Return(items),
                (IControl row, string item) => { if (item == "a") first = row; });
            Canvas.ForceUpdateCanvases();
            var driver = ((RectTransform)list.GameObject.transform.Find("Viewport/Content")).GetComponent<ReorderDriver>();
            var rowRt = first.RectTransform;
            var screen = RectTransformUtility.WorldToScreenPoint(null, rowRt.TransformPoint(rowRt.rect.center));

            var e = new PointerEventData(EventSystem.current)
            {
                position = screen,
                pressPosition = screen,
                button = PointerEventData.InputButton.Left,
                pointerId = -1,
                pointerDrag = driver.gameObject,
                pointerPress = first.Get<Btn>("go").GameObject,
                eligibleForClick = true,
            };
            ((IInitializePotentialDragHandler)driver).OnInitializePotentialDrag(e);
            ((IBeginDragHandler)driver).OnBeginDrag(e);
            Assert.IsFalse(driver.IsSessionActive, "the hold button keeps its gesture");
            ((IEndDragHandler)driver).OnEndDrag(e);

            e.pointerPress = null;
            ((IInitializePotentialDragHandler)driver).OnInitializePotentialDrag(e);
            ((IBeginDragHandler)driver).OnBeginDrag(e);
            Assert.IsTrue(driver.IsSessionActive, "elsewhere on the row it lifts as before");
            ((IEndDragHandler)driver).OnEndDrag(e);
        }
    }
}
