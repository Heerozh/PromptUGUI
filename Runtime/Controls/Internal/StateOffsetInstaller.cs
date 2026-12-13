using System.Collections.Generic;
using UnityEngine;

namespace PromptUGUI.Controls.Internal
{
    /// <summary>
    /// Lazily installs the press/select content-offset on a state-source control (Btn / Tab / Toggle):
    /// creates a full-stretch content-holder, sweeps the control's direct children into it, and wires a
    /// <see cref="PressOffsetController"/>. Idempotent: re-run on each Variant ReSolve, reusing the holder.
    /// Returns the holder (or null when no offset was ever authored).
    /// </summary>
    internal static class StateOffsetInstaller
    {
        /// <param name="needHolder">A holder even with no offset — a <c>&lt;Btn holdShake&gt;</c> moves its content too.</param>
        internal static RectTransform Install(GameObject go, RectTransform existing, StateOffsetSet offsets,
                                              bool needHolder = false)
        {
            if (!offsets.HasAny && !needHolder && existing == null) return null;   // never authored → no holder

            var holder = EnsureHolder(go, existing);
            var ctrl = holder.GetComponent<PressOffsetController>()
                       ?? holder.gameObject.AddComponent<PressOffsetController>();
            ctrl.Configure(offsets);
            return holder;
        }

        /// <summary>
        /// The holder without the controller: what a control that DECLARES an offset makes before its children are
        /// built, so they are built straight into it instead of being moved there after the pass (spec 2026-11-30
        /// template-instance-build-cost §3.2). What the control already put on its node — a Toggle's own parts — moves
        /// in first, so the order is today's; <see cref="Install"/> later sweeps in what the pass adds and wires the
        /// controller.
        /// </summary>
        internal static RectTransform EnsureHolder(GameObject go, RectTransform existing)
        {
            var holder = existing != null ? existing : CreateHolder(go);
            SweepDirectChildrenInto(go, holder);
            return holder;
        }

        // Full-stretch RectTransform (transparent to layout — same rect as the control), à la
        // Animation's _offsetProxy. The content lives under it so one anchoredPosition shift moves all.
        private static RectTransform CreateHolder(GameObject go)
        {
            var holderGo = new GameObject("_offsetHolder", typeof(RectTransform));
            var rt = (RectTransform)holderGo.transform;
            rt.SetParent(go.transform, worldPositionStays: false);
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
            rt.pivot = new Vector2(0.5f, 0.5f);
            return rt;
        }

        // Move every direct child of `go` (except the holder and the procedural surface) into the
        // holder, preserving sibling order. Snapshot first: SetParent mutates the child list
        // mid-iteration. On ReSolve the content is already inside the holder → no-op; a child that
        // first appears later (a Variant ReSolve) is swept in then. The bg Image / PuiButton /
        // CanvasGroup are components on `go`, not children.
        //
        // The procedural surface is exempt because it is the bg Image's STAND-IN, and the Image is
        // exempt for free by being a component rather than a child. Sweeping it in gets both halves
        // wrong: it would shift with the press offset (the sprite skin's background never does — only
        // the content moves), and it lands at the END of the holder, painting over the label. That
        // second one only bites when the surface appears AFTER the holder already exists — i.e. on a
        // theme switch, never on a screen opened straight into the procedural skin, which is why
        // every test and every direct-open check missed it.
        private static void SweepDirectChildrenInto(GameObject go, RectTransform holder)
        {
            var parent = go.transform;
            var count = parent.childCount;
            var moved = new List<Transform>(count);
            for (int i = 0; i < count; i++)
            {
                var child = parent.GetChild(i);
                if (child == holder) continue;
                if (child.name == ProceduralSurface.NodeName) continue;
                // A hold fill is part of the background for the same reasons (spec 2026-12-13-btn-hold §8.1).
                if (child.name == HoldFillLayer.NodeName) continue;
                moved.Add(child);
            }
            foreach (var child in moved)
                child.SetParent(holder, worldPositionStays: false);
        }
    }
}
