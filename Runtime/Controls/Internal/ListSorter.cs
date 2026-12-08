using System;
using System.Collections.Generic;
using R3;

namespace PromptUGUI.Controls.Internal
{
    /// <summary>
    /// The sort of one <see cref="ScrollList"/> (spec 2026-12-09-scrolllist-table §5.7): a value per column, registered by
    /// the host (the library does not know the items), and the current <see cref="ListSort"/>.
    /// <para><b>Stable on the host's order.</b> Only the sorting column is compared; items with equal values keep the order
    /// the host pushed them in, in both directions. The host's order is so the default order and every column's tie
    /// breaker: a host that pushes "by level, then by score" gets exactly that back when "level" is sorted descending.</para>
    /// <para>Sorting is an index sort over values read once per push — <c>O(N log N)</c>, no per-comparison selector calls.</para>
    /// </summary>
    internal sealed class ListSorter : IDisposable
    {
        private interface IKey
        {
            public Type ItemType { get; }
        }

        private interface IKey<in T> : IKey
        {
            public void Sort(IReadOnlyList<T> items, int[] index, int count, bool descending);
        }

        private sealed class Key<T, TValue> : IKey<T>
        {
            private readonly Func<T, TValue> _value;
            private readonly IComparer<TValue> _comparer;
            private TValue[] _values = Array.Empty<TValue>();

            public Key(Func<T, TValue> value, IComparer<TValue> comparer)
            {
                _value = value;
                _comparer = comparer ?? Comparer<TValue>.Default;
            }

            public Type ItemType => typeof(T);

            public void Sort(IReadOnlyList<T> items, int[] index, int count, bool descending)
            {
                if (_values.Length < count) _values = new TValue[Math.Max(count, _values.Length * 2)];
                var values = _values;
                for (var i = 0; i < count; i++) values[i] = _value(items[i]);
                var comparer = _comparer;
                Array.Sort(index, 0, count, Comparer<int>.Create((a, b) =>
                {
                    var c = comparer.Compare(values[a], values[b]);
                    if (descending) c = -c;
                    return c != 0 ? c : a.CompareTo(b);   // ties: the host's order, both ways
                }));
                Array.Clear(values, 0, count);   // do not keep the items' values alive
            }
        }

        private readonly Dictionary<string, IKey> _keys = new();
        private readonly ReactiveProperty<ListSort> _state = new(ListSort.None);
        private int[] _index = Array.Empty<int>();

        /// <summary>The current sort.</summary>
        public ListSort State => _state.Value;

        /// <summary>The current sort on subscribe, then every change (equal values are not repeated).</summary>
        public Observable<ListSort> OnChanged => _state;

        /// <summary>Registers (or replaces) the value column <paramref name="cell"/> sorts by.</summary>
        public void Register<T, TValue>(string cell, Func<T, TValue> value, IComparer<TValue> comparer)
        {
            if (string.IsNullOrEmpty(cell)) throw new ArgumentException("a sort key needs the column's cell name", nameof(cell));
            _keys[cell] = new Key<T, TValue>(value ?? throw new ArgumentNullException(nameof(value)), comparer);
        }

        public bool HasKey(string cell) => cell != null && _keys.ContainsKey(cell);

        /// <summary>Sets the sort; true when it changed.</summary>
        public bool Set(ListSort sort)
        {
            if (sort == _state.Value) return false;
            _state.Value = sort;
            return true;
        }

        /// <summary>
        /// What a click on column <paramref name="cell"/>'s header does: sort by it in its <paramref name="first"/> direction,
        /// or the other way when it already sorts the list. True when the sort changed.
        /// </summary>
        public bool Toggle(string cell, SortDirection first)
        {
            var now = _state.Value;
            var next = now.Cell == cell
                ? new ListSort(cell, now.Direction == SortDirection.Ascending ? SortDirection.Descending : SortDirection.Ascending)
                : new ListSort(cell, first);
            return Set(next);
        }

        /// <summary>
        /// The items in the current sort: <paramref name="items"/> itself when the list is not sorted, or when the sorting
        /// column has no value registered (<paramref name="missingKey"/> is then that column) — else
        /// <paramref name="buffer"/>, refilled. Throws when the sorting column's value was registered for another item type.
        /// </summary>
        public IReadOnlyList<T> Apply<T>(IReadOnlyList<T> items, List<T> buffer, out string missingKey)
        {
            missingKey = null;
            var sort = _state.Value;
            if (!sort.IsSorted || items == null) return items;
            if (!_keys.TryGetValue(sort.Cell, out var key))
            {
                missingKey = sort.Cell;
                return items;
            }
            if (key is not IKey<T> typed)
                throw new InvalidOperationException(
                    $"SortKey '{sort.Cell}' was registered for {key.ItemType.Name}, but BindItems pushes {typeof(T).Name} — " +
                    "register the sort keys with the item type the list is bound to.");

            var count = items.Count;
            if (_index.Length < count) _index = new int[Math.Max(count, _index.Length * 2)];
            for (var i = 0; i < count; i++) _index[i] = i;
            typed.Sort(items, _index, count, sort.Direction == SortDirection.Descending);
            buffer.Clear();
            for (var i = 0; i < count; i++) buffer.Add(items[_index[i]]);
            return buffer;
        }

        public void Dispose() => _state.Dispose();
    }
}
