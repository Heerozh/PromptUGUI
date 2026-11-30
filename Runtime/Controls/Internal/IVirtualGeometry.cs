namespace PromptUGUI.Controls.Internal
{
    /// <summary>
    /// What a virtual <c>&lt;ScrollList&gt;</c>'s window sync asks of its geometry, whatever the list's shape (spec
    /// 2026-11-30-scrolllist-grid-virtualization §5.1): a single column measures its rows and estimates the rest
    /// (<see cref="VirtualLayoutModel"/>), a grid knows every cell exactly (<see cref="VirtualGridModel"/>). Offsets are
    /// distances from Content's top edge; the window is an item range.
    /// </summary>
    internal interface IVirtualGeometry
    {
        public int Count { get; }

        /// <summary>The whole list's height, padding included.</summary>
        public float Total { get; }

        /// <summary>Distance from Content's top edge to where item <paramref name="i"/> starts.</summary>
        public float OffsetOf(int i);

        /// <summary>The item at <paramref name="y"/>, clamped to the first / last one; −1 when empty.</summary>
        public int IndexAt(float y);

        /// <summary>The items that intersect <c>(top, bottom)</c>; at least one while not empty.</summary>
        public bool TryWindow(float top, float bottom, out int first, out int last);
    }
}
