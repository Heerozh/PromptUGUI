using System.Collections.Generic;
using System.Globalization;
using PromptUGUI.IR;
using Unity.Scripting.LifecycleManagement;

namespace PromptUGUI.Lint
{
    /// <summary>
    /// A table — a <c>&lt;ScrollList&gt;</c> with <c>&lt;Column&gt;</c> children (spec 2026-12-09-scrolllist-table §4.3).
    /// <para>The list's and the columns' declarations are per-node rules (<see cref="CheckList"/>,
    /// <see cref="CheckColumn"/>, <see cref="CheckColumnValues"/>); a column's placement needs its parent
    /// (<see cref="CheckOutside"/>); the row template is reached through <c>itemTemplate</c>, which only the expanded
    /// document resolves (<see cref="CheckRows"/>). The CLI reports errors. At runtime the same codes are warnings:
    /// <c>ScreenInstantiator</c> mirrors the declarations, a column's setters say what they do with a value they cannot
    /// use, and the list warns once for a row it cannot make over and for a sort with no key.</para>
    /// </summary>
    [NoAutoStaticsCleanup]
    public static class TableRules
    {
        public const string OutsideCode = "PUI-TABLE-OUTSIDE";
        public const string ModeCode = "PUI-TABLE-MODE";
        public const string TemplateCode = "PUI-TABLE-TEMPLATE";
        public const string ColumnCode = "PUI-TABLE-COLUMN";
        public const string ColumnLayoutCode = "PUI-TABLE-COLUMN-LAYOUT";
        public const string RowLayoutCode = "PUI-TABLE-ROW-LAYOUT";
        public const string CellCode = "PUI-TABLE-CELL";
        public const string FrozenCode = "PUI-TABLE-FROZEN";
        public const string SortByCode = "PUI-TABLE-SORTBY";

        /// <summary>Runtime only: the list is sorted by a column no <c>SortKey</c> was registered for (the keys are C#).</summary>
        public const string SortKeyCode = "PUI-TABLE-SORTKEY";

        public const string ColumnTag = "Column";
        public const string ListTag = "ScrollList";

        /// <summary>The list decides a column's geometry; these never reach it.</summary>
        private static readonly string[] LayoutAttrs = { "anchor", "margin", "size", "height" };

        /// <summary>A row's cells move out of its root into the column slots: the root has to position them freely.</summary>
        private static readonly HashSet<string> RowLayoutTags = new() { "VStack", "HStack", "Grid" };

        /// <summary>A <c>&lt;ScrollList&gt;</c> with a <c>&lt;Column&gt;</c> child: it is built as a table.</summary>
        public static bool IsTable(ElementNode n)
        {
            if (n == null || n.Tag != ListTag) return false;
            foreach (var c in n.Children)
                if (c.Tag == ColumnTag) return true;
            return false;
        }

        // ───── the list ─────

        /// <summary>MODE, TEMPLATE, FROZEN, SORTBY, and two columns with one cell — on a table list.</summary>
        public static IEnumerable<LintIssue> CheckList(ElementNode n, StyleAttributeView styles = null)
        {
            if (!IsTable(n)) yield break;
            styles ??= StyleAttributeView.Empty;
            var columns = ColumnsOf(n);

            // Two columns with one cell: both would claim the same cell, and the second finds it gone.
            var cells = new HashSet<string>();
            foreach (var c in columns)
            {
                if (!c.Attributes.TryGetValue("cell", out var cell) || string.IsNullOrEmpty(cell) || IsPlaceholder(cell))
                    continue;
                if (!cells.Add(cell))
                    yield return new LintIssue(
                        ColumnCode, c.Tag, c.Id,
                        $"<ScrollList id='{n.Id}'>: a second <Column cell='{cell}'> — each column takes the row's cell with " +
                        "that id, so a cell can belong to one column only. Give the column its own cell.")
                        .WithSource(c.OriginSrc, c.Line, c.InvokedAt);
            }

            // A class the CLI cannot see may supply what follows.
            if (styles.IsUncertain(n)) yield break;

            var clash = ModeClash(n, styles);
            if (clash != null)
                yield return new LintIssue(
                    ModeCode, n.Tag, n.Id,
                    $"<ScrollList id='{n.Id}'>: a table (it has <Column> children) cannot {clash}. A table is one vertical " +
                    "list of rows whose cells line up in columns; drop the attribute, or drop the columns.");

            if (!styles.Declares(n, "itemTemplate"))
                yield return new LintIssue(
                    TemplateCode, n.Tag, n.Id,
                    $"<ScrollList id='{n.Id}'>: a table needs itemTemplate= — its rows are instances of one template, whose " +
                    "root's children are the cells the columns name. Static rows alone are only a preview.");

            // One template (spec 2026-12-16-virtual-list-rows §4): the columns line up the cells of that template's rows.
            styles.Resolve(n, "itemTemplate", out var itemTemplate, out var itemTemplateVariants);
            foreach (var (attr, value) in Values("itemTemplate", itemTemplate, itemTemplateVariants))
            {
                if (PromptUGUI.Template.ItemTemplateNames.Split(value).Length <= 1) continue;
                yield return new LintIssue(
                    TemplateCode, n.Tag, n.Id,
                    $"<ScrollList id='{n.Id}'>: {attr}=\"{value}\" lists several row templates — a table takes one: its columns " +
                    "line up the cells of that template's rows.");
            }

            styles.Resolve(n, "frozenColumns", out var frozen, out var frozenVariants);
            foreach (var (attr, value) in Values("frozenColumns", frozen, frozenVariants))
            {
                if (IsPlaceholder(value)) continue;
                var ok = int.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var count);
                if (ok && count >= 0 && count <= columns.Count) continue;
                yield return new LintIssue(
                    FrozenCode, n.Tag, n.Id,
                    $"<ScrollList id='{n.Id}'>: {attr}=\"{value}\" is not a number of columns from 0 to {columns.Count} — " +
                    "it counts the leading columns that do not scroll sideways.");
            }

            styles.Resolve(n, "sortBy", out var sortBy, out var sortByVariants);
            foreach (var (attr, value) in Values("sortBy", sortBy, sortByVariants))
            {
                if (string.IsNullOrWhiteSpace(value) || IsPlaceholder(value)) continue;
                var column = FindColumn(columns, value.Trim());
                if (column == null)
                    yield return new LintIssue(
                        SortByCode, n.Tag, n.Id,
                        $"<ScrollList id='{n.Id}'>: {attr}=\"{value}\" is not the cell of any <Column> — sortBy names the " +
                        "column to sort by at first, by its cell.");
                else if (!IsSortable(column))
                    yield return new LintIssue(
                        SortByCode, n.Tag, n.Id,
                        $"<ScrollList id='{n.Id}'>: {attr}=\"{value}\" names a column without sort= (or sort=\"none\") — the " +
                        "first sort takes its direction from the column. Give the column sort=\"asc\" or sort=\"desc\".");
            }
        }

        // What a table cannot also be, or null: the first one found.
        private static string ModeClash(ElementNode n, StyleAttributeView styles)
        {
            if (ScrollListRules.DeclaresGrid(n, styles)) return "be a grid (columns=)";
            if (Any(n, styles, "direction", v => v.Trim() == "horizontal"))
                return "scroll sideways as a list (direction=\"horizontal\") — the table scrolls its columns sideways itself";
            if (Any(n, styles, "reorder", IsTrue)) return "reorder its rows by drag (reorder=) — it sorts by its headers";
            if (Any(n, styles, "height", v => v.Trim() == "hug"))
                return "hug its rows (height=\"hug\") — it needs a viewport to scroll in both ways";
            return null;
        }

        // ───── a column ─────

        /// <summary>
        /// COLUMN-LAYOUT, and the COLUMN declarations nothing at runtime would say: no <c>cell</c>, no <c>width</c>, a
        /// <c>width</c> that is not a number. Runtime and CLI.
        /// </summary>
        public static IEnumerable<LintIssue> CheckColumn(ElementNode n, StyleAttributeView styles = null)
        {
            if (n == null || n.Tag != ColumnTag) yield break;
            styles ??= StyleAttributeView.Empty;

            foreach (var attr in LayoutAttrs)
                if (styles.Declares(n, attr))
                    yield return new LintIssue(
                        ColumnLayoutCode, n.Tag, n.Id,
                        $"<Column cell='{Cell(n)}'>: '{attr}' has no effect — the list places a column from its width and " +
                        "the header's height (headerHeight= on the list). Drop it.");

            if (styles.IsUncertain(n)) yield break;

            if (!styles.Declares(n, "cell"))
                yield return new LintIssue(
                    ColumnCode, n.Tag, n.Id,
                    "<Column> has no cell= — it names the row template's child that is this column's cell (and its sort key).");

            if (!styles.Declares(n, "width"))
                yield return new LintIssue(
                    ColumnCode, n.Tag, n.Id,
                    $"<Column cell='{Cell(n)}'> has no width= — a column's width is a number (dp).");
            else
            {
                styles.Resolve(n, "width", out var width, out var widthVariants);
                foreach (var (attr, value) in Values("width", width, widthVariants))
                {
                    if (IsPlaceholder(value) || IsNumber(value)) continue;
                    yield return new LintIssue(
                        ColumnCode, n.Tag, n.Id,
                        $"<Column cell='{Cell(n)}'>: {attr}=\"{value}\" is not a number — a column's width is in dp; " +
                        "for a column that takes the spare width, write a width and grow=.");
                }
            }
        }

        /// <summary>The COLUMN value grammar: <c>grow</c>, <c>sort</c>, <c>align</c>. CLI only — at runtime the setters warn.</summary>
        public static IEnumerable<LintIssue> CheckColumnValues(ElementNode n, StyleAttributeView styles = null)
        {
            if (n == null || n.Tag != ColumnTag) yield break;
            styles ??= StyleAttributeView.Empty;
            if (styles.IsUncertain(n)) yield break;

            styles.Resolve(n, "grow", out var grow, out var growVariants);
            foreach (var (attr, value) in Values("grow", grow, growVariants))
            {
                if (IsPlaceholder(value)) continue;
                if (float.TryParse(value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var g) && g >= 0f)
                    continue;
                yield return new LintIssue(
                    ColumnCode, n.Tag, n.Id,
                    $"<Column cell='{Cell(n)}'>: {attr}=\"{value}\" is not a number ≥ 0 — grow is this column's share of " +
                    "the spare width.");
            }

            foreach (var issue in OneOf(n, styles, "sort", "none / asc / desc", "none", "asc", "desc"))
                yield return issue;
            foreach (var issue in OneOf(n, styles, "align", "left / center / right", "left", "center", "right"))
                yield return issue;
        }

        private static IEnumerable<LintIssue> OneOf(ElementNode n, StyleAttributeView styles, string name, string spelled,
                                                    params string[] allowed)
        {
            styles.Resolve(n, name, out var baseValue, out var variants);
            foreach (var (attr, value) in Values(name, baseValue, variants))
            {
                if (IsPlaceholder(value)) continue;
                if (System.Array.IndexOf(allowed, value.Trim().ToLowerInvariant()) >= 0) continue;
                yield return new LintIssue(
                    ColumnCode, n.Tag, n.Id,
                    $"<Column cell='{Cell(n)}'>: {attr}=\"{value}\" is not {spelled}.");
            }
        }

        // ───── placement ─────

        /// <summary>A <c>&lt;Column&gt;</c> anywhere but directly under a <c>&lt;ScrollList&gt;</c>.</summary>
        /// <remarks>A parent the CLI cannot name — a Template invocation — is skipped: the expanded pass sees the truth.</remarks>
        public static IEnumerable<LintIssue> CheckOutside(ElementNode parent, ElementNode child)
        {
            if (child.Tag != ColumnTag || parent.Tag == ListTag) yield break;
            if (!BuiltinTags.IsBuiltin(parent.Tag)) yield break;
            yield return new LintIssue(
                OutsideCode, child.Tag, child.Id,
                $"<Column cell='{Cell(child)}'> is a column of a table — a direct child of a <ScrollList>; found under " +
                $"<{parent.Tag}>, where it is drawn as a lone header cell that sorts nothing.");
        }

        // ───── the rows (expanded document) ─────

        /// <summary>
        /// ROW-LAYOUT and CELL: the row template's root (itemTemplate's body, which only the expanded document resolves) and
        /// its direct children, against the columns.
        /// </summary>
        public static IEnumerable<LintIssue> CheckRows(UIDocument expanded)
        {
            if (expanded == null) yield break;
            foreach (var screen in expanded.Screens)
            {
                var stack = new Stack<ElementNode>();
                stack.Push(screen.Root);
                while (stack.Count > 0)
                {
                    var n = stack.Pop();
                    foreach (var c in n.Children) stack.Push(c);
                    if (!IsTable(n)) continue;
                    if (!n.Attributes.TryGetValue("itemTemplate", out var name) || string.IsNullOrEmpty(name)) continue;
                    if (!screen.Templates.TryGetValue(name, out var template) || template.Body == null) continue;
                    var root = template.Body;

                    if (RowLayoutTags.Contains(root.Tag))
                    {
                        yield return new LintIssue(
                            RowLayoutCode, n.Tag, n.Id,
                            $"<ScrollList id='{n.Id}'> itemTemplate='{name}': the row's root is a <{root.Tag}>. A table moves " +
                            "each cell out of the root into its column, so the root must position its children freely — use " +
                            "a <Frame> (or a <Btn> for a row that is clicked as a whole).")
                            .WithSource(n.OriginSrc, n.Line, n.InvokedAt);
                        continue;
                    }

                    var ids = new HashSet<string>();
                    foreach (var child in root.Children)
                        if (!string.IsNullOrEmpty(child.Id)) ids.Add(child.Id);
                    foreach (var column in ColumnsOf(n))
                    {
                        if (!column.Attributes.TryGetValue("cell", out var cell) || string.IsNullOrEmpty(cell)
                            || IsPlaceholder(cell) || ids.Contains(cell)) continue;
                        yield return new LintIssue(
                            CellCode, column.Tag, column.Id,
                            $"<Column cell='{cell}'>: the row template '{name}' has no direct child of its root with " +
                            $"id='{cell}' — the column stays empty. A cell is a direct child of the row's root; deeper " +
                            "nodes stay where they are.")
                            .WithSource(column.OriginSrc, column.Line, column.InvokedAt);
                    }
                }
            }
        }

        // ───── helpers ─────

        private static List<ElementNode> ColumnsOf(ElementNode list)
        {
            var columns = new List<ElementNode>();
            foreach (var c in list.Children)
                if (c.Tag == ColumnTag) columns.Add(c);
            return columns;
        }

        private static ElementNode FindColumn(List<ElementNode> columns, string cell)
        {
            foreach (var c in columns)
                if (c.Attributes.TryGetValue("cell", out var own) && own == cell) return c;
            return null;
        }

        private static bool IsSortable(ElementNode column)
        {
            if (!column.Attributes.TryGetValue("sort", out var sort) || sort == null) return false;
            var s = sort.Trim().ToLowerInvariant();
            return s == "asc" || s == "desc" || IsPlaceholder(sort);
        }

        private static string Cell(ElementNode n) => n.Attributes.TryGetValue("cell", out var cell) ? cell : "";

        private static bool Any(ElementNode n, StyleAttributeView styles, string attr, System.Func<string, bool> test)
        {
            styles.Resolve(n, attr, out var baseValue, out var variants);
            if (baseValue != null && test(baseValue)) return true;
            foreach (var (_, value) in variants)
                if (value != null && test(value)) return true;
            return false;
        }

        // The base value as "attr" and each variant's as "attr.variant", skipping the unset base.
        private static IEnumerable<(string Attr, string Value)> Values(
            string attr, string baseValue, IReadOnlyList<(string Variant, string Value)> variants)
        {
            if (baseValue != null) yield return (attr, baseValue);
            foreach (var (variant, value) in variants)
                if (value != null) yield return ($"{attr}.{variant}", value);
        }

        private static bool IsNumber(string value) =>
            float.TryParse(value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out _);

        private static bool IsTrue(string value) => bool.TryParse(value.Trim(), out var b) && b;

        private static bool IsPlaceholder(string value) => value != null && value.Contains("{{");
    }
}
