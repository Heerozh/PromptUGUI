using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Xml;
using PromptUGUI.Parser;
using PromptUGUI.Registry;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;

namespace PromptUGUI.Editor
{
    [NoAutoStaticsCleanup]
    public static class XsdGenerator
    {
        /// <summary>Collect all `<Template name="...">` bare names from the given
        /// .ui.xml file paths. Unparseable files are silently skipped (regen runs
        /// on every save and partial edits should not throw).</summary>
        public static HashSet<string> ScanTemplates(IEnumerable<string> filePaths)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var path in filePaths)
            {
                string text;
                try { text = File.ReadAllText(path); }
                catch (IOException) { continue; }
                IR.UIDocument doc;
                // ParseException = semantic, XmlException = malformed XML.
                // Both can occur during in-progress edits; skip silently.
                try { doc = UIDocumentParser.Parse(text); }
                catch (ParseException) { continue; }
                catch (XmlException) { continue; }
                foreach (var key in doc.Templates.Keys) names.Add(key);
            }
            return names;
        }

        /// <summary>Scan all *.ui.xml under Assets/ for Template definitions.
        /// Editor-only; uses AssetDatabase.</summary>
        public static HashSet<string> ScanProjectTemplates()
        {
            var paths = AssetDatabase.FindAssets("t:TextAsset")
                .Select(AssetDatabase.GUIDToAssetPath)
                .Where(p => p.EndsWith(".ui.xml", StringComparison.Ordinal));
            return ScanTemplates(paths);
        }

        // Schema is intentionally without targetNamespace: .ui.xml files use bare
        // element names + xsi:noNamespaceSchemaLocation. A targetNamespace would
        // require xmlns="..." on every <PromptUGUI> root and break authoring ergonomics.

        public static string Generate(ControlRegistry registry,
                                      IEnumerable<string> templateTags = null)
        {
            // Write to MemoryStream (not StringBuilder) so XmlWriter emits
            // encoding="utf-8" in the prolog matching the actual file bytes.
            // StringBuilder is UTF-16 internally → declaration would say utf-16.
            var ms = new MemoryStream();
            var settings = new XmlWriterSettings
            {
                Indent = true,
                IndentChars = "  ",
                // Default is Environment.NewLine (CRLF on Windows); the repo keeps text files LF.
                NewLineChars = "\n",
                NewLineHandling = NewLineHandling.Replace,
                Encoding = new UTF8Encoding(false),
                OmitXmlDeclaration = false,
            };
            using (var writer = XmlWriter.Create(ms, settings))
            {
                writer.WriteStartDocument();
                writer.WriteStartElement("xs", "schema", "http://www.w3.org/2001/XMLSchema");

                WriteCommonAttrGroup(writer);
                WritePromptUGUIRoot(writer);
                WriteImport(writer);
                WriteScreen(writer);
                WriteStyle(writer);
                WriteTemplate(writer);
                WriteTheme(writer);
                WriteColor(writer);
                WriteParam(writer);
                WriteSlot(writer);
                WriteHeader(writer);
                WritePreview(writer);
                WriteVariant(writer);
                WriteAdd(writer);

                // 8 primitives + their attributes
                // Frame's procedural visual layer (ProceduralPanel) — fill / shape / border / glow,
                // plus the glass fill mode and its weld groups. Frame is hand-listed rather than
                // reflected from [UIAttr], so every attribute added to it has to be added here too.
                WriteControl(writer, "Frame", new[]
                {
                    ("color", "xs:string", (string)null),
                    ("radius", "xs:string", (string)null),
                    ("borderWidth", "xs:string", (string)null),
                    ("borderColor", "xs:string", (string)null),
                    ("glow", "xs:string", (string)null),
                    ("glowColor", "xs:string", (string)null),
                    ("innerGlow", "xs:string", (string)null),
                    ("innerGlowColor", "xs:string", (string)null),
                    ("intensity", "xs:string", (string)null),
                    ("haze", "xs:string", (string)null),
                    ("hazeColor", "xs:string", (string)null),
                    ("hazeDrift", "xs:string", (string)null),
                    ("hazeDensity", "xs:string", (string)null),
                    ("hazeSpace", "xs:string", (string)null),
                    ("glass", "xs:string", (string)null),
                    ("frost", "xs:string", (string)null),
                    ("depth", "xs:string", (string)null),
                    ("dispersion", "xs:string", (string)null),
                    ("lightAngle", "xs:string", (string)null),
                    ("lightIntensity", "xs:string", (string)null),
                    ("saturation", "xs:string", (string)null),
                    ("noise", "xs:string", (string)null),
                    ("weld", "xs:string", (string)null),
                    ("seam", "xs:string", (string)null),
                    ("raycastTarget", "xs:boolean", (string)null),
                });
                // rotation / flip are mesh-level ([UIAttr] Image.Rotation / Image.Flip). Image is
                // hand-listed rather than reflected, so they have to be spelled out here; RawImage
                // gets them for free through ReflectControlAttrs.
                WriteControl(writer, "Image", new[] { ("color", "xs:string", (string)null), ("sprite", "xs:string", (string)null), ("type", "xs:string", (string)null), ("rotation", "xs:float", (string)null), ("flip", "xs:string", (string)null), ("blur", "xs:string", (string)null), ("glow", "xs:string", (string)null), ("glowColor", "xs:string", (string)null), ("intensity", "xs:string", (string)null), ("grayscale", "xs:boolean", (string)null), ("raycastTarget", "xs:boolean", (string)null) });
                WriteControl(writer, "Text", new[] { ("align", "xs:string", (string)null), ("color", "xs:string", (string)null), ("fontSize", "xs:float", (string)null), ("text", "xs:string", (string)null), ("wrap", "xs:string", (string)null), ("raycastTarget", "xs:string", (string)null) }, textContent: true);
                WriteControl(writer, "VStack", Array.Empty<(string, string, string)>());
                WriteControl(writer, "HStack", Array.Empty<(string, string, string)>());
                WriteControl(writer, "Grid", new[] { ("columns", "xs:int", (string)null), ("cellSize", "xs:string", (string)null) });
                // Btn is registered with defaultTextAttr='text' (BuiltinPrimitives) →
                // <Btn>开始</Btn> is shorthand for <Btn text="开始"/>. mixed='true' lets
                // the same element also nest <Text> children (template authoring).
                WriteControl(writer, "Btn", new[]
                {
                    ("color", "xs:string", (string)null),
                    ("sprite", "xs:string", (string)null),
                    // Pressed-state bg swap ([UIAttr] Btn.PressedSprite).
                    ("pressedSprite", "xs:string", (string)null),
                    // Press-offset content shift ([UIAttr] Btn.PressedOffset). Tab/Toggle get theirs by reflection.
                    ("pressedOffset", "xs:string", (string)null),
                    // State-driven absolute [UIAttr]s (Btn.HoverColor/PressedColor/DisabledColor).
                    // Btn is hardcoded here (not reflected), so list them explicitly.
                    ("hoverColor", "xs:string", (string)null),
                    ("pressedColor", "xs:string", (string)null),
                    ("disabledColor", "xs:string", (string)null),
                    // State-driven relative multiplier [UIAttr]s (Btn.HoverModulate/PressedModulate/DisabledModulate).
                    ("hoverModulate", "xs:string", (string)null),
                    ("pressedModulate", "xs:string", (string)null),
                    ("disabledModulate", "xs:string", (string)null),
                    // Hold to confirm (spec 2026-12-13-btn-hold): Btn.HoldAttr / HoldColor / HoldFill / HoldShake.
                    ("hold", "xs:string", (string)null),
                    ("holdColor", "xs:string", (string)null),
                    ("holdFill", "xs:string", (string)null),
                    ("holdShake", "xs:string", (string)null),
                    // Long press (spec 2026-12-22-btn-long-press): Btn.LongPressAttr.
                    ("longPress", "xs:string", (string)null),
                }, mixedContent: true);
                // XSD patterns are implicitly anchored to the entire value — no ^/$.
                // Match runtime parser's check (UIDocumentParser.IsValidIconName):
                // set name stays strict alnum/_-, icon-name half mirrors the filesystem
                // (path-like, '/'-separated; may contain spaces, '&', parens, commas, …).
                // Only the ':' delimiter is forbidden.
                // Second alternative `.*\{\{.*` accepts Template Param placeholders like
                // `{{iconName}}` or `solar:{{name}}` whose final form is decided at
                // TemplateExpander time — parser skips format check on those, XSD too.
                WriteControl(writer, "Icon", new[] { ("name", "xs:string", @"[A-Za-z0-9_\-]+:[^:]+|.*\{\{.*"), ("color", "xs:string", (string)null), ("rotation", "xs:float", (string)null), ("flip", "xs:string", (string)null), ("blur", "xs:string", (string)null), ("glow", "xs:string", (string)null), ("glowColor", "xs:string", (string)null), ("intensity", "xs:string", (string)null), ("grayscale", "xs:boolean", (string)null) });

                // Registered custom controls — exclude primitives, sort by tag
                var primitives = new HashSet<string> {
                    "Frame","Image","Icon","Text","VStack","HStack","Grid","Btn" };
                var customs = registry.All
                    .Where(x => !primitives.Contains(x.Tag))
                    .OrderBy(x => x.Tag, StringComparer.Ordinal)
                    .ToArray();

                foreach (var (tag, entry) in customs)
                {
                    var attrs = ReflectControlAttrs(entry.ControlType);
                    // defaultTextAttr=null means the control rejects text body at
                    // runtime; keep XSD element-only. Otherwise emit mixed='true' so
                    // <Tag>text</Tag> shorthand validates while still permitting child
                    // elements (e.g. <Btn><Text/></Btn>).
                    WriteControl(writer, tag, attrs, mixedContent: entry.DefaultTextAttr != null);
                }

                // Template tags from .ui.xml. Skip names already covered by primitives
                // or registered customs (would emit duplicate element declarations).
                // Templates have no schema-known attributes — Params come through
                // commonAttrs' xs:anyAttribute processContents="lax".
                var customTagSet = new HashSet<string>(customs.Select(x => x.Tag));
                var templates = (templateTags ?? Array.Empty<string>())
                    .Where(t => !string.IsNullOrEmpty(t)
                                && !primitives.Contains(t)
                                && !customTagSet.Contains(t))
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(t => t, StringComparer.Ordinal)
                    .ToArray();

                foreach (var tag in templates)
                    WriteControl(writer, tag, Array.Empty<(string, string, string)>());

                WriteControlGroup(writer,
                    customs.Select(x => x.Tag).Concat(templates).ToArray());

                writer.WriteEndElement();
                writer.WriteEndDocument();
            }
            return new UTF8Encoding(false).GetString(ms.ToArray());
        }

        public static void GenerateToFile(
            ControlRegistry registry,
            string assetPath = "Assets/PromptUGUI.gen.xsd",
            IEnumerable<string> templateTags = null)
        {
            // null means "scan project"; pass an explicit empty array to skip scanning.
            var tags = templateTags ?? ScanProjectTemplates();
            var xsd = Generate(registry, tags);
            System.IO.File.WriteAllText(assetPath, xsd, new UTF8Encoding(false));
            AssetDatabase.Refresh();
            UnityEngine.Debug.Log($"[PromptUGUI] XSD generated: {assetPath}");
        }

        // ---- Reflection helpers ----

        private static (string Name, string XsdType, string Pattern)[] ReflectControlAttrs(Type controlType)
        {
            var props = controlType.GetProperties(
                BindingFlags.Public | BindingFlags.Instance);
            var list = new List<(string, string, string)>();
            foreach (var p in props)
            {
                var ui = p.GetCustomAttribute<UIAttrAttribute>();
                if (ui == null || !p.CanWrite) continue;
                var name = ui.Name ?? CamelCase(p.Name);
                var xsdType = MapXsdType(p.PropertyType);
                if (xsdType == null)
                {
                    UnityEngine.Debug.LogWarning(
                        $"[PromptUGUI] XSD: skipping {controlType.Name}.{p.Name} — type {p.PropertyType.Name} not supported");
                    continue;
                }
                list.Add((name, xsdType, ui.Pattern));
            }
            list.Sort((a, b) => string.CompareOrdinal(a.Item1, b.Item1));
            return list.ToArray();
        }

        private static string MapXsdType(Type t)
        {
            if (t == typeof(string)) return "xs:string";
            if (t == typeof(int)) return "xs:int";
            if (t == typeof(float)) return "xs:float";
            if (t == typeof(bool)) return "xs:boolean";
            return null;
        }

        private static string CamelCase(string s) =>
            string.IsNullOrEmpty(s) ? s : char.ToLowerInvariant(s[0]) + s.Substring(1);

        // ---- Static schema fragments ----

        // Names emitted as part of <attributeGroup name="commonAttrs"/>. Per-control
        // [UIAttr] reflection skips any name in this set so the same attribute does
        // not appear twice in a complexType (XSD §3.4.3 forbids duplicates; .NET's
        // XmlSchemaSet rejects with "The attribute 'X' already exists.").
        private static readonly string[] _commonAttrNames = {
            "id","anchor","size","width","height","margin","pivot",
            "padding","spacing","hidden","interactable","scale","flow",
            // Control.StateReact ([UIAttr] on the base) — opts a graphic out of a parent
            // Btn's state-tint fan-out; applies to every control, so it's a common attr.
            "stateReact",
            // Drag and drop (Control base [UIAttr]s, spec 2026-11-16-drag-drop): legal on every element, and carried
            // onto a template instance root by its invocation.
            "drag", "drop", "dragHold", "dragHandle", "dragDuration", "dragGhost", "dragGhostSize",
            // UI sound cues (spec 2026-11-23-ui-sfx-cues §9): legal on every element, carried onto a template instance
            // root by its invocation.
            "sfx",
            // PUI-FONT-FLOOR's node-level floor (dp) — lint-only, legal on any element.
            "fontFloor",
            // <Style> reference. Consumed by TemplateExpander (StyleMerger) before any control
            // sees it, so it is legal on every element regardless of tag.
            "class" };
        private static readonly HashSet<string> _commonAttrSet =
            new HashSet<string>(_commonAttrNames, StringComparer.Ordinal);

        private static void WriteCommonAttrGroup(XmlWriter w)
        {
            w.WriteStartElement("xs", "attributeGroup", null);
            w.WriteAttributeString("name", "commonAttrs");
            foreach (var a in _commonAttrNames)
            {
                w.WriteStartElement("xs", "attribute", null);
                w.WriteAttributeString("name", a);
                w.WriteAttributeString("type", "xs:string");
                w.WriteEndElement();
            }
            w.WriteStartElement("xs", "anyAttribute", null);
            w.WriteAttributeString("processContents", "lax");
            w.WriteEndElement();
            w.WriteEndElement();
        }

        private static void WritePromptUGUIRoot(XmlWriter w)
        {
            w.WriteStartElement("xs", "element", null);
            w.WriteAttributeString("name", "PromptUGUI");
            w.WriteStartElement("xs", "complexType", null);
            w.WriteStartElement("xs", "choice", null);
            w.WriteAttributeString("maxOccurs", "unbounded");
            foreach (var name in new[] { "Import", "Screen", "Style", "Template", "Theme" })
            {
                w.WriteStartElement("xs", "element", null);
                w.WriteAttributeString("ref", name);
                w.WriteEndElement();
            }
            w.WriteEndElement();
            w.WriteStartElement("xs", "attribute", null);
            w.WriteAttributeString("name", "version");
            w.WriteAttributeString("use", "required");
            w.WriteAttributeString("type", "xs:string");
            w.WriteEndElement();
            w.WriteEndElement();
            w.WriteEndElement();
        }

        private static void WriteImport(XmlWriter w)
        {
            w.WriteStartElement("xs", "element", null);
            w.WriteAttributeString("name", "Import");
            w.WriteStartElement("xs", "complexType", null);
            foreach (var (n, req) in new[] { ("src", "required"), ("as", "optional") })
            {
                w.WriteStartElement("xs", "attribute", null);
                w.WriteAttributeString("name", n);
                w.WriteAttributeString("use", req);
                w.WriteAttributeString("type", "xs:string");
                w.WriteEndElement();
            }
            w.WriteEndElement();
            w.WriteEndElement();
        }

        private static void WriteStyle(XmlWriter w)
        {
            // A style is an open attribute pack: any attribute name any control accepts is legal
            // here, including `.variant` suffixes. Only `name` is schema-known; the rest ride
            // xs:anyAttribute, same as Template Params do.
            w.WriteStartElement("xs", "element", null);
            w.WriteAttributeString("name", "Style");
            w.WriteStartElement("xs", "complexType", null);
            w.WriteStartElement("xs", "attribute", null);
            w.WriteAttributeString("name", "name");
            w.WriteAttributeString("use", "required");
            w.WriteAttributeString("type", "xs:string");
            w.WriteEndElement();
            w.WriteStartElement("xs", "anyAttribute", null);
            w.WriteAttributeString("processContents", "lax");
            w.WriteEndElement();
            w.WriteEndElement();
            w.WriteEndElement();
        }

        private static void WriteScreen(XmlWriter w)
        {
            w.WriteStartElement("xs", "element", null);
            w.WriteAttributeString("name", "Screen");
            w.WriteStartElement("xs", "complexType", null);
            w.WriteStartElement("xs", "choice", null);
            w.WriteAttributeString("maxOccurs", "unbounded");
            w.WriteAttributeString("minOccurs", "0");
            w.WriteStartElement("xs", "group", null);
            w.WriteAttributeString("ref", "controlGroup");
            w.WriteEndElement();
            w.WriteStartElement("xs", "element", null);
            w.WriteAttributeString("ref", "Variant");
            w.WriteEndElement();
            w.WriteEndElement();
            w.WriteStartElement("xs", "attribute", null);
            w.WriteAttributeString("name", "name");
            w.WriteAttributeString("use", "required");
            w.WriteAttributeString("type", "xs:string");
            w.WriteEndElement();

            // canvas="overlay|camera|world", optional, default overlay
            w.WriteStartElement("xs", "attribute", null);
            w.WriteAttributeString("name", "canvas");
            w.WriteAttributeString("use", "optional");
            w.WriteStartElement("xs", "simpleType", null);
            w.WriteStartElement("xs", "restriction", null);
            w.WriteAttributeString("base", "xs:string");
            foreach (var v in new[] { "overlay", "camera", "world" })
            {
                w.WriteStartElement("xs", "enumeration", null);
                w.WriteAttributeString("value", v);
                w.WriteEndElement();
            }
            w.WriteEndElement();
            w.WriteEndElement();
            w.WriteEndElement();

            // reference="WxH", optional
            w.WriteStartElement("xs", "attribute", null);
            w.WriteAttributeString("name", "reference");
            w.WriteAttributeString("use", "optional");
            w.WriteAttributeString("type", "xs:string");
            w.WriteEndElement();

            // scale-mode="auto|pixel", optional
            w.WriteStartElement("xs", "attribute", null);
            w.WriteAttributeString("name", "scale-mode");
            w.WriteAttributeString("use", "optional");
            w.WriteStartElement("xs", "simpleType", null);
            w.WriteStartElement("xs", "restriction", null);
            w.WriteAttributeString("base", "xs:string");
            foreach (var v in new[] { "auto", "pixel" })
            {
                w.WriteStartElement("xs", "enumeration", null);
                w.WriteAttributeString("value", v);
                w.WriteEndElement();
            }
            w.WriteEndElement();
            w.WriteEndElement();
            w.WriteEndElement();

            // sfx="…", optional: the open / close cue keys (spec 2026-11-23-ui-sfx-cues §5.5).
            w.WriteStartElement("xs", "attribute", null);
            w.WriteAttributeString("name", "sfx");
            w.WriteAttributeString("use", "optional");
            w.WriteAttributeString("type", "xs:string");
            w.WriteEndElement();

            // Accept reference.<variant>="..." (open variant namespace). Must come
            // after all explicit attributes per XSD schema ordering rules.
            w.WriteStartElement("xs", "anyAttribute", null);
            w.WriteAttributeString("processContents", "lax");
            w.WriteEndElement();

            w.WriteEndElement(); // /complexType

            // xs:unique scopes id uniqueness to this Screen instance, mirroring
            // the parser's idsInScreen HashSet (UIDocumentParser.cs:83). The
            // .//* selector also covers <Variant>/<Add> descendants, which the
            // parser deliberately routes through the same Screen-level scope
            // (UIDocumentParser.cs:244).
            WriteIdUniqueConstraint(w, "screenIdUnique");

            w.WriteEndElement(); // /element
        }

        private static void WriteIdUniqueConstraint(XmlWriter w, string name)
        {
            w.WriteStartElement("xs", "unique", null);
            w.WriteAttributeString("name", name);
            w.WriteStartElement("xs", "selector", null);
            w.WriteAttributeString("xpath", ".//*");
            w.WriteEndElement();
            w.WriteStartElement("xs", "field", null);
            w.WriteAttributeString("xpath", "@id");
            w.WriteEndElement();
            w.WriteEndElement();
        }

        private static void WriteTemplate(XmlWriter w)
        {
            w.WriteStartElement("xs", "element", null);
            w.WriteAttributeString("name", "Template");
            w.WriteStartElement("xs", "complexType", null);
            w.WriteStartElement("xs", "sequence", null);
            w.WriteStartElement("xs", "element", null);
            w.WriteAttributeString("ref", "Param");
            w.WriteAttributeString("minOccurs", "0");
            w.WriteAttributeString("maxOccurs", "unbounded");
            w.WriteEndElement();
            // Body root: exactly one element from controlGroup. Spec §X: Template body
            // must have exactly one root. Was xs:any namespace="##local", but that
            // overlapped with <Param> and broke Unique Particle Attribution.
            w.WriteStartElement("xs", "group", null);
            w.WriteAttributeString("ref", "controlGroup");
            w.WriteEndElement();
            w.WriteEndElement();
            w.WriteStartElement("xs", "attribute", null);
            w.WriteAttributeString("name", "name");
            w.WriteAttributeString("use", "required");
            w.WriteAttributeString("type", "xs:string");
            w.WriteEndElement();
            w.WriteEndElement(); // /complexType

            // Mirrors parser's tplIds HashSet (UIDocumentParser.cs:206) — each
            // Template body has its own id scope, independent of any Screen.
            WriteIdUniqueConstraint(w, "templateIdUnique");

            w.WriteEndElement(); // /element
        }

        private static void WriteTheme(XmlWriter w)
        {
            w.WriteStartElement("xs", "element", null);
            w.WriteAttributeString("name", "Theme");
            w.WriteStartElement("xs", "complexType", null);
            w.WriteStartElement("xs", "sequence", null);
            w.WriteStartElement("xs", "element", null);
            w.WriteAttributeString("ref", "Color");
            w.WriteAttributeString("minOccurs", "0");
            w.WriteAttributeString("maxOccurs", "unbounded");
            w.WriteEndElement();
            w.WriteEndElement();
            w.WriteStartElement("xs", "attribute", null);
            w.WriteAttributeString("name", "name");
            w.WriteAttributeString("use", "required");
            w.WriteAttributeString("type", "xs:string");
            w.WriteEndElement();
            w.WriteStartElement("xs", "attribute", null);
            w.WriteAttributeString("name", "base");
            w.WriteAttributeString("use", "optional");
            w.WriteAttributeString("type", "xs:string");
            w.WriteEndElement();
            w.WriteEndElement(); // /complexType
            w.WriteEndElement(); // /element
        }

        private static void WriteColor(XmlWriter w)
        {
            w.WriteStartElement("xs", "element", null);
            w.WriteAttributeString("name", "Color");
            w.WriteStartElement("xs", "complexType", null);
            w.WriteStartElement("xs", "attribute", null);
            w.WriteAttributeString("name", "name");
            w.WriteAttributeString("use", "required");
            w.WriteAttributeString("type", "xs:string");
            w.WriteEndElement();
            w.WriteStartElement("xs", "attribute", null);
            w.WriteAttributeString("name", "value");
            w.WriteAttributeString("use", "required");
            w.WriteAttributeString("type", "xs:string");
            w.WriteEndElement();
            w.WriteEndElement(); // /complexType
            w.WriteEndElement(); // /element
        }

        private static void WriteParam(XmlWriter w)
        {
            w.WriteStartElement("xs", "element", null);
            w.WriteAttributeString("name", "Param");
            w.WriteStartElement("xs", "complexType", null);
            foreach (var (n, req) in new[] { ("name", "required"), ("default", "optional") })
            {
                w.WriteStartElement("xs", "attribute", null);
                w.WriteAttributeString("name", n);
                w.WriteAttributeString("use", req);
                w.WriteAttributeString("type", "xs:string");
                w.WriteEndElement();
            }
            w.WriteEndElement();
            w.WriteEndElement();
        }

        private static void WriteSlot(XmlWriter w)
        {
            w.WriteStartElement("xs", "element", null);
            w.WriteAttributeString("name", "Slot");
            w.WriteStartElement("xs", "complexType", null);
            w.WriteEndElement();
            w.WriteEndElement();
        }

        // <Header> — the header-bar slot of <Collapsible>. Declared globally and listed in
        // controlGroup, exactly like <Slot>: the schema says "this element exists and holds
        // controls", and where it is legal is a lint rule (PUI-HEADER-OUTSIDE), not a grammar.
        private static void WriteHeader(XmlWriter w)
        {
            w.WriteStartElement("xs", "element", null);
            w.WriteAttributeString("name", "Header");
            w.WriteStartElement("xs", "complexType", null);
            w.WriteStartElement("xs", "choice", null);
            w.WriteAttributeString("maxOccurs", "unbounded");
            w.WriteAttributeString("minOccurs", "0");
            w.WriteStartElement("xs", "group", null);
            w.WriteAttributeString("ref", "controlGroup");
            w.WriteEndElement();
            w.WriteEndElement();
            w.WriteEndElement();
            w.WriteEndElement();
        }

        // <Preview> — content built only while previewing (spec 2026-12-16 preview-block). Like <Header>: it holds controls
        // and may stand wherever a control may; it takes no attributes.
        private static void WritePreview(XmlWriter w)
        {
            w.WriteStartElement("xs", "element", null);
            w.WriteAttributeString("name", "Preview");
            w.WriteStartElement("xs", "complexType", null);
            w.WriteStartElement("xs", "choice", null);
            w.WriteAttributeString("maxOccurs", "unbounded");
            w.WriteAttributeString("minOccurs", "0");
            w.WriteStartElement("xs", "group", null);
            w.WriteAttributeString("ref", "controlGroup");
            w.WriteEndElement();
            w.WriteEndElement();
            w.WriteEndElement();
            w.WriteEndElement();
        }

        private static void WriteVariant(XmlWriter w)
        {
            w.WriteStartElement("xs", "element", null);
            w.WriteAttributeString("name", "Variant");
            w.WriteStartElement("xs", "complexType", null);
            w.WriteStartElement("xs", "sequence", null);
            w.WriteStartElement("xs", "element", null);
            w.WriteAttributeString("ref", "Add");
            w.WriteAttributeString("minOccurs", "1");
            w.WriteAttributeString("maxOccurs", "unbounded");
            w.WriteEndElement();
            w.WriteEndElement();
            w.WriteStartElement("xs", "attribute", null);
            w.WriteAttributeString("name", "when");
            w.WriteAttributeString("use", "required");
            w.WriteAttributeString("type", "xs:string");
            w.WriteEndElement();
            w.WriteEndElement();
            w.WriteEndElement();
        }

        private static void WriteAdd(XmlWriter w)
        {
            w.WriteStartElement("xs", "element", null);
            w.WriteAttributeString("name", "Add");
            w.WriteStartElement("xs", "complexType", null);
            w.WriteStartElement("xs", "group", null);
            w.WriteAttributeString("ref", "controlGroup");
            w.WriteAttributeString("maxOccurs", "unbounded");
            w.WriteEndElement();
            foreach (var (n, req) in new[] { ("into", "required"), ("at", "optional") })
            {
                w.WriteStartElement("xs", "attribute", null);
                w.WriteAttributeString("name", n);
                w.WriteAttributeString("use", req);
                w.WriteAttributeString("type", "xs:string");
                w.WriteEndElement();
            }
            w.WriteEndElement();
            w.WriteEndElement();
        }

        private static void WriteControl(XmlWriter w, string tag,
                                 (string Name, string XsdType, string Pattern)[] attrs,
                                 bool textContent = false,
                                 bool mixedContent = false)
        {
            w.WriteStartElement("xs", "element", null);
            w.WriteAttributeString("name", tag);
            w.WriteStartElement("xs", "complexType", null);

            if (textContent)
            {
                // simpleContent extension: element body is text (no children allowed),
                // plus the usual attributes. Used for <Text> per spec text shorthand —
                // inline TMP rich-text / sprite tags ship inside CDATA, not as elements.
                w.WriteStartElement("xs", "simpleContent", null);
                w.WriteStartElement("xs", "extension", null);
                w.WriteAttributeString("base", "xs:string");
                WriteAttributes(w, attrs);
                w.WriteEndElement();
                w.WriteEndElement();
            }
            else
            {
                // mixed='true' is set as an attribute on the SAME complexType opened
                // above. Must precede any child element per XmlWriter contract.
                if (mixedContent)
                    w.WriteAttributeString("mixed", "true");
                w.WriteStartElement("xs", "choice", null);
                w.WriteAttributeString("maxOccurs", "unbounded");
                w.WriteAttributeString("minOccurs", "0");
                w.WriteStartElement("xs", "group", null);
                w.WriteAttributeString("ref", "controlGroup");
                w.WriteEndElement();
                w.WriteEndElement();
                WriteAttributes(w, attrs);
            }

            w.WriteEndElement();
            w.WriteEndElement();
        }

        private static void WriteAttributes(XmlWriter w,
                                    (string Name, string XsdType, string Pattern)[] attrs)
        {
            w.WriteStartElement("xs", "attributeGroup", null);
            w.WriteAttributeString("ref", "commonAttrs");
            w.WriteEndElement();
            foreach (var (name, type, pattern) in attrs)
            {
                // commonAttrs already covers these names — re-emitting would produce
                // a duplicate attribute and break XmlSchemaSet.Compile(). Per-control
                // type precision (e.g. xs:float for Spacing) is shadowed by commonAttrs'
                // xs:string, which is the same trade-off existing layout primitives
                // (VStack/HStack) accept.
                if (_commonAttrSet.Contains(name)) continue;
                w.WriteStartElement("xs", "attribute", null);
                w.WriteAttributeString("name", name);
                if (string.IsNullOrEmpty(pattern))
                {
                    w.WriteAttributeString("type", type);
                }
                else
                {
                    w.WriteStartElement("xs", "simpleType", null);
                    w.WriteStartElement("xs", "restriction", null);
                    w.WriteAttributeString("base", type);
                    w.WriteStartElement("xs", "pattern", null);
                    w.WriteAttributeString("value", pattern);
                    w.WriteEndElement();
                    w.WriteEndElement();
                    w.WriteEndElement();
                }
                w.WriteEndElement();
            }
        }

        private static readonly string[] first = new[] {
                "Frame","Image","Icon","Text","VStack","HStack","Grid","Btn","Slot","Header","Preview"
            };

        private static void WriteControlGroup(XmlWriter w, string[] customTags)
        {
            w.WriteStartElement("xs", "group", null);
            w.WriteAttributeString("name", "controlGroup");
            w.WriteStartElement("xs", "choice", null);
            var all = first.Concat(customTags).ToArray();
            foreach (var n in all)
            {
                w.WriteStartElement("xs", "element", null);
                w.WriteAttributeString("ref", n);
                w.WriteEndElement();
            }
            // No xs:any wildcard: with no targetNamespace, ##local would overlap
            // with the explicit refs above and trip XSD's Unique Particle Attribution
            // rule. So we enumerate Template tags explicitly via ScanProjectTemplates,
            // which the AssetPostprocessor invokes on every .ui.xml change. Custom C#
            // controls still need a manual "Generate XSD" run after registration.
            w.WriteEndElement();
            w.WriteEndElement();
        }
    }
}
