using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;

namespace PromptUGUI.Controls.Internal
{
    /// <summary>
    /// The controls that draw text in the locale's font (<see cref="FontApplier"/>): a locale switch applies the new
    /// font to every one of them (<see cref="ApplyAll"/>, just before <c>UI.Locale.Changed</c>'s own handlers run).
    /// <para>One set the switch walks, instead of a subscription to <c>UI.Locale.Changed</c> per control. A
    /// multicast delegate copies its whole invocation list on every <c>+=</c> and <c>-=</c>, so each text control a
    /// Screen built cost time and garbage in proportion to every text control alive, and to every one a destroyed
    /// subtree had left subscribed. Adding and removing here is O(1) and allocates nothing.</para>
    /// <para>A control leaves in its <c>Dispose</c>. One destroyed without it (its scene unloaded under an open
    /// Screen) is dropped by the next switch, or by the sweep that runs whenever the set has doubled since the
    /// last one, so the dead never outnumber the living for long.</para>
    /// </summary>
    [NoAutoStaticsCleanup]
    internal static class LocaleFonts
    {
        private const int MinSweep = 256;

        private static readonly HashSet<Control> s_controls = new();
        private static int s_sweepAt = MinSweep;

        internal static int Count => s_controls.Count;

        internal static void Add(Control control)
        {
            if (!s_controls.Add(control)) return;
            if (s_controls.Count >= s_sweepAt) Sweep();
        }

        internal static void Remove(Control control) => s_controls.Remove(control);

        /// <summary>
        /// The locale changed: every control still alive applies its font again. A control that throws is reported
        /// and the rest still get theirs.
        /// </summary>
        internal static void ApplyAll()
        {
            // Walked from a copy: applying a font can build or dispose text (a TMP fallback, a re-measured label).
            // A switch is rare; the copy is not worth pooling.
            foreach (var control in new List<Control>(s_controls))
            {
                if (control.GameObject == null)
                {
                    s_controls.Remove(control);
                    continue;
                }
                try { control.ApplyLocaleFont(); }
                catch (System.Exception e)
                {
                    Application.UILog.Error(control, $"[PromptUGUI] applying the locale font failed: {e}");
                }
            }
        }

        private static void Sweep()
        {
            s_controls.RemoveWhere(IsDead);
            s_sweepAt = System.Math.Max(MinSweep, s_controls.Count * 2);
        }

        private static bool IsDead(Control control) => control.GameObject == null;

        internal static void ResetForTests()
        {
            s_controls.Clear();
            s_sweepAt = MinSweep;
        }
    }
}
