using System;

namespace PromptUGUI.Controls
{
    /// <summary>Which way a <see cref="ScrollList"/> is sorted by a column.</summary>
    public enum SortDirection
    {
        Ascending,
        Descending,
    }

    /// <summary>
    /// A <see cref="ScrollList"/>'s sort (spec 2026-12-09-scrolllist-table §4.2): the column whose values order the rows —
    /// named by its <c>cell</c> — and the direction. <see cref="Cell"/> null = no sort: the rows are in the order the host
    /// pushed them.
    /// </summary>
    public readonly struct ListSort : IEquatable<ListSort>
    {
        public ListSort(string cell, SortDirection direction)
        {
            Cell = string.IsNullOrEmpty(cell) ? null : cell;
            Direction = direction;
        }

        /// <summary>The sorting column's <c>cell</c>; null when the list keeps the host's order.</summary>
        public string Cell { get; }

        public SortDirection Direction { get; }

        public bool IsSorted => Cell != null;

        /// <summary>No sort: the host's order.</summary>
        public static ListSort None => default;

        public bool Equals(ListSort other) =>
            Cell == other.Cell && (Cell == null || Direction == other.Direction);

        public override bool Equals(object obj) => obj is ListSort other && Equals(other);

        public override int GetHashCode() => Cell == null ? 0 : Cell.GetHashCode() * 2 + (int)Direction;

        public static bool operator ==(ListSort a, ListSort b) => a.Equals(b);

        public static bool operator !=(ListSort a, ListSort b) => !a.Equals(b);

        public override string ToString() =>
            Cell == null ? "(none)" : Cell + (Direction == SortDirection.Ascending ? " ▲" : " ▼");
    }
}
