namespace PromptUGUI.IR
{
    /// <summary>
    /// The runtime lint passes recorded on an <see cref="ElementNode"/> once they have run (spec 2026-11-30
    /// template-instance-build-cost §3.3).
    /// </summary>
    [System.Flags]
    internal enum RuntimeLintPass
    {
        None = 0,

        /// <summary>The layout-group child rules, with the node in a layout group.</summary>
        AsLayoutChild = 1,

        /// <summary>The same rules with the node outside one: the only check that depends on where the node is put.</summary>
        AsFreeChild = 2,

        /// <summary>The per-tag and universal rules <c>ScreenInstantiator</c> runs on the node itself.</summary>
        Self = 4,

        /// <summary>The rules <c>ScreenInstantiator</c> runs on the node and each of its children.</summary>
        Children = 8,

        /// <summary><c>ControlAttributeApplier</c>'s hard errors — recorded only when they passed.</summary>
        HardErrors = 16,
    }
}
