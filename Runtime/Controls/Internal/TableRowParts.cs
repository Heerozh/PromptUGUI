using UnityEngine;

namespace PromptUGUI.Controls.Internal
{
    /// <summary>
    /// What a table made of one row (spec 2026-12-09-scrolllist-table §5.3), kept on the row's root so it lives and dies
    /// with the row — through the pool, recycling, and destruction. A row is made over once; finding this on it means it
    /// already was.
    /// </summary>
    [DisallowMultipleComponent]
    internal sealed class TableRowParts : MonoBehaviour
    {
        /// <summary>Where the strip and the frozen slots live: the row root's child host (a press-offset holder, or the root).</summary>
        internal RectTransform Host;

        /// <summary>Clips the scrolled cells to the part of the row right of the frozen columns (a <c>RectMask2D</c>).</summary>
        internal RectTransform Strip;

        /// <summary>The scrolled columns' slots; moved by the horizontal offset.</summary>
        internal RectTransform Inner;

        /// <summary>One slot per column, in column order; a frozen one under <see cref="Host"/>, the others under <see cref="Inner"/>.</summary>
        internal RectTransform[] Slots;

        /// <summary>The table layout this row was last placed for; a parked row placed for an older one is placed again when it returns.</summary>
        internal int Version = -1;
    }
}
