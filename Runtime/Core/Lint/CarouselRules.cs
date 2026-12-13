using System.Collections.Generic;
using PromptUGUI.IR;
using PromptUGUI.Parser;
using Unity.Scripting.LifecycleManagement;

namespace PromptUGUI.Lint
{
    /// <summary>
    /// Lint rules for &lt;Carousel&gt;. Consumed by both IRWalker (CLI) and ScreenInstantiator (runtime warnings).
    /// 卡片的 anchor/margin 交给现有 LayoutGroupChildRules（Carousel 在 selfIsLayoutGroup 名单里）；
    /// 这里只管两件 layout-group 规则不覆盖的事：卡片不能写 size，以及 dots= 锚点合法性。
    /// </summary>
    [NoAutoStaticsCleanup]
    public static class CarouselRules
    {
        public const string CardSizeCode = "PUI-CAROUSEL-CARD-SIZE";
        public const string DotsAnchorCode = "PUI-CAROUSEL-DOTS-ANCHOR";

        // Exact set of keywords accepted by AnchorPreset.Parse (Runtime/Core/IR/AnchorPreset.cs):
        //   Shorthands: "center" (= center-center), "stretch" / "fill" (= stretch-stretch)
        //   Two-part:   {top|center|bottom|stretch}-{left|center|right|stretch}  (4×4 = 16)
        // "middle" is NOT a valid vertical axis keyword ("center" is correct).
        // "diagonal" and similar freestyle words are not accepted.
        private static readonly HashSet<string> ValidAnchors = new HashSet<string>
        {
            // shorthands
            "center", "stretch", "fill",
            // top row
            "top-left", "top-center", "top-right", "top-stretch",
            // center row
            "center-left", "center-center", "center-right", "center-stretch",
            // bottom row
            "bottom-left", "bottom-center", "bottom-right", "bottom-stretch",
            // stretch row
            "stretch-left", "stretch-center", "stretch-right", "stretch-stretch",
        };

        // self-check: dots= 合法性。
        public static IEnumerable<LintIssue> CheckCarousel(ElementNode n)
        {
            if (n.Attributes.TryGetValue("dots", out var d)
                && !string.IsNullOrEmpty(d) && d != "none"
                && !ValidAnchors.Contains(d))
                yield return new LintIssue(
                    DotsAnchorCode, n.Tag, n.Id,
                    $"<Carousel id='{n.Id}'>: dots='{d}' is not an anchor keyword (e.g. bottom-center) or empty/none. Runtime falls back to bottom-center.");
        }

        // ───── tilted cards (spec 2026-12-13-carousel-tilt §9) ─────

        public const string EdgeValueCode = "PUI-CAROUSEL-EDGE-VALUE";
        public const string GapSpacingCode = "PUI-CAROUSEL-GAP-SPACING";
        public const string TiltClipCode = "PUI-CAROUSEL-TILT-CLIP";

        /// <summary>
        /// The attributes a carousel resets at the start of every attribute pass (TILT-D20): a value only a variant
        /// declared goes away with the variant, so a base-less <c>attr.variant</c> is no revert bug
        /// (<see cref="VariantBaseRules"/> skips them).
        /// </summary>
        public static readonly HashSet<string> PassResetAttributes = new HashSet<string>
        {
            "edgeAngle", "edgeScale", "edgeAlpha", "edgeDim", "edgePerspective", "gap",
        };

        private static readonly (string Attr, EdgeChannel Channel)[] EdgeCurves =
        {
            ("edgeAngle", EdgeChannel.Angle),
            ("edgeScale", EdgeChannel.Scale),
            ("edgeAlpha", EdgeChannel.Alpha),
            ("edgeDim", EdgeChannel.Dim),
        };

        /// <summary>
        /// The edge curves and <c>edgePerspective</c>, base and every variant, through <c>class=</c> too; <c>gap</c>
        /// declared together with <c>spacing</c>. CLI-only: the runtime setters warn with the same words and fall
        /// back (an unreadable curve → the default, a value out of range → clamped; gap wins over spacing).
        /// </summary>
        public static IEnumerable<LintIssue> CheckEdgeValues(ElementNode n, StyleAttributeView styles = null)
        {
            styles ??= StyleAttributeView.Empty;
            foreach (var (attr, channel) in EdgeCurves)
            {
                styles.Resolve(n, attr, out var baseValue, out var variants);
                if (baseValue != null && !EdgeCurveSyntax.TryParse(attr, baseValue, channel, out _, out var error))
                    yield return EdgeValue(n, error);
                foreach (var (variant, value) in variants)
                    if (value != null && !EdgeCurveSyntax.TryParse($"{attr}.{variant}", value, channel, out _, out var verror))
                        yield return EdgeValue(n, verror);
            }

            styles.Resolve(n, "edgePerspective", out var perspective, out var perspectives);
            if (perspective != null && !EdgeCurveSyntax.TryParsePerspective("edgePerspective", perspective, out _, out var perror))
                yield return EdgeValue(n, perror);
            foreach (var (variant, value) in perspectives)
                if (value != null && !EdgeCurveSyntax.TryParsePerspective($"edgePerspective.{variant}", value, out _, out var verror))
                    yield return EdgeValue(n, verror);

            if (styles.Declares(n, "gap") && styles.Declares(n, "spacing"))
                yield return new LintIssue(
                    GapSpacingCode, n.Tag, n.Id,
                    $"<Carousel id='{n.Id}'>: gap and spacing are both declared. gap lays the cards out by their " +
                    "projected widths and replaces spacing — drop one of them.");
        }

        private static LintIssue EdgeValue(ElementNode n, string error)
            => new LintIssue(EdgeValueCode, n.Tag, n.Id, $"<Carousel id='{n.Id}'>: {error}.");

        /// <summary>
        /// CLI-only, screen-wide: on a carousel whose cards may turn (<c>fill="false"</c> and a non-zero
        /// <c>edgeAngle</c>, in the base or any variant), a rectangular clip inside a card — <c>mask="rect"</c>, the
        /// viewport of a <c>&lt;ScrollList&gt;</c> / <c>&lt;Markdown&gt;</c> / <c>&lt;InputField&gt;</c> /
        /// <c>&lt;Carousel&gt;</c>, a <c>&lt;Collapsible&gt;</c> body, an <c>&lt;Animation reveal&gt;</c> — stays an
        /// upright rectangle while the card turns. The cards are the static children and, when this document
        /// declares it, the <c>itemTemplate</c>'s body. Stamps its own source (the clip).
        /// </summary>
        public static IEnumerable<LintIssue> CheckTiltClips(ElementNode root, IReadOnlyDictionary<string, TemplateDef> templates,
                                                            StyleAttributeView styles = null)
        {
            if (root == null) yield break;
            styles ??= StyleAttributeView.Empty;
            var stack = new Stack<ElementNode>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                var node = stack.Pop();
                foreach (var child in node.Children) stack.Push(child);
                if (node.Tag != "Carousel" || !MayTilt(node, styles)) continue;

                foreach (var card in node.Children)
                    foreach (var issue in ClipsIn(card, node, styles))
                        yield return issue;
                styles.Resolve(node, "itemTemplate", out var itemTemplate, out _);
                if (!string.IsNullOrEmpty(itemTemplate) && templates != null
                    && templates.TryGetValue(itemTemplate, out var tpl) && tpl.Body != null)
                    foreach (var issue in ClipsIn(tpl.Body, node, styles))
                        yield return issue;
            }
        }

        private static bool MayTilt(ElementNode n, StyleAttributeView styles)
        {
            styles.Resolve(n, "fill", out var fill, out var fills);
            var peek = fill == "false";
            foreach (var (_, value) in fills) peek |= value == "false";
            if (!peek) return false;
            styles.Resolve(n, "edgeAngle", out var angle, out var angles);
            if (Turns(angle)) return true;
            foreach (var (_, value) in angles)
                if (Turns(value)) return true;
            return false;
        }

        private static bool Turns(string value)
        {
            if (value == null) return false;
            EdgeCurveSyntax.TryParse("edgeAngle", value, EdgeChannel.Angle, out var values, out _);
            return EdgeCurveSyntax.MaxMagnitude(values) > 0f;
        }

        private static IEnumerable<LintIssue> ClipsIn(ElementNode card, ElementNode carousel, StyleAttributeView styles)
        {
            var stack = new Stack<ElementNode>();
            stack.Push(card);
            while (stack.Count > 0)
            {
                var node = stack.Pop();
                foreach (var child in node.Children) stack.Push(child);
                var what = ClipOf(node, styles);
                if (what == null) continue;
                yield return new LintIssue(
                    TiltClipCode, node.Tag, node.Id,
                    $"<{node.Tag} id='{node.Id}'>: {what} clips to an upright rectangle, on a card of " +
                    $"<Carousel id='{carousel.Id}'> that turns (edgeAngle) — the clip does not turn with the card, so " +
                    "the content is cut along straight, untilted lines. Clip with a shaped frame instead (mask=\"self\" " +
                    "turns with the card), or keep the clipping control off the turning cards.")
                    .WithSource(node.OriginSrc, node.Line, node.InvokedAt);
            }
        }

        private static string ClipOf(ElementNode n, StyleAttributeView styles)
        {
            switch (n.Tag)
            {
                case "ScrollList":
                case "Markdown":
                case "InputField":
                case "Carousel":
                    return "its viewport";
                case "Collapsible":
                    return "its body";
                case "Animation":
                    return AnimationRules.HasReveal(n) ? "reveal" : null;
            }
            styles.Resolve(n, "mask", out var mask, out var masks);
            if (mask == "rect") return "mask=\"rect\"";
            foreach (var (_, value) in masks)
                if (value == "rect") return "mask=\"rect\"";
            return null;
        }

        public const string PeekNoSizeCode = "PUI-CAROUSEL-PEEK-NO-SIZE";

        // peek 模式下「无原生尺寸的常见容器卡根」：不写 size 会兜成视口、不 peek，故提示。
        // 这是精选的常见容器子集，并非全部 null-native tag —— SafeArea/TabBar/Tab/Markdown 等也
        // 无 GetNativeSize override，但作为轮播卡根极罕见，不在此列（runtime 仍优雅兜底为视口）。
        // Image/Text/Progress/Icon 等自带原生尺寸，放过。
        private static readonly HashSet<string> NoNativeSizeContainers = new HashSet<string>
        { "Frame", "VStack", "HStack", "Grid" };

        private static bool HasOwnSize(ElementNode n)
            => n.Attributes.ContainsKey("size")
            || n.Attributes.ContainsKey("width")
            || n.Attributes.ContainsKey("height")
            || n.VariantOverrides.ContainsKey("size")
            || n.VariantOverrides.ContainsKey("width")
            || n.VariantOverrides.ContainsKey("height");

        // parent-relative：检查 Carousel 的一个直接子（卡片）。需要父 Carousel 读 `fill`：
        // fill=true（默认）禁止卡片写 size；fill="false"（peek）放开，但对「无原生尺寸容器且没写 size」
        // 的卡给 warning。fill 只读基础属性（base）——peek carousel 的 fill="false" 一定写在 base。
        public static IEnumerable<LintIssue> CheckCard(ElementNode carousel, ElementNode child)
        {
            bool peek = carousel.Attributes.TryGetValue("fill", out var f) && f == "false";
            if (!peek)
            {
                if (HasOwnSize(child))
                    yield return new LintIssue(
                        CardSizeCode, child.Tag, child.Id,
                        $"<{child.Tag} id='{child.Id}'>: a Carousel card is sized to the viewport by the control; " +
                        "remove size/width/height (or set fill=\"false\" for a peek selector).");
            }
            else if (!HasOwnSize(child) && NoNativeSizeContainers.Contains(child.Tag))
            {
                yield return new LintIssue(
                    PeekNoSizeCode, child.Tag, child.Id,
                    $"<{child.Tag} id='{child.Id}'>: fill=\"false\" card has no size and no native size; " +
                    "it will fill the viewport and neighbours won't peek. Add size= on the card root, " +
                    "or use a control with a native size (e.g. <Image>).");
            }
        }
    }
}
