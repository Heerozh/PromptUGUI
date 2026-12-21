using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace PromptUGUI.Controls.Internal
{
    /// <summary>
    /// The holds in progress — charging, or done / spent and waiting for the release (spec 2026-12-13-btn-hold §5.4, §6) — and
    /// the one per-frame driver that advances them. A button without a hold in progress is not here and costs nothing per
    /// frame; nothing is added to every <see cref="PuiButton"/>.
    ///
    /// <para>Ticked from a hidden runner's <c>Update</c> in Play mode, so a full hold clicks at the same point of the frame a
    /// plain click does (the input module also runs in <c>Update</c>). EditMode has no frames: tests call
    /// <see cref="TickForTests"/>. Time is the UI's unscaled clock (<see cref="CooldownClock.Now"/>, with its test seam).</para>
    /// </summary>
    [NoAutoStaticsCleanup]
    internal static class HoldRegistry
    {
        private static readonly List<BtnHold> s_active = new();
        // Walks go over a snapshot: a click handler may start, end or destroy holds — or open a dialog / push a list, which
        // ends holds from inside the walk. The outermost walk reuses this list; a nested one takes its own.
        private static readonly List<BtnHold> s_scratch = new();
        private static int s_walkDepth;

        private static List<BtnHold> BeginWalk()
        {
            var walk = s_walkDepth == 0 ? s_scratch : new List<BtnHold>(s_active.Count);
            s_walkDepth++;
            walk.Clear();
            walk.AddRange(s_active);
            return walk;
        }

        private static void EndWalk(List<BtnHold> walk)
        {
            walk.Clear();
            s_walkDepth--;
        }

        /// <summary>The clock holds are timed on: unaffected by <c>Time.timeScale</c>.</summary>
        internal static float Now => CooldownClock.Now(scaled: false);

        /// <summary>Number of holds in progress. Test observability.</summary>
        internal static int ActiveCount => s_active.Count;

        internal static void Add(BtnHold hold)
        {
            if (!s_active.Contains(hold)) s_active.Add(hold);
            Runner.Ensure();
            HookFocus();
        }

        internal static void Remove(BtnHold hold) => s_active.Remove(hold);

        // ───── what ends a hold from outside (spec §6, HOLD-D7) ─────

        /// <summary>
        /// The structure under <paramref name="root"/> is changing under the finger — a Screen starting to close, a list row
        /// that stops showing its item, a push to a list without keys: the holds there end (latched until the release).
        /// </summary>
        internal static void CancelUnder(Transform root)
        {
            if (root == null || s_active.Count == 0) return;
            ForEach(h => h.Transform != null && h.Transform.IsChildOf(root), pointerGone: false);
        }

        /// <summary>A layer opened at <paramref name="sortingOrder"/> (a dialog, a routed page): the holds below it end.</summary>
        internal static void CancelBelow(int sortingOrder)
        {
            if (s_active.Count == 0) return;
            ForEach(h =>
            {
                if (h.Transform == null) return false;
                var canvas = LiftLayer.RootOf(h.Transform);
                return (canvas != null ? canvas.sortingOrder : 0) < sortingOrder;
            }, pointerGone: false);
        }

        /// <summary>
        /// The press went to a hold button: a lift around it must not take it (HOLD-D22) — the same courtesy a row's own drag
        /// control (a slider, a nested list) gets. Asked by a drag source and a reorder row when a press reaches them.
        /// </summary>
        internal static bool PressIsOnHoldButton(UnityEngine.EventSystems.PointerEventData e)
        {
            var pressed = e != null ? e.pointerPress : null;
            return pressed != null && pressed.TryGetComponent<PuiButton>(out var button)
                   && button.HoldSink is BtnHold hold && hold.Hold > 0f;
        }

        private static void ForEach(System.Func<BtnHold, bool> match, bool pointerGone)
        {
            var walk = BeginWalk();
            try
            {
                for (var i = 0; i < walk.Count; i++)
                    if (match(walk[i])) walk[i].Void(pointerGone);
            }
            finally
            {
                EndWalk(walk);
            }
        }

        private static bool s_focusHooked;

        private static void HookFocus()
        {
            if (s_focusHooked) return;
            s_focusHooked = true;
            UnityEngine.Application.focusChanged += OnFocusChanged;
        }

        // The app lost focus — a call, the notification shade, an alt-tab: the touch or the mouse button is gone with it.
        private static void OnFocusChanged(bool focused)
        {
            if (focused || s_active.Count == 0) return;
            ForEach(_ => true, pointerGone: true);
        }

        internal static void FocusChangedForTests(bool focused) => OnFocusChanged(focused);

        private static void Tick()
        {
            if (s_active.Count == 0) return;
            var now = Now;
            var walk = BeginWalk();
            try
            {
                for (var i = 0; i < walk.Count; i++) walk[i].Tick(now);
            }
            finally
            {
                EndWalk(walk);
            }
        }

        /// <summary>One frame's worth of advancing, on demand — EditMode has no frames.</summary>
        internal static void TickForTests() => Tick();

        // ───── the Submit key (spec §7, HOLD-D21) ─────

        private static bool s_warnedSubmit;
        private static bool s_warnedLongPressSubmit;

        /// <summary>
        /// Whether the Submit key is down, for a hold started by Submit: uGUI only reports the press, never the release. The
        /// host's <c>UI.Navigation.SubmitHeldProbe</c> first, then the current input module — the Input System module's
        /// <c>submit</c> action (the host's bindings included), or the legacy module's submit button. False when none can
        /// tell.
        /// </summary>
        internal static bool TryReadSubmit(out bool held)
        {
            var probe = PromptUGUI.Application.UI.Navigation.SubmitHeldProbe;
            if (probe != null)
            {
                held = probe();
                return true;
            }
            var es = UnityEngine.EventSystems.EventSystem.current;
            var module = es != null ? es.currentInputModule : null;
#if ENABLE_INPUT_SYSTEM
            if (module is UnityEngine.InputSystem.UI.InputSystemUIInputModule inputSystem)
            {
                var action = inputSystem.submit != null ? inputSystem.submit.action : null;
                if (action != null)
                {
                    held = action.IsPressed();
                    return true;
                }
            }
#endif
#if ENABLE_LEGACY_INPUT_MANAGER
            if (module is UnityEngine.EventSystems.StandaloneInputModule standalone)
            {
                try
                {
                    held = Input.GetButton(standalone.submitButton);
                    return true;
                }
                catch (System.ArgumentException)
                {
                    // The submit button is not set up in the Input Manager: nothing to read.
                }
            }
#endif
            held = false;
            return false;
        }

        /// <summary>Once per session: a Submit on a hold button that cannot see the key's release is ignored.</summary>
        internal static void WarnUnreadableSubmit(Control control)
        {
            if (s_warnedSubmit) return;
            s_warnedSubmit = true;
            PromptUGUI.Application.UILog.Warn(control,
                "A Submit on a hold button was ignored: the current input module's Submit key cannot be read, so the hold " +
                "could not tell when it is released. Set UI.Navigation.SubmitHeldProbe for a custom input module.");
        }

        /// <summary>
        /// A Submit on a long-press button clicked at once: the key's release cannot be read, so no long press by Submit
        /// (spec 2026-12-22-btn-long-press LP-D9). Once per run, like <see cref="WarnUnreadableSubmit"/>.
        /// </summary>
        internal static void WarnUnreadableLongPressSubmit(Control control)
        {
            if (s_warnedLongPressSubmit) return;
            s_warnedLongPressSubmit = true;
            PromptUGUI.Application.UILog.Warn(control,
                "A Submit on a long-press button clicked at once: the current input module's Submit key cannot be read, so " +
                "a long press by Submit is not available. Set UI.Navigation.SubmitHeldProbe for a custom input module.");
        }

        /// <summary>
        /// Drops every hold without a word — no cue, no event (test isolation). <c>UI.ResetForTests</c> calls it before it tears
        /// the Screens down, so their buttons find nothing to report.
        /// </summary>
        internal static void ResetForTests()
        {
            var walk = BeginWalk();
            for (var i = 0; i < walk.Count; i++) walk[i].ClearSilently();
            EndWalk(walk);
            s_active.Clear();
            s_walkDepth = 0;
            s_warnedSubmit = false;
            s_warnedLongPressSubmit = false;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            s_active.Clear();
            s_scratch.Clear();
            s_walkDepth = 0;
            s_warnedSubmit = false;
            s_warnedLongPressSubmit = false;
            // With domain reload off the static event keeps last session's handler.
            if (s_focusHooked) UnityEngine.Application.focusChanged -= OnFocusChanged;
            s_focusHooked = false;
        }

        /// <summary>The hidden per-frame driver; Play mode only.</summary>
        [NoAutoStaticsCleanup]
        private sealed class Runner : MonoBehaviour
        {
            private static Runner s_instance;

            internal static void Ensure()
            {
                if (!UnityEngine.Application.isPlaying || s_instance != null) return;
                var go = new GameObject("[PromptUGUI] Hold") { hideFlags = HideFlags.HideAndDontSave };
                DontDestroyOnLoad(go);
                s_instance = go.AddComponent<Runner>();
            }

            private void Update() => Tick();
        }
    }
}
