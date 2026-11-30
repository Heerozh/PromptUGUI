namespace PromptUGUI.Controls.Internal
{
    /// <summary>
    /// A control whose content moves in a press / select offset holder (<see cref="StateOffsetInstaller"/>): Btn, Tab,
    /// Toggle. <c>ScreenInstantiator</c> asks for the holder before it builds the children of a node that declares an
    /// offset, so they are built straight into it (spec 2026-11-30 template-instance-build-cost §3.2).
    /// </summary>
    internal interface IStateOffsetHost
    {
        public void EnsureOffsetHolder();
    }
}
