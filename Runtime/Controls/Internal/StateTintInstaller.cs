using System.Collections.Generic;
using PromptUGUI.Application;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.UI;

namespace PromptUGUI.Controls.Internal
{
    /// <summary>
    /// Installs the <see cref="StateTintReactor"/> of a state-source control on its <c>targetGraphic</c> and
    /// hands it the fan-out — every descendant <see cref="Graphic"/>, skipping <c>stateReact="false"</c>
    /// children and any nested <see cref="IStateSource"/> subtree (a deeper Btn/Tab/Toggle owns its own
    /// graphics) — then switches the Selectable transition to None so the reactor is the single source of
    /// truth. One reactor per control (spec 2026-11-30 screen-open-cost §3.4). Shared by Btn / Tab / Toggle.
    /// Idempotent: re-runs on each Variant ReSolve, reusing the reactor.
    /// </summary>
    [NoAutoStaticsCleanup]
    internal static class StateTintInstaller
    {
        // Scratch for the fan-out of one install; the reactor copies what it keeps. Main thread only.
        private static readonly List<Graphic> s_fanOut = new();

        internal static StateTintReactor Install(
            GameObject root,
            Selectable selectable,
            IReadOnlyList<IControl> children,
            StateColorSet absolutes,
            StateColorSet modulates,
            ColorSpec? selectedBase = null,
            bool selected = false,
            ColorSpec? authoredBase = null)
        {
            if (!absolutes.HasAny && !modulates.HasAny && !selectedBase.HasValue)
            {
                // Nothing to drive any more (a theme dropped every state colour): the reactor under
                // this control stands down rather than keeping the last skin's values alive.
                foreach (var g in root.GetComponentsInChildren<Graphic>(includeInactive: true))
                    g.GetComponent<StateTintReactor>()?.Detach();
                return null;
            }

            selectable.transition = Selectable.Transition.None;

            var blocked = new HashSet<GameObject>();
            foreach (var child in children)
                StateSubtree.CollectBlocked(child as Control, blocked);
            var foreign = modulates.HasAny ? ForeignTinted(root, selectable) : null;

            var target = selectable.targetGraphic;
            // A procedural surface parents its panel under the host whose Image it retired
            // (ProceduralSurface.EnsurePanel), so while the panel is the targetGraphic that host
            // Image is the one standing down. Structural, not a flag: the surface is reconciled
            // every pass and this has to follow it.
            var retired = target is ProceduralPanel panel ? panel.transform.parent : null;
            var fanOut = s_fanOut;
            fanOut.Clear();
            foreach (var g in root.GetComponentsInChildren<Graphic>(includeInactive: true))
            {
                if (blocked.Contains(g.gameObject) || ReferenceEquals(g, target)) continue;
                // Only the target carries a reactor. One on any other graphic is left from an earlier shape of
                // this control — the target before a procedural surface took over, or before it handed back —
                // and stands down: it must not keep writing colour it no longer owns.
                if (g.TryGetComponent<StateTintReactor>(out var stale)) stale.Detach();
                // The retired Image is nobody's: it draws nothing while retired.
                if (retired != null && g is UnityEngine.UI.Image && g.transform == retired) continue;
                // A hold fill's stencil graphic is never seen (spec 2026-12-13-btn-hold §8.1).
                if (HoldFillLayer.IsMaskGraphic(g)) continue;
                // The fan-out carries the multiplier only, so with no modulates there is nothing to carry. A
                // graphic another Selectable tints is left to it — see ForeignTinted.
                if (!modulates.HasAny || (foreign != null && foreign.Contains(g))) continue;
                fanOut.Add(g);
            }

            if (target == null)
            {
                fanOut.Clear();
                return null;
            }
            // Absolutes + selectedBase are the target's fill only — fanning them out would paint label/icon the
            // bg colour. The control's color= describes ITS bg.
            if (!target.TryGetComponent<StateTintReactor>(out var reactor))
                reactor = target.gameObject.AddComponent<StateTintReactor>();
            reactor.Configure(absolutes, modulates, StateTintReactor.DefaultFade, selectedBase, selected, authoredBase,
                              fanOut);
            fanOut.Clear();
            return reactor;
        }

        /// <summary>
        /// Graphics under <paramref name="root"/> whose <c>CanvasRenderer</c> colour another
        /// Selectable already drives: a nested Selectable's ColorTint target (a Slider's handle, an
        /// InputField's bg) and a uGUI Toggle's check graphic (its isOn fade). The multiplier lives
        /// on that same colour, and two writers on it overwrite each other on every transition, so
        /// those graphics are left to their Selectable. Null when there are none.
        /// </summary>
        private static HashSet<Graphic> ForeignTinted(GameObject root, Selectable own)
        {
            HashSet<Graphic> set = null;
            foreach (var s in root.GetComponentsInChildren<Selectable>(includeInactive: true))
            {
                if (s == own) continue;
                if (s.transition == Selectable.Transition.ColorTint && s.targetGraphic != null)
                    (set ??= new HashSet<Graphic>()).Add(s.targetGraphic);
                if (s is UnityEngine.UI.Toggle toggle && toggle.graphic != null)
                    (set ??= new HashSet<Graphic>()).Add(toggle.graphic);
            }
            return set;
        }
    }
}
