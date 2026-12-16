using System;
using System.Collections.Generic;

namespace PromptUGUI.Controls.Internal
{
    /// <summary>
    /// One <c>ScrollList.BindItems</c> call as the list sees it — through indices only (spec
    /// 2026-09-29-scrolllist-virtualization §5.5). <c>Accept</c> validates a push, takes a snapshot of it and
    /// says where each of its items came from; the list then binds row by row with <see cref="TryBind"/>.
    /// Keys never leave the generic half, so a value-type id never boxes.
    /// </summary>
    internal interface IItemBinding
    {
        /// <summary>Items in the last accepted push.</summary>
        public int Count { get; }

        /// <summary>The row type the bind callback expects — for the cast error message.</summary>
        public Type SlotType { get; }

        /// <summary>
        /// Binds item <paramref name="index"/> of the last accepted push onto <paramref name="row"/>;
        /// false (and nothing bound) when the row is not a <see cref="SlotType"/>.
        /// </summary>
        public bool TryBind(IControl row, int index);

        /// <summary>
        /// A drag-reorder moved row <paramref name="from"/> to <paramref name="to"/> (insert index after removal):
        /// moves the item with it, so the snapshot still says which item each row shows (spec 2026-10-19 §5.5).
        /// </summary>
        public void Move(int from, int to);

        /// <summary>Re-pushes the host's last push through <paramref name="list"/>'s current sort (spec 2026-12-09-scrolllist-table §5.7).</summary>
        public void Resort(ScrollList list);

        /// <summary>Whether this binding picks a row template per item (spec 2026-12-16-virtual-list-rows §3.1).</summary>
        public bool PicksTemplates { get; }

        /// <summary>
        /// The row template item <paramref name="index"/> of the last accepted push asked for: its index in the list's
        /// <c>itemTemplate</c>, 0 (the first) for every item when the binding does not pick templates.
        /// </summary>
        public int KindOf(int index);

        /// <summary>
        /// Reads every item's template again against <paramref name="templates"/> (the list's <c>itemTemplate</c> changed):
        /// a name it does not list falls back to the first template. Returns the first such name, or null.
        /// </summary>
        public string ResolveKinds(RowTemplates templates);
    }

    /// <summary>The key → index table of a keyed binding's last accepted push.</summary>
    internal interface IKeyIndex<in TKey>
    {
        public bool TryGetIndex(TKey key, out int index);
    }

    internal abstract class ItemBinding<T, TSlot> : IItemBinding where TSlot : class, IControl
    {
        private readonly Action<TSlot, T> _bind;

        // The row template each item of the last accepted push asked for (an index into the list's itemTemplate), and the
        // spare table the next push is validated into. Both null without a template selector: every item is template 0.
        private readonly Func<T, string> _template;
        private int[] _kinds;
        private int[] _nextKinds;

        // Snapshot of the last accepted push (VIR-P8): a virtual list binds lazily while it scrolls, so
        // a host that edits the list it pushed must not be able to shift what a row shows or index past
        // its end. Reused across pushes — no steady-state allocation.
        private readonly List<T> _items = new();

        protected ItemBinding(Action<TSlot, T> bind, Func<T, string> template)
        {
            _bind = bind ?? throw new ArgumentNullException(nameof(bind));
            _template = template;
        }

        public int Count => _items.Count;

        public Type SlotType => typeof(TSlot);

        /// <summary>
        /// Whether a push says which row shows which item (by key). Without keys a re-bound row may show another item, so a hold
        /// on it cannot go on (spec 2026-12-13-btn-hold HOLD-D9).
        /// </summary>
        internal virtual bool Keyed => false;

        // The host's own order of the last push, kept once the list sorts (spec 2026-12-09-scrolllist-table §5.7): the
        // default order, every column's tie breaker, and what a sort change re-pushes; the sorted order is written into
        // SortBuffer. Both stay null for a list that never sorts.
        internal List<T> HostOrder;
        internal List<T> SortBuffer;

        /// <summary>The last accepted push, in the order the list shows it.</summary>
        internal IReadOnlyList<T> Items => _items;

        public void Resort(ScrollList list) => list.Resort(this);

        public bool PicksTemplates => _template != null;

        public int KindOf(int index) => _kinds == null ? 0 : _kinds[index];

        public string ResolveKinds(RowTemplates templates)
        {
            if (_template == null) return null;
            string unknown = null;
            Grow(ref _kinds, _items.Count);
            for (var i = 0; i < _items.Count; i++)
            {
                var name = _template(_items[i]);
                var kind = templates != null ? templates.IndexOf(name) : string.IsNullOrEmpty(name) ? 0 : -1;
                if (kind < 0)
                {
                    unknown ??= name;
                    kind = 0;
                }
                _kinds[i] = kind;
            }
            return unknown;
        }

        /// <summary>
        /// Runs the template selector once per item into the spare table: an item that asks for a template
        /// <paramref name="templates"/> does not list throws, before anything about the last accepted push changes.
        /// </summary>
        protected void PrepareKinds(IReadOnlyList<T> items, RowTemplates templates)
        {
            if (_template == null) return;
            Grow(ref _nextKinds, items.Count);
            for (var j = 0; j < items.Count; j++)
            {
                var name = _template(items[j]);
                var kind = templates != null ? templates.IndexOf(name) : string.IsNullOrEmpty(name) ? 0 : -1;
                if (kind < 0)
                    throw new ArgumentException(
                        $"BindItems template: item {j} asked for '{name}', which itemTemplate does not list " +
                        $"({templates?.Describe() ?? "no templates"}) — return one of those names, or null for the first.");
                _nextKinds[j] = kind;
            }
        }

        /// <summary>The kinds <see cref="PrepareKinds"/> validated become the last accepted push's.</summary>
        protected void CommitKinds()
        {
            if (_template != null) (_kinds, _nextKinds) = (_nextKinds, _kinds);
        }

        public bool TryBind(IControl row, int index)
        {
            if (row is not TSlot slot) return false;
            _bind(slot, _items[index]);
            return true;
        }

        public virtual void Move(int from, int to)
        {
            var item = _items[from];
            _items.RemoveAt(from);
            _items.Insert(to, item);
            if (_kinds == null || from == to) return;
            var kind = _kinds[from];
            if (from < to) Array.Copy(_kinds, from + 1, _kinds, from, to - from);
            else Array.Copy(_kinds, to, _kinds, to + 1, from - to);
            _kinds[to] = kind;
        }

        /// <summary>Where index <paramref name="i"/> lands when the item at <paramref name="from"/> moves to <paramref name="to"/>.</summary>
        protected static int Moved(int i, int from, int to)
        {
            if (i == from) return to;
            if (from < to && i > from && i <= to) return i - 1;
            if (to < from && i >= to && i < from) return i + 1;
            return i;
        }

        /// <summary>
        /// Validates <paramref name="items"/> and takes a snapshot of it. <paramref name="newToOld"/> is grown
        /// as needed; its first <c>items.Count</c> entries become, for each new item, its index in the push
        /// that produced the rows the list shows now (<paramref name="previous"/>, which had
        /// <paramref name="previousCount"/> items), or −1 for an item that is new. An invalid push throws
        /// before anything is taken — the binding still describes the last accepted push.
        /// </summary>
        /// <param name="templates">The list's row templates, for a binding that picks one per item (spec
        /// 2026-12-16-virtual-list-rows §3.1); null for none.</param>
        public abstract void Accept(IReadOnlyList<T> items, IItemBinding previous, int previousCount,
                                    ref int[] newToOld, RowTemplates templates = null);

        protected void Take(IReadOnlyList<T> items)
        {
            _items.Clear();
            // Indexed copy, not AddRange: an IReadOnlyList is not necessarily an ICollection, and the
            // enumerator path would allocate on every push.
            for (var i = 0; i < items.Count; i++) _items.Add(items[i]);
        }

        protected static void Grow(ref int[] map, int count)
        {
            if (map != null && map.Length >= count) return;
            var size = map == null || map.Length == 0 ? 16 : map.Length;
            while (size < count) size *= 2;
            map = new int[size];
        }

        protected static void MapByPosition(int count, int previousCount, int[] map)
        {
            for (var j = 0; j < count; j++) map[j] = j < previousCount ? j : -1;
        }
    }

    /// <summary>No key: item j is bound onto row j (the 2026-09-14 row-reuse contract).</summary>
    internal sealed class PositionalBinding<T, TSlot> : ItemBinding<T, TSlot> where TSlot : class, IControl
    {
        public PositionalBinding(Action<TSlot, T> bind, Func<T, string> template = null) : base(bind, template) { }

        public override void Accept(IReadOnlyList<T> items, IItemBinding previous, int previousCount,
                                    ref int[] newToOld, RowTemplates templates = null)
        {
            PrepareKinds(items, templates);
            Grow(ref newToOld, items.Count);
            MapByPosition(items.Count, previousCount, newToOld);
            CommitKinds();
            Take(items);
        }
    }

    /// <summary>
    /// Rows follow their items by key. The previous push is matched by key whenever it came from ANY keyed
    /// binding with the same key type (VIR-P4) — the common host shape is a fresh
    /// <c>BindItems(Observable.Return(list), …, key)</c> per push, where "the same binding object" would
    /// never hold. A null or duplicate key rejects the whole push.
    /// </summary>
    internal sealed class KeyedBinding<T, TSlot, TKey> : ItemBinding<T, TSlot>, IKeyIndex<TKey>
        where TSlot : class, IControl
    {
        private readonly Func<T, TKey> _key;

        // Two tables, swapped per accepted push: _current answers IKeyIndex for the last accepted push
        // while the next one is validated into _next.
        private Dictionary<TKey, int> _current = new();
        private Dictionary<TKey, int> _next = new();
        private TKey[] _keys = new TKey[16];

        public KeyedBinding(Action<TSlot, T> bind, Func<T, TKey> key, Func<T, string> template = null)
            : base(bind, template) =>
            _key = key ?? throw new ArgumentNullException(nameof(key));

        internal override bool Keyed => true;

        public bool TryGetIndex(TKey key, out int index) => _current.TryGetValue(key, out index);

        public override void Move(int from, int to)
        {
            base.Move(from, to);
            // Re-indexed through the spare table: a value cannot be written while the table is enumerated, and
            // the key delegate is not run again.
            _next.Clear();
            foreach (var kv in _current) _next.Add(kv.Key, Moved(kv.Value, from, to));
            (_current, _next) = (_next, _current);
            _next.Clear();
        }

        public override void Accept(IReadOnlyList<T> items, IItemBinding previous, int previousCount,
                                    ref int[] newToOld, RowTemplates templates = null)
        {
            var n = items.Count;
            if (_keys.Length < n) _keys = new TKey[Math.Max(n, _keys.Length * 2)];

            // Validate first: the key delegate runs exactly once per item, and nothing is taken until
            // every key has passed.
            _next.Clear();
            for (var j = 0; j < n; j++)
            {
                var k = _key(items[j]);
                if (k == null)
                {
                    Array.Clear(_keys, 0, j);
                    throw new ArgumentException(
                        $"BindItems key: item {j} has a null key — every item needs a unique, non-null key.");
                }
                if (_next.TryGetValue(k, out var first))
                {
                    Array.Clear(_keys, 0, j);
                    throw new ArgumentException(
                        $"BindItems key: items {first} and {j} share the key '{k}' — keys must be unique within one push.");
                }
                _next.Add(k, j);
                _keys[j] = k;
            }
            try
            {
                PrepareKinds(items, templates);
            }
            catch
            {
                Array.Clear(_keys, 0, n);
                throw;
            }

            Grow(ref newToOld, n);
            if (previous is IKeyIndex<TKey> index)
            {
                // previous may be this binding: _current still holds the last accepted push here.
                for (var j = 0; j < n; j++)
                    newToOld[j] = index.TryGetIndex(_keys[j], out var o) && o < previousCount ? o : -1;
            }
            else
            {
                MapByPosition(n, previousCount, newToOld);
            }

            (_current, _next) = (_next, _current);
            CommitKinds();
            Take(items);
            Array.Clear(_keys, 0, n);   // keys may be references; do not keep them alive
        }
    }
}
