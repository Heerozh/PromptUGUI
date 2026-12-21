using System.Collections.Generic;
using PromptUGUI.IR;
using Unity.Scripting.LifecycleManagement;

namespace PromptUGUI.Lint
{
    /// <summary>
    /// The lint codes of <c>&lt;Btn hold&gt;</c> (spec 2026-12-13-btn-hold §12). Pure C#; the values are judged by
    /// <see cref="HoldSyntax"/>, which the runtime setters parse with too.
    /// </summary>
    [NoAutoStaticsCleanup]
    public static class HoldRules
    {
        public const string ValueCode = HoldSyntax.ValueCode;
        public const string LongPressValueCode = HoldSyntax.LongPressValueCode;
        public const string LongPressHoldCode = "PUI-LONGPRESS-HOLD";
        public const string FillCode = "PUI-HOLD-FILL";
        public const string InertCode = "PUI-HOLD-INERT";
        public const string DragCode = "PUI-HOLD-DRAG";
        public const string NoSourceCode = "PUI-HOLD-NO-SOURCE";
        public const string ShowEdgeCode = "PUI-HOLD-SHOW-EDGE";

        private const string BtnTag = "Btn";

        /// <summary>The trigger values that follow a held <c>&lt;Btn&gt;</c> — the two states, then the three edges.</summary>
        public static readonly string[] TriggerValues = { "holding", "hold-idle", "hold-done", "hold-cancel", "hold-short" };

        private static readonly HashSet<string> s_values = new(TriggerValues);
        private static readonly HashSet<string> s_edges = new() { "hold-done", "hold-cancel", "hold-short" };
        private static readonly string[] s_onAttrs = { "on", "reverse-on" };

        /// <summary>
        /// The per-node codes: <see cref="ValueCode"/>, <see cref="FillCode"/>, <see cref="InertCode"/>, <see cref="DragCode"/>,
        /// <see cref="LongPressValueCode"/> and <see cref="LongPressHoldCode"/> on a <c>&lt;Btn&gt;</c>, <see cref="ShowEdgeCode"/>
        /// on a <c>&lt;Show&gt;</c>. None of them asks for a <c>hold</c> (D24): code, a class, a theme or a variant may turn it on.
        /// </summary>
        public static IEnumerable<LintIssue> Check(ElementNode n, StyleAttributeView styles = null)
        {
            styles ??= StyleAttributeView.Empty;
            if (n.Tag == "Show")
            {
                if (n.Attributes.TryGetValue("on", out var on) && on != null && s_edges.Contains(KindOf(on)))
                    yield return new LintIssue(ShowEdgeCode, n.Tag, n.Id,
                        $"<Show on=\"{on}\">: {KindOf(on)} is a moment in a hold, not a state a <Show> can follow. Use " +
                        "<Show on=\"holding\"> / <Show on=\"hold-idle\"> for what shows while it charges or rests, and an " +
                        "<Animation> or a <Trigger> for the moment. At runtime UI.Open throws.");
                yield break;
            }
            if (n.Tag != BtnTag) yield break;

            foreach (var (attr, value) in Values(n, styles, "hold"))
                if (!HoldSyntax.TryParse(value, out _, out _))
                    yield return BadValue(n, attr, value, "is not true / false / none or a duration (0.6 / 0.6s / 600ms)");
            foreach (var (attr, value) in Values(n, styles, "longPress"))
                if (!HoldSyntax.TryParse(value, out _, out _))
                    yield return BadValue(n, attr, value, "is not true / false / none or a duration (0.6 / 0.6s / 600ms)",
                        LongPressValueCode);
            foreach (var (attr, value) in Values(n, styles, "holdShake"))
                if (!HoldSyntax.TryParseShake(value, out _))
                    yield return BadValue(n, attr, value, "is not a non-negative number of design pixels");

            foreach (var issue in CheckFill(n, styles))
                yield return issue;

            if (IsInline(n, "holdColor") && IsInline(n, "holdFill") && HasValue(n, "holdFill"))
                yield return new LintIssue(InertCode, n.Tag, n.Id,
                    $"<Btn id='{n.Id}'>: holdColor has no effect next to holdFill — the hold shows on that <Progress>, " +
                    "not on the default fill. Colour the <Progress> instead, or drop one of the two.");

            var hold = Declares(n, styles, "hold");
            var longPress = Declares(n, styles, "longPress");
            if (hold && longPress)
                yield return new LintIssue(LongPressHoldCode, n.Tag, n.Id,
                    $"<Btn id='{n.Id}'>: hold and longPress on one button — the hold takes every press (it clicks when " +
                    "full and swallows the release), so the long press never fires. Keep one of the two.");
            if ((hold || longPress) && DragDropRules.DeclaresSource(n, styles))
            {
                var attr = hold ? "hold" : "longPress";
                yield return new LintIssue(DragCode, n.Tag, n.Id,
                    $"<Btn id='{n.Id}'>: {attr} and drag= on one button — a press on it belongs to the {attr}, so it " +
                    $"never lifts. Put drag= on a node around the button (a press on the button still keeps its {attr}, " +
                    "the rest of the source lifts), or drop one of them.");
            }
        }

        /// <summary>
        /// <see cref="NoSourceCode"/> under <paramref name="root"/>: a bare hold trigger (<c>on=</c> or <c>reverse-on=</c>)
        /// with no <c>&lt;Btn&gt;</c> around it, or one whose <c>@id</c> names something else — the runtime throws at
        /// <c>UI.Open</c>. A walk of its own, like the sort triggers': a template invocation on the way may expand to the
        /// button, so its subtree is left to the expanded pass. An id this tree does not show exactly once (an import, a
        /// template instance's own scope, a path) is left to the runtime. Stamps its own source.
        /// </summary>
        /// <param name="aroundUnknown">The root's surroundings are not known (an <c>&lt;Add&gt;</c> child): no bare form is judged.</param>
        public static IEnumerable<LintIssue> CheckSources(ElementNode root, bool aroundUnknown = false)
        {
            if (root == null) yield break;
            Dictionary<string, ElementNode> ids = null;
            var stack = new Stack<(ElementNode Node, bool InBtn)>();
            stack.Push((root, aroundUnknown));
            while (stack.Count > 0)
            {
                var (n, inBtn) = stack.Pop();
                if (n.Tag is "Trigger" or "Animation" or "Show")
                    foreach (var attr in s_onAttrs)
                    {
                        if (!n.Attributes.TryGetValue(attr, out var value) || value == null || value.Contains("{{")) continue;
                        var kind = KindOf(value);
                        if (!s_values.Contains(kind)) continue;
                        var at = value.IndexOf('@');
                        if (at < 0)
                        {
                            if (inBtn) continue;
                            yield return new LintIssue(NoSourceCode, n.Tag, n.Id,
                                    $"<{n.Tag} {attr}=\"{value}\">: no <Btn> around it. {value} follows the button being " +
                                    $"held and resolves upward to the nearest <Btn> — place it inside that button, or use " +
                                    $"{value}@<id>.")
                                .WithSource(n.OriginSrc, n.Line, n.InvokedAt);
                            continue;
                        }
                        var id = value.Substring(at + 1);
                        if (id.Length == 0 || id.IndexOf('/') >= 0) continue;
                        ids ??= IndexIds(root);
                        if (!ids.TryGetValue(id, out var target) || target == null) continue;
                        if (!BuiltinTags.IsBuiltin(target.Tag) || target.Tag == BtnTag) continue;
                        yield return new LintIssue(NoSourceCode, n.Tag, n.Id,
                                $"<{n.Tag} {attr}=\"{value}\">: '{id}' is a <{target.Tag}>, not a <Btn>. holding / " +
                                "hold-idle / hold-done / hold-cancel / hold-short follow a <Btn>.")
                            .WithSource(n.OriginSrc, n.Line, n.InvokedAt);
                    }
                var childInBtn = inBtn || n.Tag == BtnTag;
                foreach (var c in n.Children)
                    if (BuiltinTags.IsBuiltin(c.Tag)) stack.Push((c, childInBtn));
            }
        }

        // ───── PUI-HOLD-FILL ─────

        // holdFill="x": a <Progress> in the button's own subtree — not a nested <Btn>'s, which the runtime does not search.
        private static IEnumerable<LintIssue> CheckFill(ElementNode n, StyleAttributeView styles)
        {
            foreach (var (attr, value) in Values(n, styles, "holdFill"))
            {
                var id = value.Trim();
                if (id.Length == 0) continue;
                var unknown = false;
                var found = FindInButton(n, id, ref unknown);
                if (found == null)
                {
                    // A template invocation inside may hold it: the expanded pass sees through.
                    if (unknown) continue;
                    yield return new LintIssue(FillCode, n.Tag, n.Id,
                        $"<Btn id='{n.Id}'>: {attr}=\"{id}\" names no node inside this button (a nested <Btn> does not " +
                        "count). At runtime it warns once and shows the default fill.");
                    continue;
                }
                if (!BuiltinTags.IsBuiltin(found.Tag) || found.Tag == "Progress") continue;
                yield return new LintIssue(FillCode, n.Tag, n.Id,
                    $"<Btn id='{n.Id}'>: {attr}=\"{id}\" names a <{found.Tag}> — holdFill shows the hold on a <Progress>. " +
                    "At runtime it warns once and shows the default fill.");
            }
        }

        private static ElementNode FindInButton(ElementNode n, string id, ref bool unknown)
        {
            foreach (var child in n.Children)
            {
                if (child.Id == id) return child;
                if (!BuiltinTags.IsBuiltin(child.Tag))
                {
                    unknown = true;
                    continue;
                }
                if (child.Tag == BtnTag) continue;
                var found = FindInButton(child, id, ref unknown);
                if (found != null) return found;
            }
            return null;
        }

        // ───── helpers ─────

        private static LintIssue BadValue(ElementNode n, string attr, string value, string error,
            string code = ValueCode) =>
            new LintIssue(code, n.Tag, n.Id,
                $"<{n.Tag} id='{n.Id}'>: {attr}=\"{value}\" {error}. At runtime the value is ignored and the previous " +
                "one kept.");

        // A hold (or a long press) in some configuration: base, a variant or a class.
        private static bool Declares(ElementNode n, StyleAttributeView styles, string attr)
        {
            foreach (var (_, value) in Values(n, styles, attr))
                if (HoldSyntax.TryParse(value, out var kind, out _) && kind != HoldValueKind.Off) return true;
            return false;
        }

        // Written on the element itself — base or variant — not brought in by a class.
        private static bool IsInline(ElementNode n, string attr)
        {
            if (!n.Attributes.ContainsKey(attr) && !n.VariantOverrides.ContainsKey(attr)) return false;
            return n.StyleAttrNames == null || !n.StyleAttrNames.Contains(attr);
        }

        private static bool HasValue(ElementNode n, string attr) =>
            (n.Attributes.TryGetValue(attr, out var v) && !string.IsNullOrWhiteSpace(v))
            || n.VariantOverrides.ContainsKey(attr);

        // "hold-done@go" → "hold-done".
        private static string KindOf(string value)
        {
            var at = value.IndexOf('@');
            return at < 0 ? value : value.Substring(0, at);
        }

        private static IEnumerable<(string Attr, string Value)> Values(ElementNode n, StyleAttributeView styles, string attr)
        {
            styles.Resolve(n, attr, out var baseValue, out var variants);
            if (baseValue != null && !baseValue.Contains("{{")) yield return (attr, baseValue);
            foreach (var (variant, value) in variants)
                if (value != null && !value.Contains("{{")) yield return ($"{attr}.{variant}", value);
        }

        // The ids this tree shows exactly once, outside any template instance's own scope (null = seen twice).
        private static Dictionary<string, ElementNode> IndexIds(ElementNode root)
        {
            var ids = new Dictionary<string, ElementNode>();
            var stack = new Stack<(ElementNode Node, bool InInstance)>();
            stack.Push((root, false));
            while (stack.Count > 0)
            {
                var (n, inInstance) = stack.Pop();
                if (!inInstance && !string.IsNullOrEmpty(n.Id))
                    ids[n.Id] = ids.ContainsKey(n.Id) ? null : n;
                var childInInstance = inInstance || n.IsTemplateInstanceRoot;
                foreach (var c in n.Children) stack.Push((c, childInInstance));
            }
            return ids;
        }
    }
}
