using System.Text.RegularExpressions;
using System.Xml;
using PromptUGUI.IR;

namespace PromptUGUI.Parser
{
    public static class UIDocumentParser
    {
        private static readonly Regex KebabRx =
            new Regex("^[a-z0-9]+(-[a-z0-9]+)*$", RegexOptions.Compiled);

        /// <summary>
        /// <paramref name="src"/> is the resolver key / path this xml came from. Supplying it stamps
        /// every produced <see cref="ElementNode"/> with <see cref="ElementNode.OriginSrc"/> so lint
        /// findings can name the file the markup was written in — which is not the entry document
        /// once <c>&lt;Import&gt;</c> and Template inlining are in play. Omitting it is fine and
        /// leaves the origins null.
        /// </summary>
        public static UIDocument Parse(string xml, string src = null)
        {
            var doc = ParseCore(xml);
            if (src != null) StampOrigin(doc, src);
            return doc;
        }

        // Every ElementNode the document owns. Stamping here — one walk after parsing — keeps `src`
        // out of the dozen private parse methods that would otherwise have to thread it through.
        private static void StampOrigin(UIDocument doc, string src)
        {
            foreach (var screen in doc.Screens)
            {
                StampSubtree(screen.Root, src);
                StampSubtree(screen.FocusCursor, src);
                foreach (var variant in screen.Variants)
                    foreach (var add in variant.Adds)
                        foreach (var child in add.Children)
                            StampSubtree(child, src);
            }
            foreach (var template in doc.Templates.Values)
                StampSubtree(template.Body, src);

            // <Style> is not an ElementNode but IS a lint target (StyleRules.CheckStyle), and
            // IRWalker attributes those findings via StyleDef.OriginSrc.
            foreach (var style in doc.Styles.Values)
                style.OriginSrc = src;
            foreach (var theme in doc.Themes)
                foreach (var style in theme.Styles.Values)
                    style.OriginSrc = src;
        }

        private static void StampSubtree(ElementNode node, string src)
        {
            if (node == null) return;
            node.OriginSrc = src;
            foreach (var child in node.Children)
                StampSubtree(child, src);
        }

        private static UIDocument ParseCore(string xml)
        {
            var xdoc = LineInfoXmlDocument.Parse(xml);

            var root = xdoc.DocumentElement;
            if (root == null || root.Name != "PromptUGUI")
                throw new ParseException("Root element must be <PromptUGUI>");

            var versionAttr = root.GetAttribute("version");
            if (string.IsNullOrEmpty(versionAttr))
                throw new ParseException("<PromptUGUI> requires version attribute");

            var doc = new UIDocument { Version = int.Parse(versionAttr) };
            var screenNames = new System.Collections.Generic.HashSet<string>();

            foreach (XmlNode child in root.ChildNodes)
            {
                if (child is not XmlElement el) continue;
                switch (el.Name)
                {
                    case "Screen":
                        ParseScreen(el, doc, screenNames);
                        break;
                    case "Template":
                        ParseTemplate(el, doc);
                        break;
                    case "Style":
                        ParseStyle(el, doc);
                        break;
                    case "Import":
                        ParseImport(el, doc);
                        break;
                    case "Theme":
                        var theme = ParseTheme(el);
                        foreach (var existing in doc.Themes)
                        {
                            if (existing.Name == theme.Name)
                                throw new ParseException(
                                    $"duplicate <Theme name=\"{theme.Name}\"> within document");
                        }
                        doc.Themes.Add(theme);
                        break;
                    default:
                        throw new ParseException(
                            $"unexpected top-level element <{el.Name}>");
                }
            }

            return doc;
        }

        private static void ParseImport(XmlElement el, UIDocument doc)
        {
            var src = el.GetAttribute("src");
            if (string.IsNullOrEmpty(src))
                throw new ParseException("<Import> requires src attribute");

            foreach (var existing in doc.Imports)
            {
                if (existing.Src == src)
                    throw new ParseException(
                        $"<Import>: duplicate src='{src}' in same file");
            }

            var ns = el.HasAttribute("as") ? el.GetAttribute("as") : null;
            if (ns != null)
            {
                if (string.IsNullOrEmpty(ns))
                    throw new ParseException(
                        $"<Import src='{src}'>: as attribute cannot be empty");
                if (ns.Contains('.'))
                    throw new ParseException(
                        $"<Import src='{src}'>: as='{ns}' must not contain '.'");
            }

            doc.Imports.Add(new IR.ImportRef(src, ns));
        }

        private static int LineOf(XmlElement el) => el is LineInfoElement li ? li.Line : 0;

        /// <summary>
        /// The own-line comments directly above <paramref name="el"/>, one entry per non-empty trimmed
        /// line (spec 2026-09-30-i18n-xml-comments §3.1): walking back, whitespace nodes are skipped and
        /// the block ends at anything that is not a comment — or at a comment trailing the markup before
        /// it on the same line, which belongs to that markup, not to <paramref name="el"/>.
        /// </summary>
        private static System.Collections.Generic.IReadOnlyList<string> CollectLeadingComments(XmlElement el)
        {
            if (el.OwnerDocument is not LineInfoXmlDocument { HasComments: true }) return null;

            System.Collections.Generic.List<LineInfoComment> block = null;
            for (var n = el.PreviousSibling; n != null; n = n.PreviousSibling)
            {
                if (n is XmlWhitespace || n is XmlSignificantWhitespace) continue;
                if (n is not LineInfoComment comment || !comment.StartsLine) break;
                (block ??= new System.Collections.Generic.List<LineInfoComment>()).Add(comment);
            }
            if (block == null) return null;

            System.Collections.Generic.List<string> lines = null;
            for (var i = block.Count - 1; i >= 0; i--)
            {
                foreach (var raw in block[i].Value.Split('\n'))
                {
                    var line = raw.Trim();
                    if (line.Length > 0) (lines ??= new System.Collections.Generic.List<string>()).Add(line);
                }
            }
            return lines;
        }

        private static ThemeBlock ParseTheme(XmlElement el)
        {
            var name = el.GetAttribute("name");
            if (string.IsNullOrEmpty(name))
                throw new ParseException("<Theme>: missing required attribute 'name'");
            var block = new ThemeBlock
            {
                Name = name,
                BaseName = el.HasAttribute("base") ? el.GetAttribute("base") : null
            };
            var seen = new System.Collections.Generic.HashSet<string>();
            foreach (XmlNode c in el.ChildNodes)
            {
                if (c is not XmlElement child) continue;

                if (child.Name == "Style")
                {
                    // A theme's style pack overrides the global <Style> of the same name rather than
                    // replacing it, so a theme spells out only what differs (spec §4.2).
                    var themeStyle = ParseStylePack(
                        child, $"<Theme name=\"{name}\"> ", ThemeStyleForbiddenAttrs,
                        allowNamespace: true);
                    if (block.Styles.ContainsKey(themeStyle.Name))
                        throw new ParseException(
                            $"<Theme name=\"{name}\"> declares <Style name=\"{themeStyle.Name}\"> twice");
                    block.Styles[themeStyle.Name] = themeStyle;
                    continue;
                }

                if (child.Name != "Color")
                    throw new ParseException(
                        $"<Theme name=\"{name}\">: unexpected child <{child.Name}> " +
                        $"(only <Color> and <Style> allowed)");
                var cn = child.GetAttribute("name");
                var hasValue = child.HasAttribute("value");
                var cv = child.GetAttribute("value");
                if (string.IsNullOrEmpty(cn))
                    throw new ParseException($"<Color value=\"{cv}\">: missing required attribute 'name'");
                if (!hasValue)
                    throw new ParseException($"<Color name=\"{cn}\">: missing required attribute 'value'");
                if (!KebabRx.IsMatch(cn))
                    throw new ParseException(
                        $"<Color name=\"{cn}\">: token name must be kebab-case [a-z0-9-]");
                if (ColorParser.LooksLikeDirection(cn))
                    throw new ParseException(
                        $"<Color name=\"{cn}\">: token name reads as a gradient direction (\"45deg\") — pick another name");
                // Stop positions come off with the split, so the literal check below sees "#4a6fa5",
                // not "#4a6fa5 70%" — and a malformed position is reported here rather than as a
                // baffling "invalid color literal".
                if (!ColorParser.TrySplitGradient(cv, out var g, out var gErr))
                    throw new ParseException($"<Color name=\"{cn}\" value=\"{cv}\">: {gErr}");
                foreach (var literal in g.Colours)
                {
                    if (ColorParser.TryParseHtmlString(literal)) continue;
                    throw new ParseException(
                        $"<Color name=\"{cn}\" value=\"{cv}\">: invalid color literal" +
                        (g.IsGradient ? " (each gradient segment must be a hex/named literal — no tokens, no /alpha)" : ""));
                }
                if (!seen.Add(cn))
                    throw new ParseException(
                        $"<Theme name=\"{name}\"> declares '{cn}' twice");
                block.Colors.Add(new ColorEntry { Name = cn, Value = cv });
            }
            return block;
        }

        private static void ParseScreen(XmlElement el, UIDocument doc,
                                System.Collections.Generic.HashSet<string> screenNames)
        {
            var name = el.GetAttribute("name");
            if (string.IsNullOrEmpty(name))
                throw new ParseException("<Screen> requires name attribute");
            if (!screenNames.Add(name))
                throw new ParseException($"Duplicate <Screen name='{name}'>");
            // <Screen> is not a control node — it carries no Graphic and no attribute pack could
            // apply to it. Erroring beats the silent drop the attribute allowlist below would do.
            if (el.HasAttribute("class"))
                throw new ParseException(
                    $"<Screen name='{name}'>: 'class' is not allowed on <Screen> " +
                    "(a Screen is not a control; put class= on a child element)");

            var idsInScreen = new System.Collections.Generic.HashSet<string>();
            // The synthetic root stands in for <Screen> itself, so point at that.
            var rootNode = new ElementNode("__screen_root__") { Line = LineOf(el) };
            var screen = new ScreenDef(name, rootNode);

            var canvasAttr = el.GetAttribute("canvas");
            if (!string.IsNullOrEmpty(canvasAttr))
            {
                screen.CanvasMode = canvasAttr switch
                {
                    "overlay" => CanvasMode.Overlay,
                    "camera" => CanvasMode.Camera,
                    "world" => CanvasMode.World,
                    _ => throw new ParseException(
                        $"<Screen name='{name}'>: invalid canvas='{canvasAttr}' " +
                        $"(expected 'overlay', 'camera', or 'world')"),
                };
            }

            // <Screen reference="WxH"> stored on rootNode.Attributes so VariantResolver
            // can pick base + .variant overrides uniformly at runtime.
            if (el.HasAttribute("reference"))
            {
                var referenceAttr = el.GetAttribute("reference");
                if (!string.IsNullOrEmpty(referenceAttr))
                    ReferenceSyntax.Parse(
                        referenceAttr, $"<Screen name='{name}' reference>");
                rootNode.Attributes["reference"] = referenceAttr;
            }

            // <Screen reference.<variant>="..."> — same shape as ElementNode VariantOverrides.
            foreach (System.Xml.XmlAttribute a in el.Attributes)
            {
                if (!a.Name.StartsWith("reference.")) continue;
                var variant = a.Name.Substring("reference.".Length);
                if (string.IsNullOrEmpty(variant) || variant.Contains("."))
                    throw new ParseException(
                        $"<Screen name='{name}'>: malformed attribute '{a.Name}' " +
                        $"(variant suffix must be 'reference.variant' with no further dots)");
                if (!string.IsNullOrEmpty(a.Value))
                    ReferenceSyntax.Parse(
                        a.Value, $"<Screen name='{name}' {a.Name}>");
                if (!rootNode.VariantOverrides.TryGetValue("reference", out var list))
                {
                    list = new System.Collections.Generic.List<(string, string)>();
                    rootNode.VariantOverrides["reference"] = list;
                }
                list.Add((variant, a.Value));
            }

            // <Screen scale-mode="auto|pixel"> — parse-time validation only checks the
            // enum value. "Pixel requires reference=" is enforced at runtime instead,
            // because variant + DefaultScaleMode combinations can't be resolved here.
            if (el.HasAttribute("scale-mode"))
            {
                var scaleAttr = el.GetAttribute("scale-mode");
                ValidateScaleMode(scaleAttr, $"<Screen name='{name}' scale-mode>");
                rootNode.Attributes["scale-mode"] = scaleAttr;
            }

            // <Screen scale-mode.<variant>="..."> — same shape as ElementNode VariantOverrides.
            foreach (System.Xml.XmlAttribute a in el.Attributes)
            {
                if (!a.Name.StartsWith("scale-mode.")) continue;
                var variant = a.Name.Substring("scale-mode.".Length);
                if (string.IsNullOrEmpty(variant) || variant.Contains("."))
                    throw new ParseException(
                        $"<Screen name='{name}'>: malformed attribute '{a.Name}' " +
                        $"(variant suffix must be 'scale-mode.variant' with no further dots)");
                ValidateScaleMode(a.Value, $"<Screen name='{name}' {a.Name}>");
                if (!rootNode.VariantOverrides.TryGetValue("scale-mode", out var list))
                {
                    list = new System.Collections.Generic.List<(string, string)>();
                    rootNode.VariantOverrides["scale-mode"] = list;
                }
                list.Add((variant, a.Value));
            }

            // <Screen sfx="…"> / sfx.<variant>: the open / close cue keys (spec 2026-11-23-ui-sfx-cues §5.5). Stored
            // as written; the grammar is lint's (PUI-SFX-VALUE) and the runtime's warning, like on any element.
            foreach (System.Xml.XmlAttribute a in el.Attributes)
            {
                if (a.Name == "sfx")
                {
                    rootNode.Attributes["sfx"] = a.Value;
                    continue;
                }
                if (!a.Name.StartsWith("sfx.")) continue;
                var variant = a.Name.Substring("sfx.".Length);
                if (string.IsNullOrEmpty(variant) || variant.Contains("."))
                    throw new ParseException(
                        $"<Screen name='{name}'>: malformed attribute '{a.Name}' " +
                        $"(variant suffix must be 'sfx.variant' with no further dots)");
                if (!rootNode.VariantOverrides.TryGetValue("sfx", out var list))
                {
                    list = new System.Collections.Generic.List<(string, string)>();
                    rootNode.VariantOverrides["sfx"] = list;
                }
                list.Add((variant, a.Value));
            }

            var seenWhen = new System.Collections.Generic.HashSet<string>();

            foreach (XmlNode c in el.ChildNodes)
            {
                if (c is not XmlElement child_el) continue;
                if (child_el.Name == "Import")
                    throw new ParseException(
                        $"<Screen name='{name}'>: <Import> only allowed as top-level element");
                if (child_el.Name == "Variant")
                {
                    var when = child_el.GetAttribute("when").Trim();
                    if (!string.IsNullOrEmpty(when) && !seenWhen.Add(when))
                        throw new ParseException(
                            $"<Screen name='{name}'>: duplicate <Variant when='{when}'>");
                    ParseVariantBlock(child_el, screen, idsInScreen);
                }
                else
                {
                    ParseChild(child_el, rootNode.Children, idsInScreen);
                }
            }
            // <FocusCursor> 是 Screen 级声明，不进控件树（否则会被当未知控件实例化报错）。抽到 ScreenDef。
            for (int i = rootNode.Children.Count - 1; i >= 0; i--)
            {
                if (rootNode.Children[i].Tag != "FocusCursor") continue;
                if (rootNode.Children[i].PreviewOnly)
                    throw new ParseException(
                        $"<Screen name='{name}'>: <FocusCursor> cannot be inside a <{PreviewTag}> block — it is a "
                        + "Screen-level declaration, not content.");
                if (screen.FocusCursor == null) screen.FocusCursor = rootNode.Children[i];
                rootNode.Children.RemoveAt(i);
            }
            doc.Screens.Add(screen);
        }

        private static void ParseTemplate(XmlElement el, UIDocument doc)
        {
            var name = el.GetAttribute("name");
            if (string.IsNullOrEmpty(name))
                throw new ParseException("<Template> requires name attribute");
            if (doc.Templates.ContainsKey(name))
                throw new ParseException($"Duplicate <Template name='{name}'>");
            if (name == PreviewTag)
                throw new ParseException(
                    $"<Template name='{PreviewTag}'>: '{PreviewTag}' is a reserved element (content built only while "
                    + "previewing), so this template could never be invoked — give it another name.");

            var tpl = new TemplateDef(name);
            var paramNames = new System.Collections.Generic.HashSet<string>();
            var sawBody = false;
            ElementNode body = null;

            foreach (XmlNode c in el.ChildNodes)
            {
                if (c is not XmlElement ce) continue;
                if (ce.Name == "Import")
                    throw new ParseException(
                        $"<Template name='{name}'>: <Import> only allowed as top-level element");
                if (ce.Name == "Param")
                {
                    if (sawBody)
                        throw new ParseException(
                            $"<Template name='{name}'>: <Param> must appear before any body element");
                    var pname = ce.GetAttribute("name");
                    if (string.IsNullOrEmpty(pname))
                        throw new ParseException(
                            $"<Template name='{name}'>: <Param> requires name attribute");
                    if (!paramNames.Add(pname))
                        throw new ParseException(
                            $"<Template name='{name}'>: duplicate <Param name='{pname}'>");
                    // A common attribute on an invocation lands on the instance root AND fills a Param of the same
                    // name, so the value would reach two places (spec 2026-11-23-ui-sfx-cues P18).
                    if (pname == "sfx")
                        throw new ParseException(
                            $"<Template name='{name}'>: <Param name='sfx'> shadows the common attribute sfx — an " +
                            "invocation's sfx= already lands on the template's root. Name the Param after what it " +
                            "sets (e.g. <Param name='clickSfx' default=''/>, then sfx=\"{{clickSfx}}\" on the control).");

                    foreach (XmlAttribute pa in ce.Attributes)
                    {
                        if (pa.Name == "name" || pa.Name == "default") continue;
                        if (pa.Name.StartsWith("default.") || pa.Name.StartsWith("name."))
                            throw new ParseException(
                                $"<Param name='{pname}'>: '{pa.Name}' cannot carry .variant suffix");
                        // 其他属性 M2 行为是隐式忽略，M3 维持
                    }

                    var def = ce.HasAttribute("default") ? ce.GetAttribute("default") : null;
                    tpl.Params.Add(new ParamDef(pname, def));
                }
                else
                {
                    if (sawBody)
                        throw new ParseException(
                            $"<Template name='{name}'> must have exactly one root element");
                    if (ce.Name == PreviewTag)
                        throw new ParseException(
                            $"<Template name='{name}'>: <{PreviewTag}> cannot be a template's root — the whole template "
                            + "would exist only while previewing. Wrap the invocation in <Preview> instead.");
                    sawBody = true;
                    var tplIds = new System.Collections.Generic.HashSet<string>();
                    body = ParseElement(ce, tplIds);
                }
            }
            if (!sawBody)
                throw new ParseException(
                    $"<Template name='{name}'> must have one root element after <Param>s");

            tpl.Body = body;
            doc.Templates[name] = tpl;
        }

        /// <summary>
        /// Structural attributes that decide a node's identity or existence rather than its look.
        /// A style is broadcast onto many nodes, so letting it carry these would either collide
        /// (two nodes with the same id) or silently delete subtrees (a shared <c>if</c>).
        /// </summary>
        private static readonly string[] StyleForbiddenAttrs = { "id", "if", "class", "bind" };

        /// <summary>
        /// A theme-scoped <c>&lt;Style&gt;</c> rejects everything a global one does, plus two groups
        /// that only become a problem once a pack can change while a Screen is open. See spec §6.3.
        /// </summary>
        private static readonly string[] ThemeStyleForbiddenAttrs =
        {
            "id", "if", "class", "bind",
            // hidden / interactable are runtime-owned too, but stay ALLOWED: a theme switching skin
            // layers with <Style hidden=> is the sample's idiom; a touched node just stops following.
            "text", "isOn", "value", "current", "expanded", "selected",
            "mask", "showMask", "maskPadding",
        };

        private static string ForbiddenAttrReason(string name) => name switch
        {
            "id" or "if" or "class" or "bind" =>
                "identifies a node, and a style is shared by many nodes",
            "text" or "isOn" or "value" or "current" or "expanded" or "selected" =>
                "is runtime-owned state - ControlAttributeApplier stops replaying it once code has "
                + "taken it over, so a theme's value would be swallowed some of the time, which is "
                + "worse than never applying",
            "mask" or "showMask" or "maskPadding" =>
                "switches mask mode, which PUI-MASK-VARIANT already declares unsupported in v1 "
                + "(it would need AddComponent / Destroy while the Screen is open); a theme must not "
                + "become a second door into the same unsupported operation",
            _ => "is not allowed here",
        };

        private static void ParseStyle(XmlElement el, UIDocument doc)
        {
            var style = ParseStylePack(el, ownerPrefix: "", StyleForbiddenAttrs);
            if (doc.Styles.ContainsKey(style.Name))
                throw new ParseException($"duplicate <Style name=\"{style.Name}\"> within document");
            doc.Styles[style.Name] = style;
        }

        /// <summary>
        /// The <c>&lt;Style&gt;</c> attribute-pack grammar, shared by the top-level element and the
        /// theme-scoped one. <paramref name="ownerPrefix"/> is prepended to every diagnostic so a
        /// theme-nested style names its theme; <paramref name="forbidden"/> is the only other thing
        /// that differs between the two (see <see cref="ThemeStyleForbiddenAttrs"/>).
        /// </summary>
        /// <summary>
        /// A style's identity INCLUDES its namespace: a commons library imported <c>as="ui"</c> keys
        /// its packs <c>ui:card</c> and that is how <c>class=</c> reaches them. So a theme override
        /// must be able to spell the namespace too — an imported skin library is exactly what a theme
        /// most wants to re-skin.
        ///
        /// <para>A TOP-LEVEL <c>&lt;Style&gt;</c> may not: its namespace comes from the <c>as=</c> of
        /// whoever imports the document, never from the name it writes for itself. Saying so beats
        /// letting the colon through and producing a style nothing can address.</para>
        /// </summary>
        private static void ValidateStyleName(string name, string ownerPrefix, bool allowNamespace)
        {
            var sep = name.IndexOf(':');
            if (sep < 0)
            {
                if (!KebabRx.IsMatch(name))
                    throw new ParseException(
                        $"{ownerPrefix}<Style name=\"{name}\">: style name must be kebab-case [a-z0-9-]");
                return;
            }

            if (!allowNamespace)
                throw new ParseException(
                    $"{ownerPrefix}<Style name=\"{name}\">: a top-level style takes a bare name — " +
                    "its namespace comes from the as= of whoever <Import>s this document, not from " +
                    "the name written here. (A <Style> INSIDE a <Theme> may write 'ns:name' to " +
                    "override an imported pack.)");

            var ns = name.Substring(0, sep);
            var local = name.Substring(sep + 1);
            if (!KebabRx.IsMatch(ns) || !KebabRx.IsMatch(local))
                throw new ParseException(
                    $"{ownerPrefix}<Style name=\"{name}\">: both halves of a namespaced style name " +
                    "must be kebab-case [a-z0-9-] (expected 'namespace:style')");
        }

        private static StyleDef ParseStylePack(
            XmlElement el, string ownerPrefix, string[] forbidden, bool allowNamespace = false)
        {
            var name = el.GetAttribute("name");
            if (string.IsNullOrEmpty(name))
                throw new ParseException($"{ownerPrefix}<Style>: missing required attribute 'name'");
            ValidateStyleName(name, ownerPrefix, allowNamespace);

            foreach (XmlNode c in el.ChildNodes)
            {
                if (c is XmlElement child)
                    throw new ParseException(
                        $"{ownerPrefix}<Style name=\"{name}\">: unexpected child <{child.Name}> " +
                        "(a style is an attribute pack and takes no children)");
            }

            var style = new StyleDef(name);

            foreach (XmlAttribute attr in el.Attributes)
            {
                if (attr.Name == "name") continue;

                var attrDot = attr.Name.IndexOf('.');
                var baseName = attrDot < 0 ? attr.Name : attr.Name.Substring(0, attrDot);

                foreach (var banned in forbidden)
                {
                    if (baseName != banned) continue;
                    throw new ParseException(
                        $"{ownerPrefix}<Style name=\"{name}\">: '{attr.Name}' is not a style " +
                        $"attribute — '{banned}' {ForbiddenAttrReason(banned)}");
                }

                if (attrDot < 0)
                {
                    style.Attributes[attr.Name] = attr.Value;
                    continue;
                }

                if (attrDot == 0 || attrDot == attr.Name.Length - 1)
                    throw new ParseException(
                        $"{ownerPrefix}<Style name=\"{name}\">: malformed attribute '{attr.Name}' " +
                        "(variant suffix must be 'name.variant')");

                var variant = attr.Name.Substring(attrDot + 1);
                if (variant.Contains('.'))
                    throw new ParseException(
                        $"{ownerPrefix}<Style name=\"{name}\">: attribute '{attr.Name}' has '.' inside " +
                        "the variant name (use '-' for compound names like 'mobile-portrait')");

                if (!style.VariantOverrides.TryGetValue(baseName, out var list))
                {
                    list = new System.Collections.Generic.List<(string, string)>();
                    style.VariantOverrides[baseName] = list;
                }
                list.Add((variant, attr.Value));
            }

            if (style.Attributes.Count == 0 && style.VariantOverrides.Count == 0)
                throw new ParseException(
                    $"{ownerPrefix}<Style name=\"{name}\">: declares no attributes");

            return style;
        }

        private static void ParseVariantBlock(XmlElement el, ScreenDef screen,
                                      System.Collections.Generic.HashSet<string> idsInScreen)
        {
            var when = el.GetAttribute("when").Trim();
            if (string.IsNullOrEmpty(when))
                throw new ParseException("<Variant> requires 'when' attribute");

            var block = new VariantBlock(when);

            foreach (XmlNode c in el.ChildNodes)
            {
                if (c is not XmlElement ce) continue;
                if (ce.Name != "Add")
                    throw new ParseException(
                        $"<Variant when='{when}'>: only <Add> elements allowed (got <{ce.Name}>)");

                var add = new AddDirective();
                var into = ce.GetAttribute("into");
                if (string.IsNullOrEmpty(into))
                    throw new ParseException(
                        $"<Add> inside <Variant when='{when}'>: 'into' attribute is required");
                add.IntoPath = into;
                if (ce.HasAttribute("at")) add.At = ce.GetAttribute("at");

                foreach (XmlNode ac in ce.ChildNodes)
                    if (ac is XmlElement ace)
                        ParseChild(ace, add.Children, idsInScreen);

                if (add.Children.Count == 0)
                    throw new ParseException(
                        $"<Add into='{into}'> inside <Variant when='{when}'>: must contain at least one child element");

                block.Adds.Add(add);
            }

            if (block.Adds.Count == 0)
                throw new ParseException(
                    $"<Variant when='{when}'>: must contain at least one <Add>");

            screen.Variants.Add(block);
        }

        /// <summary>The structural element whose content is built only while previewing (spec 2026-12-16 preview-block).</summary>
        internal const string PreviewTag = "Preview";

        /// <summary>
        /// Parses one child element into <paramref name="into"/>. A <c>&lt;Preview&gt;</c> block is not a node: its
        /// children take its place among their siblings, flagged <see cref="ElementNode.PreviewOnly"/>, so every rule
        /// about direct children sees them where they were written (spec 2026-12-16 preview-block §3.1).
        /// </summary>
        private static void ParseChild(XmlElement el, System.Collections.Generic.List<ElementNode> into,
                                       System.Collections.Generic.HashSet<string> idsInScope)
        {
            if (el.Name != PreviewTag)
            {
                into.Add(ParseElement(el, idsInScope));
                return;
            }

            if (el.Attributes.Count > 0)
                throw new ParseException(
                    $"<{PreviewTag}> takes no attributes — it only marks content that UI Preview builds and the game "
                    + "does not. Put the attributes on the elements inside it.");
            foreach (XmlNode c in el.ChildNodes)
            {
                if ((c is XmlText text && !string.IsNullOrWhiteSpace(text.Value))
                    || (c is XmlCDataSection cdata && !string.IsNullOrWhiteSpace(cdata.Value)))
                    throw new ParseException(
                        $"<{PreviewTag}> holds elements, not text — wrap the sample text in a <Text>.");
            }
            foreach (XmlNode c in el.ChildNodes)
            {
                if (c is not XmlElement child) continue;
                var first = into.Count;
                ParseChild(child, into, idsInScope);
                for (var i = first; i < into.Count; i++) into[i].PreviewOnly = true;
            }
        }

        private static ElementNode ParseElement(XmlElement el,
                                        System.Collections.Generic.HashSet<string> idsInScope)
        {
            string ns = null;
            var tag = el.Name;
            var dot = tag.IndexOf('.');
            if (dot >= 0)
            {
                if (dot == 0 || dot == tag.Length - 1)
                    throw new ParseException(
                        $"malformed namespaced tag '{tag}'");
                if (tag.IndexOf('.', dot + 1) >= 0)
                    throw new ParseException(
                        $"tag '{tag}' has multiple dots; namespace tags must be 'ns.Name' (one dot)");
                ns = tag.Substring(0, dot);
                tag = tag.Substring(dot + 1);
            }
            var node = new ElementNode(tag, ns)
            {
                Line = LineOf(el),
                LeadingComments = CollectLeadingComments(el),
            };

            // <Header> is a structural marker inside <Collapsible>, not a control: it names WHICH
            // children go into the header bar and nothing else. Everything about the bar itself is
            // an attribute on the Collapsible, so an attribute here would be a second place to say
            // the same thing (spec 2026-08-31-collapsible-design §4.2).
            if (tag == "Header" && ns == null && el.Attributes.Count > 0)
                throw new ParseException(
                    "<Header> takes no attributes — it only marks which children make up the header "
                    + "bar. Size it with headerHeight= on the <Collapsible>, skin it with "
                    + "headerColor= / headerSprite=, and position its contents on the children "
                    + "themselves.");

            foreach (XmlAttribute attr in el.Attributes)
            {
                if (attr.Name == "id")
                {
                    if (!idsInScope.Add(attr.Value))
                        throw new ParseException(
                            $"Duplicate id='{attr.Value}' within scope");
                    node.Id = attr.Value;
                    continue;
                }

                var attrDot = attr.Name.IndexOf('.');
                if (attrDot < 0)
                {
                    node.Attributes[attr.Name] = attr.Value;
                    continue;
                }

                if (attrDot == 0 || attrDot == attr.Name.Length - 1)
                    throw new ParseException(
                        $"<{el.Name}>: malformed attribute '{attr.Name}' (variant suffix must be 'name.variant')");

                var baseName = attr.Name.Substring(0, attrDot);
                var variant = attr.Name.Substring(attrDot + 1);

                if (variant.Contains('.'))
                    throw new ParseException(
                        $"<{el.Name}>: attribute '{attr.Name}' has '.' inside variant name " +
                        $"(use '-' for compound names like 'mobile-portrait')");

                if (baseName == "id")
                    throw new ParseException(
                        $"<{el.Name}>: 'id' cannot carry .variant suffix (id='{attr.Value}')");

                if (!node.VariantOverrides.TryGetValue(baseName, out var list))
                {
                    list = new System.Collections.Generic.List<(string, string)>();
                    node.VariantOverrides[baseName] = list;
                }
                list.Add((variant, attr.Value));
            }

            // Capture raw attribute values for attrs containing {{...}} (for runtime re-substitution on translated msgstr).
            foreach (var kv in node.Attributes)
            {
                if (kv.Value != null && kv.Value.Contains("{{"))
                    node.AttributesRaw[kv.Key] = kv.Value;
            }

            // 文本简写
            bool hasElement = false, hasText = false;
            foreach (XmlNode c in el.ChildNodes)
            {
                if (c is XmlElement) hasElement = true;
                else if (c is XmlText txt && !string.IsNullOrWhiteSpace(txt.Value)) hasText = true;
                else if (c is XmlCDataSection cdata && !string.IsNullOrWhiteSpace(cdata.Value)) hasText = true;
            }
            if (hasText && hasElement)
                throw new ParseException(
                    $"<{el.Name}> mixes text and child elements; not allowed");
            if (hasText && !hasElement)
            {
                // Trim both: XML preserves formatting whitespace by default, but for
                // UI text content the leading/trailing whitespace from pretty-printed
                // source files (e.g. <Text>\n  {{label}}\n</Text>) is never wanted —
                // it would otherwise leak into TrResolver's lookup key and the final
                // rendered string (since runtime uses TextContentRaw as the format).
                var dedented = StripCommonIndent(el.InnerText).Trim();
                node.TextContent = dedented;
                node.TextContentRaw = dedented;
            }

            foreach (XmlNode c in el.ChildNodes)
                if (c is XmlElement child_el)
                    ParseChild(child_el, node.Children, idsInScope);

            // <Icon> 校验：name 必填、必须匹配 ns:icon 形式（含 Variant 覆盖）。
            // Template Param 占位符 (`{{x}}`) 在 TemplateExpander 之后才替换；parse
            // 阶段还看不到最终值，跳过格式校验（SpriteAtlasSyncer 同样把 '{{' 视作 dynamic）。
            if (tag == "Icon" && ns == null)
            {
                if (!node.Attributes.TryGetValue("name", out var iconName) || string.IsNullOrEmpty(iconName))
                    throw new ParseException("Icon: 'name' is required");
                if (!iconName.Contains("{{") && !IsValidIconName(iconName))
                    throw new ParseException(
                        $"Icon: 'name' must be 'set:icon' (got '{iconName}')");
                if (node.VariantOverrides.TryGetValue("name", out var nameOverrides))
                {
                    foreach (var (variant, value) in nameOverrides)
                    {
                        if (string.IsNullOrEmpty(value))
                            throw new ParseException(
                                $"Icon: name.{variant} must be 'set:icon' (got '{value}')");
                        if (!value.Contains("{{") && !IsValidIconName(value))
                            throw new ParseException(
                                $"Icon: name.{variant} must be 'set:icon' (got '{value}')");
                    }
                }
            }

            // <SafeArea> 校验：仍禁止形状类 layout 属性（anchor/size/width/height/pivot），
            // 几何固定为"stretch + per-edge max(margin, deviceInset)"。
            // `margin` 在 v2 (2026-05-26-safearea-margin-absorb-v2) 已解禁 —— 它是 SafeArea
            // 自身的设计 margin，跟 device safe-area inset 取大。
            if (tag == "SafeArea" && ns == null)
            {
                foreach (var key in new[] { "anchor", "size", "width", "height", "pivot" })
                {
                    if (node.Attributes.ContainsKey(key))
                        throw new ParseException(
                            $"<SafeArea> does not accept attribute '{key}'; " +
                            $"SafeArea is always stretched to its parent. " +
                            $"Use <SafeArea margin=\"...\"> for inset (absorbed by device safe area).");
                    if (node.VariantOverrides.ContainsKey(key))
                        throw new ParseException(
                            $"<SafeArea> does not accept variant override for '{key}'; " +
                            $"SafeArea is always stretched to its parent.");
                }
            }

            // size/width/height == "native" 仅 <Icon> 允许（含 Variant 覆盖）
            if (!(tag == "Icon" && ns == null))
            {
                foreach (var key in new[] { "size", "width", "height" })
                {
                    if (node.Attributes.TryGetValue(key, out var v) && v == "native")
                        throw new ParseException(
                            $"<{tag}>: native size only allowed on <Icon> (attribute '{key}')");
                    if (node.VariantOverrides.TryGetValue(key, out var keyOverrides))
                    {
                        foreach (var (variant, value) in keyOverrides)
                        {
                            if (value == "native")
                                throw new ParseException(
                                    $"<{tag}>: native size only allowed on <Icon> (attribute '{key}.{variant}')");
                        }
                    }
                }
            }

            // scale: positive float, applied at runtime as RectTransform.localScale.
            // Validate at parse so authors get errors at load, not silent runtime no-ops.
            // <Animation> is exempt — its `scale` is a 'from:to' keyframe spec parsed by
            // AnimationSpec.ParseScaleFromTo at runtime, not a static localScale value.
            if (!(tag == "Animation" && ns == null))
            {
                var nodeContext = $"<{tag}{(string.IsNullOrEmpty(node.Id) ? "" : $" id='{node.Id}'")}>";
                if (node.Attributes.TryGetValue("scale", out var psValue))
                    ValidateScale(psValue, $"{nodeContext} scale");
                if (node.VariantOverrides.TryGetValue("scale", out var psVariants))
                {
                    foreach (var (variant, value) in psVariants)
                        ValidateScale(value, $"{nodeContext} scale.{variant}", isVariantOverride: true);
                }
            }

            return node;
        }

        private static void ValidateScaleMode(string raw, string contextLabel)
        {
            // Empty string means "inherit UI.DefaultScaleMode"; runtime semantics decide.
            if (string.IsNullOrEmpty(raw)) return;
            if (raw == "auto" || raw == "pixel") return;
            throw new ParseException(
                $"{contextLabel}: invalid value '{raw}' (expected 'auto' or 'pixel')");
        }

        private static void ValidateScale(string raw, string contextLabel, bool isVariantOverride = false)
        {
            // scale="N" sets RectTransform.localScale = N (relative to layout box; works in
            // any scale-mode). Must be a positive float. N=1 is the no-op identity.
            // scale="Nx" (N positive integer) is the device-density form: localScale =
            // N / canvasFactor at runtime — locks the element to N physical pixels per
            // design-unit. See 2026-05-31-scale-device-density-design.md.
            // scale="<r>r" (r positive float) is the canvas-relative snapped form: localScale =
            // round(canvasFactor × r) / canvasFactor at runtime — scales with the factor but the
            // net physical-px/unit snaps to the nearest integer, keeping pixel alignment while
            // still responding to window size. See 2026-06-01-scale-canvas-relative-snap-design.md.
            // scale.variant="" (empty, variant override only) means "clear / restore identity".
            if (string.IsNullOrEmpty(raw))
            {
                if (isVariantOverride) return;   // empty variant override → identity at runtime
                throw new ParseException(
                    $"{contextLabel}: value cannot be empty " +
                    $"(expected a positive number like '0.5', a device-density like '2x', " +
                    $"or a canvas-relative scale like '0.5r')");
            }

            if (raw.Length >= 2 && raw[raw.Length - 1] == 'x')
            {
                var num = raw.Substring(0, raw.Length - 1);
                if (int.TryParse(num, System.Globalization.NumberStyles.None,
                                 System.Globalization.CultureInfo.InvariantCulture, out var n) && n >= 1)
                    return;
                throw new ParseException(
                    $"{contextLabel}: invalid device-density '{raw}' " +
                    $"(expected a positive integer before 'x', e.g. '1x' or '2x')");
            }

            if (raw.Length >= 2 && raw[raw.Length - 1] == 'r')
            {
                var num = raw.Substring(0, raw.Length - 1);
                if (float.TryParse(num, System.Globalization.NumberStyles.Float,
                                   System.Globalization.CultureInfo.InvariantCulture, out var rr) && rr > 0f)
                    return;
                throw new ParseException(
                    $"{contextLabel}: invalid canvas-relative scale '{raw}' " +
                    $"(expected a positive number before lowercase 'r', e.g. '0.5r' or '0.25r')");
            }

            if (!float.TryParse(raw, System.Globalization.NumberStyles.Float,
                                System.Globalization.CultureInfo.InvariantCulture, out var v) || v <= 0f)
                throw new ParseException(
                    $"{contextLabel}: invalid value '{raw}' " +
                    $"(expected a positive number like '0.5', a device-density like '2x', " +
                    $"or a canvas-relative scale like '0.5r')");
        }

        // Strip the common leading-whitespace indentation shared by all non-blank lines so that
        // multi-line CDATA/text content indented to match the surrounding XML does not carry that
        // indentation into the content. Without this, whitespace-significant content (e.g.
        // <Markdown>) mis-parses XML-aligned lines as an indented code block. Single-line and
        // already-flush content are unaffected. (textwrap.dedent semantics; preserves relative indent.)
        private static string StripCommonIndent(string s)
        {
            if (string.IsNullOrEmpty(s) || s.IndexOf('\n') < 0) return s;
            var lines = s.Replace("\r\n", "\n").Split('\n');
            int min = int.MaxValue;
            foreach (var line in lines)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                int i = 0;
                while (i < line.Length && (line[i] == ' ' || line[i] == '\t')) i++;
                if (i < min) min = i;
            }
            if (min == int.MaxValue || min == 0) return string.Join("\n", lines);
            for (int k = 0; k < lines.Length; k++)
                lines[k] = string.IsNullOrWhiteSpace(lines[k]) ? "" : lines[k].Substring(min);
            return string.Join("\n", lines);
        }

        private static bool IsValidIconName(string name)
        {
            var colon = name.IndexOf(':');
            if (colon <= 0 || colon == name.Length - 1) return false;
            for (var i = 0; i < name.Length; i++)
            {
                if (i == colon) continue;
                var c = name[i];
                if (i < colon)
                {
                    // Set name is a reference key matching SpriteSet.setName — strict.
                    var alnum = (c >= 'a' && c <= 'z')
                                || (c >= 'A' && c <= 'Z')
                                || (c >= '0' && c <= '9')
                                || c == '-' || c == '_';
                    if (!alnum) return false;
                }
                else
                {
                    // Icon-name half mirrors the filesystem path (sans extension):
                    // '/'-separated, may contain spaces, '&', parens, commas, etc.
                    // Only forbid the ':' delimiter (a second one is ambiguous) and
                    // raw control chars.
                    if (c == ':' || char.IsControl(c)) return false;
                }
            }
            return true;
        }
    }
}
