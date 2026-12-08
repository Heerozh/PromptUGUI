using System;
using System.Collections.Generic;

namespace PromptUGUI.Controls.Internal
{
    /// <summary>
    /// Where the columns of a table go (spec 2026-12-09-scrolllist-table §5.1): pure arithmetic, shared by the header
    /// and every row so the two can never disagree.
    /// <para>The first <c>frozen</c> columns stay put: they are laid out from x = 0 of the row. The rest scroll: they are
    /// laid out from x = 0 of the row's scrolled strip, which starts where the frozen columns end (<see cref="FrozenWidth"/>).
    /// A hidden column is 0 wide and takes no share of the extra width; it still counts towards <c>frozen</c>.</para>
    /// <para>Widths never shrink below what was declared: when the row is narrower than all the columns, the scrolled
    /// part scrolls (<see cref="MaxOffset"/>). When it is wider, the extra width goes to the columns that <c>grow</c>, in
    /// proportion (CSS <c>flex-grow</c>); with no column that grows it stays empty on the right.</para>
    /// </summary>
    internal sealed class TableLayoutModel
    {
        internal struct ColumnInput
        {
            public float Width;
            public float Grow;
            public bool Hidden;

            public ColumnInput(float width, float grow = 0f, bool hidden = false)
            {
                Width = width;
                Grow = grow;
                Hidden = hidden;
            }
        }

        internal struct ColumnPlace
        {
            /// <summary>True for one of the first <c>frozen</c> columns: placed in the row, not in its scrolled strip.</summary>
            public bool Frozen;

            /// <summary>Left edge: from the row's left edge for a frozen column, from the strip's left edge otherwise.</summary>
            public float X;

            public float Width;
        }

        private readonly List<ColumnPlace> _places = new();

        /// <summary>One entry per column, in declaration order.</summary>
        public IReadOnlyList<ColumnPlace> Places => _places;

        /// <summary>How many of the leading columns are frozen, clamped to the column count.</summary>
        public int Frozen { get; private set; }

        /// <summary>The width available to the columns: the row's width.</summary>
        public float Available { get; private set; }

        /// <summary><c>F</c>: the frozen columns together — where the scrolled strip starts.</summary>
        public float FrozenWidth { get; private set; }

        /// <summary><c>S</c>: the scrolled columns together — the width of the strip's content.</summary>
        public float ScrollWidth { get; private set; }

        /// <summary>The visible width of the scrolled strip: what is left of the row beside the frozen columns.</summary>
        public float ScrollViewWidth => Math.Max(0f, Available - FrozenWidth);

        /// <summary>How far the scrolled columns can move left: 0 when they fit.</summary>
        public float MaxOffset => Math.Max(0f, ScrollWidth - ScrollViewWidth);

        public void Solve(IReadOnlyList<ColumnInput> columns, int frozen, float available)
        {
            _places.Clear();
            var count = columns?.Count ?? 0;
            Frozen = Math.Max(0, Math.Min(frozen, count));
            Available = Math.Max(0f, available);

            var declared = 0f;
            var growSum = 0f;
            for (var i = 0; i < count; i++)
            {
                var c = columns[i];
                if (c.Hidden) continue;
                declared += Math.Max(0f, c.Width);
                if (c.Grow > 0f) growSum += c.Grow;
            }
            var extra = Math.Max(0f, Available - declared);

            float frozenX = 0f, scrollX = 0f;
            for (var i = 0; i < count; i++)
            {
                var c = columns[i];
                var width = 0f;
                if (!c.Hidden)
                {
                    width = Math.Max(0f, c.Width);
                    if (extra > 0f && growSum > 0f && c.Grow > 0f) width += extra * c.Grow / growSum;
                }
                var isFrozen = i < Frozen;
                var place = new ColumnPlace { Frozen = isFrozen, Width = width };
                if (isFrozen)
                {
                    place.X = frozenX;
                    frozenX += width;
                }
                else
                {
                    place.X = scrollX;
                    scrollX += width;
                }
                _places.Add(place);
            }
            FrozenWidth = frozenX;
            ScrollWidth = scrollX;
        }
    }
}
