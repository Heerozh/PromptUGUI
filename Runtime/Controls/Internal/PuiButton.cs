using System;
using PromptUGUI.Application;
using R3;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace PromptUGUI.Controls.Internal
{
    /// <summary>
    /// A uGUI <see cref="Button"/> that broadcasts its <see cref="Selectable"/> state through a
    /// held <see cref="StateBroadcaster"/>. <see cref="DoStateTransition"/> still calls
    /// <c>base</c> first, preserving the default <c>targetGraphic</c> ColorTint (back-compat).
    /// </summary>
    internal sealed class PuiButton : Button, IStateSource
    {
        private readonly StateBroadcaster _broadcaster = new();
        private int _bornFrame = BornFrame.NotYet;

        public Observable<InteractState> OnState => _broadcaster.OnState;
        public InteractState Current => _broadcaster.Current;
        public void RegisterShow(InteractState state, Action reevaluate) => _broadcaster.RegisterShow(state, reevaluate);
        public bool IsShowStateClaimed(InteractState state) => _broadcaster.IsShowStateClaimed(state);
        public void RefreshState() => _broadcaster.Refresh();

        protected override void OnEnable()
        {
            _bornFrame = BornFrame.Capture();
            base.OnEnable();   // paints currentSelectionState instantly (uGUI default)
        }

        protected override void DoStateTransition(SelectionState state, bool instant)
        {
            // A Submit hold keeps the button pressed for as long as the key is down (spec 2026-12-13-btn-hold §7); uGUI
            // alone would show Pressed for one fade and fall back to Selected. Disabled still wins.
            if (state != SelectionState.Disabled && HoldSink != null && HoldSink.HoldsPressed)
                state = SelectionState.Pressed;
            // A state change in the born frame (e.g. a modal Configure hook flipping interactable
            // right after Open) must be instant, not faded in from the freshly-painted enabled look.
            instant |= BornFrame.IsCurrent(_bornFrame);
            base.DoStateTransition(state, instant);
            _broadcaster.SetTransient(StateBroadcaster.MapTransient((int)state));
        }

        /// <summary>Repaints the state uGUI would show now — after a Submit hold starts or ends.</summary>
        internal void RepaintState() => DoStateTransition(currentSelectionState, false);

        /// <summary>
        /// The hold driver of the owning <c>&lt;Btn&gt;</c>, once it has one (spec 2026-12-13-btn-hold). Null on a plain button,
        /// which then takes exactly the uGUI path below.
        /// </summary>
        internal IHoldSink HoldSink { get; set; }

        public override void OnPointerDown(PointerEventData eventData)
        {
            base.OnPointerDown(eventData);
            if (HoldSink != null && eventData.button == PointerEventData.InputButton.Left)
                HoldSink.OnHoldPointerDown(eventData, IsInteractable(), IsActive());
        }

        public override void OnPointerUp(PointerEventData eventData)
        {
            base.OnPointerUp(eventData);
            if (HoldSink != null && eventData.button == PointerEventData.InputButton.Left)
                HoldSink.OnHoldPointerUp(eventData);
        }

        public override void OnDeselect(BaseEventData eventData)
        {
            base.OnDeselect(eventData);
            HoldSink?.OnHoldDeselect();
        }


        // ── Pointer tracking ─────────────────────────────────────────────────────────────
        // uGUI's own isPointerInside is private, and StateBroadcaster needs it to keep hover alive
        // through the selection a click leaves behind. Set BEFORE base, whose
        // EvaluateAndTransitionToSelectionState -> DoStateTransition reads it back out of the
        // broadcaster in the same call.

        public override void OnPointerEnter(PointerEventData eventData)
        {
            _broadcaster.SetPointerInside(true);
            base.OnPointerEnter(eventData);
        }

        public override void OnPointerExit(PointerEventData eventData)
        {
            _broadcaster.SetPointerInside(false);
            base.OnPointerExit(eventData);
            HoldSink?.OnHoldPointerExit(eventData);
        }

        /// <summary>uGUI wipes isPointerInside here (disable / interactable flip) without routing
        /// through DoStateTransition, so the mirrored flag has to be wiped alongside it.</summary>
        protected override void InstantClearState()
        {
            _broadcaster.SetPointerInside(false);
            base.InstantClearState();
        }

        /// <summary>
        /// A persistent "on" for a button that is not a toggle: a table's <c>&lt;Column&gt;</c> while it sorts the list (spec
        /// 2026-12-09-scrolllist-table §5.10). At rest it then reads <see cref="InteractState.Selected"/>, the way an
        /// <c>isOn</c> tab does; hover / press / disabled still override it. A click does not change it — the owner does.
        /// </summary>
        internal void SetOn(bool on) => _broadcaster.SetOn(on);

        /// <summary>The control this button's user activations are cues of; null for one that raises none (spec 2026-11-23-ui-sfx-cues §7.1).</summary>
        internal ISfxActivationSink SfxSink { get; set; }

        /// <summary>A left click on an active button is a user activation — refused, too, when it is not interactable.</summary>
        public override void OnPointerClick(PointerEventData eventData)
        {
            // A hold button never clicks on release: the hold clicked when it was full (spec 2026-12-13-btn-hold HOLD-D14).
            if (HoldSink != null && eventData.button == PointerEventData.InputButton.Left
                && HoldSink.TryHoldClick(eventData, IsInteractable()))
                return;
            var sink = eventData.button == PointerEventData.InputButton.Left && IsActive() ? SfxSink : null;
            sink?.BeginSfxActivation(IsInteractable());
            try { base.OnPointerClick(eventData); }
            finally { sink?.EndSfxActivation(); }
        }

        /// <summary>
        /// 鼠标用过后焦点光标隐藏时，第一次 Submit 只唤回光标、不点击（见 nav-hidden-submit-wake）。
        /// 仅拦键盘/手柄确认；鼠标点击走 OnPointerClick 不受影响。唤回的那次也不是用户激活：没有音效。
        /// </summary>
        public override void OnSubmit(BaseEventData eventData)
        {
            if (UI.Navigation.TryWakeOnSubmit()) return;
            // A hold button charges while the key is down instead of clicking now (spec 2026-12-13-btn-hold §7).
            if (HoldSink != null && HoldSink.TryHoldSubmit(IsInteractable(), IsActive())) return;
            var sink = IsActive() ? SfxSink : null;
            sink?.BeginSfxActivation(IsInteractable());
            try { base.OnSubmit(eventData); }
            finally { sink?.EndSfxActivation(); }
        }

        /// <summary>Test hook: drive a transition without a live EventSystem (ordinal — the test
        /// assembly cannot name the protected SelectionState type).</summary>
        internal void SimulateState(int selectionStateOrdinal)
            => DoStateTransition((SelectionState)selectionStateOrdinal, instant: true);

        protected override void OnDestroy()
        {
            HoldSink?.OnHoldDestroyed();
            _broadcaster.Dispose();
            base.OnDestroy();
        }
    }
}
