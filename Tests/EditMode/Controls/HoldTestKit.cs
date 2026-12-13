using System;
using PromptUGUI.Controls;
using PromptUGUI.Controls.Internal;
using UnityEngine.EventSystems;

namespace PromptUGUI.Tests.EditMode.Controls
{
    /// <summary>
    /// What the hold tests share (spec 2026-12-13-btn-hold §17): pointer events delivered the way the input module does
    /// (down, up then click on a release over the button, exit), and a pinned clock advanced frame by frame through the
    /// registry — EditMode has no frames.
    /// </summary>
    internal sealed class HoldTestKit
    {
        public float Time { get; private set; }

        public HoldTestKit()
        {
            CooldownClock.SetTimeForTests(0f);
        }

        /// <summary>A left pointer over <paramref name="b"/> (its current raycast hits the button).</summary>
        public static PointerEventData Pointer(Btn b, int id = -1) => new PointerEventData(EventSystem.current)
        {
            button = PointerEventData.InputButton.Left,
            pointerId = id,
            eligibleForClick = true,
            pointerCurrentRaycast = new RaycastResult { gameObject = b.GameObject },
        };

        public static PointerEventData Down(Btn b, int id = -1)
        {
            var e = Pointer(b, id);
            ExecuteEvents.Execute(b.GameObject, e, ExecuteEvents.pointerDownHandler);
            return e;
        }

        /// <summary>A release over the button: the module sends up, then click.</summary>
        public static void Release(Btn b, PointerEventData e)
        {
            ExecuteEvents.Execute(b.GameObject, e, ExecuteEvents.pointerUpHandler);
            ExecuteEvents.Execute(b.GameObject, e, ExecuteEvents.pointerClickHandler);
        }

        /// <summary>A release the module does not turn into a click (outside the button, after a drag): up only.</summary>
        public static void UpOnly(Btn b, PointerEventData e) =>
            ExecuteEvents.Execute(b.GameObject, e, ExecuteEvents.pointerUpHandler);

        public static void Exit(Btn b, PointerEventData e) =>
            ExecuteEvents.Execute(b.GameObject, e, ExecuteEvents.pointerExitHandler);

        /// <summary>Advances the pinned clock by <paramref name="seconds"/> in frames of <paramref name="step"/>, ticking the registry each frame.</summary>
        public void Advance(float seconds, float step = 0.05f)
        {
            var end = Time + seconds;
            while (Time < end - 1e-5f)
            {
                Time = Math.Min(end, Time + step);
                CooldownClock.SetTimeForTests(Time);
                HoldRegistry.TickForTests();
            }
        }
    }
}
