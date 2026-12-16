using System;

namespace PromptUGUI.Template
{
    /// <summary>
    /// The template names an <c>itemTemplate=</c> value lists (spec 2026-12-16-virtual-list-rows §3.1): separated by
    /// whitespace, the first one is the default. One place for the runtime and the lint rules that follow a list to its
    /// row templates.
    /// </summary>
    public static class ItemTemplateNames
    {
        private static readonly char[] Separators = { ' ', '\t', '\r', '\n' };

        /// <summary>The names in order; empty for a null or blank value.</summary>
        public static string[] Split(string value) =>
            string.IsNullOrWhiteSpace(value)
                ? Array.Empty<string>()
                : value.Split(Separators, StringSplitOptions.RemoveEmptyEntries);

        /// <summary>The names joined by single spaces: two spellings of the same list compare equal.</summary>
        public static string Normalize(string value) => string.Join(" ", Split(value));

        /// <summary>The first name listed twice, or null.</summary>
        public static string FirstDuplicate(string[] names)
        {
            for (var i = 1; i < names.Length; i++)
                for (var j = 0; j < i; j++)
                    if (string.Equals(names[i], names[j], StringComparison.Ordinal)) return names[i];
            return null;
        }
    }
}
