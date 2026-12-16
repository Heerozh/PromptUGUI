using System;
using UnityEngine;

namespace PromptUGUI.Controls.Internal
{
    /// <summary>
    /// The row templates a <c>&lt;ScrollList&gt;</c> lists in <c>itemTemplate</c> (spec 2026-12-16-virtual-list-rows §3.1), in
    /// order: index 0 is the default. A row is built from one of them and only ever shows items that ask for that one.
    /// </summary>
    internal sealed class RowTemplates
    {
        private readonly string[] _names;
        private readonly Func<RectTransform, IControl>[] _factories;

        internal RowTemplates(string[] names, Func<RectTransform, IControl>[] factories)
        {
            _names = names ?? throw new ArgumentNullException(nameof(names));
            _factories = factories;
        }

        internal int Count => _names.Length;

        internal string NameOf(int index) => _names[index];

        internal Func<RectTransform, IControl> FactoryOf(int index) => _factories[index];

        /// <summary>The index of <paramref name="name"/>; 0 for null or empty (the default template); −1 when it is not listed.</summary>
        internal int IndexOf(string name)
        {
            if (string.IsNullOrEmpty(name)) return 0;
            for (var i = 0; i < _names.Length; i++)
                if (string.Equals(_names[i], name, StringComparison.Ordinal)) return i;
            return -1;
        }

        internal string Describe() => string.Join(", ", _names);
    }
}
