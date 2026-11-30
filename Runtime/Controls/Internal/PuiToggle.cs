using System;
using PromptUGUI.Application;
using R3;
using UnityEngine.EventSystems;
using UnityToggle = UnityEngine.UI.Toggle;

namespace PromptUGUI.Controls.Internal
{
    /// <summary>
    /// A uGUI <see cref="UnityToggle"/> that broadcasts its interaction state (transient Selectable
    /// state + persistent <c>isOn</c>) through a held <see cref="StateBroadcaster"/>. Serves both
    /// <see cref="Tab"/> and <see cref="Toggle"/>.
    /// </summary>
    internal sealed class PuiToggle : UnityToggle, IStateSource
    {
        private readonly StateBroadcaster _broadcaster = new();
        private readonly Subject<Unit> _clicked = new();
        private int _bornFrame = BornFrame.NotYet;

        public Observable<InteractState> OnState => _broadcaster.OnState;

        /// <summary>
        /// Fires on every activation — pointer click or gamepad/keyboard Submit — <b>including</b>
        /// one that does not change <c>isOn</c>.
        ///
        /// <para><c>onValueChanged</c> cannot serve this: inside a <c>ToggleGroup</c> with
        /// <c>allowSwitchOff=false</c>, re-picking the already-selected member is swallowed
        /// (<c>isOn</c> was already true), so nothing is emitted. <see cref="TabMenu"/> needs the
        /// click regardless — picking the current channel still has to close the menu.</para>
        /// </summary>
        internal Observable<Unit> OnClicked => _clicked;
        public InteractState Current => _broadcaster.Current;
        public void RegisterShow(InteractState state, Action reevaluate) => _broadcaster.RegisterShow(state, reevaluate);
        public bool IsShowStateClaimed(InteractState state) => _broadcaster.IsShowStateClaimed(state);
        public void RefreshState() => _broadcaster.Refresh();

        /// <summary>
        /// Wires the checked dimension. Called by the owning control (Tab/Toggle) in OnAttached
        /// right after AddComponent — explicit timing, not a uGUI lifecycle hook.
        /// </summary>
        internal void InitStateBroadcast()
        {
            onValueChanged.AddListener(_broadcaster.SetOn);
            _broadcaster.SetOn(isOn);
        }

        protected override void OnEnable()
        {
            _bornFrame = BornFrame.Capture();
            base.OnEnable();   // paints currentSelectionState instantly (uGUI default)
        }

        /// <summary>Still in the frame this toggle was enabled in — before its first rendered frame.</summary>
        internal bool InBornFrame => BornFrame.IsCurrent(_bornFrame);

        protected override void DoStateTransition(SelectionState state, bool instant)
        {
            // A state change in the born frame (e.g. a modal Configure hook flipping interactable
            // right after Open) must be instant, not faded in from the freshly-painted enabled look.
            instant |= BornFrame.IsCurrent(_bornFrame);
            base.DoStateTransition(state, instant);
            _broadcaster.SetTransient(StateBroadcaster.MapTransient((int)state));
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
        }

        /// <summary>uGUI wipes isPointerInside here (disable / interactable flip) without routing
        /// through DoStateTransition, so the mirrored flag has to be wiped alongside it.</summary>
        protected override void InstantClearState()
        {
            _broadcaster.SetPointerInside(false);
            base.InstantClearState();
        }

        /// <summary>
        /// 鼠标用过后焦点光标隐藏时，第一次 Submit 只唤回光标、不翻转 isOn（见 nav-hidden-submit-wake）。
        /// 仅拦键盘/手柄确认；鼠标点击走 OnPointerClick 不受影响。盖 Tab 与 Toggle。
        /// </summary>
        /// <summary>The control this toggle's user activations are cues of (spec 2026-11-23-ui-sfx-cues §7.1).</summary>
        internal ISfxActivationSink SfxSink { get; set; }

        // The value right before the operation in progress — a click, a Submit, an IsOn write (spec
        // 2026-11-23-input-correctness §3); null outside one. uGUI's Toggle.Set forces a group's only member back on and
        // still calls onValueChanged(true): what Tab / Toggle drop with IsUnchanged.
        private bool? _valueBefore;

        /// <summary>Opens an operation; pass what it returns to <see cref="EndOperation"/>.</summary>
        internal bool? BeginOperation()
        {
            var outer = _valueBefore;
            _valueBefore = isOn;
            return outer;
        }

        internal void EndOperation(bool? outer) => _valueBefore = outer;

        /// <summary>A value callback that reports the value this toggle had before the operation in progress.</summary>
        internal bool IsUnchanged(bool value) => _valueBefore.HasValue && _valueBefore.Value == value;

        public override void OnSubmit(BaseEventData eventData)
        {
            if (UI.Navigation.TryWakeOnSubmit()) return;
            var sink = IsActive() ? SfxSink : null;
            sink?.BeginSfxActivation(IsInteractable());
            var outer = BeginOperation();
            try { base.OnSubmit(eventData); }
            finally
            {
                EndOperation(outer);
                sink?.EndSfxActivation();
            }
            // After the early return, deliberately: a wake-only Submit recalls the focus cursor
            // and is NOT an activation (see nav-hidden-submit-wake).
            _clicked.OnNext(Unit.Default);
        }

        public override void OnPointerClick(PointerEventData eventData)
        {
            // Same button filter uGUI's Toggle applies before InternalToggle: a right-click is not
            // an activation, and firing here would let it close a TabMenu the base ignored.
            var left = eventData.button == PointerEventData.InputButton.Left;
            var sink = left && IsActive() ? SfxSink : null;
            sink?.BeginSfxActivation(IsInteractable());
            var outer = BeginOperation();
            try { base.OnPointerClick(eventData); }
            finally
            {
                EndOperation(outer);
                sink?.EndSfxActivation();
            }
            if (!left) return;
            _clicked.OnNext(Unit.Default);
        }

        /// <summary>Test hook: drive a transition without a live EventSystem (ordinal — the test
        /// assembly cannot name the protected SelectionState type).</summary>
        internal void SimulateState(int selectionStateOrdinal)
            => DoStateTransition((SelectionState)selectionStateOrdinal, instant: true);

        /// <summary>Test hook: raise <see cref="OnClicked"/> without a live EventSystem.</summary>
        internal void SimulateClickForTests() => _clicked.OnNext(Unit.Default);

        protected override void OnDestroy()
        {
            _clicked.Dispose();
            _broadcaster.Dispose();
            base.OnDestroy();
        }
    }
}
