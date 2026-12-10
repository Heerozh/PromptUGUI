using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace PromptUGUI.Controls.Internal
{
    /// <summary>What a <see cref="PuiScrollRect"/> tells the list that owns it.</summary>
    internal interface IScrollTickHost
    {
        /// <summary>Right after <c>ScrollRect.LateUpdate</c> — inertia and elasticity have moved Content by then. Play mode only.</summary>
        public void OnScrollLateUpdate();

        public void OnScrollEnabled();
    }

    /// <summary>
    /// The ScrollRect every <c>&lt;ScrollList&gt;</c> carries (spec 2026-09-29-scrolllist-virtualization §5.8). It
    /// behaves exactly like its base unless the list uses the extras: a hook right after <c>LateUpdate</c>, whether a
    /// drag is in progress (<c>m_Dragging</c> is private), whether Content was moved by someone other than the list,
    /// and a way to move Content that neither reads as a drag or fling nor leaves the scrollbar behind.
    /// </summary>
    // Same as the base class; spelled out rather than trusting attribute inheritance.
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [NoAutoStaticsCleanup]
    internal sealed class PuiScrollRect : ScrollRect
    {
        private Vector2 _written = new Vector2(float.NaN, float.NaN);

        internal IScrollTickHost Host { get; set; }

        internal bool IsDragging { get; private set; }

        protected override void LateUpdate()
        {
            var barsShown = ExpandingBarsShown();
            base.LateUpdate();
            // The editor ticks an [ExecuteAlways] ScrollRect too; a host's bind callbacks have no business running
            // in edit mode, and EditMode tests drive the list explicitly (VIR-P10).
            if (!UnityEngine.Application.isPlaying) return;
            // base.LateUpdate shows or hides a bar at its very end. With AutoHideAndExpandViewport that resizes the
            // viewport — in the canvas pass, after the host placed Content for this frame, so a list following its end
            // would render a frame short of it (the rows rewrap). Lay it out now: the host sees the final viewport.
            if (ExpandingBarsShown() != barsShown) LayoutRebuilder.ForceRebuildLayoutImmediate((RectTransform)transform);
            Host?.OnScrollLateUpdate();
        }

        // The showing bars that take their room out of the viewport, as a bit mask.
        private int ExpandingBarsShown()
        {
            var shown = 0;
            if (verticalScrollbar != null && verticalScrollbar.gameObject.activeSelf
                && verticalScrollbarVisibility == ScrollbarVisibility.AutoHideAndExpandViewport) shown |= 1;
            if (horizontalScrollbar != null && horizontalScrollbar.gameObject.activeSelf
                && horizontalScrollbarVisibility == ScrollbarVisibility.AutoHideAndExpandViewport) shown |= 2;
            return shown;
        }

        protected override void OnEnable()
        {
            base.OnEnable();
            Host?.OnScrollEnabled();
        }

        protected override void OnDisable()
        {
            IsDragging = false;
            _partnerDrag = false;
            base.OnDisable();
        }

        // ───── a table's second axis (spec 2026-12-09-scrolllist-table §5.4) ─────

        /// <summary>
        /// A table's horizontal ScrollRect, which has no graphic of its own and so never receives an event: this one hands it
        /// the horizontal drags and wheel turns. Null for every other list.
        /// </summary>
        internal PuiScrollRect AxisPartner { get; set; }

        // The drag in progress was handed to AxisPartner (decided at its start, kept until its end).
        private bool _partnerDrag;

        /// <summary>
        /// The axis a drag that starts like <paramref name="e"/> belongs to: the main direction it has moved in since the press —
        /// unless only one axis has anything to scroll. Locked for the whole drag, as in a spreadsheet on a touch screen.
        /// </summary>
        private bool StartsHorizontal(PointerEventData e)
        {
            var partner = AxisPartner;
            if (partner == null || !partner.IsActive() || !partner.HasRange(0)) return false;
            if (!HasRange(1)) return true;
            var d = e.position - e.pressPosition;
            return Mathf.Abs(d.x) > Mathf.Abs(d.y);
        }

        /// <summary>Whether Content is longer than the viewport along <paramref name="axis"/>: something to scroll.</summary>
        internal bool HasRange(int axis)
        {
            if (content == null || viewRect == null) return false;
            return content.rect.size[axis] > viewRect.rect.size[axis] + 0.01f;
        }

        public override void OnInitializePotentialDrag(PointerEventData eventData)
        {
            base.OnInitializePotentialDrag(eventData);
            // A press stops a fling on either axis.
            AxisPartner?.OnInitializePotentialDrag(eventData);
        }

        public override void OnBeginDrag(PointerEventData eventData)
        {
            _partnerDrag = eventData.button == PointerEventData.InputButton.Left && IsActive() && StartsHorizontal(eventData);
            if (_partnerDrag)
            {
                // Not this list's drag: IsDragging stays false, so the list does not read it as the user scrolling it.
                AxisPartner.OnBeginDrag(eventData);
                return;
            }
            base.OnBeginDrag(eventData);
            // Mirrors the base: only a left-button drag on an active ScrollRect starts one.
            if (eventData.button == PointerEventData.InputButton.Left && IsActive()) IsDragging = _input = true;
        }

        public override void OnDrag(PointerEventData eventData)
        {
            if (_partnerDrag)
            {
                AxisPartner?.OnDrag(eventData);
                return;
            }
            base.OnDrag(eventData);
        }

        public override void OnScroll(PointerEventData data)
        {
            if (AxisPartner != null && IsActive() && ScrollsHorizontally(data, out var horizontal))
            {
                // A sideways wheel (a trackpad, a tilt wheel) as it comes; Shift turns the wheel sideways — down = right.
                var original = data.scrollDelta;
                data.scrollDelta = horizontal;
                try { AxisPartner.OnScroll(data); }
                finally { data.scrollDelta = original; }
                return;
            }
            base.OnScroll(data);
            if (IsActive()) _input = true;
        }

        private bool ScrollsHorizontally(PointerEventData data, out Vector2 horizontal)
        {
            horizontal = default;
            if (!AxisPartner.IsActive() || !AxisPartner.HasRange(0)) return false;
            var d = data.scrollDelta;
            if (Mathf.Abs(d.x) > Mathf.Abs(d.y))
            {
                horizontal = d;
                return true;
            }
            if (d.y != 0f && ShiftHeld())
            {
                horizontal = new Vector2(d.y, 0f);
                return true;
            }
            return false;
        }

        // Test seam: EditMode has no keyboard to hold Shift on.
        internal static bool? ShiftHeldForTests;

        private static bool ShiftHeld()
        {
            if (ShiftHeldForTests is bool forced) return forced;
#if ENABLE_INPUT_SYSTEM
            var keyboard = UnityEngine.InputSystem.Keyboard.current;
            if (keyboard != null) return keyboard.shiftKey.isPressed;
#endif
#if ENABLE_LEGACY_INPUT_MANAGER
            return Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
#else
            return false;
#endif
        }

        // A drag began or the wheel turned since the last ConsumeUserInput.
        private bool _input;

        /// <summary>
        /// True when the user dragged Content or turned the wheel since the last call — what tells the user's own
        /// scrolling from the ScrollRect's elasticity and leftover inertia, which also move Content. Resets the mark.
        /// </summary>
        internal bool ConsumeUserInput()
        {
            var input = _input || IsDragging;
            _input = false;
            return input;
        }

        public override void OnEndDrag(PointerEventData eventData)
        {
            if (_partnerDrag)
            {
                _partnerDrag = false;
                AxisPartner?.OnEndDrag(eventData);
                return;
            }
            base.OnEndDrag(eventData);
            if (eventData.button == PointerEventData.InputButton.Left) IsDragging = false;
        }

        /// <summary>
        /// True when Content has moved since the list last wrote its position — the user dragged, wheeled or
        /// dragged the bar, or inertia / elasticity carried it (VIR-P5). Resets the mark.
        /// </summary>
        internal bool ConsumeUserMotion()
        {
            if (content == null) return false;
            var p = content.anchoredPosition;
            var moved = p.x != _written.x || p.y != _written.y;
            _written = p;
            return moved;
        }

        /// <summary>The list has just written Content's position itself — that is not user motion.</summary>
        internal void MarkWritten()
        {
            if (content != null) _written = content.anchoredPosition;
        }

        /// <summary>
        /// Moves Content by <paramref name="delta"/> without the move reading as a drag or a fling. While dragging, the
        /// drag origin moves along — the next <c>OnDrag</c> would otherwise put Content back — and the previous-position
        /// record is refreshed, so <c>LateUpdate</c>'s velocity estimate does not see a jump. The bars are written
        /// directly: <c>UpdateScrollbars</c> is private, and the <c>Scrollbar.value</c> setter would call back into
        /// <c>SetNormalizedPosition</c> and zero the velocity.
        /// </summary>
        internal void ShiftContent(Vector2 delta)
        {
            if (content == null) return;
            var moves = delta.x != 0f || delta.y != 0f;
            if (moves) content.anchoredPosition += delta;
            UpdateBounds();   // bounds depend on where Content is; normalizedPosition reads them
            if (IsDragging && moves)
            {
                m_ContentStartPosition += delta;
                UpdatePrevData();
            }
            RefreshBars();
            MarkWritten();
        }

        /// <summary><see cref="ShiftContent"/> down the list (positive <paramref name="dy"/> = further down).</summary>
        internal void ShiftContentY(float dy) => ShiftContent(new Vector2(0f, dy));

        private void RefreshBars()
        {
            if (content == null || viewRect == null) return;
            var view = viewRect.rect.size;
            var size = content.rect.size;
            var vertical = verticalScrollbar;
            if (vertical != null)
            {
                vertical.size = size.y > 0f ? Mathf.Clamp01(view.y / size.y) : 1f;
                vertical.SetValueWithoutNotify(verticalNormalizedPosition);
            }
            var horizontal = horizontalScrollbar;
            if (horizontal != null)
            {
                horizontal.size = size.x > 0f ? Mathf.Clamp01(view.x / size.x) : 1f;
                horizontal.SetValueWithoutNotify(horizontalNormalizedPosition);
            }
        }
    }
}
