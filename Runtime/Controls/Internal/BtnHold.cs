using System;
using System.Collections.Generic;
using PromptUGUI.Lint;
using R3;
using UnityEngine.EventSystems;

namespace PromptUGUI.Controls.Internal
{
    /// <summary>
    /// The hold driver of one <c>&lt;Btn&gt;</c> (spec 2026-12-13-btn-hold): turns what its <see cref="PuiButton"/> reports into a
    /// <see cref="HoldGesture"/>, and the gesture's events into the button's cues, <c>OnHold</c>, the click and the XML
    /// triggers, in the order §5.5 / §5.6 fix: cue → <c>OnHold</c> → <c>OnClick</c> → XML.
    ///
    /// <para>Created the first time the button needs it — a hold set, <c>OnHold</c> read, a trigger bound — and kept: a hold
    /// turned back to 0 leaves it answering "not a hold press" to everything.</para>
    /// </summary>
    internal sealed class BtnHold : IHoldSink, IDisposable
    {
        private readonly Btn _btn;
        private readonly PuiButton _pui;
        private readonly HoldGesture _gesture = new();
        private readonly ReactiveProperty<float> _progress = new(0f);

        // The presses that were hold presses (Hold > 0 when they went down), by pointer id: the value says whether the button
        // was interactable then. The click uGUI sends on their release is the hold's to swallow (HOLD-D14).
        private readonly Dictionary<int, bool> _holdPresses = new();

        private Subject<bool> _holdingChanged;
        private Subject<Unit> _done;
        private Subject<Unit> _cancel;
        private Subject<Unit> _short;

        private float _startedWith;
        private bool _submit;
        private bool _registered;
        private bool _disposed;

        internal BtnHold(Btn btn, PuiButton pui)
        {
            _btn = btn;
            _pui = pui;
            _gesture.Started += OnStarted;
            _gesture.Advanced += OnAdvanced;
            _gesture.Completed += OnCompleted;
            _gesture.Ended += OnEnded;
            _gesture.Relaxed += OnRelaxed;
        }

        /// <summary>Seconds a press must last; 0 = not a hold button.</summary>
        internal float Hold { get; set; }

        internal HoldPhase Phase => _gesture.Phase;

        /// <summary>The button's transform, for the registry's structure and layer signals; null once destroyed.</summary>
        internal UnityEngine.Transform Transform => _pui != null ? _pui.transform : null;

        /// <summary>Something outside the gesture ended it (spec §6).</summary>
        internal void Void(bool pointerGone)
        {
            if (!_disposed) _gesture.Void(pointerGone);
        }

        /// <summary>The <c>holding</c> state: a round is charging.</summary>
        internal bool IsHolding => _gesture.Phase == HoldPhase.Charging;

        internal float Progress => _gesture.Progress;

        /// <summary>The seconds the current round has charged for (the shake's clock).</summary>
        internal float Elapsed => _gesture.Elapsed;

        internal Observable<float> OnProgress => _progress;

        internal Observable<bool> OnHoldingChanged => _holdingChanged ??= new Subject<bool>();

        internal Observable<Unit> OnDone => _done ??= new Subject<Unit>();

        internal Observable<Unit> OnCancel => _cancel ??= new Subject<Unit>();

        internal Observable<Unit> OnShort => _short ??= new Subject<Unit>();

        // ───── what the button reports ─────

        public void OnHoldPointerDown(PointerEventData e, bool interactable, bool active)
        {
            if (_disposed || e.button != PointerEventData.InputButton.Left) return;
            if (!(Hold > 0f))
            {
                _holdPresses.Remove(e.pointerId);   // a plain press: the click on its release is uGUI's
                return;
            }
            _holdPresses[e.pointerId] = interactable;
            // Only a press that begins on an interactable button may start (HOLD-D4), and only from idle (HOLD-D5).
            if (!interactable || !active || _gesture.Phase != HoldPhase.Idle) return;
            _submit = false;
            Start(e.pointerId);
        }

        public void OnHoldPointerUp(PointerEventData e)
        {
            if (_disposed || _submit || e.button != PointerEventData.InputButton.Left) return;
            if (_gesture.Phase == HoldPhase.Idle || e.pointerId != _gesture.PointerId) return;
            _gesture.Release(e.pointerId, _gesture.Phase == HoldPhase.Charging && IsShortRelease(e));
        }

        public void OnHoldPointerExit(PointerEventData e)
        {
            if (_disposed || _submit) return;
            _gesture.Exit(e.pointerId);
        }

        public bool TryHoldClick(PointerEventData e, bool interactable)
        {
            if (_disposed || !_holdPresses.TryGetValue(e.pointerId, out var beganInteractable)) return false;
            _holdPresses.Remove(e.pointerId);
            // The refusal is for a press that began on a disabled button, as on a plain one. A press that charged — then
            // completed, slid off or was voided — ends without a word, even on a button greyed out meanwhile.
            if (!interactable && !beganInteractable && _pui.IsActive()) _btn.RaiseSfx(SfxRules.Deny);
            return true;
        }

        public bool TryHoldSubmit(bool interactable, bool active)
        {
            if (_disposed || !(Hold > 0f)) return false;
            if (!active) return true;
            if (!interactable)
            {
                _btn.RaiseSfx(SfxRules.Deny);
                return true;
            }
            if (_gesture.Phase != HoldPhase.Idle) return true;
            if (!HoldRegistry.TryReadSubmit(out _))
            {
                HoldRegistry.WarnUnreadableSubmit(_btn);
                return true;
            }
            _submit = true;
            Start(HoldGesture.SubmitPointer);
            if (_gesture.Phase == HoldPhase.Idle) _submit = false;
            return true;
        }

        public void OnHoldDeselect()
        {
            if (_disposed || !_submit || _gesture.Phase == HoldPhase.Idle) return;
            _gesture.Void(pointerGone: true);
        }

        public bool HoldsPressed => _submit && _gesture.Phase != HoldPhase.Idle;

        public void OnHoldDestroyed() => TearDown();

        // ───── per frame (HoldRegistry) ─────

        /// <summary>
        /// One frame of a round in progress (spec §5.4). Checked here rather than on each state edge: a grey-out that lasts
        /// less than a frame does not interrupt the hold, and nothing is changed from inside uGUI's (de)activation.
        /// </summary>
        internal void Tick(float now)
        {
            if (_disposed || _gesture.Phase == HoldPhase.Idle)
            {
                Unregister();
                return;
            }
            if (_pui == null || !_pui.isActiveAndEnabled)
            {
                _gesture.Void(pointerGone: true);
                return;
            }
            if (_submit && !(HoldRegistry.TryReadSubmit(out var held) && held))
            {
                // Still charging means still selected: moving the focus away voided it (OnHoldDeselect).
                _gesture.Release(HoldGesture.SubmitPointer,
                    _gesture.Phase == HoldPhase.Charging && _pui.IsInteractable());
                return;
            }
            if (_gesture.Phase != HoldPhase.Charging) return;
            if (!_pui.IsInteractable() || Hold != _startedWith)
            {
                _gesture.Void(pointerGone: false);
                return;
            }
            _gesture.Tick(now);
        }

        // ───── teardown ─────

        /// <summary>
        /// The button goes away. A charging round still reports its end to the sound (HOLD-D17) — the only cue a teardown
        /// raises — but nothing else: the triggers around it are going away too.
        /// </summary>
        internal void TearDown()
        {
            if (_disposed) return;
            var charging = _gesture.Phase == HoldPhase.Charging;
            _disposed = true;
            _gesture.Clear();
            _holdPresses.Clear();
            Unregister();
            if (charging) _btn.RaiseSfxEvenWhileClosing(SfxRules.HoldCancel);
            Dispose();
        }

        /// <summary>Back to idle without a word (<see cref="HoldRegistry.ResetForTests"/>).</summary>
        internal void ClearSilently()
        {
            _gesture.Clear();
            _holdPresses.Clear();
            _submit = false;
            _registered = false;
        }

        public void Dispose()
        {
            _disposed = true;
            _progress.Dispose();
            _holdingChanged?.Dispose();
            _done?.Dispose();
            _cancel?.Dispose();
            _short?.Dispose();
        }

        // ───── the gesture's events ─────

        private void Start(int pointerId)
        {
            _startedWith = Hold;
            _gesture.TryStart(pointerId, Hold, HoldRegistry.Now);
        }

        private void OnStarted()
        {
            Register();
            _btn.RaiseSfx(SfxRules.Hold);
            if (_disposed) return;
            _btn.OnHoldRoundStarted();
            _holdingChanged?.OnNext(true);
            if (_submit) _pui.RepaintState();
        }

        private void OnAdvanced(float p)
        {
            SetProgress(p);
        }

        // The fill first, then OnHold's subscribers: they see the button as it looks.
        private void SetProgress(float p)
        {
            _btn.ShowHoldProgress(p);
            _progress.Value = p;
        }

        private void OnCompleted()
        {
            _btn.RaiseSfx(SfxRules.HoldDone);
            if (_disposed) return;
            SetProgress(1f);
            _btn.ClickAsUser();
            if (_disposed) return;   // the click handler tore the button down
            _holdingChanged?.OnNext(false);
            _done?.OnNext(Unit.Default);
        }

        private void OnEnded(HoldEnd reason)
        {
            // Raised even while the Screen closes: a charge sound that started must be told to stop (HOLD-D17).
            _btn.RaiseSfxEvenWhileClosing(SfxRules.HoldCancel);
            if (_disposed) return;
            SetProgress(0f);
            _holdingChanged?.OnNext(false);
            _cancel?.OnNext(Unit.Default);
            if (reason == HoldEnd.Short) _short?.OnNext(Unit.Default);
            AfterEnd();
        }

        private void OnRelaxed()
        {
            if (_disposed) return;
            SetProgress(0f);
            AfterEnd();
        }

        private void AfterEnd()
        {
            if (_gesture.Phase != HoldPhase.Idle) return;
            Unregister();
            if (!_submit) return;
            _submit = false;
            if (_pui != null) _pui.RepaintState();
        }

        // ───── helpers ─────

        private bool IsShortRelease(PointerEventData e)
        {
            if (e.dragging || !e.eligibleForClick || !_pui.IsInteractable()) return false;
            var over = e.pointerCurrentRaycast.gameObject;
            if (over == null || !over.transform.IsChildOf(_pui.transform)) return false;
            return !LiftGesture.IsSystemCancel(e);
        }

        private void Register()
        {
            if (_registered) return;
            _registered = true;
            HoldRegistry.Add(this);
        }

        private void Unregister()
        {
            if (!_registered) return;
            _registered = false;
            HoldRegistry.Remove(this);
        }
    }
}
