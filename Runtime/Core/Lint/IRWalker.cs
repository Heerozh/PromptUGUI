using System.Collections.Generic;
using PromptUGUI.IR;
using Unity.Scripting.LifecycleManagement;

namespace PromptUGUI.Lint
{
    /// <summary>
    /// Walks a parsed <see cref="UIDocument"/> and applies all lint rules to each node.
    /// Used by the <c>UIXmlLint</c> CLI; pure C# so it can be unit-tested without Unity.
    /// </summary>
    [NoAutoStaticsCleanup]
    public static class IRWalker
    {
        /// <summary>Sentinel empty set passed for template bodies (no screen id context).</summary>
        private static readonly HashSet<string> s_emptyIds = new HashSet<string>();

        public static IEnumerable<LintIssue> Walk(UIDocument doc)
        {
            // Rules that reason about a node's configuration (rather than one written value) have to
            // see attributes arriving through class= as well — see StyleAttributeView.
            var styles = new StyleAttributeView(doc.Styles);

            foreach (var screen in doc.Screens)
            {
                // Collect all ids in this Screen once (pre-expansion, best-effort) for
                // PUI-NAV-UNKNOWN-TARGET. Add-directive children are part of the same Screen scope.
                var screenIds = CollectScreenIds(screen);

                foreach (var issue in WalkNode(screen.Root, inTemplateBody: false, hasStateSourceAncestor: false, hasMenuAncestor: false, hasToggleAncestor: false, hasListAncestor: false, hasDragAncestor: false, hasDropAncestor: false, parentIsLayoutGroup: false, isTemplateBodyRoot: false, screenIds: screenIds, styles: styles))
                    yield return issue;

                // Screen-wide, because an accordion is a relationship between siblings that a
                // per-node rule cannot see.
                foreach (var issue in CollapsibleRules.CheckGroups(screen.Root))
                    yield return issue;

                // Screen-wide, CLI-only: an <Add> block whose target is a <Pages> — needs the Variant
                // blocks, which a per-node rule cannot see.
                foreach (var issue in PagesRules.CheckAddTargets(screen))
                    yield return issue;

                // reorderHandle= names a node inside the ROW, which is the itemTemplate's body — a
                // per-node rule cannot see it, so this walk carries the document's templates along.
                foreach (var issue in CheckReorderHandles(screen.Root, doc.Templates, styles))
                    yield return issue;

                // drag= inside a sortable or virtual list's rows, or on a carousel card: the rows are the itemTemplate's
                // body, so this walk carries the templates too. Stamps its own source (the drag source).
                foreach (var issue in DragDropRules.CheckContainers(screen.Root, doc.Templates, styles))
                    yield return issue;

                // A rect clip on a turning carousel card — the cards may be the itemTemplate's body, so this walk
                // carries the templates too. Stamps its own source (the clip).
                foreach (var issue in CarouselRules.CheckTiltClips(screen.Root, doc.Templates, styles))
                    yield return issue;

                // CLI-only, screen-wide: the outermost drawn surfaces that never said whether they
                // catch the pointer. Stops at the first answer on each path, so it is a walk of its
                // own rather than a per-node check. Stamps its own source.
                foreach (var issue in RaycastRules.CheckUndecided(screen.Root, styles))
                    yield return issue;

                // Screen-wide: a bare ready / cooling binds to the NEAREST <Cooldown>, which may be a
                // sibling or a cousin — a per-node walk carries no such context. Stamps its own source.
                var screenHasAdds = false;
                foreach (var variant in screen.Variants)
                    if (variant.Adds.Count > 0) screenHasAdds = true;
                foreach (var issue in CooldownRules.CheckSources(screen.Root, screenHasAdds))
                    yield return issue;

                // Screen-wide: a bare <Show on="expand|collapse"> in its NEAREST source's panel — the state
                // is reset at every source on the way down, which an ancestor flag cannot express.
                foreach (var issue in StateTriggerRules.CheckShowExpandSelf(screen.Root))
                    yield return issue;

                // Screen-wide: a bare sort-* resolves upward to the nearest <Column>. Stamps its own source.
                foreach (var issue in StateTriggerRules.CheckSortSources(screen.Root))
                    yield return issue;

                // Screen-wide, same shape: a bare hold trigger resolves upward to the nearest <Btn>, an @id names one.
                foreach (var issue in HoldRules.CheckSources(screen.Root))
                    yield return issue;

                // sfx= naming an action the element never does, or on an element that never plays it: a walk of its
                // own, because a static row of a sortable list needs its parent. Stamps its own source.
                foreach (var issue in SfxRules.CheckTree(screen.Root, styles))
                    yield return issue;

                foreach (var variant in screen.Variants)
                    foreach (var add in variant.Adds)
                        foreach (var addChild in add.Children)
                        {
                            // A <Scrollbar> as a direct Add child cannot be adopted (the host already has its bar).
                            foreach (var issue in ScrollbarRules.CheckInAdd(addChild))
                                yield return issue.WithSource(addChild.OriginSrc, addChild.Line, addChild.InvokedAt);
                            foreach (var issue in WalkNode(addChild, inTemplateBody: false, hasStateSourceAncestor: false, hasMenuAncestor: false, hasToggleAncestor: false, hasListAncestor: false, hasDragAncestor: false, hasDropAncestor: false, parentIsLayoutGroup: false, isTemplateBodyRoot: false, screenIds: screenIds, styles: styles))
                                yield return issue;
                            // An Add child's host is not known statically, so it is judged as outermost.
                            foreach (var issue in RaycastRules.CheckUndecided(addChild, styles))
                                yield return issue;
                            foreach (var issue in SfxRules.CheckTree(addChild, styles))
                                yield return issue;
                            foreach (var issue in StateTriggerRules.CheckSortSources(addChild))
                                yield return issue;
                            // Where the child lands is not known statically: only its @id forms are judged.
                            foreach (var issue in HoldRules.CheckSources(addChild, aroundUnknown: true))
                                yield return issue;
                        }
            }

            // <Style> is not an ElementNode, so its attribute values never reach WalkNode —
            // they get their own pass so a bad radius in a style is caught where it's written.
            foreach (var style in doc.Styles.Values)
                foreach (var issue in StyleRules.CheckStyle(style))
                    yield return issue.WithSource(style.OriginSrc, 0);

            // The retired host-side scrollbar* attributes: no tag takes them any more, and a pack is
            // tag-less, so the pack itself is where the author has to hear it (theme packs included).
            foreach (var style in doc.Styles.Values)
                foreach (var issue in ScrollbarRules.CheckRetired(style))
                    yield return issue.WithSource(style.OriginSrc, 0);
            foreach (var theme in doc.Themes)
                foreach (var style in theme.Styles.Values)
                    foreach (var issue in ScrollbarRules.CheckRetired(style))
                        yield return issue.WithSource(style.OriginSrc, 0);

            // sfx= in a theme's packs (the global packs reach it through StyleRules.CheckStyle above).
            foreach (var theme in doc.Themes)
                foreach (var style in theme.Styles.Values)
                    foreach (var issue in SfxRules.CheckStyle(style))
                        yield return issue.WithSource(style.OriginSrc, 0);

            foreach (var template in doc.Templates.Values)
            {
                // Template bodies live in declaration-space, not in any actual TabBar
                // hierarchy. The PARENT check is meaningless here: TabBar.CollectStaticTabs
                // walks Template-expanded wrappers recursively, so a Frame>Tab pattern
                // inside a Template body is intentional structure, not a misuse.
                // The body node IS the template's instance root (isTemplateBodyRoot) — a template
                // invocation may merge CommonAttrs onto it, which PUI-VARIANT-NO-BASE must account for.
                // s_emptyIds: template bodies don't belong to a specific Screen — skip nav-target check.
                if (template.Body != null)
                {
                    foreach (var issue in WalkNode(template.Body, inTemplateBody: true, hasStateSourceAncestor: false, hasMenuAncestor: false, hasToggleAncestor: false, hasListAncestor: false, hasDragAncestor: false, hasDropAncestor: false, parentIsLayoutGroup: false, isTemplateBodyRoot: true, screenIds: s_emptyIds, styles: styles))
                        yield return issue;
                    foreach (var issue in SfxRules.CheckTree(template.Body, styles, isTemplateBodyRoot: true))
                        yield return issue;
                }
            }
        }

        private static IEnumerable<LintIssue> CheckReorderHandles(
            ElementNode node, IReadOnlyDictionary<string, TemplateDef> templates, StyleAttributeView styles)
        {
            if (node.Tag == "ScrollList")
                foreach (var issue in ScrollListRules.CheckReorderHandle(node, templates, styles))
                    yield return issue.Origin == null ? issue.WithSource(node.OriginSrc, node.Line, node.InvokedAt) : issue;
            foreach (var child in node.Children)
                foreach (var issue in CheckReorderHandles(child, templates, styles))
                    yield return issue;
        }

        private static HashSet<string> CollectScreenIds(ScreenDef screen)
        {
            var ids = new HashSet<string>();
            CollectIds(screen.Root, ids);
            foreach (var variant in screen.Variants)
                foreach (var add in variant.Adds)
                    foreach (var child in add.Children)
                        CollectIds(child, ids);
            return ids;
        }

        private static void CollectIds(ElementNode node, HashSet<string> ids)
        {
            if (!string.IsNullOrEmpty(node.Id))
                ids.Add(node.Id);
            foreach (var child in node.Children)
                CollectIds(child, ids);
        }

        /// <summary>
        /// Attributes every finding to the file its node was written in. Doing it here means a rule
        /// never has to think about it, and a finding raised inside an imported Template body names
        /// that library rather than the entry document that merely invoked it.
        ///
        /// <para>Issues that already carry an origin come from the recursive call below — a child
        /// stamps itself, so this must not overwrite them.</para>
        /// </summary>
        private static IEnumerable<LintIssue> WalkNode(ElementNode node, bool inTemplateBody, bool hasStateSourceAncestor, bool hasMenuAncestor, bool hasToggleAncestor, bool hasListAncestor, bool hasDragAncestor, bool hasDropAncestor, bool parentIsLayoutGroup, bool isTemplateBodyRoot, HashSet<string> screenIds, StyleAttributeView styles)
        {
            foreach (var issue in WalkNodeCore(node, inTemplateBody, hasStateSourceAncestor, hasMenuAncestor, hasToggleAncestor, hasListAncestor, hasDragAncestor, hasDropAncestor, parentIsLayoutGroup, isTemplateBodyRoot, screenIds, styles))
                yield return issue.Origin == null ? issue.WithSource(node.OriginSrc, node.Line, node.InvokedAt) : issue;
        }

        private static IEnumerable<LintIssue> WalkNodeCore(ElementNode node, bool inTemplateBody, bool hasStateSourceAncestor, bool hasMenuAncestor, bool hasToggleAncestor, bool hasListAncestor, bool hasDragAncestor, bool hasDropAncestor, bool parentIsLayoutGroup, bool isTemplateBodyRoot, HashSet<string> screenIds, StyleAttributeView styles)
        {
            // Per-tag self-checks (mirror of ScreenInstantiator dispatch; CLI errors).
            // Self-relative — about the node itself, unlike parent-relative LayoutGroupChildRules.
            if (node.Tag == "Frame")
                foreach (var issue in MaskAttributeRules.CheckFrame(node, styles))
                    yield return issue;
            else if (node.Tag == "Image")
            {
                foreach (var issue in MaskAttributeRules.CheckImage(node, styles))
                    yield return issue;
                foreach (var issue in ImageFitRules.CheckVariant(node))
                    yield return issue;
                foreach (var issue in ImageFitRules.CheckGeometry(node))
                    yield return issue;
                foreach (var issue in ImageFxRules.CheckImage(node, styles))
                    yield return issue;
            }
            else if (node.Tag == "Icon")
            {
                foreach (var issue in ImageFxRules.CheckImage(node, styles))
                    yield return issue;
            }
            else if (node.Tag == "RawImage")
                foreach (var issue in MaskAttributeRules.CheckRawImage(node))
                    yield return issue;
            else if (node.Tag == "Progress")
                foreach (var issue in ProgressAttributeRules.CheckProgress(node, styles))
                    yield return issue;
            else if (node.Tag == CooldownRules.Tag)
                foreach (var issue in CooldownRules.Check(node, styles))
                    yield return issue;
            else if (node.Tag == "TabBar")
                foreach (var issue in TabRules.CheckTabBar(node))
                    yield return issue;
            else if (node.Tag == "TabMenu")
                foreach (var issue in TabMenuRules.CheckTabMenu(node))
                    yield return issue;
            else if (node.Tag == "Carousel")
            {
                foreach (var issue in CarouselRules.CheckCarousel(node))
                    yield return issue;
                // CLI-only: the edge curves, edgePerspective, gap with spacing (spec 2026-12-13-carousel-tilt §9).
                foreach (var issue in CarouselRules.CheckEdgeValues(node, styles))
                    yield return issue;
            }
            else if (node.Tag == "ScrollList")
            {
                foreach (var issue in ScrollListRules.CheckScrollList(node, styles))
                    yield return issue;
                foreach (var issue in ScrollListRules.CheckReorderValues(node, styles))
                    yield return issue;
                foreach (var issue in ScrollListRules.CheckVirtualize(node, styles))
                    yield return issue;
                // A table: mode, template, frozen, sortBy, duplicate cells (spec 2026-12-09-scrolllist-table §4.3).
                foreach (var issue in TableRules.CheckList(node, styles))
                    yield return issue;
            }
            else if (node.Tag == TableRules.ColumnTag)
            {
                foreach (var issue in TableRules.CheckColumn(node, styles))
                    yield return issue;
                foreach (var issue in TableRules.CheckColumnValues(node, styles))
                    yield return issue;
            }
            else if (node.Tag == "Collapsible")
                foreach (var issue in CollapsibleRules.CheckCollapsible(node, styles))
                    yield return issue;
            else if (node.Tag == "Pages")
                foreach (var issue in PagesRules.CheckPages(node, styles))
                    yield return issue;
            else if (node.Tag == "Markdown")
                foreach (var issue in MarkdownRules.CheckMarkdown(node))
                    yield return issue;
            else if (node.Tag == "Animation")
                foreach (var issue in AnimationRules.CheckAnimation(node))
                    yield return issue;

            // reverse-on on anything but <Animation> is inert — there is no motion to reverse.
            foreach (var issue in AnimationRules.CheckReverseOnTag(node))
                yield return issue;

            // CLI-only: pure containers carry no Graphic; sprite/color silently dropped.
            // Intentionally NOT dispatched from ScreenInstantiator — see rule's XML docs.
            if (ProceduralSurfaceRules.AppliesTo(node.Tag))
                foreach (var issue in ProceduralSurfaceRules.Check(node, styles))
                    yield return issue;

            if (DecorRules.AppliesTo(node.Tag))
                foreach (var issue in DecorRules.Check(node, styles))
                    yield return issue;

            if (ScrollbarRules.AppliesTo(node.Tag))
                foreach (var issue in ScrollbarRules.Check(node, styles))
                    yield return issue;
            // The retired host-side scrollbar* attributes on any node (the runtime drops them silently).
            foreach (var issue in ScrollbarRules.CheckRetired(node))
                yield return issue;
            // Two bars under one host; reported on the second.
            foreach (var issue in ScrollbarRules.CheckDuplicate(node))
                yield return issue;
            // axis="horizontal" on a host that is not a table.
            foreach (var issue in ScrollbarRules.CheckAxis(node))
                yield return issue;

            if (SuggestionsRules.AppliesTo(node.Tag))
                foreach (var issue in SuggestionsRules.Check(node, styles))
                    yield return issue;

            if (PopoverRules.AppliesTo(node.Tag))
                foreach (var issue in PopoverRules.Check(node, styles, insideStateSource: hasStateSourceAncestor))
                    yield return issue;
            // Two lists under one field, and a list on a multi-line field; reported on the second / the field.
            foreach (var issue in SuggestionsRules.CheckDuplicate(node))
                yield return issue;
            foreach (var issue in SuggestionsRules.CheckHost(node, styles))
                yield return issue;

            if (PureContainerVisualAttrRules.AppliesTo(node.Tag))
                foreach (var issue in PureContainerVisualAttrRules.Check(node))
                    yield return issue;

            // CLI-only: a margin slot set on a side this anchor doesn't consume is silently
            // dropped (spec §6.2). Self-relative — about the node's own anchor + margin.
            // Skipped under a layout group: margin is wholly ignored there and PUI-LAYOUT-MARGIN
            // already owns that message, so an inert-side error would be a redundant second hit.
            // Exception: a flow="false" child is back in free-positioning semantics — margin is
            // meaningful again, so the inert-side check applies after all.
            // A popover is in no flow and reads neither anchor nor margin: PUI-POPOVER-LAYOUT-ATTR covers it.
            if ((!parentIsLayoutGroup || LayoutGroupChildRules.MightBeOutOfFlow(node)) && node.Tag != PopoverRules.Tag)
                foreach (var issue in MarginAnchorRules.Check(node))
                    yield return issue;

            // Static color literal validation: hex values starting with '#' must parse.
            foreach (var issue in ColorLiteralRules.Check(node))
                yield return issue;

            // Universal, lint-only: a node-level fontFloor that is not a size in dp.
            foreach (var issue in FontFloorRules.CheckValue(node))
                yield return issue;

            // Universal: clamp(...) on width/height together with scale on the same node. Also a
            // hard error at runtime (ControlAttributeApplier throws) — the fitter would drop the
            // box-preserving inflation.
            foreach (var issue in ClampRules.CheckClampScale(node))
                yield return issue;

            // Universal: hug on a tag with no content size, and hug + scale on one node. Both are
            // hard errors at runtime too (ControlAttributeApplier throws), same predicate.
            foreach (var issue in HugRules.CheckHugTag(node, styles))
                yield return issue;
            foreach (var issue in HugRules.CheckHugScale(node, styles))
                yield return issue;

            // Universal: rotation / flip outside the three mesh-generating leaves, and bad values.
            foreach (var issue in RotateFlipRules.Check(node, styles))
                yield return issue;

            // A layout group's padding is whole pixels (a RectOffset).
            foreach (var issue in PaddingRules.Check(node, styles))
                yield return issue;

            // Universal: raycastTarget on a tag that drops it (no Graphic, always click-through, or
            // interactive and therefore not configurable). Also wired in ScreenInstantiator.
            foreach (var issue in RaycastRules.CheckTag(node, styles))
                yield return issue;

            // Universal: blur= outside the two tags that resample a sprite.
            foreach (var issue in ImageFxRules.CheckTag(node, styles))
                yield return issue;

            // class="" plus the value grammar of the procedural visual attrs (radius / borderWidth /
            // glow / the glass parameters) — pure syntax, so the CLI can reject it without a Unity
            // instance.
            foreach (var issue in StyleRules.Check(node))
                yield return issue;

            // CLI-only: glass parameters on a node that never enters glass mode, and weld groups
            // whose members or parameter placement can't work. All silent at runtime.
            foreach (var issue in GlassRules.Check(node, styles))
                yield return issue;
            foreach (var issue in GlassRules.CheckWeldGroup(node, styles))
                yield return issue;

            // Universal: nav*/focus on a non-Selectable tag. Also wired in ScreenInstantiator.
            foreach (var issue in NavTargetRules.CheckNav(node))
                yield return issue;

            // CLI-only: navUp/navDown/navLeft/navRight value not found in the same Screen's id set.
            // Skipped in Template bodies (no screen-id context).
            if (!inTemplateBody)
                foreach (var issue in NavTargetRules.CheckNavTarget(node, screenIds))
                    yield return issue;

            // CLI-only: a control-specific attr with a `.variant` override but no base value won't
            // revert when the variant deactivates (set-only). Self-relative — about the node's own attrs.
            // Gated on built-in tags (rule decides) + the template-instance-root signal (invocation may
            // supply CommonAttr bases). See VariantBaseRules for the verified self-heal whitelist.
            foreach (var issue in VariantBaseRules.Check(node, isTemplateBodyRoot))
                yield return issue;

            // Static reject: a gradient value on a *Modulate multiplier (solid-only, spec §6).
            foreach (var issue in GradientModulateRules.Check(node))
                yield return issue;

            // CLI-only: a gradient stop position on a colour the vertex path will paint. Silent at
            // runtime on the attributes that have no chokepoint to warn from (a checkmark, a popup).
            foreach (var issue in GradientStopRules.Check(node, styles))
                yield return issue;

            // Drag and drop: the value grammar, and a dragHandle / dragGhost that names nothing (usable) inside the source.
            foreach (var issue in DragDropRules.CheckValues(node, styles))
                yield return issue;
            foreach (var issue in DragDropRules.CheckHandle(node, styles))
                yield return issue;
            foreach (var issue in DragDropRules.CheckGhost(node, styles))
                yield return issue;
            // Hold buttons: the value grammar, holdFill, holdColor next to it, hold on a drag source, an edge on <Show>.
            foreach (var issue in HoldRules.Check(node, styles))
                yield return issue;
            var selfIsSource = DragDropRules.DeclaresSource(node, styles);
            var selfIsTarget = DragDropRules.DeclaresTarget(node, styles);

            // Ancestor-aware (like PUI-TAB-PARENT, but upward): a bare state-* trigger /
            // animation / show resolves to its nearest clickable (<Btn>/<Tab>/<Toggle>) ancestor
            // at runtime. With no such ancestor it hard-throws (TriggerSourceResolver.FindStateSource);
            // surface it statically here. Exempt Template bodies + instance roots — the clickable
            // ancestor may be supplied only at invocation. @id forms defer to runtime ScopedIds resolution.
            if (!inTemplateBody && !node.IsTemplateInstanceRoot)
            {
                foreach (var issue in StateTriggerRules.CheckStateSource(node, hasStateSourceAncestor))
                    yield return issue;
                // Same shape, same exemptions: expand / collapse resolve upward to a <TabMenu>.
                foreach (var issue in StateTriggerRules.CheckMenuSource(node, hasMenuAncestor))
                    yield return issue;
                // And checked / unchecked upward to a <Toggle>/<Tab>.
                foreach (var issue in StateTriggerRules.CheckCheckedSource(node, hasToggleAncestor))
                    yield return issue;
                // And lift / drop upward to a <ScrollList> row or a drag= source (the node itself counts).
                foreach (var issue in StateTriggerRules.CheckListRowSource(node, hasListAncestor || hasDragAncestor || selfIsSource))
                    yield return issue;
                // And drop-armed … receive upward to a drop= target (the node itself counts).
                foreach (var issue in DragDropRules.CheckTargetHook(node, hasDropAncestor || selfIsTarget))
                    yield return issue;
            }

            var childHasStateSourceAncestor = hasStateSourceAncestor || StateTriggerRules.IsStateSourceTag(node.Tag);
            var childHasMenuAncestor = hasMenuAncestor || StateTriggerRules.IsMenuSourceTag(node.Tag);
            var childHasToggleAncestor = hasToggleAncestor || StateTriggerRules.IsToggleSourceTag(node.Tag);
            var childHasListAncestor = hasListAncestor || StateTriggerRules.IsListRowHostTag(node.Tag);
            var childHasDragAncestor = hasDragAncestor || selfIsSource;
            var childHasDropAncestor = hasDropAncestor || selfIsTarget;
            var isLayoutGroup = node.Tag is "VStack" or "HStack" or "Grid" or "TabBar" or "TabMenu"
                                         or "Carousel" or "Collapsible" or "ScrollList" or "Popover";
            var isTabGroup = node.Tag is "TabBar" or "TabMenu";
            foreach (var child in node.Children)
            {
                foreach (var issue in CollapsibleRules.CheckHeaderOutside(node, child))
                    yield return issue.WithSource(child.OriginSrc, child.Line, child.InvokedAt);
                foreach (var issue in ScrollbarRules.CheckOutside(node, child))
                    yield return issue.WithSource(child.OriginSrc, child.Line, child.InvokedAt);
                foreach (var issue in TableRules.CheckOutside(node, child))
                    yield return issue.WithSource(child.OriginSrc, child.Line, child.InvokedAt);
                foreach (var issue in SuggestionsRules.CheckOutside(node, child))
                    yield return issue.WithSource(child.OriginSrc, child.Line, child.InvokedAt);
                foreach (var issue in PopoverRules.CheckParent(node, child))
                    yield return issue.WithSource(child.OriginSrc, child.Line, child.InvokedAt);

                // A popover is in no flow: its parent's layout checks do not apply — only PUI-POPOVER-* speak.
                if (child.Tag == PopoverRules.Tag)
                {
                    foreach (var issue in WalkNode(child, inTemplateBody, childHasStateSourceAncestor, childHasMenuAncestor,
                                                   childHasToggleAncestor, childHasListAncestor, childHasDragAncestor, childHasDropAncestor,
                                                   parentIsLayoutGroup: false, isTemplateBodyRoot: false,
                                                   screenIds: screenIds, styles: styles))
                        yield return issue;
                    continue;
                }

                // A <Collapsible>'s body children are a column, but its <Header>'s children are
                // free-positioned inside the bar — so the header subtree is walked as if its parent
                // were a <Frame>, and the <Header> node itself claims no layout slot of its own.
                if (node.Tag == "Collapsible" && child.Tag == "Header")
                {
                    foreach (var issue in WalkNode(child, inTemplateBody, childHasStateSourceAncestor,
                                                   childHasMenuAncestor, childHasToggleAncestor, childHasListAncestor, childHasDragAncestor, childHasDropAncestor,
                                                   parentIsLayoutGroup: false, isTemplateBodyRoot: false,
                                                   screenIds: screenIds, styles: styles))
                        yield return issue;
                    continue;
                }

                // A table's <Column> is not in the list's flow: the list places it in the header (PUI-TABLE-COLUMN-LAYOUT).
                if (isLayoutGroup && !(node.Tag == TableRules.ListTag && child.Tag == TableRules.ColumnTag))
                {
                    foreach (var issue in LayoutGroupChildRules.CheckChild(child))
                        yield return issue.WithSource(child.OriginSrc, child.Line, child.InvokedAt);
                    // A stretch child on the parent's hugged main axis renders at 0 — needs both
                    // nodes, so it lives here rather than in the per-node block.
                    foreach (var issue in HugRules.CheckHugStretchChild(node, child, styles))
                        yield return issue.WithSource(child.OriginSrc, child.Line, child.InvokedAt);
                }
                else
                    // 'flow' under a non-layout-group parent is inert — flag it. Dispatched
                    // from the child loop only (parent tag truly known): template-body roots,
                    // <Add> roots and screen roots are exempt automatically — their real
                    // parent is resolved at invocation/runtime and may well be an HStack.
                    foreach (var issue in LayoutGroupChildRules.CheckNonLayoutChild(child))
                        yield return issue.WithSource(child.OriginSrc, child.Line, child.InvokedAt);
                if (node.Tag == "Carousel")
                    foreach (var issue in CarouselRules.CheckCard(node, child))
                        yield return issue.WithSource(child.OriginSrc, child.Line, child.InvokedAt);
                // CLI-only: a direct <Grid> child's own size/width/height is overridden by cellSize.
                // Grid-specific (V/HStack children's size IS meaningful), so gated on the parent tag here.
                if (node.Tag == "Grid")
                    foreach (var issue in LayoutGroupChildRules.CheckGridChild(child))
                        yield return issue.WithSource(child.OriginSrc, child.Line, child.InvokedAt);
                // A <ScrollList columns=> hosts its children in a GridLayoutGroup too, so cellSize
                // overrides their own size exactly as in a <Grid>. Gated on the declaration, not the
                // tag alone — a plain list is a single column, where a child's size IS meaningful.
                else if (node.Tag == "ScrollList" && ScrollListRules.DeclaresGrid(node, styles))
                    foreach (var issue in LayoutGroupChildRules.CheckGridChild(child, "ScrollList"))
                        yield return issue.WithSource(child.OriginSrc, child.Line, child.InvokedAt);
                // Exempt Template-instance roots and bodies: <Tab> wrapped in a
                // Template (e.g. <Template name='FileTab'><Frame><Tab/>...) is
                // intentional — TabBar.CollectStaticTabs walks wrappers via FindTabIn.
                if (child.Tag == "Tab"
                    && !isTabGroup
                    && !node.IsTemplateInstanceRoot
                    && !inTemplateBody)
                    yield return new LintIssue(
                        TabRules.TabParentCode, child.Tag, child.Id,
                        $"<Tab id='{child.Id}'>: must be a direct child of <TabBar> or <TabMenu>; current parent is <{node.Tag}>. " +
                        "Mutual exclusion and shared visuals will not apply.",
                        child.OriginSrc, child.Line, child.InvokedAt);
                foreach (var issue in WalkNode(child, inTemplateBody, childHasStateSourceAncestor, childHasMenuAncestor, childHasToggleAncestor, childHasListAncestor, childHasDragAncestor, childHasDropAncestor, parentIsLayoutGroup: isLayoutGroup, isTemplateBodyRoot: false, screenIds: screenIds, styles: styles))
                    yield return issue;
            }
        }
    }
}
